namespace FabrikaVerimlilik.Services;

/// <summary>
/// Şifre kuralları tek bir yerde. Kural değişirse sadece burası değişir.
/// Güncel öneriler (NIST SP 800-63B) uzunluğu karmaşıklıktan daha önemli sayar;
/// bu yüzden "özel karakter zorunlu" gibi kullanıcıyı zorlayan kurallar koymuyoruz.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    // Sık kullanılan ve kuralları geçse bile tahmin edilmesi çok kolay şifreler.
    private static readonly HashSet<string> CommonPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "12345678", "123456789", "1234567890", "password1", "qwerty123",
        "sifre123", "parola123", "abc12345", "fabrika1", "admin123"
    };

    public static IReadOnlyList<string> Describe() => new[]
    {
        $"En az {MinLength} karakter",
        "En az bir harf ve bir rakam",
        "Kullanıcı adınızı içermemeli",
        "Çok yaygın şifrelerden biri olmamalı"
    };

    public static List<string> Validate(string? password, string userName)
    {
        var errors = new List<string>();
        password ??= string.Empty;

        if (password.Length < MinLength)
            errors.Add($"Şifre en az {MinLength} karakter olmalı.");

        if (password.Length > MaxLength)
            errors.Add($"Şifre en fazla {MaxLength} karakter olabilir.");

        if (!password.Any(char.IsLetter) || !password.Any(char.IsDigit))
            errors.Add("Şifre en az bir harf ve bir rakam içermeli.");

        // "selin.dogan" için hem tamamı hem de "selin" / "dogan" parçaları kontrol edilir.
        var nameParts = userName.ToLowerInvariant()
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Append(userName.ToLowerInvariant())
            .Where(p => p.Length >= 3);

        if (nameParts.Any(p => password.Contains(p, StringComparison.OrdinalIgnoreCase)))
            errors.Add("Şifre kullanıcı adınızı içermemeli.");

        if (CommonPasswords.Contains(password))
            errors.Add("Bu şifre çok yaygın, daha tahmin edilmesi zor bir şifre seçin.");

        return errors;
    }
}
