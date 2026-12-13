using FabrikaVerimlilik.Services;
using Opc.Ua;

namespace FabrikaVerimlilik.Tests;

public class MachineSecurityTests
{
    private static EndpointDescription Endpoint(MessageSecurityMode mode, string policy) =>
        new() { SecurityMode = mode, SecurityPolicyUri = policy };

    private static readonly EndpointDescription[] Endpoints =
    [
        Endpoint(MessageSecurityMode.None, SecurityPolicies.None),
        Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic128Rsa15),
        Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic256Sha256),
        Endpoint(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Aes256_Sha256_RsaPss),
        Endpoint(MessageSecurityMode.Sign, SecurityPolicies.Aes128_Sha256_RsaOaep)
    ];

    [Theory]
    [InlineData(MachineSecurityMode.None, SecurityPolicies.None)]
    [InlineData(MachineSecurityMode.Sign, SecurityPolicies.Aes128_Sha256_RsaOaep)]
    [InlineData(MachineSecurityMode.SignAndEncrypt, SecurityPolicies.Aes256_Sha256_RsaPss)]
    public void SelectEndpoint_PicksStrongestPolicyOfMode(MachineSecurityMode mode, string expected) =>
        Assert.Equal(expected, OpcUaMachineConnector.SelectEndpoint(Endpoints, mode)!.SecurityPolicyUri);

    [Fact]
    public void SelectEndpoint_NeverFallsBackToWeakerModeOrPolicy()
    {
        var weak = new[] { Endpoints[0], Endpoints[1] };
        Assert.Null(OpcUaMachineConnector.SelectEndpoint(weak, MachineSecurityMode.SignAndEncrypt));
    }

    [Fact]
    public void Defaults_AreSecure()
    {
        var options = new MachineOptions();
        Assert.Equal(MachineSecurityMode.SignAndEncrypt, options.Security.Mode);
        Assert.False(options.Security.AutoAcceptUntrustedCertificates);
        Assert.False(options.UseSubscription);
    }

    [Fact]
    public void ModeNone_IsRejectedOutsideDevelopment()
    {
        var options = new MachineOptions { Security = new() { Mode = MachineSecurityMode.None } };
        Assert.NotNull(options.SecurityError(isDevelopment: false));
        Assert.Null(options.SecurityError(isDevelopment: true));
        Assert.Null(new MachineOptions().SecurityError(isDevelopment: false));
    }

    [Fact]
    public void ToSnapshot_UsesOnlyGoodValues()
    {
        var bad = new DataValue(new Variant(false), StatusCodes.BadSensorFailure);
        var uncertain = new DataValue(new Variant(999L), StatusCodes.UncertainLastUsableValue);
        var good = new DataValue(new Variant(true), StatusCodes.Good, new DateTime(2026, 12, 9, 12, 59, 0, DateTimeKind.Utc));

        Assert.Null(OpcUaMachineConnector.ToSnapshot("HAT-01", bad, good, good, 0));

        var snapshot = OpcUaMachineConnector.ToSnapshot("HAT-01", good, uncertain, bad, lastCount: 42)!;
        Assert.Equal(42, snapshot.ProducedCount);
        Assert.Equal(0, snapshot.StopReason);
        Assert.Equal((DateTime)good.SourceTimestamp, snapshot.SourceTimeUtc);
    }

    [Fact]
    public void SourceClock_FallsBackToServerTime_WhenStampIsInvalid()
    {
        var now = new DateTime(2026, 12, 9, 13, 0, 0, DateTimeKind.Utc);
        Assert.Equal(now.AddMinutes(-3), SourceClock.Resolve(now.AddMinutes(-3), now));
        Assert.Equal(now, SourceClock.Resolve(null, now));
        Assert.Equal(now, SourceClock.Resolve(DateTime.MinValue, now));
        Assert.Equal(now, SourceClock.Resolve(now.AddHours(1), now));
        Assert.Equal(now, SourceClock.Resolve(now.AddDays(-2), now));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(4, 16)]
    [InlineData(5, 30)]
    [InlineData(1000, 30)]
    public void Backoff_GrowsExponentially_UpTo30Seconds(int failures, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), MachineMonitorService.Backoff(failures));
}
