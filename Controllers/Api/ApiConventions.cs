namespace FabrikaVerimlilik.Controllers.Api;

/// <summary>REST API ile ekranlar arasındaki ortak kurallar.</summary>
public static class ApiConventions
{
    public const string RoutePrefix = "api/v1";

    /// <summary>
    /// /api, /openapi (API belgesi) ve /hubs (canlı güncelleme kanalı) istekleri API sayılır: giriş sayfasına yönlendirilmez
    /// (401/403 döner) ve hata sayfası yerine JSON (ProblemDetails) alır.
    /// </summary>
    public static bool IsApiRequest(HttpRequest request) => IsApiPath(request.Path);

    public static bool IsApiPath(PathString path) =>
        path.StartsWithSegments("/api") || path.StartsWithSegments("/openapi") || path.StartsWithSegments("/hubs");
}
