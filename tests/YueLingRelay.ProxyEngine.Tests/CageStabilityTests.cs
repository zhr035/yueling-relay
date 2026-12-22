using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class CageStabilityTests : IDisposable
{
    private readonly CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
    private CancellationToken Ct => limit.Token;
    public void Dispose() => limit.Dispose();
    private const string V4 = "198.51.100.1", V6 = "2001:db8::1";
    private static readonly Profile Node = new("A", "A", ProxyProtocol.Http, "127.0.0.1", 3128, "");
    private static readonly CagePolicy Policy = new() { Enabled = true };
    private static RelaySettings Settings => RelaySettings.Default with
    {
        Profiles = [Profile.Direct, Node], ActiveProfileId = Node.Id, CagePolicy = Policy,
        ClientChannels = [.. Enumerable.Range(1, 5).Select(i => new ClientChannelConfig($"app{i}", $"App{i}", AiVendor.Custom))]
    };

    private sealed class Probe : IEgressProbe
    {
        public string Ip = V4;
        public string? Direct;
        public int ProxyCalls, DirectCalls, Fresh;
        public Task? Hold;
        public Action<int>? OnProxy;
        public AddressFamily? Requested;
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
            => ProbeAsync(route, direct, listener, null, false, ct);

        public async Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener,
            AddressFamily? family, bool bypassCache, CancellationToken ct)
        {
            var ip = Ip;
            if (direct)
            {
                Interlocked.Increment(ref DirectCalls);
                Requested = family;
                ip = Direct ?? (ip == V6 ? "2001:db8::99" : "192.0.2.99");
            }
            else
            {
                int count = Interlocked.Increment(ref ProxyCalls);
                OnProxy?.Invoke(count);
                ip = Ip;
                if (bypassCache) Interlocked.Increment(ref Fresh);
                if (Hold != null) await Hold.WaitAsync(ct);
            }
            return new(ip, "JP", null, null, null, DateTimeOffset.UtcNow);
        }
    }

    private sealed class Events : ISystemEventSource
    {
        public event Action? SystemResumed;
        public event Action? NetworkChanged;
        public void Raise(bool resume) { if (resume) SystemResumed?.Invoke(); else NetworkChanged?.Invoke(); }
        public void Dispose() { }
    }

    private async Task WaitFor(Func<bool> ready)
    {
        while (!ready()) await Task.Delay(5, Ct);
    }

    [Fact]
    public void OnlyNewPoliciesDefaultTo120Seconds()
    {
        foreach (int value in new[] { 10, 30, 300 })
        {
            var old = JsonSerializer.Deserialize<CagePolicy>($"{{\"checkIntervalSeconds\":{value}}}", JsonSerializerOptions.Web)!;
            old.Validate();
            Assert.Equal(value, old.CheckIntervalSeconds);
        }
        Assert.Equal(120, new CagePolicy().CheckIntervalSeconds);
    }

    [Fact]
    public async Task FiveIsolatedLanesShareOneFlightAndOneDirectCheck()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { Hold = gate.Task };
        await using var pool = new AppBridgePool(probe: probe);
        await pool.SyncSettingsAsync(Settings, SwitchMode.Graceful, Ct);
        var lanes = Settings.ClientChannels.Select(c => pool.GetOrCreateLane(c.AppKey)).ToArray();
        await Task.WhenAll(lanes.Select(l => l.Bridge.StartAsync(Ct)));
        await WaitFor(() => lanes.All(l => l.Cage.Status.State == CageState.Verifying));
        gate.SetResult();
        await WaitFor(() => lanes.All(l => l.Cage.Status.State == CageState.Clear));
        Assert.Equal((1, 1), (probe.ProxyCalls, probe.DirectCalls));
        Assert.Equal(0, probe.Fresh);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EventInvalidatesSharedResults(bool resume)
    {
        var probe = new Probe();
        using var events = new Events();
        await using var pool = new AppBridgePool(probe: probe, events: events);
        await pool.SyncSettingsAsync(Settings, SwitchMode.Graceful, Ct);
        var lanes = new[] { pool.GlobalBridge, pool.GetOrCreateLane("app1").Bridge };
        await Task.WhenAll(lanes.Select(l => l.StartAsync(Ct)));
        await WaitFor(() => lanes.All(l => !l.Registry.NeedsApproval));
        events.Raise(resume);
        Assert.All(lanes, b => Assert.True(b.Registry.NeedsApproval));
        await WaitFor(() => lanes.All(l => !l.Registry.NeedsApproval));
        Assert.Equal((2, 2), (probe.ProxyCalls, probe.DirectCalls));
    }

    [Fact]
    public async Task ManualChecksAlwaysBypassAutomaticResult()
    {
        var probe = new Probe();
        await using var pool = new AppBridgePool(probe: probe);
        await pool.SyncSettingsAsync(Settings, SwitchMode.Graceful, Ct);
        await pool.GlobalBridge.StartAsync(Ct);
        var cage = pool.GlobalCage;
        await WaitFor(() => cage.Status.State == CageState.Clear);
        Assert.True(await cage.PinCurrentBaselineAsync(Ct));
        Assert.True(await cage.VerifyAndResetAsync(false, Ct));
        probe.Ip = "198.51.100.2";
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.Equal(CageTripReason.IpDrift, cage.Status.TripReason);
        Assert.Equal((4, 3), (probe.ProxyCalls, probe.Fresh));
    }

    [Fact]
    public async Task NewFamilyRequiresFreshConfirmationAndPreservesBothBaselines()
    {
        var probe = new Probe { Ip = "::ffff:" + V4 };
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, probe, Policy);
        Assert.True(await cage.VerifyNowAsync(Ct));
        Assert.Equal(V4, cage.Status.Baseline!.ExitIp);
        probe.Ip = V6;
        Assert.True(await cage.VerifyNowAsync(Ct));
        Assert.Equal((3, 3, 3), (probe.ProxyCalls, probe.Fresh, probe.DirectCalls));
        Assert.Equal(AddressFamily.InterNetworkV6, probe.Requested);
        probe.Ip = V4;
        Assert.True(await cage.VerifyNowAsync(Ct));
        probe.Ip = V6;
        Assert.True(await cage.VerifyNowAsync(Ct));
        Assert.Equal(5, probe.ProxyCalls);
        cage.UpdatePolicy(Policy with { PinnedExitIp = V4 });
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.Equal(6, probe.ProxyCalls);
        Assert.Equal(CageTripReason.IpDrift, cage.Status.TripReason);
        Assert.True(bridge.IsBreakerTripped);
    }

    [Fact]
    public async Task CrossFamilyComparisonCannotAuthorize()
    {
        var probe = new Probe { Ip = V6 };
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, probe, Policy);
        Assert.True(await cage.VerifyNowAsync(Ct));
        probe.Direct = "192.0.2.12";
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.True(bridge.Registry.NeedsApproval);
        Assert.Equal(CageState.Armed, cage.Status.State);
        Assert.Equal(CageTripReason.ProbeUnavailable, cage.Status.TripReason);
    }

    [Fact]
    public async Task UnstableNewFamilyNeverReplacesOriginalBaseline()
    {
        var probe = new Probe();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, probe, Policy);
        Assert.True(await cage.VerifyNowAsync(Ct));
        probe.Ip = V6;
        bool revoked = false;
        probe.OnProxy = count =>
        {
            if (count != 3) return;
            revoked = bridge.Registry.NeedsApproval;
            probe.Ip = V4;
        };
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.True(revoked);
        Assert.Equal(3, probe.ProxyCalls);
        Assert.Equal(CageTripReason.IpDrift, cage.Status.TripReason);
        Assert.Equal(V4, cage.Status.Baseline!.ExitIp);
    }

    [Theory]
    [InlineData("2001:db8::3", CageTripReason.IpDrift)]
    [InlineData("198.51.100.2", CageTripReason.DirectLeak)]
    public async Task ConfirmedDriftStaysLatchedEvenIfComparisonFails(string direct, CageTripReason reason)
    {
        var probe = new Probe();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, probe, Policy);
        Assert.True(await cage.VerifyNowAsync(Ct));
        probe.Ip = "198.51.100.2";
        probe.Direct = direct;
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.Equal(reason, cage.Status.TripReason);
        Assert.True(bridge.IsBreakerTripped);
    }

    [Fact]
    public async Task ChangingCredentialsOrReturningToOldEndpointRevokesAndRechecks()
    {
        var probe = new Probe();
        await using var pool = new AppBridgePool(probe: probe);
        await pool.SyncSettingsAsync(Settings, SwitchMode.Graceful, Ct);
        var bridge = pool.GlobalBridge;
        await bridge.StartAsync(Ct);
        await WaitFor(() => !bridge.Registry.NeedsApproval);
        pool.CredentialChanged(Node.Id);
        Assert.True(bridge.Registry.NeedsApproval);
        await WaitFor(() => !bridge.Registry.NeedsApproval);
        Assert.Equal(2, probe.ProxyCalls);
        await bridge.SwitchRouteAsync((Node with { Port = 4000 }).ToRoute(), SwitchMode.Graceful, Ct);
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful, Ct);
        Assert.True(bridge.Registry.NeedsApproval);
        await WaitFor(() => !bridge.Registry.NeedsApproval);
        Assert.Equal(3, probe.ProxyCalls);
    }

    [Fact]
    public async Task ReplacingAnIdenticalAuthNodeRevokesApprovalAndCachedChecksOnlyOnReplacement()
    {
        var auth = Node with { AuthType = ProxyAuthType.Basic };
        var settings = Settings with { Profiles = [Profile.Direct, auth] };
        var probe = new Probe();
        var shared = new SharedEgressProbe(probe.ProbeAsync, new Clock());
        await using var pool = new AppBridgePool(probe: shared);
        var bridge = pool.GlobalBridge;
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, Ct);
        Assert.True(await pool.GlobalCage.VerifyNowAsync(Ct));
        var generation = bridge.Status.Generation;
        async Task Measure() => await shared.ProbeAsync(auth.ToRoute(), false, null, Ct);
        await Measure();
        var calls = probe.ProxyCalls;
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, Ct);
        await Measure();
        Assert.Equal(calls, probe.ProxyCalls);
        Assert.False(bridge.Registry.NeedsApproval);
        Assert.Equal(generation, bridge.Status.Generation);
        await pool.SyncBackupAsync(settings);
        Assert.True(bridge.Registry.NeedsApproval);
        Assert.Equal(generation + 1, bridge.Status.Generation);
        await Measure();
        Assert.Equal(calls + 1, probe.ProxyCalls);
    }

    [Fact]
    public async Task ProfileRemovalAndReadditionDiscardCachedChecksWithoutChangingUnrelatedRoute()
    {
        var probe = new Probe();
        var shared = new SharedEgressProbe(probe.ProbeAsync, new Clock());
        await using var pool = new AppBridgePool(probe: shared);
        var extra = Node with { Id = "unused" };
        var expanded = Settings with { Profiles = [Profile.Direct, Node, extra] };
        await pool.SyncSettingsAsync(expanded, SwitchMode.Graceful, Ct);
        Assert.True(await pool.GlobalCage.VerifyNowAsync(Ct));
        var generation = pool.GlobalBridge.Status.Generation;
        await shared.ProbeAsync(extra.ToRoute(), false, null, Ct);
        foreach (var next in new[] { Settings, expanded })
        {
            var before = probe.ProxyCalls;
            await pool.SyncSettingsAsync(next, SwitchMode.Graceful, Ct);
            await shared.ProbeAsync(extra.ToRoute(), false, null, Ct);
            Assert.Equal(before + 1, probe.ProxyCalls);
            Assert.False(pool.GlobalBridge.Registry.NeedsApproval);
            Assert.Equal(generation, pool.GlobalBridge.Status.Generation);
        }
    }

    [Fact]
    public async Task CancelOneWaiterAndDisallowOldNetworkCompletionFromReplacingFreshResult()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { Hold = gate.Task };
        var shared = SharedEgressProbe.For(probe);
        using var canceled = new CancellationTokenSource();
        Task<EgressIdentity> Check(CancellationToken token) => shared.ProbeAsync(Node.ToRoute(), false, null, token);
        var first = Check(canceled.Token);
        var second = Check(Ct);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        shared.NetworkChanged();
        probe.Hold = null;
        probe.Ip = V6;
        Assert.Equal(V6, (await Check(Ct)).ExitIp);
        gate.SetResult();
        Assert.Equal(V4, (await second).ExitIp);
        Assert.Equal(V6, (await Check(Ct)).ExitIp);
        Assert.Equal(2, probe.ProxyCalls);
    }

    [Fact]
    public async Task KeyIncludesEndpointAuthDnsAndFamilyButDirectIsIndependent()
    {
        var clock = new Clock();
        int requests = 0;
        var http = Http(clock, _ => { requests++; return Ok(V4); });
        var a = Node.ToRoute();
        foreach (var route in new[] { a, a with { Generation = 7 }, a with { ProfileId = "B" },
            (Node with { Host = "localhost" }).ToRoute(), (Node with { Port = 8888 }).ToRoute(),
            (Node with { Protocol = ProxyProtocol.Https }).ToRoute(),
            a with { AuthType = ProxyAuthType.Basic }, a with { DnsMode = DnsMode.Local } })
        {
            await http.ProbeAsync(route, false, null, Ct);
            await http.ProbeAsync(route, true, null, AddressFamily.InterNetwork, false, Ct);
        }
        Assert.Equal(8, requests);
        await http.ProbeAsync(a, true, null, Ct);
        Assert.Equal(9, requests);
        clock.Seconds++;
        await http.ProbeAsync(a, false, null, Ct);
        Assert.Equal(10, requests);
    }

    [Fact]
    public async Task IndependentRetryDateAndExponentialCooldownsSkipOnlyFailingSources()
    {
        var clock = new Clock();
        List<string> hosts = [];
        var http = Http(clock, request =>
        {
            Assert.Equal($"YueLingRelay/{VersionInfo.CurrentVersion}", request.Headers.UserAgent.ToString());
            string host = request.RequestUri!.Host;
            hosts.Add(host);
            if (host == "ipinfo.io")
            {
                var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                response.Headers.RetryAfter = new(DateTimeOffset.UnixEpoch.AddSeconds(12));
                return response;
            }
            return host == "api.ip.sb" ? new(HttpStatusCode.InternalServerError) : Ok("::ffff:" + V4);
        });
        foreach (int second in new[] { 0, 4, 5, 11, 12, 14, 15 })
        {
            clock.Seconds = second;
            Assert.Equal(V4, (await http.ProbeAsync(Node.ToRoute(), false, null, null, true, Ct)).ExitIp);
        }
        Assert.Equal(4, hosts.Count(x => x == "ipinfo.io"));
        Assert.Equal(3, hosts.Count(x => x == "api.ip.sb"));
        Assert.Equal(7, hosts.Count(x => x == "ipwho.is"));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("not-json")]
    [InlineData("{\"ip\":\"2130706433\",\"country\":\"JP\"}")]
    [InlineData("{\"ip\":\"198.51.100.1\",\"country\":\"ZZ\"}")]
    [InlineData("{\"ip\":\"198.51.100.1\"}")]
    public async Task TimeoutsAndBadIdentitiesAreUnavailableAndBackOff(string body)
    {
        var clock = new Clock();
        int calls = 0;
        var http = Http(clock, _ =>
        {
            calls++;
            if (body == "timeout") throw new TaskCanceledException();
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        });
        for (int i = 0; i < 2; i++)
            Assert.Equal(ErrorCode.YL3023, (await Assert.ThrowsAsync<ProxyException>(() =>
                http.ProbeAsync(Node.ToRoute(), false, null, null, true, Ct))).Code);
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData(ErrorCode.YL3010)]
    [InlineData(ErrorCode.YL3011)]
    [InlineData(ErrorCode.YL3013)]
    public async Task AuthenticationFailureStopsSourceFallbackAndTrips(ErrorCode code)
    {
        int calls = 0;
        var http = Http(new(), _ =>
        {
            calls++;
            throw new HttpRequestException("fixture", new ProxyException(code, HandshakeStage.Auth));
        });
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, http, Policy);
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.Equal(1, calls);
        Assert.Equal(CageTripReason.AuthFailed, cage.Status.TripReason);
        Assert.True(bridge.IsBreakerTripped);
    }

    [Fact]
    public async Task MixedTransportAndSourceFailureIsNotProofOfProxyLoss()
    {
        int calls = 0;
        var http = Http(new(), _ => ++calls == 1 ? new(HttpStatusCode.ServiceUnavailable)
            : throw new ProxyException(ErrorCode.YL3012));
        for (int i = 0; i < 2; i++)
            Assert.Equal(ErrorCode.YL3023, (await Assert.ThrowsAsync<ProxyException>(() =>
                http.ProbeAsync(Node.ToRoute(), false, null, Ct))).Code);
        Assert.Equal(5, calls);
    }

    [Fact]
    public async Task FirstCrossFamilyMismatchWithExplicitPinTripsWithoutConfirmation()
    {
        var probe = new Probe();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, probe, Policy with { PinnedExitIp = V4 });
        Assert.True(await cage.VerifyNowAsync(Ct));
        probe.Ip = V6;
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.Equal(2, probe.ProxyCalls);
        Assert.Equal(CageTripReason.IpDrift, cage.Status.TripReason);
        Assert.True(bridge.IsBreakerTripped);
    }

    private sealed class Upstream(IPEndPoint endpoint) : IUpstreamConnector
    {
        public async Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target,
            IPEndPoint listener, CancellationToken ct)
        {
            var client = new TcpClient();
            await client.ConnectAsync(endpoint, ct);
            return new(client);
        }
    }

    private async Task<TcpClient> Open(LoopbackProxyBridge bridge, bool denied)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Ct);
        await client.GetStream().WriteAsync("CONNECT test.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), Ct);
        var response = await MockHttpProxyServer.Header(client.GetStream(), Ct);
        Assert.StartsWith(denied ? "HTTP/1.1 503" : "HTTP/1.1 200", response);
        if (denied) Assert.Contains("YL3020", response);
        return client;
    }

    private sealed class Clock : TimeProvider
    {
        public int Seconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Seconds * TimestampFrequency;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(send(request));
    }

    private static HttpEgressProbe Http(Clock clock, Func<HttpRequestMessage, HttpResponseMessage> send)
        => new(clock, () => new Handler(send));

    private static HttpResponseMessage Ok(string ip) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($"{{\"ip\":\"{ip}\",\"country\":\"JP\"}}")
    };

    [Theory]
    [InlineData("limited", V4)]
    [InlineData("transport", V4)]
    [InlineData("drift", V4)]
    [InlineData("drift", V6)]
    public async Task SourceFailuresAndSameFamilyDriftEnforceTunnelPolicy(string fault, string initial)
    {
        var clock = new Clock();
        int requests = 0;
        bool fail = false;
        var http = Http(clock, request =>
        {
            if (!fail) return Ok(initial);
            requests++;
            if (fault == "transport") throw new ProxyException(ErrorCode.YL3012, HandshakeStage.Tcp);
            if (fault == "drift") return Ok(initial == V4 ? "198.51.100.2" : "2001:db8::2");
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            reply.Headers.RetryAfter = new(TimeSpan.FromSeconds(60));
            return reply;
        });
        using var echo = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        echo.Start();
        await using var bridge = new LoopbackProxyBridge(connector: new Upstream((IPEndPoint)echo.LocalEndpoint));
        await bridge.SwitchRouteAsync(Node.ToRoute(), SwitchMode.Graceful);
        await using var cage = new CageSentinel(bridge, http, Policy with { RejectDirectLeak = false });
        Assert.True(await cage.VerifyNowAsync(Ct));
        await bridge.StartAsync(Ct);
        using var client = await Open(bridge, false);
        using var peer = await echo.AcceptTcpClientAsync(Ct);
        fail = true;
        Assert.False(await cage.VerifyNowAsync(Ct));
        Assert.True(bridge.Registry.NeedsApproval);
        using var blocked = await Open(bridge, true);
        if (fault == "limited")
        {
            clock.Seconds = 59;
            Assert.False(await cage.VerifyNowAsync(Ct));
            Assert.Equal(3, requests);
            Assert.Equal(CageState.Armed, cage.Status.State);
            Assert.Equal(CageTripReason.ProbeUnavailable, cage.Status.TripReason);
            Assert.Equal(0, cage.Status.TotalTrips);
            Assert.False(bridge.IsBreakerTripped);
            await peer.GetStream().WriteAsync("x"u8.ToArray(), Ct);
            var data = new byte[1];
            await client.GetStream().ReadExactlyAsync(data, Ct);
            Assert.Equal((byte)'x', data[0]);
            clock.Seconds = 60;
            fail = false;
            Assert.True(await cage.VerifyNowAsync(Ct));
            return;
        }
        if (fault == "transport")
        {
            Assert.Equal(3, requests);
            Assert.Equal(CageTripReason.ProxyDropped, cage.Status.TripReason);
            Assert.False(bridge.IsBreakerTripped);
            Assert.False(await cage.VerifyNowAsync(Ct));
            Assert.Equal(6, requests);
        }
        Assert.Equal(fault == "transport" ? CageTripReason.ProxyDropped : CageTripReason.IpDrift, cage.Status.TripReason);
        Assert.True(bridge.IsBreakerTripped);
        Assert.Equal(1, cage.Status.RecentEvents[0].ClosedConnections);
        try { Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], Ct)); }
        catch (IOException e) { Assert.IsType<SocketException>(e.InnerException); }
    }
}
