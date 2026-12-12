#pragma warning disable CS0618 // OPC UA kütüphanesinin 1.5 hattındaki eski işaretli yardımcıları

using System.Net;
using System.Net.Sockets;
using FabrikaVerimlilik.PlcSimulator;
using FabrikaVerimlilik.Services;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Configuration;

namespace FabrikaVerimlilik.Tests;

/// <summary>Gerçek connector, simülatörün sunucusuna şifreli uç noktadan bağlanır (localhost, geçici PKI).</summary>
public sealed class OpcUaLoginTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("fv-opcua-").FullName;
    private readonly RecordingLogger _log = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private OpcUaMachineConnector Connector(int port, string? username = null, string? password = null) => new(
        Options.Create(new MachineOptions
        {
            Endpoint = $"opc.tcp://localhost:{port}",
            Username = username,
            Password = password,
            Security = new() { PkiPath = "client", AutoAcceptUntrustedCertificates = true }
        }),
        new HostingEnvironment { ContentRootPath = _root }, _log);

    [Fact]
    public async Task Login_AcceptsRightPassword_AndRejectsWrongOne()
    {
        var port = FreePort();
        var application = new ApplicationInstance { ApplicationName = "Test PLC", ApplicationType = ApplicationType.Server };
        await application
            .Build("urn:FabrikaVerimlilik:TestPlc", "uri:FabrikaVerimlilik")
            .AsServer(new[] { $"opc.tcp://localhost:{port}" })
            .AddSignAndEncryptPolicies()
            .AddUserTokenPolicy(UserTokenType.UserName)
            .AddSecurityConfiguration("CN=Test PLC", Path.Combine(_root, "server"))
            .SetAutoAcceptUntrustedCertificates(true)
            .Create();
        await application.CheckApplicationInstanceCertificates(false);
        var server = new SimulatorServer(new[] { new LineSimulator("HAT-01", 60) }, "mes", "test-parolasi");
        await application.Start(server);
        try
        {
            await using var right = Connector(port, "mes", "test-parolasi");
            var snapshot = Assert.Single(await right.ReadAsync(new[] { "HAT-01" }, CancellationToken.None));
            Assert.True(snapshot.Running);

            await using var wrong = Connector(port, "mes", "yanlis");
            var error = await Assert.ThrowsAsync<ServiceResultException>(
                () => wrong.ReadAsync(new[] { "HAT-01" }, CancellationToken.None));
            Assert.Equal((uint)StatusCodes.BadUserAccessDenied, error.StatusCode);
            Assert.DoesNotContain(_log.Messages, m => m.Contains("test-parolasi") || m.Contains("yanlis"));
        }
        finally
        {
            server.Stop();
        }
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(90, false)]
    public async Task AppCertificate_ExpiringWithin30Days_IsLogged(int daysLeft, bool warns)
    {
        using var certificate = CertificateFactory
            .CreateCertificate("urn:FabrikaVerimlilik:MES", "FabrikaVerimlilik MES", "CN=FabrikaVerimlilik MES",
                new List<string> { Utils.GetHostName() })
            .SetNotBefore(DateTime.UtcNow.AddDays(-1))
            .SetNotAfter(DateTime.UtcNow.AddDays(daysLeft))
            .CreateForRSA();
        certificate.AddToStore(CertificateStoreType.Directory, Path.Combine(_root, "client", "own"));

        // Sunucu yok: sertifika bağlantıdan önce yüklenip denetlenir, ardından bağlantı hata verir.
        await using var connector = Connector(FreePort());
        await Assert.ThrowsAnyAsync<Exception>(() => connector.ReadAsync(new[] { "HAT-01" }, CancellationToken.None));

        Assert.Equal(warns, _log.Messages.Any(m => m.Contains("süresi")));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class RecordingLogger : ILogger<OpcUaMachineConnector>
    {
        public List<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
