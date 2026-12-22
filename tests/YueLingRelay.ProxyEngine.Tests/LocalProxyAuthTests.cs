using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class LocalProxyAuthTests : ICredentialProvider, IDisposable
{
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(12));
    private CancellationToken Token => deadline.Token;
    private readonly TcpListener server = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    private readonly LoopbackProxyBridge bridge;
    private IPEndPoint Address => IPEndPoint.Parse(bridge.Status.Address!);
    private const string Connect = "CONNECT example.invalid:443 HTTP/1.1\r\n";
    private const string Challenge = "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"YueLingRelay\"\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";

    public LocalProxyAuthTests()
    {
        server.Start();
        bridge = new(connector: new CompositeUpstreamConnector(this), appKey: "isolated");
    }

    public void Dispose()
    {
        server.Dispose();
        deadline.Dispose();
    }

    public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct = default) =>
        Task.FromResult<ProxyCredential?>(new("remote", "fixture"));

    private async Task Route(bool upstreamAuth = false)
    {
        var route = new Profile("proxy", "mock", ProxyProtocol.Http, "127.0.0.1",
            ((IPEndPoint)server.LocalEndpoint).Port, "", upstreamAuth ? ProxyAuthType.Basic : ProxyAuthType.None,
            HasCredential: upstreamAuth);
        await bridge.SwitchRouteAsync(route.ToRoute(), SwitchMode.Graceful, Token);
    }

    private static string Basic(string userInfo) => Convert.ToBase64String(Encoding.ASCII.GetBytes(userInfo));
    private static string Header(string value) => $"pRoXy-AuThOrIzAtIoN: bAsIc {Basic(value)}\r\n";
    private async Task<string> Issue()
    {
        var grant = await bridge.StartAuthenticatedAsync(Token);
        var url = new Uri(grant.TakeProxyUrl(Address));
        Assert.Throws<ProxyException>(() => grant.TakeProxyUrl(Address));
        Assert.Equal(Address.ToString(), url.Authority);
        Assert.StartsWith("yl:", url.UserInfo);
        Assert.Equal(24, Base64Url.DecodeFromChars(url.UserInfo.AsSpan(3)).Length);
        return url.UserInfo;
    }

    private async Task<string> Send(string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(Address, Token);
        using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request + "\r\n"), Token);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(Token);
    }

    [Fact]
    public async Task RejectBeforeRoutingRotateAndRevoke()
    {
        await using var owned = bridge;
        await Route();
        var first = await Issue();
        Assert.True(bridge.Status.LocalProxyAuthActive);
        Assert.Equal(Challenge, await Send(Connect));
        Assert.Equal(Challenge, await Send(Connect + Header("yl:" + new string('a', 32))));
        Assert.Equal(Challenge, await Send(Connect + Header(first) + Header(first)));
        Assert.Equal(Challenge, await Send("GET http://example.invalid/ HTTP/1.1\r\nProxy-Authorization: Bearer test\r\n"));
        var second = await Issue();
        Assert.False(first == second);
        Assert.Equal(Challenge, await Send(Connect + Header(first)));
        await bridge.StopAsync(Token);
        Assert.False(bridge.Status.LocalProxyAuthActive);
        await Assert.ThrowsAsync<ProxyException>(() => bridge.StartAsync(Token));
        var third = await Issue();
        Assert.False(second == third);
        Assert.Equal(Challenge, await Send(Connect + Header(second)));
        var revoked = await bridge.StartAuthenticatedAsync(Token);
        var info = new Uri(revoked.TakeProxyUrl(Address)).UserInfo;
        revoked.Dispose();
        Assert.Equal(Challenge, await Send(Connect + Header(info)));
        Assert.Equal(0, bridge.Status.EstablishedTunnels);
        Assert.Empty(bridge.GetConnectionsSnapshot().Recent);
        Assert.False(server.Pending());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task OnlyIndependentUpstreamAuthenticationCrossesTheListener(bool connect, bool proxy, bool upstreamAuth)
    {
        await using var owned = bridge;
        if (proxy) await Route(upstreamAuth);
        var local = await Issue();
        var authority = proxy ? "example.invalid" : server.LocalEndpoint.ToString();
        string request = connect ? Connect : $"GET http://{authority}/ok HTTP/1.1\r\n";
        var response = Send(request + Header(local) + "Host: example.invalid\r\n");
        using (var socket = await server.AcceptTcpClientAsync(Token))
        {
            using var stream = socket.GetStream();
            var (head, _) = await ProxyRequest.ReadHeaderAsync(stream, Token);
            var raw = Encoding.ASCII.GetString(head.Span);
            Assert.False(raw.Contains(Basic(local)) || raw.Contains(local[3..]));
            Assert.StartsWith(connect ? Connect : proxy ? request : "GET /ok HTTP/1.1\r\n", raw);
            var headers = raw.Split("\r\n").Where(h => h.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));
            if (upstreamAuth) Assert.Equal("Proxy-Authorization: Basic " + Basic("remote:fixture"), Assert.Single(headers));
            else Assert.Empty(headers);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), Token);
        }
        Assert.StartsWith("HTTP/1.1 200", await response);
        Assert.Equal(1, bridge.Status.EstablishedTunnels);
        var visible = JsonSerializer.Serialize(new { bridge.Status, connections = bridge.GetConnectionsSnapshot() });
        Assert.False(visible.Contains(Basic(local)) || visible.Contains(local[3..]));
    }

    [Fact]
    public async Task SharedAndExistingOpenListenersCannotBeSilentlyConverted()
    {
        await using var shared = new LoopbackProxyBridge();
        await using var owned = bridge;
        foreach (var listener in new[] { shared, bridge })
        {
            await listener.StartAsync(Token);
            var error = await Assert.ThrowsAsync<ProxyException>(() => listener.StartAuthenticatedAsync(Token));
            Assert.Equal(ErrorCode.YL3024, error.Code);
            Assert.False(listener.Status.LocalProxyAuthActive);
        }
    }
}
