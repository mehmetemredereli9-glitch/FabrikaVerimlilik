using System.Diagnostics;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Opc.Ua;

namespace FabrikaVerimlilik.Tests;

/// <summary>Bağımsız OPC UA sunucusu (Microsoft opc-plc, Docker) gerekir; adres verilmediyse test atlanır.</summary>
public sealed class OpcPlcFactAttribute : FactAttribute
{
    public const string Variable = "FV_TEST_OPCPLC";

    public OpcPlcFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"opc-plc testi: {Variable} ayarlanmadı (Docker ile CI'da çalışır).";
    }
}

/// <summary>
/// Bizim simülatörümüz değil, Microsoft'un endüstriyel test sunucusu (mcr.microsoft.com/iotedge/opc-plc).
/// Connector ona SignAndEncrypt + kullanıcı adı/şifreyle bağlanır; sunucu sertifikası elle güvenilir yapılır.
/// </summary>
public sealed class OpcPlcTests : IDisposable
{
    // Test sabitleri: CI'daki opc-plc konteyneri bu kullanıcıyla başlatılır (.github/workflows/ci.yml).
    public const string User = "fv-test";
    public const string Password = "fv-test-parola";
    private const string PlcNamespace = "http://microsoft.com/Opc/OpcPlc/";

    private readonly string _root = Directory.CreateTempSubdirectory("fv-opcplc-").FullName;
    private readonly string _endpoint = Environment.GetEnvironmentVariable(OpcPlcFactAttribute.Variable)!;
    private readonly string? _container = Environment.GetEnvironmentVariable("FV_TEST_OPCPLC_CONTAINER");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private OpcUaMachineConnector Connector() => new(
        Options.Create(new MachineOptions
        {
            Endpoint = _endpoint,
            Username = User,
            Password = Password,
            NamespaceUri = PlcNamespace,
            // Hat sinyalleri opc-plc'nin gerçek düğümlerine eşlenir; StopReason eşlenmez (düğüm yok → "Good" değil → 0).
            Tags = new(StringComparer.OrdinalIgnoreCase)
            {
                ["HAT-01.Running"] = $"nsu={PlcNamespace};s=AlternatingBoolean",
                ["HAT-01.ProducedCount"] = $"nsu={PlcNamespace};s=StepUp"
            },
            Security = new() { Mode = MachineSecurityMode.SignAndEncrypt, AutoAcceptUntrustedCertificates = false, PkiPath = "client" }
        }),
        new HostingEnvironment { ContentRootPath = _root }, NullLogger<OpcUaMachineConnector>.Instance);

    private static readonly string[] Line = ["HAT-01"];

    /// <summary>İlk bağlantı reddedilir (otomatik kabul kapalı); reddedilen sunucu sertifikası trusted'a taşınır.</summary>
    private async Task<OpcUaMachineConnector> TrustedConnectorAsync()
    {
        var connector = Connector();
        await Assert.ThrowsAnyAsync<ServiceResultException>(() => connector.ReadAsync(Line, CancellationToken.None));
        TrustRejectedCertificates(Path.Combine(_root, "client"));
        return connector;
    }

    [OpcPlcFact]
    public async Task ReadsIncreasingCounter_OverSignAndEncrypt_WithManuallyTrustedCertificate()
    {
        await using var connector = await TrustedConnectorAsync();

        var first = Assert.Single(await connector.ReadAsync(Line, CancellationToken.None));
        await Task.Delay(TimeSpan.FromSeconds(3));
        var second = Assert.Single(await connector.ReadAsync(Line, CancellationToken.None));

        Assert.True(second.ProducedCount > first.ProducedCount, $"StepUp artmadı: {first.ProducedCount} → {second.ProducedCount}");
        Assert.Equal(0, second.StopReason);
        Assert.NotNull(second.SourceTimeUtc);
    }

    [OpcPlcFact]
    public async Task Reconnects_AfterServerContainerRestarts()
    {
        Assert.False(string.IsNullOrEmpty(_container), "FV_TEST_OPCPLC_CONTAINER ayarlanmadı.");
        await using var connector = await TrustedConnectorAsync();
        Assert.Single(await connector.ReadAsync(Line, CancellationToken.None));

        await DockerAsync("stop", _container!);
        await Assert.ThrowsAnyAsync<Exception>(() => connector.ReadAsync(Line, CancellationToken.None));
        await DockerAsync("start", _container!);

        // Bağlantı geri gelince aynı connector yeni oturum açar (izleme servisi arada üstel geri çekilmeyle bekler).
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (true)
        {
            try
            {
                Assert.Single(await connector.ReadAsync(Line, CancellationToken.None));
                return;
            }
            catch (Exception) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }

    /// <summary>Elle güven verme: reddedilen sertifikalar {pki}/trusted/certs klasörüne taşınır (README'deki adım).</summary>
    public static void TrustRejectedCertificates(string pkiRoot)
    {
        var rejected = Path.Combine(pkiRoot, "rejected");
        var trusted = Directory.CreateDirectory(Path.Combine(pkiRoot, "trusted", "certs")).FullName;
        var files = Directory.Exists(rejected) ? Directory.GetFiles(rejected, "*.der", SearchOption.AllDirectories) : [];
        Assert.NotEmpty(files);
        foreach (var file in files)
            File.Move(file, Path.Combine(trusted, Path.GetFileName(file)), overwrite: true);
    }

    private static async Task DockerAsync(string command, string container)
    {
        using var process = Process.Start(new ProcessStartInfo("docker", [command, container]) { RedirectStandardOutput = true })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }
}
