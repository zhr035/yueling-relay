using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed partial class UpdateInstallerTests : IDisposable
{
    private const string Setup = "YueLingRelay-v2.3.0-win-x64-Setup.exe";
    private const string Zip = "YueLingRelay-v2.3.0-win-x64-portable.zip";
    private const string Base = "https://github.com/zhr035/yueling-relay/releases/download/v2.3.0/";
    private static readonly byte[] Payload = "inert test bytes"u8.ToArray();
    private static string Digest => Convert.ToHexStringLower(SHA256.HashData(Payload));
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string Updates => Path.Combine(root.FullName, "updates");
    private readonly Handler handler = new();

    public void Dispose()
    {
        handler.Proof.Dispose();
        handler.Dispose();
        foreach (var entry in root.EnumerateDirectories())
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) entry.Delete(false);
        root.Delete(true);
    }

    private sealed class Handler : HttpMessageHandler
    {
        public readonly TestAttestation Proof = new();
        public string Fault = "";
        public string? DuplicateAsset;
        public Func<CancellationToken, Task>? OnMetadata;
        public byte[] Package = Payload;
        public string Manifest = $"{Digest}  {Setup}\r\n{Digest} *{Zip}\n";
        public string? Redirect;
        public string SetupUrl = Base + Setup;
        public bool WantZip, ForceMirror, Hang, Oversized, Partial;
        public bool Keyed, FailFirstCheck, PortableOnly;
        private sealed class PartialStream(TaskCompletionSource waiting) : MemoryStream(Payload)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                if (Position == 0) return await base.ReadAsync(buffer[..4], ct);
                waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            }
        }
        public readonly List<string> Requests = [];
        public readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.ipapi.is") Keyed = uri.Query == "?key=private-canary";
            HttpResponseMessage Body(string data) => new(HttpStatusCode.OK) { Content = new StringContent(data) };
            if (uri.Host == "api.ipapi.is")
                return Body("""{"ip":"198.51.100.4","location":{"country_code":"US"},"is_vpn":true}""");
            if (uri.Host.EndsWith(".ai") || uri.Host == "chatgpt.com") return Body("ip=198.51.100.4\nloc=US");
            if (uri.Host is not ("api.github.com" or "github.com" or "ghfast.top" or "mirror.example" or
                "gh-proxy.com" or "objects.githubusercontent.com" or "release-assets.githubusercontent.com"))
                return new(HttpStatusCode.Unauthorized);
            Requests.Add(uri.AbsoluteUri);
            if (uri.AbsolutePath.StartsWith("/repos/zhr035/yueling-relay/attestations/sha256:", StringComparison.Ordinal))
            {
                if (Fault == "oversize") return Body(new string('x', 1024 * 1024 + 1));
                if (Fault == "malformed") return Body("{");
                if (Fault == "fallback" && Requests.Count == 3) throw new HttpRequestException("Bridge offline");
                if (Fault == "404") return new(HttpStatusCode.NotFound);
                if (Fault == "redirect") return new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://mirror.example/") } };
                return Body(Proof.Response(PortableOnly || WantZip ? Zip : Setup,
                    Digest, Manifest, Fault));
            }
            if (uri.Host == "api.github.com" && FailFirstCheck && Requests.Count == 1)
                throw new HttpRequestException("Unavailable bridge");
            if (uri.Host == "api.github.com")
            {
                if (OnMetadata != null) await OnMetadata(ct);
                var assets = new[]
                {
                    new { name = PortableOnly ? "other" : Setup, browser_download_url = SetupUrl, size = Payload.Length },
                    new { name = Zip, browser_download_url = Base + Zip, size = Payload.Length },
                    new { name = "SHA256SUMS.txt", browser_download_url = Base + "SHA256SUMS.txt", size = Manifest.Length }
                }.ToList();
                if (DuplicateAsset != null) assets.Add(assets.Single(a => a.name == DuplicateAsset));
                return Body(JsonSerializer.Serialize(new { tag_name = "v2.3.0", assets }));
            }
            if (uri.AbsoluteUri == Base + "SHA256SUMS.txt") return Body(Manifest);
            if (uri.Host == "github.com" && ForceMirror) throw new HttpRequestException("offline");
            if (uri.Host == "github.com" && Redirect != null)
                return new(HttpStatusCode.Found) { Headers = { Location = new Uri(Redirect) } };
            if (Partial) return new(HttpStatusCode.OK) { Content = new StreamContent(new PartialStream(Waiting)) };
            if (Hang)
            {
                Waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            if (Fault is "truncated" or "interrupted" or "earlyEof")
                return new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream(Fault)) };
            var binary = new ByteArrayContent(Package);
            if (Oversized) binary.Headers.ContentLength = 200L * 1024 * 1024 + 1;
            return new(HttpStatusCode.OK) { Content = binary };
        }
    }

    private UpdateInstallerService Service(Action<ProcessStartInfo>? launch = null, Action? exit = null) =>
        new(new(handler)
        {
            Verifier = new(handler.Proof.Root.RawData, handler.Proof.Intermediate.RawData, handler.Proof.PublicKey)
        }, root.FullName, launch ?? (_ => throw new InvalidOperationException("Unexpected launch")), exit);

    [Fact]
    public async Task MetadataFallsBackToOfficialWithoutMirror()
    {
        handler.FailFirstCheck = true;
        await using var service = Service();
        var check = await service.CheckAsync(new(), new(IPAddress.Loopback, 33333), default);
        Assert.Equal("DirectGitHub", check.RouteUsed);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(Base + Setup, check.InstallerDownloadUrl);
        Assert.Equal(Payload.Length, check.InstallerSizeBytes);
        Assert.Equal(Base + Zip, check.PortableDownloadUrl);
        Assert.Equal(Base + "SHA256SUMS.txt", check.ChecksumsDownloadUrl);
    }

    [Theory]
    [InlineData("handshake")]
    [InlineData("tunnel")]
    [InlineData("cancel")]
    [InlineData("failure")]
    public async Task TemporaryUpdateSharesProcessBudgetAndReleasesIt(string scenario)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;
        using var upstream = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        upstream.Start();
        var store = new AtomicSettingsStore(Path.Combine(root.FullName, "config"));
        await store.UpdateAsync(s => s with
        {
            ActiveProfileId = "A",
            Rules = [new("r", "Local", true, 0, YueLingRelay.Core.MatchType.Default, "", RuleAction.Direct)],
            Profiles = [Profile.Direct, new("A", "A", ProxyProtocol.Http, "127.0.0.1",
                ((IPEndPoint)upstream.LocalEndpoint).Port, "")]
        }, ct);
        await using var pool = new AppBridgePool(new ConnectionLimits(1, 1, 1, 1));
        var global = pool.GlobalBridge;
        var host = new HostBridge(global, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool);
        await global.StartAsync(ct);
        using var regular = new TcpClient();
        using var update = new TcpClient();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var request = System.Text.Encoding.ASCII.GetBytes($"CONNECT {upstream.LocalEndpoint} HTTP/1.1\r\n\r\n");
        bool full = scenario is "handshake" or "tunnel";
        if (full)
        {
            await regular.ConnectAsync(IPEndPoint.Parse(global.Status.Address!), ct);
            if (scenario == "tunnel")
                await regular.GetStream().WriteAsync(request, ct);
            while (global.Capacity.Usage != (scenario == "tunnel" ? (0, 1, 0, 1) : (1, 0, 1, 0))) await Task.Delay(5, ct);
        }
        IProxyBridge? owned = null;
        await using var service = new UpdateInstallerService(new(handler), root.FullName,
            temporaryBridge: async token => owned = await host.TemporaryBridgeAsync(token));
        handler.OnMetadata = async token =>
        {
            await update.ConnectAsync(IPEndPoint.Parse(owned!.Status.Address!), token);
            if (full)
            {
                await update.GetStream().WriteAsync(request, token);
                using var reader = new StreamReader(update.GetStream());
                Assert.Equal("HTTP/1.1 503 Service Unavailable", await reader.ReadLineAsync(token));
                Assert.Equal("X-YueLing-Error: YL3022", await reader.ReadLineAsync(token));
                return;
            }
            if (scenario == "failure")
            {
                await update.GetStream().WriteAsync(request, token);
                using var reader = new StreamReader(update.GetStream(), leaveOpen: true);
                Assert.Equal("HTTP/1.1 200 Connection Established", await reader.ReadLineAsync(token));
                Assert.Equal((0, 0, 0, 1), global.Capacity.Usage);
            }
            else
            {
                var local = Assert.IsType<LoopbackProxyBridge>(owned);
                while (local.Capacity.Usage.Handshakes == 0) await Task.Delay(5, token);
                Assert.Equal((0, 0, 1, 0), global.Capacity.Usage);
            }
            if (scenario == "cancel") stop.Cancel();
            token.ThrowIfCancellationRequested();
            handler.SetupUrl = Base + "invalid";
        };
        var check = service.CheckAsync(new(), null, stop.Token);
        if (scenario == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
        else if (full) Assert.Null((await check).Error);
        else Assert.Equal("YL4104", (await check).Error);
        Assert.Null(owned!.Status.Address);
        await global.StopAsync(ct);
        Assert.Equal((0, 0, 0, 0), global.Capacity.Usage);
    }

    [Theory]
    [InlineData(Setup)]
    [InlineData(Zip)]
    [InlineData("SHA256SUMS.txt")]
    public async Task DuplicateReleaseAssetsAreRejected(string name)
    {
        handler.DuplicateAsset = name;
        await using var service = Service();
        var result = await service.CheckAsync(new(UpdateRouteMode.DirectGitHub), null, default);
        Assert.Equal("YL4104", result.Error);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public async Task ProxyThenDirectThenMirrorWithOfficialChecksumAndPinnedLaunch()
    {
        handler.ForceMirror = true;
        ProcessStartInfo? start = null;
        bool exited = false;
        await using var service = Service(info => start = info, () => exited = true);
        var result = await service.DownloadAsync(new(), new(IPAddress.Loopback, 33333));
        Assert.Equal(UpdateDownloadStage.ReadyToInstall, result.Stage);
        Assert.Equal(Digest, result.VerifiedSha256);
        Assert.Equal("ProxyBridge", result.ChecksumSource);
        Assert.Equal("ProxyBridge", result.ProvenanceSource);
        Assert.True(result.ProvenanceVerified);
        Assert.Equal("Mirror:ghfast.top", result.RouteUsed);
        Assert.Equal([Base + Setup, Base + Setup, "https://ghfast.top/" + Base + Setup], handler.Requests.TakeLast(3));
        Assert.Equal(100, result.ProgressPercent);
        Assert.Equal(Payload.Length, result.DownloadedBytes);
        Assert.True(result.BytesPerSecond > 0);
        var applied = await service.ApplyUpdateAsync(true);
        Assert.True(applied.Launched);
        Assert.True(exited);
        Assert.Equal(Path.Combine(Updates, Setup), applied.Path);
        Assert.NotNull(start);
        Assert.False(start.UseShellExecute);
        Assert.Equal(applied.Path, start.FileName);
        Assert.Equal(["/SILENT", "/CLOSEAPPLICATIONS", "/RESTARTAPPLICATIONS"], start.ArgumentList);
    }

    [Theory]
    [InlineData("tampered")]
    [InlineData("missing")]
    [InlineData("uppercase")]
    [InlineData("duplicate")]
    [InlineData("largeManifest")]
    [InlineData("largeFile")]
    [InlineData("injectedAsset")]
    public async Task InvalidDownloadsNeverBecomeExecutable(string failure)
    {
        handler.Manifest = failure switch
        {
            "tampered" => new string('0', 64) + "  " + Setup,
            "missing" => Digest + "  " + Zip,
            "uppercase" => Digest.ToUpperInvariant() + "  " + Setup,
            "duplicate" => handler.Manifest + handler.Manifest,
            "largeManifest" => handler.Manifest + new string(' ', 65536),
            _ => handler.Manifest
        };
        handler.Oversized = failure == "largeFile";
        if (failure == "injectedAsset") handler.SetupUrl = "https://github.com/other/repo/" + Setup;
        await using var service = Service();
        var result = await service.DownloadAsync(new());
        Assert.Equal(UpdateDownloadStage.Failed, result.Stage);
        Assert.Equal(ErrorCode.YL4104, result.ErrorCode);
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync());
    }

    [Theory]
    [InlineData("http://github.com/a", false)]
    [InlineData("https://notgithubusercontent.com/a", false)]
    [InlineData("https://github.com@localhost/a", false)]
    [InlineData("https://github.com/loop", false)]
    [InlineData("https://release-assets.githubusercontent.com/test?signature=value", true)]
    [InlineData("https://objects.githubusercontent.com/test", true)]
    public async Task RedirectBoundaries(string redirect, bool allowed)
    {
        handler.Redirect = redirect;
        await using var service = Service();
        var result = await service.DownloadAsync(new(UpdateRouteMode.DirectGitHub));
        if (allowed) Assert.Equal(Digest, result.VerifiedSha256);
        else Assert.Equal(ErrorCode.YL4104, result.ErrorCode);
        Assert.True(handler.Requests.Count <= 8);
        if (!allowed && !redirect.EndsWith("/loop")) Assert.DoesNotContain(redirect, handler.Requests);
    }

    [Fact]
    public async Task DefaultDownloadSupportsPortableOnlyReleases()
    {
        handler.PortableOnly = true;
        await using var service = Service();
        var result = await service.DownloadAsync(new());
        Assert.Equal(Zip, result.AssetName);
        Assert.Equal(Digest, result.VerifiedSha256);
        Assert.False((await service.ApplyUpdateAsync()).Launched);
        Assert.Equal(ErrorCode.YL4104, (await service.DownloadAsync(new(), assetKind: "Installer")).ErrorCode);
    }

    [Theory]
    [InlineData(UpdateMirrorPreset.GhProxy, "https://gh-proxy.com/")]
    [InlineData(UpdateMirrorPreset.Custom, "https://mirror.example/path/")]
    public async Task PortableOnlyOffersFolder(UpdateMirrorPreset preset, string prefix)
    {
        handler.WantZip = true;
        await using var service = Service();
        var result = await service.DownloadAsync(new(UpdateRouteMode.Mirror, preset, "https://mirror.example/path"),
            assetKind: "Portable");
        Assert.Equal(Digest, result.VerifiedSha256);
        Assert.Equal("DirectGitHub", result.ChecksumSource);
        Assert.Equal("DirectGitHub", result.ProvenanceSource);
        Assert.True(result.ProvenanceVerified);
        Assert.Equal(Api + Digest, handler.Requests[2]);
        Assert.Equal(prefix + Base + Zip, handler.Requests.Last());
        var applied = await service.ApplyUpdateAsync();
        Assert.False(applied.Launched);
        Assert.Equal(Updates, applied.Path);
        Assert.True(service.OpenDirectory(path => Assert.Equal(Updates, path)));
    }

    private async Task Link(string args)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            WorkingDirectory = root.FullName, Arguments = "/d /c mklink " + args,
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var stdout = process.StandardOutput.ReadToEndAsync(limit.Token);
        var stderr = process.StandardError.ReadToEndAsync(limit.Token);
        await process.WaitForExitAsync(limit.Token);
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }

    [Theory]
    [InlineData("junction", ErrorCode.YL4102)]
    [InlineData("hardlink", ErrorCode.YL4102)]
    [InlineData("rewrite", ErrorCode.YL4104)]
    public async Task ApplyReopensAndRechecks(string attack, ErrorCode code)
    {
        bool launched = false;
        await using var service = Service(_ => launched = true);
        Assert.Equal(Digest, (await service.DownloadAsync(new())).VerifiedSha256);
        if (attack == "junction")
        {
            Directory.Move(Updates, Path.Combine(root.FullName, "actual"));
            await Link("/J updates actual");
        }
        if (attack == "hardlink") await Link(@"/H other updates\" + Setup);
        if (attack == "rewrite") File.WriteAllBytes(Path.Combine(Updates, Setup), new byte[Payload.Length]);
        Assert.Equal(code, (await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync())).Code);
        Assert.False(launched);
        if (attack == "junction")
        {
            Assert.Equal(code, (await service.DownloadAsync(new())).ErrorCode);
            Assert.Throws<ProxyException>(() => service.OpenDirectory(_ => { }));
        }
    }

    [Fact]
    public async Task JunctionAboveUpdatesBlocksEveryOperation()
    {
        root.CreateSubdirectory("real");
        await Link("/J alias real");
        await using var service = new UpdateInstallerService(new(handler), Path.Combine(root.FullName, "alias", "nested"));
        Assert.Equal(ErrorCode.YL4102, (await service.DownloadAsync(new())).ErrorCode);
        Assert.Equal(ErrorCode.YL4102, (await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync())).Code);
        Assert.Empty(handler.Requests);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(root.FullName, "real")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OlderSettingsHaveSafeDefaults(bool v21)
    {
        var json = JsonNode.Parse(ConfigBackupService.Export(RelaySettings.Default))!["settings"]!.AsObject();
        json.Remove("hasIpPurityApiKey");
        json.Remove("updatePreferences");
        if (!v21)
        {
            json.Remove("clientChannels");
            json["uiPreferences"]!.AsObject().Remove("budgetCurrency");
            json["uiPreferences"]!.AsObject().Remove("onboardingCompleted");
        }
        File.WriteAllText(Path.Combine(root.FullName, "settings.json"), json.ToJsonString());
        var loaded = await new AtomicSettingsStore(root.FullName).GetAsync();
        Assert.Null(loaded.Warning);
        Assert.False(loaded.Settings.HasIpPurityApiKey);
        Assert.Equal(new UpdatePreferences(), loaded.Settings.UpdatePreferences);
    }

    [Fact]
    public async Task CancelDuringStreamingDrainsAndDeletesPartialFile()
    {
        handler.Partial = true;
        await using var service = Service();
        var task = service.DownloadAsync(new());
        await handler.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateDownloadStage.Downloading, service.Status.Stage);
        Assert.Equal(4, service.Status.DownloadedBytes);
        Assert.Single(Directory.GetFiles(Updates));
        Assert.Same(task, service.DownloadAsync(new()));
        service.Cancel();
        Assert.Equal(UpdateDownloadStage.Cancelled, (await task.WaitAsync(TimeSpan.FromSeconds(5))).Stage);
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
    }

    [Fact]
    public async Task RpcProtectsKeyAndKeepsPollingResponsive()
    {
        handler.Hang = true;
        await using var pool = new AppBridgePool();
        var store = new AtomicSettingsStore(root.FullName);
        var credentials = new DpapiCredentialStore(Path.Combine(root.FullName, "secrets"));
        await using var service = Service();
        var host = new HostBridge(pool.GlobalBridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool, credentials: credentials, installer: service, purity: new(new CompositeUpstreamConnector(), handler));
        async Task<JsonElement> Call(string method, object? args = null)
        {
            var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args ?? new { } });
            var reply = await host.DispatchAsync(request, default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain("private-canary", reply);
            return JsonSerializer.Deserialize<JsonElement>(reply).GetProperty("result");
        }
        await Call("purity.setApiKey", new { apiKey = "private-canary" });
        Assert.True(await credentials.HasAsync(Profile.PurityCredentialId));
        Assert.True(store.Current.HasIpPurityApiKey);
        await Call("updates.savePreferences", new { routeMode = "DirectGitHub", autoCheckOnStartup = true });
        var exported = ConfigBackupService.Export(store.Current);
        Assert.Contains("\"hasIpPurityApiKey\":false", exported);
        Assert.Contains("\"autoCheckOnStartup\":true", exported);
        Assert.DoesNotContain("private-canary", exported);
        var configured = await store.UpdateAsync(s => s with
        {
            Profiles = [Profile.Direct, new("live", "Live", ProxyProtocol.Socks5, "127.0.0.1", 1234, "")],
            ClientChannels = [new("test", "Test", AiVendor.Claude, "direct")]
        });
        await pool.SyncSettingsAsync(configured.Settings, SwitchMode.Graceful);
        await pool.SwitchLaneRouteAsync("test", configured.Settings.Profiles[1].ToRoute(), SwitchMode.Graceful);
        var report = await Call("purity.check", new { profileId = "direct", appKey = "test" });
        Assert.Equal("live", report.GetProperty("profileId").GetString());
        Assert.True(report.GetProperty("hasDeepIntel").GetBoolean());
        Assert.True(handler.Keyed);
        await Call("purity.setApiKey", new { clear = true });
        Assert.False(await credentials.HasAsync(Profile.PurityCredentialId));
        Assert.False(store.Current.HasIpPurityApiKey);
        Assert.True((await Call("updates.check")).GetProperty("hasUpdate").GetBoolean());
        Assert.Equal("Checking", (await Call("updates.download")).GetProperty("stage").GetString());
        await handler.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull((await Call("updates.status")).GetProperty("checksumSource").GetString());
        await Call("updates.cancel");
        await host.StopUpdatesAsync();
        Assert.Equal(UpdateDownloadStage.Cancelled, service.Status.Stage);
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        foreach (var file in Directory.GetFiles(root.FullName, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("private-canary", File.ReadAllText(file));
    }
}
