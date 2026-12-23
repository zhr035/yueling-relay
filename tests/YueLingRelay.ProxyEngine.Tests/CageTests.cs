using System.Net;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class CageTests
{
    private sealed class Probe : IEgressProbe
    {
        public CageTripReason Fault;
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        {
            if (Fault == CageTripReason.ProxyDropped) throw new IOException();
            if (Fault == CageTripReason.AuthFailed) throw new ProxyException(ErrorCode.YL3010);
            string ip = direct || Fault == CageTripReason.DirectLeak ? "192.0.2.3" :
                Fault == CageTripReason.IpDrift ? "192.0.2.2" : "192.0.2.1";
            return Task.FromResult(new EgressIdentity(ip, Fault == CageTripReason.GeoViolation ? "CN" : "JP",
                null, null, null, DateTimeOffset.UtcNow));
        }
    }

    private sealed class Loopback(IPEndPoint echo) : IUpstreamConnector
    {
        public int Opens;
        public async Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target,
            IPEndPoint listener, CancellationToken ct)
        {
            Assert.Equal(RouteMode.Proxy, route.Mode);
            Opens++;
            var client = new TcpClient();
            await client.ConnectAsync(echo, ct);
            return new(client);
        }
    }

    [Theory]
    [InlineData(CageTripReason.IpDrift)]
    [InlineData(CageTripReason.GeoViolation)]
    [InlineData(CageTripReason.ProxyDropped)]
    [InlineData(CageTripReason.AuthFailed)]
    [InlineData(CageTripReason.DirectLeak)]
    [InlineData(CageTripReason.ManualLock)]
    public async Task LockClosesTunnelsAndRequiresFreshVerification(CageTripReason reason)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = limit.Token;
        using var echo = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        echo.Start();
        var upstream = new Loopback((IPEndPoint)echo.LocalEndpoint);
        await using var bridge = new LoopbackProxyBridge(connector: upstream);
        await bridge.SwitchRouteAsync(new(new(ProxyProtocol.Http, "localhost", 1234), ProfileId: "fixture"), SwitchMode.Graceful);
        var probe = new Probe();
        await using var cage = new CageSentinel(bridge, probe, new() { Enabled = true });
        Assert.True(await cage.VerifyNowAsync(ct));
        await bridge.StartAsync(ct);
        async Task<TcpClient> Open(bool locked)
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), ct);
            var stream = client.GetStream();
            await stream.WriteAsync("CONNECT test.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), ct);
            string expected = locked ?
                "HTTP/1.1 503 Service Unavailable\r\nX-YueLing-Error: YL3020\r\nConnection: close\r\nContent-Length: 0\r\n\r\n" :
                "HTTP/1.1 200 Connection Established\r\n\r\n";
            var buffer = new byte[expected.Length];
            await stream.ReadExactlyAsync(buffer, ct);
            Assert.Equal(expected, Encoding.ASCII.GetString(buffer));
            return client;
        }
        using var first = await Open(false);
        using var server = await echo.AcceptTcpClientAsync(ct);
        using var other = await Open(false);
        using var second = await echo.AcceptTcpClientAsync(ct);
        probe.Fault = reason;
        if (reason == CageTripReason.ProxyDropped)
        {
            Assert.False(await cage.VerifyNowAsync(ct));
            Assert.False(bridge.IsBreakerTripped);
        }
        if (reason == CageTripReason.ManualLock) await cage.PanicTripAsync(ct);
        else Assert.False(await cage.VerifyNowAsync(ct));
        Assert.Equal(reason, cage.Status.TripReason);
        Assert.Equal(2, cage.Status.RecentEvents[0].ClosedConnections);
        Assert.Equal(ErrorCode.YL3020, bridge.BreakerError);
        foreach (var tcp in new[] { first, other, server, second })
        {
            try { Assert.Equal(0, await tcp.GetStream().ReadAsync(new byte[1], ct)); }
            catch (IOException e) { Assert.IsType<SocketException>(e.InnerException); }
        }
        probe.Fault = CageTripReason.GeoViolation;
        Assert.False(await cage.VerifyAndResetAsync(true, ct));
        using var rejected = await Open(true);
        Assert.Equal(2, upstream.Opens);
        probe.Fault = CageTripReason.None;
        Assert.True(await cage.VerifyAndResetAsync(false, ct));
        using var restored = await Open(false);
        using var remote = await echo.AcceptTcpClientAsync(ct);
        await restored.GetStream().WriteAsync("x"u8.ToArray(), ct);
        byte[] one = new byte[1];
        await remote.GetStream().ReadExactlyAsync(one, ct);
        Assert.Equal((byte)'x', one[0]);
    }

    private sealed class RejectingConnector(ErrorCode error) : IUpstreamConnector
    {
        public List<(RouteMode Mode, string Host)> Attempts { get; } = [];
        public Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target,
            IPEndPoint listener, CancellationToken ct)
        {
            Attempts.Add((route.Mode, target!.Host));
            throw new ProxyException(error);
        }
    }

    [Theory]
    [InlineData(ErrorCode.YL3010, false, 1)]
    [InlineData(ErrorCode.YL3012, false, 3)]
    [InlineData(ErrorCode.YL3012, true, 3)]
    public async Task ProductionProbeNeverSilentlyFallsBackToDirect(ErrorCode error, bool direct, int attempts)
    {
        var reject = new RejectingConnector(error);
        var probe = new HttpEgressProbe(reject);
        var failure = await Assert.ThrowsAsync<ProxyException>(() => probe.ProbeAsync(
            new(new(ProxyProtocol.Http, "localhost", 1234)), direct, null, default));
        Assert.Equal(error, failure.Code);
        Assert.Equal(attempts, reject.Attempts.Select(x => x.Host).Distinct().Count());
        Assert.All(reject.Attempts, a => Assert.Equal(direct ? RouteMode.Direct : RouteMode.Proxy, a.Mode));
    }

    private sealed class Deferred : IEgressProbe
    {
        public TaskCompletionSource<EgressIdentity> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
            => Reply.Task.WaitAsync(ct);
    }

    [Fact]
    public async Task PanicInvalidatesInFlightReset()
    {
        await using var bridge = new LoopbackProxyBridge();
        var probe = new Deferred();
        await using var cage = new CageSentinel(bridge, probe, new() { Enabled = true, RejectDirectLeak = false });
        await cage.PanicTripAsync();
        var resetting = cage.VerifyAndResetAsync(true);
        await cage.PanicTripAsync();
        probe.Reply.SetResult(new("192.0.2.1", "SG", null, null, null, DateTimeOffset.UtcNow));
        Assert.False(await resetting);
        Assert.True(bridge.IsBreakerTripped);
        Assert.True(await cage.VerifyAndResetAsync(false));
        for (int i = 0; i < 51; i++) Assert.True(await cage.VerifyNowAsync());
        Assert.Equal(50, cage.Status.RecentEvents.Length);
    }

    [Fact]
    public async Task AcceptNewBaselineCannotOverrideFixedIpOrAllowList()
    {
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(new(new(ProxyProtocol.Http, "localhost", 1234)), SwitchMode.Graceful);
        var probe = new Probe();
        var policy = new CagePolicy { Enabled = true, AllowedCountries = ["JP"] };
        await using var cage = new CageSentinel(bridge, probe, policy);
        Assert.True(await cage.VerifyNowAsync());
        probe.Fault = CageTripReason.IpDrift;
        Assert.False(await cage.VerifyNowAsync());
        Assert.False(await cage.VerifyAndResetAsync(false));
        cage.UpdatePolicy(policy with { PinnedExitIp = "192.0.2.1" });
        Assert.False(await cage.VerifyAndResetAsync(true));
        cage.UpdatePolicy(policy with { AllowedCountries = ["US"] });
        Assert.False(await cage.VerifyAndResetAsync(true));
        cage.UpdatePolicy(policy);
        Assert.True(await cage.VerifyAndResetAsync(true));
        Assert.Equal("192.0.2.2", cage.Status.Baseline!.ExitIp);
    }

    [Fact]
    public void VendorPresetsMatchWholeDomainLabels()
    {
        var rules = RoutingRulePresets.CreateMultiAiPreset(new(AiVendor.Codex, RuleAction.Profile, "a"),
            new(AiVendor.Claude, RuleAction.FailoverGroup, "b"), new(AiVendor.Cursor, RuleAction.Profile, "c"),
            new(AiVendor.Antigravity, RuleAction.Profile, "d"));
        Assert.Equal(23, rules.Length);
        Assert.Equal("a", RuleMatcher.Match(rules, "ws.chatgpt.com", 443)!.TargetId);
        Assert.Equal(RuleAction.FailoverGroup, RuleMatcher.Match(rules, "api.anthropic.com", 443)!.Action);
        Assert.Equal("c", RuleMatcher.Match(rules, "api2.cursor.sh", 443)!.TargetId);
        Assert.Equal("d", RuleMatcher.Match(rules, "cloudcode-pa.googleapis.com", 443)!.TargetId);
        Assert.Equal(RuleAction.Direct, RuleMatcher.Match(rules, "notclaude.ai", 443)!.Action);
    }
}
