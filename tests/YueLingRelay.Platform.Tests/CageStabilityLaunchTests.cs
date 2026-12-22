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
                var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "profiles.save",
                    @params = new { id = "A", name = "A", protocol = "Http", host = "127.0.0.1", port = 3128,
                        notes = "", authType = "Basic", username = "fixture", password, clearCredential = password == null } });
                var reply = await host.DispatchAsync(json, ct);
                Assert.DoesNotContain("fixture-", reply);
                Assert.True(JsonSerializer.Deserialize<JsonElement>(reply).TryGetProperty("result", out _));
                Assert.Equal(generation, pool.GlobalBridge.Status.Generation);
                Assert.Equal(CageState.Armed, pool.GlobalCage.Status.State);
            }
        }
        finally { dir.Delete(true); }
    }
}
