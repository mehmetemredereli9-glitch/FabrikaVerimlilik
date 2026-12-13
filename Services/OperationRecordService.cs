using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>Görev / duruş / fire formundan gelen değerler.</summary>
public sealed record OperationRecordInput(
    string? Code,
    string? Category,
    string? Title,
    string? LineCode,
    int ImpactMinutesOrQty,
    string? Owner,
    string? Status = null,
    string? LossClass = null, // yalnızca duruş; boşsa neden kodundan / metninden sınıflanır
    string? ReasonCode = null, // yalnızca duruş; boşsa metinden eşlenir
    DateTime? OccurredAt = null); // fabrika saatiyle olay zamanı; boşsa şimdi (düzenlemede değişmez)

/// <summary>Liste ve CSV filtresi. Tarihler dahil (bitiş gününün tamamı).</summary>
public sealed record OperationRecordFilter(
    IReadOnlyCollection<string> Categories,
    string? Search = null,
    string? Category = null,
    string? Line = null,
    string? Status = null,
    DateOnly? From = null,
    DateOnly? To = null,
    int? Shift = null);

public sealed record OperationResult(bool Success, string Message, int? RecordId = null);

/// <summary>
/// Vardiya görevleri ile duruş / fire kayıtlarının iş kuralları. Eskiden ekleme, düzenleme ve CSV
/// kuralları controller'da üç kez (birbirinden farklı) yazılmıştı; artık tek yerde ve birim testli.
///
/// Kurallar: kod benzersiz (3-24 karakter), tür ve durum sabit listeden, hat aktif olmalı,
/// duruş tek vardiyayı (480 dk) aşamaz, açıklama en az 4 karakter. Her kayıt olay zamanını taşır; vardiya eşlemesi,
/// dashboard ve raporlar buna göre çalışır. Kilitli vardiyaya ve geleceğe duruş / fire girilemez.
/// </summary>
public sealed class OperationRecordService
{
    public const string CategoryDowntime = "Duruş";
    public const string CategoryScrap = "Fire";
    public const string CategoryTask = "Görev";

    public const string Open = "Açık";
    public const string InReview = "İnceleniyor";
    public const string Closed = "Kapandı";

    public static readonly IReadOnlyList<string> Categories = new[] { CategoryDowntime, CategoryScrap, CategoryTask };
    public static readonly IReadOnlyList<string> Statuses = new[] { Open, InReview, Closed };
    public static readonly IReadOnlyList<string> LossCategories = new[] { CategoryDowntime, CategoryScrap };

    public const int MaxDowntimeMinutes = ShiftClosureService.ShiftMinutes;
    public const int MaxImpact = 50_000;

    /// <summary>İstemci saati ile sunucu saati arasında hoş görülen fark.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    private const string CodeTable = "OperationTaskRecords";

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;
    private readonly AppMetrics? _metrics;

    public OperationRecordService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null, AppMetrics? metrics = null)
    {
        _db = db;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
        _metrics = metrics;
    }

    // ------------------------------------------------------------------
    // Sorgu ve CSV
    // ------------------------------------------------------------------

    /// <summary>CSV için: yalnızca dosyaya yazılan sütunlar okunur (arama anahtarları ve bağlar çekilmez).</summary>
    public Task<(List<OperationTaskRecord> Items, PageInfo Page)> PageAsync(OperationRecordFilter filter, int page,
        CancellationToken cancellationToken) => Query(filter).ToPageAsync(page, cancellationToken);

    /// <summary>En yeni kayıtlar (operatör ekranı).</summary>
    public Task<List<OperationTaskRecord>> RecentAsync(OperationRecordFilter filter, int count, CancellationToken cancellationToken) =>
        Query(filter).Take(count).ToListAsync(cancellationToken);

    /// <summary>Formlardaki hat listesi.</summary>
    public Task<List<string>> ActiveLineCodesAsync(CancellationToken cancellationToken) =>
        ProductionLineCatalog.ActiveCodesAsync(_db, cancellationToken);

    /// <summary>CSV dışa aktarma: üretim verisinin dışarı alınması denetim izine yazılır.</summary>
    public async Task<string> ExportCsvAsync(OperationRecordFilter filter, AuditActor actor, CancellationToken cancellationToken)
    {
        var list = await QueryAsync(filter, cancellationToken);
        _audit.Add(actor, "Raporlama", "Duruş & Fire CSV İndirildi",
            $"Kayıt sayısı: {list.Count}{(filter.From is null && filter.To is null ? string.Empty : $" | {filter.From:dd.MM.yyyy} - {filter.To:dd.MM.yyyy}")}{(filter.Shift is null ? string.Empty : $" | {filter.Shift}. vardiya")}");
        await _db.SaveChangesAsync(cancellationToken);
        return ToCsv(list);
    }

    public Task<List<OperationTaskRecord>> QueryAsync(OperationRecordFilter filter, CancellationToken cancellationToken = default) => Query(filter)
        .Select(r => new OperationTaskRecord
        {
            Code = r.Code, Category = r.Category, Title = r.Title, LineCode = r.LineCode,
            ImpactMinutesOrQty = r.ImpactMinutesOrQty, Owner = r.Owner, Status = r.Status, OccurredAt = r.OccurredAt
        })
        .ToListAsync(cancellationToken);

    /// <summary>Filtrelenmiş ve sıralanmış sorgu; ekran bunu sayfalar, CSV tamamını çeker.</summary>
    public IQueryable<OperationTaskRecord> Query(OperationRecordFilter filter)
    {
        var query = _db.OperationTaskRecords.AsNoTracking().AsQueryable();

        // Tarih filtresi fabrika takvimindeki günlere göre, UTC sınırlarla.
        if (filter.From is { } from)
        {
            var startUtc = FactoryTime.DayStartUtc(from);
            query = query.Where(r => r.OccurredAt >= startUtc);
        }
        if (filter.To is { } to)
        {
            var endUtc = FactoryTime.DayStartUtc(to.AddDays(1));
            query = query.Where(r => r.OccurredAt < endUtc);
        }

        if (filter.Shift is { } shift && ShiftCalendar.IsValid(shift))
        {
            // shortcut: fabrika saati farkı bugünkü değeriyle alınır; yaz saati uygulayan bir dilimde geçiş
            // dönemindeki eski kayıtlar bir saat kayabilir (Türkiye'de uygulanmıyor).
            var offset = (FactoryTime.ToLocal(_clock.UtcNowDateTime()) - _clock.UtcNowDateTime()).TotalHours;
            var first = ShiftCalendar.StartHour(shift);
            query = query.Where(r => r.OccurredAt.AddHours(offset).Hour >= first
                                     && r.OccurredAt.AddHours(offset).Hour < first + ShiftCalendar.ShiftHours);
        }

        var categories = filter.Categories.Select(ListFilter.Normalize).ToArray();
        return query
            .Where(r => categories.Contains(r.CategoryKey))
            .SearchByKey(filter.Search, r => r.SearchKey) // Code, Title, Owner, LineCode
            .WhereKey(filter.Category, r => r.CategoryKey)
            .WhereKey(filter.Line, r => r.LineKey)
            .WhereKey(filter.Status, r => r.StatusKey)
            .OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.Id);
    }

    public static string ToCsv(IEnumerable<OperationTaskRecord> records)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Tarih (fabrika saati);Kod;Tür;Açıklama;Hat;Kayıp (dk / adet);Sorumlu;Durum");
        foreach (var r in records)
        {
            sb.AppendLine(string.Join(";",
                r.OccurredAt.ToFactoryLocal().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                CsvText.Cell(r.Code), CsvText.Cell(r.Category), CsvText.Cell(r.Title), CsvText.Cell(r.LineCode),
                r.ImpactMinutesOrQty, CsvText.Cell(r.Owner), CsvText.Cell(r.Status)));
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------
    // Kayıt işlemleri
    // ------------------------------------------------------------------

    public async Task<OperationResult> AddAsync(OperationRecordInput input, IReadOnlyCollection<string> allowedCategories, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        // Kod verilmediyse (operatör ekranı) burada üretilir; çakışırsa yenisiyle birkaç kez denenir.
        var generate = string.IsNullOrWhiteSpace(input.Code);
        for (var attempt = 1; ; attempt++)
        {
            var now = _clock.UtcNowDateTime();
            var record = new OperationTaskRecord { Status = Open, CreatedAt = now, OccurredAt = now };
            var error = await ApplyAsync(record, generate ? input with { Code = NewCode(input.Category) } : input,
                allowedCategories, actor, isNew: true, cancellationToken);
            if (error is not null)
                return new OperationResult(false, error);

            _db.OperationTaskRecords.Add(record);
            _audit.Add(actor, AuditModule(record.Category), "Kayıt Eklendi",
                $"{record.Code} ({record.LineCode}) - {record.Category}: {record.Title} | Değer: {record.ImpactMinutesOrQty} | Olay: {Local(record.OccurredAt)}");
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
                return new OperationResult(true, $"{record.Code} kaydı eklendi.", record.Id);
            }
            catch (DbUpdateException ex) when (DbErrors.IsUniqueViolationOn(ex, CodeTable))
            {
                _db.ChangeTracker.Clear(); // başarısız kaydın ve denetim satırının izi kalmasın
                if (!generate || attempt == 3)
                    return new OperationResult(false, DuplicateMessage(record.Code));
            }
        }
    }

    private string NewCode(string? category) =>
        $"{(category == CategoryScrap ? "FIR" : "DUR")}-T{_clock.FactoryNow():yyMMddHHmmss}{Random.Shared.Next(100):00}";

    private static string DuplicateMessage(string code) => $"'{code}' kodlu kayıt zaten mevcut. Benzersiz bir kod girin.";

    private static string Local(DateTime utc) =>
        utc.ToFactoryLocal().ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public async Task<OperationResult> UpdateAsync(int id, OperationRecordInput input, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        var record = await _db.OperationTaskRecords.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (record is null)
            return new OperationResult(false, "Düzenlenecek kayıt bulunamadı.");

        // Denetim izi eski ve yeni değerin ikisini de taşır: hat, tür, durum, değer, açıklama.
        static string Snapshot(OperationTaskRecord r) =>
            $"Hat: {r.LineCode}, Tür: {r.Category}, Durum: {r.Status}, Değer: {r.ImpactMinutesOrQty}, Açıklama: {r.Title}, Olay: {Local(r.OccurredAt)}";
        var before = Snapshot(record);
        var error = await ApplyAsync(record, input, Categories, actor, isNew: false, cancellationToken);
        if (error is not null)
            return new OperationResult(false, error);

        _audit.Add(actor, AuditModule(record.Category), "Kayıt Güncellendi",
            $"{record.Code} | Önceki: {before} → Yeni: {Snapshot(record)}");
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolationOn(ex, CodeTable))
        {
            _db.ChangeTracker.Clear();
            return new OperationResult(false, DuplicateMessage((input.Code ?? string.Empty).Trim().ToUpperInvariant()));
        }
        return new OperationResult(true, $"{record.Code} kaydı güncellendi.", record.Id);
    }

    public async Task<OperationResult> ToggleStatusAsync(int id, AuditActor actor, CancellationToken cancellationToken = default)
    {
        var record = await _db.OperationTaskRecords.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (record is null)
            return new OperationResult(false, "Kayıt bulunamadı.");

        var old = record.Status;
        record.Status = record.Status == Closed ? Open : Closed;
        _audit.Add(actor, AuditModule(record.Category), "Durum Değişti", $"{record.Code} - {record.Title} | {old} → {record.Status}");
        await _db.SaveChangesAsync(cancellationToken);
        return new OperationResult(true, $"{record.Code} '{record.Status}' durumuna alındı.", record.Id);
    }

    /// <summary>Form değerlerini doğrular ve kayda yazar. Hata varsa kayda dokunmaz, mesaj döner.</summary>
    private async Task<string?> ApplyAsync(OperationTaskRecord record, OperationRecordInput input,
        IReadOnlyCollection<string> allowedCategories, AuditActor actor, bool isNew, CancellationToken cancellationToken)
    {
        var code = (input.Code ?? string.Empty).Trim().ToUpperInvariant();
        var category = Pick(input.Category, isNew ? allowedCategories.First() : record.Category, allowedCategories);
        var status = Pick(input.Status, isNew ? Open : record.Status, Statuses);
        var title = (input.Title ?? string.Empty).Trim();
        var line = string.IsNullOrWhiteSpace(input.LineCode) && !isNew ? record.LineCode : ProductionLineCatalog.Normalize(input.LineCode);
        var owner = string.IsNullOrWhiteSpace(input.Owner) ? actor.DisplayName : input.Owner.Trim();
        var validLines = await ProductionLineCatalog.ActiveCodesAsync(_db, cancellationToken);

        var isDowntime = category == CategoryDowntime;
        var reason = isDowntime ? DowntimeReasons.Find(input.ReasonCode) : null;
        if (isDowntime && reason is null && !string.IsNullOrWhiteSpace(input.ReasonCode))
            return "Geçersiz duruş nedeni.";
        if (title.Length == 0 && reason is not null)
            title = reason.Label; // not yazılmadıysa açıklama nedenin adıdır

        var error = Validate(code, category, status, title, line, input.ImpactMinutesOrQty, owner, allowedCategories, validLines);
        if (error is not null)
            return error;

        if (await _db.OperationTaskRecords.AnyAsync(r => r.Id != record.Id && r.Code == code, cancellationToken))
            return DuplicateMessage(code);

        // Olay zamanı: formdaki değer dakika hassasiyetindedir; aynı dakika geri gönderildiyse kayıttaki an korunur.
        var occurred = record.OccurredAt;
        if (input.OccurredAt is { } local)
        {
            var utc = FactoryTime.ToUtc(local);
            if (isNew || utc != occurred.AddTicks(-(occurred.Ticks % TimeSpan.TicksPerMinute)))
                occurred = utc;
        }
        if (occurred > _clock.UtcNowDateTime() + MaxClockSkew)
            return "Olay zamanı gelecekte olamaz.";
        var shift = ShiftCalendar.Containing(occurred);
        var shiftChanged = !isNew && ShiftCalendar.Containing(record.OccurredAt).StartUtc != shift.StartUtc;

        // Neden kodu: seçildiyse o; neden ve tür değişmediyse eskisi; yoksa metinden.
        var unchanged = !isNew && record.Category == category && record.Title == title;
        var reasonCode = !isDowntime ? string.Empty
            : reason?.Code ?? (unchanged && record.ReasonCode.Length > 0 ? record.ReasonCode : DowntimeReasons.FromText(title));

        // Kayıp sınıfı: seçildiyse o; neden değişmediyse eskisi; yoksa seçilen nedenin sınıfı, o da yoksa metinden.
        var chosen = LossClasses.Parse(input.LossClass);
        var reasonChanged = !isNew && record.ReasonCode != reasonCode;
        if (reasonChanged && chosen == record.LossClass)
            chosen = null; // formda eski sınıf seçili geldi; yeni nedenin sınıfı geçerli
        var lossClass = !isDowntime ? string.Empty
            : chosen ?? (unchanged && !reasonChanged && record.LossClass.Length > 0 ? record.LossClass
                : reason is null || reason.Code == DowntimeReasons.Other ? LossClasses.Classify(title) : reason.LossClass);

        // Kilitli bir vardiya kapanışında sayılmış kayıp sessizce değiştirilemez: kapanıştaki toplam ile kayıtlar ayrışır.
        if (!isNew && record.ShiftClosureId is { } closureId &&
            (shiftChanged || record.ImpactMinutesOrQty != input.ImpactMinutesOrQty || record.LineCode != line || record.Category != category ||
             (record.LossClass == LossClasses.Planned) != (lossClass == LossClasses.Planned)))
        {
            var closure = await _db.ShiftClosures.AsNoTracking().Where(c => c.Id == closureId)
                .Select(c => new { c.ShiftCode, c.IsLocked }).FirstOrDefaultAsync(cancellationToken);
            if (closure is { IsLocked: true })
            {
                _metrics?.LockedRecordEditBlocked();
                return $"Bu kayıt kilitli {closure.ShiftCode} vardiya kapanışında sayıldı; değeri, hattı, türü ve olay vardiyası değiştirilemez. " +
                       "Düzeltme için önce kapanışın kilidini açın, kaydı düzeltin ve kapanışı revize edin.";
            }
        }

        // Kilitli vardiyaya geriye dönük kayıt girilemez, başka vardiyadaki kayıt oraya taşınamaz.
        if (category != CategoryTask && (isNew || shiftChanged || record.LineCode != line || record.Category != category) &&
            await _db.ShiftClosures.AnyAsync(c => c.IsLocked && c.LineCode == line && c.ShiftDate == shift.Date && c.ShiftNo == shift.ShiftNo,
                cancellationToken))
        {
            _metrics?.LockedRecordEditBlocked();
            return $"{shift.Date:dd.MM.yyyy} {shift.Name}, {line}: vardiya kapanışı kilitli, bu vardiyaya kayıt girilemez. " +
                   "Önce kapanışın kilidini açın, kaydı girin ve kapanışı revize edin.";
        }
        if (shiftChanged)
            record.ShiftClosureId = null; // eski vardiyanın kapanışında artık sayılmaz

        record.OccurredAt = occurred;
        record.Code = code;
        record.Category = category!;
        record.Status = status!;
        record.Title = title;
        record.LineCode = line;
        record.ImpactMinutesOrQty = input.ImpactMinutesOrQty;
        record.Owner = owner;
        record.LossClass = lossClass;
        record.ReasonCode = reasonCode;
        return null;
    }

    /// <summary>Saf doğrulama (veritabanı gerekmez). Geçerliyse null.</summary>
    public static string? Validate(string code, string? category, string? status, string title, string line,
        int impact, string owner, IReadOnlyCollection<string> allowedCategories, IReadOnlyCollection<string> validLines)
    {
        if (code.Length is < 3 or > 24)
            return "Kayıt kodu 3 ile 24 karakter arasında olmalıdır (örn. DUR-03, FIR-03).";
        if (category is null)
            return $"Tür yalnızca şunlardan biri olabilir: {string.Join(", ", allowedCategories)}.";
        if (status is null)
            return $"Durum yalnızca şunlardan biri olabilir: {string.Join(", ", Statuses)}.";
        if (title.Length is < 4 or > 250)
            return "Açıklama en az 4, en fazla 250 karakter olmalıdır.";
        if (!validLines.Contains(line))
            return ProductionLineCatalog.InvalidLineMessage(line, validLines);
        if (impact is <= 0 or > MaxImpact)
            return $"Etki değeri (dk veya adet) 1 ile {MaxImpact:N0} arasında olmalıdır.";
        if (category == CategoryDowntime && impact > MaxDowntimeMinutes)
            return $"Duruş süresi tek vardiya sınırı olan {MaxDowntimeMinutes} dakikayı aşamaz.";
        if (owner.Length is < 2 or > 100)
            return "Sorumlu adı en az 2 karakter olmalıdır.";
        return null;
    }

    /// <summary>Boşsa varsayılan; doluysa listedeki karşılığı (büyük/küçük harf duyarsız); listede yoksa null.</summary>
    private static string? Pick(string? value, string fallback, IEnumerable<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var n = ListFilter.Normalize(value);
        return allowed.FirstOrDefault(a => ListFilter.Normalize(a) == n);
    }

    private static string AuditModule(string category) => category == CategoryTask ? "Vardiya Görevleri" : "Duruş / Fire";
}
