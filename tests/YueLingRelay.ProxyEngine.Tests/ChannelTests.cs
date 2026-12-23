using System.Net;
using System.Net.Sockets;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class ChannelTests : IDisposable
{
    private readonly CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
    private CancellationToken Token => limit.Token;
    public void Dispose() => limit.Dispose();

    private sealed class Proxy : MockHttpProxyServer
    {
        public async Task<TcpClient> AcceptAsync(CancellationToken ct)
        {
            var peer = await Listener.AcceptTcpClientAsync(ct);
            Assert.StartsWith("CONNECT same.invalid:443 ", await Header(peer.GetStream(), ct));
            await peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), ct);
            return peer;
        }
    }

    private async Task<TcpClient> Connect(LoopbackProxyBridge bridge, bool locked = false)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        var stream = client.GetStream();
        await stream.WriteAsync("CONNECT same.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), Token);
        var header = await MockHttpProxyServer.Header(stream, Token);
        Assert.StartsWith(locked ? "HTTP/1.1 503" : "HTTP/1.1 200", header);
        if (locked) Assert.Contains("YL3020", header);
        return client;
    }

    private async Task Closed(TcpClient client)
    {
        try { Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], Token)); }
        catch (IOException ex) { Assert.IsType<SocketException>(ex.InnerException); }
    }

    private async Task Transfer(TcpClient a, TcpClient b)
    {
        await a.GetStream().WriteAsync("PING"u8.ToArray(), Token);
        byte[] data = new byte[4];
        await b.GetStream().ReadExactlyAsync(data, Token);
        Assert.Equal("PING"u8.ToArray(), data);
    }

    [Fact]
    public async Task SameDestinationSwitchAndPanicAreIsolatedUntilGlobalPanic()
    {
        using var a = new Proxy();
        using var b = new Proxy();
        using var c = new Proxy();
        var settings = RelaySettings.Default with
        {
            Profiles = [Profile.Direct, a.Node(), b.Node("B"), c.Node("C")],
            ClientChannels = [new("claude", "Claude", AiVendor.Claude, "A"), new("codex", "Codex", AiVendor.Codex, "B")]
        };
        await using var pool = new AppBridgePool();
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, Token);
        var claude = pool.GetOrCreateLane("claude").Bridge;
        var codex = pool.GetOrCreateLane("CODEX").Bridge;
        var global = pool.GlobalBridge;
        await Task.WhenAll(claude.StartAsync(Token), codex.StartAsync(Token), global.StartAsync(Token));
        Assert.Equal(3, new[] { claude, codex, global }.Select(x => x.Status.Address).Distinct().Count());
        long shared = global.Status.Generation, original = claude.Status.Generation;
        var first = a.AcceptAsync(Token);
        var second = b.AcceptAsync(Token);
        using var left = await Connect(claude);
        using var right = await Connect(codex);
        using var peerA = await first;
        using var peerB = await second;
        await Transfer(left, peerA);
        await Transfer(right, peerB);
        var all = pool.GetCombinedConnectionsSnapshot();
        Assert.Equal(2, all.Active.Select(x => x.Id).Distinct().Count());
        var id = Assert.Single(pool.GetCombinedConnectionsSnapshot("codex").Active).Id;
        Assert.False(await pool.CloseConnectionAsync(id, "claude", Token));
        Assert.Equal(1, (await pool.SwitchLaneRouteAsync("codex", c.Node("C").ToRoute(), SwitchMode.ReconnectOld, Token)).ClosedOldConnections);
        await Closed(right);
        await Closed(peerB);
        var third = c.AcceptAsync(Token);
        using var changed = await Connect(codex);
        using var peerC = await third;
        await Transfer(changed, peerC);
        await Transfer(peerA, left);
        var updated = settings with
        {
            ClientChannels = [settings.ClientChannels[0], settings.ClientChannels[1] with { ProfileId = "C" }],
            Profiles = [Profile.Direct, a.Node() with { Name = "Renamed" }, b.Node("B") with { Port = 1234 }, c.Node("C")],
            CagePolicy = new()
        };
        await pool.SyncSettingsAsync(updated, SwitchMode.ReconnectOld, Token);
        Assert.Equal(2, codex.Status.Generation);
        Assert.Equal("Renamed", claude.Status.ActiveProfileName);
        Assert.Equal(original, claude.Status.Generation);
        Assert.Equal(shared, global.Status.Generation);
        Assert.Equal("Codex", Assert.Single(pool.GetCombinedConnectionsSnapshot().Recent).AppName);
        await pool.PanicTripAsync("codex", Token);
        await Closed(changed);
        using var denied = await Connect(codex, true);
        await Transfer(left, peerA);
        Assert.Equal(original, claude.Status.Generation);
        Assert.False(global.IsBreakerTripped);
        Assert.Equal("claude", Assert.Single(pool.GetCombinedConnectionsSnapshot().Active).AppKey);
        await pool.PanicTripAsync(ct: Token);
        await Closed(left);
        foreach (var bridge in new[] { claude, codex, global })
        {
            using var rejected = await Connect(bridge, true);
            Assert.True(bridge.IsBreakerTripped);
        }
        Assert.True(pool.GetCombinedConnectionsSnapshot().TotalBytesSent >= 16);
        Assert.True(pool.GetCombinedConnectionsSnapshot().TotalBytesReceived >= 4);
    }

    [Fact]
    public async Task GracefulOldCountsAndPreciseCloseUseLaneLocalGenerations()
    {
        using var proxy = new Proxy();
        var settings = RelaySettings.Default with
        {
            Profiles = [Profile.Direct, proxy.Node(), proxy.Node("B")],
            ActiveProfileId = "A",
            ClientChannels = [new("follow", "Follow", AiVendor.Custom), new("pinned", "Pinned", AiVendor.Custom, "A")]
        };
        await using var pool = new AppBridgePool();
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful);
        var follow = pool.GetOrCreateLane("follow").Bridge;
        var pinned = pool.GetOrCreateLane("pinned").Bridge;
        await Task.WhenAll(follow.StartAsync(Token), pinned.StartAsync(Token));
        var first = proxy.AcceptAsync(Token);
        using var a = await Connect(follow);
        using var pa = await first;
        var second = proxy.AcceptAsync(Token);
        using var b = await Connect(pinned);
        using var pb = await second;
        await pool.SyncSettingsAsync(settings with { ActiveProfileId = "B" }, SwitchMode.Graceful);
        Assert.Equal("B", follow.Status.ActiveProfileId);
        Assert.Equal("A", pinned.Status.ActiveProfileId);
        Assert.Equal(1, pool.GetCombinedConnectionsSnapshot().OldGenerationCount);
        Assert.Equal(0, await pool.CloseOldConnectionsAsync("pinned", Token));
        await Transfer(a, pa);
        Assert.Equal(1, await pool.CloseOldConnectionsAsync(ct: Token));
        await Closed(a);
        await Transfer(b, pb);
        var remaining = Assert.Single(pool.GetCombinedConnectionsSnapshot().Active);
        Assert.Equal("pinned", remaining.AppKey);
        Assert.True(await pool.CloseConnectionAsync(remaining.Id, ct: Token));
        await Closed(b);
        Assert.Equal(0, pool.GetCombinedConnectionsSnapshot().ActiveCount);
    }

    [Fact]
    public async Task FailedGlobalRecheckCannotUnlockIndividualLanes()
    {
        var probe = new Probe();
        await using var pool = new AppBridgePool(probe: probe);
        await pool.SyncSettingsAsync(RelaySettings.Default with
        {
            ClientChannels = [new("app", "Test", AiVendor.Custom)]
        }, SwitchMode.Graceful);
        await pool.PanicTripAsync();
        var lane = pool.GetOrCreateLane("app");
        Assert.True(lane.Bridge.IsBreakerTripped);
        Assert.False(await pool.ResetLaneBreakerAsync("app", ct: Token));
        probe.Reply = Task.FromException<EgressIdentity>(new IOException());
        Assert.False(await pool.ResetLaneBreakerAsync(ct: Token));
        Assert.True(lane.Bridge.IsBreakerTripped);
        probe.Reply = Task.FromResult(Probe.Identity());
        Assert.True(await pool.ResetLaneBreakerAsync(ct: Token));
        Assert.False(pool.AnyTripped);
    }

    private sealed class Events : ISystemEventSource
    {
        public event Action? SystemResumed;
        public event Action? NetworkChanged;
        public void Resume() => SystemResumed?.Invoke();
        public void Change() => NetworkChanged?.Invoke();
        public void Dispose()
        {
            Assert.Null(SystemResumed);
            Assert.Null(NetworkChanged);
        }
    }

    private sealed class Probe : IEgressProbe
    {
        public static EgressIdentity Identity(string ip = "192.0.2.1") =>
            new(ip, "JP", null, null, null, DateTimeOffset.UtcNow, "192.0.2.100");
        public Task<EgressIdentity> Reply = Task.FromResult(Identity());
        public int Calls;
        public TaskCompletionSource? Entered;
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            var reply = Reply;
            Entered?.TrySetResult();
            return reply.WaitAsync(ct);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachNetworkChangeImmediatelyBlocksUntilOneFreshCheck(bool storm)
    {
        using var events = new Events();
        using var proxy = new Proxy();
        var probe = new Probe();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, Token);
        await using var cage = new CageSentinel(bridge, probe, new() { Enabled = true }, events);
        await bridge.StartAsync(Token);
        Assert.True(await cage.VerifyNowAsync(Token));
        if (!storm)
        {
            var start = Environment.TickCount64;
            events.Change();
            while (cage.Status.State != CageState.Clear) await Task.Delay(5, Token);
            Assert.True(Environment.TickCount64 - start < 500);
        }

        var reply = new TaskCompletionSource<EgressIdentity>(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.Reply = reply.Task;
        probe.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int before = probe.Calls;
        for (int i = 0; i < (storm ? 16 : 1); i++)
        {
            events.Change();
            Assert.True(bridge.Registry.NeedsApproval);
            Assert.Equal(CageState.Armed, cage.Status.State);
            Assert.Equal(CageTripReason.NetworkChanged, cage.Status.RecentEvents[0].Reason);
            if (storm)
            {
                if (i % 4 == 3) await Task.Delay(1, Token);
                else await Task.Yield();
            }
        }
        Assert.Equal(before, probe.Calls);
        using var denied = await Connect(bridge, true);
        await probe.Entered.Task.WaitAsync(Token);
        using var verifying = await Connect(bridge, true);
        reply.SetResult(Probe.Identity());
        while (cage.Status.State != CageState.Clear) await Task.Delay(5, Token);
        Assert.False(bridge.Registry.NeedsApproval);
        Assert.Equal(before + 1, probe.Calls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task EventRevokesApprovalAndSupersedesInFlightProbe(bool network, bool fault)
    {
        using var events = new Events();
        using var proxy = new Proxy();
        var probe = new Probe();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, Token);
        await using var cage = new CageSentinel(bridge, probe, new() { Enabled = true }, events);
        await bridge.StartAsync(Token);
        Assert.True(await cage.VerifyNowAsync(Token));
        Assert.Equal(CageState.Clear, cage.Status.State);
        var accepting = proxy.AcceptAsync(Token);
        using var client = await Connect(bridge);
        using var server = await accepting;

        var stale = new TaskCompletionSource<EgressIdentity>(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.Reply = stale.Task;
        var previous = cage.VerifyNowAsync(Token);
        var fresh = new TaskCompletionSource<EgressIdentity>(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.Reply = fresh.Task;
        probe.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (network) events.Change(); else events.Resume();
        Assert.NotEqual(CageState.Clear, cage.Status.State);
        stale.SetResult(Probe.Identity());
        Assert.False(await previous);
        await probe.Entered.Task.WaitAsync(Token);
        using var denied = await Connect(bridge, true);
        Assert.Equal(network ? CageTripReason.NetworkChanged : CageTripReason.SystemResumed, cage.Status.RecentEvents[0].Reason);
        if (network) fresh.SetException(new IOException());
        else fresh.SetResult(Probe.Identity(fault ? "192.0.2.2" : "192.0.2.1"));
        while (cage.Status.State is CageState.Verifying or CageState.Armed) await Task.Delay(10, Token);
        if (fault)
        {
            Assert.Equal(CageState.Tripped, cage.Status.State);
            Assert.Equal(network ? CageTripReason.ProxyDropped : CageTripReason.IpDrift, cage.Status.TripReason);
            await Closed(client);
            probe.Reply = Task.FromResult(Probe.Identity());
            events.Change();
            Assert.False(await cage.VerifyNowAsync(Token));
            using var locked = await Connect(bridge, true);
            Assert.True(await cage.VerifyAndResetAsync(false, Token));
        }
        else await Transfer(client, server);
        Assert.Equal(CageState.Clear, cage.Status.State);
        var next = proxy.AcceptAsync(Token);
        using var restored = await Connect(bridge);
        using var peer = await next;
    }

    [Fact]
    public async Task UpstreamResetDrainsPumpsAndTwoProbeFailuresLatchBreaker()
    {
        using var proxy = new Proxy();
        var probe = new Probe();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, Token);
        await using var cage = new CageSentinel(bridge, probe, new() { Enabled = true });
        await bridge.StartAsync(Token);
        Assert.True(await cage.VerifyNowAsync(Token));
        var accepting = proxy.AcceptAsync(Token);
        using var client = await Connect(bridge);
        using var peer = await accepting;
        await Transfer(client, peer);
        peer.LingerState = new(true, 0);
        peer.Client.Close(0);
        await Closed(client);
        while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        var record = Assert.Single(bridge.GetConnectionsSnapshot().Recent);
        Assert.True(record.State == ConnectionState.Failed, record.ToString());
        proxy.Dispose();
        probe.Reply = Task.FromException<EgressIdentity>(new IOException());
        Assert.False(await cage.VerifyNowAsync(Token));
        Assert.False(bridge.IsBreakerTripped);
        Assert.False(await cage.VerifyNowAsync(Token));
        Assert.Equal(CageTripReason.ProxyDropped, cage.Status.TripReason);
        using var denied = await Connect(bridge, true);
    }
}
