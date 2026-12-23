using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;
using MatchType = YueLingRelay.Core.MatchType;
using static MockHttpProxyServer;

public sealed class AcceptanceBridgeAndExclusionTests : IDisposable
{
    private readonly CancellationTokenSource limit = new(TimeSpan.FromSeconds(15));
    private CancellationToken Token => limit.Token;
    public void Dispose() => limit.Dispose();

    private sealed class FixedProbe : IEgressProbe
    {
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct) =>
            Task.FromResult(new EgressIdentity("198.51.100.10", "JP", "Tokyo", "AS64496", "Mock",
                DateTimeOffset.UtcNow, "192.0.2.10"));
    }

    private sealed class EchoUpstream : MockHttpProxyServer
    {
        public async Task<TcpClient> AcceptTunnelAsync(string expectedHost, CancellationToken ct)
        {
            var peer = await Listener.AcceptTcpClientAsync(ct);
            var header = await Header(peer.GetStream(), ct);
            Assert.StartsWith($"CONNECT {expectedHost}:443 ", header);
            await peer.GetStream().WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), ct);
            return peer;
        }
    }

    private static async Task<(TcpClient Client, string Response)> ConnectRawAsync(string address, string host, CancellationToken ct)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(address), ct);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {host}:443 HTTP/1.1\r\n\r\n"), ct);
        return (client, await Header(client.GetStream(), ct));
    }

    [Fact]
    public async Task IsolatedLaneFollowingGlobalWithoutGlobalRulesBypassesDefaultDirectRejectionWhilePreservingGuard()
    {
        using var upstream = new EchoUpstream();
        var oldRules = new RoutingRule[]
        {
            new("ag-1", "cloudcode-pa.googleapis.com", true, 10, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "A"),
            new("ai-default", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)
        };
        var laneWithoutRules = new ClientChannelConfig("antigravity", "Antigravity CLI", AiVendor.Antigravity,
            ProfileId: null, IsolateBridge: true, UseGlobalRules: false, CageGuardEnabled: true);
        var laneWithRules = new ClientChannelConfig("gemini", "Gemini CLI", AiVendor.Gemini,
            ProfileId: null, IsolateBridge: true, UseGlobalRules: true, CageGuardEnabled: true);

        var settings = RelaySettings.Default with
        {
            ActiveProfileId = "A",
            Profiles = [Profile.Direct, upstream.Node("A")],
            Rules = oldRules,
            CagePolicy = new CagePolicy { Enabled = true, RejectDirectLeak = true },
            ClientChannels = [laneWithoutRules, laneWithRules]
        };

        await using var pool = new AppBridgePool(probe: new FixedProbe());
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, Token);
        var noRulesLane = pool.GetOrCreateLane("antigravity");
        var withRulesLane = pool.GetOrCreateLane("gemini");
        await Task.WhenAll(noRulesLane.Bridge.StartAsync(Token), withRulesLane.Bridge.StartAsync(Token));
        Assert.True(await noRulesLane.Cage.VerifyNowAsync(Token));
        Assert.True(await withRulesLane.Cage.VerifyNowAsync(Token));

        // Lane with UseGlobalRules=false follows global node A directly -> succeeds for oauth2.googleapis.com.
        var accept1 = upstream.AcceptTunnelAsync("oauth2.googleapis.com", Token);
        var (c1, resp1) = await ConnectRawAsync(noRulesLane.Bridge.Status.Address!, "oauth2.googleapis.com", Token);
        using (c1)
        using (var peer1 = await accept1)
        {
            Assert.StartsWith("HTTP/1.1 200", resp1);
            await c1.GetStream().WriteAsync("ping"u8.ToArray(), Token);
            var buf = new byte[4];
            await peer1.GetStream().ReadExactlyAsync(buf, Token);
            Assert.Equal("ping"u8.ToArray(), buf);
        }

        // Lane with UseGlobalRules=true still blocks unmatched host with YL3016 under RejectDirectLeak!
        var (c2, resp2) = await ConnectRawAsync(withRulesLane.Bridge.Status.Address!, "oauth2.googleapis.com", Token);
        using (c2)
        {
            Assert.StartsWith("HTTP/1.1 403", resp2);
        }
        Assert.Equal(ErrorCode.YL3016, withRulesLane.Bridge.GetConnectionsSnapshot().Recent[0].ErrorCode);

        // After non-destructive rule supplement, UseGlobalRules=true allows oauth2.googleapis.com while still rejecting unrelated hosts with YL3016.
        var supplemented = RoutingRulePresets.ApplyMissingEssentialRules(settings);
        await pool.SyncSettingsAsync(supplemented, SwitchMode.ReconnectOld, Token);
        Assert.True(await withRulesLane.Cage.VerifyNowAsync(Token));

        var accept2 = upstream.AcceptTunnelAsync("oauth2.googleapis.com", Token);
        var (c3, resp3) = await ConnectRawAsync(withRulesLane.Bridge.Status.Address!, "oauth2.googleapis.com", Token);
        using (c3)
        using (var peer2 = await accept2)
        {
            Assert.StartsWith("HTTP/1.1 200", resp3);
            await c3.GetStream().WriteAsync("ok"u8.ToArray(), Token);
            var buf = new byte[2];
            await peer2.GetStream().ReadExactlyAsync(buf, Token);
            Assert.Equal("ok"u8.ToArray(), buf);
        }
        var (c4, resp4) = await ConnectRawAsync(withRulesLane.Bridge.Status.Address!, "unmatched.example", Token);
        using (c4)
        {
            Assert.StartsWith("HTTP/1.1 403", resp4);
        }
    }

    [Fact]
    public async Task NormalClientResetAfterBidirectionalTrafficClosesWithoutYL3001()
    {
        using var upstream = new EchoUpstream();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(upstream.Node("A").ToRoute(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);

        var accepting = upstream.AcceptTunnelAsync("api2.cursor.sh", Token);
        var (client, resp) = await ConnectRawAsync(bridge.Status.Address!, "api2.cursor.sh", Token);
        using var peer = await accepting;
        Assert.StartsWith("HTTP/1.1 200", resp);

        // Bidirectional data exchange (e.g. TLS + HTTP/2 payload).
        await client.GetStream().WriteAsync("client-hello"u8.ToArray(), Token);
        var up = new byte[12];
        await peer.GetStream().ReadExactlyAsync(up, Token);
        await peer.GetStream().WriteAsync("server-reply"u8.ToArray(), Token);
        var down = new byte[12];
        await client.GetStream().ReadExactlyAsync(down, Token);

        // Simulate Windows CLI process exit or Chromium socket pool eviction sending TCP RST.
        client.LingerState = new LingerOption(true, 0);
        client.Client.Close(0);
        client.Dispose();

        while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        var record = Assert.Single(bridge.GetConnectionsSnapshot().Recent);
        Assert.True(record.BytesSent > 0 && record.BytesReceived > 0);
        Assert.Equal(ConnectionState.Closed, record.State);
        Assert.Null(record.ErrorCode);
    }

    [Fact]
    public async Task PostEofRemoteResetClosesCleanlyWithoutYL3001()
    {
        using var upstream = new EchoUpstream();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(upstream.Node("A").ToRoute(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);

        var accepting = upstream.AcceptTunnelAsync("daily-cloudcode-pa.googleapis.com", Token);
        var (client, resp) = await ConnectRawAsync(bridge.Status.Address!, "daily-cloudcode-pa.googleapis.com", Token);
        using var ownedClient = client;
        using var peer = await accepting;
        Assert.StartsWith("HTTP/1.1 200", resp);

        await client.GetStream().WriteAsync("req"u8.ToArray(), Token);
        var up = new byte[3];
        await peer.GetStream().ReadExactlyAsync(up, Token);
        await peer.GetStream().WriteAsync("res"u8.ToArray(), Token);
        var down = new byte[3];
        await client.GetStream().ReadExactlyAsync(down, Token);

        // Client cleanly sends FIN; upstream responds with TCP RST (common in local proxy relays).
        client.Client.Shutdown(SocketShutdown.Send);
        Assert.Equal(0, await peer.GetStream().ReadAsync(new byte[1], Token));
        peer.LingerState = new LingerOption(true, 0);
        peer.Client.Close(0);

        while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        var record = Assert.Single(bridge.GetConnectionsSnapshot().Recent);
        Assert.Equal(ConnectionState.Closed, record.State);
        Assert.Null(record.ErrorCode);
    }

    [Fact]
    public async Task AbruptUpstreamResetAndZeroDataClientResetStillReportYL3001()
    {
        using var upstream = new EchoUpstream();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(upstream.Node("A").ToRoute(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);

        // Case 1: Abrupt upstream reset while client is still open (even after bidirectional data!).
        var accept1 = upstream.AcceptTunnelAsync("api2.cursor.sh", Token);
        var (client1, resp1) = await ConnectRawAsync(bridge.Status.Address!, "api2.cursor.sh", Token);
        using (client1)
        using (var peer1 = await accept1)
        {
            Assert.StartsWith("HTTP/1.1 200", resp1);
            await client1.GetStream().WriteAsync("ping"u8.ToArray(), Token);
            await peer1.GetStream().ReadExactlyAsync(new byte[4], Token);
            await peer1.GetStream().WriteAsync("pong"u8.ToArray(), Token);
            await client1.GetStream().ReadExactlyAsync(new byte[4], Token);

            peer1.LingerState = new LingerOption(true, 0);
            peer1.Client.Close(0);
            try { _ = await client1.GetStream().ReadAsync(new byte[1], Token); }
            catch (IOException) { }
            while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        }
        var upstreamResetRecord = bridge.GetConnectionsSnapshot().Recent[0];
        Assert.Equal(ConnectionState.Failed, upstreamResetRecord.State);
        Assert.Equal(ErrorCode.YL3001, upstreamResetRecord.ErrorCode);

        // Case 2: Client immediately resets with zero bidirectional data.
        var accept2 = upstream.AcceptTunnelAsync("api3.cursor.sh", Token);
        var (client2, resp2) = await ConnectRawAsync(bridge.Status.Address!, "api3.cursor.sh", Token);
        using (var peer2 = await accept2)
        {
            Assert.StartsWith("HTTP/1.1 200", resp2);
            client2.LingerState = new LingerOption(true, 0);
            client2.Client.Close(0);
            client2.Dispose();
            while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        }
        var zeroDataRecord = bridge.GetConnectionsSnapshot().Recent[0];
        Assert.Equal(ConnectionState.Failed, zeroDataRecord.State);
        Assert.Equal(ErrorCode.YL3001, zeroDataRecord.ErrorCode);
    }

    private sealed class ResettingStream(byte[]? payload, bool throwReset, TaskCompletionSource? waitBeforeEnd = null,
        bool cleanEof = false, Action? onBeforeEnd = null) : Stream
    {
        private bool sent;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!sent && payload is { Length: > 0 })
            {
                sent = true;
                payload.CopyTo(buffer);
                return payload.Length;
            }
            if (waitBeforeEnd != null) await waitBeforeEnd.Task.WaitAsync(cancellationToken);
            onBeforeEnd?.Invoke();
            if (cleanEof) return 0;
            if (throwReset) throw new IOException("peer reset", new SocketException((int)SocketError.ConnectionReset));
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    [Theory]
    [InlineData(null, null, ConnectionState.Failed, ErrorCode.YL3001)]
    [InlineData("ping", null, ConnectionState.Failed, ErrorCode.YL3001)]
    [InlineData("ping", "pong", ConnectionState.Closed, null)]
    public async Task HalfCloseRemoteResetClassificationRequiresBidirectionalData(string? clientText, string? remoteText,
        ConnectionState expectedState, ErrorCode? expectedError)
    {
        using var upstream = new EchoUpstream();
        var allowClientEof = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRemoteReset = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientBytes = clientText == null ? null : Encoding.ASCII.GetBytes(clientText);
        var remoteBytes = remoteText == null ? null : Encoding.ASCII.GetBytes(remoteText);

        var clientStream = new ResettingStream(clientBytes, throwReset: false, waitBeforeEnd: allowClientEof, cleanEof: true);
        var remoteStream = new ResettingStream(remoteBytes, throwReset: true, waitBeforeEnd: allowRemoteReset);

        await using var bridge = new LoopbackProxyBridge
        {
            RelayOverride = new LoopbackProxyBridge.RelayStreams(clientStream, remoteStream,
                () => clientFinished.TrySetResult(), () => { })
        };
        await bridge.SwitchRouteAsync(upstream.Node("A").ToRoute(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);

        var accepting = upstream.AcceptTunnelAsync("halfclose-rst.test.invalid", Token);
        var (client, resp) = await ConnectRawAsync(bridge.Status.Address!, "halfclose-rst.test.invalid", Token);
        using var ownedClient = client;
        using var peer = await accepting;
        Assert.StartsWith("HTTP/1.1 200", resp);

        if (clientBytes != null)
            while (bridge.Status.BytesSent < clientBytes.Length) await Task.Delay(5, Token);
        if (remoteBytes != null)
            while (bridge.Status.BytesReceived < remoteBytes.Length) await Task.Delay(5, Token);
        allowClientEof.TrySetResult();
        await clientFinished.Task.WaitAsync(Token);
        await Task.Delay(30, Token);
        allowRemoteReset.TrySetResult();

        while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        var record = Assert.Single(bridge.GetConnectionsSnapshot().Recent);
        Assert.Equal(clientBytes?.Length ?? 0, record.BytesSent);
        Assert.Equal(remoteBytes?.Length ?? 0, record.BytesReceived);
        Assert.Equal(expectedState, record.State);
        Assert.Equal(expectedError, record.ErrorCode);
    }

    [Fact]
    public void SupplementPreservesCustomPortRejectDecisionInRuleMatcher()
    {
        var settings = RelaySettings.Default with
        {
            ActiveProfileId = "p",
            Profiles = [Profile.Direct, new("p", "Proxy", ProxyProtocol.Http, "127.0.0.1", 7897, "")],
            Rules =
            [
                new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "p"),
                new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "p"),
                new("r-8443", "Block 8443", true, 3, MatchType.Port, "8443", RuleAction.Reject),
                new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct)
            ]
        };
        Assert.Equal(RuleAction.Reject, RuleMatcher.Match(settings.Rules, "oauth2.googleapis.com", 8443)!.Action);

        var supplemented = RoutingRulePresets.ApplyMissingEssentialRules(settings);
        Assert.Equal(RuleAction.Reject, RuleMatcher.Match(supplemented.Rules, "oauth2.googleapis.com", 8443)!.Action);
        Assert.Equal(RuleAction.Profile, RuleMatcher.Match(supplemented.Rules, "oauth2.googleapis.com", 443)!.Action);
        Assert.Equal(RuleAction.Reject, RuleMatcher.Match(supplemented.Rules, "marketplace.cursorapi.com", 8443)!.Action);
        Assert.Equal(RuleAction.Profile, RuleMatcher.Match(supplemented.Rules, "marketplace.cursorapi.com", 443)!.Action);

        // Same-priority domain Reject placed ahead of Default @ 10 remains Reject after supplement (only Cursor marketplace added).
        var samePrioDomain = settings with
        {
            Rules =
            [
                new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "p"),
                new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "p"),
                new("r-goog", "Block Google", true, 10, MatchType.DomainSuffix, "googleapis.com", RuleAction.Reject),
                new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct)
            ]
        };
        var afterSamePrio = RoutingRulePresets.ApplyMissingEssentialRules(samePrioDomain);
        Assert.Equal(RuleAction.Reject, RuleMatcher.Match(afterSamePrio.Snapshot().Rules, "oauth2.googleapis.com", 443)!.Action);
        Assert.Equal(RuleAction.Reject, RuleMatcher.Match(afterSamePrio.Snapshot().Rules, "oauth2.googleapis.com", 8443)!.Action);
        Assert.Equal(RuleAction.Profile, RuleMatcher.Match(afterSamePrio.Snapshot().Rules, "marketplace.cursorapi.com", 443)!.Action);
    }

    [Fact]
    public async Task SamePriorityPortRejectAheadOfDefaultContinuesReturning403OnBridge()
    {
        using var upstream = new EchoUpstream();
        var settings = RelaySettings.Default with
        {
            ActiveProfileId = "A",
            Profiles = [Profile.Direct, upstream.Node("A")],
            Rules =
            [
                new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "A"),
                new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "A"),
                new("r-8443", "Block 8443", true, 10, MatchType.Port, "8443", RuleAction.Reject),
                new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct)
            ]
        };

        Assert.False(RoutingRulePresets.PreviewMissingEssentialRules(settings).CanApply);
        Assert.Throws<ArgumentException>(() => RoutingRulePresets.ApplyMissingEssentialRules(settings));

        await using var bridge = new LoopbackProxyBridge();
        await bridge.SwitchRouteAsync(settings.Snapshot(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);

        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        await client.GetStream().WriteAsync("CONNECT oauth2.googleapis.com:8443 HTTP/1.1\r\n\r\n"u8.ToArray(), Token);
        var resp = await Header(client.GetStream(), Token);
        Assert.StartsWith("HTTP/1.1 403", resp);
        Assert.Equal(ErrorCode.YL3016, bridge.GetConnectionsSnapshot().Recent[0].ErrorCode);
    }

    [Theory]
    [InlineData(true, true, ConnectionState.Closed, null)]
    [InlineData(true, false, ConnectionState.Failed, ErrorCode.YL3001)]
    [InlineData(false, true, ConnectionState.Failed, ErrorCode.YL3001)]
    public async Task DeterministicRelayResetClassification(bool clientResets, bool hasBidirectionalData,
        ConnectionState expectedState, ErrorCode? expectedError)
    {
        using var upstream = new EchoUpstream();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientStream = new ResettingStream(hasBidirectionalData ? "up"u8.ToArray() : null, clientResets, ready);
        var remoteStream = new ResettingStream(hasBidirectionalData ? "dn"u8.ToArray() : null, !clientResets, ready);

        await using var bridge = new LoopbackProxyBridge
        {
            RelayOverride = new LoopbackProxyBridge.RelayStreams(clientStream, remoteStream, () => { }, () => { })
        };
        await bridge.SwitchRouteAsync(upstream.Node("A").ToRoute(), SwitchMode.Graceful, Token);
        await bridge.StartAsync(Token);

        var accepting = upstream.AcceptTunnelAsync("deterministic.test.invalid", Token);
        var (client, resp) = await ConnectRawAsync(bridge.Status.Address!, "deterministic.test.invalid", Token);
        using var ownedClient = client;
        using var peer = await accepting;
        Assert.StartsWith("HTTP/1.1 200", resp);

        if (hasBidirectionalData)
        {
            while (bridge.Status.BytesSent == 0 || bridge.Status.BytesReceived == 0)
                await Task.Delay(5, Token);
        }
        ready.TrySetResult();

        while (bridge.Status.ActiveTunnels > 0) await Task.Delay(10, Token);
        var record = Assert.Single(bridge.GetConnectionsSnapshot().Recent);
        Assert.Equal(expectedState, record.State);
        Assert.Equal(expectedError, record.ErrorCode);
    }

    private sealed class SyntheticPurityHandler : HttpMessageHandler
    {
        public readonly List<string> RequestedHosts = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            lock (RequestedHosts) RequestedHosts.Add(host);
            var (code, body) = host switch
            {
                "my.ippure.com" => (200, """{"ip":"198.51.100.4","countryCode":"JP","country":"Japan","region":"Tokyo","asn":64496,"asOrganization":"SyntheticISP","isResidential":true,"fraudScore":10}"""),
                "edge-codex.test.invalid" => (200, "ip=198.51.100.4\nloc=US\ncolo=LAX\n"),
                "edge-cursor.test.invalid" => (200, "ip=198.51.100.4\nloc=JP\ncolo=NRT\n"),
                "codex.test.invalid" => (401, ""),
                "gemini.test.invalid" => (404, ""),
                "antigravity.test.invalid" => (200, ""),
                "cursor.test.invalid" => (200, ""),
                _ => (503, "")
            };
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task PurityCheckerVendorExclusionSkipsExcludedProbesAndEdgeTraces()
    {
        IpPurityChecker.VendorProbeSpec[] syntheticProbes =
        [
            new(AiVendor.Codex, "Codex", "https://codex.test.invalid/v1/models", "edge-codex.test.invalid"),
            new(AiVendor.Cursor, "Cursor", "https://cursor.test.invalid/", "edge-cursor.test.invalid"),
            new(AiVendor.Gemini, "Gemini", "https://gemini.test.invalid/"),
            new(AiVendor.Antigravity, "Antigravity", "https://antigravity.test.invalid/")
        ];

        // Excluding Codex skips BOTH its API URL AND its edge trace host; top-level edge falls back cleanly to Cursor's edge.
        using (var handler = new SyntheticPurityHandler())
        {
            var checker = new IpPurityChecker(new CompositeUpstreamConnector(), handler) { VendorProbes = syntheticProbes };
            var report = await checker.CheckAsync(Profile.Direct, ct: Token, excludedVendors: [AiVendor.Codex]);
            Assert.DoesNotContain("codex.test.invalid", handler.RequestedHosts);
            Assert.DoesNotContain("edge-codex.test.invalid", handler.RequestedHosts);
            Assert.Contains("edge-cursor.test.invalid", handler.RequestedHosts);
            Assert.Equal("NRT", report.CloudflareColo);
            Assert.True(report.RouteConsistent);
            Assert.Equal([AiVendor.Cursor, AiVendor.Gemini, AiVendor.Antigravity], report.Services.Select(s => s.Vendor));
            Assert.Equal([AiVendor.Codex], report.ExcludedVendors);
        }

        // Excluding both edge-traced vendors contacts zero edge hosts and yields RouteConsistent=null.
        using (var handler = new SyntheticPurityHandler())
        {
            var checker = new IpPurityChecker(new CompositeUpstreamConnector(), handler) { VendorProbes = syntheticProbes };
            var report = await checker.CheckAsync(Profile.Direct, ct: Token, excludedVendors: [AiVendor.Codex, AiVendor.Cursor]);
            Assert.DoesNotContain("codex.test.invalid", handler.RequestedHosts);
            Assert.DoesNotContain("cursor.test.invalid", handler.RequestedHosts);
            Assert.DoesNotContain("edge-codex.test.invalid", handler.RequestedHosts);
            Assert.DoesNotContain("edge-cursor.test.invalid", handler.RequestedHosts);
            Assert.Null(report.CloudflareExitIp);
            Assert.Null(report.RouteConsistent);
            Assert.Equal([AiVendor.Gemini, AiVendor.Antigravity], report.Services.Select(s => s.Vendor));
            Assert.Equal([AiVendor.Codex, AiVendor.Cursor], report.ExcludedVendors);
        }
    }

    private sealed class CountingCredentials : ICredentialProvider
    {
        public int Calls;
        public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<ProxyCredential?>(null);
        }
    }

    [Fact]
    public async Task NetworkDoctorExcludesConfiguredVendorsWithoutProbingThem()
    {
        var catalog = new Dictionary<AiVendor, ImmutableArray<Destination>>
        {
            [AiVendor.Codex] = [new("codex.test.invalid", 443)],
            [AiVendor.Gemini] = [new("gemini.test.invalid", 443)],
            [AiVendor.Antigravity] = [new("antigravity.test.invalid", 443)],
            [AiVendor.Cursor] = [new("cursor.test.invalid", 443)]
        }.ToImmutableDictionary();

        await using var bridge = new LoopbackProxyBridge();
        var profile = new Profile("p", "Test", ProxyProtocol.Http, "localhost", 1, "", ProxyAuthType.Basic);
        var creds = new CountingCredentials();
        var doctor = new NetworkDoctor(creds);

        // Exclude Cursor and Codex -> only Gemini and Antigravity are probed (2 calls, zero Cursor/Codex targets).
        var report = await doctor.RunForCustomVendorTargetsAsync(profile, bridge.Status, catalog,
            vendors: null, excludedVendors: [AiVendor.Cursor, AiVendor.Codex], ct: Token);
        Assert.Equal(2, creds.Calls);
        Assert.Equal([AiVendor.Gemini, AiVendor.Antigravity], report.VendorSummaries.Select(v => v.Vendor));
        Assert.Equal([AiVendor.Cursor, AiVendor.Codex], report.ExcludedVendors);
        Assert.DoesNotContain(report.Endpoints, e => e.Host is "cursor.test.invalid" or "codex.test.invalid");

        // Explicitly targeting an excluded vendor fails immediately before probing.
        await Assert.ThrowsAsync<ArgumentException>(() =>
            doctor.RunForCustomVendorTargetsAsync(profile, bridge.Status, catalog,
                vendors: [AiVendor.Cursor], excludedVendors: [AiVendor.Cursor], ct: Token));
    }
}
