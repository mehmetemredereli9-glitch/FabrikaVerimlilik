using FabrikaVerimlilik.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace FabrikaVerimlilik.Services;

/// <summary>Olayları SignalR üzerinden açık ekranlara gönderir. Gönderim hatası işlemi bozmaz, yalnızca loglanır.</summary>
public sealed class SignalRLiveUpdatePublisher(IHubContext<LiveHub> hub, ILogger<SignalRLiveUpdatePublisher> logger) : ILiveUpdatePublisher
{
    public async Task PublishAsync(IReadOnlyList<LiveUpdate> updates, CancellationToken cancellationToken = default)
    {
        foreach (var u in updates)
        {
            try
            {
                var target = u.Audience == LiveAudience.Managers ? hub.Clients.Group(LiveAudience.Managers) : hub.Clients.All;
                await target.SendAsync(LiveHub.ClientMethod,
                    new { kind = u.Kind, title = u.Title, detail = u.Detail, line = u.LineCode, severity = u.Severity },
                    cancellationToken);
            }
            catch (Exception ex)
            {
                // Kayıt zaten veritabanına yazıldı; canlı bildirim gidemedi diye kullanıcıya hata gösterilmez.
                logger.LogWarning(ex, "Canlı bildirim gönderilemedi ({Kind})", u.Kind);
            }
        }
    }
}
