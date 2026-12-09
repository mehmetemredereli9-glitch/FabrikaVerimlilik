namespace FabrikaVerimlilik.Services;

/// <summary>
/// Formların ortak giriş kuralları tek yerde: kod / ad uzunlukları ve temizleme. Controller'lar ve servisler aynı
/// sınırları ve aynı mesaj kalıbını kullanır; bir sınır değişirse tek satır değişir. Kurala özgü kontroller
/// (tarih aralığı, benzersizlik, rol) ilgili serviste kalır.
/// </summary>
public static class InputRules
{
    public const int CodeMin = 2;
    public const int CodeMax = 24;
    public const int NameMin = 3;
    public const int NameMax = 100;
    public const int NoteMax = 1000;

    /// <summary>Kodlar boşluksuz ve büyük harfle saklanır (HAT-01, OP-105).</summary>
    public static string Code(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    public static string Text(string? value) => (value ?? string.Empty).Trim();

    /// <summary>Boşsa varsayılan değer.</summary>
    public static string TextOr(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    public static string? Length(string value, string label, int min, int max) =>
        value.Length < min || value.Length > max ? $"{label} {min} ile {max} karakter arasında olmalıdır." : null;

    public static string? CodeRule(string code, string label, int min = CodeMin) => Length(code, label, min, CodeMax);

    public static string? NameRule(string name, string label, int min = NameMin) => Length(name, label, min, NameMax);

    /// <summary>İlk hata mesajı; hepsi geçerliyse null.</summary>
    public static string? First(params string?[] errors) => errors.FirstOrDefault(e => e is not null);
}
