using System.Globalization;
using System.Linq.Expressions;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Liste ekranlarının ortak arama / filtre / sayfalama kuralları. Hepsi IQueryable üzerinde kurulur, yani
/// SQL'e gider. Karşılaştırmalar Türkçe kurallarla yapılır ("İzin" ile "izin" eşleşir).
/// </summary>
public static class ListFilter
{
    private static readonly CultureInfo Tr = new("tr-TR");

    /// <summary><see cref="Normalize"/> metodunun SQLite'taki adı (AppDbContext kaydeder).</summary>
    public const string SqlFunction = "tr_norm";

    public const int PageSize = 50;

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
    public static IQueryable<T> Search<T>(this IQueryable<T> source, string? term, params Expression<Func<T, string?>>[] fields)
    {
        if (string.IsNullOrWhiteSpace(term))
            return source;

        var q = Normalize(term);
        Expression<Func<string?, bool>> matches = value => Normalize(value).Contains(q);
        var row = Expression.Parameter(typeof(T), "row");
        var body = fields
            .Select(field => (Expression)Expression.Invoke(matches, Expression.Invoke(field, row)))
            .Aggregate(Expression.OrElse);
        return source.Where(Expression.Lambda<Func<T, bool>>(body, row));
    }

    /// <summary>Eşitlik filtresi ("Tümü" ya da boşsa uygulanmaz).</summary>
    public static IQueryable<T> WhereEquals<T>(this IQueryable<T> source, string? value, Expression<Func<T, string?>> field)
    {
        if (IsAll(value))
            return source;

        var v = Normalize(value);
        Expression<Func<string?, bool>> matches = text => Normalize(text) == v;
        var row = field.Parameters[0];
        return source.Where(Expression.Lambda<Func<T, bool>>(Expression.Invoke(matches, field.Body), row));
    }

    /// <summary>Sorgunun yalnızca istenen sayfasını çeker. Aralık dışı numara ilk / son sayfaya çekilir.</summary>
    public static (List<T> Items, PageInfo Page) ToPage<T>(this IQueryable<T> source, int page)
    {
        var total = source.Count();
        var pages = Math.Max(1, (total + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 1, pages);
        return (source.Skip((page - 1) * PageSize).Take(PageSize).ToList(), new PageInfo(page, pages, total));
    }
}

/// <summary>Sayfalama çubuğunun (_Pager) gösterdiği bilgi.</summary>
public sealed record PageInfo(int Page, int TotalPages, int TotalCount);
