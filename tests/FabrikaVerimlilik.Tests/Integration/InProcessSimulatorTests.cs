using FabrikaVerimlilik.Data;
using FabrikaVerimlilik.Models.Entities;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>Canlı demonun uygulama içi sahte ERP'si, sahte makinesi ve salt okunur Swagger'ı.</summary>
public class InProcessSimulatorTests
{
    private static TestAppFactory Demo(bool simulators = true) => new()
    {
        Settings = new Dictionary<string, string?>
        {
            ["Demo:QuickLogin"] = "true",
            ["Demo:InProcessSimulators"] = simulators ? "true" : "false",
            ["Seed:DemoData"] = "true",
            ["Erp:Enabled"] = simulators ? "true" : "false",
            ["Erp:BaseUrl"] = "http://localhost",
            ["Erp:OutboundApiKey"] = "test-anahtari",
            ["Erp:PollSeconds"] = "1",
            ["Machines:Enabled"] = simulators ? "true" : "false",
            ["Machines:PollSeconds"] = "1"
        }
    };

    /// <summary>Test sunucusunda ağ yok: ERP istemcisinin "kendi adresine" isteği bellekteki sunucuya gider.</summary>
    private static WebApplicationFactory<Program> Loopback(TestAppFactory factory) =>
        factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
            s.AddHttpClient<IErpClient, ErpHttpClient>().ConfigurePrimaryHttpMessageHandler(sp => new LoopbackHandler(sp))));

    /// <summary>Sunucuyu gönderim anında alır; factory.Server'a açılış sırasında erişmek ikinci bir uygulama başlatır.</summary>
    private sealed class LoopbackHandler(IServiceProvider services) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var server = (TestServer)services.GetRequiredService<IServer>();
            using var invoker = new HttpMessageInvoker(server.CreateHandler());
            return await invoker.SendAsync(request, cancellationToken);
        }
    }

    private static async Task<T> WaitFor<T>(WebApplicationFactory<Program> app, Func<AppDbContext, Task<T>> query, Func<T, bool> done)
    {
        for (var i = 0; ; i++)
        {
            using var scope = app.Services.CreateScope();
            var result = await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
            if (done(result) || i >= 150)
                return result;
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Confirmations_ReachTheFakeErp_AndOneWaitsForRetry()
    {
        using var factory = Demo();
        using var app = Loopback(factory);
        app.CreateClient();

        var messages = await WaitFor(app, db => db.ErpOutbox.AsNoTracking().ToListAsync(),
            m => m.Count == 6 && m.Count(x => x.Status == ErpOutboxStatus.Sent) == 5 && m.All(x => x.Attempts > 0));

        Assert.Equal(5, messages.Count(m => m.Status == ErpOutboxStatus.Sent));
        var waiting = Assert.Single(messages, m => m.Status == ErpOutboxStatus.Pending);
        Assert.Contains("503", waiting.LastError);
    }

    [Fact]
    public async Task FakeMachine_OpensADowntimeRecord()
    {
        using var factory = Demo();
        using var app = Loopback(factory);
        app.CreateClient();

        var record = await WaitFor(app,
            db => db.OperationTaskRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Owner == MachineSignals.Owner && r.LineCode == "HAT-03"),
            r => r is not null);

        Assert.NotNull(record);
    }

    [Fact]
    public async Task FlagOff_RunsNoSimulator()
    {
        using var factory = Demo(simulators: false);
        var client = factory.CreateClientAs(role: null);

        var services = factory.Services.GetServices<IHostedService>().ToList();
        Assert.DoesNotContain(services, s => s is DemoErpSeeder or MachineMonitorService);
        Assert.Null(factory.Services.GetService<IMachineConnector>());
        var response = await client.PostAsync(InProcessSimulators.ConfirmationPath, new StringContent("{}"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_InPublicDemo_AllowsOnlyGet()
    {
        using var factory = Demo(simulators: false);
        var anonymous = factory.CreateClientAs(role: null);

        var script = await anonymous.GetStringAsync("/swagger/index.js");
        Assert.Contains("\"supportedSubmitMethods\":[\"get\"]", script);
        Assert.Contains("/api/", await anonymous.GetStringAsync("/openapi/v1.json"));
    }

    [Fact]
    public async Task Swagger_OutsideDemo_StaysClosed()
    {
        using var factory = new TestAppFactory();
        var anonymous = factory.CreateClientAs(role: null);

        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await anonymous.GetAsync("/swagger/index.js")).StatusCode);
    }
}
