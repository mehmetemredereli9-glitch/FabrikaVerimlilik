using System.Security.Cryptography;
using System.Text;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>Giriş, hesap kilitleme, eski hash yükseltme ve şifre değiştirme.</summary>
public class UserAuthServiceTests : IDisposable
{
    private const string UserName = "test.muhendis";
    private const string Password = "DogruSifre2026";

    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private async Task AddUserAsync(string passwordHash, string role = AppRoles.Engineer, bool isActive = true, bool mustChange = false)
    {
        await using var db = _database.CreateContext();
        db.SystemUsers.Add(new SystemUser
        {
            UserName = UserName,
            FullName = "Test Mühendis",
            RoleCode = role,
            RoleLabel = "Vardiya Mühendisi",
            PasswordHash = passwordHash,
            IsActive = isActive,
            MustChangePassword = mustChange
        });
        await db.SaveChangesAsync();
    }

    private Task AddUserAsync() => AddUserAsync(UserAuthService.HashPassword(UserName, Password));

    private async Task<LoginResult> LoginAsync(string userName, string password)
    {
        await using var db = _database.CreateContext();
        return await new UserAuthService(db, NullLogger<UserAuthService>.Instance).ValidateCredentialsAsync(userName, password);
    }

    private async Task<SystemUser> ReadUserAsync()
    {
        await using var db = _database.CreateContext();
        return await db.SystemUsers.AsNoTracking().SingleAsync();
    }

    // ------------------------------------------------------------------
    // Giriş
    // ------------------------------------------------------------------

    [Fact]
    public async Task AccountOfDeactivatedEmployee_CannotLogIn()
    {
        // İşten ayrılan çalışanın kartı pasife alınınca hesabı da kullanılamaz olmalı.
        await AddUserAsync();
        await using (var db = _database.CreateContext())
        {
            var card = new EmployeeRecord { Code = "OP-900", FullName = "Test Mühendis", IsActive = false };
            db.EmployeeRecords.Add(card);
            await db.SaveChangesAsync();
            (await db.SystemUsers.SingleAsync()).EmployeeId = card.Id;
            await db.SaveChangesAsync();
        }

        Assert.Equal(LoginStatus.InvalidCredentials, (await LoginAsync(UserName, Password)).Status);
    }

    [Fact]
    public async Task CorrectPassword_LogsIn()
    {
        await AddUserAsync();

        var result = await LoginAsync(UserName, Password);

        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal(AppRoles.Engineer, result.User!.RoleCode);
    }

    [Fact]
    public async Task UserName_IsCaseInsensitive()
    {
        await AddUserAsync();

        Assert.Equal(LoginStatus.Success, (await LoginAsync("  TEST.Muhendis ", Password)).Status);
    }

    [Theory]
    [InlineData(UserName, "YanlisSifre1")]   // yanlış şifre
    [InlineData("olmayan.kisi", Password)]   // olmayan kullanıcı
    [InlineData(UserName, "")]               // boş şifre
    public async Task WrongCredentials_AreRejectedWithTheSameResult(string userName, string password)
    {
        await AddUserAsync();

        // Kullanıcı yok ya da şifre yanlış: ikisi de aynı sonucu verir, böylece
        // saldırgan hangi kullanıcı adlarının var olduğunu öğrenemez.
        Assert.Equal(LoginStatus.InvalidCredentials, (await LoginAsync(userName, password)).Status);
    }

    [Fact]
    public async Task InactiveUser_CannotLogIn()
    {
        await AddUserAsync(UserAuthService.HashPassword(UserName, Password), isActive: false);

        Assert.Equal(LoginStatus.InvalidCredentials, (await LoginAsync(UserName, Password)).Status);
    }

    [Fact]
    public async Task UnknownRole_FallsBackToWorker_NeverToAdmin()
    {
        await AddUserAsync(UserAuthService.HashPassword(UserName, Password), role: "Yonetici");

        var result = await LoginAsync(UserName, Password);

        Assert.Equal(AppRoles.Worker, result.User!.RoleCode);
    }

    // ------------------------------------------------------------------
    // Hesap kilitleme
    // ------------------------------------------------------------------

    [Fact]
    public async Task EachWrongPassword_IncrementsFailedCount()
    {
        await AddUserAsync();

        await LoginAsync(UserName, "Yanlis1");
        await LoginAsync(UserName, "Yanlis2");

        Assert.Equal(2, (await ReadUserAsync()).FailedLoginCount);
    }

    [Fact]
    public async Task FifthWrongPassword_LocksAccountFor15Minutes()
    {
        await AddUserAsync();

        for (var i = 1; i < UserAuthService.MaxFailedAttempts; i++)
            Assert.Equal(LoginStatus.InvalidCredentials, (await LoginAsync(UserName, $"Yanlis{i}")).Status);

        var fifth = await LoginAsync(UserName, "Yanlis5");

        Assert.Equal(LoginStatus.LockedOut, fifth.Status);
        var user = await ReadUserAsync();
        Assert.NotNull(user.LockoutEndUtc);
        Assert.InRange(user.LockoutEndUtc!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(15));
    }

    [Fact]
    public async Task LockedAccount_RejectsEvenTheCorrectPassword()
    {
        await AddUserAsync();
        for (var i = 0; i < UserAuthService.MaxFailedAttempts; i++)
            await LoginAsync(UserName, "Yanlis");

        var result = await LoginAsync(UserName, Password);

        Assert.Equal(LoginStatus.LockedOut, result.Status);
    }

    [Fact]
    public async Task ExpiredLockout_AllowsLoginAgain()
    {
        await AddUserAsync();
        await using (var db = _database.CreateContext())
        {
            var user = await db.SystemUsers.SingleAsync();
            user.LockoutEndUtc = DateTimeOffset.UtcNow.AddMinutes(-1); // kilit süresi dolmuş
            await db.SaveChangesAsync();
        }

        Assert.Equal(LoginStatus.Success, (await LoginAsync(UserName, Password)).Status);
        Assert.Null((await ReadUserAsync()).LockoutEndUtc);
    }

    [Fact]
    public async Task SuccessfulLogin_ResetsFailedCount()
    {
        await AddUserAsync();
        await LoginAsync(UserName, "Yanlis1");
        await LoginAsync(UserName, "Yanlis2");

        await LoginAsync(UserName, Password);

        Assert.Equal(0, (await ReadUserAsync()).FailedLoginCount);
    }

    // ------------------------------------------------------------------
    // Eski SHA-256 hash'lerin yükseltilmesi
    // ------------------------------------------------------------------

    [Fact]
    public async Task LegacySha256Hash_IsAcceptedOnceAndUpgradedToPbkdf2()
    {
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("1234"))).ToLowerInvariant();
        Assert.Equal("03ac674216f3e15c761ee1a5e255f067953623c8b388b4459e13f978d7c846f4", legacyHash); // eski seed'deki değer
        await AddUserAsync(legacyHash);

        var result = await LoginAsync(UserName, "1234");

        Assert.Equal(LoginStatus.Success, result.Status);
        var stored = (await ReadUserAsync()).PasswordHash;
        Assert.NotEqual(legacyHash, stored);       // yükseltildi
        Assert.False(stored.Length == 64 && stored.All(Uri.IsHexDigit)); // artık hex SHA-256 değil
        Assert.Equal(LoginStatus.Success, (await LoginAsync(UserName, "1234")).Status); // yeni hash'le de çalışıyor
    }

    [Fact]
    public async Task LegacySha256Hash_WithWrongPassword_IsNotUpgraded()
    {
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("1234"))).ToLowerInvariant();
        await AddUserAsync(legacyHash);

        Assert.Equal(LoginStatus.InvalidCredentials, (await LoginAsync(UserName, "4321")).Status);
        Assert.Equal(legacyHash, (await ReadUserAsync()).PasswordHash);
    }

    [Fact]
    public void SamePassword_ProducesDifferentHashes_BecauseOfSalt()
    {
        Assert.NotEqual(UserAuthService.HashPassword("a.user", "Fabrika2026"), UserAuthService.HashPassword("b.user", "Fabrika2026"));
    }

    // ------------------------------------------------------------------
    // Şifre değiştirme
    // ------------------------------------------------------------------

    private async Task<List<string>> ChangePasswordAsync(string current, string newPassword, string confirm)
    {
        await using var db = _database.CreateContext();
        return await new UserAuthService(db, NullLogger<UserAuthService>.Instance)
            .ChangePasswordAsync(UserName, current, newPassword, confirm);
    }

    [Fact]
    public async Task ChangePassword_WithWrongCurrentPassword_Fails()
    {
        await AddUserAsync();

        var errors = await ChangePasswordAsync("YanlisMevcut1", "YeniSifre2027", "YeniSifre2027");

        Assert.Contains("Mevcut şifreniz hatalı.", errors);
    }

    [Fact]
    public async Task ChangePassword_WithMismatchedConfirmation_Fails()
    {
        await AddUserAsync();

        var errors = await ChangePasswordAsync(Password, "YeniSifre2027", "YeniSifre2028");

        Assert.Contains("Yeni şifre ile tekrarı aynı değil.", errors);
    }

    [Fact]
    public async Task ChangePassword_ToSamePassword_Fails()
    {
        await AddUserAsync();

        var errors = await ChangePasswordAsync(Password, Password, Password);

        Assert.Contains("Yeni şifre eskisiyle aynı olamaz.", errors);
    }

    [Fact]
    public async Task ChangePassword_Succeeds_ClearsForcedChange_AndOnlyNewPasswordWorks()
    {
        await AddUserAsync(UserAuthService.HashPassword(UserName, Password), mustChange: true);

        var errors = await ChangePasswordAsync(Password, "YeniSifre2027", "YeniSifre2027");

        Assert.Empty(errors);
        var user = await ReadUserAsync();
        Assert.False(user.MustChangePassword);
        Assert.NotNull(user.PasswordChangedAtUtc);
        Assert.Equal(LoginStatus.Success, (await LoginAsync(UserName, "YeniSifre2027")).Status);
        Assert.Equal(LoginStatus.InvalidCredentials, (await LoginAsync(UserName, Password)).Status);
    }
}
