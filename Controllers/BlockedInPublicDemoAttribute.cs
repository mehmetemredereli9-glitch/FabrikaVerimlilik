using Microsoft.EntityFrameworkCore;
using FabrikaVerimlilik.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace FabrikaVerimlilik.Controllers;

/// <summary>
/// Herkese açık demo sunucusunda (Demo:QuickLogin=true) bir ziyaretçi diğerlerinin demosunu bozmasın:
/// işaretli işlemler çalışmaz. Gerçek kurulumda hiçbir etkisi yoktur.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BlockedInPublicDemoAttribute : ActionFilterAttribute
{
    public const string Message = "Canlı demoda bu işlem kapalı.";

    /// <summary>Yalnızca bir hesaba bağlı personel kartını engeller; diğer kartlar ve kayıt türleri açık kalır.</summary>
    public bool DemoAccountCardsOnly { get; init; }

    /// <summary>Bayrağın okunduğu tek yer. Development ortamı bunu tek başına AÇMAZ.</summary>
    public static bool IsPublicDemo(IConfiguration config) => config.GetValue<bool>("Demo:QuickLogin");

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var services = context.HttpContext.RequestServices;
        if (!IsPublicDemo(services.GetRequiredService<IConfiguration>())
            || (DemoAccountCardsOnly && !await TargetsAccountCardAsync(context, services)))
        {
            await next();
            return;
        }

        var tempData = services.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(context.HttpContext);
        tempData["ErrorMessage"] = Message;
        context.Result = DemoAccountCardsOnly
            ? new RedirectToActionResult("Personnel", "Personnel", null)
            : new RedirectToActionResult("Index", context.Controller is UsersController ? "Users" : "Home", null);
    }

    private static async Task<bool> TargetsAccountCardAsync(ActionExecutingContext context, IServiceProvider services)
    {
        // DeleteRecord her kayıt türünü siler; TogglePersonnel'de "entity" parametresi yoktur.
        if (context.ActionArguments.TryGetValue("entity", out var entity) && (entity as string)?.Trim() != "Personnel")
            return false;

        return context.ActionArguments.TryGetValue("id", out var value) && value is int id
            && await services.GetRequiredService<AppDbContext>().SystemUsers.AnyAsync(u => u.EmployeeId == id, context.HttpContext.RequestAborted);
    }
}
