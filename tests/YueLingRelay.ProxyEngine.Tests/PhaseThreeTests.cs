using System.Net;
using System.Net.Sockets;
using System.Text;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;
using MatchType = YueLingRelay.Core.MatchType;
using static MockHttpProxyServer;

public sealed class PhaseThreeTests : ICredentialProvider, IDisposable
{
    private readonly CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
    private CancellationToken Token => deadline.Token;
    public void Dispose() => deadline.Dispose();
    public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct) =>
        Task.FromResult<ProxyCredential?>(new("mock", "canary"));

    [Theory]
    [InlineData("badopenai.com", RuleAction.Direct)]
    [InlineData("openai.com.invalid", RuleAction.Direct)]
    [InlineData("OPENAI.COM.", RuleAction.Profile)]
    [InlineData("api.openai.com", RuleAction.Profile)]
    [InlineData("auth.openai.com", RuleAction.Profile)]
    [InlineData("ws.chatgpt.com", RuleAction.Profile)]
    [InlineData("chatgpt.com", RuleAction.Profile)]
    [InlineData("files.oaiusercontent.com", RuleAction.Profile)]
    [InlineData("cdn.oaistatic.com", RuleAction.Profile)]
    public void Preset(string host, RuleAction action)
    {
        var rules = RoutingRulePresets.CreateOpenAiSplitRules("a");
        Assert.All(rules, r => r.Validate());
        var match = RuleMatcher.Match(rules.Reverse(), host, 443);
        Assert.Equal(action, match!.Action);
        if (action == RuleAction.Profile) Assert.Equal("a", match.TargetId);
        if (host == "auth.openai.com") Assert.Equal(MatchType.ExactDomain, match.MatchType);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("90-80")]
    [InlineData("80-80-80")]
    public void InvalidPorts(string text) => Assert.Throws<ArgumentException>(() => RoutingRule.Ports(text));

    [Fact]
    public void PriorityAndPorts()
    {
        var rule = new RoutingRule("a", "port", true, 2, MatchType.Port, "8000-8100", RuleAction.Direct);
        RoutingRule[] rules = [rule, rule with { Priority = 1, Action = RuleAction.Reject },
            rule with { Priority = 0, Enabled = false }];
        Assert.Equal(RuleAction.Reject, RuleMatcher.Match(rules, "x", 8100)!.Action);
        Assert.Null(RuleMatcher.Match(rules, "x", 7999));
        Assert.Null(RuleMatcher.Match([rule with { Pattern = "443" }], "x", 444));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData(ErrorCode.YL3010)]
    [InlineData(ErrorCode.YL3011)]
    [InlineData(ErrorCode.YL3013)]
    [InlineData(ErrorCode.YL3014)]
    public void CooldownAndAuth(ErrorCode code)
    {
        var clock = new Clock();
        var health = new ProfileHealthTracker(clock);
        for (int i = 0; i < 3; i++) health.Report("a", ErrorCode.YL3012);
        Assert.False(health.TryBegin("a", out _));
        clock.Now = clock.Now.AddSeconds(30);
        Assert.Equal(HealthState.Recovering, health.Get("a").State);
        Assert.True(health.TryBegin("a", out _));
        Assert.False(health.TryBegin("a", out _));
        health.Report("a", null);
        Assert.Equal(HealthState.Healthy, health.Get("a").State);
        health.Report("a", code);
        clock.Now = clock.Now.AddDays(1);
        Assert.False(health.TryBegin("a", out var error));
        Assert.Equal(code, error);
    }

    private async Task Request(LoopbackProxyBridge bridge, IPEndPoint target, int status)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), Token);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {target} HTTP/1.1\r\n\r\n"), Token);
        Assert.StartsWith($"HTTP/1.1 {status}", await Header(client.GetStream(), Token));
    }

    [Theory]
    [InlineData("backup", 200)]
    [InlineData("down", 502)]
    [InlineData("reject", 403)]
    [InlineData("auth", 502)]
    [InlineData("allowed", 200)]
    public async Task GroupOnLiveBridge(string scenario, int status)
    {
        using var target = new TcpListener(IPAddress.Loopback, 0);
        target.Start();
        using var first = new MockHttpProxyServer();
        using var second = new MockHttpProxyServer();
        var profiles = new[] { Profile.Direct, first.Node(), second.Node("B") };
        first.Dispose();
        if (scenario is "down" or "allowed") second.Dispose();
        var serve = scenario switch
        {
            "backup" => second.ConnectAsync(Token),
            "auth" => second.ConnectAsync(Token, new("mock", "expected")),
            _ => Task.CompletedTask
        };
        var settings = RelaySettings.Default with
        {
            Profiles = profiles,
            FailoverGroups = [new("g", "Ordered", ["A", "B"], scenario == "allowed")],
            Rules = [scenario == "reject" ? new("r", "r", true, 0, MatchType.Default, "", RuleAction.Reject)
                : new("r", "r", true, 0, MatchType.Default, "", RuleAction.FailoverGroup, "g")]
        };
        settings.Validate();
        await using var bridge = new LoopbackProxyBridge();
        await bridge.StartAsync(Token);
        await bridge.SwitchRouteAsync(settings.Snapshot(), SwitchMode.Graceful, Token);
        await Request(bridge, (IPEndPoint)target.LocalEndpoint, status);
        await serve;
        await bridge.StopAsync(Token);
        var record = Assert.Single(bridge.GetConnectionsSnapshot().Recent);
        Assert.Equal("r", record.RuleName);
        if (scenario == "backup") { Assert.Equal("B", record.ProfileId); Assert.Equal("Ordered", record.GroupName); }
        if (scenario == "reject") Assert.Equal(ErrorCode.YL3016, record.ErrorCode);
        if (scenario == "down") Assert.Equal(ErrorCode.YL3012, record.ErrorCode);
        if (scenario == "auth")
        {
            Assert.Equal(ErrorCode.YL3010, record.ErrorCode);
            Assert.Equal(HealthState.AuthError, bridge.Health.Get("B").State);
            await bridge.StartAsync(Token);
            await Request(bridge, (IPEndPoint)target.LocalEndpoint, 502);
            Assert.Equal(1, bridge.Health.Get("B").Failures);
        }
        Assert.Equal(scenario == "allowed", target.Pending());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProxyAuthLayer(bool socks)
    {
        using var server = new MockSocks5ProxyServer();
        var expected = new ProxyCredential("mock", "different");
        var serve = socks ? server.ServeSocksAsync(expected, null, Token) : server.ConnectAsync(Token, expected);
        var node = socks ? server.Node(protocol: ProxyProtocol.Socks5, auth: ProxyAuthType.UsernamePassword)
            : server.Node(auth: ProxyAuthType.Basic);
        await using var bridge = new LoopbackProxyBridge();
        var report = await new NetworkDoctor(this).RunAsync(node, bridge.Status, [new("localhost", 443)], Token);
        await serve;
        var steps = report.Endpoints.Single().Steps;
        Assert.Equal(DiagnosticLayer.ProxyAuth, Assert.Single(report.VendorSummaries).FirstFailedLayer);
        Assert.Equal(9, steps.Length);
        Assert.Equal(DiagnosticLayer.ProxyAuth, Assert.Single(steps, s => s.State == DiagnosticState.Failed).Layer);
        Assert.Equal(socks ? ErrorCode.YL3011 : ErrorCode.YL3010, steps[5].ErrorCode);
        Assert.Equal(DiagnosticState.Skipped, steps[6].State);
    }

    [Theory]
    [InlineData(200, "Reachable")]
    [InlineData(401, "AuthenticationRequired")]
    [InlineData(403, "AccessDenied")]
    [InlineData(429, "RateLimited")]
    [InlineData(500, "ServerError")]
    public async Task NineLayers(int status, string expected)
    {
        using var server = new MockHttpsProxyServer();
        using var proxy = new MockHttpProxyServer();
        var serving = server.ServeAsync(async stream =>
        {
            var header = await Header(stream, Token);
            Assert.StartsWith("HEAD / HTTP/1.1", header);
            Assert.DoesNotContain("Authorization", header);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Mock\r\n\r\n"), Token);
        }, Token);
        var tunnel = proxy.ConnectAsync(Token, target: server.Address);
        var doctor = new NetworkDoctor(targetValidation: (_, cert, _, _) => server.Certificate.Equals(cert));
        await using var bridge = new LoopbackProxyBridge();
        var result = await doctor.RunAsync(proxy.Node(), bridge.Status, [new("localhost", server.Address.Port)], Token);
        await Task.WhenAll(serving, tunnel);
        var steps = result.Endpoints.Single().Steps;
        Assert.Equal(Enum.GetValues<DiagnosticLayer>(), steps.Select(s => s.Layer));
        Assert.DoesNotContain(steps, s => s.State == DiagnosticState.Skipped);
        Assert.Equal(expected, steps[^1].Detail);
        Assert.Equal(status, steps[^1].HttpStatus);
        if (status == 403)
        {
            var card = Assert.Single(result.VendorSummaries);
            Assert.Equal(DiagnosticLayer.HttpReachability, card.FirstFailedLayer);
            Assert.Equal(DiagnosticState.Warning, card.OverallState);
            Assert.Contains("L9", card.Summary);
        }
    }

    [Fact]
    public async Task ProxyCertificateRejectedBeforeTunnel()
    {
        using var server = new MockHttpsProxyServer();
        var serving = server.ServeAsync(_ => Task.CompletedTask, Token);
        await using var bridge = new LoopbackProxyBridge();
        var result = await new NetworkDoctor().RunAsync(server.Node(protocol: ProxyProtocol.Https),
            bridge.Status, [new("localhost", 443)], Token);
        try { await serving; }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
        { Assert.NotNull(e); }
        Assert.Equal(ErrorCode.YL3014, result.Endpoints.Single().Steps[4].ErrorCode);
        Assert.Equal(DiagnosticState.Skipped, result.Endpoints.Single().Steps[7].State);
    }

    [Fact]
    public async Task MissingCredentialsStopBeforeDns()
    {
        await using var bridge = new LoopbackProxyBridge();
        var profile = new Profile("p", "p", ProxyProtocol.Http, "localhost", 1, "", ProxyAuthType.Basic);
        var report = await new NetworkDoctor().RunAsync(profile, bridge.Status, [new("localhost", 443)], Token);
        var steps = Assert.Single(report.Endpoints).Steps;
        Assert.Equal(ErrorCode.YL3013, steps[1].ErrorCode);
        Assert.All(steps.Skip(2), s => Assert.Equal(DiagnosticState.Skipped, s.State));
    }

    [Fact]
    public async Task CertificateRejectedAtTarget()
    {
        using var server = new MockHttpsProxyServer();
        var serving = server.ServeAsync(_ => Task.CompletedTask, Token);
        await using var bridge = new LoopbackProxyBridge();
        var result = await new NetworkDoctor().RunAsync(Profile.Direct, bridge.Status, [new("127.0.0.1", server.Address.Port)], Token);
        try { await serving; }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
        { Assert.NotNull(e); }
        Assert.Equal(ErrorCode.YL3014, result.Endpoints.Single().Steps[7].ErrorCode);
        Assert.Equal(DiagnosticLayer.TargetTls, Assert.Single(result.VendorSummaries).FirstFailedLayer);
    }
}
