using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;
using MatchType = YueLingRelay.Core.MatchType;

public sealed class FailoverRegressionTests : IAsyncDisposable
{
    private const string Connect = "CONNECT shop.invalid:443 HTTP/1.1\r\n\r\n";
    private const string EmptyPost = "POST http://shop.invalid/charge HTTP/1.1\r\nContent-Length: 0\r\n\r\n";
    private const string Post = "POST http://shop.invalid/charge HTTP/1.1\r\nHost: shop.invalid\r\nContent-Length: 4\r\n\r\npay!";
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
    private CancellationToken Token => deadline.Token;
    private readonly Upstream primary = new("A");
    private readonly Upstream backup = new("B");
    private readonly Clock clock = new();
    private LoopbackProxyBridge bridge = null!;

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public async ValueTask DisposeAsync()
    {
        if (bridge != null) await bridge.DisposeAsync();
        await deadline.CancelAsync();
        try { await Task.WhenAll(primary.Serving, backup.Serving); }
        finally { primary.Dispose(); backup.Dispose(); deadline.Dispose(); }
    }

    private async Task StartAsync(string behavior, IUpstreamConnector? connector = null, string fallback = "200")
    {
        // Keep local HTTP filters from repairing malformed fields or substituting a valid 502.
        if (behavior is "bad-status" or "bad-field" || behavior.Contains("101", StringComparison.Ordinal))
        {
            primary.Certificate = MockHttpsProxyServer.Generate();
            connector = new CompositeUpstreamConnector(validation: (_, cert, _, _) => primary.Certificate.Equals(cert));
        }
        bridge = new(connector: connector) { Health = new(clock) };
        var settings = RelaySettings.Default with
        {
            Profiles = [Profile.Direct, primary.Node(behavior == "tls"), backup.Node(false)],
            FailoverGroups = [new("g", "Ordered", ["A", "B"])],
            Rules = [new("r", "All", true, 0, MatchType.Default, "", RuleAction.FailoverGroup, "g")]
        };
        settings.Validate();
        await bridge.SwitchRouteAsync(settings.Snapshot(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);
        primary.Start(behavior, Token);
        backup.Start(fallback, Token);
    }

    private async Task<string> ExchangeAsync(string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), Token);
        using var result = new MemoryStream();
        if (request == Connect)
        {
            var header = await MockHttpProxyServer.Header(stream, Token);
            Assert.Equal("HTTP/1.1 200 Connection Established\r\n\r\n", header);
            result.Write(Encoding.ASCII.GetBytes(header));
            var marker = new byte[1];
            await stream.ReadExactlyAsync(marker, Token);
            result.Write(marker);
            await stream.WriteAsync("ping"u8.ToArray(), Token);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        await stream.CopyToAsync(result, Token);
        client.Close();
        while (bridge.Status.ActiveTunnels != 0) await Task.Delay(5, Token);
        return Encoding.ASCII.GetString(result.ToArray());
    }

    private async Task TunnelViaBackupAsync(int count)
    {
        Assert.Equal("HTTP/1.1 200 Connection Established\r\n\r\nB", await ExchangeAsync(Connect));
        Assert.Equal(count, backup.Requests);
        Assert.Equal(new ProfileHealth(HealthState.Healthy), bridge.Health.Get("B"));
        var record = bridge.GetConnectionsSnapshot().Recent[0];
        Assert.Equal("B", record.ProfileId);
        Assert.Null(record.ErrorCode);
    }

    [Fact]
    public async Task Connect407SkipsPrimaryOnNextTunnel()
    {
        await StartAsync("407");
        for (int n = 1; n <= 2; n++)
        {
            await TunnelViaBackupAsync(n);
            Assert.Equal(1, primary.Requests);
            Assert.Equal(new ProfileHealth(HealthState.AuthError, 1, ErrorCode.YL3010), bridge.Health.Get("A"));
        }
    }

    [Theory]
    [InlineData("502")]
    [InlineData("503")]
    [InlineData("refused")]
    public async Task ConnectFailuresCoolDownAfterThreeAttempts(string behavior)
    {
        await StartAsync(behavior);
        for (int n = 1; n <= 3; n++)
        {
            await TunnelViaBackupAsync(n);
            Assert.Equal(behavior == "refused" ? 0 : n, primary.Requests);
            var health = bridge.Health.Get("A");
            Assert.Equal(ErrorCode.YL3012, health.Error);
            Assert.Equal(n, health.Failures);
            Assert.Equal(n < 3 ? HealthState.Degraded : HealthState.Unavailable, health.State);
            if (n < 3) Assert.Null(health.RetryAfter);
            else Assert.Equal(clock.Now.AddSeconds(30), health.RetryAfter);
        }
        var cooled = bridge.Health.Get("A");
        clock.Now = clock.Now.AddSeconds(29);
        await TunnelViaBackupAsync(4);
        Assert.Equal(cooled, bridge.Health.Get("A"));
        Assert.Equal(behavior == "refused" ? 0 : 3, primary.Requests);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Equal(HealthState.Recovering, bridge.Health.Get("A").State);
    }

    [Theory]
    [InlineData("silent")]
    [InlineData("eof")]
    [InlineData("truncated")]
    public async Task ConnectInterruptedBeforeTunnelTriesBackup(string behavior)
    {
        await StartAsync(behavior);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        await TunnelViaBackupAsync(1);
        if (behavior == "silent")
            Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(13));
        Assert.Equal(1, primary.Requests);
        Assert.Equal(new ProfileHealth(HealthState.Degraded, 1, ErrorCode.YL3012), bridge.Health.Get("A"));
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("tls")]
    public async Task PostCanFailOverBeforeFirstHttpByte(string behavior)
    {
        await StartAsync(behavior);
        Assert.Equal(Upstream.Response("200", "B"), await ExchangeAsync(Post));
        Assert.Equal(0, primary.Requests);
        Assert.Equal(behavior == "tls" ? 1 : 0, primary.Accepts);
        Assert.Equal(1, backup.Requests);
        Assert.Equal(new ProfileHealth(HealthState.Degraded, 1, ErrorCode.YL3012), bridge.Health.Get("A"));
        Assert.Equal(new ProfileHealth(HealthState.Healthy), bridge.Health.Get("B"));
    }

    private const string Continue = "HTTP/1.1 100 Continue\r\n\r\n";
    private const string Hints = "HTTP/1.1 103 Early Hints\r\nLink: </a>\r\n\r\n";
    private const string Switching = "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: fixture\r\n\r\n";
    private static readonly string LargeHints = "HTTP/1.1 103 Early Hints\r\nX-Pad: " + new string('x', 14000) + "\r\n\r\n";

    [Theory]
    [InlineData("100-200", 1, null)]
    [InlineData("103-200", 1, null)]
    [InlineData("100-407", 0, ErrorCode.YL3010)]
    [InlineData("103-503", 0, null)]
    [InlineData("100-eof", 0, ErrorCode.YL3012)]
    [InlineData("100-short", 0, ErrorCode.YL3012)]
    [InlineData("100-timeout", 0, ErrorCode.YL3004)]
    [InlineData("nine", 0, ErrorCode.YL3012)]
    [InlineData("large", 0, ErrorCode.YL3012)]
    [InlineData("eight", 1, null)]
    [InlineData("200", 1, null)]
    public async Task FinalResponseDeterminesHealthAndEvidence(string behavior, int established, ErrorCode? error)
    {
        await StartAsync(behavior);
        string received = await ExchangeAsync(Post);
        Assert.Equal(1, primary.Requests);
        Assert.Equal(0, backup.Accepts);
        Assert.Equal(established, bridge.Status.EstablishedTunnels);
        var expected = error switch
        {
            ErrorCode.YL3010 => new ProfileHealth(HealthState.AuthError, 1, error),
            null => new ProfileHealth(HealthState.Healthy),
            _ => new ProfileHealth(HealthState.Degraded, 1, error)
        };
        Assert.Equal(expected, bridge.Health.Get("A"));
        Assert.Equal(error, Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
        string interim = behavior switch
        {
            "200" => "",
            "eight" or "nine" => string.Concat(Enumerable.Repeat(Hints, 8)),
            "large" => string.Concat(Enumerable.Repeat(LargeHints, 4)),
            _ => behavior.StartsWith("103-", StringComparison.Ordinal) ? Hints : Continue
        };
        string final = error != null ? "" : Upstream.Response(behavior == "103-503" ? "503" : "200", "A");
        Assert.Equal(interim.Length + final.Length, bridge.GetConnectionsSnapshot().TotalBytesReceived);
        Assert.Equal(interim + final, received);
    }

    [Fact]
    public async Task SplitContinueWaitsForFinalResponseBeforePromotion()
    {
        await StartAsync("split");
        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(Post), Token);
        Assert.Equal(Continue, await MockHttpProxyServer.Header(stream, Token));
        Assert.Equal((1, 0, 1, 0), bridge.Capacity.Usage);
        Assert.False(bridge.Health.Get("A").Observed);
        Assert.Equal(0, bridge.Status.EstablishedTunnels);
        primary.SendFinal.SetResult();
        using var reader = new StreamReader(stream);
        Assert.Equal(Upstream.Response("200", "A"), await reader.ReadToEndAsync(Token));
        Assert.Equal(1, bridge.Status.EstablishedTunnels);
        Assert.Equal(0, backup.Accepts);
    }

    private void AssertSinglePost()
    {
        Assert.Equal(1, primary.Requests);
        Assert.Equal(0, backup.Accepts);
        Assert.Equal(0, backup.Requests);
        Assert.False(bridge.Health.Get("B").Observed);
        Assert.Equal(0, bridge.Status.EstablishedTunnels);
    }

    [Theory]
    [InlineData("101", "")]
    [InlineData("101-data", "")]
    [InlineData("101-200", "")]
    [InlineData("100-101", Continue)]
    [InlineData("103-101", Hints)]
    [InlineData("100-103-101", Continue + Hints)]
    public async Task PostRejectsUnnegotiated101WithoutReplay(string behavior, string interim)
    {
        await StartAsync(behavior);
        string received = await ExchangeAsync(Post);
        AssertSinglePost();
        Assert.Equal(new ProfileHealth(HealthState.Degraded, 1, ErrorCode.YL3012), bridge.Health.Get("A"));
        var snapshot = bridge.GetConnectionsSnapshot();
        Assert.Equal(ErrorCode.YL3012, Assert.Single(snapshot.Recent).ErrorCode);
        Assert.Equal(interim.Length, snapshot.TotalBytesReceived);
        Assert.Equal(interim.Length == 0
            ? "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"
            : interim, received);
        Assert.Equal((0, 0, 0, 0), bridge.Capacity.Usage);
    }

    [Theory]
    [InlineData("502")]
    [InlineData("503")]
    public async Task PostForwardsValidGatewayResponseOnce(string status)
    {
        await StartAsync(status);
        Assert.Equal(Upstream.Response(status, "A"), await ExchangeAsync(Post));
        AssertSinglePost();
        Assert.Equal(new ProfileHealth(HealthState.Healthy), bridge.Health.Get("A"));
        Assert.Null(Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
    }

    [Fact]
    public async Task Post407OnlyNextRequestUsesBackup()
    {
        await StartAsync("407");
        Assert.StartsWith("HTTP/1.1 502 ", await ExchangeAsync(Post));
        AssertSinglePost();
        Assert.Equal(ErrorCode.YL3010, Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
        var auth = new ProfileHealth(HealthState.AuthError, 1, ErrorCode.YL3010);
        Assert.Equal(auth, bridge.Health.Get("A"));
        Assert.Equal(Upstream.Response("200", "B"), await ExchangeAsync(Post));
        Assert.Equal(1, primary.Requests);
        Assert.Equal(1, backup.Requests);
        Assert.Equal(auth, bridge.Health.Get("A"));
    }

    [Theory]
    [InlineData("eof", ErrorCode.YL3012)]
    [InlineData("reset", ErrorCode.YL3012)]
    [InlineData("truncated", ErrorCode.YL3012)]
    [InlineData("bad-status", ErrorCode.YL3012)]
    [InlineData("bad-field", ErrorCode.YL3012)]
    [InlineData("silent", ErrorCode.YL3004)]
    public async Task PostFailureBeforeResponseIsReportedOnceWithoutReplay(string behavior, ErrorCode code)
    {
        await StartAsync(behavior);
        var result = await ExchangeAsync(Post);
        AssertSinglePost();
        Assert.Equal(new ProfileHealth(HealthState.Degraded, 1, code), bridge.Health.Get("A"));
        Assert.Equal(code, Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
        Assert.StartsWith(code == ErrorCode.YL3004 ? "HTTP/1.1 408 " : "HTTP/1.1 502 ", result);
    }

    [Fact]
    public async Task SkippedAuthErrorsDoNotCountAsNewFailures()
    {
        await StartAsync("407", fallback: "407");
        for (int i = 0; i < 3; i++)
            Assert.StartsWith("HTTP/1.1 502 ", await ExchangeAsync(Post));
        Assert.Equal(1, primary.Requests);
        Assert.Equal(1, backup.Requests);
        var auth = new ProfileHealth(HealthState.AuthError, 1, ErrorCode.YL3010);
        Assert.Equal(auth, bridge.Health.Get("A"));
        Assert.Equal(auth, bridge.Health.Get("B"));
    }

    [Fact]
    public async Task CancelWhileWaitingForResponseDoesNotDegradeUpstream()
    {
        await StartAsync("silent");
        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(Post), Token);
        await primary.Received.Task.WaitAsync(Token);
        var active = Assert.Single(bridge.GetConnectionsSnapshot().Active);
        Assert.True(await bridge.CloseConnectionAsync(active.Id, Token));
        AssertSinglePost();
        Assert.False(bridge.Health.Get("A").Observed);
        Assert.Null(Assert.Single(bridge.GetConnectionsSnapshot().Recent).ErrorCode);
    }

    [Fact]
    public async Task ConnectorFailureAfterHttpHeadersCannotRetry()
    {
        await StartAsync("eof", new FailAfterHeaders(primary));
        var result = await ExchangeAsync(EmptyPost);
        AssertSinglePost();
        Assert.StartsWith("HTTP/1.1 502 ", result);
        Assert.Equal(new ProfileHealth(HealthState.Degraded, 1, ErrorCode.YL3012), bridge.Health.Get("A"));
    }

    // Deterministically fail inside the routing attempt after the real connector has sent the headers.
    private sealed class FailAfterHeaders(Upstream primary) : IUpstreamConnector
    {
        public async Task<UpstreamConnection> ConnectAsync(RouteSnapshot route, Destination? target,
            IPEndPoint listener, CancellationToken ct)
        {
            var connection = await new HttpProxyUpstreamConnector().ConnectAsync(route, target, listener, ct);
            if (route.ProfileId != "A") return connection;
            using (connection) await primary.Received.Task.WaitAsync(ct);
            throw new IOException("Failure after header write");
        }
    }

    private sealed class Upstream : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        private readonly string id;
        public X509Certificate2? Certificate { get; set; }
        private int accepts, requests;
        public int Accepts => Volatile.Read(ref accepts);
        public TaskCompletionSource Received { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SendFinal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests => Volatile.Read(ref requests);
        public Task Serving { get; private set; } = Task.CompletedTask;

        public Upstream(string id)
        {
            this.id = id;
            listener.Start();
        }

        public Profile Node(bool tls) => new(id, id, tls || Certificate != null ? ProxyProtocol.Https : ProxyProtocol.Http,
            "127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port, "", ProxyAuthType.None);

        public void Start(string behavior, CancellationToken ct)
        {
            if (behavior == "refused") listener.Stop();
            else Serving = ServeAsync(behavior, ct);
        }

        public void Dispose()
        {
            listener.Stop();
            Certificate?.Dispose();
        }

        public static string Response(string status, string id) =>
            $"HTTP/1.1 {status} Mock\r\nX-Upstream: {id}\r\nContent-Length: 1\r\n\r\n{id}";

        private async Task ServeAsync(string behavior, CancellationToken ct)
        {
            try
            {
                while (true)
                {
                    using var peer = await listener.AcceptTcpClientAsync(ct);
                    Interlocked.Increment(ref accepts);
                    using var tls = Certificate == null ? null : new SslStream(peer.GetStream());
                    if (tls != null)
                        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Certificate }, ct);
                    Stream stream = tls == null ? peer.GetStream() : tls;
                    if (behavior == "tls")
                    {
                        var record = new byte[5];
                        await stream.ReadExactlyAsync(record, ct);
                        Assert.Equal(0x16, record[0]);
                        await stream.ReadExactlyAsync(new byte[record[3] * 256 + record[4]], ct);
                        continue; // EOF during ClientHello, before HTTP.
                    }
                    string header = await MockHttpProxyServer.Header(stream, ct);
                    bool tunnel = header.StartsWith("CONNECT ", StringComparison.Ordinal);
                    if (tunnel) Assert.StartsWith("CONNECT shop.invalid:443 HTTP/1.1\r\n", header);
                    else
                    {
                        Assert.StartsWith("POST http://shop.invalid/charge HTTP/1.1\r\n", header);
                        if (!header.Contains("Content-Length: 0\r\n", StringComparison.Ordinal))
                        {
                            Assert.Contains("Content-Length: 4\r\n", header);
                            var body = new byte[4];
                            await stream.ReadExactlyAsync(body, ct);
                            Assert.Equal("pay!", Encoding.ASCII.GetString(body));
                        }
                    }
                    Interlocked.Increment(ref requests);
                    Received.TrySetResult();
                    if (behavior == "silent") await Task.Delay(Timeout.Infinite, ct);
                    if (behavior == "eof") continue;
                    if (behavior == "reset")
                    {
                        peer.LingerState = new(true, 0);
                        continue;
                    }
                    if (behavior is "split" or "100-timeout")
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(Continue + "HTTP/1."), ct);
                        await SendFinal.Task.WaitAsync(ct);
                    }
                    var reply = behavior switch
                    {
                        "split" => Response("200", id)["HTTP/1.".Length..],
                        "100-200" => Continue + Response("200", id),
                        "103-200" => Hints + Response("200", id),
                        "101" => Switching,
                        "101-data" => Switching + "unexpected upgrade bytes",
                        "101-200" => Switching + Response("200", id),
                        "100-101" => Continue + Switching,
                        "103-101" => Hints + Switching,
                        "100-103-101" => Continue + Hints + Switching,
                        "100-407" => Continue + Response("407", id),
                        "103-503" => Hints + Response("503", id),
                        "100-eof" => Continue,
                        "100-short" => Continue + "HTTP/1.1 20",
                        "eight" => string.Concat(Enumerable.Repeat(Hints, 8)) + Response("200", id),
                        "nine" => string.Concat(Enumerable.Repeat(Hints, 9)),
                        "large" => string.Concat(Enumerable.Repeat(LargeHints, 5)),
                        "truncated" => "HTTP/1.1 20",
                        "bad-status" => "HTTP/1.1 xyz Bad\r\n\r\n",
                        "bad-field" => "HTTP/1.1 200 OK\r\nMissingColon\r\n\r\n",
                        "200" when tunnel => $"HTTP/1.1 200 OK\r\n\r\n{id}",
                        _ => Response(behavior, id)
                    };
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
                    // Rejection must not depend on the upstream closing the upgraded connection.
                    if (behavior == "101-data") await Task.Delay(Timeout.Infinite, ct);
                    if (tunnel && behavior == "200")
                    {
                        var ping = new byte[4];
                        await stream.ReadExactlyAsync(ping, ct);
                        Assert.Equal("ping", Encoding.ASCII.GetString(ping));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* fixture shutdown */ }
        }
    }
}
