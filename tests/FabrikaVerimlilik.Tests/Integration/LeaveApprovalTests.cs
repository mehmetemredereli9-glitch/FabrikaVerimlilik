using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// İzin onayı (uçtan uca): dört göz ilkesi (kendi talebini onaylayamama) ve denetim izine yazılması.
/// Test kullanıcısının sicili TestAppFactory'de "T-001".
/// </summary>
public partial class LeaveApprovalTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public LeaveApprovalTests(TestAppFactory factory) => _factory = factory;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private int AddLeave(string code, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var day = DateOnly.FromDateTime(DateTime.Today.AddDays(90 + Random.Shared.Next(0, 200)));
        var item = new LeaveRequestRecord
        {
            Code = code, EmployeeName = name, LeaveType = "Yıllık İzin",
            StartDate = day, EndDate = day, Days = 1, Reason = "Test", Status = LeaveStatus.Pending
        };
        db.LeaveRequestRecords.Add(item);
        db.SaveChanges();
        return item.Id;
    }

    private (string Status, int AuditCount) Read(int id, string code)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var status = db.LeaveRequestRecords.AsNoTracking().Single(x => x.Id == id).Status;
        var audits = db.AuditLogs.AsNoTracking().Count(a => a.Module == "İzin Yönetimi" && a.Detail.Contains(code));
        return (status, audits);
    }

    private async Task<string> DecideAsync(HttpClient client, int id, string status)
    {
        var html = await client.GetStringAsync("/Portal/LeaveRequests");
        var post = await client.PostAsync("/Portal/SetLeaveStatus", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["id"] = id.ToString(),
            ["status"] = status,
            ["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        return await client.GetStringAsync(post.Headers.Location);
    }

    [Fact]
    public async Task OwnLeaveRequest_CannotBeApproved()
    {
        var id = AddLeave("T-001", "Test Admin");

        var html = await DecideAsync(_factory.CreateClientAs(AppRoles.Admin), id, LeaveStatus.Approved);

        Assert.Contains("Kendi izin talebinizi onaylayamazsınız", html);
        Assert.Equal((LeaveStatus.Pending, 0), Read(id, "T-001"));
    }

    [Fact]
    public async Task OtherLeaveRequest_IsApproved_AndAudited()
    {
        var id = AddLeave("OP-900", "İzin Testi");

        await DecideAsync(_factory.CreateClientAs(AppRoles.Engineer), id, LeaveStatus.Approved);

        Assert.Equal((LeaveStatus.Approved, 1), Read(id, "OP-900"));
    }

    [Fact]
    public async Task DecidedRequest_CannotBeChangedAgain()
    {
        var id = AddLeave("OP-901", "Karar Testi");
        var client = _factory.CreateClientAs(AppRoles.Admin);
        await DecideAsync(client, id, LeaveStatus.Rejected);

        var html = await DecideAsync(client, id, LeaveStatus.Approved);

        Assert.Contains("zaten", html);
        Assert.Equal((LeaveStatus.Rejected, 1), Read(id, "OP-901"));
    }
}
