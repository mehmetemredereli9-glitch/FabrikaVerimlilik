namespace FabrikaVerimlilik.Services;

/// <summary>
/// Duruşun kayıp sınıfı. OEE'de planlı duruş planlanan üretim süresinden düşülür (kayıp değildir); arıza ve
/// malzeme / organizasyon duruşları kullanılabilirlik kaybıdır. MTBF / MTTR yalnızca arızaları sayar: malzeme
/// beklemesi ya da planlı bakım makinenin güvenilirliğini ölçmez.
/// </summary>
public static class LossClasses
{
    public const string Failure = "Arıza";
    public const string Planned = "Planlı";
    public const string Organizational = "Malzeme / Organizasyon";

    public static readonly IReadOnlyList<string> All = new[] { Failure, Planned, Organizational };

    // Neden metnindeki anahtar kelimeler (ListFilter.Normalize: Türkçe küçük harf).
    private static readonly string[] PlannedWords = { "planlı", "bakım", "kurulum", "setup", "kalıp değişim", "model değişim", "ürün değişim", "ayar", "temizlik", "kalibrasyon" };
    private static readonly string[] OrganizationalWords = { "malzeme", "hammadde", "operatör", "personel", "bekleme", "sipariş", "lojistik", "enerji", "elektrik kesintisi", "organizasyon", "iş emri yok" };

    /// <summary>Neden metninden sınıf: önce planlı, sonra malzeme / organizasyon anahtar kelimeleri; hiçbiri yoksa arıza.</summary>
    public static string Classify(string? reason)
    {
        var text = ListFilter.Normalize(reason);
        if (PlannedWords.Any(text.Contains))
            return Planned;
        if (OrganizationalWords.Any(text.Contains))
            return Organizational;
        return Failure;
    }

    /// <summary>Formdan gelen sınıf (büyük / küçük harf duyarsız); boş ya da tanımsızsa null.</summary>
    public static string? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var n = ListFilter.Normalize(value);
        return All.FirstOrDefault(c => ListFilter.Normalize(c) == n);
    }
}
