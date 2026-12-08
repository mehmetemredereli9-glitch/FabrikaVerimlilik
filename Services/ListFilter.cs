using System.Globalization;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Liste ekranlarının ortak arama / filtre kuralları. Eskiden her ekranda aynı if bloğu kopyalanmıştı;
/// artık tek yerde ve birim testli. Karşılaştırmalar Türkçe kurallarla yapılır ("İzin" ile "izin" eşleşir).
/// </summary>
public static class ListFilter
{
    private static readonly CultureInfo Tr = new("tr-TR");

    /// <summary>Karşılaştırma için normalleştirilmiş değer: boşluklar kırpılır, Türkçe küçük harfe çevrilir.</summary>
    public static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLower(Tr);

    /// <summary>Filtre değeri boşsa ya da "Tümü" seçiliyse filtre uygulanmaz.</summary>
    public static bool IsAll(string? value)
    {
        var n = Normalize(value);
        return n.Length == 0 || n == "tümü" || n == "tumu";
    }

    /// <summary>Ekranda seçili filtre değeri (boşsa "Tümü").</summary>
    public static string Selected(string? value) => string.IsNullOrWhiteSpace(value) ? "Tümü" : value.Trim();

    /// <summary>Metin araması: verilen alanlardan herhangi biri aranan ifadeyi içeriyorsa kayıt kalır.</summary>
    public static IEnumerable<T> Search<T>(this IEnumerable<T> source, string? term, params Func<T, string?>[] fields)
    {
        if (string.IsNullOrWhiteSpace(term))
            return source;

        var q = Normalize(term);
        return source.Where(item => fields.Any(f => Normalize(f(item)).Contains(q, StringComparison.Ordinal)));
    }

    /// <summary>Eşitlik filtresi ("Tümü" ya da boşsa uygulanmaz).</summary>
    public static IEnumerable<T> WhereEquals<T>(this IEnumerable<T> source, string? value, Func<T, string?> field)
    {
        if (IsAll(value))
            return source;

        var v = Normalize(value);
        return source.Where(item => Normalize(field(item)) == v);
    }
}
