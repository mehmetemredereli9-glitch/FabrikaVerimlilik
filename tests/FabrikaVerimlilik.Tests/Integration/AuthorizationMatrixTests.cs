using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Rol × işlem yetki matrisi: koddaki [Authorize]'lardan üretilir, docs/GUVENLIK.md ile karşılaştırılır ve her satır
/// gerçek istekle denenir. Yeni bir adres ya da yetki değişikliği belge güncellenmeden testten geçmez.
/// </summary>
public sealed class AuthorizationMatrixTests : IDisposable
{
    private static readonly string[] Roles = [AppRoles.Admin, AppRoles.Engineer, AppRoles.Worker];

    private readonly TestAppFactory _factory = new()
    {
        Settings = new Dictionary<string, string?> { ["Security:LoginRateLimitPerMinute"] = "1000" }
    };

    public void Dispose() => _factory.Dispose();

    private sealed record Entry(string Method, string Path, bool Anonymous, bool ApiKey, string[] Allowed)
    {
        public string Row()
        {
            static string Mark(bool yes) => yes ? "✓" : "–";
            var who = ApiKey ? "| API anahtarı | – | – | – |"
                : $"| {string.Join(" | ", Roles.Select(r => Mark(Allowed.Contains(r))))} | {Mark(Anonymous)} |";
            return $"| `{Method} /{Path}` {who}";
        }
    }

    private List<Entry> Entries() => _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
        .OfType<RouteEndpoint>()
        .Select(e => (Endpoint: e, Action: e.Metadata.GetMetadata<ControllerActionDescriptor>()))
        .Where(x => x.Action is not null)
        .Select(x =>
        {
            var data = x.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var allowed = data.Where(d => !string.IsNullOrEmpty(d.Roles))
                .Aggregate(Roles.AsEnumerable(), (set, d) => set.Intersect(d.Roles!.Split(',', StringSplitOptions.TrimEntries)))
                .ToArray();
            var anonymous = x.Endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var apiKey = data.Any(d => d.AuthenticationSchemes?.Contains("ApiKey", StringComparison.OrdinalIgnoreCase) == true);
            var path = x.Action!.AttributeRouteInfo?.Template ?? $"{x.Action.ControllerName}/{x.Action.ActionName}";
            var method = x.Endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.FirstOrDefault() ?? "GET";
            return new Entry(method, path, anonymous, apiKey, anonymous ? Roles : allowed);
        })
        .DistinctBy(e => (e.Method, e.Path))
        .OrderBy(e => e.Path, StringComparer.Ordinal).ThenBy(e => e.Method, StringComparer.Ordinal)
        .ToList();

    [Fact]
    public void Document_MatchesCode()
    {
        var expected = new StringBuilder("| İşlem | Admin | Engineer | Worker | Anonim |\n|---|:-:|:-:|:-:|:-:|\n");
        foreach (var e in Entries())
            expected.Append(e.Row()).Append('\n');

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "GUVENLIK.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var doc = File.ReadAllText(Path.Combine(dir.FullName, "docs", "GUVENLIK.md")).Replace("\r\n", "\n");
        var actual = Regex.Match(doc, "<!-- matris -->\n(.*?)<!-- /matris -->", RegexOptions.Singleline).Groups[1].Value;

        if (actual != expected.ToString())
        {
            var file = Path.Combine(Path.GetTempPath(), "fv-yetki-matrisi.md");
            File.WriteAllText(file, expected.ToString());
            Assert.Fail($"docs/GUVENLIK.md yetki matrisi güncel değil. Güncel tablo: {file}");
        }
    }

    [Fact]
    public async Task EveryRole_IsAllowedOrRefused_AsTheMatrixSays()
    {
        var wrong = new List<string>();
        foreach (var entry in Entries())
        {
            var url = "/" + Regex.Replace(entry.Path, "\\{[^}]*\\}", "1");
            foreach (var role in Roles.Append(null))
            {
                using var client = _factory.CreateClientAs(role);
                using var request = new HttpRequestMessage(new HttpMethod(entry.Method), url);
                var status = (await client.SendAsync(request)).StatusCode;
                // Anonim: API 401 alır, ekranlar giriş sayfasına yönlenir.
                var refused = status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    || (role is null && status == HttpStatusCode.Redirect);
                var shouldRefuse = entry.ApiKey || (role is null ? !entry.Anonymous : !entry.Allowed.Contains(role));
                // Anonime açık adreslerin kendi yönlendirmesi (ör. ana sayfaya) ret sayılmaz.
                if (role is null && entry.Anonymous)
                    continue;
                if (refused != shouldRefuse)
                    wrong.Add($"{entry.Method} {url} [{role ?? "anonim"}] → {(int)status}");
            }
        }
        Assert.Empty(wrong);
    }
}
