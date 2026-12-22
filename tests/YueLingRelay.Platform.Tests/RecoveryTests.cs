using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed class RecoveryTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory();
    private readonly MemoryEnvironment memory = new();
    private TransactionalEnvironmentRepairer Repair => new(memory, temp.FullName);
    public void Dispose() => temp.Delete(true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Recover(bool crash)
    {
        var original = memory.Values.ToArray();
        var selected = await Repair.PreviewAsync();
        memory.Crash = crash;
        if (crash) await Assert.ThrowsAsync<IOException>(() => Repair.ApplyAsync(selected));
        else await Repair.ApplyAsync(selected);
        var tx = Assert.Single(await Repair.ListTransactionsAsync());
        Assert.Equal(crash ? RepairState.Prepared : RepairState.Committed, tx.State);
        var wal = File.ReadAllText(temp.GetFiles("tx-*.json").Single().FullName);
        Assert.DoesNotContain("canary", wal);
        Assert.Contains("DpapiEncryptedOriginalValue", wal);
        Assert.DoesNotContain("HTTP_PROXY", memory.Values.Keys);
        memory.Crash = false;
        Assert.Equal(RepairState.RolledBack, (await Repair.RollbackAsync(tx.Id)).State);
        foreach (var item in original) Assert.Equal(item.Value, memory.Read(item.Key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Conflict(bool before)
    {
        var preview = await Repair.PreviewAsync();
        const string name = "HTTP_PROXY";
        var changed = memory.Values[name] with { Value = "external" };
        if (before) memory.Values[name] = changed;
        var tx = await Repair.ApplyAsync(preview);
        if (before) Assert.Equal(RepairState.Conflict, tx.State);
        else memory.Values[name] = changed;
        Assert.Equal(RepairState.Conflict, (await Repair.RollbackAsync(tx.Id)).State);
        Assert.Equal(changed, memory.Read(name));
        Assert.NotNull(memory.Read("HTTPS_PROXY"));
    }

    [Fact]
    public async Task TypeChangeAlsoConflicts()
    {
        var selected = (await Repair.PreviewAsync()).Single(x => x.Name == "HTTP_PROXY");
        var sameText = memory.Values[selected.Name] with { Kind = Microsoft.Win32.RegistryValueKind.String };
        memory.Values[selected.Name] = sameText;
        var result = await Repair.ApplyAsync([selected]);
        Assert.Equal(RepairState.Conflict, result.State);
        Assert.Equal(sameText, memory.Read(selected.Name));
    }

    [Fact]
    public async Task ReportAndLog()
    {
        var logs = new RedactingLogStore(temp.FullName);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        const string secret = "canary";
        foreach (var value in new[] { "Basic canary", "https://u:canary@localhost", "password=canary",
            "Authorization: Bearer canary", "{\"password\":\"canary\"}", home + "/demo" }) logs.Append(value);
        await using var bridge = new LoopbackProxyBridge();
        var export = await new DiagnosticReportExporter(temp.FullName, logs).ExportAsync(RelaySettings.Default,
            bridge.Status, new([new(InstallationKind.Custom, home + "/demo.exe", new(false, true))], false, false),
            null, await new WindowsEnvironmentInspector(memory).InspectAsync(), bridge.GetConnectionsSnapshot());
        string text = File.ReadAllText(Path.Combine(temp.FullName, export.FileName)) + export.Markdown +
            File.ReadAllText(Path.Combine(temp.FullName, "relay.log"));
        Assert.Contains("%USERPROFILE%", text);
        Assert.DoesNotContain(home, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secret, text);
        Assert.DoesNotContain(Environment.UserName + "/", text);
    }

    [Fact]
    public void LogRetention()
    {
        var logs = new RedactingLogStore(temp.FullName);
        for (int i = 0; i < 6; i++)
        {
            File.WriteAllBytes(Path.Combine(temp.FullName, "relay.log"), new byte[2097152]);
            logs.Append("healthy");
        }
        Assert.Equal(5, temp.GetFiles().Length);
        Assert.All(temp.GetFiles(), file => Assert.True(file.Length <= 2097152));
    }

    [Fact]
    public void ActiveLocalProxyIsNotPollution()
    {
        Assert.Equal("Listening", WindowsEnvironmentInspector.Inspect("localhost:7890", [new(System.Net.IPAddress.Loopback, 7890)]));
        Assert.Equal("NoListener", WindowsEnvironmentInspector.Inspect("localhost:7890", []));
    }

    [Fact]
    public async Task PreviousSettingsDefaults()
    {
        var file = Path.Combine(temp.FullName, "settings.json");
        var json = """{"schemaVersion":1,"uiPreferences":{"theme":"Dark","language":"en-US","personaMode":"Guardian","minimizeToTrayOnClose":true},"activeProfileId":"direct","profiles":[{"id":"direct","name":"Direct","protocol":"Direct","host":"","port":0,"notes":""}],"customInstallations":[]}""";
        File.WriteAllText(file, json);
        var result = await new AtomicSettingsStore(temp.FullName).GetAsync();
        Assert.Null(result.Warning);
        Assert.Empty(result.Settings.Rules);
        Assert.Empty(result.Settings.FailoverGroups);
        Assert.False(result.Settings.Hotkeys.Enabled);
        Assert.Equal(json, File.ReadAllText(file));
    }

    [Fact]
    public async Task RpcPublishesAndGuards()
    {
        await using var bridge = new LoopbackProxyBridge();
        var store = new AtomicSettingsStore(temp.FullName);
        var node = new Profile("n", "node", ProxyProtocol.Http, "localhost", 1234, "");
        await store.UpdateAsync(s => s with { Profiles = [Profile.Direct, node] });
        var host = new HostBridge(bridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(memory), store,
            repairer: Repair, applyHotkeys: _ => throw new ProxyException(ErrorCode.YL4002));
        Task<string> Call(string method, object p) => host.DispatchAsync(JsonSerializer.Serialize(new
            { jsonrpc = "2.0", id = 1, method, @params = p }), default);
        Assert.Contains("openai.com", await Call("rules.applyPreset", new { proxyTargetId = "n" }));
        Assert.Equal(1, bridge.Status.Generation);
        Assert.Contains("YL1001", await Call("profiles.delete", new { id = "n" }));
        Assert.Contains("YL4002", await Call("settings.update", new { theme = "Dark", language = "zh-CN",
            personaMode = "Guardian", minimizeToTrayOnClose = true, hotkeys = new { enabled = true } }));
        Assert.False(store.Current.Hotkeys.Enabled);
        Assert.Contains("YL1001", await Call("env.repairApply", new { selected = new object[0], confirmed = false }));
        Assert.Equal(2, memory.Values.Count);
        var selected = (await Repair.PreviewAsync()).Select(x => new { name = x.Name, expectedHash = x.ExpectedHash }).ToArray();
        Assert.Contains("YL1001", await Call("env.repairApply", new { selected, confirmed = true }));
        Assert.Contains("HTTP_PROXY", await Call("env.repairPreview", new { }));
        Assert.Contains("Committed", await Call("env.repairApply", new { selected, confirmed = true }));
        Assert.Empty(memory.Values);
        var tx = Assert.Single(await Repair.ListTransactionsAsync());
        Assert.Contains("YL1001", await Call("env.repairRollback", new { txId = tx.Id, confirmed = false }));
        Assert.Contains("RolledBack", await Call("env.repairRollback", new { txId = tx.Id, confirmed = true }));
        Assert.Equal(2, memory.Values.Count);
    }
}
