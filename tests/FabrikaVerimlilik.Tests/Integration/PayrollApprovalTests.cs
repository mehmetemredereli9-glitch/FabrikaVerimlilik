using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Bordro onayı: dört göz ilkesi (kendi bordrosunu onaylayamama) ve denetim izine yazılması.
/// Test kullanıcısının sicili TestAppFactory'de "T-001".
/// </summary>
public partial class PayrollApprovalTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public PayrollApprovalTests(TestAppFactory factory) => _factory = factory;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private int AddPayroll(string code, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var item = new PayrollSummary
        {
            Code = code, EmployeeName = name, TeamName = "Test", WorkedDays = 22,
            RegularHours = 176, BaseSalary = 30000m, Status = "Bekliyor"
        };
        db.PayrollSummaries.Add(item);
        db.SaveChanges();
        return item.Id;
    }

    private (string Status, int AuditCount) Read(int id, string code)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var status = db.PayrollSummaries.AsNoTracking().Single(x => x.Id == id).Status;
        var audits = db.AuditLogs.AsNoTracking().Count(a => a.Module == "Bordro" && a.Detail.Contains(code));
        return (status, audits);
    }

    private async Task<string> ApproveAsync(HttpClient client, int id)
    {
        var html = await client.GetStringAsync("/Portal/Payroll");
        var post = await client.PostAsync("/Portal/ApprovePayroll", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = id.ToString(),
            ["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        return await client.GetStringAsync(post.Headers.Location);
    }

    [Fact]
    public async Task OwnPayroll_CannotBeApproved()
    {
        var id = AddPayroll("T-001", "Test Admin");

        var html = await ApproveAsync(_factory.CreateClientAs(AppRoles.Admin), id);

        Assert.Contains("Kendi bordronuzu onaylayamazsınız", html);
        Assert.Equal(("Bekliyor", 0), Read(id, "T-001"));
    }

    [Fact]
    public async Task OtherPayroll_IsApproved_AndAudited()
    {
        var id = AddPayroll("PR-900", "Bordro Testi");
        var client = _factory.CreateClientAs(AppRoles.Admin);

        await ApproveAsync(client, id);
        Assert.Equal(("Onaylandı", 1), Read(id, "PR-900"));

        // Geri alma da iz bırakır.
        await ApproveAsync(client, id);
        Assert.Equal(("Bekliyor", 2), Read(id, "PR-900"));
    }
}
