using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

[Collection("Process probes")]
public sealed class PhaseOneTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    private string SettingsFile => Path.Combine(temp.FullName, "settings.json");
    private AtomicSettingsStore Store => new(temp.FullName);
    private static Profile Node => new("local", "Local", ProxyProtocol.Http, "127.0.0.1", 7890, "");
    public void Dispose() => temp.Delete(true);

    [Fact]
    public async Task AtomicSaveReloadBackupAndQuarantine()
    {
        var store = Store;
        await store.UpdateAsync(s => s with { Profiles = [Profile.Direct, Node] });
        string original = File.ReadAllText(SettingsFile);
        await store.UpdateAsync(s => s with { ActiveProfileId = "local" });
        Assert.Equal(original, File.ReadAllText(SettingsFile + ".bak"));
        Assert.Equal("local", (await Store.GetAsync()).Settings.ActiveProfileId);
        File.WriteAllText(SettingsFile, "{bad");
        var recovered = await Store.GetAsync();
        Assert.True(recovered.Warning!.RestoredBackup);
        Assert.Equal("{bad", File.ReadAllText(recovered.Warning.QuarantinePath));
        Assert.Equal("direct", recovered.Settings.ActiveProfileId);
        Assert.Equal(Node, (await Store.GetAsync()).Settings.Profiles[1]);
        Assert.Empty(temp.GetFiles("*.tmp"));
    }

    [Fact]
    public async Task MissingBackupLeavesCorruptFileQuarantined()
    {
        File.WriteAllText(SettingsFile, "{}");
        var result = await Store.GetAsync();
        Assert.Equal("YL4001", result.Warning?.Code);
        Assert.False(File.Exists(SettingsFile));
        Assert.True(File.Exists(result.Warning!.QuarantinePath));
    }

    [Fact]
    public async Task ConcurrentUpdatesAreSerialized()
    {
        var store = Store;
        await Task.WhenAll(Enumerable.Range(1, 10).Select(i => store.UpdateAsync(s =>
            s with { Profiles = [.. s.Profiles, Node with { Id = i.ToString() }] })));
        Assert.Equal(11, (await Store.GetAsync()).Settings.Profiles.Length);
    }

    [Theory]
    [InlineData("bad@host", 1)]
    [InlineData("localhost", 0)]
    [InlineData("http://user:secret@host", 7890)]
    public async Task InvalidEndpointCannotReplaceSettings(string host, int port)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Store.UpdateAsync(s => s with
            { Profiles = [Profile.Direct, Node with { Host = host, Port = port }] }));
        Assert.False(File.Exists(SettingsFile));
    }

    [Fact]
    public async Task LegacyPreviewIsReadOnlyAndStripsCredentials()
    {
        string file = Path.Combine(temp.CreateSubdirectory("CodexProxySwitcher").FullName, "settings.json");
        const string raw = """{"ProxyUrl":"socks5://demo:secret@localhost:7891","ProxyHost":"localhost","ProxyPort":7890,"CodexExePath":"C:\\path\\to\\测试 目录\\LaunchCodex.exe"}""";
        File.WriteAllText(file, raw);
        var preview = await new LegacyUpstreamImporter(temp.FullName).PreviewAsync(default);
        Assert.True(preview[0].Conflict);
        Assert.False(preview[1].Exists);
        Assert.Equal(ProxyProtocol.Socks5, preview[0].Profile!.Protocol);
        Assert.Equal(7891, preview[0].Profile!.Port);
        var imported = LegacyUpstreamImporter.Import(RelaySettings.Default, preview[0]);
        Assert.Equal(@"C:\path\to\测试 目录\LaunchCodex.exe", Assert.Single(imported.CustomInstallations));
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(preview));
        Assert.Equal(raw, File.ReadAllText(file));
    }

    [Fact]
    public async Task LauncherSplitFieldsAndInvalidFile()
    {
        File.WriteAllText(Path.Combine(temp.CreateSubdirectory("CodexLauncher").FullName, "settings.json"),
            """{"proxyHost":"127.0.0.1","proxyPort":"9000"}""");
        File.WriteAllText(Path.Combine(temp.CreateSubdirectory("CodexProxySwitcher").FullName, "settings.json"), "[]");
        var preview = await new LegacyUpstreamImporter(temp.FullName).PreviewAsync(default);
        Assert.Equal("YL4101", preview[0].Warning);
        Assert.Equal(9000, preview[1].Profile?.Port);
    }

    [Fact]
    public async Task LoopbackScanReturnsOpenPortAndRespectsDeadline()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var scanner = new LocalProxyScanner();
        var match = Assert.Single(await scanner.ScanAsync([Node with { Port = port }], default, [port]));
        Assert.True(match.AlreadyImported);
        Assert.InRange(match.LatencyMs, 0, 350);
        Assert.Empty(await scanner.ScanAsync([], default, [port], 0));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync([], cancel.Token, [port]));
    }

    [Fact]
    public void OnlySystemLoopbackEndpointsAreIncluded()
    {
        var items = LocalProxyScanner.SystemEndpoints("http=localhost:8000;https=example.org:443;socks=[::1]:1080");
        Assert.Equal([("127.0.0.1", 8000), ("::1", 1080)], items);
    }

    [Fact]
    public void ReSignedPackagesSortedAndDeduplicated()
    {
        Assert.True(MsixCodexInstallationProvider.IsTarget("OpenAI.Codex", false, false));
        Assert.False(MsixCodexInstallationProvider.IsTarget("OpenAI.Codex", true, false));
        Assert.False(MsixCodexInstallationProvider.IsTarget("Another.Codex", false, false));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            <Package><Application Id="App" Executable="secret.exe" AppListEntry="none"/>
            <Application Id="Public" Executable="visible.exe"/></Package>
            """));
        var old = MsixCodexInstallationProvider.Parse(stream, "OpenAI.Codex_other", "1.9", temp.FullName, InstallationKind.MsixOffline);
        Assert.Equal("visible.exe", old.Executable);
        var latest = old with { Version = "1.10" };
        Assert.Equal(latest, Assert.Single(MsixCodexInstallationProvider.Latest([old, latest])));
    }

    private sealed class Probe : IProcessLauncher
    {
        public LaunchResult? Result { get; private set; }
        public async Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken token) =>
            Result = await new ChildProcessLauncher().LaunchAsync(request with { CaptureUntilExit = true }, token);
    }

    [Theory]
    [InlineData(LaunchMode.CleanLaunch)]
    [InlineData(LaunchMode.BridgeDirect)]
    [InlineData(LaunchMode.BridgeProxy)]
    [InlineData(LaunchMode.FollowDefault)]
    public async Task CustomLaunchDoesNotMutateRegistry(LaunchMode mode)
    {
        var dir = temp.CreateSubdirectory("月玲 CLI " + new string('a', 190));
        var bin = new DirectoryInfo(AppContext.BaseDirectory);
        var folder = Path.GetFullPath(Path.Combine(bin.FullName, "../../../../../tools/YueLingRelay.EnvProbe/bin",
            bin.Parent!.Name, "net10.0"));
        foreach (var file in new DirectoryInfo(folder).GetFiles()) file.CopyTo(Path.Combine(dir.FullName, file.Name));
        var path = Path.Combine(dir.FullName, "Custom 月玲 Launcher.exe");
        File.Move(Path.Combine(dir.FullName, "YueLingRelay.EnvProbe.exe"), path);
        var inspector = new WindowsEnvironmentInspector(new MemoryEnvironment());
        var before = await inspector.InspectAsync();
        await using var bridge = new LoopbackProxyBridge();
        var probe = new Probe();
        var run = await new LaunchOrchestrator(bridge, probe).StartAsync(new(InstallationKind.Custom, path, new(false,true)),
            mode, RelaySettings.Default, default);
        Assert.False(run.AlreadyRunning);
        var after = await inspector.InspectAsync();
        Assert.Equal(before.Process, after.Process);
        Assert.Equal(before.User, after.User);
        Assert.Equal(0, after.HkcuWrites);
        using var data = JsonDocument.Parse(probe.Result!.Stdout);
        if (mode != LaunchMode.FollowDefault)
            Assert.Equal(mode == LaunchMode.CleanLaunch ? null : "http://" + bridge.Status.Address,
                data.RootElement.GetProperty("HTTPS_PROXY").GetString());
    }

    [Fact]
    public async Task NoImplicitFallbackForProxy()
    {
        await using var bridge = new LoopbackProxyBridge();
        var orchestrator = new LaunchOrchestrator(bridge, new Probe());
        await Assert.ThrowsAsync<FileNotFoundException>(() => orchestrator.StartAsync(
            new(InstallationKind.Custom, "missing", new(false, true)), LaunchMode.BridgeProxy,
            RelaySettings.Default with { ActiveProfileId = "local", Profiles = [Profile.Direct, Node] }, default));
        Assert.Null(bridge.Status.Address);
    }

    private sealed class Capture : IProcessLauncher
    {
        public LaunchRequest? Request { get; private set; }
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken token)
        {
            Request = request;
            return Task.FromResult(new LaunchResult(1, null, "", ""));
        }
    }

    [Fact]
    public async Task CliTargetsPowerShellWithChosenDirectoryAndBridge()
    {
        await using var bridge = new LoopbackProxyBridge();
        var capture = new Capture();
        var cmd = Path.Combine(temp.FullName, "codex.cmd");
        File.WriteAllText(cmd, "");
        var app = new AppInstallation(InstallationKind.CodexCli, cmd, new(false, false));
        await new LaunchOrchestrator(bridge, capture).StartAsync(app, LaunchMode.BridgeDirect, RelaySettings.Default,
            default, temp.FullName);
        var request = Assert.IsType<LaunchRequest>(capture.Request);
        Assert.Equal(temp.FullName, request.WorkingDirectory);
        Assert.Equal("powershell.exe", Path.GetFileName(request.Executable));
        Assert.Equal(cmd, request.CliPath);
        Assert.Equal(bridge.Status.Address, request.Bridge!.ToString());
    }

    [Fact]
    public async Task ExistingTargetReturnsWithoutStartingBridgeOrProcess()
    {
        await using var bridge = new LoopbackProxyBridge();
        var capture = new Capture();
        var app = new AppInstallation(InstallationKind.Custom, Environment.ProcessPath!, new(false, true));
        var outcome = await new LaunchOrchestrator(bridge, capture).StartAsync(app, LaunchMode.BridgeDirect,
            RelaySettings.Default, default);
        Assert.True(outcome.AlreadyRunning);
        Assert.Null(capture.Request);
        Assert.Null(bridge.Status.Address);
    }

    [Fact]
    public void IconContainsSixPngImages()
    {
        var icon = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "yueling.ico"));
        Assert.Equal(6, BitConverter.ToUInt16(icon, 4));
        int[] sizes = [16, 24, 32, 48, 64, 256];
        for (int i = 0; i < sizes.Length; i++)
        {
            var offset = BitConverter.ToInt32(icon, 6 + 16 * i + 12);
            Assert.Equal("89504E470D0A1A0A", Convert.ToHexString(icon, offset, 8));
            Assert.Equal(sizes[i], System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(icon.AsSpan(offset + 16)));
            Assert.Equal(sizes[i], System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(icon.AsSpan(offset + 20)));
        }
    }

    [Fact]
    public async Task LegacyRpcImportsOnlyPreviewedValues()
    {
        var file = Path.Combine(temp.CreateSubdirectory("CodexLauncher").FullName, "settings.json");
        File.WriteAllText(file, """{"ProxyUrl":"https://localhost:4000"}""");
        await using var bridge = new LoopbackProxyBridge();
        var host = Host(bridge);
        var preview = await host.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"legacy.preview"}""", default);
        Assert.Contains("4000", preview);
        File.WriteAllText(file, """{"ProxyUrl":"https://localhost:5000"}""");
        var request = JsonSerializer.Serialize(new { jsonrpc="2.0", id=2, method="legacy.import", @params=new {source=file} });
        var response = await host.DispatchAsync(request, default);
        Assert.Contains("4000", response);
        Assert.DoesNotContain("5000", response);
        Assert.Contains("5000", File.ReadAllText(file));
    }

    private HostBridge Host(IProxyBridge bridge) => new(bridge, new InstallationDiscovery(),
        new WindowsEnvironmentInspector(new MemoryEnvironment()), Store, legacy: new LegacyUpstreamImporter(temp.FullName));

    [Fact]
    public async Task RpcSizeIsMeasuredInUtf8Bytes()
    {
        await using var bridge = new LoopbackProxyBridge();
        var host = Host(bridge);
        const string request = """{"jsonrpc":"2.0","id":1,"method":"bridge.status","params":{}}""";
        var full = request.PadRight(262144);
        Assert.Contains("result", await host.DispatchAsync(full, default));
        Assert.Contains("YL1001", await host.DispatchAsync(full + " ", default));
        Assert.Contains("YL1001", await host.DispatchAsync(request.Replace("bridge.status", new string('月', 90000)), default));
    }

    [Theory]
    [InlineData("profiles.list", """{"bad":1}""")]
    [InlineData("profiles.delete", """{"id":"direct"}""")]
    [InlineData("profiles.activate", """{"id":"direct","id":"direct"}""")]
    [InlineData("launch.startCli", """{"mode":"CleanLaunch","args":"extra"}""")]
    [InlineData("launch.start", """{"mode":2}""")]
    [InlineData("discovery.addCustom", """{"path":"C:\\path\\to\\not-picked.exe"}""")]
    [InlineData("legacy.import", """{"source":"not-previewed"}""")]
    [InlineData("settings.update", """{"theme":"Dark"}""")]
    public async Task RejectInvalidRpc(string method, string args)
    {
        await using var bridge = new LoopbackProxyBridge();
        var request = $$$"""{"jsonrpc":"2.0","id":1,"method":"{{{method}}}","params":{{{args}}}}""";
        Assert.Contains("YL1001", await Host(bridge).DispatchAsync(request, default));
    }

    [Fact]
    public async Task RpcProfileLifecycle()
    {
        await using var bridge = new LoopbackProxyBridge();
        var host = Host(bridge);
        async Task<JsonElement> Call(string method, object args)
        {
            var request = JsonSerializer.Serialize(new { jsonrpc="2.0", id=1, method, @params=args });
            var response = await host.DispatchAsync(request, default);
            Assert.DoesNotContain("error", response);
            return JsonSerializer.Deserialize<JsonElement>(response).GetProperty("result");
        }
        await Call("profiles.save", new { id="one", name="demo", protocol="Http",host="localhost",port=7890,notes="" });
        Assert.Equal(2, (await Call("profiles.list", new {})).GetArrayLength());
        await Call("profiles.activate", new {id="one"});
        Assert.Equal("one", (await Call("settings.get", new {})).GetProperty("settings").GetProperty("activeProfileId").GetString());
        await Call("profiles.delete", new {id="one"});
        Assert.Equal("direct", (await Store.GetAsync()).Settings.ActiveProfileId);
    }
}
