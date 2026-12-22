using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed partial class ChannelTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task V20SettingsRoundTripWithoutChannelsOrQuarantine()
    {
        var store = new AtomicSettingsStore(root.FullName);
        await store.UpdateAsync(s => s with
        {
            ActiveProfileId = "p", Profiles = [Profile.Direct, new("p", "P", ProxyProtocol.Http, "localhost", 1000, "")]
        });
        var path = Path.Combine(root.FullName, "settings.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsObject();
        Assert.True(json.Remove("clientChannels"));
        await File.WriteAllTextAsync(path, json.ToJsonString());
        var result = await new AtomicSettingsStore(root.FullName).GetAsync();
        Assert.Null(result.Warning);
        Assert.Empty(result.Settings.ClientChannels);
        Assert.Equal("p", result.Settings.ActiveProfileId);
        Assert.Equal(2, result.Settings.Profiles.Length);
        Assert.Equal(json.ToJsonString(), await File.ReadAllTextAsync(path));
    }

    private sealed class FakeLauncher : IProcessLauncher
    {
        public int Calls;
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Assert.True(request.ObserveStartup);
            return Task.FromResult(new LaunchResult(111, 0, "", "") { ExitAfter = TimeSpan.FromSeconds(2) });
        }
    }

    [Fact]
    public async Task RunningExternalIsNeverRelaunchedAndRapidExitIsUnprotected()
    {
        var app = new AppInstallation(InstallationKind.Custom, Environment.ProcessPath!, new(false, true));
        Assert.Contains(Environment.ProcessId, ProcessInspector.InspectRunning(app, new HashSet<int> { Environment.ProcessId }, default).ManagedPids);
        var capture = new FakeLauncher();
        var tracker = new ManagedProcessTracker();
        await using var bridge = new LoopbackProxyBridge();
        var launcher = new LaunchOrchestrator(bridge, capture, tracker: tracker);
        var external = await launcher.StartAsync(app, LaunchMode.BridgeDirect, RelaySettings.Default, default);
        Assert.True(external.AlreadyRunning && external.ExternalInstanceDetected);
        Assert.Null(external.Pid);
        Assert.Equal(ProtectionLevel.Unprotected, external.Protection);
        Assert.Equal(ProtectionReason.ExternalInstanceRunning, external.ProtectionReason);
        Assert.Equal(0, capture.Calls);

        var target = Path.Combine(root.FullName, "fixture.exe");
        File.WriteAllText(target, "");
        var reused = await launcher.StartAsync(app with { Executable = target }, LaunchMode.BridgeDirect, RelaySettings.Default, default);
        Assert.True(reused.SingleInstanceReused);
        Assert.Equal(ProtectionLevel.Unprotected, reused.Protection);
        Assert.Equal(ProtectionReason.SingleInstanceReused, reused.ProtectionReason);
        var last = tracker.Last(reused.AppKey!);
        Assert.Equal(bridge.Status.Address, last!.LaneAddress);
        Assert.Equal(0, last.InitialConnections);
        Assert.False(tracker.Record("other", new(1, 0, "", ""), LaunchMode.BridgeDirect,
            DateTimeOffset.UtcNow, null, 0, 1, false).SingleInstanceReused);
    }

    [Fact]
    public void ProtectionRequiresLiveManagedProcessAndCurrentApprovedListener()
    {
        var launch = new ManagedLaunch(1, LaunchMode.BridgeProxy, DateTimeOffset.UtcNow, "127.0.0.1:2345", 0, false, false);
        var clear = new CageStatus(CageState.Clear, CageTripReason.None, null, null, 0, 0, null, []);
        var address = launch.LaneAddress;
        Assert.Equal((ProtectionLevel.Unverified, ProtectionReason.SharedBridge),
            ManagedProcessTracker.EvaluateProtection(launch, true, false, address, clear));
        Assert.Equal(ProtectionReason.NotLaunchedByRelay,
            ManagedProcessTracker.EvaluateProtection(null, false, false, address, clear).Reason);
        Assert.Equal(ProtectionLevel.Unprotected,
            ManagedProcessTracker.EvaluateProtection(launch, false, false, address, clear).Level);
        Assert.Equal(ProtectionReason.BridgeStopped,
            ManagedProcessTracker.EvaluateProtection(launch, true, false, "127.0.0.1:8888", clear).Reason);
        Assert.Equal(ProtectionReason.CageDisabled, ManagedProcessTracker.EvaluateProtection(launch,
            true, false, address, clear with { State = CageState.Disabled }).Reason);
        Assert.Equal(ProtectionReason.ExternalInstanceRunning,
            ManagedProcessTracker.EvaluateProtection(launch, true, true, address, clear).Reason);
        foreach (var mode in new[] { LaunchMode.CleanLaunch, LaunchMode.FollowDefault })
            Assert.Equal(ProtectionReason.UnguardedLaunchMode, ManagedProcessTracker.EvaluateProtection(
                launch with { Mode = mode }, true, false, address, clear).Reason);
        foreach (var reason in new[] { CageTripReason.SystemResumed, CageTripReason.NetworkChanged })
            Assert.Equal((ProtectionLevel.Unverified, Enum.Parse<ProtectionReason>(reason.ToString())),
                ManagedProcessTracker.EvaluateProtection(launch, true, false, address,
                    clear with { State = CageState.Armed, TripReason = reason }));
        Assert.Equal(ProtectionLevel.Tripped, ManagedProcessTracker.EvaluateProtection(null, false, true, null, clear, true).Level);
    }

    private sealed class Discovery(AppInstallation app) : IInstallationDiscovery
    {
        public Task<DiscoveryResult> ScanAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DiscoveryResult([app], false, false));
    }

    private sealed class Probe : IEgressProbe
    {
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct) =>
            Task.FromResult(new EgressIdentity("192.0.2.1", "JP", null, null, null, DateTimeOffset.UtcNow, "192.0.2.2"));
    }

    private sealed class Capture : IProcessLauncher
    {
        public LaunchRequest? Request;
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new LaunchResult(123, null, "", ""));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchRpcInjectsOnlySelectedListener(bool cli)
    {
        string target = Path.Combine(root.FullName, cli ? "codex.cmd" : "Fixture.exe");
        File.WriteAllText(target, "");
        var app = new AppInstallation(cli ? InstallationKind.CodexCli : InstallationKind.Custom, target, new(false, true));
        var store = new AtomicSettingsStore(root.FullName);
        var initial = await store.UpdateAsync(s => s with
        {
            Profiles = [Profile.Direct, new("a", "A", ProxyProtocol.Http, "localhost", 1111, "")],
            ClientChannels = [new(app.AppKey.ToUpperInvariant(), "Fixture", AiVendor.Codex, "a")]
        });
        await using var pool = new AppBridgePool(probe: new Probe());
        await pool.SyncSettingsAsync(initial.Settings, SwitchMode.Graceful);
        var capture = new Capture();
        var host = new HostBridge(pool.GlobalBridge, new Discovery(app), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool, launcher: capture);
        string rpc = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = cli ? "launch.startCli" : "launch.start",
            @params = new { mode = "BridgeProxy", target } });
        var response = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(rpc, default));
        Assert.False(response.TryGetProperty("error", out _), response.ToString());
        var lane = pool.GetOrCreateLane(app.AppKey);
        Assert.Equal("a", lane.Bridge.Status.ActiveProfileId);
        Assert.Null(pool.GlobalBridge.Status.Address);
        Assert.NotNull(capture.Request!.Bridge);
        Assert.Equal(lane.Bridge.Status.Address, capture.Request.Bridge.ToString());
        Assert.Equal(lane.Bridge.Status.Address, response.GetProperty("result").GetProperty("laneAddress").GetString());
        Assert.Equal("Unverified", response.GetProperty("result").GetProperty("protection").GetString());
    }

    [Fact]
    public async Task ChannelRpcLifecycleAndStrictScope()
    {
        var store = new AtomicSettingsStore(root.FullName);
        var initial = await store.UpdateAsync(s => s with
        {
            Profiles = [Profile.Direct, new("a", "A", ProxyProtocol.Http, "localhost", 1111, ""),
                new("b", "B", ProxyProtocol.Http, "localhost", 2222, "")], ActiveProfileId = "a"
        });
        await using var pool = new AppBridgePool(probe: new Probe());
        await pool.SyncSettingsAsync(initial.Settings, SwitchMode.Graceful);
        var app = new AppInstallation(InstallationKind.Custom, Path.Combine(root.FullName, "Test.exe"), new(false, true));
        var host = new HostBridge(pool.GlobalBridge, new Discovery(app), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool);
        async Task<JsonElement> Call(string method, object? args = null, bool invalid = false)
        {
            string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args ?? new { } });
            var reply = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(json, default));
            if (invalid)
            {
                Assert.Equal("YL1001", reply.GetProperty("error").GetProperty("data").GetString());
                return default;
            }
            Assert.False(reply.TryGetProperty("error", out _), reply.ToString());
            return reply.GetProperty("result");
        }
        Assert.Equal(app.AppKey, (await Call("channels.list"))[0].GetProperty("appKey").GetString());
        var key = new { appKey = app.AppKey };
        var saved = await Call("channels.save", new { appKey = app.AppKey, displayName = "Test", vendor = "Custom" });
        Assert.True(saved.GetProperty("status").GetProperty("isolated").GetBoolean());
        var lane = pool.GetOrCreateLane(app.AppKey);
        await lane.Bridge.StartAsync();
        long generation = pool.GlobalBridge.Status.Generation;
        await Call("channels.activate", new { appKey = app.AppKey, profileId = "b", switchMode = "ReconnectOld" });
        Assert.Equal("b", lane.Bridge.Status.ActiveProfileId);
        Assert.Equal(generation, pool.GlobalBridge.Status.Generation);
        await Call("channels.verifyNow", key);
        await Call("channels.pinCurrent", key);
        await Call("channels.reconnectOld", key);
        await Call("bridge.connections", key);
        Assert.False((await Call("bridge.closeConnection", new { id = 1, appKey = app.AppKey })).GetProperty("closed").GetBoolean());
        Assert.False((await Call("bridge.closeConnection", new { id = 1 })).GetProperty("closed").GetBoolean());
        await Call("bridge.closeConnection", new { id = 1, appKey = (string?)null }, true);
        await Call("bridge.closeConnection", new { id = 1, appKey = "missing" }, true);
        await Call("channels.panicTrip", new { appKey = (string?)null }, true);
        await Call("channels.panicTrip", new { appKey = "" }, true);
        await Call("channels.panicTrip", new { bogus = 1 }, true);
        await Call("channels.activate", new { appKey = app.AppKey, profileId = "missing", switchMode = "Graceful" }, true);
        Assert.False(pool.AnyTripped);
        await Call("channels.panicTrip", key);
        Assert.True(lane.Bridge.IsBreakerTripped);
        Assert.False(pool.GlobalBridge.IsBreakerTripped);
        await Call("channels.resetBreaker", key);
        Assert.False(lane.Bridge.IsBreakerTripped);
        await Call("profiles.delete", new { id = "b" });
        Assert.Null(Assert.Single(store.Current.ClientChannels).ProfileId);
        Assert.Equal("a", lane.Bridge.Status.ActiveProfileId);
        await Call("channels.delete", key);
        Assert.Empty(store.Current.ClientChannels);
        Assert.Null(lane.Bridge.Status.Address);
        Assert.Null(pool.FindLane(app.AppKey));
    }
}
