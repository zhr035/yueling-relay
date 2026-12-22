using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed partial class ChannelTests
{
    [Theory]
    [InlineData(InstallationKind.StandaloneExe, false)]
    [InlineData(InstallationKind.MsixStore, true)]
    [InlineData(InstallationKind.ClaudeCli, true)]
    [InlineData(InstallationKind.GeminiCli, false)]
    public async Task UnsupportedOrSharedLaunchDoesNotIssueLocalCredentials(InstallationKind kind, bool isolated)
    {
        string target = Path.Combine(root.FullName, kind switch
        {
            InstallationKind.ClaudeCli => "claude.cmd", InstallationKind.GeminiCli => "gemini.cmd", _ => "desktop.exe"
        });
        File.WriteAllText(target, "");
        var app = new AppInstallation(kind, target, new(false, true));
        var store = new AtomicSettingsStore(root.FullName);
        var settings = (await store.UpdateAsync(s => s with
        {
            ClientChannels = [new(app.AppKey, "fixture", app.Vendor, IsolateBridge: isolated)]
        })).Settings;
        await using var pool = new AppBridgePool(probe: new Probe());
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful);
        var bridge = isolated ? pool.GetOrCreateLane(app.AppKey).Bridge : pool.GlobalBridge;
        var capture = new Capture();
        var start = new LaunchOrchestrator(bridge, capture, isolated: isolated);
        var error = await Assert.ThrowsAsync<ProxyException>(() =>
            start.StartAsync(app, LaunchMode.BridgeProxy, settings, default, root.FullName, localProxyAuth: true));
        Assert.Equal(ErrorCode.YL3024, error.Code);
        Assert.Null(capture.Request);
        await start.StartAsync(app, LaunchMode.BridgeProxy, settings, default, root.FullName);
        Assert.Null(capture.Request!.LocalProxyGrant);
        Assert.False(bridge.Status.LocalProxyAuthActive);
        var info = ChildEnvironmentBuilder.Build(capture.Request.Executable, capture.Request.Mode, capture.Request.Bridge);
        Assert.Equal("http://" + bridge.Status.Address, info.Environment["HTTP_PROXY"]);
        var host = new HostBridge(pool.GlobalBridge, new Discovery(app), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool, launcher: capture);
        var reply = await host.DispatchAsync("""{"jsonrpc":"2.0","id":1,"method":"channels.list","params":{}}""", default);
        var channel = JsonSerializer.Deserialize<JsonElement>(reply).GetProperty("result")[0];
        Assert.False(channel.GetProperty("localProxyAuthActive").GetBoolean());
        Assert.False(channel.GetProperty("processIdentityConfirmed").GetBoolean());
    }

    [Fact]
    public async Task AuthenticatedEnvironmentStaysOutOfFilesAndPublicState()
    {
        var store = new AtomicSettingsStore(Path.Combine(root.FullName, "config"));
        await store.UpdateAsync(s => s);
        await using var bridge = new LoopbackProxyBridge(appKey: "fixture");
        using var grant = await bridge.StartAuthenticatedAsync();
        var endpoint = IPEndPoint.Parse(bridge.Status.Address!);
        Assert.Throws<ProxyException>(() => ChildEnvironmentBuilder.Build("node.exe", LaunchMode.CleanLaunch, endpoint, grant));
        var info = ChildEnvironmentBuilder.Build("node.exe", LaunchMode.BridgeDirect, endpoint, grant);
        var url = info.Environment["HTTP_PROXY"]!;
        var userInfo = new Uri(url).UserInfo;
        Assert.Equal(35, userInfo.Length);
        Assert.True(info.Environment["HTTPS_PROXY"] == url && info.Environment["ALL_PROXY"] == url);
        Assert.Empty(info.ArgumentList);
        Assert.Equal("", info.Arguments);
        Assert.False(Environment.GetEnvironmentVariable("HTTP_PROXY") == url);
        var logs = new RedactingLogStore(Path.Combine(root.FullName, "logs"));
        string basic = Convert.ToBase64String(Encoding.ASCII.GetBytes(userInfo));
        logs.Append("proxy " + url);
        logs.Append("Proxy-Authorization: Basic " + basic);
        Assert.Equal(2, logs.Recent().Length);
        new ConfigBackupService(store).ExportLocal(store.Current);
        var report = await new DiagnosticReportExporter(Path.Combine(root.FullName, "reports"), logs)
            .ExportAsync(store.Current, bridge.Status, new([], false, false), null, new([], []), bridge.GetConnectionsSnapshot());
        var request = new LaunchRequest("node.exe", LaunchMode.BridgeDirect, endpoint, TimeSpan.FromSeconds(5))
            { LocalProxyGrant = grant };
        var state = report.Markdown + request + JsonSerializer.Serialize(request with { Bridge = null }) + JsonSerializer.Serialize(bridge.Status);
        foreach (var file in Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories))
            state += File.ReadAllText(file);
        Assert.False(state.Contains(userInfo[3..]) || state.Contains(basic));
    }

    [Fact]
    public async Task ExplicitGeminiRpcChecksRuntimeAndRotatesOnlyOnSupportedLaunch()
    {
        var shim = Path.Combine(root.FullName, "gemini.cmd");
        File.WriteAllText(shim, "");
        var package = root.CreateSubdirectory(@"node_modules\@google\gemini-cli");
        var script = Path.Combine(package.CreateSubdirectory("bundle").FullName, "gemini.js");
        File.WriteAllText(script, "");
        string manifest = Path.Combine(package.FullName, "package.json");
        File.WriteAllText(manifest, """{"name":"@google/gemini-cli","version":"0.0.0"}""");
        var app = new AppInstallation(InstallationKind.GeminiCli, shim, new(false, true), Vendor: AiVendor.Gemini);
        var store = new AtomicSettingsStore(root.FullName);
        var settings = (await store.UpdateAsync(s => s with
        {
            ClientChannels = [new(app.AppKey, "fixture", app.Vendor)]
        })).Settings;
        await using var pool = new AppBridgePool(probe: new Probe());
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful);
        var capture = new Capture();
        var host = new HostBridge(pool.GlobalBridge, new Discovery(app), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool, launcher: capture);
        string rpc = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "launch.startCli",
            @params = new { target = shim, mode = "BridgeProxy", localProxyAuth = true, workingDirectory = root.FullName } });
        Assert.Contains("YL3024", await host.DispatchAsync(rpc, default));
        Assert.Null(capture.Request);
        File.WriteAllText(manifest, """{"name":"@google/gemini-cli","version":"0.72.0"}""");
        var node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        if (!File.Exists(node) || FileVersionInfo.GetVersionInfo(node).ProductVersion != "24.19.0")
        {
            Assert.Contains("YL3024", await host.DispatchAsync(rpc, default));
            Assert.Null(capture.Request);
            return;
        }
        async Task<string> Launch()
        {
            var reply = await host.DispatchAsync(rpc, default);
            var request = capture.Request!;
            Assert.Equal(node, request.Executable);
            Assert.Equal(script, request.CliPath);
            Assert.NotNull(request.LocalProxyGrant);
            var info = ChildEnvironmentBuilder.Build(node, request.Mode, request.Bridge, request.LocalProxyGrant);
            var userInfo = new Uri(info.Environment["HTTP_PROXY"]!).UserInfo;
            var list = await host.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"channels.list","params":{}}""", default);
            var channel = JsonSerializer.Deserialize<JsonElement>(list).GetProperty("result")[0];
            Assert.True(channel.GetProperty("localProxyAuthActive").GetBoolean());
            Assert.False(channel.GetProperty("processIdentityConfirmed").GetBoolean());
            bool leaked = (list + reply).Contains(userInfo[3..]);
            Assert.False(leaked);
            return userInfo;
        }
        Assert.False(await Launch() == await Launch());
        Assert.False(pool.GlobalBridge.Status.LocalProxyAuthActive);
    }
}
