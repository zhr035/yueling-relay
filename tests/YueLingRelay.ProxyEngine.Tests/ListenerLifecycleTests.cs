using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class ListenerLifecycleTests
{
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static CancellationTokenSource Timeout() => new(TimeSpan.FromSeconds(8));
    private static IPEndPoint Address(LoopbackProxyBridge bridge) => IPEndPoint.Parse(bridge.Status.Address!);
    private static SocketException Reset() => new((int)SocketError.ConnectionReset);

    private sealed class Log : TraceListener
    {
        public readonly ConcurrentQueue<string> Lines = new();
        public override void Write(string? message) => Lines.Enqueue(message ?? "");
        public override void WriteLine(string? message) => Write(message);
    }

    private static async Task RequestAsync(TcpClient client, LoopbackProxyBridge bridge, CancellationToken ct)
    {
        await client.ConnectAsync(Address(bridge), ct);
        await client.GetStream().WriteAsync("CONNECT test.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), ct);
    }

    private static async Task ForwardAsync(LoopbackProxyBridge bridge, MockHttpProxyServer proxy, CancellationToken ct)
    {
        using var client = new TcpClient();
        await RequestAsync(client, bridge, ct);
        await proxy.ConnectAsync(ct, marker: "ok");
        var stream = client.GetStream();
        Assert.StartsWith("HTTP/1.1 200", await MockHttpProxyServer.Header(stream, ct));
        var marker = new byte[2];
        await stream.ReadExactlyAsync(marker, ct);
        Assert.Equal("ok"u8.ToArray(), marker);
        Assert.Equal(BindingState.Bound, bridge.Status.BindingState);
        Assert.Null(bridge.Status.LastErrorCode);
    }

    [Fact]
    public async Task SecondAcceptResetLogsAndRetriesForNextClient()
    {
        using var limit = Timeout();
        var ct = limit.Token;
        using var proxy = new MockHttpProxyServer();
        int calls = 0;
        var delays = new List<int>();
        var retried = Signal();
        await using var bridge = new LoopbackProxyBridge
        {
            AcceptAsync = (listener, token) =>
            {
                if (++calls == 2) throw Reset();
                if (calls == 3) retried.TrySetResult();
                return listener.AcceptTcpClientAsync(token);
            },
            DelayAsync = (ms, _) => { delays.Add(ms); return Task.CompletedTask; }
        };
        using var log = new Log();
        Trace.Listeners.Add(log);
        try
        {
            await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, ct);
            await bridge.StartAsync(ct);
            await ForwardAsync(bridge, proxy, ct);
            await Task.WhenAny(retried.Task, bridge.Serving!).WaitAsync(ct);
            Assert.Equal(new[] { 10 }, delays);
            Assert.Contains(log.Lines, line => line.Contains("SocketException") && line.Contains("ConnectionReset"));
            await ForwardAsync(bridge, proxy, ct);
            Assert.Equal(2, bridge.Status.TotalConnections);
        }
        finally { Trace.Listeners.Remove(log); }
    }

    private sealed class Probe : IEgressProbe
    {
        public readonly TaskCompletionSource Stale = Signal(), Fresh = Signal();
        private int calls;
        public async Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        {
            int call = Interlocked.Increment(ref calls);
            if (call > 1) await (call == 2 ? Stale : Fresh).Task.WaitAsync(ct);
            return new("192.0.2.1", "JP", null, null, null, DateTimeOffset.UtcNow);
        }
    }

    [Fact]
    public async Task FifthFailureRevokesApprovalAndRecoveryRequiresFreshProbe()
    {
        using var limit = Timeout();
        var ct = limit.Token;
        using var proxy = new MockHttpProxyServer();
        var delays = new List<int>();
        var fourth = Signal();
        var proceed = Signal();
        var fifth = Signal();
        var resume = Signal();
        var reset = Signal();
        int calls = 0;
        await using var bridge = new LoopbackProxyBridge
        {
            AcceptAsync = (listener, token) =>
                ++calls is <= 9 or 11 ? throw Reset() : listener.AcceptTcpClientAsync(token),
            DelayAsync = (ms, token) =>
            {
                delays.Add(ms);
                if (delays.Count == 4)
                {
                    fourth.TrySetResult();
                    return proceed.Task.WaitAsync(token);
                }
                if (delays.Count == 10) reset.TrySetResult();
                if (delays.Count != 5) return Task.CompletedTask;
                fifth.TrySetResult();
                return resume.Task.WaitAsync(token);
            }
        };
        await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, ct);
        var probe = new Probe();
        await using var cage = new CageSentinel(bridge, probe, new() { Enabled = true, RejectDirectLeak = false });
        Assert.True(await cage.VerifyNowAsync(ct));
        var staleCheck = cage.VerifyNowAsync(ct);
        await bridge.StartAsync(ct);
        await fourth.Task.WaitAsync(ct);
        Assert.Equal(BindingState.Listening, bridge.Status.BindingState);
        Assert.Null(bridge.Status.LastErrorCode);
        Assert.False(bridge.Registry.NeedsApproval);
        proceed.SetResult();
        await Task.WhenAny(fifth.Task, bridge.Serving!).WaitAsync(ct);
        Assert.Equal(BindingState.Failed, bridge.Status.BindingState);
        Assert.Equal(ErrorCode.YL3001, bridge.Status.LastErrorCode);
        Assert.True(bridge.Registry.NeedsApproval);
        Assert.True(Transport.Listeners.ContainsKey(Address(bridge).Port));
        resume.SetResult();
        using var denied = new TcpClient();
        await RequestAsync(denied, bridge, ct);
        await reset.Task.WaitAsync(ct);
        Assert.Equal(new[] { 10, 20, 40, 80, 160, 320, 640, 1000, 1000, 10 }, delays);
        Assert.Equal(BindingState.Listening, bridge.Status.BindingState);
        Assert.Null(bridge.Status.LastErrorCode);
        Assert.Contains("YL3020", await MockHttpProxyServer.Header(denied.GetStream(), ct));
        probe.Stale.SetResult();
        Assert.False(await staleCheck.WaitAsync(ct));
        Assert.True(bridge.Registry.NeedsApproval);
        probe.Fresh.SetResult();
        while (cage.Status.State != CageState.Clear) await Task.Delay(10, ct);
        Assert.False(bridge.Registry.NeedsApproval);
        Assert.Equal(CageState.Clear, cage.Status.State);
        await ForwardAsync(bridge, proxy, ct);
    }

    private static void AssertFailed(LoopbackProxyBridge bridge, int port)
    {
        var status = bridge.Status;
        Assert.Equal(BindingState.Failed, status.BindingState);
        Assert.Equal(ErrorCode.YL3001, status.LastErrorCode);
        Assert.Null(status.Address);
        Assert.False(Transport.Listeners.ContainsKey(port));
    }

    [Fact]
    public async Task FatalAcceptReleasesListenerAndAllowsConcurrentRestartAndStop()
    {
        using var limit = Timeout();
        var ct = limit.Token;
        using var proxy = new MockHttpProxyServer();
        var fail = Signal();
        int calls = 0;
        await using var bridge = new LoopbackProxyBridge
        {
            AcceptAsync = async (listener, token) =>
            {
                if (++calls == 1)
                {
                    await fail.Task.WaitAsync(token);
                    throw new InvalidOperationException("private-listener-detail");
                }
                return await listener.AcceptTcpClientAsync(token);
            }
        };
        await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, ct);
        await using var cage = new CageSentinel(bridge, new Probe(), new() { Enabled = true, RejectDirectLeak = false });
        Assert.True(await cage.VerifyNowAsync(ct));
        using var log = new Log();
        Trace.Listeners.Add(log);
        try
        {
            await bridge.StartAsync(ct);
            int port = Address(bridge).Port;
            fail.SetResult();
            await bridge.Serving!.WaitAsync(ct);
            AssertFailed(bridge, port);
            Assert.True(bridge.Registry.NeedsApproval);
            Assert.Contains(log.Lines, line => line.Contains("InvalidOperationException"));
            Assert.DoesNotContain(log.Lines, line => line.Contains("private-listener-detail"));
            cage.UpdatePolicy(new());
            await bridge.StartAsync(ct);
            Assert.NotEqual(port, Address(bridge).Port);
            await ForwardAsync(bridge, proxy, ct);
        }
        finally { Trace.Listeners.Remove(log); }

        var ports = new ConcurrentBag<int> { Address(bridge).Port };
        var racers = Enumerable.Range(0, 24).Select(i => Task.Run(async () =>
        {
            if (i % 2 == 0) await bridge.StartAsync(ct);
            else await bridge.StopAsync(ct);
            if (bridge.Status.Address is { } address) ports.Add(IPEndPoint.Parse(address).Port);
        }, ct));
        await Task.WhenAll(racers).WaitAsync(ct);
        await bridge.StopAsync(ct).WaitAsync(ct);
        Assert.Null(bridge.Serving);
        Assert.Equal(BindingState.Unbound, bridge.Status.BindingState);
        Assert.Null(bridge.Status.Address);
        Assert.All(ports, port => Assert.False(Transport.Listeners.ContainsKey(port)));

        await bridge.StartAsync(ct);
        int lastPort = Address(bridge).Port;
        var lastTask = bridge.Serving!;
        await Task.WhenAll(bridge.StopAsync(ct), bridge.DisposeAsync().AsTask()).WaitAsync(ct);
        Assert.True(lastTask.IsCompletedSuccessfully);
        Assert.False(Transport.Listeners.ContainsKey(lastPort));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bridge.StartAsync(ct));
    }

    [Fact]
    public async Task StartDuringBackoffCancelsOldListenerAndDrainsTunnel()
    {
        using var limit = Timeout();
        var ct = limit.Token;
        using var proxy = new MockHttpProxyServer();
        var fifth = Signal();
        int calls = 0;
        await using var bridge = new LoopbackProxyBridge
        {
            AcceptAsync = (listener, token) =>
                ++calls is >= 2 and <= 6 ? throw Reset() : listener.AcceptTcpClientAsync(token),
            DelayAsync = (ms, token) =>
            {
                if (ms != 160) return Task.CompletedTask;
                fifth.TrySetResult();
                return Task.Delay(System.Threading.Timeout.Infinite, token);
            }
        };
        await bridge.SwitchRouteAsync(proxy.Node().ToRoute(), SwitchMode.Graceful, ct);
        await bridge.StartAsync(ct);
        var old = bridge.Serving!;
        int port = Address(bridge).Port;
        using var client = new TcpClient();
        await RequestAsync(client, bridge, ct);
        await proxy.ConnectAsync(ct);
        Assert.StartsWith("HTTP/1.1 200", await MockHttpProxyServer.Header(client.GetStream(), ct));
        await fifth.Task.WaitAsync(ct);
        Assert.Equal(BindingState.Failed, bridge.Status.BindingState);
        await bridge.StartAsync(ct).WaitAsync(ct);
        Assert.True(old.IsCompletedSuccessfully);
        Assert.False(Transport.Listeners.ContainsKey(port));
        Assert.Equal(0, bridge.Status.ActiveTunnels);
        await ForwardAsync(bridge, proxy, ct);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateTunnelCompletionCannotOverwriteFatalFailure(bool upstreamError)
    {
        using var limit = Timeout();
        var ct = limit.Token;
        using var proxy = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        proxy.Start();
        var fail = Signal();
        int calls = 0;
        await using var bridge = new LoopbackProxyBridge
        {
            AcceptAsync = async (listener, token) =>
            {
                if (++calls == 1) return await listener.AcceptTcpClientAsync(token);
                await fail.Task.WaitAsync(token);
                throw new InvalidOperationException();
            }
        };
        await bridge.SwitchRouteAsync(new(new(ProxyProtocol.Http, "127.0.0.1", ((IPEndPoint)proxy.LocalEndpoint).Port)),
            SwitchMode.Graceful, ct);
        await bridge.StartAsync(ct);
        int port = Address(bridge).Port;
        using var client = new TcpClient();
        await RequestAsync(client, bridge, ct);
        using var peer = await proxy.AcceptTcpClientAsync(ct);
        Assert.StartsWith("CONNECT ", await MockHttpProxyServer.Header(peer.GetStream(), ct));
        Assert.Equal(1, bridge.Status.ActiveTunnels);
        fail.SetResult();
        while (bridge.Status.BindingState != BindingState.Failed) await Task.Delay(10, ct);
        AssertFailed(bridge, port);
        Assert.False(bridge.Serving!.IsCompleted);
        await peer.GetStream().WriteAsync(upstreamError ? "HTTP/1.1 502 Bad Gateway\r\n\r\n"u8.ToArray() :
            "HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), ct);
        Assert.StartsWith(upstreamError ? "HTTP/1.1 502" : "HTTP/1.1 200",
            await MockHttpProxyServer.Header(client.GetStream(), ct));
        AssertFailed(bridge, port);
        if (!upstreamError)
        {
            client.Client.Shutdown(SocketShutdown.Send);
            peer.Client.Shutdown(SocketShutdown.Send);
        }
        await bridge.Serving.WaitAsync(ct);
        Assert.Equal(0, bridge.Status.ActiveTunnels);
        Assert.Equal(upstreamError ? ErrorCode.YL3012 : null, Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
        AssertFailed(bridge, port);
    }

    [Theory]
    [InlineData(BindingState.Failed)]
    [InlineData(BindingState.Unbound)]
    public void ReadyAndFinishPreserveListenerState(BindingState state)
    {
        var registry = new ConnectionRegistry(new(), "test", "test");
        registry.SetState(BindingState.Listening);
        using var entry = registry.Register(new("test.invalid", 443, null, 0, default), default);
        ErrorCode? error = state == BindingState.Failed ? ErrorCode.YL3001 : null;
        registry.SetState(state, error);
        registry.Ready(entry);
        Assert.Equal(state, registry.Status(0).BindingState);
        Assert.Equal(error, registry.Status(0).LastErrorCode);
        registry.Finish(entry, ErrorCode.YL3012);
        Assert.Equal(state, registry.Status(0).BindingState);
        Assert.Equal(error, registry.Status(0).LastErrorCode);
        Assert.True(entry.Done.Task.IsCompletedSuccessfully);
    }
}
