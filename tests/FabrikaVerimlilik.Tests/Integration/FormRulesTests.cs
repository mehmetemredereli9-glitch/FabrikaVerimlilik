using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Ekran formlarının iş kuralları, gerçek POST istekleriyle (antiforgery token dahil).
/// Hata mesajı TempData ile bir sonraki sayfada gösterildiği için yönlendirme takip edilir.
/// </summary>
public partial class FormRulesTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public FormRulesTests(TestAppFactory factory) => _factory = factory;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    /// <summary>Formu gönderir, yönlendirmeyi takip eder ve varılan sayfanın HTML'ini döner.</summary>
    private static async Task<string> SubmitAsync(HttpClient client, string pageUrl, string postUrl, Dictionary<string, string> fields)
    {
        var html = await client.GetStringAsync(pageUrl);
        fields["__RequestVerificationToken"] = TokenPattern().Match(html).Groups[1].Value;

        var post = await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        return await client.GetStringAsync(post.Headers.Location);
    }

    // Uygulama fabrika gününe bakar; CI sunucusu UTC olduğu için DateTime.Today gece yarısı civarında bir gün geride kalır.
    private static DateOnly FactoryToday => DateOnly.FromDateTime(FactoryTime.ToLocal(DateTime.UtcNow));

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    [Fact]
    public async Task LeaveRequest_OverlappingDates_AreRejected()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);
        var start = FactoryToday.AddDays(40);

        Dictionary<string, string> Leave(DateOnly from, DateOnly to) => new()
        {
            ["code"] = "OP-104", ["employeeName"] = "Onur Kılıç", ["leaveType"] = "Yıllık İzin",
            ["startDate"] = Iso(from), ["endDate"] = Iso(to), ["reason"] = "Test"
        };

        var first = await SubmitAsync(client, "/Portal/LeaveRequests", "/Portal/AddLeaveRequest", Leave(start, start.AddDays(2)));
        Assert.Contains("3 günlük izin talebi oluşturuldu", first);

        // Birinci iznin son gününe denk gelen ikinci talep.
        var second = await SubmitAsync(client, "/Portal/LeaveRequests", "/Portal/AddLeaveRequest", Leave(start.AddDays(2), start.AddDays(4)));
        Assert.Contains("çakışan bir izin talebi zaten var", second);
    }

    [Fact]
    public async Task LeaveRequest_EndBeforeStart_IsRejected()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);
        var day = FactoryToday.AddDays(80);

        var html = await SubmitAsync(client, "/Portal/LeaveRequests", "/Portal/AddLeaveRequest", new()
        {
            ["code"] = "OP-101", ["employeeName"] = "Mehmet Kaya", ["leaveType"] = "Mazeret İzni",
            ["startDate"] = Iso(day), ["endDate"] = Iso(day.AddDays(-1))
        });

        Assert.Contains("bitiş tarihi başlangıç tarihinden önce olamaz", html);
    }

    [Fact]
    public async Task Attendance_SecondRecordForSameDay_IsRejected_AndNameComesFromEmployeeCard()
    {
        var client = _factory.CreateClientAs(AppRoles.Engineer);
        var day = FactoryToday.AddDays(-3);
        Dictionary<string, string> Entry() => new()
        {
            ["code"] = "op-101", ["workDate"] = Iso(day), ["checkIn"] = "07:50", ["checkOut"] = "16:02", ["status"] = "Zamanında"
        };

        var first = await SubmitAsync(client, "/Portal/Attendance", "/Portal/AddAttendance", Entry());
        Assert.Contains("Mehmet Kaya için giriş-çıkış kaydı eklendi", first);
        Assert.Contains(day.ToString("dd.MM.yyyy"), first);
        Assert.Contains("07:50", first);

        var second = await SubmitAsync(client, "/Portal/Attendance", "/Portal/AddAttendance", Entry());
        Assert.Contains("tarihli giriş-çıkış kaydı zaten var", second);
    }

    [Theory]
    [InlineData("25:00", "Giriş ve çıkış saati SS:dd biçiminde")]
    [InlineData("sabah", "Giriş ve çıkış saati SS:dd biçiminde")]
    public async Task Attendance_InvalidTime_IsRejected(string checkIn, string expected)
    {
        var html = await SubmitAsync(_factory.CreateClientAs(AppRoles.Engineer), "/Portal/Attendance", "/Portal/AddAttendance", new()
        {
            ["code"] = "OP-104", ["workDate"] = Iso(FactoryToday), ["checkIn"] = checkIn, ["checkOut"] = "-"
        });

        Assert.Contains(expected, html);
    }

    [Fact]
    public async Task Attendance_FutureDate_IsRejected()
    {
        var html = await SubmitAsync(_factory.CreateClientAs(AppRoles.Engineer), "/Portal/Attendance", "/Portal/AddAttendance", new()
        {
            ["code"] = "OP-104", ["workDate"] = Iso(FactoryToday.AddDays(1)), ["checkIn"] = "08:00"
        });

        Assert.Contains("ileri tarihli kayıt açılamaz", html);
    }
}
