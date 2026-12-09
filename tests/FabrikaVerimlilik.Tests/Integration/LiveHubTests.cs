using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FabrikaVerimlilik.Hubs;
using FabrikaVerimlilik.Services;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace FabrikaVerimlilik.Tests.Integration;

/// <summary>
/// Canlı ekran kanalı uçtan uca: gerçek SignalR istemcisi bellekteki uygulamaya bağlanır.
/// Oturumsuz bağlantı reddedilir, API'den kapatılan vardiya bağlı ekrana anında düşer,
/// yönetim olaylarını (kilit açma) saha personeli almaz.
/// </summary>
public class LiveHubTests : IClassFixture<TestAppFactory>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private readonly TestAppFactory _factory;

    public LiveHubTests(TestAppFactory factory) => _factory = factory;

    private async Task<(HubConnection Connection, Inbox Inbox)> ConnectAsync(string role)
    {
        _ = _factory.Server; // uygulamayı başlat
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri("https://localhost" + LiveHub.Path), options =>
            {
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling; // bellekteki test sunucusu WebSocket açmaz
                options.Headers[TestAppFactory.RoleHeader] = role;
            })
            .Build();

        var inbox = new Inbox();
        connection.On<JsonElement>(LiveHub.ClientMethod, inbox.Add);
        await connection.StartAsync();
        return (connection, inbox);
    }

    [Fact]
    public async Task Anonymous_CannotConnect()
    {
        var response = await _factory.CreateClientAs(role: null).PostAsync(LiveHub.Path + "/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ShiftClosedThroughTheApi_ReachesAConnectedOperatorScreen()
    {
        var (connection, inbox) = await ConnectAsync(AppRoles.Worker);
        await using var _ = connection;

        var created = await _factory.CreateClientAs(AppRoles.Engineer).PostAsJsonAsync("/api/v1/shift-closures", new
        {
            shiftCode = "LIVE-01", shiftName = "1. Vardiya (08:00-16:00)", lineCode = "HAT-03",
            plannedUnits = 360, producedUnits = 318, scrapUnits = 14, downtimeMinutes = 53
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var update = await inbox.NextAsync(u => u.GetProperty("kind").GetString() == "closure");
        Assert.Equal("HAT-03", update.GetProperty("line").GetString());
        Assert.Contains("LIVE-01", update.GetProperty("detail").GetString());
        Assert.Equal("success", update.GetProperty("severity").GetString());
    }

    [Fact]
    public async Task ManagementEvents_ReachManagers_ButNotOperators()
    {
        var (engineer, engineerInbox) = await ConnectAsync(AppRoles.Engineer);
        var (worker, workerInbox) = await ConnectAsync(AppRoles.Worker);
        await using var _ = engineer;
        await using var __ = worker;

        var publisher = _factory.Services.GetRequiredService<ILiveUpdatePublisher>();
        await publisher.PublishAsync(new[]
        {
            new LiveUpdate("closure-lock", "HAT-01 kapanışının kilidi açıldı", "VRD-TEST", "HAT-01", LiveAudience.Managers, "warning"),
            new LiveUpdate("loss", "HAT-01 hattında duruş", "DUR-TEST", "HAT-01", LiveAudience.Everyone, "danger")
        });

        var forEngineer = await engineerInbox.NextAsync(u => true);
        Assert.Equal("closure-lock", forEngineer.GetProperty("kind").GetString());

        // Operatörün ilk aldığı olay herkese açık olan: kilit olayı ona hiç gönderilmedi.
        var forWorker = await workerInbox.NextAsync(u => true);
        Assert.Equal("loss", forWorker.GetProperty("kind").GetString());
        Assert.DoesNotContain(workerInbox.All, u => u.GetProperty("kind").GetString() == "closure-lock");
    }

    /// <summary>Gelen olayları toplar; testte "şu türden bir olay gelene kadar bekle" için.</summary>
    private sealed class Inbox
    {
        private readonly List<JsonElement> _items = new();
        private readonly SemaphoreSlim _signal = new(0);
        private int _read;

        public IReadOnlyList<JsonElement> All { get { lock (_items) return _items.ToList(); } }

        public void Add(JsonElement item)
        {
            lock (_items) _items.Add(item.Clone());
            _signal.Release();
        }

        public async Task<JsonElement> NextAsync(Func<JsonElement, bool> match)
        {
            using var timeout = new CancellationTokenSource(Wait);
            while (true)
            {
                await _signal.WaitAsync(timeout.Token);
                JsonElement item;
                lock (_items) item = _items[_read++];
                if (match(item))
                    return item;
            }
        }
    }
}
