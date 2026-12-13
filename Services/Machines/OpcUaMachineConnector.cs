using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// OPC UA ile makine okuma. Oturum ilk okumada açılır ve açık tutulur; bir okuma hata verirse oturum
/// kapatılır, bir sonraki okumada (aboneliğiyle birlikte) yeniden kurulur; aralığı izleme servisi ayarlar.
/// Güvenlik: varsayılan Sign &amp; Encrypt ve güvenilen sertifika listesi (README → Gerçek PLC'ye bağlanma).
/// </summary>
public sealed class OpcUaMachineConnector(IOptions<MachineOptions> options, IHostEnvironment environment,
    ILogger<OpcUaMachineConnector> logger) : IMachineConnector
{
    private const int CertificateWarningDays = 30;

    private readonly SemaphoreSlim _gate = new(1, 1);
    // OPC UA kütüphanesinin kendi iç logları uygulamanın loguna gitmez; bağlantı olayları aşağıda ayrıca loglanır.
    private readonly ITelemetryContext _telemetry = DefaultTelemetry.Create(_ => { });
    private readonly Dictionary<string, long> _lastCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _badSignals = new(StringComparer.OrdinalIgnoreCase);
    private ApplicationConfiguration? _configuration;
    private Session? _session;
    private Subscription? _subscription;
    private ushort _namespaceIndex;

    public async Task<IReadOnlyList<MachineSnapshot>> ReadAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var session = await EnsureSessionAsync(cancellationToken);

            // Her hat için 3 sinyal.
            var identifiers = lines
                .SelectMany(line => new[] { MachineSignals.Running(line), MachineSignals.ProducedCount(line), MachineSignals.StopReason(line) })
                .ToList();
            var values = options.Value.UseSubscription
                ? await ReadSubscribedAsync(session, identifiers, cancellationToken)
                : await ReadDirectAsync(session, identifiers, cancellationToken);

            var snapshots = new List<MachineSnapshot>(lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                var (running, count, reason) = (values[i * 3], values[i * 3 + 1], values[i * 3 + 2]);
                LogQuality(identifiers[i * 3], running);
                LogQuality(identifiers[i * 3 + 1], count);
                LogQuality(identifiers[i * 3 + 2], reason);

                var snapshot = ToSnapshot(lines[i], running, count, reason, _lastCounts.GetValueOrDefault(lines[i]));
                if (snapshot is null)
                    continue; // durum bilgisi güvenilir değil: hattın son bilinen durumu korunur
                _lastCounts[lines[i]] = snapshot.ProducedCount;
                snapshots.Add(snapshot);
            }
            return snapshots;
        }
        catch
        {
            CloseSession();
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Ham OPC UA değerlerini okumaya çevirir. Yalnızca kalitesi "Good" olan değer kullanılır: çalışma bilgisi
    /// değilse hat atlanır, sayaç değilse son güvenilir sayaç korunur, neden değilse "bildirilmedi" (0).
    /// </summary>
    public static MachineSnapshot? ToSnapshot(string line, DataValue running, DataValue count, DataValue reason, long lastCount)
    {
        if (!IsUsable(running))
            return null;
        return new MachineSnapshot(line,
            Convert.ToBoolean(running.WrappedValue.AsBoxedObject()),
            IsUsable(count) ? Convert.ToInt64(count.WrappedValue.AsBoxedObject()) : lastCount,
            IsUsable(reason) ? Convert.ToInt32(reason.WrappedValue.AsBoxedObject()) : 0,
            (DateTime)running.SourceTimestamp);
    }

    private static bool IsUsable(DataValue value) => StatusCode.IsGood(value.StatusCode) && !value.WrappedValue.IsNull;

    /// <summary>Kalite bozulduğunda ve düzeldiğinde bir kez log yazar (her okumada değil).</summary>
    private void LogQuality(string identifier, DataValue value)
    {
        if (!IsUsable(value))
        {
            if (_badSignals.Add(identifier))
                logger.LogWarning("Makine sinyali kullanılmıyor: {Signal} kalitesi {Status}", identifier, value.StatusCode);
        }
        else if (_badSignals.Remove(identifier))
        {
            logger.LogInformation("Makine sinyali düzeldi: {Signal}", identifier);
        }
    }

    private async Task<IList<DataValue>> ReadDirectAsync(Session session, IReadOnlyList<string> identifiers, CancellationToken cancellationToken)
    {
        var nodes = identifiers.Select(id => new ReadValueId
        {
            NodeId = NodeFor(id, session),
            AttributeId = Attributes.Value
        }).ToArray();
        var response = await session.ReadAsync(null, 0, TimestampsToReturn.Source, nodes, cancellationToken);
        return response.Results.ToArray()!;
    }

    /// <summary>
    /// Abonelik: sunucu değişiklikleri kendisi gönderir, burada her sinyalin son değeri alınır. İlk bildirimler
    /// gelmeden değerler doğrudan okunur.
    /// shortcut: yalnızca son değer tutulur; PollSeconds'tan kısa duruşlar da kaydedilecekse bildirimler kuyruklanmalı.
    /// </summary>
    private async Task<IList<DataValue>> ReadSubscribedAsync(Session session, IReadOnlyList<string> identifiers, CancellationToken cancellationToken)
    {
        if (_subscription is null)
        {
            var subscription = new Subscription(_telemetry, new SubscriptionOptions
            {
                PublishingInterval = 1000,
                KeepAliveCount = 5,
                LifetimeCount = 100
            });
            foreach (var id in identifiers)
            {
                subscription.AddItem(new MonitoredItem(_telemetry, new MonitoredItemOptions
                {
                    DisplayName = id,
                    StartNodeId = NodeFor(id, session),
                    AttributeId = Attributes.Value,
                    SamplingInterval = 500,
                    QueueSize = 1,
                    DiscardOldest = true
                }));
            }
            session.AddSubscription(subscription);
            await subscription.CreateAsync(cancellationToken);
            _subscription = subscription;
        }
        else if (session.KeepAliveStopped || _subscription.PublishingStopped)
        {
            // Eski değerleri "güncel" diye göstermemek için hata: oturum kapanır, sonraki okumada yeniden kurulur.
            throw new InvalidOperationException("OPC UA aboneliğinden veri gelmiyor.");
        }

        var latest = _subscription.MonitoredItems.ToDictionary(item => item.DisplayName ?? string.Empty,
            item => item.LastValue is MonitoredItemNotification notification ? notification.Value : default(DataValue?));
        return identifiers.All(id => latest.GetValueOrDefault(id) is not null)
            ? identifiers.Select(id => (DataValue)latest[id]!).ToList()
            : await ReadDirectAsync(session, identifiers, cancellationToken);
    }

    private async Task<Session> EnsureSessionAsync(CancellationToken cancellationToken)
    {
        if (_session is { Connected: true })
            return _session;

        CloseSession();
        _configuration ??= await CreateConfigurationAsync();

        var settings = options.Value;
        var endpoint = await DiscoverEndpointAsync(_configuration, settings, cancellationToken);
        var configured = new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(_configuration));
        var identity = string.IsNullOrEmpty(settings.Username)
            ? new UserIdentity(new AnonymousIdentityToken())
            : new UserIdentity(settings.Username, System.Text.Encoding.UTF8.GetBytes(settings.Password ?? string.Empty));
        var session = (Session)await new DefaultSessionFactory(_telemetry).CreateAsync(_configuration, configured, false,
            !settings.Security.AutoAcceptUntrustedCertificates && endpoint.SecurityMode != MessageSecurityMode.None,
            "FabrikaVerimlilik MES", 60000, identity, default, cancellationToken);

        var index = session.NamespaceUris.GetIndex(settings.NamespaceUri);
        if (index < 0)
        {
            await session.DisposeAsync();
            throw new InvalidOperationException($"OPC UA sunucusunda '{settings.NamespaceUri}' ad alanı bulunamadı.");
        }

        _namespaceIndex = (ushort)index;
        _session = session;
        logger.LogInformation("OPC UA oturumu açıldı: {Endpoint} ({Mode}, {Policy})", endpoint.EndpointUrl,
            endpoint.SecurityMode, endpoint.SecurityPolicyUri);
        return session;
    }

    private static async Task<EndpointDescription> DiscoverEndpointAsync(ApplicationConfiguration configuration,
        MachineOptions settings, CancellationToken cancellationToken)
    {
        var url = new Uri(settings.Endpoint);
        var endpointConfiguration = EndpointConfiguration.Create(configuration);
        endpointConfiguration.OperationTimeout = 5000;
        using var discovery = await DiscoveryClient.CreateAsync(configuration, url, endpointConfiguration, ct: cancellationToken);
        var endpoints = (await discovery.GetEndpointsAsync(default, cancellationToken)).ToArray() ?? [];

        var endpoint = SelectEndpoint(endpoints, settings.Security.Mode)
            ?? throw new InvalidOperationException(
                $"OPC UA sunucusunda güvenlik modu '{settings.Security.Mode}' için uygun uç nokta yok.");

        // Sunucu kendi makine adını bildirebilir; ulaşabildiğimiz adres ayardaki adrestir.
        endpoint.EndpointUrl = new UriBuilder(endpoint.EndpointUrl ?? settings.Endpoint) { Host = url.Host, Port = url.Port }.Uri.ToString();
        return endpoint;
    }

    /// <summary>Sinyalin düğümü: Tags'te PLC etiketi verildiyse o, yoksa NamespaceUri ad alanında sinyal adı.</summary>
    private NodeId NodeFor(string signal, Session session) =>
        options.Value.Tags.TryGetValue(signal, out var tag)
            ? ExpandedNodeId.ToNodeId(ExpandedNodeId.Parse(tag), session.NamespaceUris)
            : new NodeId(signal, _namespaceIndex);
    /// <summary>İstenen moddaki uç noktalardan en güçlü politikalı olanı. SHA-1 kullanan eski politikalar seçilmez.</summary>
    public static EndpointDescription? SelectEndpoint(IEnumerable<EndpointDescription> endpoints, MachineSecurityMode mode)
    {
        var (messageMode, policies) = mode switch
        {
            MachineSecurityMode.None => (MessageSecurityMode.None, new[] { SecurityPolicies.None }),
            MachineSecurityMode.Sign => (MessageSecurityMode.Sign, StrongPolicies),
            MachineSecurityMode.SignAndEncrypt => (MessageSecurityMode.SignAndEncrypt, StrongPolicies),
            _ => (MessageSecurityMode.Invalid, Array.Empty<string>())
        };
        return endpoints
            .Where(e => e.SecurityMode == messageMode && Array.IndexOf(policies, e.SecurityPolicyUri) >= 0)
            .OrderBy(e => Array.IndexOf(policies, e.SecurityPolicyUri))
            .FirstOrDefault();
    }

    // Güçlüden zayıfa.
    private static readonly string[] StrongPolicies =
    [
        SecurityPolicies.Aes256_Sha256_RsaPss,
        SecurityPolicies.Basic256Sha256,
        SecurityPolicies.Aes128_Sha256_RsaOaep
    ];

    /// <summary>İstemci kimliği: sertifika yoksa ilk açılışta PKI klasöründe oluşturulur (depoya girmez, .gitignore).</summary>
    private async Task<ApplicationConfiguration> CreateConfigurationAsync()
    {
        var security = options.Value.Security;
        var pkiRoot = FullPath(security.PkiPath);
        var application = new ApplicationInstance(_telemetry)
        {
            ApplicationName = "FabrikaVerimlilik MES",
            ApplicationType = ApplicationType.Client
        };

        var builder = application
            .Build("urn:FabrikaVerimlilik:MES", "uri:FabrikaVerimlilik")
            .AsClient()
            .AddSecurityConfiguration(ApplicationConfigurationBuilder.CreateDefaultApplicationCertificates(
                "CN=FabrikaVerimlilik MES", CertificateStoreType.Directory, Path.Combine(pkiRoot, "own")), pkiRoot)
            .SetAutoAcceptUntrustedCertificates(security.AutoAcceptUntrustedCertificates);

        var stores = application.ApplicationConfiguration!.SecurityConfiguration;
        if (!string.IsNullOrWhiteSpace(security.TrustedPath))
            stores.TrustedPeerCertificates.StorePath = FullPath(security.TrustedPath);
        if (!string.IsNullOrWhiteSpace(security.RejectedPath))
            stores.RejectedCertificateStore!.StorePath = FullPath(security.RejectedPath);

        var configuration = await builder.CreateAsync();
        if (!await application.CheckApplicationInstanceCertificatesAsync(false))
            throw new InvalidOperationException("OPC UA uygulama sertifikası oluşturulamadı ya da geçersiz.");

        using var certificate = await CertificateIdentifierResolver.ResolveAsync(configuration.SecurityConfiguration.ApplicationCertificate!,
            null, false, null, _telemetry, CancellationToken.None);
        if (certificate is not null && certificate.NotAfter.ToUniversalTime() - DateTime.UtcNow < TimeSpan.FromDays(CertificateWarningDays))
            logger.LogWarning("OPC UA uygulama sertifikasının süresi {Date:yyyy-MM-dd} tarihinde doluyor; yenilenmeli ({Path})",
                certificate.NotAfter, pkiRoot);
        return configuration;
    }

    private string FullPath(string path) => Path.GetFullPath(path, environment.ContentRootPath);

    private void CloseSession()
    {
        _subscription = null;
        if (_session is null)
            return;
        try
        {
            // shortcut: senkron bekleme; CloseSession çağrıları async yapılırsa await'e çevrilmeli.
            _session.CloseAsync(5000, true, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "OPC UA oturumu kapatılırken hata");
        }
        _session.Dispose();
        _session = null;
    }

    public ValueTask DisposeAsync()
    {
        CloseSession();
        _gate.Dispose();
        (_telemetry as IDisposable)?.Dispose();
        return ValueTask.CompletedTask;
    }
}
