using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class CapacityAndReapingTests : IDisposable
{
    private readonly TcpListener origin = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    private readonly List<TcpClient> sockets = [];
    private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
    private CancellationToken Token => timeout.Token;
    private static readonly TimeSpan Prompt = TimeSpan.FromSeconds(2);
    private const string Overloaded = "HTTP/1.1 503 Service Unavailable\r\nX-YueLing-Error: YL3022\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";

    public CapacityAndReapingTests() => origin.Start();

    public void Dispose()
    {
        foreach (var socket in sockets) socket.Dispose();
        origin.Stop();
        timeout.Dispose();
    }

    private static readonly ConnectionLimits Small = new(MaxConcurrentHandshakes: 2, MaxLaneTunnels: 4,
        MaxProcessHandshakes: 3, MaxProcessTunnels: 6);
    private static LoopbackProxyBridge SmallBridge(TimeProvider? clock = null) => new()
    {
        Capacity = new(new(Small)),
        Clock = clock ?? TimeProvider.System
    };
    private static AppBridgePool SmallPool() => new(Small);

    private static void Drained(LoopbackProxyBridge bridge)
    {
        Assert.Equal(0, bridge.PendingCount);
        Assert.Equal((0, 0, 0, 0), bridge.Capacity.Usage);
        Assert.Equal(0, bridge.Status.ActiveTunnels);
    }

    private async Task<TcpClient> Client(LoopbackProxyBridge bridge, bool request = true)
    {
        var client = new TcpClient();
        sockets.Add(client);
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        if (request) await Request(client);
        return client;
    }

    private ValueTask Request(TcpClient client) => client.GetStream().WriteAsync(
        Encoding.ASCII.GetBytes($"CONNECT {origin.LocalEndpoint} HTTP/1.1\r\n\r\n"), Token);

    private async Task<(TcpClient Client, TcpClient Peer)> Tunnel(LoopbackProxyBridge bridge)
    {
        var client = await Client(bridge);
        Assert.StartsWith("HTTP/1.1 200", await Header(client));
        var peer = await origin.AcceptTcpClientAsync(Token);
        sockets.Add(peer);
        return (client, peer);
    }

    private Task<string> Header(TcpClient client) =>
        MockHttpProxyServer.Header(client.GetStream(), Token).WaitAsync(Prompt, Token);

    private async Task Transfer(TcpClient from, TcpClient to)
    {
        await from.GetStream().WriteAsync("ping"u8.ToArray(), Token);
        byte[] bytes = new byte[4];
        await to.GetStream().ReadExactlyAsync(bytes, Token);
        Assert.Equal("ping"u8.ToArray(), bytes);
    }

    private async Task Rejected(LoopbackProxyBridge bridge)
    {
        long established = bridge.Status.EstablishedTunnels;
        var watch = Stopwatch.StartNew();
        using var client = await Client(bridge);
        Assert.Equal(Overloaded, await Header(client));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Delayed refusal: {watch.Elapsed}");
        Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], Token));
        Assert.Equal(established, bridge.Status.EstablishedTunnels);
        Assert.Equal("YL3022", bridge.Status.LastErrorCode?.ToString());
    }

    [Fact]
    public async Task ThreeHundredIdleTunnelsLeaveHandshakeSlotsAvailable()
    {
        await using var bridge = new LoopbackProxyBridge();
        await bridge.StartAsync(Token);
        for (int i = 0; i < 300; i++)
        {
            try { await Tunnel(bridge); }
            catch (TimeoutException ex) { throw new TimeoutException($"CONNECT #{i + 1} stalled", ex); }
        }
        Assert.Equal(300, bridge.Status.ActiveTunnels);
        var (client, peer) = await Tunnel(bridge);
        await Transfer(client, peer);
        await Transfer(peer, client);
        Assert.Equal(301, bridge.Status.EstablishedTunnels);
        Assert.Equal((0, 301, 0, 301), bridge.Capacity.Usage);
    }

    [Fact]
    public async Task FourEstablishedTunnelsRejectFifthEvenWithHandshakeRoom()
    {
        await using var bridge = SmallBridge();
        await bridge.StartAsync(Token);
        for (int i = 0; i < 4; i++) await Tunnel(bridge);
        await Rejected(bridge);
        Assert.Equal(4, bridge.Status.ActiveTunnels);
        Assert.Equal((0, 4, 0, 4), bridge.Capacity.Usage);
    }

    [Fact]
    public async Task ConcurrentHandshakesCannotBothTakeTheLastTunnel()
    {
        await using var bridge = SmallBridge();
        await bridge.StartAsync(Token);
        for (int i = 0; i < 3; i++) await Tunnel(bridge);
        var left = await Client(bridge, false);
        var right = await Client(bridge, false);
        await Until(() => bridge.Capacity.Usage.Handshakes == 2);
        Assert.Equal((2, 3, 2, 3), bridge.Capacity.Usage);
        await Task.WhenAll(Request(left).AsTask(), Request(right).AsTask());
        var responses = await Task.WhenAll(Header(left), Header(right));
        Assert.Contains(Overloaded, responses);
        Assert.Single(responses, h => h.StartsWith("HTTP/1.1 200", StringComparison.Ordinal));
        Assert.Equal(4, bridge.Status.EstablishedTunnels);
        await Until(() => bridge.PendingCount == 4);
        Assert.Equal((0, 4, 0, 4), bridge.Capacity.Usage);
        Assert.Equal(ErrorCode.YL3022, Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
    }

    private async Task<LoopbackProxyBridge[]> StartPool(AppBridgePool pool)
    {
        var settings = RelaySettings.Default with
        {
            ClientChannels = [.. Enumerable.Range(1, 5).Select(i => new ClientChannelConfig($"app{i}", $"App{i}", AiVendor.Custom))]
        };
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, Token);
        var lanes = settings.ClientChannels.Select(c => pool.GetOrCreateLane(c.AppKey).Bridge).ToArray();
        await Task.WhenAll(lanes.Append(pool.GlobalBridge).Select(b => b.StartAsync(Token)));
        return lanes;
    }

    [Fact]
    public async Task SixAcrossGlobalAndIsolatedLanesRejectSeventhUntilOneCloses()
    {
        await using var pool = SmallPool();
        var lanes = await StartPool(pool);
        await Tunnel(pool.GlobalBridge);
        foreach (var lane in lanes) await Tunnel(lane);
        await Rejected(lanes[4]);
        Assert.Equal((0, 1, 0, 6), lanes[4].Capacity.Usage);
        Assert.Equal(6, pool.GetCombinedConnectionsSnapshot().ActiveCount);
        Assert.True(await pool.GlobalBridge.CloseConnectionAsync(
            Assert.Single(pool.GlobalBridge.GetConnectionsSnapshot().Active).Id, Token));
        await Tunnel(lanes[4]);
        Assert.Null(lanes[4].Status.LastErrorCode);
        Assert.Equal(6, pool.GetCombinedConnectionsSnapshot().ActiveCount);
    }

    [Fact]
    public async Task TemporaryBridgeHasIndependentLaneButSharesBothProcessLimits()
    {
        await using var pool = SmallPool();
        var global = pool.GlobalBridge;
        await global.StartAsync(Token);
        for (int i = 0; i < 4; i++) await Tunnel(global);
        await Rejected(global);
        await using (var temporary = pool.CreateTemporaryBridge(Profile.Direct.ToRoute()))
        {
            await temporary.StartAsync(Token);
            await Tunnel(temporary);
            await Tunnel(temporary);
            Assert.Equal((0, 2, 0, 6), temporary.Capacity.Usage);
            await Rejected(temporary);
        }
        Assert.Equal((0, 4, 0, 4), global.Capacity.Usage);
        await global.StopAsync(Token);
        Drained(global);
    }

    [Fact]
    public async Task SlowHeadersHitLaneThenSharedHandshakeLimitsAndRecover()
    {
        await using var pool = SmallPool();
        var lanes = await StartPool(pool);
        using var first = await Client(pool.GlobalBridge, false);
        using var second = await Client(pool.GlobalBridge, false);
        await Rejected(pool.GlobalBridge);
        using var third = await Client(lanes[0], false);
        await Until(() => lanes[0].Status.TotalConnections == 1 && lanes[0].Capacity.Usage.Handshakes == 1);
        Assert.Equal((2, 0, 3, 0), pool.GlobalBridge.Capacity.Usage);
        await Rejected(lanes[1]);
        await Request(first);
        Assert.StartsWith("HTTP/1.1 200", await Header(first));
        await Tunnel(lanes[1]);
        Assert.Equal((0, 1, 2, 2), lanes[1].Capacity.Usage);
        await second.GetStream().WriteAsync("invalid\r\n\r\n"u8.ToArray(), Token);
        Assert.StartsWith("HTTP/1.1 400", await Header(second));
        Assert.Equal((0, 1, 1, 2), pool.GlobalBridge.Capacity.Usage);
    }

    private async Task Until(Func<bool> ready)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(Prompt);
        while (!ready()) await Task.Delay(5, limit.Token);
    }

    // One virtual one-shot timer per fixture. Advance synchronously delivers a due callback.
    private sealed class Clock : TimeProvider
    {
        private readonly Lock sync = new();
        private long ticks;
        private Timer? timer;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() { lock (sync) return ticks; }
        public bool Armed { get { lock (sync) return timer?.Due != null; } }
        public long? Due { get { lock (sync) return timer?.Due; } }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (sync)
            {
                timer = new Timer(this, callback, state);
                timer.Change(dueTime, period);
                return timer;
            }
        }

        public void Advance(TimeSpan by)
        {
            Timer? expired;
            lock (sync)
            {
                ticks += by.Ticks;
                if (timer?.Due is not long due || due > ticks) return;
                expired = timer;
                expired.Due = null;
            }
            expired.Fire();
        }

        private sealed class Timer(Clock clock, TimerCallback callback, object? state) : ITimer
        {
            public long? Due { get; set; }
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                lock (clock.sync)
                    Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.ticks + dueTime.Ticks;
                return true;
            }
            public void Fire() => callback(state);
            public void Dispose() { lock (clock.sync) Due = null; }
            public ValueTask DisposeAsync() { Dispose(); return default; }
        }
    }

    // Loopback FIN can close both directions on the test host. After the real CONNECT handshake,
    // drive each pump independently so that exactly one direction observes EOF.
    private sealed class Duplex : MemoryStream
    {
        public readonly Channel<byte[]> Input = Channel.CreateUnbounded<byte[]>();
        public readonly Channel<byte[]> Output = Channel.CreateUnbounded<byte[]>();
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken token)
        {
            while (await Input.Reader.ReadAsync(token) is { Length: > 0 } bytes)
                await destination.WriteAsync(bytes, token);
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token = default) =>
            Output.Writer.WriteAsync(data.ToArray(), token);
        public void Finish() => Output.Writer.Complete();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task HalfCloseReapsExactlyFiveMinutesAfterLastRead(bool reverse, bool active)
    {
        var clock = new Clock();
        using var client = new Duplex();
        using var peer = new Duplex();
        await using var bridge = new LoopbackProxyBridge
        {
            Capacity = new(new(Small)),
            Clock = clock,
            RelayOverride = new(client, peer, peer.Finish, client.Finish)
        };
        await bridge.StartAsync(Token);
        var (socket, _) = await Tunnel(bridge);
        var (sink, source) = reverse ? (peer, client) : (client, peer);
        await sink.Input.Writer.WriteAsync([], Token);
        await source.Output.Reader.Completion.WaitAsync(Prompt, Token);
        await Until(() => clock.Armed);
        Assert.Equal(TimeSpan.FromMinutes(5).Ticks, clock.Due);
        if (active)
        {
            for (int i = 0; i < 4; i++)
            {
                clock.Advance(TimeSpan.FromMinutes(3));
                await source.Input.Writer.WriteAsync("ping"u8.ToArray(), Token);
                Assert.Equal("ping"u8.ToArray(), await sink.Output.Reader.ReadAsync(Token));
                Assert.Equal(1, bridge.Status.ActiveTunnels);
            }
        }
        clock.Advance(TimeSpan.FromSeconds(299));
        Assert.True(clock.Armed);
        Assert.Equal(1, bridge.Status.ActiveTunnels);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Until(() => bridge.Status.ActiveTunnels == 0);
        await Until(() => bridge.PendingCount == 0);
        Drained(bridge);
        Assert.False(clock.Armed);
        Assert.Equal(0, await socket.GetStream().ReadAsync(new byte[1], Token));
        await Tunnel(bridge);
    }

    [Fact]
    public async Task FullyOpenIdleTunnelSurvivesSixteenMinutes()
    {
        var clock = new Clock();
        await using var bridge = SmallBridge(clock);
        await bridge.StartAsync(Token);
        var (client, peer) = await Tunnel(bridge);
        await Transfer(client, peer);
        Assert.False(clock.Armed);
        clock.Advance(TimeSpan.FromMinutes(16));
        await Transfer(client, peer);
        await Transfer(peer, client);
        Assert.Equal(1, bridge.Status.ActiveTunnels);
    }

    private sealed class CleanupFailure : Exception;
    private sealed class BrokenClient : TcpClient
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) throw new CleanupFailure();
        }
    }

    [Fact]
    public async Task FaultedHandlerStopAndFatalRestartDrainAllSlots()
    {
        int calls = 0, unobserved = 0;
        void OnFault(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(ex => ex is CleanupFailure))
                Interlocked.Increment(ref unobserved);
        }
        TaskScheduler.UnobservedTaskException += OnFault;
        try
        {
            var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var bridge = new LoopbackProxyBridge
            {
                Capacity = new(new(Small)),
                AcceptAsync = async (listener, ct) =>
                {
                    if (++calls == 1) return new BrokenClient();
                    if (calls == 4)
                    {
                        await fail.Task.WaitAsync(ct);
                        throw new InvalidOperationException();
                    }
                    return await listener.AcceptTcpClientAsync(ct);
                }
            };
            await bridge.StartAsync(Token);
            await Tunnel(bridge);
            await Until(() => bridge.PendingCount == 1);
            Assert.Equal((0, 1, 0, 1), bridge.Capacity.Usage);
            using var incomplete = await Client(bridge, false);
            await Until(() => bridge.Status.TotalConnections == 3);
            fail.SetResult();
            await Until(() => bridge.Status.BindingState == BindingState.Failed);
            Assert.Equal((1, 1, 1, 1), bridge.Capacity.Usage);
            await bridge.StartAsync(Token).WaitAsync(Prompt);
            Drained(bridge);
            for (int i = 0; i < 4; i++) await Tunnel(bridge);
            await bridge.StopAsync(Token).WaitAsync(Prompt);
            Drained(bridge);
            await bridge.StartAsync(Token);
            for (int i = 0; i < 4; i++) await Tunnel(bridge);
            await Rejected(bridge);
            await bridge.StopAsync(Token).WaitAsync(Prompt);
            Drained(bridge);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally { TaskScheduler.UnobservedTaskException -= OnFault; }
    }
}
