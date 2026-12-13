using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>ERP'den gelen iş emri (PUT /api/v1/erp/work-orders/{orderNo} gövdesi).</summary>
public sealed record WorkOrderUpsert(
    string? ProductCode,
    string? ProductName,
    string? LineCode,
    int Quantity,
    DateOnly? DueDate,
    int Revision,
    bool Cancelled = false,
    double? IdealCycleSeconds = null);

public enum WorkOrderUpsertOutcome { Created, Updated, Unchanged, Invalid, Stale, Conflict }

/// <summary>İş emri işleminin sonucu (API bunu HTTP koduna çevirir).</summary>
public sealed record WorkOrderUpsertResult(
    WorkOrderUpsertOutcome Outcome,
    string Message,
    IReadOnlyDictionary<string, string[]>? Errors = null)
{
    public static WorkOrderUpsertResult Invalid(Dictionary<string, string[]> errors) =>
        new(WorkOrderUpsertOutcome.Invalid, "İş emri geçersiz.", errors);
}

/// <summary>İş emrinin ilerlemesi: kilitli kapanışlardan hesaplanır.</summary>
public sealed record WorkOrderProgress(WorkOrder Order, int GoodQuantity, int ScrapQuantity, int Closures)
{
    public int Remaining => Math.Max(0, Order.Quantity - GoodQuantity);

    public double Percent => Order.Quantity <= 0 ? 0 : Math.Min(100, Math.Round(100.0 * GoodQuantity / Order.Quantity, 1));

    /// <summary>İptal / Tamamlandı / Üretimde / Serbest.</summary>
    public string Status =>
        Order.Status == WorkOrderStatus.Cancelled ? WorkOrderStatus.Cancelled
        : GoodQuantity >= Order.Quantity ? WorkOrderStatus.Completed
        : GoodQuantity > 0 || Closures > 0 ? WorkOrderStatus.InProgress
        : WorkOrderStatus.Released;

    public bool IsOpen => Status is WorkOrderStatus.Released or WorkOrderStatus.InProgress;
}

/// <summary>
/// İş emri kuralları:
///  • ERP iş emrini numarasıyla gönderir (PUT = oluştur ya da güncelle). Aynı sürüm tekrar gelirse hiçbir şey
///    değişmez (ağ tekrarlarına dayanıklı); eski sürüm yenisinin üzerine yazamaz (409).
///  • Üretimi başlamış iş emri iptal edilemez, hattı değiştirilemez (409): üretilen adet başka hatta sayılmaz.
///  • İlerleme saklanmaz; o iş emrine bağlı KİLİTLİ kapanışların iyi adedi (üretim - fire) toplanır.
///  • Kapanış, hattın sıradaki açık iş emrine bağlanır: teslim günü en yakın, iptal / tamamlanmış olmayan.
/// </summary>
public sealed partial class WorkOrderService(AppDbContext db, AuditTrail audit, TimeProvider clock)
{
    private const string AuditModule = "ERP Entegrasyonu";
    public static readonly AuditActor ErpActor = new("ERP (entegrasyon)", "Sistem entegrasyonu");

    /// <summary>İş emri numarası: harf / rakam ile başlar; harf, rakam, - _ / . içerir; 3-40 karakter.</summary>
    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9\-_/.]{2,39}$")]
    private static partial Regex OrderNoPattern();

    public static string NormalizeOrderNo(string? orderNo) => (orderNo ?? string.Empty).Trim().ToUpperInvariant();

    public async Task<WorkOrderUpsertResult> UpsertFromErpAsync(string? orderNo, WorkOrderUpsert request, CancellationToken cancellationToken = default)
    {
        var no = NormalizeOrderNo(orderNo);
        var line = ProductionLineCatalog.Normalize(request.LineCode);
        var errors = await ValidateAsync(no, line, request, cancellationToken);
        if (errors.Count > 0)
            return WorkOrderUpsertResult.Invalid(errors);

        var now = clock.UtcNowDateTime();
        var status = request.Cancelled ? WorkOrderStatus.Cancelled : WorkOrderStatus.Released;
        var productCode = InputRules.Code(request.ProductCode);
        var productName = InputRules.Text(request.ProductName);
        var existing = await db.WorkOrders.FirstOrDefaultAsync(w => w.OrderNo == no, cancellationToken);

        if (existing is null)
        {
            db.WorkOrders.Add(new WorkOrder
            {
                OrderNo = no, ProductCode = productCode, ProductName = productName, LineCode = line,
                IdealCycleSeconds = request.IdealCycleSeconds,
                Quantity = request.Quantity, DueDate = request.DueDate!.Value, Status = status, Revision = request.Revision,
                ReceivedAt = now, UpdatedAt = now
            });
            audit.Add(ErpActor, AuditModule, "İş Emri Alındı",
                $"{no} | {productCode} {productName} | {line} | {request.Quantity} adet | Teslim: {request.DueDate:dd.MM.yyyy} | Sürüm {request.Revision}");
            if (await TrySaveAsync(cancellationToken) is { } raced)
                return raced;
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Created, $"{no} iş emri alındı.");
        }

        if (request.Revision < existing.Revision)
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Stale,
                $"{no} için daha yeni bir sürüm ({existing.Revision}) zaten alınmış; sürüm {request.Revision} uygulanmadı.");

        var same = existing.Revision == request.Revision && existing.ProductCode == productCode && existing.ProductName == productName
                   && existing.LineCode == line && existing.Quantity == request.Quantity && existing.DueDate == request.DueDate
                   && existing.Status == status && existing.IdealCycleSeconds == request.IdealCycleSeconds;
        if (same)
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Unchanged, $"{no} zaten güncel (sürüm {existing.Revision}).");
        if (existing.Revision == request.Revision)
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Conflict,
                $"{no} sürüm {request.Revision} farklı içerikle zaten alınmış; değişiklik için sürüm numarasını artırın.");

        var progress = (await ProgressAsync(new[] { existing }, cancellationToken)).Single();
        // Kilidi revizyon için açık olan kapanış da üretimin başladığını gösterir (ilerlemeye sayılmasa da).
        var started = await db.ShiftClosures.AnyAsync(c => c.WorkOrderNo == no, cancellationToken);
        if (started && request.Cancelled && existing.Status != WorkOrderStatus.Cancelled)
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Conflict,
                $"{no} üretime başlamış ({progress.GoodQuantity} adet); iptal edilemez. ERP'de kapatma (teknik tamamlama) kullanın.");
        if (started && existing.LineCode != line)
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Conflict,
                $"{no} {existing.LineCode} hattında üretime başlamış; hattı değiştirilemez.");

        var before = Describe(existing);
        existing.ProductCode = productCode;
        existing.ProductName = productName;
        existing.LineCode = line;
        existing.Quantity = request.Quantity;
        existing.IdealCycleSeconds = request.IdealCycleSeconds;
        existing.DueDate = request.DueDate!.Value;
        existing.Status = status;
        existing.Revision = request.Revision;
        existing.UpdatedAt = now;
        audit.Add(ErpActor, AuditModule, request.Cancelled ? "İş Emri İptal Edildi" : "İş Emri Güncellendi",
            $"{no} | Önceki: {before} → Yeni: {Describe(existing)}");
        if (await TrySaveAsync(cancellationToken) is { } concurrent)
            return concurrent;
        return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Updated, $"{no} iş emri güncellendi (sürüm {request.Revision}).");
    }

    /// <summary>
    /// Kaydeder; aynı iş emri aynı anda iki istekle yazılırsa (iki yeni kayıt ya da iki sürüm) ikincisi 409 alır.
    /// ERP tekrar gönderdiğinde sürüm kuralları doğru sonucu verir (zaten güncel / daha yeni sürüm var).
    /// </summary>
    private async Task<WorkOrderUpsertResult?> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(ex))
        {
            db.ChangeTracker.Clear();
            return new WorkOrderUpsertResult(WorkOrderUpsertOutcome.Conflict,
                "İş emri aynı anda başka bir istekle de güncellendi; isteği tekrar gönderin.");
        }
    }

    private static string Describe(WorkOrder w) =>
        $"{w.ProductCode}, {w.LineCode}, {w.Quantity} adet, {w.DueDate:dd.MM.yyyy}, {w.Status}, sürüm {w.Revision}";

    private async Task<Dictionary<string, string[]>> ValidateAsync(string no, string line, WorkOrderUpsert r, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string field, string message) => errors[field] = new[] { message };

        if (!OrderNoPattern().IsMatch(no))
            Add("orderNo", "İş emri numarası 3-40 karakter olmalı; harf, rakam ve - _ / . içerebilir.");
        if (InputRules.Code(r.ProductCode) is { Length: < 2 or > 40 })
            Add("productCode", "Ürün kodu 2 ile 40 karakter arasında olmalıdır.");
        if (InputRules.Text(r.ProductName) is { Length: < 2 or > 120 })
            Add("productName", "Ürün adı 2 ile 120 karakter arasında olmalıdır.");
        if (r.Quantity is < 1 or > 1_000_000)
            Add("quantity", "Adet 1 ile 1.000.000 arasında olmalıdır.");
        if (r.IdealCycleSeconds is { } cycle && cycle is not (> 0 and <= 3600))
            Add("idealCycleSeconds", "İdeal çevrim süresi 0'dan büyük, en fazla 3600 saniye olmalıdır.");
        if (r.Revision < 0)
            Add("revision", "Sürüm numarası negatif olamaz.");

        var today = clock.FactoryToday();
        if (r.DueDate is not { } due)
            Add("dueDate", "Teslim günü gereklidir.");
        else if (due < today.AddYears(-1) || due > today.AddYears(2))
            Add("dueDate", "Teslim günü bugünden en fazla 1 yıl önce, 2 yıl sonra olabilir.");

        var activeLines = await ProductionLineCatalog.ActiveCodesAsync(db);
        if (!activeLines.Contains(line))
            Add("lineCode", $"'{line}' tanımlı ve aktif bir üretim hattı değil.");
        return errors;
    }

    /// <summary>İş emirlerinin ilerlemesi (kilitli kapanışlardan; tek sorgu).</summary>
    public Task<IReadOnlyList<WorkOrderProgress>> ProgressAsync(IReadOnlyCollection<WorkOrder> orders, CancellationToken cancellationToken = default) =>
        ComputeProgressAsync(db, orders, cancellationToken);

    /// <summary>İş emirlerinin ilerlemesi (kilitli kapanışlardan; tek sorgu).</summary>
    public static async Task<IReadOnlyList<WorkOrderProgress>> ComputeProgressAsync(AppDbContext db, IReadOnlyCollection<WorkOrder> orders,
        CancellationToken cancellationToken = default)
    {
        var numbers = orders.Select(o => o.OrderNo).ToList();
        var totals = await db.ShiftClosures.AsNoTracking()
            .Where(c => c.IsLocked && c.WorkOrderNo != null && numbers.Contains(c.WorkOrderNo!))
            .GroupBy(c => c.WorkOrderNo!)
            .Select(g => new { OrderNo = g.Key, Good = g.Sum(c => c.ProducedUnits - c.ScrapUnits), Scrap = g.Sum(c => c.ScrapUnits), Count = g.Count() })
            .ToDictionaryAsync(x => x.OrderNo, cancellationToken);

        return orders.Select(o => totals.TryGetValue(o.OrderNo, out var t)
                ? new WorkOrderProgress(o, Math.Max(0, t.Good), t.Scrap, t.Count)
                : new WorkOrderProgress(o, 0, 0, 0))
            .ToList();
    }

    public async Task<WorkOrderProgress?> FindAsync(string? orderNo, CancellationToken cancellationToken = default)
    {
        var no = NormalizeOrderNo(orderNo);
        var order = await db.WorkOrders.AsNoTracking().FirstOrDefaultAsync(w => w.OrderNo == no, cancellationToken);
        return order is null ? null : (await ProgressAsync(new[] { order }, cancellationToken)).Single();
    }

    /// <summary>Hattın sıradaki açık iş emri: teslim günü en yakın, iptal ya da tamamlanmış olmayan.</summary>
    public static async Task<WorkOrderProgress?> ActiveForLineAsync(AppDbContext db, string line, CancellationToken cancellationToken = default)
    {
        var candidates = await db.WorkOrders.AsNoTracking()
            .Where(w => w.LineCode == line && w.Status == WorkOrderStatus.Released)
            .OrderBy(w => w.DueDate).ThenBy(w => w.Id)
            .Take(20)
            .ToListAsync(cancellationToken);
        if (candidates.Count == 0)
            return null;

        return (await ComputeProgressAsync(db, candidates, cancellationToken)).FirstOrDefault(p => p.IsOpen);
    }
}
