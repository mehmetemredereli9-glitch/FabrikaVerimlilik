using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.PilotRunner;

public sealed record ReportInput(int Days, int Seed, string OutDir, Func<AppDbContext> Db, DateTime Start, DateTime End,
    TimeSpan Elapsed, string ErpState, List<Failure> Failures, List<ShiftTruth> Shifts, List<string> OperatorTitles,
    List<string> Timeline, Client Client, string AppLog, List<(double Day, double Mb, double CpuSeconds, int Pid)> Samples,
    List<(double SimMinutes, double RealSeconds)> Reconnects, double RestartSeconds, List<(DateTime From, DateTime To)> Outages,
    int DroppedResponses, int MissedAcks, int ClosureErrors, int Backups, TimeSpan MaxBackupGap, TimeSpan Rpo, double Rto,
    int LostClosures, int LostOperator, int LostMachine, List<(string Line, DateTime At, long Counter)> StopCounters, Metrics Metrics);

/// <summary>MES'e yazılanı simülatördeki gerçekle karşılaştırır; sonuc.md üretir.</summary>
public static partial class Report
{
    [GeneratedRegex(@"^MKN.*?\((HAT-\d+)\).*Sayaç: (\d+)")]
    private static partial Regex CounterEntry();

    public static async Task<int> WriteAsync(ReportInput r)
    {
        await using var db = r.Db();
        var records = await db.OperationTaskRecords.AsNoTracking().ToListAsync();
        var closures = await db.ShiftClosures.AsNoTracking().ToListAsync();
        var outbox = await db.ErpOutbox.AsNoTracking().ToListAsync();
        var audit = await db.AuditLogs.AsNoTracking().Where(a => a.Action == "Makine Duruşu Açıldı").ToListAsync();
        var md = new StringBuilder();
        var failed = new List<string>();
        void Table(string title, params (string Name, object Value)[] rows)
        {
            md.AppendLine($"\n### {title}\n\n| Ölçüm | Değer |\n|---|---|");
            foreach (var (name, value) in rows)
                md.AppendLine($"| {name} | {value} |");
        }
        void Check(bool ok, string name)
        {
            if (!ok)
                failed.Add(name);
        }
        static string Pct(int part, int whole) => whole == 0 ? "-" : $"%{part * 100.0 / whole:0.0} ({part}/{whole})";

        // ---- makine duruşları
        var machine = records.Where(x => x.Owner == MachineSignals.Owner).ToList();
        var real = r.Failures.Where(f => !f.Manual).ToList();
        // Vardiya sınırında bölünen duruşun parçaları tek duruş sayılır (süreleri toplanır).
        bool Continued(Models.Entities.OperationTaskRecord m) => m.Title.EndsWith(MachineSignals.ContinuationSuffix);
        var matches = real.Select(f => (Failure: f, Records: machine
            .Where(m => m.LineCode == f.Line && !Continued(m) && Math.Abs((m.CreatedAt - f.Start).TotalSeconds) <= 60).ToList())).ToList();
        int Minutes(Failure f, Models.Entities.OperationTaskRecord first) => first.ImpactMinutesOrQty + machine
            .Where(m => m.LineCode == f.Line && Continued(m) && m.CreatedAt > first.CreatedAt && m.CreatedAt < f.End)
            .Sum(m => m.ImpactMinutesOrQty);
        var long5 = matches.Where(m => m.Failure.Minutes >= 5).ToList();
        bool Exact((Failure Failure, List<Models.Entities.OperationTaskRecord> Records) m) =>
            m.Records.Count > 0 && Math.Abs(Minutes(m.Failure, m.Records[0]) - m.Failure.Minutes) <= 1;
        var duplicateMachine = matches.Sum(m => Math.Max(0, m.Records.Count - 1));
        var missed = matches.Where(m => m.Records.Count == 0).ToList();
        var openLeft = machine.Count(m => m.ImpactMinutesOrQty == 0);
        var counterErrors = 0;
        var counterChecked = 0;
        foreach (var entry in audit)
        {
            var match = CounterEntry().Match(entry.Detail);
            if (!match.Success)
                continue;
            var near = r.StopCounters.Where(s => s.Line == match.Groups[1].Value)
                .MinBy(s => Math.Abs((s.At - entry.CreatedAt).TotalSeconds));
            if (near.Line is null || Math.Abs((near.At - entry.CreatedAt).TotalSeconds) > 60)
                continue;
            counterChecked++;
            if (near.Counter != long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture))
                counterErrors++;
        }
        Table("Makine duruşları (OPC UA)",
            ("Simülatördeki duruş", real.Count),
            ("MES'te yakalanan (başlangıç ±1 dk)", Pct(real.Count - missed.Count, real.Count)),
            ("5 dk ve üstü: yakalanan", Pct(long5.Count(m => m.Records.Count > 0), long5.Count)),
            ("5 dk ve üstü: süre farkı ≤ 1 dk", Pct(long5.Count(Exact), long5.Count)),
            ("Çift kayıt", duplicateMachine),
            ("Süresi yazılamayan (0 dk kalan) kayıt", openLeft),
            ("Duruş anındaki PLC sayacı uyuşmayan", $"{counterErrors}/{counterChecked}"),
            ("MES'e yansıması beklenip yansımayan durum değişikliği", r.MissedAcks));
        Check(duplicateMachine == 0, "çift makine kaydı");
        Check(openLeft == 0, "süresi yazılmayan makine kaydı");
        Check(long5.Count(Exact) >= long5.Count * 0.95, "duruş yakalama < %95");

        foreach (var m in long5.Where(m => !Exact(m)))
            md.AppendLine($"\nSüre farkı: {m.Failure.Line} {m.Failure.Start.ToFactoryLocal():dd.MM HH:mm}, gerçek {m.Failure.Minutes} dk, " +
                          $"MES {(m.Records.Count == 0 ? "kayıt yok" : Minutes(m.Failure, m.Records[0]) + " dk")}");

        // ---- operatör ve vardiya
        var operatorTitles = records.Where(x => x.Owner != MachineSignals.Owner).Select(x => x.Title).ToList();
        var operatorLost = r.OperatorTitles.Except(operatorTitles).Count();
        var operatorDouble = operatorTitles.GroupBy(t => t).Count(g => g.Count() > 1);
        var byShift = closures.ToDictionary(c => (c.ShiftCode, c.LineCode));
        var missingClosures = r.Shifts.Count(s => !byShift.ContainsKey((s.Code, s.Line)));
        var onTime = r.Shifts.Count(s => byShift.TryGetValue((s.Code, s.Line), out var c) && c.ClosedAt - s.EndUtc <= TimeSpan.FromHours(1));
        long truthProduced = r.Shifts.Sum(s => s.Produced), mesProduced = closures.Sum(c => (long)c.ProducedUnits);
        long truthScrap = r.Shifts.Sum(s => s.Scrap), mesScrap = closures.Sum(c => (long)c.ScrapUnits);
        double Overlap(ShiftTruth s)
        {
            var window = ShiftCalendar.Of(s.Date, s.ShiftNo);
            return r.Failures.Where(f => f.Line == s.Line)
                .Sum(f => Math.Max(0, ((f.End < window.EndUtc ? f.End : window.EndUtc) - (f.Start > window.StartUtc ? f.Start : window.StartUtc)).TotalMinutes));
        }
        var downtimeErrors = r.Shifts.Where(s => byShift.ContainsKey((s.Code, s.Line)))
            .Select(s => byShift[(s.Code, s.Line)].DowntimeMinutes - Overlap(s)).ToList();
        Table("Veri bütünlüğü (operatör, vardiya, üretim)",
            ("Operatör kaydı: girilen / kayıp / çift", $"{r.OperatorTitles.Count} / {operatorLost} / {operatorDouble}"),
            ("Vardiya kapanışı: beklenen / eksik / reddedilen istek", $"{r.Shifts.Count} / {missingClosures} / {r.ClosureErrors}"),
            ("Vardiya bitiminden sonraki 1 saatte kapanan", Pct(onTime, r.Shifts.Count)),
            ("Üretim adedi: simülatör / MES", $"{truthProduced:N0} / {mesProduced:N0}"),
            ("Fire: simülatör / MES", $"{truthScrap:N0} / {mesScrap:N0}"),
            ("Vardiya duruş dakikası farkı (MES − gerçek): ortalama / en kötü",
                downtimeErrors.Count == 0 ? "-" : $"{downtimeErrors.Average():+0.0;-0.0;0.0} / {downtimeErrors.MaxBy(Math.Abs):+0.0;-0.0;0.0} dk"));
        Check(operatorLost == 0 && operatorDouble == 0, "operatör kaydı kaybı / çifti");
        Check(missingClosures == 0, "eksik vardiya kapanışı");

        // ---- OEE, MTBF, MTTR
        var downtimeRecords = records.Where(x => x.Category == OperationRecordService.CategoryDowntime).ToList();
        var reliability = Analytics.Reliability(closures, downtimeRecords.Select(d => (d.LineCode, d.ImpactMinutesOrQty, d.Title.EndsWith(MachineSignals.ContinuationSuffix))))
            .ToDictionary(x => x.LineCode);
        md.AppendLine("\n### OEE, MTBF, MTTR (gerçek → MES)\n\n| Hat | OEE % | Arıza sayısı | MTBF dk | MTTR dk |\n|---|---|---|---|---|");
        foreach (var group in r.Shifts.GroupBy(s => s.Line))
        {
            var mine = closures.Where(c => c.LineCode == group.Key).ToList();
            if (mine.Count == 0)
                continue;
            var planned = mine.Sum(c => c.PlannedUnits);
            var truthStops = r.Failures.Where(f => f.Line == group.Key).ToList();
            var minutes = truthStops.Sum(f => (long)f.Minutes);
            // Gerçeğin planlanan süresi MES ile aynı esasta: vardiya başına planlanan üretim süresi (mola düşülmüş).
            var shiftMinutes = (long)Math.Round(mine.Average(c => c.PlannedMinutes));
            // shortcut: pilot, veri yakalamayı ölçer; MTBF / MTTR burada tüm duruşlarla hesaplanır (kayıp sınıfı ayrılmaz).
            var truth = new LineReliability(group.Key, truthStops.Count, minutes, group.Count() * shiftMinutes);
            var mes = reliability.GetValueOrDefault(group.Key) ?? new LineReliability(group.Key, 0, 0, 0);
            var truthOee = OeeCalculator.Calculate(group.Count() * shiftMinutes, (int)Math.Round(group.Sum(Overlap)), planned,
                (int)group.Sum(s => s.Produced), group.Sum(s => s.Scrap)).Oee;
            var mesOee = OeeCalculator.Calculate(mine.Sum(c => (long)c.PlannedMinutes), mine.Sum(c => c.DowntimeMinutes), planned,
                mine.Sum(c => c.ProducedUnits), mine.Sum(c => c.ScrapUnits)).Oee;
            md.AppendLine($"| {group.Key} | {truthOee:0.0} → {mesOee:0.0} | {truth.Failures} → {mes.Failures} | " +
                          $"{truth.Mtbf:0} → {mes.Mtbf:0} | {truth.Mttr:0.0} → {mes.Mttr:0.0} |");
        }

        // ---- ERP
        using var erp = JsonDocument.Parse(r.ErpState);
        var confirmations = erp.RootElement.GetProperty("confirmations").EnumerateArray()
            .Select(c => (Key: c.GetProperty("key").GetString()!, Sequence: c.GetProperty("sequence").GetInt32(),
                Good: c.GetProperty("good").GetInt32(), Line: c.GetProperty("lineCode").GetString()!,
                Shift: c.GetProperty("shiftCode").GetString()!)).ToList();
        var latest = confirmations.GroupBy(c => (c.Shift, c.Line)).ToDictionary(g => g.Key, g => g.MaxBy(c => c.Sequence));
        var erpLost = closures.Count(c => !latest.ContainsKey((c.ShiftCode, c.LineCode)));
        var erpDouble = confirmations.Count - latest.Count;
        var erpMismatch = closures.Count(c => latest.TryGetValue((c.ShiftCode, c.LineCode), out var e)
                                             && e.Good != Math.Max(0, c.ProducedUnits - c.ScrapUnits));
        var drains = r.Outages.Select(o =>
        {
            var waiting = outbox.Where(m => m.CreatedAt >= o.From && m.CreatedAt < o.To && m.SentAt is not null).ToList();
            return waiting.Count == 0 ? $"{(o.To - o.From).TotalMinutes:0} dk kesinti: bekleyen mesaj yok"
                : $"{(o.To - o.From).TotalMinutes:0} dk kesinti: {waiting.Count} mesaj, ERP döndükten {Math.Max(0, (waiting.Max(m => m.SentAt!.Value) - o.To).TotalMinutes):0} dk sonra kuyruk boş";
        });
        Table("ERP",
            ("Kuyruk mesajı: toplam / gönderildi / bekleyen / başarısız",
                $"{outbox.Count} / {outbox.Count(m => m.Status == Models.Entities.ErpOutboxStatus.Sent)} / {outbox.Count(m => m.Status == Models.Entities.ErpOutboxStatus.Pending)} / {outbox.Count(m => m.Status == Models.Entities.ErpOutboxStatus.Failed)}"),
            ("Tekrar denenen mesaj / toplam deneme", $"{outbox.Count(m => m.Attempts > 1)} / {outbox.Sum(m => m.Attempts)}"),
            ("ERP'ye ulaşan istek / teyit", $"{erp.RootElement.GetProperty("requests").GetInt32()} / {confirmations.Count}"),
            ("ERP'nin tanıyıp işlemediği tekrar (409)", $"{erp.RootElement.GetProperty("duplicates").GetInt32()} (yanıt {r.DroppedResponses} kez kaybettirildi)"),
            ("Kaybolan teyit (kapanış var, ERP'de yok)", erpLost),
            ("İki kez işlenen teyit", erpDouble),
            ("ERP'deki adet MES'tekinden farklı", erpMismatch));
        Check(erpLost == 0, "kayıp ERP teyidi");
        Check(erpDouble == 0, "çift ERP teyidi");
        Check(erpMismatch == 0, "ERP adet farkı");

        // ---- kesintiler
        var downMinutes = 10 + 0.0;
        Table("Kesinti ve toparlanma",
            ("ERP", string.Join("; ", drains)),
            ("OPC UA yeniden bağlanma (gerçek sn)", string.Join(", ", r.Reconnects.Select(c => $"{c.SimMinutes:0} dk kopma → {c.RealSeconds:0.0} sn"))),
            ("Uygulama yeniden başlatma → /health (gerçek sn)", $"{r.RestartSeconds:0.0}"),
            ("Veritabanı kaybı: RPO (simülasyon dk)", $"{r.Rpo.TotalMinutes:0.0} (hedef ≤ 15)"),
            ("Veritabanı kaybı: RTO (gerçek sn)", $"{r.Rto:0.0} (hedef ≤ 3600)"),
            ("Kayıp pencerede yeniden girilen: kapanış / operatör kaydı", $"{r.LostClosures} / {r.LostOperator}"),
            ("Geri gelmeyen makine duruş kaydı", r.LostMachine),
            ("Alınan yedek / iki yedek arası en uzun süre (sim dk)", $"{r.Backups} / {r.MaxBackupGap.TotalMinutes:0.0}"),
            ("Erişilebilirlik (planlı 10 dk yeniden başlatma, simülasyon süresine oran)",
                $"%{100 - downMinutes * 100 / (r.End - r.Start).TotalMinutes:0.00}"));

        // ---- performans ve kaynak
        var latencies = r.Client.Latencies.Order().ToList();
        double Q(double q) => latencies.Count == 0 ? 0 : latencies[Math.Min(latencies.Count - 1, (int)(latencies.Count * q))];
        var logLines = File.ReadAllLines(r.AppLog);
        var errors = logLines.Select((line, i) => (line, i)).Where(x => x.line.StartsWith("fail:") || x.line.StartsWith("crit:"))
            .Select(x => x.line[6..] + " | " + (x.i + 1 < logLines.Length ? logLines[x.i + 1].Trim() : "")).ToList();
        var segments = r.Samples.GroupBy(s => s.Pid).Select(g => g.ToList()).Where(g => g.Count > 1).ToList();
        var memory = segments.Select(g =>
        {
            var tail = g.Skip(g.Count / 5).ToList(); // ısınma dışarıda
            double mx = tail.Average(s => s.Day), my = tail.Average(s => s.Mb);
            var spread = tail.Sum(s => (s.Day - mx) * (s.Day - mx));
            var slope = spread == 0 ? 0 : tail.Sum(s => (s.Day - mx) * (s.Mb - my)) / spread;
            return $"gün {g[0].Day + 1:0.0}–{g[^1].Day + 1:0.0}: ilk {g[0].Mb:0} MB, en çok {g.Max(s => s.Mb):0} MB, son {g[^1].Mb:0} MB, eğim {slope:+0.0;-0.0;0.0} MB/sim gün";
        });
        Table("Yanıt süresi, hata, kaynak",
            ("HTTP isteği / P50 / P95 / en uzun (ms)", $"{latencies.Count} / {Q(0.5):0} / {Q(0.95):0} / {Q(1):0}"),
            ("5xx yanıt", r.Client.ServerErrors),
            ("Log'da error / critical satırı", errors.Count),
            ("Bellek (çalışma kümesi)", string.Join("<br>", memory)),
            ("CPU (toplam süreç sn / gerçek süre sn)", $"{segments.Sum(g => g[^1].CpuSeconds):0} / {r.Elapsed.TotalSeconds:0}"));
        Table("/metrics örnekleri (deploy/monitoring alarm koşulları)",
            ("Okunan / okunamayan örnek", $"{r.Metrics.Scrapes} / {r.Metrics.Empty}"),
            ("En büyük yedek yaşı (hızlandırmada geçersiz: toplayıcı gerçek 15 sn'de bir okur)", $"{r.Metrics.MaxBackupAgeSeconds:0} sn"),
            ("Başarısız ERP mesajı (alarm > 0)", r.Metrics.MaxErpFailed),
            ("Makine bağlantısı kopuk görünen örnek", r.Metrics.MachineDisconnected),
            ("Geri yükleme testi başarısız görünen örnek", r.Metrics.RestoreTestFailed));
        foreach (var group in errors.GroupBy(e => e).Take(10))
            md.AppendLine($"- `{group.Count()}× {group.Key}`");

        md.AppendLine("\n### Olay zaman çizelgesi\n\n| Gün | Simülasyon saati | Olay |\n|---|---|---|");
        foreach (var line in r.Timeline)
            md.AppendLine(line);

        var head = $"# Pilot SİMÜLASYONU sonucu (gerçek fabrika değil)\n\n{r.Days} simülasyon günü, tohum {r.Seed}, gerçek süre {r.Elapsed.TotalMinutes:0.0} dk.\n" +
                   $"\nTutmayan kontrol: {(failed.Count == 0 ? "yok" : string.Join(", ", failed))}\n";
        await File.WriteAllTextAsync(Path.Combine(r.OutDir, "sonuc.md"), head + md);
        Console.WriteLine(head + md.ToString().Split("\n### Olay zaman")[0]);
        return failed.Count == 0 ? 0 : 1;
    }
}
