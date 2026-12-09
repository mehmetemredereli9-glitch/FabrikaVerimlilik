// OPC UA istemci kütüphanesinin (1.5.x) bazı yardımcıları yeni sürümde "eski" (Obsolete) olarak işaretli;
// davranışları doğru ve 1.5 hattında destekleniyor. 2.x'e geçişte async karşılıklarıyla değiştirilecek.
#pragma warning disable CS0618

using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace FabrikaVerimlilik.Services;

/// <summary>
/// OPC UA ile makine okuma. Oturum ilk okumada açılır ve açık tutulur; bir okuma hata verirse oturum
/// kapatılır, bir sonraki okumada yeniden kurulur (izleme servisi aralığı ayarlar).
/// Bağlantı güvenliği: demo / simülatör için "None" uç noktası kullanılır. Gerçek fabrika ağında
/// Sign &amp; Encrypt uç noktası ve güvenilir sertifika listesi kullanılmalıdır (README → Makine bağlantısı).
/// </summary>
public sealed class OpcUaMachineConnector(IOptions<MachineOptions> options, IHostEnvironment environment,
    ILogger<OpcUaMachineConnector> logger) : IMachineConnector
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ApplicationConfiguration? _configuration;
    private Session? _session;
    private ushort _namespaceIndex;

    public async Task<IReadOnlyList<MachineSnapshot>> ReadAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var session = await EnsureSessionAsync(cancellationToken);

            // Her hat için 3 sinyal tek istekte okunur.
            var nodes = new ReadValueIdCollection();
            foreach (var line in lines)
            {
                nodes.Add(Value(MachineSignals.Running(line)));
                nodes.Add(Value(MachineSignals.ProducedCount(line)));
                nodes.Add(Value(MachineSignals.StopReason(line)));
            }

            var response = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, nodes, cancellationToken);
            var results = response.Results;

            var snapshots = new List<MachineSnapshot>(lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                var running = results[i * 3];
                var count = results[i * 3 + 1];
                var reason = results[i * 3 + 2];
                if (StatusCode.IsBad(running.StatusCode))
                    continue; // bu hat sunucuda yayınlanmıyor
                snapshots.Add(new MachineSnapshot(lines[i],
                    Convert.ToBoolean(running.Value),
                    StatusCode.IsBad(count.StatusCode) ? 0 : Convert.ToInt64(count.Value ?? 0L),
                    StatusCode.IsBad(reason.StatusCode) ? 0 : Convert.ToInt32(reason.Value ?? 0)));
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

    private ReadValueId Value(string identifier) => new()
    {
        NodeId = new NodeId(identifier, _namespaceIndex),
        AttributeId = Attributes.Value
    };

    private async Task<Session> EnsureSessionAsync(CancellationToken cancellationToken)
    {
        if (_session is { Connected: true })
            return _session;

        CloseSession();
        _configuration ??= await CreateConfigurationAsync();

        var settings = options.Value;
        var endpoint = CoreClientUtils.SelectEndpoint(_configuration, settings.Endpoint, false, 5000);
        var configured = new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(_configuration));
        var session = await Session.Create(_configuration, configured, false, "FabrikaVerimlilik MES", 60000,
            new UserIdentity(new AnonymousIdentityToken()), null, cancellationToken);

        var index = session.NamespaceUris.GetIndex(settings.NamespaceUri);
        if (index < 0)
        {
            session.Dispose();
            throw new InvalidOperationException($"OPC UA sunucusunda '{settings.NamespaceUri}' ad alanı bulunamadı.");
        }

        _namespaceIndex = (ushort)index;
        _session = session;
        logger.LogInformation("OPC UA oturumu açıldı: {Endpoint}", endpoint.EndpointUrl);
        return session;
    }

    /// <summary>İstemci kimliği: sertifika ilk açılışta "pki" klasöründe oluşturulur (depoya girmez, .gitignore).</summary>
    private async Task<ApplicationConfiguration> CreateConfigurationAsync()
    {
        var pkiRoot = Path.Combine(environment.ContentRootPath, "pki");
        var application = new ApplicationInstance
        {
            ApplicationName = "FabrikaVerimlilik MES",
            ApplicationType = ApplicationType.Client
        };

        var configuration = await application
            .Build("urn:FabrikaVerimlilik:MES", "uri:FabrikaVerimlilik")
            .AsClient()
            .AddSecurityConfiguration("CN=FabrikaVerimlilik MES", pkiRoot)
            .SetAutoAcceptUntrustedCertificates(true)
            .Create();

        await application.CheckApplicationInstanceCertificates(false);
        return configuration;
    }

    private void CloseSession()
    {
        if (_session is null)
            return;
        try
        {
            _session.Close();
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
        return ValueTask.CompletedTask;
    }
}
