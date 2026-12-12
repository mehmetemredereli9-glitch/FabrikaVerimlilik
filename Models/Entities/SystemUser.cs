namespace FabrikaVerimlilik.Models.Entities;

/// <summary>Uygulamaya giriş yapabilen kullanıcı hesabı.</summary>
public class SystemUser
{
    public int Id { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;

    /// <summary>Admin / Engineer / Worker (AppRoles sabitleri).</summary>
    public string RoleCode { get; set; } = string.Empty;

    /// <summary>Ekranda görünen unvan, örn. "Vardiya Mühendisi".</summary>
    public string RoleLabel { get; set; } = string.Empty;

    /// <summary>PasswordHasher (PBKDF2) çıktısı. Şifrenin kendisi hiçbir yerde saklanmaz.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    // Hesap kilitleme
    public int FailedLoginCount { get; set; }
    public DateTimeOffset? LockoutEndUtc { get; set; }

    // Şifre yaşam döngüsü
    public bool MustChangePassword { get; set; } = true;
    public DateTimeOffset? PasswordChangedAtUtc { get; set; }

    /// <summary>
    /// Hesabın bağlı olduğu personel kartı. Sicil, bölüm ve "kendi kaydı" kontrolleri buradan gelir.
    /// Eskiden kullanıcı ile personel "ad soyad" metni eşleştirilerek bağlanıyordu.
    /// </summary>
    public int? EmployeeId { get; set; }
    public EmployeeRecord? Employee { get; set; }

    /// <summary>
    /// Güvenlik damgası. Şifre, rol ya da aktiflik değiştiğinde yenilenir; giriş cookie'sindeki
    /// damga veritabanındakiyle uyuşmazsa oturum geçersiz sayılır. Böylece örneğin pasife alınan
    /// bir kullanıcının açık oturumu, cookie süresinin dolmasını beklemeden anında düşer.
    /// (ASP.NET Core Identity'deki SecurityStamp ile aynı fikir.)
    /// </summary>
    public string SecurityStamp { get; set; } = NewSecurityStamp();

    /// <summary>İki adımlı doğrulama anahtarı (şifreli). Null: MFA kapalı.</summary>
    public string? TotpSecret { get; set; }

    /// <summary>Kullanılmamış kurtarma kodlarının SHA-256 özetleri (";" ayraçlı).</summary>
    public string? RecoveryCodes { get; set; }

    /// <summary>Kabul edilen son TOTP zaman adımı; aynı kod ikinci kez geçmez.</summary>
    public long LastTotpStep { get; set; }

    public static string NewSecurityStamp() => Guid.NewGuid().ToString("N");
}
