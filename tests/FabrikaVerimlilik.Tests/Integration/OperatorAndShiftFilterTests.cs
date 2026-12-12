using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

public partial class OperatorAndShiftFilterTests(TestAppFactory factory) : IClassFixture<TestAppFactory>
{
    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    [Fact]
    public async Task OperatorScreen_PreselectsNoLine_ThenSavesScrapAndRemembersTheLine()
    {
        var client = factory.CreateClientAs(AppRoles.Worker);
        var page = await client.GetStringAsync("/Portal/Operator");
        Assert.DoesNotMatch("name=\"lineCode\"[^>]* checked", page);

        var post = await client.PostAsync("/Portal/AddOperatorRecord", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["category"] = "Fire", ["title"] = "Operatör testi", ["lineCode"] = "HAT-02", ["impactMinutesOrQty"] = "3",
            ["__RequestVerificationToken"] = TokenPattern().Match(page).Groups[1].Value
        }));

        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        Assert.Contains(post.Headers.GetValues("Set-Cookie"), c => c.StartsWith("fv-line=HAT-02"));

        using var scope = factory.Services.CreateScope();
        var record = await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .OperationTaskRecords.SingleAsync(r => r.Title == "Operatör testi");
        Assert.StartsWith("FIR-", record.Code);
        Assert.Equal(("Fire", "HAT-02", 3), (record.Category, record.LineCode, record.ImpactMinutesOrQty));
    }

    [Fact]
    public async Task ShiftClosureCsv_IncludesTheBoundaryDay_AndOnlyTheChosenShift()
    {
        var client = factory.CreateClientAs(AppRoles.Engineer);
        var day = new DateOnly(2020, 3, 15); // demo verisinin çok öncesi
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var (code, date, shift) in new[]
                     { ("T-ONCE", day.AddDays(-1), 3), ("T-SINIR", day, 3), ("T-BASKA", day, 1), ("T-SONRA", day.AddDays(1), 3) })
            {
                db.ShiftClosures.Add(new ShiftClosureRecord { ShiftCode = code, LineCode = "HAT-01", ShiftDate = date, ShiftNo = shift });
            }
            await db.SaveChangesAsync();
        }

        var csv = await client.GetStringAsync("/Portal/ExportShiftClosuresCsv?from=2020-03-15&to=2020-03-15&shift=3");

        Assert.Contains("T-SINIR", csv);
        Assert.DoesNotContain("T-ONCE", csv);
        Assert.DoesNotContain("T-BASKA", csv);
        Assert.DoesNotContain("T-SONRA", csv);
    }
}
