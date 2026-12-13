namespace FabrikaVerimlilik.Services;

public sealed record DowntimeReason(string Code, string Label, string LossClass, string[] Keywords);

/// <summary>
/// Duruş nedeni kataloğu. Pareto koda göre gruplanır; serbest metin yalnızca nottur.
/// Kodlar veritabanında saklanır: yeniden adlandırılmaz, yalnızca yenisi eklenir.
/// </summary>
public static class DowntimeReasons
{
    public const string Other = "DIGER";

    // Sıra önemlidir: metinden eşlemede ilk uyan kazanır (LossClasses gibi önce planlı, sonra organizasyon).
    public static readonly IReadOnlyList<DowntimeReason> All = new DowntimeReason[]
    {
        new("KALIP_DEGISIM", "Kalıp / model değişimi", LossClasses.Planned, new[] { "kalıp değişim", "model değişim", "ürün değişim", "kurulum", "setup", "ayar" }),
        new("BAKIM", "Planlı bakım", LossClasses.Planned, new[] { "planlı", "bakım", "temizlik", "kalibrasyon" }),
        new("MALZEME", "Malzeme bekleme", LossClasses.Organizational, new[] { "malzeme", "hammadde" }),
        new("OPERATOR", "Operatör eksikliği", LossClasses.Organizational, new[] { "operatör", "personel" }),
        new("ENERJI", "Enerji kesintisi", LossClasses.Organizational, new[] { "enerji", "elektrik kesintisi" }),
        new("KALIP_SIKISMA", "Kalıp sıkışması", LossClasses.Failure, new[] { "kalıp sıkış" }),
        new("SENSOR", "Sensör arızası", LossClasses.Failure, new[] { "sensör" }),
        new("HIDROLIK", "Hidrolik basınç düşük", LossClasses.Failure, new[] { "hidrolik" }),
        new("KONVEYOR", "Konveyör arızası", LossClasses.Failure, new[] { "konveyör" }),
        new("RULMAN", "Rulman arızası", LossClasses.Failure, new[] { "rulman" }),
        new(Other, "Diğer duruş", LossClasses.Failure, Array.Empty<string>())
    };

    public static DowntimeReason? Find(string? code) =>
        All.FirstOrDefault(r => string.Equals(r.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(string? code) => Find(code)?.Label ?? string.Empty;

    /// <summary>Serbest metinden kod (eski kayıtlar, makine ve not). Büyük/küçük harf ve Türkçe karakter farkı yok sayılır.</summary>
    public static string FromText(string? text)
    {
        var folded = Fold(text);
        return All.FirstOrDefault(r => r.Keywords.Any(k => folded.Contains(Fold(k))))?.Code ?? Other;
    }

    private static string Fold(string? text) => ListFilter.Normalize(text)
        .Replace('ç', 'c').Replace('ğ', 'g').Replace('ı', 'i').Replace('ö', 'o').Replace('ş', 's').Replace('ü', 'u');
}
