using System.Net;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Data;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Gerçek giriş akışı: antiforgery token'lı form, cookie, ilk girişte zorunlu şifre değişikliği.
/// Burada sahte rol başlığı KULLANILMAZ; tarayıcının yaptığının aynısı yapılır.
/// </summary>
public partial class LoginFlowTests : IClassFixture<TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public LoginFlowTests(TestAppFactory factory) => _factory = factory;

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();

    private static async Task<string> GetTokenAsync(HttpClient client, string url)
    {
        var html = await client.GetStringAsync(url);
        var match = TokenPattern().Match(html);
        Assert.True(match.Success, $"{url} sayfasında antiforgery token bulunamadı.");
        return match.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string userName, string password)
    {
        var token = await GetTokenAsync(client, "/Account/Login");
        return await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["username"] = userName,
            ["password"] = password
        }));
    }

    [Fact]
    public async Task WrongPassword_ShowsGenericError_AndStaysAnonymous()
    {
        var client = _factory.CreateBrowserClient();

        var response = await LoginAsync(client, "selin.dogan", "yanlis-sifre");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("Kullanıcı adı veya şifre hatalı.", html);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
    }

    [Fact]
    public async Task UnknownUser_GetsSameMessage_AsWrongPassword()
    {
        // Mesaj farklı olsaydı saldırgan hangi kullanıcı adlarının var olduğunu öğrenirdi.
        var html = await (await LoginAsync(_factory.CreateBrowserClient(), "boyle.biri.yok", "x")).Content.ReadAsStringAsync();

        Assert.Contains("Kullanıcı adı veya şifre hatalı.", html);
    }

    [Fact]
    public async Task LoginWithoutAntiforgeryToken_IsRejected()
    {
        var response = await _factory.CreateClientAs(role: null).PostAsync("/Account/Login", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["username"] = "selin.dogan", ["password"] = DbInitializer.DemoInitialPassword }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task FirstLogin_ForcesPasswordChange_ThenGrantsAccess()
    {
        var client = _factory.CreateBrowserClient();

        // Demo hesap ilk şifreyle girer ama uygulamanın geri kalanına geçemez.
        var login = await LoginAsync(client, "zeynep.koc", DbInitializer.DemoInitialPassword);
        Assert.Equal("/Account/ChangePassword", login.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/me")).StatusCode);

        // Şifre değiştirilince erişim açılır.
        var token = await GetTokenAsync(client, "/Account/ChangePassword");
        var change = await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["currentPassword"] = DbInitializer.DemoInitialPassword,
            ["newPassword"] = "Vardiya2026Guclu",
            ["confirmPassword"] = "Vardiya2026Guclu"
        }));
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        var me = await client.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Contains("zeynep.koc", await me.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Logout_EndsSession()
    {
        var client = _factory.CreateBrowserClient();
        await LoginAsync(client, "mehmet.kaya", DbInitializer.DemoInitialPassword);

        var token = await GetTokenAsync(client, "/Account/ChangePassword");
        await client.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/me")).StatusCode);
    }
}
