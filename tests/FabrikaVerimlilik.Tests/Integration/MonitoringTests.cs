using System.Net;
using System.Net.Http.Headers;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FabrikaVerimlilik.Tests.Integration;

public class MonitoringTests
{
    private const string Token = "test-izleme-anahtari-123";

    private static TestAppFactory Factory(params (string Key, string Value)[] settings) =>
        new() { Settings = settings.ToDictionary(s => s.Key, s => (string?)s.Value) };

    private static HttpClient Client(TestAppFactory factory, string? token)
    {
        var client = factory.CreateClientAs(null);
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")] // herkese açık demo
    public async Task MetricsEndpoint_DoesNotExist_UnlessEnabled(string publicDemo)
    {
        using var factory = Factory(("Demo:QuickLogin", publicDemo));

        var response = await Client(factory, Token).GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("yanlis-anahtar-0000000")]
    public async Task MetricsEndpoint_InPublicDemo_RejectsWithoutTheToken(string? token)
    {
        using var factory = Factory(("Demo:QuickLogin", "true"), ("Monitoring:Enabled", "true"), ("Monitoring:Token", Token));

        var response = await Client(factory, token).GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void EnablingWithoutToken_FailsAtStartup()
    {
        using var factory = Factory(("Monitoring:Enabled", "true"));

        Assert.ThrowsAny<Exception>(() => factory.CreateClientAs(null));
    }

    [Fact]
    public async Task MetricsEndpoint_ExposesApplicationMetrics()
    {
        var backups = Directory.CreateTempSubdirectory("fv-izleme-").FullName;
        try
        {
            using var factory = Factory(("Monitoring:Enabled", "true"), ("Monitoring:Token", Token),
                ("Demo:InProcessSimulators", "true"), ("Erp:Enabled", "true"), ("Erp:BaseUrl", "http://localhost"),
                ("Machines:Enabled", "true"), ("Backup:Enabled", "true"), ("Storage:BackupDirectory", backups));
            var client = Client(factory, Token);
            var collector = factory.Services.GetServices<IHostedService>().OfType<MonitoringCollector>().Single();
            factory.Services.GetRequiredService<AppMetrics>().ShiftClosure("HAT-01", "closed");

            string[] expected =
            [
                "fv_erp_outbox_messages", "status=\"pending\"", "status=\"failed\"", "status=\"sent\"",
                "fv_machine_connected", "line=\"HAT-01\"", "fv_backup_age_seconds", "fv_backup_restore_test_success",
                "fv_alarms_open", "fv_shift_closures_total", "http_server_request_duration_seconds"
            ];
            var body = "";
            // Yedek ve geri yükleme testi arka planda alınır; ölçüm görünene kadar yeniden tazelenir.
            for (var attempt = 0; attempt < 60 && !expected.All(body.Contains); attempt++)
            {
                await Task.Delay(500);
                await collector.CollectAsync(CancellationToken.None);
                body = await client.GetStringAsync("/metrics");
            }

            Assert.All(expected, name => Assert.Contains(name, body));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(backups, true); } catch (IOException) { }
        }
    }
}
