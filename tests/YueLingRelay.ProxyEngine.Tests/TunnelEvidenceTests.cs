using System.Net;
using System.Net.Sockets;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class TunnelEvidenceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BreakerAndHttpGatewayErrorsDoNotCount(bool tripped)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = limit.Token;
        using var server = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        server.Start();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(new(new(ProxyProtocol.Http, "127.0.0.1", ((IPEndPoint)server.LocalEndpoint).Port)),
            SwitchMode.Graceful, ct);
        await bridge.StartAsync(ct);
        if (tripped) await bridge.TripBreakerAsync(ErrorCode.YL3020, ct);
        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), ct);
        await client.GetStream().WriteAsync("GET http://example.invalid/ HTTP/1.1\r\nHost: example.invalid\r\n\r\n"u8.ToArray(), ct);
        if (!tripped)
        {
            using var peer = await server.AcceptTcpClientAsync(ct);
            Assert.StartsWith("GET ", await MockHttpProxyServer.Header(peer.GetStream(), ct));
            await peer.GetStream().WriteAsync("HTTP/1.1 502 Bad Gateway\r\n\r\n"u8.ToArray(), ct);
        }
        var header = await MockHttpProxyServer.Header(client.GetStream(), ct);
        if (tripped) Assert.Contains("YL3020", header);
        else Assert.StartsWith("HTTP/1.1 502", header);
        Assert.Equal(1, bridge.Status.TotalConnections);
        Counts(bridge.Registry, 0, 0);
    }

    private static void Counts(ConnectionRegistry registry, long total, long current)
    {
        var status = registry.Status(0);
        Assert.Equal(total, status.EstablishedTunnels);
        Assert.Equal(current, status.CurrentGenerationEstablishedTunnels);
    }

    [Fact]
    public async Task ReadyIsIdempotentAndLateOldGenerationCannotCount()
    {
        var registry = new ConnectionRegistry(new(), "lane", "lane");
        registry.SetState(BindingState.Listening);
        using var first = registry.Register(new("example.invalid", 443, null, 0, default), default);
        using var late = registry.Register(new("example.invalid", 443, null, 0, default), default);
        registry.Ready(first);
        registry.Ready(first);
        await registry.SwitchAsync(Profile.Direct.ToRoute(), SwitchMode.Graceful, default);
        registry.Ready(late);
        Assert.Equal(2, registry.Status(2).OldGenerationTunnels);
        Counts(registry, 1, 0);
        using var fresh = registry.Register(new("example.invalid", 443, null, 0, default), default);
        registry.Ready(fresh);
        registry.Finish(fresh, null);
        await registry.SwitchAsync(Profile.Direct.ToRoute(), SwitchMode.Graceful, default, (_, _) => true);
        Counts(registry, 2, 1);
    }

    [Theory]
    [InlineData(BindingState.Unbound)]
    [InlineData(BindingState.Failed)]
    public void InactiveListenerNeverCountsLateReady(BindingState state)
    {
        var registry = new ConnectionRegistry(new(), "lane", "lane");
        registry.SetState(BindingState.Listening);
        using var entry = registry.Register(new("example.invalid", 443, null, 0, default), default);
        registry.SetState(state);
        registry.Ready(entry);
        Assert.Equal(state, registry.Status(1).BindingState);
        Counts(registry, 0, 0);
    }
}
