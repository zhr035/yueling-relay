using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

[Collection("Process probes")]
public sealed class CredentialTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    private const string Canary = "YL_SECRET_CANARY_9x7k!";
    public void Dispose() => temp.Delete(true);

    [Fact]
    public async Task ConcurrentDpapiUpdatesSurviveReload()
    {
        var store = new DpapiCredentialStore(temp.FullName);
        var other = new DpapiCredentialStore(temp.FullName);
        await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            (i % 2 == 0 ? store : other).SaveAsync(i.ToString(), new("user", Canary))));
        for (int i = 0; i < 10; i++) Assert.True(await other.HasAsync(i.ToString()));
        await other.DeleteAsync("1");
        Assert.False(await store.HasAsync("1"));
        Assert.Single(temp.GetFiles());
        Assert.DoesNotContain(Canary, Encoding.UTF8.GetString(File.ReadAllBytes(temp.GetFiles()[0].FullName)));
    }

    [Fact]
    public async Task PhaseOneSettingsRemainReadable()
    {
        await File.WriteAllTextAsync(Path.Combine(temp.FullName, "settings.json"), """
            {"schemaVersion":1,"uiPreferences":{"theme":"Dark","language":"zh-CN","personaMode":"Guardian","minimizeToTrayOnClose":true},
             "activeProfileId":"n","profiles":[{"id":"direct","name":"Direct","protocol":"Direct","host":"","port":0,"notes":""},
             {"id":"n","name":"demo","protocol":"Socks5","host":"localhost","port":7890,"notes":""}],"customInstallations":[]}
            """);
        var result = await new AtomicSettingsStore(temp.FullName).GetAsync();
        Assert.Null(result.Warning);
        var node = result.Settings.Profiles[1];
        Assert.Equal(ProxyAuthType.None, node.AuthType);
        Assert.Equal(DnsMode.Remote, node.DnsMode);
        Assert.False(node.HasCredential);
    }

    private sealed class Probe : IProcessLauncher
    {
        public LaunchResult? Result { get; private set; }
        public async Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken ct)
        {
            var info = ChildEnvironmentBuilder.Build(request.Executable, request.Mode, request.Bridge);
            Assert.DoesNotContain(info.Environment.Values, v => v?.Contains(Canary) == true);
            Assert.DoesNotContain(Canary, info.Arguments);
            return Result = await new ChildProcessLauncher().LaunchAsync(request with { CaptureUntilExit = true }, ct);
        }
    }

    [Fact]
    public async Task CanaryThroughRpcHandshakeAndChildEnvironment()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var store = new AtomicSettingsStore(temp.FullName);
        var secrets = new DpapiCredentialStore(Path.Combine(temp.FullName, "secrets"));
        await using var bridge = new LoopbackProxyBridge(connector: new CompositeUpstreamConnector(secrets));
        var host = new HostBridge(bridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()), store, credentials: secrets);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes("demo:" + Canary));
        void Clean(string text)
        {
            Assert.DoesNotContain(Canary, text);
            Assert.DoesNotContain(auth, text);
        }

        async Task<JsonElement> Call(string method, object? args = null)
        {
            var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args ?? new { } });
            var response = await host.DispatchAsync(json, ct);
            Clean(response);
            Assert.DoesNotContain("\"password\"", response, StringComparison.OrdinalIgnoreCase);
            return JsonSerializer.Deserialize<JsonElement>(response).GetProperty("result");
        }

        var id = new { id = "node" };
        Task<JsonElement> Save(string? user, string? pass, bool clear = false) =>
            Call("profiles.save", new { id = "node", name = "Demo", protocol = "Http", host = "127.0.0.1",
                port, notes = "", authType = "Basic", dnsMode = "Remote", username = user, password = pass, clearCredential = clear });
        using var log = new StringWriter();
        using var trace = new TextWriterTraceListener(log);
        Trace.Listeners.Add(trace);
        try
        {
            await Save("demo", Canary);
            await Call("profiles.list");
            await Call("profiles.activate", id);
            await Call("bridge.toggle", new { enabled = true });
            await Call("system.getBootstrap");
            var generation = bridge.Status.Generation;
            await Save("", "");
            Assert.True(bridge.Status.Generation > generation);
            Assert.True(await secrets.HasAsync(id.id, ct));
            var handshake = Call("profiles.testHandshake", id);
            using var peer = await listener.AcceptTcpClientAsync(ct);
            using var reader = new StreamReader(peer.GetStream());
            bool authorized = false;
            while (await reader.ReadLineAsync(ct) is { Length: > 0 } line)
                authorized |= line == "Proxy-Authorization: Basic " + auth;
            Assert.True(authorized);
            await peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), ct);
            Assert.True((await handshake).GetProperty("success").GetBoolean());

            var bin = new DirectoryInfo(AppContext.BaseDirectory);
            var sourceDir = Path.GetFullPath(Path.Combine(bin.FullName, "../../../../../tools/YueLingRelay.EnvProbe/bin",
                bin.Parent!.Name, "net10.0"));
            var probeDir = temp.CreateSubdirectory("probe");
            foreach (var file in Directory.GetFiles(sourceDir, "YueLingRelay.EnvProbe.*"))
                File.Copy(file, Path.Combine(probeDir.FullName, Path.GetFileName(file)));
            var exe = Path.Combine(probeDir.FullName, "YueLingRelay.EnvProbe.exe");
            var probe = new Probe();
            var launch = new LaunchOrchestrator(bridge, probe, secrets);
            var app = new AppInstallation(InstallationKind.Custom, exe, new(false, true));
            await launch.StartAsync(app, LaunchMode.BridgeProxy, store.Current, ct);
            Clean(probe.Result!.Stdout + probe.Result.Stderr);
            Assert.Contains("http://" + bridge.Status.Address, probe.Result.Stdout);
            await Save(null, null, true);
            Assert.False(await secrets.HasAsync(id.id, ct));
            var failure = await Assert.ThrowsAsync<ProxyException>(() =>
                launch.StartAsync(app, LaunchMode.BridgeProxy, store.Current, ct));
            Assert.Equal(ErrorCode.YL3013, failure.Code);
            Clean(failure.ToString());
            using var client = new TcpClient();
            await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), ct);
            await client.GetStream().WriteAsync("CONNECT example.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), ct);
            Assert.StartsWith("HTTP/1.1 502", await new StreamReader(client.GetStream()).ReadLineAsync(ct));
            await Call("bridge.connections");
            await Save("demo", Canary);
            await Call("profiles.delete", id);
            Assert.False(await secrets.HasAsync(id.id, ct));
            Assert.Equal("direct", bridge.Status.ActiveProfileId);
            foreach (var file in temp.GetFiles("*", SearchOption.AllDirectories))
                Clean(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file.FullName, ct)));
            trace.Flush();
            Clean(log.ToString());
            Assert.Contains("YL3013", log.ToString());
        }
        finally { Trace.Listeners.Remove(trace); }
    }
}
