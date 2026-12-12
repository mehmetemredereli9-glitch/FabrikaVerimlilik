using System.Security.Cryptography;
using System.Text;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace FabrikaVerimlilik.Services;

public enum MfaCodeResult { Invalid, Totp, Recovery, LockedOut }

/// <summary>
/// İki adımlı doğrulama. Gizli anahtar veritabanında DataProtection ile şifreli durur; kurtarma kodlarının yalnızca
/// özeti saklanır. Anahtar halkası kaybolursa (Storage:DataProtectionKeys) kurtarma kodları yine çalışır.
/// </summary>
public sealed class MfaService
{
    public const int RecoveryCodeCount = 10;

    private readonly AppDbContext _db;
    private readonly IDataProtector _protector;
    private readonly TimeProvider _clock;

    public MfaService(AppDbContext db, IDataProtectionProvider protection, TimeProvider? clock = null)
    {
        _db = db;
        _protector = protection.CreateProtector("Mfa.TotpSecret");
        _clock = clock ?? TimeProvider.System;
    }

    public Task<SystemUser?> FindAsync(string userName) =>
        _db.SystemUsers.Include(u => u.Employee).FirstOrDefaultAsync(u => u.UserName.ToLower() == userName.ToLower());

    /// <summary>Girişin ikinci adımı. Hatalı kodlar şifreyle aynı kilit sayacına yazılır.</summary>
    public async Task<MfaCodeResult> VerifyAsync(SystemUser user, string? code)
    {
        var now = _clock.GetUtcNow();
        if (user.LockoutEndUtc is { } end && end > now)
            return MfaCodeResult.LockedOut;

        var result = Consume(user, code, now);
        if (result != MfaCodeResult.Invalid)
        {
            user.FailedLoginCount = 0;
            user.LockoutEndUtc = null;
        }
        else if (++user.FailedLoginCount >= UserAuthService.MaxFailedAttempts)
        {
            user.FailedLoginCount = 0;
            user.LockoutEndUtc = now.Add(UserAuthService.LockoutDuration);
            result = MfaCodeResult.LockedOut;
        }

        await _db.SaveChangesAsync();
        return result;
    }

    private MfaCodeResult Consume(SystemUser user, string? code, DateTimeOffset now)
    {
        if (user.TotpSecret is null)
            return MfaCodeResult.Invalid;

        if (Unprotect(user.TotpSecret) is { } secret && Totp.Match(secret, code, now, user.LastTotpStep) is { } step)
        {
            user.LastTotpStep = step;
            return MfaCodeResult.Totp;
        }

        var hashes = (user.RecoveryCodes ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (!hashes.Remove(Hash(code)))
            return MfaCodeResult.Invalid;

        user.RecoveryCodes = string.Join(';', hashes);
        return MfaCodeResult.Recovery;
    }

    /// <summary>Kod doğruysa MFA'yı açar ve bir kez gösterilecek kurtarma kodlarını döner; kaydetme çağırana ait değildir.</summary>
    public async Task<IReadOnlyList<string>?> EnableAsync(SystemUser user, string secret, string? code)
    {
        if (Totp.Match(secret, code, _clock.GetUtcNow(), 0) is not { } step)
            return null;

        var codes = Enumerable.Range(0, RecoveryCodeCount)
            .Select(_ => Totp.Base32(RandomNumberGenerator.GetBytes(10))).ToList();

        user.TotpSecret = _protector.Protect(secret);
        user.RecoveryCodes = string.Join(';', codes.Select(Hash));
        user.LastTotpStep = step;
        user.SecurityStamp = SystemUser.NewSecurityStamp(); // diğer açık oturumlar düşer
        await _db.SaveChangesAsync();
        return codes;
    }

    public static void Clear(SystemUser user)
    {
        user.TotpSecret = null;
        user.RecoveryCodes = null;
        user.LastTotpStep = 0;
        user.SecurityStamp = SystemUser.NewSecurityStamp();
    }

    private string? Unprotect(string value)
    {
        try { return _protector.Unprotect(value); }
        catch (CryptographicException) { return null; }
    }

    private static string Hash(string? code) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        (code ?? string.Empty).Replace(" ", "").Replace("-", "").ToUpperInvariant())));
}
