using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

public sealed record UserListItem(
    int Id,
    string UserName,
    string FullName,
    string RoleCode,
    string RoleLabel,
    bool IsActive,
    bool IsLockedOut,
    bool MustChangePassword,
    int? EmployeeId,
    string? EmployeeCode,
    string? EmployeeName)
{
    public bool MfaEnabled { get; init; }
}

public sealed record EmployeeOption(int Id, string Code, string FullName);

/// <summary>İşlem sonucu. Geçici şifre yalnızca oluşturma ve sıfırlamada döner ve bir kez gösterilir.</summary>
public sealed record UserCommandResult(bool Success, string Message, string? TemporaryPassword = null)
{
    public static UserCommandResult Ok(string message, string? temporaryPassword = null) => new(true, message, temporaryPassword);
    public static UserCommandResult Fail(string message) => new(false, message);
}

/// <summary>
/// Kullanıcı hesapları: oluşturma, rol / personel bağlama, aktif-pasif, kilit açma, şifre sıfırlama.
///
/// Kurallar:
///  • Kullanıcı adı küçük harf, rakam ve . _ - içerir (3-50 karakter) ve benzersizdir.
///  • Bir personel kartı en fazla bir hesaba bağlanır.
///  • Son aktif Admin pasife alınamaz ve rolü düşürülemez (sistem yöneticisiz kalmasın).
///  • Kimse kendi hesabını pasife alamaz.
///  • Rol değişikliği, pasife alma ve şifre sıfırlama güvenlik damgasını yeniler:
///    kullanıcının açık oturumu anında düşer.
///  • Yeni hesap ve sıfırlanan şifre için rastgele geçici şifre üretilir; ilk girişte değiştirilmesi zorunludur.
/// </summary>
public sealed partial class UserManagementService
{
    public static readonly string[] Roles = { AppRoles.Admin, AppRoles.Engineer, AppRoles.Worker };

    private const string AuditModule = "Kullanıcı Yönetimi";

    private readonly AppDbContext _db;
    private readonly AuditTrail _audit;
    private readonly TimeProvider _clock;

    public UserManagementService(AppDbContext db, AuditTrail audit, TimeProvider? clock = null)
    {
        _db = db;
        _audit = audit;
        _clock = clock ?? TimeProvider.System;
    }

    public static string DefaultRoleLabel(string role) => role switch
    {
        AppRoles.Admin => "Fabrika Müdürü / Admin",
        AppRoles.Engineer => "Vardiya Mühendisi",
        _ => "Hat Operatörü"
    };

    // ----------------------------------------------------------------------------------
    // Okuma
    // ----------------------------------------------------------------------------------

    public async Task<List<UserListItem>> ListAsync()
    {
        var now = _clock.GetUtcNow();
        var users = await _db.SystemUsers.AsNoTracking().Include(u => u.Employee).OrderBy(u => u.UserName).ToListAsync();
        return users.Select(u => new UserListItem(
                u.Id, u.UserName, u.FullName, u.RoleCode, u.RoleLabel, u.IsActive,
                u.LockoutEndUtc is { } end && end > now,
                u.MustChangePassword, u.EmployeeId, u.Employee?.Code, u.Employee?.FullName) { MfaEnabled = u.TotpSecret != null })
            .ToList();
    }

    public async Task<UserListItem?> FindAsync(int id) => (await ListAsync()).FirstOrDefault(u => u.Id == id);

    /// <summary>Henüz bir hesaba bağlı olmayan personel kartları (+ düzenlenen hesabın kendi kartı).</summary>
    public async Task<List<EmployeeOption>> AvailableEmployeesAsync(int? includeEmployeeId = null)
    {
        var linked = await _db.SystemUsers.Where(u => u.EmployeeId != null).Select(u => u.EmployeeId!.Value).ToListAsync();
        return await _db.EmployeeRecords.AsNoTracking()
            .Where(e => e.IsActive && (!linked.Contains(e.Id) || e.Id == includeEmployeeId))
            .OrderBy(e => e.Code)
            .Select(e => new EmployeeOption(e.Id, e.Code, e.FullName))
            .ToListAsync();
    }

    // ----------------------------------------------------------------------------------
    // Komutlar
    // ----------------------------------------------------------------------------------

    public async Task<UserCommandResult> CreateAsync(string? userName, string? fullName, string? role, string? roleLabel, int? employeeId, AuditActor actor)
    {
        var name = (userName ?? string.Empty).Trim().ToLowerInvariant();
        if (!UserNamePattern().IsMatch(name))
            return UserCommandResult.Fail("Kullanıcı adı 3-50 karakter olmalı; yalnızca küçük harf, rakam, nokta, alt çizgi ve tire içerebilir (örn. ayse.yilmaz).");

        if (await _db.SystemUsers.AnyAsync(u => u.UserName.ToLower() == name))
            return UserCommandResult.Fail($"'{name}' kullanıcı adı zaten kullanılıyor.");

        if (!Roles.Contains(role))
            return UserCommandResult.Fail("Geçersiz rol.");

        var (employee, employeeError) = await ResolveEmployeeAsync(employeeId, exceptUserId: null);
        if (employeeError is not null)
            return UserCommandResult.Fail(employeeError);

        var displayName = string.IsNullOrWhiteSpace(fullName) ? employee?.FullName : fullName.Trim();
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Length > 100)
            return UserCommandResult.Fail("Ad soyad girin ya da bir personel kartı seçin.");

        var temporaryPassword = GenerateTemporaryPassword();
        var user = new SystemUser
        {
            UserName = name,
            FullName = displayName,
            RoleCode = role!,
            RoleLabel = string.IsNullOrWhiteSpace(roleLabel) ? DefaultRoleLabel(role!) : roleLabel.Trim(),
            PasswordHash = UserAuthService.HashPassword(name, temporaryPassword),
            IsActive = true,
            MustChangePassword = true,
            EmployeeId = employee?.Id
        };

        _db.SystemUsers.Add(user);
        _audit.Add(actor, AuditModule, "Kullanıcı Oluşturuldu",
            $"{name} ({displayName}) | Rol: {user.RoleCode}{(employee is null ? string.Empty : $" | Personel: {employee.Code}")}");
        await _db.SaveChangesAsync();

        return UserCommandResult.Ok($"{name} hesabı oluşturuldu. Geçici şifreyi kullanıcıya iletin; ilk girişte değiştirmesi istenecek.", temporaryPassword);
    }

    /// <summary>Hesabın adını, rolünü ve bağlı personelini günceller; rol ya da personel bağı değişirse açık oturumları sonlandırılır.</summary>
    /// <param name="id">Güncellenecek hesabın kimliği.</param>
    /// <param name="fullName">Yeni görünen ad.</param>
    /// <param name="role">Yeni rol kodu (Admin, Engineer, Worker).</param>
    /// <param name="roleLabel">Rolün ekranda görünen adı.</param>
    /// <param name="employeeId">Bağlanacak personel kaydı; null ise bağ kaldırılır.</param>
    /// <param name="actor">İşlemi yapan kullanıcı (denetim kaydı için).</param>
    /// <param name="currentUserName">İşlemi yapan kullanıcının kullanıcı adı (kendi hesabını düzenleme kuralı için).</param>
    public async Task<UserCommandResult> UpdateAsync(int id, string? fullName, string? role, string? roleLabel, int? employeeId,
        AuditActor actor, string? currentUserName = null)
    {
        var user = await _db.SystemUsers.FindAsync(id);
        if (user is null)
            return UserCommandResult.Fail("Kullanıcı bulunamadı.");

        // Dört göz ilkesi kişiyi sicilinden tanır: kendi hesabını başka bir karta bağlayan yönetici,
        // kendi bordrosunu "başkasınınmış gibi" onaylayabilirdi. Kendi bağlantını başka bir yönetici değiştirir.
        var isSelf = currentUserName is not null && string.Equals(user.UserName, currentUserName, StringComparison.OrdinalIgnoreCase);
        if (isSelf && user.EmployeeId != employeeId)
            return UserCommandResult.Fail("Kendi hesabınızın personel kartı bağlantısını değiştiremezsiniz; başka bir yönetici değiştirmelidir.");

        if (!Roles.Contains(role))
            return UserCommandResult.Fail("Geçersiz rol.");

        if (user.RoleCode == AppRoles.Admin && role != AppRoles.Admin && user.IsActive && await ActiveAdminCountAsync() <= 1)
            return UserCommandResult.Fail("Sistemdeki son aktif Admin'in rolü değiştirilemez. Önce başka bir Admin atayın.");

        var (employee, employeeError) = await ResolveEmployeeAsync(employeeId, exceptUserId: user.Id);
        if (employeeError is not null)
            return UserCommandResult.Fail(employeeError);

        var cleanName = string.IsNullOrWhiteSpace(fullName) ? user.FullName : fullName.Trim();
        if (cleanName.Length > 100)
            return UserCommandResult.Fail("Ad soyad en fazla 100 karakter olabilir.");

        var changes = new List<string>();
        if (user.RoleCode != role) changes.Add($"Rol: {user.RoleCode} → {role}");
        if (user.EmployeeId != employee?.Id) changes.Add($"Personel: {(employee?.Code ?? "-")}");
        if (user.FullName != cleanName) changes.Add($"Ad: {user.FullName} → {cleanName}");

        // Rol ya da bağlı personel kartı değiştiyse oturumdaki claim'ler (rol, sicil) eskimiştir.
        var sessionInvalidated = user.RoleCode != role || user.EmployeeId != employee?.Id;
        user.RoleCode = role!;
        user.RoleLabel = string.IsNullOrWhiteSpace(roleLabel) ? DefaultRoleLabel(role!) : roleLabel.Trim();
        user.EmployeeId = employee?.Id;
        user.FullName = cleanName;

        // Eski yetki / eski sicille açık kalan oturum düşürülür.
        if (sessionInvalidated)
            user.SecurityStamp = SystemUser.NewSecurityStamp();

        _audit.Add(actor, AuditModule, "Kullanıcı Güncellendi", $"{user.UserName} | {(changes.Count > 0 ? string.Join(" | ", changes) : "unvan güncellendi")}");
        await _db.SaveChangesAsync();
        return UserCommandResult.Ok($"{user.UserName} güncellendi.{(sessionInvalidated ? " Kullanıcının açık oturumu sonlandırıldı." : string.Empty)}");
    }

    public async Task<UserCommandResult> SetActiveAsync(int id, bool isActive, AuditActor actor, string currentUserName)
    {
        var user = await _db.SystemUsers.FindAsync(id);
        if (user is null)
            return UserCommandResult.Fail("Kullanıcı bulunamadı.");

        if (!isActive && string.Equals(user.UserName, currentUserName, StringComparison.OrdinalIgnoreCase))
            return UserCommandResult.Fail("Kendi hesabınızı pasife alamazsınız.");

        if (!isActive && user.RoleCode == AppRoles.Admin && user.IsActive && await ActiveAdminCountAsync() <= 1)
            return UserCommandResult.Fail("Sistemdeki son aktif Admin pasife alınamaz.");

        if (user.IsActive == isActive)
            return UserCommandResult.Ok($"{user.UserName} zaten {(isActive ? "aktif" : "pasif")}.");

        user.IsActive = isActive;
        user.SecurityStamp = SystemUser.NewSecurityStamp();
        _audit.Add(actor, AuditModule, isActive ? "Kullanıcı Aktifleştirildi" : "Kullanıcı Pasife Alındı", user.UserName);
        await _db.SaveChangesAsync();

        return UserCommandResult.Ok(isActive
            ? $"{user.UserName} aktifleştirildi."
            : $"{user.UserName} pasife alındı ve açık oturumu sonlandırıldı.");
    }

    public async Task<UserCommandResult> UnlockAsync(int id, AuditActor actor)
    {
        var user = await _db.SystemUsers.FindAsync(id);
        if (user is null)
            return UserCommandResult.Fail("Kullanıcı bulunamadı.");

        user.LockoutEndUtc = null;
        user.FailedLoginCount = 0;
        _audit.Add(actor, AuditModule, "Hesap Kilidi Açıldı", user.UserName);
        await _db.SaveChangesAsync();
        return UserCommandResult.Ok($"{user.UserName} hesabının kilidi açıldı.");
    }

    public async Task<UserCommandResult> ResetPasswordAsync(int id, AuditActor actor)
    {
        var user = await _db.SystemUsers.FindAsync(id);
        if (user is null)
            return UserCommandResult.Fail("Kullanıcı bulunamadı.");

        var temporaryPassword = GenerateTemporaryPassword();
        user.PasswordHash = UserAuthService.HashPassword(user.UserName, temporaryPassword);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.SecurityStamp = SystemUser.NewSecurityStamp();

        // Geçici şifrenin kendisi denetim izine YAZILMAZ.
        _audit.Add(actor, AuditModule, "Şifre Sıfırlandı", $"{user.UserName} | ilk girişte değiştirme zorunlu");
        await _db.SaveChangesAsync();
        return UserCommandResult.Ok($"{user.UserName} şifresi sıfırlandı. Geçici şifreyi kullanıcıya iletin.", temporaryPassword);
    }

    public async Task<UserCommandResult> ResetMfaAsync(int id, AuditActor actor)
    {
        var user = await _db.SystemUsers.FindAsync(id);
        if (user?.TotpSecret is null)
            return UserCommandResult.Fail("Bu hesapta iki adımlı doğrulama açık değil.");

        MfaService.Clear(user);
        _audit.Add(actor, SecurityEvents.Module, SecurityEvents.MfaReset, user.UserName);
        await _db.SaveChangesAsync();
        return UserCommandResult.Ok($"{user.UserName} için iki adımlı doğrulama sıfırlandı.");
    }

    // ----------------------------------------------------------------------------------
    // Yardımcılar
    // ----------------------------------------------------------------------------------

    /// <summary>
    /// 12 karakterlik rastgele geçici şifre. Karıştırılabilecek karakterler (0/O, 1/l/I) kullanılmaz;
    /// en az bir harf ve bir rakam içerir (şifre politikasını geçer). Kriptografik rastgele üretici kullanılır.
    /// </summary>
    public static string GenerateTemporaryPassword()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ";
        const string digits = "23456789";
        const string all = letters + digits;

        var chars = new char[12];
        chars[0] = letters[RandomNumberGenerator.GetInt32(letters.Length)];
        chars[1] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        for (var i = 2; i < chars.Length; i++)
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];

        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    private Task<int> ActiveAdminCountAsync() =>
        _db.SystemUsers.CountAsync(u => u.IsActive && u.RoleCode == AppRoles.Admin);

    private async Task<(EmployeeRecord? Employee, string? Error)> ResolveEmployeeAsync(int? employeeId, int? exceptUserId)
    {
        if (employeeId is null or <= 0)
            return (null, null);

        var employee = await _db.EmployeeRecords.FindAsync(employeeId.Value);
        if (employee is null)
            return (null, "Seçilen personel kartı bulunamadı.");

        var linkedTo = await _db.SystemUsers
            .Where(u => u.EmployeeId == employee.Id && u.Id != exceptUserId)
            .Select(u => u.UserName)
            .FirstOrDefaultAsync();

        return linkedTo is null
            ? (employee, null)
            : (null, $"{employee.Code} - {employee.FullName} zaten '{linkedTo}' hesabına bağlı.");
    }

    [GeneratedRegex("^[a-z0-9._-]{3,50}$")]
    private static partial Regex UserNamePattern();
}
