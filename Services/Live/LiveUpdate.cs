namespace FabrikaVerimlilik.Services;

/// <summary>Canlı bildirimin kime gideceği.</summary>
public static class LiveAudience
{
    /// <summary>Oturum açmış herkes (kapanış, duruş / fire gibi sahadaki herkesi ilgilendiren olaylar).</summary>
    public const string Everyone = "all";

    /// <summary>Yalnızca yönetici ve mühendisler (kilit açma, kayıt silme gibi yönetim olayları).</summary>
    public const string Managers = "managers";
}

/// <summary>
/// Ekranlara anlık gönderilen olay. Kind: closure / closure-lock / loss / task.
/// Severity Bootstrap renk adıdır (success, warning, danger, info); ekranda bildirimin rengini belirler.
/// </summary>
public sealed record LiveUpdate(string Kind, string Title, string Detail, string? LineCode, string Audience, string Severity);

/// <summary>Olayları açık ekranlara iletir. Uygulamada SignalR; testlerde sahte uygulama kullanılır.</summary>
public interface ILiveUpdatePublisher
{
    Task PublishAsync(IReadOnlyList<LiveUpdate> updates, CancellationToken cancellationToken = default);
}
