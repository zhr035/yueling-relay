using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed class WorkspaceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    [Fact]
    public void ClaudeSelectsVisibleMainAliasOnly()
    {
        var path = Path.Combine(root.CreateSubdirectory("Claude_fixture").FullName, "claude-desktop.exe");
        File.WriteAllText(path, "");
        using var xml = new MemoryStream(Encoding.UTF8.GetBytes("""
            <Package xmlns:uap="urn:visual" xmlns:uap5="urn:alias"><Applications>
            <Application Id="SshAskpass" Executable="app\ask.exe"/>
            <Application Id="SshProxy" Executable="app\proxy.exe"/>
            <Application Id="MakeDataFolder" Executable="app\make.exe"/>
            <Application Id="App" Executable="other.exe"><uap:VisualElements AppListEntry="none"/></Application>
            <Application Id="Claude" Executable="app\Claude.exe"><Extensions>
            <uap5:Extension Category="windows.appExecutionAlias"><uap5:AppExecutionAlias>
            <uap5:ExecutionAlias Alias="claude-desktop.exe"/></uap5:AppExecutionAlias></uap5:Extension>
            </Extensions></Application></Applications></Package>
            """));
        var app = MsixCodexInstallationProvider.Parse(xml, "Claude_fixture", "1.2", root.FullName, InstallationKind.MsixStore);
        Assert.Equal(AiVendor.Claude, app.Vendor);
        Assert.Equal("Claude_fixture!Claude", app.AppUserModelId);
        Assert.True(app.Capabilities.SupportsAliasLaunch);
        Assert.Equal(path, app.AliasPath);
        Assert.Equal("claude-desktop.exe", app.ExecutionAlias);
    }

    private sealed class Capture : IProcessLauncher, ICageGuard
    {
        public int Calls;
        public CageStatus Status { get; set; } = new(CageState.Armed, CageTripReason.None, null, null, 0, 0, null, []);
        public Task<bool> VerifyNowAsync(CancellationToken ct) => Task.FromResult(false);
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new LaunchResult(1, null, "", ""));
        }
    }

    [Fact]
    public async Task GateRefusesBeforeProcessCreation()
    {
        var file = Path.Combine(root.FullName, "agy.exe");
        File.WriteAllText(file, "");
        var capture = new Capture();
        await using var bridge = new LoopbackProxyBridge();
        var launch = new LaunchOrchestrator(bridge, capture, cage: capture);
        Task Start() => launch.StartAsync(new(InstallationKind.AntigravityCli, file, new(false, true)),
            LaunchMode.BridgeProxy, RelaySettings.Default with { CagePolicy = new() { Enabled = true } }, default);
        Assert.Equal(ErrorCode.YL3021, (await Assert.ThrowsAsync<ProxyException>(Start)).Code);
        capture.Status = capture.Status with { State = CageState.Tripped };
        Assert.Equal(ErrorCode.YL3020, (await Assert.ThrowsAsync<ProxyException>(Start)).Code);
        Assert.Equal(0, capture.Calls);
    }

    private sealed class OfflineProbe : IEgressProbe
    {
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, System.Net.IPEndPoint? listener, CancellationToken ct) =>
            Task.FromResult(new EgressIdentity("192.0.2.1", "JP", null, null, null, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task WorkspaceRpcAndV1Migration()
    {
        string home = root.FullName;
        var store = new AtomicSettingsStore(home);
        await store.UpdateAsync(s => s);
        string file = Path.Combine(home, "settings.json");
        var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        old.Remove("subscriptions");
        old.Remove("cagePolicy");
        File.WriteAllText(file, old.ToJsonString());
        store = new(home);
        var loaded = await store.GetAsync();
        Assert.Null(loaded.Warning);
        Assert.Empty(loaded.Settings.Subscriptions);
        Assert.False(loaded.Settings.CagePolicy.Enabled);
        await using var bridge = new LoopbackProxyBridge();
        await using var cage = new CageSentinel(bridge, new OfflineProbe());
        var host = new HostBridge(bridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, sentinel: cage, scanner: new(home, home, home));
        async Task<JsonElement> Call(string method, object? data = null)
        {
            string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 3, method, @params = data ?? new { } });
            var reply = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(json, default));
            Assert.False(reply.TryGetProperty("error", out _), reply.ToString());
            return reply.GetProperty("result");
        }
        await Call("cage.updatePolicy", new { enabled = true, rejectDirectLeak = false });
        await Call("cage.panicTrip");
        Assert.Equal("Tripped", (await Call("cage.status")).GetProperty("state").GetString());
        await Call("cage.resetBreaker", new { acceptNewIp = false });
        Assert.False(bridge.IsBreakerTripped);
        await Call("subscriptions.save", new { id = "one", name = "Test", planTier = "basic", vendor = "Claude",
            billingCycle = "Monthly", renewalDate = "2028-01-31" });
        await Call("subscriptions.renew", new { id = "one" });
        var settings = (await new AtomicSettingsStore(home).GetAsync()).Settings;
        Assert.True(settings.CagePolicy.Enabled);
        Assert.Equal(new DateOnly(2028, 2, 29), Assert.Single(settings.Subscriptions).RenewalDate);
        Assert.Equal(1, (await Call("usage.scan")).GetProperty("subscriptions").GetArrayLength());
        await Call("subscriptions.delete", new { id = "one" });
        Assert.Empty(store.Current.Subscriptions);
    }

    [Fact]
    public async Task StandaloneDiscoveryUsesLocalPrograms()
    {
        foreach (string relative in new[] { "Programs/Antigravity/Antigravity.exe", "Programs/cursor/Cursor.exe",
            "AnthropicClaude/claude.exe", "Programs/Claude/Claude.exe" })
        {
            string path = Path.Combine(root.FullName, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }
        var apps = await new DesktopAiInstallationProvider(root.FullName).FindAsync();
        Assert.Equal([AiVendor.Antigravity, AiVendor.Cursor, AiVendor.Claude, AiVendor.Claude], apps.Select(a => a.Vendor));
    }

    private sealed class Clock(DateTimeOffset time) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => time;
    }

    [Fact]
    public async Task OfflineMetricsOnly()
    {
        var now = DateTimeOffset.UtcNow;
        var stamp = now.ToString("O");
        long epoch = now.ToUnixTimeSeconds();
        string latest = $$$$$"""
            {"timestamp":"{{{{{stamp}}}}}","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":41,"output_tokens":9,"total_tokens":50}},"rate_limits":{"plan_type":"plus","primary":{"used_percent":33,"window_minutes":300,"resets_at":{{{{{epoch+300}}}}}},"secondary":{"used_percent":10,"window_minutes":10080,"resets_at":{{{{{epoch+7200}}}}}},"credits":{"balance":"4","has_credits":true}}}}
            """;
        string earlier = latest.Replace(":50}", ":22}").Replace("plus", "pro").Replace(stamp, now.AddHours(-6).ToString("O"));
        var sessions = root.CreateSubdirectory("sessions/nested");
        File.WriteAllLines(Path.Combine(sessions.FullName, "session.jsonl"), ["{", latest, earlier]);
        var archive = root.CreateSubdirectory("archived_sessions");
        File.WriteAllText(Path.Combine(archive.FullName, "older.jsonl"), earlier);
        var projects = root.CreateSubdirectory("projects");
        string row = $$$$$"""
            {"timestamp":"{{{{{stamp}}}}}","uuid":"one","message":{"model":"opus","content":"ignore","usage":{"input_tokens":4,"output_tokens":3,"cache_creation_input_tokens":2,"cache_read_input_tokens":1}}}
            """;
        File.WriteAllLines(Path.Combine(projects.FullName, "usage.jsonl"), [row, row, row.Replace("one","two").Replace("opus","sonnet")]);
        root.CreateSubdirectory("antigravity/brain/item");
        using var trap = File.Open(Path.Combine(root.FullName, "auth.json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var trap2 = File.Open(Path.Combine(root.FullName, ".credentials.json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var trap3 = File.Open(Path.Combine(root.FullName, "oauth_creds.json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var trap4 = File.Open(Path.Combine(root.FullName, "google_accounts.json"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var home = root.FullName;
        var result = await new LocalAiUsageScanner(home, home, home, new Clock(now)).ScanAsync();
        Assert.Equal(1, result.Skipped);
        Assert.Equal(50, result.Codex.FiveHours.Total);
        Assert.Equal(72, result.Codex.ThirtyDays.Total);
        Assert.Equal(20, result.Claude.FiveHours.Total);
        Assert.Equal(2, result.Models.Length);
        Assert.Equal(50, result.Models[0].SharePercent);
        Assert.Equal("plus", result.RateLimits!.PlanType);
        Assert.Equal(300, result.RateLimits.Primary!.RemainingSeconds);
        Assert.Equal(7200, result.RateLimits.Secondary!.RemainingSeconds);
        Assert.True(result.RateLimits.Credits!.HasCredits);
        Assert.Equal(1, result.Activity[1].Week);
        Assert.DoesNotContain("ignore", JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(-1, ExpiryStatus.Expired)]
    [InlineData(0, ExpiryStatus.Critical)]
    [InlineData(3, ExpiryStatus.Critical)]
    [InlineData(7, ExpiryStatus.ExpiringSoon)]
    [InlineData(8, ExpiryStatus.Active)]
    public void CalendarCycles(int days, ExpiryStatus expected)
    {
        var due = new DateOnly(2028, 2, 29);
        var plan = new SubscriptionPlan("id", AiVendor.Claude, "Plan", "Tier", BillingCycle.Yearly, due);
        var status = plan.Evaluate(due.AddDays(-days));
        Assert.Equal(expected, status.ExpiryStatus);
        Assert.Equal(days, status.DaysRemaining);
        Assert.InRange(status.ProgressPercent, 0, 100);
        Assert.Equal(new DateOnly(2029, 2, 28), plan.Renew().RenewalDate);
        Assert.Equal(due.AddDays(30), (plan with { BillingCycle = BillingCycle.CustomDays }).Renew().RenewalDate);
    }
}
