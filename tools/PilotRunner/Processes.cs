using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace FabrikaVerimlilik.PilotRunner;

/// <summary>Alt süreç: çıktısı log dosyasına ve satır kuyruğuna yazılır.</summary>
public sealed class Child : IDisposable
{
    private readonly BlockingCollection<string> _lines = new();
    private readonly StreamWriter _log;
    private readonly Process _process;

    public Child(string dll, string workingDirectory, string logPath, IEnumerable<string> args,
        IReadOnlyDictionary<string, string>? env = null)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(dll);
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        foreach (var (name, value) in env ?? new Dictionary<string, string>())
            info.Environment[name] = value;

        _log = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        _process = new Process { StartInfo = info };
        _process.OutputDataReceived += (_, e) => Write(e.Data);
        _process.ErrorDataReceived += (_, e) => Write(e.Data);
        _process.Start();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public Process Process => _process;

    private void Write(string? line)
    {
        if (line is null)
            return;
        lock (_log)
        {
            if (_log.BaseStream is null)
                return;
            _log.WriteLine(line);
        }
        _lines.Add(line);
    }

    /// <summary>Komut gönderir ve beklenen satır gelene kadar bekler.</summary>
    public void Send(string command, string? expect = null)
    {
        _process.StandardInput.WriteLine(command);
        _process.StandardInput.Flush();
        if (expect is not null)
            Expect(expect);
    }

    public void Expect(string expected)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (_lines.TryTake(out var line, 200) && line.Trim() == expected)
                return;
            if (_process.HasExited)
                break;
        }
        throw new InvalidOperationException($"Alt süreçten '{expected}' gelmedi (log dosyasına bakın).");
    }

    public void Kill()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(10_000);
        }
    }

    public void Dispose()
    {
        Kill();
        _process.WaitForExit();
        lock (_log)
            _log.Dispose();
        _process.Dispose();
    }
}

/// <summary>Uygulamayı kullanan yönetici / operatör: tarayıcıdaki formların ve API'nin aynısı.</summary>
public sealed partial class Client(string baseUrl, string initialPassword, string password)
{
    private HttpClient _http = New(baseUrl);
    public List<double> Latencies { get; } = new();
    public int ServerErrors { get; private set; }

    private static HttpClient New(string baseUrl) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        CookieContainer = new CookieContainer()
    })
    { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(30) };

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    public async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> request)
    {
        var watch = Stopwatch.StartNew();
        var response = await _http.SendAsync(request());
        Latencies.Add(watch.Elapsed.TotalMilliseconds);
        if ((int)response.StatusCode >= 500)
            ServerErrors++;
        return response;
    }

    private Task<HttpResponseMessage> GetAsync(string path) => SendAsync(() => new HttpRequestMessage(HttpMethod.Get, path));

    private async Task<HttpResponseMessage> PostFormAsync(string page, string action, Dictionary<string, string> fields)
    {
        var get = await GetAsync(page);
        var match = Token().Match(await get.Content.ReadAsStringAsync());
        if (!match.Success)
            return get;
        fields["__RequestVerificationToken"] = match.Groups[1].Value;
        return await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, action) { Content = new FormUrlEncodedContent(fields) });
    }

    public async Task LoginAsync()
    {
        _http.Dispose();
        _http = New(baseUrl);
        foreach (var candidate in new[] { password, initialPassword })
        {
            var response = await PostFormAsync("/Account/Login", "/Account/Login",
                new() { ["username"] = "admin", ["password"] = candidate });
            if (response.StatusCode != HttpStatusCode.Redirect)
                continue;
            if (candidate == initialPassword)
                await PostFormAsync("/Account/ChangePassword", "/Account/ChangePassword",
                    new() { ["currentPassword"] = initialPassword, ["newPassword"] = password, ["confirmPassword"] = password });
            return;
        }
        throw new InvalidOperationException("Giriş yapılamadı.");
    }

    /// <summary>Oturum süresi (8 saat) dolduysa yeniden girer.</summary>
    private async Task EnsureSessionAsync()
    {
        if ((await GetAsync("/Portal/Operator")).StatusCode != HttpStatusCode.OK)
            await LoginAsync();
    }

    public async Task<bool> OperatorRecordAsync(string category, string title, string line, int value)
    {
        await EnsureSessionAsync();
        var response = await PostFormAsync("/Portal/Operator", "/Portal/AddOperatorRecord", new()
        {
            ["category"] = category, ["title"] = title, ["lineCode"] = line, ["impactMinutesOrQty"] = value.ToString()
        });
        return response.StatusCode == HttpStatusCode.Redirect;
    }

    public async Task<(HttpStatusCode Status, string Body)> CloseShiftAsync(object body)
    {
        await EnsureSessionAsync();
        var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "/api/v1/shift-closures") { Content = JsonContent.Create(body) });
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    public async Task<string> MetricsAsync(string token)
    {
        var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, "/metrics")
        {
            Headers = { Authorization = new("Bearer", token) }
        });
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : string.Empty;
    }

    public async Task<HttpStatusCode> BrowseAsync()
    {
        await EnsureSessionAsync();
        await GetAsync("/");
        return (await GetAsync("/health")).StatusCode;
    }
}
