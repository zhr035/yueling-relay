using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using YueLingRelay.Core;

internal class MockHttpProxyServer : IDisposable
{
    protected readonly TcpListener Listener = new(IPAddress.Loopback, 0);
    public IPEndPoint Address => (IPEndPoint)Listener.LocalEndpoint;
    public MockHttpProxyServer() => Listener.Start();
    public virtual void Dispose() => Listener.Stop();
    public Profile Node(string id = "A", ProxyProtocol protocol = ProxyProtocol.Http, ProxyAuthType auth = ProxyAuthType.None)
        => new(id, id, protocol, "127.0.0.1", Address.Port, "", auth);

    public static async Task<string> Header(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[16384];
        for (int i = 0; i < buffer.Length; i++)
        {
            await stream.ReadExactlyAsync(buffer.AsMemory(i, 1), ct);
            if (buffer.AsSpan(0, i + 1).EndsWith("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(buffer, 0, i + 1);
        }
        throw new InvalidDataException();
    }

    public virtual async Task ServeAsync(Func<Stream, Task> action, CancellationToken ct)
    {
        using var peer = await Listener.AcceptTcpClientAsync(ct);
        await action(peer.GetStream());
    }

    public Task ConnectAsync(CancellationToken ct, ProxyCredential? expected = null, IPEndPoint? target = null,
        string marker = "") => ServeAsync(async stream =>
    {
        string header = await Header(stream, ct);
        Assert.StartsWith("CONNECT ", header);
        var auth = expected == null ? null : Convert.ToBase64String(Encoding.UTF8.GetBytes($"{expected.Username}:{expected.Password}"));
        if (expected == null) Assert.DoesNotContain("Proxy-Authorization:", header);
        else if (!header.Contains($"Proxy-Authorization: Basic {auth}\r\n", StringComparison.Ordinal))
        {
            await stream.WriteAsync("HTTP/1.1 407 Authentication Required\r\n\r\n"u8.ToArray(), ct);
            return;
        }
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\n\r\n{marker}"), ct);
        if (target != null) await RelayAsync(stream, target, ct);
    }, ct);

    protected static async Task RelayAsync(Stream stream, IPEndPoint target, CancellationToken ct)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(target, ct);
        var remote = client.GetStream();
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var up = stream.CopyToAsync(remote, end.Token);
        var down = remote.CopyToAsync(stream, end.Token);
        await Task.WhenAny(up, down);
        await end.CancelAsync();
        try { await Task.WhenAll(up, down); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* normal EOF */ }
    }
}

internal sealed class MockHttpsProxyServer : MockHttpProxyServer
{
    public X509Certificate2 Certificate { get; } = Generate();

    public static X509Certificate2 Generate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
    }

    public override async Task ServeAsync(Func<Stream, Task> action, CancellationToken ct)
    {
        using var peer = await Listener.AcceptTcpClientAsync(ct);
        using var tls = new SslStream(peer.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, ct);
        await action(tls);
    }

    public override void Dispose() { Certificate.Dispose(); base.Dispose(); }
}

internal sealed class MockSocks5ProxyServer : MockHttpProxyServer
{
    public async Task ServeSocksAsync(ProxyCredential? expected, IPEndPoint? target, CancellationToken ct,
        bool local = false, bool downgrade = false)
    {
        using var peer = await Listener.AcceptTcpClientAsync(ct);
        var stream = peer.GetStream();
        async Task<byte[]> Read(int n)
        {
            var bytes = new byte[n];
            await stream.ReadExactlyAsync(bytes, ct);
            return bytes;
        }
        byte method = expected == null ? (byte)0 : (byte)2;
        Assert.Equal(new byte[] { 5, 1, method }, await Read(3));
        await stream.WriteAsync(new byte[] { 5, downgrade ? (byte)0 : method }, ct);
        if (downgrade) return;
        if (expected != null)
        {
            Assert.Equal(1, (await Read(1))[0]);
            var user = Encoding.UTF8.GetString(await Read((await Read(1))[0]));
            var password = Encoding.UTF8.GetString(await Read((await Read(1))[0]));
            bool ok = expected.Username == user && expected.Password == password;
            await stream.WriteAsync(new byte[] { 1, ok ? (byte)0 : (byte)1 }, ct);
            if (!ok) return;
        }
        if (target == null) return;
        Assert.Equal(new byte[] { 5, 1, 0 }, await Read(3));
        var type = (await Read(1))[0];
        if (local)
        {
            Assert.True(type is 1 or 4);
            Assert.True(IPAddress.IsLoopback(new IPAddress(await Read(type == 1 ? 4 : 16))));
        }
        else
        {
            Assert.Equal(3, type);
            Assert.Equal("remote.invalid", Encoding.ASCII.GetString(await Read((await Read(1))[0])));
        }
        Assert.Equal(new byte[] { 1, 187 }, await Read(2));
        await stream.WriteAsync(new byte[] { 5, 0, 0, 3, 3, 97, 98, 99, 0, 0 }, ct);
        await RelayAsync(stream, target, ct);
    }
}
