using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;
using static MockHttpProxyServer;

public sealed class PhaseTwoTests : IAsyncLifetime, ICredentialProvider
{
    private static readonly ProxyCredential Valid = new("月玲", "sample");
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
    private readonly LoopbackProxyBridge bridge;
    private CancellationToken Token => deadline.Token;
    private IPEndPoint Local => IPEndPoint.Parse(bridge.Status.Address!);
    public PhaseTwoTests() => bridge = new(connector: new CompositeUpstreamConnector(this));
    public Task InitializeAsync() => bridge.StartAsync(Token);
    public async Task DisposeAsync() { await bridge.DisposeAsync(); deadline.Dispose(); }
    public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct) =>
        Task.FromResult<ProxyCredential?>(profileId switch { "absent" => null, "wrong" => new("user", "wrong"), _ => Valid });

    private Task<SwitchResult> Switch(Profile p, SwitchMode mode = SwitchMode.Graceful) =>
        bridge.SwitchRouteAsync(p.ToRoute(), mode, Token);

    private async Task<TcpClient> Open(string target, int status = 200, string? request = null)
    {
        var client = new TcpClient();
        await client.ConnectAsync(Local, Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request ?? $"CONNECT {target} HTTP/1.1\r\n\r\n"), Token);
        Assert.StartsWith($"HTTP/1.1 {status}", await Header(stream, Token));
        return client;
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task TlsEchoAcrossProxy(bool socks, bool auth, bool local)
    {
        using var proxy = new MockSocks5ProxyServer();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var destination = (IPEndPoint)server.LocalEndpoint;
        var expected = auth ? Valid : null;
        var pending = socks ? proxy.ServeSocksAsync(expected, destination, Token, local)
            : proxy.ConnectAsync(Token, expected, destination);
        await Switch(proxy.Node(protocol: socks ? ProxyProtocol.Socks5 : ProxyProtocol.Http,
            auth: !auth ? ProxyAuthType.None : socks ? ProxyAuthType.UsernamePassword : ProxyAuthType.Basic)
            with { DnsMode = local ? DnsMode.Local : DnsMode.Remote });
        using var cert = MockHttpsProxyServer.Generate();
        using (var client = await Open(local ? "localhost:443" : "remote.invalid:443"))
        using (var peer = await server.AcceptTcpClientAsync(Token))
        using (var target = new SslStream(peer.GetStream()))
        using (var caller = new SslStream(client.GetStream(), false, (_, remote, _, _) => cert.Equals(remote)))
        {
            await Task.WhenAll(
                target.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, Token),
                caller.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, Token));
            var data = "encrypted echo"u8.ToArray();
            var bytes = new byte[data.Length];
            await caller.WriteAsync(data, Token);
            await target.ReadExactlyAsync(bytes, Token);
            await target.WriteAsync(bytes, Token);
            await caller.ReadExactlyAsync(bytes, Token);
            Assert.Equal(data, bytes);
            Assert.Equal(BindingState.Bound, bridge.Status.BindingState);
            Assert.True(bridge.Status.BytesSent > 0 && bridge.Status.BytesReceived > 0);
        }
        await pending;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HttpsCertificateTrust(bool pinned)
    {
        using var proxy = new MockHttpsProxyServer();
        var pending = proxy.ServeAsync(async stream =>
        {
            if (!pinned) return;
            var header = await Header(stream, Token);
            Assert.StartsWith("OPTIONS * ", header);
            Assert.Contains("Proxy-Authorization: Basic ", header);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), Token);
        }, Token);
        var tester = new UpstreamHandshakeTester(new CompositeUpstreamConnector(this,
            pinned ? (_, remote, _, _) => proxy.Certificate.Equals(remote) : null));
        var result = await tester.TestAsync(proxy.Node(protocol: ProxyProtocol.Https, auth: ProxyAuthType.Basic), Local, Token);
        Assert.Equal(pinned, result.Success);
        if (!pinned) Assert.Equal(ErrorCode.YL3014, result.ErrorCode);
        try { await pending; }
        catch (Exception e) when (!pinned && e is IOException or System.Security.Authentication.AuthenticationException)
        { /* TLS peer rejected the test certificate. */ }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SocksRejectsBadPasswordAndMethodDowngrade(bool downgrade)
    {
        using var proxy = new MockSocks5ProxyServer();
        var pending = proxy.ServeSocksAsync(Valid, null, Token, downgrade: downgrade);
        var result = await new UpstreamHandshakeTester(new CompositeUpstreamConnector(this)).TestAsync(
            proxy.Node("wrong", ProxyProtocol.Socks5, ProxyAuthType.UsernamePassword), Local, Token);
        Assert.Equal(ErrorCode.YL3011, result.ErrorCode);
        Assert.Equal(HandshakeStage.Auth, result.Stage);
        await pending;
    }

    [Theory]
    [InlineData("wrong", ErrorCode.YL3010)]
    [InlineData("offline", ErrorCode.YL3012)]
    [InlineData("absent", ErrorCode.YL3013)]
    public async Task NoDirectFallback(string id, ErrorCode expected)
    {
        using var target = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        using var proxy = new MockHttpProxyServer();
        await Switch(proxy.Node(id, auth: ProxyAuthType.Basic));
        if (id == "offline") proxy.Dispose();
        var pending = id == "wrong" ? proxy.ConnectAsync(Token, Valid) : Task.CompletedTask;
        using var client = await Open(target.LocalEndpoint.ToString()!, 502);
        await pending;
        while (bridge.Status.ActiveTunnels > 0) await Task.Delay(5, Token);
        Assert.Equal(expected, bridge.Status.LastErrorCode);
        Assert.Equal(BindingState.Degraded, bridge.Status.BindingState);
        Assert.False(target.Pending());
    }

    [Theory]
    [InlineData(ProxyProtocol.Http)]
    [InlineData(ProxyProtocol.Https)]
    [InlineData(ProxyProtocol.Socks5)]
    public async Task UpstreamLoop(ProxyProtocol protocol)
    {
        var result = await new UpstreamHandshakeTester(new CompositeUpstreamConnector()).TestAsync(
            new("loop", "loop", protocol, "localhost", Local.Port, ""), Local, Token);
        Assert.Equal(ErrorCode.YL3015, result.ErrorCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HttpBodyAndHopByHopHeaders(bool reject)
    {
        using var proxy = new MockHttpProxyServer();
        var pending = proxy.ServeAsync(async stream =>
        {
            string header = await Header(stream, Token);
            Assert.StartsWith("POST http://remote.invalid/upload HTTP/1.1", header);
            Assert.DoesNotContain("discard", header);
            Assert.Contains("Proxy-Authorization: Basic ", header);
            var body = new byte[4];
            await stream.ReadExactlyAsync(body, Token);
            Assert.Equal("data"u8.ToArray(), body);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(reject ? "HTTP/1.1 407 Denied\r\n\r\n" :
                "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nOK"), Token);
        }, Token);
        await Switch(proxy.Node(auth: ProxyAuthType.Basic));
        using var client = await Open("", reject ? 502 : 200,
            "POST http://remote.invalid/upload HTTP/1.1\r\nProxy-Authorization: discard\r\nConnection: X-Secret\r\nX-Secret: discard\r\nContent-Length: 4\r\n\r\ndata");
        await pending;
        if (reject)
        {
            while (bridge.Status.ActiveTunnels > 0) await Task.Delay(5, Token);
            Assert.Equal(ErrorCode.YL3010, bridge.Status.LastErrorCode);
        }
        else
        {
            var body = new byte[2];
            await client.GetStream().ReadExactlyAsync(body, Token);
            Assert.Equal("OK"u8.ToArray(), body);
        }
    }

    [Fact]
    public async Task FiftySwitchesPreserveListenerAndPrefetch()
    {
        using var a = new MockHttpProxyServer();
        using var b = new MockHttpProxyServer();
        var endpoint = Local;
        for (int i = 0; i < 50; i++)
        {
            var (server, marker) = i % 2 == 0 ? (a, "A") : (b, "B");
            var change = await Switch(server.Node(marker));
            Assert.Equal(i + 1, change.Generation);
            Assert.Equal(endpoint, Local);
            var pending = server.ConnectAsync(Token, marker: marker);
            using var client = await Open("remote.invalid:443");
            var data = new byte[1];
            await client.GetStream().ReadExactlyAsync(data, Token);
            Assert.Equal(marker, Encoding.ASCII.GetString(data));
            await pending;
        }
    }

    [Fact]
    public async Task CloseOnlyOldAndIndividual()
    {
        using var echo = new TcpListener(IPAddress.Loopback, 0);
        echo.Start();
        var target = echo.LocalEndpoint.ToString()!;
        using var a = await Open(target);
        using var peerA = await echo.AcceptTcpClientAsync(Token);
        Assert.Equal(1, (await Switch(Profile.Direct)).RemainingOldConnections);
        await peerA.GetStream().WriteAsync(new byte[] { 42 }, Token);
        Assert.Equal(1, await a.GetStream().ReadAsync(new byte[1], Token));
        using var b = await Open(target);
        Assert.Equal(1, await bridge.CloseOldConnectionsAsync(Token));
        Assert.Equal(0, await a.GetStream().ReadAsync(new byte[1], Token));
        var id = Assert.Single(bridge.GetConnectionsSnapshot().Active).Id;
        using var c = await Open(target);
        Assert.True(await bridge.CloseConnectionAsync(id, Token));
        Assert.False(await bridge.CloseConnectionAsync(id, Token));
        Assert.Equal(1, (await Switch(Profile.Direct, SwitchMode.ReconnectOld)).ClosedOldConnections);
        Assert.Equal(0, await c.GetStream().ReadAsync(new byte[1], Token));
        Assert.Equal(3, bridge.GetConnectionsSnapshot().Recent.Length);
    }
}
