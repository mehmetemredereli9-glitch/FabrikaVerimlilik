# Yerel yük testi: Release yayınlar, geçici klasörde SQLite ile başlatır, her kademe için k6 koşar, CPU/RAM örnekler.
#   powershell -ExecutionPolicy Bypass -File loadtest/kos.ps1
param([int[]]$Kademeler = @(50, 100, 500), [string]$Sure = '60s', [int]$SoakVus = 50, [string]$SoakSure = '5m', [string]$Ramp = '10s')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$app = Join-Path ([IO.Path]::GetTempPath()) "fv-yuk-$PID"
$k6 = (Get-Command k6 -ErrorAction SilentlyContinue).Source
if (-not $k6) { $k6 = 'C:\Program Files\k6\k6.exe' }
dotnet publish "$repo\FabrikaVerimlilik.csproj" -c Release -o $app --nologo -v q --disable-build-servers | Out-Null

$env:ASPNETCORE_ENVIRONMENT = 'Production'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5391'
$env:Security__AllowHttp = 'true'
$env:Security__LoginRateLimitPerMinute = '1000'
$env:Seed__InitialPassword = 'Yuk-Testi-Ilk-2026k'   # yalnızca geçici test veritabanı
$env:Seed__DemoData = 'true'
$env:Logging__LogLevel__Default = 'Warning'

function Run([string]$ad, [int]$vus, [string]$sure) {
    Remove-Item "$app\FabrikaVerimlilik.db*" -ErrorAction SilentlyContinue   # her koşu aynı veriyle başlar
    $p = Start-Process dotnet -ArgumentList 'FabrikaVerimlilik.dll' -WorkingDirectory $app -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput "$app\$ad.log"
    try {
        foreach ($i in 1..120) {
            try { if ((Invoke-RestMethod http://127.0.0.1:5391/health) -eq 'Healthy') { break } } catch {}
            Start-Sleep -Milliseconds 500
        }
        $k = Start-Process $k6 -PassThru -WindowStyle Hidden -WorkingDirectory $app -RedirectStandardOutput "$app\$ad.k6.txt" `
            -RedirectStandardError "$app\$ad.k6.err" -ArgumentList "run -e VUS=$vus -e DURATION=$sure -e RAMP=$Ramp -e PASSWORD=$env:Seed__InitialPassword --summary-export `"$app\$ad.json`" `"$repo\loadtest\yuk.js`""
        $ram = @(); $cpu = @(); $p.Refresh(); $once = $p.TotalProcessorTime; $t = [Diagnostics.Stopwatch]::StartNew()
        while (-not $k.HasExited) {
            Start-Sleep 2
            $p.Refresh()
            $ram += $p.WorkingSet64 / 1MB
            $cpu += ($p.TotalProcessorTime - $once).TotalSeconds / $t.Elapsed.TotalSeconds / [Environment]::ProcessorCount * 100
            $once = $p.TotalProcessorTime; $t.Restart()
        }
        $m = (Get-Content "$app\$ad.json" -Raw -Encoding UTF8 | ConvertFrom-Json).metrics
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
if ($SoakSure) { $sonuc += Run 'soak' $SoakVus $SoakSure }
$sonuc | Format-Table -AutoSize | Out-String -Width 200
"ciktilar: $app"
