using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Controllers;

/// <summary>
/// Portal modül controller'larının ortak tabanı: veritabanı, denetim izi ve ortak yardımcılar.
///
/// Eskiden tüm Portal ekranları 2.000 satırlık tek bir PortalController'daydı. Artık her iş alanı
/// kendi controller'ında; adresler değişmesin diye hepsi [Route("Portal/[action]")] kullanır
/// (örn. /Portal/Personnel, /Portal/CloseShift). Ekranlar Views/Portal klasöründe kalır
/// (Program.cs'de görünüm arama yoluna eklendi).
///
/// Soyut (abstract) olduğu için kendisi bir controller değildir; buradaki yardımcılar
/// "protected" olduğu için dışarıdan adres olarak çağrılamaz.
/// </summary>
public abstract class PortalControllerBase : Controller
{
    protected readonly AppDbContext _db;
    protected readonly AuditTrail _audit;

    protected PortalControllerBase(AppDbContext db, AuditTrail audit)
    {
        _db = db;
        _audit = audit;
    }

    /// <summary>
    /// Formdan gelen "geri dönülecek sayfa" adına göre yönlendirme. Sayfa başka bir modül
    /// controller'ında olabileceği için doğru controller bu tablodan bulunur. Tablo aynı zamanda
    /// beyaz liste görevi görür: tanınmayan bir değer gelirse varsayılan sayfaya gidilir.
    /// </summary>
    private static readonly Dictionary<string, string> PortalPages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Attendance"] = "Attendance",
        ["LateArrivals"] = "Attendance",
        ["Locations"] = "Facilities",
        ["Branches"] = "Facilities",
        ["Stations"] = "Facilities",
        ["Personnel"] = "Personnel",
        ["Teams"] = "Personnel",
        ["WorkSchedules"] = "WorkSchedules",
        ["OvertimeRules"] = "WorkSchedules",
        ["Timesheet"] = "Payroll",
        ["Payroll"] = "Payroll",
        ["Tasks"] = "Operations",
        ["DowntimeAnalysis"] = "Operations",
        ["LeaveRequests"] = "Leave",
        ["LeaveBalances"] = "Leave",
        ["ShiftClosures"] = "ShiftClosures",
        ["MasterCodes"] = "Administration",
        ["Settings"] = "Administration",
        ["UserGuide"] = "Administration",
        ["Support"] = "Administration",
        ["AuditLogs"] = "Administration",
    };

    protected IActionResult RedirectToPortalAction(string? page, string fallback = "DowntimeAnalysis")
    {
        var target = !string.IsNullOrWhiteSpace(page) && PortalPages.ContainsKey(page.Trim()) ? page.Trim() : fallback;
        var key = PortalPages.Keys.First(k => string.Equals(k, target, StringComparison.OrdinalIgnoreCase));
        return RedirectToAction(key, PortalPages[key]);
    }

    /// <summary>Denetim izine kayıt ekler (kaydetme, çağıran action'ın SaveChanges'ına aittir).</summary>
    protected void LogAudit(string module, string action, string detail) =>
        _audit.Add(AuditActor.From(User), module, action, detail);

    /// <summary>Admin ya da Engineer olmayan kullanıcı (operatör / saha personeli).</summary>
    protected bool IsWorker => !User.IsInRole(AppRoles.Admin) && !User.IsInRole(AppRoles.Engineer);

    /// <summary>Oturumdaki kullanıcının bağlı olduğu personel kartının sicili; bağlı değilse null.</summary>
    protected string? CurrentEmployeeCode()
    {
        var code = User.FindFirst(AppClaims.Sicil)?.Value;
        return string.IsNullOrWhiteSpace(code) || code == "-" ? null : code;
    }

    /// <summary>Denetim izi ve kayıtlarda kullanılan "Ad Soyad (Sicil)" biçimi.</summary>
    protected string CurrentActor() => AuditActor.From(User).DisplayName;

    protected static readonly System.Globalization.CultureInfo TrCulture = new("tr-TR");

    protected static string Normalize(string? value) => ListFilter.Normalize(value);

    protected static bool IsAll(string? value) => ListFilter.IsAll(value);

    private List<string>? _activeLineCodes;

    /// <summary>Kayıt formlarındaki hat seçimleri için aktif hatlar her sayfaya verilir.</summary>
    public override void OnActionExecuted(ActionExecutedContext context)
    {
        if (context.Result is ViewResult)
            ViewData["ActiveLines"] = ActiveLineCodes();
        base.OnActionExecuted(context);
    }

    /// <summary>Aktif üretim hatları (tek kaynak: ProductionLines). İstek başına bir kez okunur.</summary>
    protected List<string> ActiveLineCodes() => _activeLineCodes ??= ProductionLineCatalog.ActiveCodes(_db);

    /// <summary>Formda hat seçilmemişse kullanılacak hat: ilk aktif hat.</summary>
    protected string DefaultLineCode() => ActiveLineCodes().FirstOrDefault() ?? ProductionLineCatalog.FallbackLineCode;

    /// <summary>Boşsa varsayılan hatta düşer, değilse büyük harfe çevirir.</summary>
    protected string CleanLineCode(string? lineCode) =>
        string.IsNullOrWhiteSpace(lineCode) ? DefaultLineCode() : ProductionLineCatalog.Normalize(lineCode);
}
