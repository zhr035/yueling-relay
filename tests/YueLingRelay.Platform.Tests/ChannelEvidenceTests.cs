using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed partial class ChannelTests
{
    // Stand in for the managed CLI host with a real, live PID and creation time.
    private sealed class LiveCli : IProcessLauncher
    {
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken)
        {
            using var process = Process.GetCurrentProcess();
            return Task.FromResult(new LaunchResult(process.Id, null, "", "") { StartedAtUtc = process.StartTime });
        }
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("scan")]
    [InlineData("invalid")]
    [InlineData("101")]
    [InlineData("407")]
    [InlineData("502")]
    [InlineData("reject")]
    [InlineData("shared")]
    [InlineData("prelaunch")]
    [InlineData("switch")]
    [InlineData("connect")]
    [InlineData("bypass")]
    public async Task EvidenceRequiresFreshSuccessfulIsolatedTraffic(string scenario)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = limit.Token;
        using var upstream = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        upstream.Start();
        var endpoint = (IPEndPoint)upstream.LocalEndpoint;
        var target = Path.Combine(root.FullName, "codex.cmd");
        File.WriteAllText(target, "");
        var app = new AppInstallation(InstallationKind.CodexCli, target, new(false, true));
        bool isolated = scenario != "shared";
        var store = new AtomicSettingsStore(root.FullName);
        var initial = await store.UpdateAsync(s => s with
        {
            Profiles = [Profile.Direct, new("p", "Local", ProxyProtocol.Http, "127.0.0.1", endpoint.Port, "")],
            ActiveProfileId = "p",
            CagePolicy = new() { Enabled = true },
            Rules = scenario == "reject" ? [new("r", "r", true, 0, YueLingRelay.Core.MatchType.Default, "", RuleAction.Reject)] : [],
            ClientChannels = [new(app.AppKey, "Fixture", app.Vendor, IsolateBridge: isolated, UseGlobalRules: true)]
        });
        await using var pool = new AppBridgePool(probe: new Probe());
        await pool.SyncSettingsAsync(initial.Settings, SwitchMode.Graceful, ct);
        var lane = pool.GetOrCreateLane(isolated ? app.AppKey : "global");
        var bridge = lane.Bridge;
        var host = new HostBridge(pool.GlobalBridge, new Discovery(app), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool, launcher: new LiveCli());
        async Task<JsonElement> Rpc(string method, object args)
        {
            var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args });
            var reply = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(request, ct));
            Assert.False(reply.TryGetProperty("error", out _), reply.ToString());
            return reply.GetProperty("result");
        }

        async Task Connect(int code)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), ct);
            var stream = client.GetStream();
            string request = code == 400 ? "invalid" : "CONNECT example.invalid:443 HTTP/1.1";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request + "\r\n\r\n"), ct);
            if (code is 200 or 407 or 502)
            {
                using var proxy = await upstream.AcceptTcpClientAsync(ct);
                using var reader = new StreamReader(proxy.GetStream());
                Assert.StartsWith("CONNECT example.invalid:443 ", await reader.ReadLineAsync(ct));
                while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
                await proxy.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} Test\r\n\r\n"), ct);
            }
            using var response = new StreamReader(stream);
            Assert.StartsWith($"HTTP/1.1 {(code == 407 ? 502 : code)} ", await response.ReadLineAsync(ct));
        }

        async Task Check(string reason, long accepted, long established)
        {
            var row = (await Rpc("channels.list", new { }))[0];
            Assert.True(row.GetProperty("managedRunning").GetBoolean());
            Assert.Equal("Clear", row.GetProperty("cageState").GetString());
            Assert.Equal(accepted, row.GetProperty("totalConnections").GetInt64());
            Assert.Equal(reason, row.GetProperty("protectionReason").GetString());
            Assert.Equal(reason == "None" ? "Verified" : "Unverified", row.GetProperty("protection").GetString());
            Assert.Equal(established, row.GetProperty("establishedTunnels").GetInt64());
            Assert.True(row.GetProperty("exitVerified").GetBoolean());
            Assert.Equal(reason == "None", row.GetProperty("channelTrafficObserved").GetBoolean());
            Assert.False(row.GetProperty("processIdentityConfirmed").GetBoolean());
        }

        if (scenario == "prelaunch")
        {
            await bridge.StartAsync(ct);
            Assert.True(await lane.Cage.VerifyNowAsync(ct));
            await Connect(200);
        }
        var outcome = await Rpc("launch.startCli", new { target, mode = "BridgeProxy" });
        using var socket = new TcpClient();
        switch (scenario)
        {
            case "scan":
                await socket.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), ct);
                socket.Close();
                while (bridge.Status.TotalConnections == 0) await Task.Delay(10, ct);
                break;
            case "bypass":
                await socket.ConnectAsync(endpoint, ct);
                using (var direct = await upstream.AcceptTcpClientAsync(ct))
                {
                    await socket.GetStream().WriteAsync("direct"u8.ToArray(), ct);
                    var data = new byte[6];
                    await direct.GetStream().ReadExactlyAsync(data, ct);
                    Assert.Equal("direct"u8.ToArray(), data);
                }
                break;
            case "invalid": await Connect(400); break;
            case "101":
                await socket.ConnectAsync(IPEndPoint.Parse(bridge.Status.Address!), ct);
                await socket.GetStream().WriteAsync("POST http://example.invalid/ HTTP/1.1\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), ct);
                using (var proxy = await upstream.AcceptTcpClientAsync(ct))
                {
                    using var reader = new StreamReader(proxy.GetStream());
                    Assert.StartsWith("POST http://example.invalid/ ", await reader.ReadLineAsync(ct));
                    while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
                    await proxy.GetStream().WriteAsync(
                        "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: fixture\r\n\r\n"u8.ToArray(), ct);
                }
                await socket.GetStream().CopyToAsync(Stream.Null, ct);
                break;
            case "407": case "502": await Connect(int.Parse(scenario)); break;
            case "reject": await Connect(403); break;
            case "shared": case "connect": await Connect(200); break;
            case "switch":
                await Connect(200);
                await Check("None", 1, 1);
                await bridge.SwitchRouteAsync(initial.Settings.Snapshot(), SwitchMode.Graceful, ct);
                Assert.True(await lane.Cage.VerifyNowAsync(ct));
                break;
        }
        string waiting = isolated ? "AwaitingTraffic" : "SharedBridge";
        await Check(scenario == "connect" ? "None" : waiting, scenario is "idle" or "bypass" ? 0 : 1,
            scenario is "connect" or "shared" or "switch" or "prelaunch" ? 1 : 0);
        Assert.Equal("Unverified", outcome.GetProperty("protection").GetString());
        Assert.Equal(waiting, outcome.GetProperty("protectionReason").GetString());
        if (scenario is "switch" or "prelaunch")
        {
            await Connect(200);
            await Check("None", 2, 2);
        }
    }

    [Fact]
    public void EvidenceRequiresBothIsolationFlagsAndIgnoresLiveOldTunnels()
    {
        const string address = "127.0.0.1:2345";
        var launch = new ManagedLaunch(1, LaunchMode.BridgeProxy, DateTimeOffset.UtcNow, address, 1, false, false,
            InitialEstablishedTunnels: 1, LaunchGeneration: 3, IsolatedLane: true);
        var clear = new CageStatus(CageState.Clear, CageTripReason.None, null, null, 0, 0, null, []);
        var status = new BridgeStatus(address, 1, 2, null, 4, "p", "P", ProxyProtocol.Http, 1, 0, 0,
            BindingState.Listening, null, EstablishedTunnels: 2);
        var waiting = (ProtectionLevel.Unverified, ProtectionReason.AwaitingTraffic);
        var shared = (ProtectionLevel.Unverified, ProtectionReason.SharedBridge);
        Assert.Equal(waiting, ManagedProcessTracker.EvaluateProtection(launch, true, false, address, clear,
            isolated: true, status: status));
        var fresh = status with { EstablishedTunnels = 3, CurrentGenerationEstablishedTunnels = 1 };
        Assert.Equal(shared, ManagedProcessTracker.EvaluateProtection(launch, true, false, address, clear,
            isolated: false, status: fresh));
        Assert.Equal(shared, ManagedProcessTracker.EvaluateProtection(launch with { IsolatedLane = false },
            true, false, address, clear, isolated: true, status: fresh));
        Assert.Equal(waiting, ManagedProcessTracker.EvaluateProtection(launch, true, false, address, clear,
            isolated: true, status: fresh with { Generation = 2 }));
        Assert.Equal((ProtectionLevel.Verified, ProtectionReason.None),
            ManagedProcessTracker.EvaluateProtection(launch, true, false, address, clear, isolated: true, status: fresh));
    }

    [Fact]
    public void EvidencePreservesExternalAndAcceptBasedReusePriority()
    {
        var tracker = new ManagedProcessTracker();
        var result = new LaunchResult(123, 0, "", "") { ExitAfter = TimeSpan.FromMilliseconds(2500) };
        ManagedLaunch Record(long after) => tracker.Record("app", result, LaunchMode.BridgeProxy,
            DateTimeOffset.UtcNow, "127.0.0.1:1234", 7, after, false);
        var reused = Record(7);
        Assert.True(reused.SingleInstanceReused);
        Assert.Equal((ProtectionLevel.Unprotected, ProtectionReason.SingleInstanceReused),
            ManagedProcessTracker.EvaluateProtection(reused, false, true, reused.LaneAddress, null));
        var scanned = Record(8);
        Assert.False(scanned.SingleInstanceReused);
        Assert.Equal((ProtectionLevel.Unprotected, ProtectionReason.ExternalInstanceRunning),
            ManagedProcessTracker.EvaluateProtection(scanned, false, true, scanned.LaneAddress, null));
    }
}
