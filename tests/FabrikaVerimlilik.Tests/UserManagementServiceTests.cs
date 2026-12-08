using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace FabrikaVerimlilik.Tests;

/// <summary>Kullanıcı oluşturma, rol/aktiflik kuralları, şifre sıfırlama ve personel bağı.</summary>
public class UserManagementServiceTests : IDisposable
{
    private static readonly AuditActor Actor = new("Test Admin", "Fabrika Müdürü / Admin");

    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private async Task<T> WithServiceAsync<T>(Func<UserManagementService, Task<T>> action)
    {
        await using var db = _database.CreateContext();
        return await action(new UserManagementService(db, new AuditTrail(db)));
    }

    private async Task<int> AddUserAsync(string userName, string role, bool isActive = true)
    {
        await using var db = _database.CreateContext();
        var user = new SystemUser
        {
            UserName = userName,
            FullName = userName,
            RoleCode = role,
            RoleLabel = role,
            PasswordHash = UserAuthService.HashPassword(userName, "EskiSifre2026"),
            IsActive = isActive
        };
        db.SystemUsers.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task<int> AddEmployeeAsync(string code, string fullName)
    {
        await using var db = _database.CreateContext();
        var employee = new EmployeeRecord { Code = code, FullName = fullName, Role = "Operatör", IsActive = true };
        db.EmployeeRecords.Add(employee);
        await db.SaveChangesAsync();
        return employee.Id;
    }

    private async Task<SystemUser> ReadUserAsync(int id)
    {
        await using var db = _database.CreateContext();
        return await db.SystemUsers.AsNoTracking().SingleAsync(u => u.Id == id);
    }

    // ------------------------------------------------------------------
    // Oluşturma
    // ------------------------------------------------------------------

    [Fact]
    public async Task Create_ReturnsTemporaryPassword_ThatLogsInAndRequiresChange()
    {
        var employeeId = await AddEmployeeAsync("OP-201", "Ayşe Yıldız");

        var result = await WithServiceAsync(s => s.CreateAsync("ayse.yildiz", null, AppRoles.Worker, null, employeeId, Actor));

        Assert.True(result.Success, result.Message);
        Assert.NotNull(result.TemporaryPassword);
        Assert.Empty(PasswordPolicy.Validate(result.TemporaryPassword, "ayse.yildiz"));

        await using var db = _database.CreateContext();
        var login = await new UserAuthService(db, NullLogger<UserAuthService>.Instance)
            .ValidateCredentialsAsync("ayse.yildiz", result.TemporaryPassword);

        Assert.Equal(LoginStatus.Success, login.Status);
        Assert.True(login.User!.MustChangePassword);
        Assert.Equal("Ayşe Yıldız", login.User.FullName); // ad boşsa personel kartından gelir
        Assert.Equal("OP-201", login.User.EmployeeCode);
    }

    [Fact]
    public async Task Create_NeverWritesTemporaryPasswordToAuditLog()
    {
        var result = await WithServiceAsync(s => s.CreateAsync("yeni.kullanici", "Yeni Kullanıcı", AppRoles.Engineer, null, null, Actor));

        await using var db = _database.CreateContext();
        var details = await db.AuditLogs.Select(a => a.Detail).ToListAsync();
        Assert.NotEmpty(details);
        Assert.DoesNotContain(details, d => d.Contains(result.TemporaryPassword!));
    }

    [Theory]
    [InlineData("ab")]               // çok kısa
    [InlineData("ayşe.yıldız")]      // Türkçe karakter
    [InlineData("ayse yildiz")]      // boşluk
    [InlineData("ayse;drop")]        // özel karakter
    public async Task Create_RejectsInvalidUserName(string userName)
    {
        var result = await WithServiceAsync(s => s.CreateAsync(userName, "Ayşe", AppRoles.Worker, null, null, Actor));
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Create_RejectsDuplicateUserName_CaseInsensitive()
    {
        await AddUserAsync("ayse.yildiz", AppRoles.Worker);

        var result = await WithServiceAsync(s => s.CreateAsync("AYSE.YILDIZ", "Ayşe", AppRoles.Worker, null, null, Actor));

        Assert.False(result.Success);
    }

    [Fact]
    public async Task Create_RejectsUnknownRole()
    {
        var result = await WithServiceAsync(s => s.CreateAsync("ayse.yildiz", "Ayşe", "SuperAdmin", null, null, Actor));
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Create_RejectsEmployeeAlreadyLinkedToAnotherUser()
    {
        var employeeId = await AddEmployeeAsync("OP-202", "Can Demir");
        var first = await WithServiceAsync(s => s.CreateAsync("can.demir", null, AppRoles.Worker, null, employeeId, Actor));
        Assert.True(first.Success, first.Message);

        var second = await WithServiceAsync(s => s.CreateAsync("can.demir2", null, AppRoles.Worker, null, employeeId, Actor));

        Assert.False(second.Success);
    }

    [Fact]
    public async Task Admin_CannotRelinkOwnAccountToAnotherEmployee()
    {
        // Aksi halde kendi bordrosunu "başkasınınmış gibi" onaylayabilirdi (dört göz ilkesi).
        var adminId = await AddUserAsync("oz.admin", AppRoles.Admin);
        var otherCard = await AddEmployeeAsync("OP-303", "Başka Biri");

        var self = await WithServiceAsync(s => s.UpdateAsync(adminId, null, AppRoles.Admin, null, otherCard, Actor, currentUserName: "oz.admin"));
        var byOtherAdmin = await WithServiceAsync(s => s.UpdateAsync(adminId, null, AppRoles.Admin, null, otherCard, Actor, currentUserName: "diger.admin"));

        Assert.False(self.Success);
        Assert.True(byOtherAdmin.Success, byOtherAdmin.Message);
    }

    // ------------------------------------------------------------------
    // Son Admin koruması ve oturum düşürme
    // ------------------------------------------------------------------

    [Fact]
    public async Task LastActiveAdmin_CannotBeDeactivatedOrDemoted()
    {
        var adminId = await AddUserAsync("tek.admin", AppRoles.Admin);

        var deactivate = await WithServiceAsync(s => s.SetActiveAsync(adminId, false, Actor, "baska.biri"));
        var demote = await WithServiceAsync(s => s.UpdateAsync(adminId, null, AppRoles.Worker, null, null, Actor));

        Assert.False(deactivate.Success);
        Assert.False(demote.Success);
        var user = await ReadUserAsync(adminId);
        Assert.True(user.IsActive);
        Assert.Equal(AppRoles.Admin, user.RoleCode);
    }

    [Fact]
    public async Task Admin_CanBeDemoted_WhenAnotherActiveAdminExists()
    {
        var adminId = await AddUserAsync("admin.bir", AppRoles.Admin);
        await AddUserAsync("admin.iki", AppRoles.Admin);

        var result = await WithServiceAsync(s => s.UpdateAsync(adminId, null, AppRoles.Engineer, null, null, Actor));

        Assert.True(result.Success, result.Message);
        Assert.Equal(AppRoles.Engineer, (await ReadUserAsync(adminId)).RoleCode);
    }

    [Fact]
    public async Task User_CannotDeactivateOwnAccount()
    {
        await AddUserAsync("admin.bir", AppRoles.Admin);
        var selfId = await AddUserAsync("admin.iki", AppRoles.Admin);

        var result = await WithServiceAsync(s => s.SetActiveAsync(selfId, false, Actor, "admin.iki"));

        Assert.False(result.Success);
    }

    [Fact]
    public async Task RoleChange_RotatesSecurityStamp_SoOldSessionsAreRejected()
    {
        await AddUserAsync("admin.bir", AppRoles.Admin);
        var userId = await AddUserAsync("zeynep", AppRoles.Engineer);
        var stampBefore = (await ReadUserAsync(userId)).SecurityStamp;

        await WithServiceAsync(s => s.UpdateAsync(userId, null, AppRoles.Worker, null, null, Actor));

        Assert.NotEqual(stampBefore, (await ReadUserAsync(userId)).SecurityStamp);
    }

    [Fact]
    public async Task ResetPassword_InvalidatesOldPassword_AndUnlocksAccount()
    {
        var userId = await AddUserAsync("mehmet", AppRoles.Worker);
        await using (var db = _database.CreateContext())
        {
            var u = await db.SystemUsers.SingleAsync(x => x.Id == userId);
            u.FailedLoginCount = 5;
            u.LockoutEndUtc = DateTime.UtcNow.AddMinutes(10);
            await db.SaveChangesAsync();
        }

        var result = await WithServiceAsync(s => s.ResetPasswordAsync(userId, Actor));

        Assert.True(result.Success);
        await using var check = _database.CreateContext();
        var auth = new UserAuthService(check, NullLogger<UserAuthService>.Instance);
        Assert.Equal(LoginStatus.InvalidCredentials, (await auth.ValidateCredentialsAsync("mehmet", "EskiSifre2026")).Status);
        Assert.Equal(LoginStatus.Success, (await auth.ValidateCredentialsAsync("mehmet", result.TemporaryPassword)).Status);
    }

    [Fact]
    public void TemporaryPasswords_AreRandomAndPassPolicy()
    {
        var passwords = Enumerable.Range(0, 50).Select(_ => UserManagementService.GenerateTemporaryPassword()).ToList();

        Assert.Equal(50, passwords.Distinct().Count());
        Assert.All(passwords, p =>
        {
            Assert.Equal(12, p.Length);
            Assert.Empty(PasswordPolicy.Validate(p, "kullanici"));
        });
    }
}
