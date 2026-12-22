using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using YueLingRelay.ProxyEngine;

public sealed class BridgeTests : IAsyncLifetime
{
    private readonly LoopbackProxyBridge bridge = new();
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(12));
    private CancellationToken Token => deadline.Token;
    private IPEndPoint Local => IPEndPoint.Parse(bridge.Status.Address!);

    public Task InitializeAsync() => bridge.StartAsync(Token);
    public async Task DisposeAsync()
    {
        await bridge.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
        deadline.Dispose();
    }

    private async Task<TcpClient> Client()
    {
        var client = new TcpClient();
        await client.ConnectAsync(Local, Token);
        return client;
    }

    private static TcpListener Echo(bool ipv6 = false)
    {
        var server = new TcpListener(ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback, 0);
        server.Start();
        return server;
    }

    private async Task<string> Header(Stream stream)
    {
        var bytes = new byte[2048];
        for (int i = 0; i < bytes.Length; i++)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(i, 1), Token);
            if (bytes.AsSpan(0, i + 1).EndsWith("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(bytes, 0, i + 1);
        }
        throw new InvalidDataException();
    }

    private const string Established = "HTTP/1.1 200 Connection Established\r\n\r\n";

    private sealed class Duplex(Task<byte[]> input) : MemoryStream
    {
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            var data = await input.WaitAsync(cancellationToken);
            await destination.WriteAsync(data, cancellationToken);
        }
    }

    [Fact]
    public async Task ConnectKeepsReversePumpAliveAfterRequestEof()
    {
        var eof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reply = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new Duplex(Task.FromResult("query"u8.ToArray()));
        using var upstream = new Duplex(reply.Task);
        bool finished = false;
        var forwarding = LoopbackProxyBridge.ForwardAsync(client, upstream, new("localhost", 443, null, 0, default),
            () => eof.SetResult(), () => finished = true, Token);
        await eof.Task.WaitAsync(Token);
        Assert.Equal("query"u8.ToArray(), upstream.ToArray());
        Assert.False(forwarding.IsCompleted);
        reply.SetResult("delayed"u8.ToArray());
        await forwarding.WaitAsync(Token);
        Assert.True(finished);
        Assert.Equal("delayed"u8.ToArray(), client.ToArray());
    }

    [Fact]
    public async Task ExactHeaderLimitAndPrefix()
    {
        const string start = "CONNECT [::1]:443 HTTP/1.1\r\nX-Padding: ";
        byte[] HeaderBytes(int count) => Encoding.ASCII.GetBytes(start.PadRight(count - 4, 'x') + "\r\n\r\n");
        using var exact = new MemoryStream(HeaderBytes(16384));
        Assert.Equal("::1", (await ProxyRequest.ReadAsync(exact, Token)).Host);
        using var excess = new MemoryStream(HeaderBytes(16385));
        await Assert.ThrowsAsync<InvalidDataException>(() => ProxyRequest.ReadAsync(excess, Token));
        using var prefetched = new MemoryStream([.. HeaderBytes(80), 0x16, 3, 1, 0, 255]);
        var parsed = await ProxyRequest.ReadAsync(prefetched, Token);
        Assert.Equal(new byte[] { 0x16, 3, 1, 0, 255 }, parsed.Prefix.ToArray());
    }

    [Fact]
    public async Task EndToEndTlsEcho()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddHours(1));
        using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
        using var server = Echo();
        using var client = await Client();
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {server.LocalEndpoint} HTTP/1.1\r\n\r\n"), Token);
        Assert.Equal(Established, await Header(stream));
        using var peer = await server.AcceptTcpClientAsync(Token);
        using var target = new SslStream(peer.GetStream());
        using var caller = new SslStream(stream, false, (_, remote, _, _) => cert.Equals(remote));
        await Task.WhenAll(
            target.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, Token),
            caller.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, Token));
        var payload = RandomNumberGenerator.GetBytes(65537);
        var buffer = new byte[payload.Length];
        await caller.WriteAsync(payload, Token);
        await target.ReadExactlyAsync(buffer, Token);
        await target.WriteAsync(buffer, Token);
        await caller.ReadExactlyAsync(buffer, Token);
        Assert.Equal(payload, buffer);
        Assert.Equal(1, bridge.Status.ActiveTunnels);
        Assert.Equal(1, bridge.Status.TotalConnections);
        Assert.StartsWith("CONNECT ", bridge.Status.LastConnection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SplitAndPrefetchedHalfClose(bool ipv6)
    {
        using var server = Echo(ipv6);
        using var client = await Client();
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {server.LocalEndpoint} HTTP/1.1\r\n\r"), Token);
        await Task.Delay(30, Token);
        await stream.WriteAsync("\nhello"u8.ToArray(), Token);
        Assert.Equal(Established, await Header(stream));
        using var peer = await server.AcceptTcpClientAsync(Token);
        var bytes = new byte[5];
        await peer.GetStream().ReadExactlyAsync(bytes, Token);
        Assert.Equal("hello", Encoding.ASCII.GetString(bytes));
        await peer.GetStream().WriteAsync("reply"u8.ToArray(), Token);
        await stream.ReadExactlyAsync(bytes, Token);
        Assert.Equal("reply", Encoding.ASCII.GetString(bytes));
        peer.Client.Shutdown(SocketShutdown.Send);
        Assert.Equal(0, await stream.ReadAsync(bytes, Token));
    }

    [Fact]
    public async Task HttpAbsoluteFormIsRewrittenAndBodyBounded()
    {
        using var server = Echo();
        using var client = await Client();
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"POST http://{server.LocalEndpoint}/a?b=1 HTTP/1.1\r\n" +
            $"Host: {server.LocalEndpoint}\r\nProxy-Authorization: test\r\nContent-Length: 4\r\n\r\ndata"), Token);
        using var peer = await server.AcceptTcpClientAsync(Token);
        Assert.Equal($"POST /a?b=1 HTTP/1.1\r\nHost: {server.LocalEndpoint}\r\nContent-Length: 4\r\nConnection: close\r\n\r\n",
            await Header(peer.GetStream()));
        var body = new byte[4];
        await peer.GetStream().ReadExactlyAsync(body, Token);
        Assert.Equal("data", Encoding.ASCII.GetString(body));
        Assert.Equal(0, peer.Available);
        await peer.GetStream().WriteAsync("HTTP/1.1 204 No Content\r\n\r\n"u8.ToArray(), Token);
        Assert.StartsWith("HTTP/1.1 204", await Header(stream));
    }

    [Theory]
    [InlineData("CONNECT host:0 HTTP/1.1")]
    [InlineData("CONNECT ::1:443 HTTP/1.1")]
    [InlineData("CONNECT localhost HTTP/1.1")]
    [InlineData("CONNECT [::1]:65536 HTTP/1.1")]
    [InlineData("POST http://localhost/ HTTP/1.1\r\nContent-Length: 1\r\nTransfer-Encoding: chunked")]
    [InlineData("POST http://localhost/ HTTP/1.1\r\nContent-Length: 1\r\nContent-Length: 2")]
    [InlineData("GET /relative HTTP/1.1")]
    [InlineData("GET https://localhost/ HTTP/1.1")]
    [InlineData("CONNECT localhost:{port} HTTP/1.1")]
    [InlineData("CONNECT 127.0.0.1:{port} HTTP/1.1")]
    [InlineData("GET http://[::ffff:127.0.0.1]:{port}/ HTTP/1.1")]
    [InlineData("oversize")]
    public async Task RejectInvalidOrRecursive(string header)
    {
        using var client = await Client();
        if (header == "oversize") header = new string('x', 16380);
        string payload = header.Replace("{port}", Local.Port.ToString()) + "\r\n\r\n";
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(payload), Token);
        Assert.StartsWith("HTTP/1.1 400", await Header(client.GetStream()));
        Assert.Equal(1, bridge.Status.TotalConnections);
    }

    [Fact]
    public async Task ExclusiveLoopbackStopAndRestart()
    {
        Assert.Equal(IPAddress.Loopback, Local.Address);
        Assert.True(Local.Port > 0);
        using var duplicate = new TcpListener(Local);
        Assert.Throws<SocketException>(() => duplicate.Start());
        using var server = Echo();
        using var client = await Client();
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {server.LocalEndpoint} HTTP/1.1\r\n\r\n"), Token);
        Assert.Equal(Established, await Header(client.GetStream()));
        using var partial = await Client();
        await bridge.StopAsync(Token).WaitAsync(Token);
        Assert.Null(bridge.Status.Address);
        Assert.Equal(0, bridge.Status.ActiveTunnels);
        await bridge.StartAsync(Token);
        Assert.NotNull(bridge.Status.Address);
    }
}
