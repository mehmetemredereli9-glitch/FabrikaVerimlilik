# Yerel yük testi: Release yayınlar, geçici klasörde SQLite ile başlatır, her kademe için k6 koşar, CPU/RAM örnekler.
#   powershell -ExecutionPolicy Bypass -File loadtest/kos.ps1
# Büyük veri (2 yıl): -Gun 730. Veritabanı bir kez üretilir, her koşu bu kopyadan başlar.
#   Uç nokta ölçümü (P50/P95):  kos.ps1 -Gun 730 -Senaryo olcum.js -Kademeler 1 -SoakVus 0
#   PostgreSQL: -Postgres "Host=127.0.0.1;Username=...;Password=...;Database=fv_buyuk" (veri ilk açılışta bir kez üretilir)
param([int[]]$Kademeler = @(50, 100, 500), [string]$Sure = '60s', [int]$SoakVus = 50, [string]$SoakSure = '5m', [string]$Ramp = '10s',
      [int]$Gun = 30, [string]$Senaryo = 'yuk.js', [string]$Postgres = '', [int]$Port = 5391)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$app = Join-Path ([IO.Path]::GetTempPath()) "fv-yuk-$PID"
$k6 = (Get-Command k6 -ErrorAction SilentlyContinue).Source
if (-not $k6) { $k6 = 'C:\Program Files\k6\k6.exe' }
dotnet publish "$repo\FabrikaVerimlilik.csproj" -c Release -o $app --nologo -v q --disable-build-servers | Out-Null

$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ASPNETCORE_URLS = "http://127.0.0.1:$Port"
$env:Security__AllowHttp = 'true'
$env:Security__LoginRateLimitPerMinute = '1000'
$env:Seed__InitialPassword = 'Yuk-Testi-Ilk-2026k'   # yalnızca geçici test veritabanı
$env:Seed__DemoData = 'true'
$env:Seed__DemoDays = "$Gun"
$env:Logging__LogLevel__Default = 'Warning'
if ($Postgres) { $env:Database__Provider = 'Postgres'; $env:ConnectionStrings__Postgres = $Postgres }

function Start-App([string]$log) {
    if ([Net.Sockets.TcpClient]::new().ConnectAsync('127.0.0.1', $Port).Wait(300)) { throw "port $Port dolu: -Port ile başka port verin" }
    $p = Start-Process dotnet -ArgumentList 'FabrikaVerimlilik.dll' -WorkingDirectory $app -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput "$app\$log"
    foreach ($i in 1..1800) {
        try { if ((Invoke-RestMethod "http://127.0.0.1:$Port/health") -eq 'Healthy') { return $p } } catch {}
        if ($p.HasExited) { throw "uygulama kapandı: $app\$log" }
        Start-Sleep -Milliseconds 500
    }
    throw "uygulama açılmadı: $app\$log"
}

# Örnek veri bir kez üretilir (2 yılda birkaç dakika), kopyası saklanır.
$t = [Diagnostics.Stopwatch]::StartNew()
$p = Start-App 'uretim.log'
Stop-Process -Id $p.Id -Force; $p.WaitForExit()
if (-not $Postgres) {
    Copy-Item "$app\FabrikaVerimlilik.db" "$app\sablon.db"
    'veri üretimi: {0:0} sn, {1:0.0} MB' -f $t.Elapsed.TotalSeconds, ((Get-Item "$app\sablon.db").Length / 1MB)
}
else { 'veri üretimi / açılış: {0:0} sn' -f $t.Elapsed.TotalSeconds }

function Run([string]$ad, [int]$vus, [string]$sure) {
    if (-not $Postgres) {
        Remove-Item "$app\FabrikaVerimlilik.db*" -ErrorAction SilentlyContinue   # her koşu aynı veriyle başlar
        Copy-Item "$app\sablon.db" "$app\FabrikaVerimlilik.db"
    }
    $p = Start-App "$ad.log"
    try {
        $k = Start-Process $k6 -PassThru -WindowStyle Hidden -WorkingDirectory $app -RedirectStandardOutput "$app\$ad.k6.txt" `
            -RedirectStandardError "$app\$ad.k6.err" -ArgumentList "run -e BASE=http://127.0.0.1:$Port -e VUS=$vus -e DURATION=$sure -e RAMP=$Ramp -e PASSWORD=$env:Seed__InitialPassword --summary-export `"$app\$ad.json`" `"$repo\loadtest\$Senaryo`""
        $ram = @(); $cpu = @(); $p.Refresh(); $once = $p.TotalProcessorTime; $t = [Diagnostics.Stopwatch]::StartNew()
        while (-not $k.HasExited) {
            Start-Sleep 2
            $p.Refresh()
            $ram += $p.WorkingSet64 / 1MB
            $cpu += ($p.TotalProcessorTime - $once).TotalSeconds / $t.Elapsed.TotalSeconds / [Environment]::ProcessorCount * 100
            $once = $p.TotalProcessorTime; $t.Restart()
        }
        $m = (Get-Content "$app\$ad.json" -Raw -Encoding UTF8 | ConvertFrom-Json).metrics
        if ($Senaryo -eq 'olcum.js') {
            # Uç nokta bazında P50 / P95 (ms).
            $m.PSObject.Properties | Where-Object { $_.Name -like 'http_req_duration{name:*' } | ForEach-Object {
                [pscustomobject]@{ 'Uç nokta' = $_.Name.Substring(23).TrimEnd('}')
                    'P50 ms' = [Math]::Round($_.Value.med); 'P95 ms' = [Math]::Round($_.Value.'p(95)'); 'Maks ms' = [Math]::Round($_.Value.max) }
            } | Format-Table -AutoSize | Out-String -Width 200 | Write-Host
        }
        $n = [Math]::Max(1, [int]($ram.Count / 5))
        [pscustomobject]@{
            Kosu = $ad; VU = $vus
            'Ort ms' = [Math]::Round($m.http_req_duration.avg); 'P95 ms' = [Math]::Round($m.http_req_duration.'p(95)')
            'Hata %' = [Math]::Round($m.http_req_failed.value * 100, 2); 'Kontrol %' = [Math]::Round($m.checks.value * 100, 2)
            RPS = [Math]::Round($m.http_reqs.rate)
            'CPU ort %' = [Math]::Round(($cpu | Measure-Object -Average).Average)
            'RAM tepe MB' = [Math]::Round(($ram | Measure-Object -Maximum).Maximum)
            'RAM ilk/son MB' = '{0:0}/{1:0}' -f ($ram[0..($n - 1)] | Measure-Object -Average).Average,
                                               ($ram[($ram.Count - $n)..($ram.Count - 1)] | Measure-Object -Average).Average
        }
        if ($ad -eq 'soak') {
            # 30 saniyede bir RAM: sürekli artış var mı?
            Write-Host ("soak RAM MB: " + (($(for ($i = 0; $i -lt $ram.Count; $i += 15) { [Math]::Round($ram[$i]) })) -join ' '))
        }
    }
    finally { Stop-Process -Id $p.Id -Force; $p.WaitForExit() }
}

$sonuc = @()
foreach ($v in $Kademeler) { $sonuc += Run "kademe$v" $v $Sure }
if ($SoakSure -and $SoakVus -gt 0) { $sonuc += Run 'soak' $SoakVus $SoakSure }
$sonuc | Format-Table -AutoSize | Out-String -Width 200
"ciktilar: $app"
