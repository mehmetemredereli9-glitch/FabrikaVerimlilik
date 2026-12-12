using System.Security.Cryptography;
using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// Uygulamadaki tek rol seti. Rol adları kodun her yerinde bu sabitlerden okunur,
/// böylece "Yonetici" / "Admin" gibi farklı yazımlar bir daha oluşmaz.
/// </summary>
public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Engineer = "Engineer";
    public const string Worker = "Worker";

    // [Authorize(Roles = ...)] virgülle ayrılmış liste bekler.
    public const string AdminOrEngineer = Admin + "," + Engineer;
}

/// <summary>Giriş cookie'sine yazdığımız özel claim adları.</summary>
public static class AppClaims
{
    public const string RoleTitle = "RoleTitle";
    public const string Sicil = "Sicil";
    public const string Department = "Department";
    public const string MustChangePassword = "MustChangePassword";
    public const string SecurityStamp = "SecurityStamp";
    public const string MustSetupMfa = "MustSetupMfa";
}

/// <summary>Doğrulaması başarılı olmuş kullanıcının oturuma yazılacak bilgileri.</summary>
public sealed record AuthenticatedUser(
    string UserName,
    string FullName,
    string RoleCode,
    string RoleLabel,
    bool MustChangePassword,
    string SecurityStamp,
    string? EmployeeCode,
    string? Department)
{
    public bool MfaEnabled { get; init; }
}

public enum LoginStatus
{
    Success,
    InvalidCredentials,
    LockedOut,
    /// <summary>Şifre doğru; hesapta iki adımlı doğrulama açık, kod bekleniyor.</summary>
    MfaRequired
}

public sealed record LoginResult(LoginStatus Status, AuthenticatedUser? User = null, DateTimeOffset? LockoutEnd = null);

/// <summary>
/// SystemUsers tablosuna karşı kimlik doğrulama, hesap kilitleme ve şifre değiştirme.
/// Şifreler ASP.NET Core'un PasswordHasher'ı (PBKDF2 + rastgele salt) ile saklanır.
/// Eski sürümden kalan tuzsuz SHA-256 hash'ler, kullanıcı ilk doğru girişini yaptığında
/// otomatik olarak yeni formata yükseltilir.
/// </summary>
public sealed class UserAuthService
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private static readonly PasswordHasher<string> Hasher = new();

    /// <summary>
    /// Olmayan / pasif / kilitli hesapta da aynı süre harcansın diye doğrulanan sahte hash. Aksi halde gerçek
    /// hesaplar PBKDF2 yüzünden belirgin biçimde geç cevap verir ve kullanıcı adları yanıt süresinden anlaşılır.
    /// </summary>
    private static readonly string TimingDummyHash = Hasher.HashPassword("-", Guid.NewGuid().ToString());

    private static void SpendEqualTime(string password) => Hasher.VerifyHashedPassword("-", TimingDummyHash, password);

    private readonly AppDbContext _db;
    private readonly ILogger<UserAuthService> _logger;
    private readonly TimeProvider _clock;
    private readonly AppMetrics? _metrics;

    public UserAuthService(AppDbContext db, ILogger<UserAuthService> logger, TimeProvider? clock = null, AppMetrics? metrics = null)
    {
        _db = db;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
        _metrics = metrics;
    }

    /// <summary>Yeni şifre hash'i üretir (seed verisi ve şifre değiştirme için).</summary>
    public static string HashPassword(string userName, string password) => Hasher.HashPassword(userName, password);

    // ----------------------------------------------------------------------------------
    // Giriş
    // ----------------------------------------------------------------------------------

    public async Task<LoginResult> ValidateCredentialsAsync(string? userName, string? password)
    {
        var result = await ValidateCredentialsCoreAsync(userName, password);
        _metrics?.Login(result.Status switch
        {
            LoginStatus.Success or LoginStatus.MfaRequired => "success",
            LoginStatus.LockedOut => "locked_out",
            _ => "invalid"
        });
        return result;
    }

    private async Task<LoginResult> ValidateCredentialsCoreAsync(string? userName, string? password)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password))
            return new LoginResult(LoginStatus.InvalidCredentials);

        var user = await FindUserAsync(userName);
        // Bağlı personel kartı pasife alınmışsa (işten ayrılan çalışan) hesap da giriş yapamaz.
        if (user is null || !user.IsActive || user.Employee is { IsActive: false })
        {
            SpendEqualTime(password);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        // Hesap kilitliyse şifre DOĞRU olsa bile kontrol etmiyoruz;
        // aksi halde saldırgan kilit süresince denemeye devam edebilirdi.
        if (user.LockoutEndUtc is { } lockoutEnd && lockoutEnd > _clock.GetUtcNow())
        {
            SpendEqualTime(password);
            return new LoginResult(LoginStatus.LockedOut, LockoutEnd: lockoutEnd);
        }

        if (!VerifyAndUpgrade(user, password))
            return await RegisterFailedAttemptAsync(user);

        // MFA açıksa sayaç burada sıfırlanmaz: şifreyi bilen biri yeniden girerek kod deneme hakkını tazeleyemesin.
        if (user.TotpSecret is not null)
        {
            await _db.SaveChangesAsync();
            return new LoginResult(LoginStatus.MfaRequired, ToAuthenticatedUser(user));
        }

        // Başarılı giriş: sayaç ve kilit sıfırlanır.
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        await _db.SaveChangesAsync();

        return new LoginResult(LoginStatus.Success, ToAuthenticatedUser(user));
    }

    private async Task<LoginResult> RegisterFailedAttemptAsync(SystemUser user)
    {
        user.FailedLoginCount++;

        if (user.FailedLoginCount >= MaxFailedAttempts)
        {
            _logger.LogWarning("{User} hesabı {Count} hatalı denemeden sonra kilitlendi.", user.UserName, user.FailedLoginCount);
            user.FailedLoginCount = 0;
            user.LockoutEndUtc = _clock.GetUtcNow().Add(LockoutDuration);
            await _db.SaveChangesAsync();
            return new LoginResult(LoginStatus.LockedOut, LockoutEnd: user.LockoutEndUtc);
        }

        await _db.SaveChangesAsync();
        return new LoginResult(LoginStatus.InvalidCredentials);
    }

    /// <summary>
    /// Şifresiz kullanıcı bulma. Yalnızca geliştirme ortamındaki "hızlı giriş" butonları ve
    /// şifre değiştirdikten sonra oturumu yenilemek için kullanılır.
    /// </summary>
    public async Task<AuthenticatedUser?> FindActiveUserAsync(string userName)
    {
        var user = await FindUserAsync(userName);
        return user is null || !user.IsActive ? null : ToAuthenticatedUser(user) with { MustChangePassword = false };
    }

    // ----------------------------------------------------------------------------------
    // Şifre değiştirme
    // ----------------------------------------------------------------------------------

    /// <summary>Başarılıysa boş liste, değilse kullanıcıya gösterilecek hata mesajları döner.</summary>
    public async Task<List<string>> ChangePasswordAsync(string userName, string? currentPassword, string? newPassword, string? confirmPassword)
    {
        var user = await FindUserAsync(userName);
        if (user is null || !user.IsActive)
            return new List<string> { "Kullanıcı bulunamadı." };

        if (string.IsNullOrEmpty(currentPassword) || !VerifyAndUpgrade(user, currentPassword))
            return new List<string> { "Mevcut şifreniz hatalı." };

        if (newPassword != confirmPassword)
            return new List<string> { "Yeni şifre ile tekrarı aynı değil." };

        var errors = PasswordPolicy.Validate(newPassword, user.UserName);

        if (newPassword == currentPassword)
            errors.Add("Yeni şifre eskisiyle aynı olamaz.");

        if (errors.Count > 0)
            return errors;

        user.PasswordHash = HashPassword(user.UserName, newPassword!);
        user.SecurityStamp = SystemUser.NewSecurityStamp(); // diğer cihazlardaki açık oturumlar düşer
        user.MustChangePassword = false;
        user.PasswordChangedAtUtc = _clock.GetUtcNow();
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        await _db.SaveChangesAsync();

        _logger.LogInformation("{User} şifresini değiştirdi.", user.UserName);
        return new List<string>();
    }

    /// <summary>Oturum içindeki hassas işlemler (MFA aç / kapat) için şifreyi yeniden doğrular.</summary>
    public async Task<bool> CheckPasswordAsync(SystemUser user, string? password)
    {
        if (string.IsNullOrEmpty(password) || !VerifyAndUpgrade(user, password))
            return false;
        await _db.SaveChangesAsync();
        return true;
    }

    // ----------------------------------------------------------------------------------
    // Yardımcılar
    // ----------------------------------------------------------------------------------

    private Task<SystemUser?> FindUserAsync(string userName)
    {
        var key = userName.Trim().ToLowerInvariant();
        return _db.SystemUsers
            .Include(u => u.Employee)
            .FirstOrDefaultAsync(u => u.UserName.ToLower() == key);
    }

    /// <summary>
    /// Şifreyi doğrular; gerekiyorsa hash'i güncel formata yükseltir (entity üzerinde, kaydetme çağırana ait).
    /// </summary>
    private bool VerifyAndUpgrade(SystemUser user, string password)
    {
        if (IsLegacySha256(user.PasswordHash))
        {
            var legacyHash = Convert.FromHexString(user.PasswordHash);
            var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));

            // Sabit süreli karşılaştırma: zamanlama saldırısıyla hash tahmin edilmesini engeller.
            if (!CryptographicOperations.FixedTimeEquals(legacyHash, providedHash))
                return false;

            user.PasswordHash = HashPassword(user.UserName, password);
            _logger.LogInformation("{User} kullanıcısının şifre hash'i PBKDF2 formatına yükseltildi.", user.UserName);
            return true;
        }

        var result = Hasher.VerifyHashedPassword(user.UserName, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
            return false;

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            user.PasswordHash = HashPassword(user.UserName, password);

        return true;
    }

    // Eski format: 64 karakterlik hex SHA-256. PasswordHasher çıktısı Base64'tür ve bu kalıba uymaz.
    private static bool IsLegacySha256(string hash) =>
        hash.Length == 64 && hash.All(Uri.IsHexDigit);

    private static AuthenticatedUser ToAuthenticatedUser(SystemUser user)
    {
        var role = user.RoleCode?.Trim() switch
        {
            AppRoles.Admin => AppRoles.Admin,
            AppRoles.Engineer => AppRoles.Engineer,
            // Bilinmeyen ya da boş rol en düşük yetkiye düşer, asla Admin'e değil.
            _ => AppRoles.Worker
        };

        var label = string.IsNullOrWhiteSpace(user.RoleLabel) ? role : user.RoleLabel.Trim();
        return new AuthenticatedUser(user.UserName, user.FullName, role, label, user.MustChangePassword,
            user.SecurityStamp, user.Employee?.Code, user.Employee?.TeamName)
        { MfaEnabled = user.TotpSecret is not null };
    }
}
