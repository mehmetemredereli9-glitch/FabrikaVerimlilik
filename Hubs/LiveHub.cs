using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace FabrikaVerimlilik.Hubs;

/// <summary>
/// Canlı güncelleme kanalı (SignalR). Yalnızca oturum açmış kullanıcılar bağlanır; istemciden sunucuya
/// çağrılabilen bir metot yoktur, kanal tek yönlüdür (sunucu → ekran). Yönetici ve mühendisler ayrıca
/// "managers" grubuna alınır: kilit açma gibi yönetim olaylarını yalnızca onlar görür.
/// </summary>
[Authorize]
public sealed class LiveHub : Hub
{
    public const string Path = "/hubs/live";
    public const string ClientMethod = "update";

    public override async Task OnConnectedAsync()
    {
        if (Context.User?.IsInRole(AppRoles.Admin) == true || Context.User?.IsInRole(AppRoles.Engineer) == true)
            await Groups.AddToGroupAsync(Context.ConnectionId, LiveAudience.Managers);
        await base.OnConnectedAsync();
    }
}
