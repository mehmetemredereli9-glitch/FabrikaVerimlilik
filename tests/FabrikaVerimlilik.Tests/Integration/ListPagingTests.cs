using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>Liste ekranları gerçek HTTP isteğiyle: filtre + sayfa numarası birlikte çalışır ve SQL'e gider.</summary>
public sealed class ListPagingTests : IDisposable
{
    private readonly SqlCapture _sql = new();
    private readonly TestAppFactory _factory;

    public ListPagingTests() => _factory = new TestAppFactory { Interceptor = _sql };

    public void Dispose() => _factory.Dispose();

    private async Task<string> GetAsync(string url)
    {
        var response = await _factory.CreateClientAs(AppRoles.Admin).GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private void Seed(Func<int, object> row)
    {
        _factory.CreateClient().Dispose(); // uygulama ve şema kurulsun
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(Enumerable.Range(1, 60).Select(row));
        db.SaveChanges();
        _sql.Commands.Clear();
    }

    // Farklı kodlar sayılır: duruş ekranı kodu düzenleme penceresinde ikinci kez yazar.
    private static int Rows(string html) => Regex.Matches(html, "SAYFA-\\d{3}<").Select(m => m.Value).Distinct().Count();

    [Theory]
    [InlineData("/Portal/Personnel", "EmployeeRecords")]
    [InlineData("/Portal/Attendance", "AttendanceRecords")]
    [InlineData("/Portal/LateArrivals", "AttendanceRecords")]
    [InlineData("/Portal/LeaveRequests", "LeaveRequestRecords")]
    [InlineData("/Portal/Tasks", "OperationTaskRecords")]
    [InlineData("/Portal/DowntimeAnalysis", "OperationTaskRecords")]
    [InlineData("/Portal/Support", "SupportTicketRecords")]
    [InlineData("/Portal/ShiftClosures", "ShiftClosures")]
    public async Task Liste_SayfaSayfaGelir_FiltreKorunur(string url, string table)
    {
        Seed(table switch
        {
            "EmployeeRecords" => i => new EmployeeRecord { Code = $"SAYFA-{i:000}", FullName = "Kişi" },
            "AttendanceRecords" => i => new AttendanceRecord { Code = $"SAYFA-{i:000}", WorkDate = new DateOnly(2026, 12, 1), Status = "Geç Kalma" },
            "LeaveRequestRecords" => i => new LeaveRequestRecord { Code = $"SAYFA-{i:000}", StartDate = new DateOnly(2026, 12, 1), EndDate = new DateOnly(2026, 12, 2) },
            "OperationTaskRecords" => i => new OperationTaskRecord
            {
                Code = $"SAYFA-{i:000}", Category = url.EndsWith("Tasks") ? "Görev" : "Duruş", LineCode = "HAT-01", CreatedAt = DateTime.UtcNow
            },
            "SupportTicketRecords" => i => new SupportTicketRecord { TicketNo = $"SAYFA-{i:000}" },
            _ => i => new ShiftClosureRecord { ShiftCode = $"SAYFA-{i:000}", LineCode = "HAT-01", ShiftNo = 1, ShiftDate = new DateOnly(2026, 1, 1).AddDays(i) }
        });

        var first = await GetAsync($"{url}?search=sayfa-");
        var second = await GetAsync($"{url}?search=sayfa-&page=2");

        Assert.Equal(50, Rows(first));
        Assert.Equal(10, Rows(second));
        Assert.Contains("search=sayfa-&page=2", first);
        Assert.Contains("Toplam 60 kayıt", second);
        Assert.Contains(_sql.From(table), c => (c.Contains("tr_norm") || c.Contains("SearchKey")) && c.Contains("LIMIT"));
    }
}
