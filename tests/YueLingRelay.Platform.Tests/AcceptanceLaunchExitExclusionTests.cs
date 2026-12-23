using System.Net;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;
using MatchType = YueLingRelay.Core.MatchType;

public sealed class AcceptanceLaunchExitExclusionTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    private sealed class CaptureLauncher : IProcessLauncher
    {
        public LaunchRequest? LastRequest;
        public int Pid = Environment.ProcessId;
        public DateTimeOffset? StartedAtUtc;
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new LaunchResult(Pid, null, "", "") { StartedAtUtc = StartedAtUtc });
        }
    }

    private sealed class FixedDiscovery(params AppInstallation[] installs) : IInstallationDiscovery
    {
        public AiVendor[]? LastExcluded;
        public Task<DiscoveryResult> ScanAsync(CancellationToken cancellationToken = default) =>
            ScanAsync(null, cancellationToken);
        public Task<DiscoveryResult> ScanAsync(IReadOnlyCollection<AiVendor>? excludedVendors,
            CancellationToken cancellationToken = default)
        {
            LastExcluded = excludedVendors?.ToArray();
            var filtered = installs.Where(i => excludedVendors?.Contains(i.Vendor) != true).ToArray();
            return Task.FromResult(new DiscoveryResult(filtered, false, false));
        }
    }

    private sealed class FixedProbe : IEgressProbe
    {
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct) =>
            Task.FromResult(new EgressIdentity("198.51.100.20", "JP", "Tokyo", "AS64496", "Mock",
                DateTimeOffset.UtcNow, "192.0.2.20"));
    }

    [Fact]
    public async Task ExplicitProxyArgIsPassedOnlyForAntigravityDesktopWithCurrentDynamicPort()
    {
        var agExe = Path.Combine(root.FullName, "Antigravity.exe");
        var cursorExe = Path.Combine(root.FullName, "Cursor.exe");
        var customExe = Path.Combine(root.FullName, "Tool.exe");
        var agCli = Path.Combine(root.FullName, "agy.exe");
        foreach (var file in new[] { agExe, cursorExe, customExe, agCli }) File.WriteAllText(file, "");

        var agApp = new AppInstallation(InstallationKind.StandaloneExe, agExe, new(false, true),
            Vendor: AiVendor.Antigravity, DisplayName: "Antigravity Desktop");
        var cursorApp = new AppInstallation(InstallationKind.StandaloneExe, cursorExe, new(false, true),
            Vendor: AiVendor.Cursor, DisplayName: "Cursor IDE");
        var customApp = new AppInstallation(InstallationKind.Custom, customExe, new(false, true),
            Vendor: AiVendor.Custom, DisplayName: "Custom Tool");
        var agCliApp = new AppInstallation(InstallationKind.AntigravityCli, agCli, new(false, true),
            Vendor: AiVendor.Antigravity, DisplayName: "Antigravity CLI");

        await using var bridge = new LoopbackProxyBridge();
        var capture = new CaptureLauncher();
        var orchestrator = new LaunchOrchestrator(bridge, capture);

        // Antigravity Desktop in BridgeDirect gets --proxy-server with the live ephemeral port.
        var outcome1 = await orchestrator.StartAsync(agApp, LaunchMode.BridgeDirect, RelaySettings.Default, default);
        var port1 = bridge.Status.Address!;
        Assert.True(outcome1.ExplicitProxyArgInjected);
        Assert.Equal([$"--proxy-server=http://{port1}"], capture.LastRequest!.Arguments);

        // Restart bridge -> new dynamic port is injected (never hardcoded!).
        await bridge.StopAsync();
        var outcome2 = await orchestrator.StartAsync(agApp, LaunchMode.BridgeDirect, RelaySettings.Default, default);
        var port2 = bridge.Status.Address!;
        Assert.NotEqual(port1, port2);
        Assert.True(outcome2.ExplicitProxyArgInjected);
        Assert.Equal([$"--proxy-server=http://{port2}"], capture.LastRequest!.Arguments);

        // CleanLaunch does NOT pass --proxy-server.
        var cleanOutcome = await orchestrator.StartAsync(agApp, LaunchMode.CleanLaunch, RelaySettings.Default, default);
        Assert.False(cleanOutcome.ExplicitProxyArgInjected);
        Assert.Empty(capture.LastRequest!.Arguments);

        // Incompatible / non-allowlisted apps (Cursor IDE, Custom EXE, Antigravity CLI) do NOT receive --proxy-server.
        foreach (var other in new[] { cursorApp, customApp, agCliApp })
        {
            var res = await orchestrator.StartAsync(other, LaunchMode.BridgeDirect, RelaySettings.Default, default);
            Assert.False(res.ExplicitProxyArgInjected);
            Assert.Empty(capture.LastRequest!.Arguments);
        }
    }

    [Fact]
    public void ExitPromptWarnsWhenManagedClientsDependOnPortsEvenWithZeroActiveTunnels()
    {
        // Zero tunnels and zero dependent clients -> no prompt.
        Assert.False(ManagedProcessTracker.EvaluateExitPrompt(0, [], "zh-CN").ShouldPrompt);

        var dep = new ManagedClientDependency("antigravity", "Antigravity Desktop", 4321, "127.0.0.1:50746", true);

        // Zero active tunnels + 1 running managed client -> MUST prompt in both zh-CN and en-US.
        var zh = ManagedProcessTracker.EvaluateExitPrompt(0, [dep], "zh-CN");
        Assert.True(zh.ShouldPrompt);
        Assert.Contains("Antigravity Desktop", zh.Message);
        Assert.Contains("127.0.0.1:50746", zh.Message);
        Assert.Contains("不会自动关闭", zh.Message);
        Assert.Contains("重新启动", zh.Message);

        var en = ManagedProcessTracker.EvaluateExitPrompt(0, [dep], "en-US");
        Assert.True(en.ShouldPrompt);
        Assert.Contains("Antigravity Desktop", en.Message);
        Assert.Contains("127.0.0.1:50746", en.Message);
        Assert.Contains("will not close", en.Message);

        // Verify live tracker dependency detection excludes CleanLaunch and includes BridgeProxy.
        var tracker = new ManagedProcessTracker();
        var liveApp = new AppInstallation(InstallationKind.Custom, Environment.ProcessPath!, new(false, true),
            Vendor: AiVendor.Antigravity, DisplayName: "Live Managed App");
        var started = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();

        tracker.Record(liveApp.AppKey, new LaunchResult(Environment.ProcessId, null, "", "") { StartedAtUtc = started },
            LaunchMode.CleanLaunch, started, null, 0, 0, false);
        Assert.Empty(tracker.GetRunningDependentClients([liveApp], default));

        tracker.Record(liveApp.AppKey, new LaunchResult(Environment.ProcessId, null, "", "") { StartedAtUtc = started },
            LaunchMode.BridgeProxy, started, "127.0.0.1:51196", 0, 0, false, isolatedLane: true);
        var deps = tracker.GetRunningDependentClients([liveApp], default);
        var found = Assert.Single(deps);
        Assert.Equal("127.0.0.1:51196", found.LaneAddress);
        Assert.True(found.IsolatedLane);
    }

    [Fact]
    public async Task StalePortSharedBridgeStopManualLockAndNonDestructiveSupplementViaHostBridge()
    {
        var store = new AtomicSettingsStore(Path.Combine(root.FullName, "config"));
        var liveApp = new AppInstallation(InstallationKind.Custom, Environment.ProcessPath!, new(false, true),
            Vendor: AiVendor.Antigravity, DisplayName: "Live App");
        var initial = await store.UpdateAsync(s => s with
        {
            ActiveProfileId = "a",
            Profiles = [Profile.Direct, new("a", "Upstream", ProxyProtocol.Http, "127.0.0.1", 7897, "")],
            Rules =
            [
                new("r-ag", "cloudcode-pa.googleapis.com", true, 10, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "a"),
                new("r-cur", "cursor.sh", true, 20, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "a"),
                new("r-def", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)
            ],
            ClientChannels = [new(liveApp.AppKey, "Live App", AiVendor.Antigravity, ProfileId: null, IsolateBridge: true, UseGlobalRules: false)]
        });
        await using var pool = new AppBridgePool(probe: new FixedProbe());
        await pool.SyncSettingsAsync(initial.Settings, SwitchMode.Graceful);
        var capture = new CaptureLauncher
        {
            Pid = Environment.ProcessId,
            StartedAtUtc = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime()
        };
        var host = new HostBridge(pool.GlobalBridge, new FixedDiscovery(liveApp), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, root: root.FullName, pool: pool, launcher: capture);

        async Task<JsonElement> Call(string method, object? args = null)
        {
            var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args ?? new { } });
            var reply = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(json, default));
            Assert.False(reply.TryGetProperty("error", out _), reply.ToString());
            return reply.GetProperty("result");
        }

        // Verify supplement preview + apply adds the 4 missing exact domains without touching existing rules.
        var preview = await Call("rules.previewSupplement");
        Assert.Equal(4, preview.GetProperty("additions").GetArrayLength());
        var applied = await Call("rules.applySupplement");
        Assert.Equal(7, applied.GetProperty("settings").GetProperty("rules").GetArrayLength());
        Assert.Equal(0, (await Call("rules.previewSupplement")).GetProperty("additions").GetArrayLength());

        // Verify isolated channel following global reports EffectiveGlobalRules=false and EffectiveRulesCount=0.
        var channelsBefore = await Call("channels.list");
        var laneBefore = channelsBefore[0];
        Assert.False(laneBefore.GetProperty("effectiveGlobalRules").GetBoolean());
        Assert.Equal(0, laneBefore.GetProperty("effectiveRulesCount").GetInt32());

        // Start global bridge and isolated lane, then stop global bridge -> isolated lane stays running!
        await Call("bridge.toggle", new { enabled = true });
        await pool.GetOrCreateLane(liveApp.AppKey).Bridge.StartAsync();
        var laneAddr = pool.GetOrCreateLane(liveApp.AppKey).Bridge.Status.Address!;
        Assert.NotNull(laneAddr);

        await Call("bridge.toggle", new { enabled = false });
        Assert.Null(pool.GlobalBridge.Status.Address);
        Assert.Equal(laneAddr, pool.GetOrCreateLane(liveApp.AppKey).Bridge.Status.Address);

        // Manual lock keeps lane port open (returns 503/YL3020, not port closed).
        await Call("channels.panicTrip", new { appKey = liveApp.AppKey });
        Assert.Equal(laneAddr, pool.GetOrCreateLane(liveApp.AppKey).Bridge.Status.Address);
        await Call("channels.resetBreaker", new { appKey = liveApp.AppKey });

        // Releasing isolated channel logs explicit release event.
        await Call("channels.delete", new { appKey = liveApp.AppKey });
        var logs = (await Call("logs.recent")).EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        Assert.Contains(logs, l => l.Contains("bridge.toggle stopped global") && l.Contains("isolatedChannelsUnaffected=true"));
        Assert.Contains(logs, l => l.Contains("guard.manualLock"));
        Assert.Contains(logs, l => l.Contains("channels.release reason=delete"));
    }

    [Fact]
    public async Task VendorExclusionBlocksDiscoveryUsageScanAndLaunch()
    {
        // Build isolated temp directories for Codex & Gemini/Antigravity.
        var codexHome = Path.Combine(root.FullName, "codex-home");
        Directory.CreateDirectory(Path.Combine(codexHome, "sessions"));
        File.WriteAllText(Path.Combine(codexHome, "sessions", "s.jsonl"),
            """{"timestamp":"2026-12-23T00:00:00Z","payload":{"info":{"total_token_usage":{"input_tokens":10,"output_tokens":5,"total_tokens":15}}}}""" + "\n");

        var geminiHome = Path.Combine(root.FullName, "gemini-home");
        Directory.CreateDirectory(Path.Combine(geminiHome, "antigravity", "conversations"));
        Directory.CreateDirectory(Path.Combine(geminiHome, "history"));
        File.WriteAllText(Path.Combine(geminiHome, "antigravity", "conversations", "c1.txt"), "x");
        File.WriteAllText(Path.Combine(geminiHome, "history", "h1.txt"), "y");

        // LocalAiUsageScanner skips Codex and Gemini history when excluded; still counts Antigravity conversations.
        var scanner = new LocalAiUsageScanner(codexHome, Path.Combine(root.FullName, "unused-empty"), geminiHome);
        var report = await scanner.ScanAsync([], default, "USD", [AiVendor.Codex, AiVendor.Gemini]);
        Assert.Equal(MetricAvailability.Excluded, report.CodexStatus!.Availability);
        Assert.Equal(0, report.CodexStatus.FilesScanned);
        Assert.Equal(0, report.Codex.ThirtyDays.Total);
        Assert.DoesNotContain(report.Activity, a => a.Source == "history");
        Assert.Contains(report.Activity, a => a.Source == "antigravity/conversations" && a.Entries == 1);

        // Excluding both Antigravity and Gemini marks GeminiStatus Excluded with zero activity.
        var bothExcluded = await scanner.ScanAsync([], default, "USD", [AiVendor.Codex, AiVendor.Gemini, AiVendor.Antigravity]);
        Assert.Equal(MetricAvailability.Excluded, bothExcluded.GeminiStatus!.Availability);
        Assert.Empty(bothExcluded.Activity);

        // DesktopAiInstallationProvider skips excluded vendors before checking disk.
        var fakeLocalApp = Path.Combine(root.FullName, "localapp");
        Directory.CreateDirectory(Path.Combine(fakeLocalApp, "Programs", "Antigravity"));
        Directory.CreateDirectory(Path.Combine(fakeLocalApp, "Programs", "cursor"));
        File.WriteAllText(Path.Combine(fakeLocalApp, "Programs", "Antigravity", "Antigravity.exe"), "");
        File.WriteAllText(Path.Combine(fakeLocalApp, "Programs", "cursor", "Cursor.exe"), "");
        var desktopProvider = new DesktopAiInstallationProvider(fakeLocalApp);
        var found = await desktopProvider.FindAsync([AiVendor.Cursor]);
        var only = Assert.Single(found);
        Assert.Equal(AiVendor.Antigravity, only.Vendor);

        // HostBridge persists excludedVendors, filters discovery, and blocks launch of excluded vendor.
        var store = new AtomicSettingsStore(Path.Combine(root.FullName, "config2"));
        var ag = new AppInstallation(InstallationKind.StandaloneExe, Path.Combine(fakeLocalApp, "Programs", "Antigravity", "Antigravity.exe"),
            new(false, true), Vendor: AiVendor.Antigravity, DisplayName: "Antigravity Desktop");
        var cur = new AppInstallation(InstallationKind.StandaloneExe, Path.Combine(fakeLocalApp, "Programs", "cursor", "Cursor.exe"),
            new(false, true), Vendor: AiVendor.Cursor, DisplayName: "Cursor IDE");
        var disc = new FixedDiscovery(ag, cur);
        await using var pool = new AppBridgePool(probe: new FixedProbe());
        var host = new HostBridge(pool.GlobalBridge, disc, new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, root: root.FullName, pool: pool, scanner: scanner, launcher: new CaptureLauncher());

        var upd = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(
            """{"jsonrpc":"2.0","id":1,"method":"settings.update","params":{"excludedVendors":["Cursor"]}}""", default));
        Assert.False(upd.TryGetProperty("error", out _), upd.ToString());

        var scanResp = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(
            """{"jsonrpc":"2.0","id":2,"method":"discovery.scan","params":{}}""", default));
        var installs = scanResp.GetProperty("result").GetProperty("installations");
        Assert.Equal(1, installs.GetArrayLength());
        Assert.Equal("Antigravity", installs[0].GetProperty("vendor").GetString());
        Assert.Equal([AiVendor.Cursor], disc.LastExcluded);

        // Direct LaunchOrchestrator rejects excluded vendor with YL3016.
        var orch = new LaunchOrchestrator(pool.GlobalBridge, new CaptureLauncher());
        var ex = await Assert.ThrowsAsync<ProxyException>(() =>
            orch.StartAsync(cur, LaunchMode.BridgeDirect, store.Current, default));
        Assert.Equal(ErrorCode.YL3016, ex.Code);
    }

    [Fact]
    public async Task CustomPathMatchingExcludedVendorIsBlockedAcrossDiscoveryAndLaunchAndPreset()
    {
        var customCursorExe = Path.Combine(root.FullName, "Cursor.exe");
        var customNeutralExe = Path.Combine(root.FullName, "MyTool.exe");
        File.WriteAllText(customCursorExe, "");
        File.WriteAllText(customNeutralExe, "");

        var store = new AtomicSettingsStore(Path.Combine(root.FullName, "config-custom-excl"));
        await store.UpdateAsync(s => s with
        {
            ActiveProfileId = "a",
            Profiles = [Profile.Direct, new("a", "Upstream", ProxyProtocol.Http, "127.0.0.1", 7897, "")],
            CustomInstallations = [customCursorExe, customNeutralExe],
            ExcludedVendors = [AiVendor.Cursor]
        });

        await using var pool = new AppBridgePool(probe: new FixedProbe());
        var capture = new CaptureLauncher();
        var host = new HostBridge(pool.GlobalBridge, new FixedDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, root: root.FullName, pool: pool, launcher: capture);

        // discovery.scan skips excluded custom Cursor.exe without exposing it, keeping unrecognized custom tool.
        var scan = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(
            """{"jsonrpc":"2.0","id":1,"method":"discovery.scan","params":{}}""", default));
        var installs = scan.GetProperty("result").GetProperty("installations");
        Assert.Equal(1, installs.GetArrayLength());
        Assert.Equal(customNeutralExe, installs[0].GetProperty("executable").GetString());

        // launch.start targeting excluded custom Cursor.exe is blocked with YL3016 and never calls launcher.
        var launchReq = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "launch.start",
            @params = new { mode = "CleanLaunch", target = customCursorExe }
        });
        var launchResp = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(launchReq, default));
        Assert.Equal("YL3016", launchResp.GetProperty("error").GetProperty("data").GetString());
        Assert.Null(capture.LastRequest);

        // Direct LaunchOrchestrator also blocks InstallationKind.Custom + AiVendor.Custom when path matches excluded vendor.
        var customApp = new AppInstallation(InstallationKind.Custom, customCursorExe, new(false, true),
            Vendor: AiVendor.Custom, DisplayName: "Cursor");
        var orch = new LaunchOrchestrator(pool.GlobalBridge, capture);
        var ex = await Assert.ThrowsAsync<ProxyException>(() =>
            orch.StartAsync(customApp, LaunchMode.CleanLaunch, store.Current, default));
        Assert.Equal(ErrorCode.YL3016, ex.Code);
        Assert.Null(capture.LastRequest);

        // rules.applyMultiAiPreset rejects excluded vendor target with YL3016.
        var presetResp = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(
            """{"jsonrpc":"2.0","id":3,"method":"rules.applyMultiAiPreset","params":{"targets":[{"vendor":"Cursor","action":"Profile","targetId":"a"}]}}""",
            default));
        Assert.Equal("YL3016", presetResp.GetProperty("error").GetProperty("data").GetString());
    }

    [Fact]
    public async Task ExitDependenciesSurviveMidSessionVendorExclusionAndTrackMultipleConcurrentInstances()
    {
        var agyCli = Path.Combine(root.FullName, "agy.exe");
        File.WriteAllText(agyCli, "");
        var agyApp = new AppInstallation(InstallationKind.AntigravityCli, agyCli, new(false, true),
            Vendor: AiVendor.Antigravity, DisplayName: "Antigravity CLI");

        var store = new AtomicSettingsStore(Path.Combine(root.FullName, "config-exit-excl"));
        await store.UpdateAsync(s => s with
        {
            ClientChannels = [new(agyApp.AppKey, "Antigravity CLI", AiVendor.Antigravity, IsolateBridge: true, UseGlobalRules: false)]
        });

        await using var pool = new AppBridgePool(probe: new FixedProbe());
        await pool.SyncSettingsAsync(store.Current, SwitchMode.Graceful);
        var currentProc = System.Diagnostics.Process.GetCurrentProcess();
        var capture = new CaptureLauncher
        {
            Pid = currentProc.Id,
            StartedAtUtc = currentProc.StartTime.ToUniversalTime()
        };
        var host = new HostBridge(pool.GlobalBridge, new FixedDiscovery(agyApp), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, root: root.FullName, pool: pool, launcher: capture);

        // Launch CLI on isolated BridgeDirect lane.
        var launchReq = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "launch.startCli",
            @params = new { mode = "BridgeDirect", target = agyCli }
        });
        var launched = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(launchReq, default));
        Assert.False(launched.TryGetProperty("error", out _), launched.ToString());
        var laneAddr = launched.GetProperty("result").GetProperty("laneAddress").GetString();
        Assert.NotNull(laneAddr);

        var depsBefore = await host.GetRunningDependentClientsAsync();
        Assert.Single(depsBefore);
        Assert.Equal(laneAddr, depsBefore[0].LaneAddress);
        Assert.True(ManagedProcessTracker.EvaluateExitPrompt(0, depsBefore, "zh-CN").ShouldPrompt);

        // Exclude Antigravity mid-session -> discovered drops it, yet exit dependency MUST remain reported!
        var exclResp = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(
            """{"jsonrpc":"2.0","id":2,"method":"settings.update","params":{"excludedVendors":["Antigravity"]}}""", default));
        Assert.False(exclResp.TryGetProperty("error", out _), exclResp.ToString());

        var depsAfter = await host.GetRunningDependentClientsAsync();
        var dep = Assert.Single(depsAfter);
        Assert.Equal(currentProc.Id, dep.Pid);
        Assert.Equal(laneAddr, dep.LaneAddress);
        Assert.True(ManagedProcessTracker.EvaluateExitPrompt(0, depsAfter, "zh-CN").ShouldPrompt);

        // Retrying launch via RPC now fails consistently with YL3016 (not YL3003).
        var retryResp = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(launchReq, default));
        Assert.Equal("YL3016", retryResp.GetProperty("error").GetProperty("data").GetString());

        // Multi-instance CLI tracking: second exited/dead PID does not erase live first PID.
        var tracker = new ManagedProcessTracker();
        tracker.Record(agyApp.AppKey, new LaunchResult(currentProc.Id, null, "", "") { StartedAtUtc = currentProc.StartTime.ToUniversalTime() },
            LaunchMode.BridgeDirect, currentProc.StartTime.ToUniversalTime(), "127.0.0.1:51001", 0, 0, cli: true, isolatedLane: true, app: agyApp);
        tracker.Record(agyApp.AppKey, new LaunchResult(999999, null, "", "") { StartedAtUtc = DateTimeOffset.UtcNow },
            LaunchMode.BridgeDirect, DateTimeOffset.UtcNow, "127.0.0.1:51001", 0, 0, cli: true, isolatedLane: true, app: agyApp);
        var multiDeps = tracker.GetRunningDependentClients(default);
        var survivor = Assert.Single(multiDeps);
        Assert.Equal(currentProc.Id, survivor.Pid);
    }
}
