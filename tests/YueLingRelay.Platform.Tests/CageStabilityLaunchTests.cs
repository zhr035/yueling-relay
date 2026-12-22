using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed class CageStabilityLaunchTests : IEgressProbe, IProcessLauncher
{
    private int calls, starts;
    private bool unavailable;
    public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken ct)
    {
        starts++;
        return Task.FromResult(new LaunchResult(1, null, "", ""));
    }

    public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        => ProbeAsync(route, direct, listener, null, false, ct);

    public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener,
        AddressFamily? family, bool bypassCache, CancellationToken ct)
    {
        calls++;
        if (bypassCache && unavailable) throw new ProxyException(ErrorCode.YL3023);
        return Task.FromResult(new EgressIdentity(bypassCache ? "192.0.2.2" : "192.0.2.1", "JP",
            null, null, null, DateTimeOffset.UtcNow));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchAfterAutomaticCheckRejectsFreshFailureBeforeProcessCreation(bool outage)
    {
        unavailable = outage;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ct = limit.Token;
        var settings = RelaySettings.Default with
        {
            Profiles = [Profile.Direct, new("A", "A", ProxyProtocol.Http, "127.0.0.1", 3128, "")],
            ActiveProfileId = "A", CagePolicy = new() { Enabled = true, RejectDirectLeak = false }
        };
        await using var pool = new AppBridgePool(probe: this);
        await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, ct);
        await pool.GlobalBridge.StartAsync(ct);
        while (pool.GlobalCage.Status.State != CageState.Clear) await Task.Delay(5, ct);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(dir.FullName, "agy.exe");
            File.WriteAllText(file, "");
            var launcher = new LaunchOrchestrator(pool.GlobalBridge, this, cage: pool.GlobalCage);
            var error = await Assert.ThrowsAsync<ProxyException>(() => launcher.StartAsync(
                new(InstallationKind.AntigravityCli, file, new(false, true)), LaunchMode.BridgeProxy, settings, ct));
            Assert.Equal(ErrorCode.YL3021, error.Code);
            Assert.Equal(outage ? CageTripReason.ProbeUnavailable : CageTripReason.IpDrift, pool.GlobalCage.Status.TripReason);
            Assert.Equal(outage ? CageState.Armed : CageState.Tripped, pool.GlobalCage.Status.State);
            Assert.Equal((2, 0), (calls, starts));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task SavingReplacingAndClearingCredentialsRevokeEvenWhenEndpointIsUnchanged()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var ct = limit.Token;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new AtomicSettingsStore(dir.FullName);
            var result = await store.UpdateAsync(s => s with
            {
                ActiveProfileId = "A", Profiles = [Profile.Direct,
                    new("A", "A", ProxyProtocol.Http, "127.0.0.1", 3128, "", ProxyAuthType.Basic)],
                CagePolicy = new() { Enabled = true, RejectDirectLeak = false }
            }, ct);
            await using var pool = new AppBridgePool(probe: this);
            await pool.SyncSettingsAsync(result.Settings, SwitchMode.Graceful, ct);
            var host = new HostBridge(pool.GlobalBridge, new InstallationDiscovery(),
                new WindowsEnvironmentInspector(new MemoryEnvironment()), store, pool: pool);
            var generation = pool.GlobalBridge.Status.Generation;
            foreach (string? password in new[] { "fixture-one", "fixture-two", null })
            {
                Assert.True(await pool.GlobalCage.VerifyNowAsync(ct));
                // Changing availability advances the route once. Rotating a present secret only revokes approval.
                if (store.Current.Profiles.Single(p => p.Id == "A").HasCredential != (password != null)) generation++;
                var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "profiles.save",
                    @params = new { id = "A", name = "A", protocol = "Http", host = "127.0.0.1", port = 3128,
                        notes = "", authType = "Basic", username = "fixture", password, clearCredential = password == null } });
                var reply = await host.DispatchAsync(json, ct);
                Assert.DoesNotContain("fixture-", reply);
                Assert.True(JsonSerializer.Deserialize<JsonElement>(reply).TryGetProperty("result", out _));
                Assert.Equal(generation, pool.GlobalBridge.Status.Generation);
                Assert.True(pool.GlobalBridge.Registry.NeedsApproval);
                Assert.Equal(CageState.Armed, pool.GlobalCage.Status.State);
            }
        }
        finally { dir.Delete(true); }
    }

    private sealed class CredentialProbe(AtomicSettingsStore store) : IEgressProbe
    {
        public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        {
            if (route.ProfileId == "A" && !store.Current.Profiles.Single(p => p.Id == "A").HasCredential)
                throw new ProxyException(ErrorCode.YL3023);
            return Task.FromResult(new EgressIdentity("192.0.2.1", "JP", null, null, null, DateTimeOffset.UtcNow));
        }
    }

    [Theory]
    [InlineData("global")]
    [InlineData("isolated")]
    [InlineData("rule")]
    [InlineData("group")]
    public async Task CredentialFreeBackupRevokesEveryAffectedRoute(string target)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = limit.Token;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new AtomicSettingsStore(Path.Combine(dir.FullName, "config"));
            using var upstream = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
            upstream.Start();
            int port = ((IPEndPoint)upstream.LocalEndpoint).Port;
            var credentials = new DpapiCredentialStore(Path.Combine(dir.FullName, "secrets"));
            var provider = new ConfiguredCredentials(store, credentials);
            var initial = await store.UpdateAsync(s => s with
            {
                Profiles = [Profile.Direct, new("A", "A", ProxyProtocol.Http, "127.0.0.1", port, "", ProxyAuthType.Basic),
                    new("B", "B", ProxyProtocol.Http, "127.0.0.1", 3129, "")],
                ActiveProfileId = target == "global" ? "A" : "B",
                ClientChannels = [new("isolated", "Isolated", AiVendor.Custom, "A"),
                    new("other", "Other", AiVendor.Custom, "B")],
                FailoverGroups = [new("g", "Group", ["B", "A"])],
                Rules = target is "rule" or "group" ? [new("r", "Route", true, 0, YueLingRelay.Core.MatchType.Default, "",
                    target == "group" ? RuleAction.FailoverGroup : RuleAction.Profile, target == "group" ? "g" : "A")] : [],
                CagePolicy = new() { Enabled = true, RejectDirectLeak = false }
            }, ct);
            await using var pool = new AppBridgePool(new CompositeUpstreamConnector(provider), new CredentialProbe(store));
            await pool.SyncSettingsAsync(initial.Settings, SwitchMode.Graceful, ct);
            var lane = pool.GetOrCreateLane(target == "isolated" ? target : "global");
            var other = pool.GetOrCreateLane("other");
            var host = new HostBridge(pool.GlobalBridge, new InstallationDiscovery(),
                new WindowsEnvironmentInspector(new MemoryEnvironment()), store, credentials: credentials, pool: pool);
            async Task<JsonElement> Call(string method, object args, bool invalid = false)
            {
                var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args });
                var reply = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(json, ct));
                return reply.GetProperty(invalid ? "error" : "result");
            }
            async Task<long> Approve()
            {
                await Call("profiles.save", new { id = "A", name = "A", protocol = "Http", host = "127.0.0.1",
                    port, notes = "", authType = "Basic", username = "fixture", password = "fixture-one" });
                Assert.True(store.Current.Profiles.Single(p => p.Id == "A").HasCredential);
                Assert.True(await lane.Cage.VerifyNowAsync(ct));
                Assert.Equal(CageState.Clear, lane.Cage.Status.State);
                Assert.False(lane.Bridge.Registry.NeedsApproval);
                // Exercise A as a secondary candidate without making a connection to B.
                if (target == "group") lane.Bridge.Health.Report("B", ErrorCode.YL3010);
                using var client = new TcpClient();
                await client.ConnectAsync(IPEndPoint.Parse(lane.Bridge.Status.Address!), ct);
                await client.GetStream().WriteAsync("CONNECT example.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), ct);
                using var accepted = await upstream.AcceptTcpClientAsync(ct);
                using var headers = new StreamReader(accepted.GetStream(), leaveOpen: true);
                bool authenticated = false;
                while (await headers.ReadLineAsync(ct) is { Length: > 0 } line)
                    authenticated |= line.StartsWith("Proxy-Authorization: Basic ", StringComparison.Ordinal);
                Assert.True(authenticated);
                await accepted.GetStream().WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), ct);
                using var reader = new StreamReader(client.GetStream());
                Assert.Equal("HTTP/1.1 200 Connection Established", await reader.ReadLineAsync(ct));
                return lane.Bridge.Status.Generation;
            }
            async Task Revoked(long before)
            {
                Assert.False(store.Current.Profiles.Single(p => p.Id == "A").HasCredential);
                Assert.Null(await provider.GetAsync("A", ct));
                Assert.NotEqual(CageState.Clear, lane.Cage.Status.State);
                Assert.True(lane.Bridge.Registry.NeedsApproval);
                Assert.True(lane.Bridge.Status.Generation > before);
                Assert.Equal(CageState.Clear, other.Cage.Status.State);
                using var client = new TcpClient();
                await client.ConnectAsync(IPEndPoint.Parse(lane.Bridge.Status.Address!), ct);
                await client.GetStream().WriteAsync("CONNECT example.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray(), ct);
                using var reader = new StreamReader(client.GetStream());
                Assert.Equal("HTTP/1.1 503 Service Unavailable", await reader.ReadLineAsync(ct));
                Assert.Equal("X-YueLing-Error: YL3020", await reader.ReadLineAsync(ct));
            }
            await lane.Bridge.StartAsync(ct);
            Assert.True(await other.Cage.VerifyNowAsync(ct));
            var generation = await Approve();
            var json = ConfigBackupService.Export(store.Current);
            var preview = await Call("config.importPreview", new { json });
            await Call("config.importApply", new { token = "invalid" }, invalid: true);
            Assert.Equal(generation, lane.Bridge.Status.Generation);
            Assert.Equal(CageState.Clear, lane.Cage.Status.State);
            var applied = await Call("config.importApply", new { token = preview.GetProperty("token").GetString() });
            await Revoked(generation);
            generation = await Approve();
            await Call("config.restoreBackup", new { fileName = applied.GetProperty("rollbackBackupFile").GetString() });
            await Revoked(generation);
        }
        finally { dir.Delete(true); }
    }
}
