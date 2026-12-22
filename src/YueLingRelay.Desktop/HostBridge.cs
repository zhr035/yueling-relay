using System.IO;
using System.Net;
using YueLingRelay.ProxyEngine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;

namespace YueLingRelay.Desktop;

public interface IDesktopActions
{
    Task<string?> PickAsync(CancellationToken token);
    Task HideAsync(CancellationToken token);
    void CreateShortcut();
    void OpenFolder(string path);
}

public sealed class HostBridge(IProxyBridge bridge, IInstallationDiscovery discovery, IEnvironmentInspector inspector,
    AtomicSettingsStore? store = null, IDesktopActions? desktop = null, LegacyUpstreamImporter? legacy = null,
    ICredentialStore? credentials = null, UpstreamHandshakeTester? tester = null, string? root = null,
    Func<Hotkeys, Task>? applyHotkeys = null, TransactionalEnvironmentRepairer? repairer = null,
    CageSentinel? sentinel = null, LocalAiUsageScanner? scanner = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public AtomicSettingsStore Store { get; } = store ?? new();
    private readonly LegacyUpstreamImporter importer = legacy ?? new();
    private readonly ICredentialStore secrets = credentials ?? new DpapiCredentialStore(
        store == null ? null : Path.Combine(store.DirectoryPath, "secrets"));
    private readonly SemaphoreSlim operations = new(1, 1);
    private LegacyPreview[] previews = [];
    private string? picked;
    private IDesktopActions Desktop => desktop ?? throw new InvalidOperationException();

    private string Root => root ?? Store.DirectoryPath;
    private RedactingLogStore Logs => new(Path.Combine(Root, "logs"));
    private TransactionalEnvironmentRepairer Repairer => repairer ?? throw new NotSupportedException();
    private ProfileHealthTracker? Health => (bridge as LoopbackProxyBridge)?.Health;
    private volatile DiagnosticReport? latest;
    private RepairPreview[] preview = [];
    public bool HotkeyConflict { get; set; }

    private sealed record UpdatePreferences(Theme Theme, string Language, PersonaMode PersonaMode,
        bool MinimizeToTrayOnClose, Hotkeys? Hotkeys = null);
    private sealed record KeyboardPreferences(Hotkeys Hotkeys);
    private sealed record ApplyRepair(RepairPreview[] Selected, bool Confirmed);
    private sealed record UndoRepair(Guid TxId, bool Confirmed);
    private CageSentinel Cage => sentinel ?? throw new NotSupportedException();
    private readonly SemaphoreSlim scanning = new(1, 1);
    private volatile AppInstallation[] discovered = [];
    public AppInstallation[] Discovered => discovered;
    private sealed record Reset(bool AcceptNewIp = false);
    private sealed record Multi(VendorRoute[] Targets);
    private sealed record Preset(string ProxyTargetId);

    private sealed record Toggle(bool Enabled);
    private sealed record Activate(string Id, SwitchMode SwitchMode = SwitchMode.Graceful);
    private sealed record ConnectionId(long Id);
    private sealed record SaveProfile(string Id, string Name, ProxyProtocol Protocol, string Host, int Port, string Notes,
        ProxyAuthType AuthType = ProxyAuthType.None, DnsMode DnsMode = DnsMode.Remote, string? Username = null,
        string? Password = null, bool ClearCredential = false)
    {
        public override string ToString() => "[profile input]";
    }

    private sealed record ById(string Id);
    private sealed record ByPath(string Path);
    private sealed record Start(LaunchMode Mode, string? Target = null);
    private sealed record Cli(LaunchMode Mode, string? WorkingDirectory = null, string? Target = null);
    private sealed record BySource(string Source);

    private static string Fail(long? id, int code, ErrorCode error, string message) =>
        JsonSerializer.Serialize(new HostRpcResponse<object>(id, null, new(code, message, error)), Json);

    public Task<string> DispatchAsync(string message, CancellationToken token) =>
        Task.Run(() => DispatchCoreAsync(message, token), token);

    private async Task<string> DispatchCoreAsync(string message, CancellationToken token)
    {
        HostRpcRequest? request = null;
        try
        {
            if (message.Length > 262144 || Encoding.UTF8.GetByteCount(message) > 262144) throw new JsonException();
            request = JsonSerializer.Deserialize<HostRpcRequest>(message, Json);
            if (request is not { Jsonrpc: "2.0", Method.Length: > 0, Id: > 0 }) throw new JsonException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(request.Method == "discovery.pickExecutable" ? 180 : request.Method.StartsWith("launch.", StringComparison.Ordinal)
                || request.Method.StartsWith("cage.", StringComparison.Ordinal) || request.Method == "usage.scan" ? 110 :
                request.Method == "diagnostics.run" ? 60 : 15));
            var ct = deadline.Token;
            object value;
            if (request.Method is "cage.panicTrip" or "cage.status" or "usage.scan" or "diagnostics.run" or "bridge.connections" or "profiles.testHandshake" or "bridge.closeConnection" or "bridge.reconnectOld")
                value = await ExecuteAsync(request, ct);
            else if (request.Method == "bridge.status")
            {
                Empty(request.Params);
                value = bridge.Status;
            }
            else
            {
                await operations.WaitAsync(ct);
                try { value = await ExecuteAsync(request, ct); }
                finally { operations.Release(); }
            }
            if (request.Method is not ("cage.status" or "usage.scan" or "bridge.connections" or "bridge.status" or "settings.get" or "logs.recent" or "failover.health"))
                Logs.Append(value switch
                {
                    RepairSummary tx => $"{request.Method} {tx.State} conflicts={tx.Conflicts.Length}",
                    HandshakeResult handshake => $"{request.Method} {handshake.Detail}",
                    DiagnosticReport report => $"{request.Method} {report.BindingState} " +
                        string.Join(" ", report.Endpoints.SelectMany(e => e.Steps).Where(s => s.State is
                            DiagnosticState.Warning or DiagnosticState.Failed).Select(s => $"{s.Layer}/{s.Detail}")),
                    _ => request.Method + " OK"
                });
            return JsonSerializer.Serialize(new HostRpcResponse<object>(request.Id, value), Json);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        { return Fail(request?.Id, -32600, ErrorCode.YL1001, "Invalid request"); }
        catch (MissingMethodException) { return Fail(request?.Id, -32601, ErrorCode.YL1002, "Unknown method"); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("RPC failure: {0}", ex.GetType().Name);
            var error = ex switch
            {
                ProxyException proxy => proxy.Code,
                TimeoutException or OperationCanceledException => ErrorCode.YL3004,
                NotSupportedException => ErrorCode.YL3002,
                FileNotFoundException => ErrorCode.YL3003,
                _ => request?.Method switch
                {
                    "discovery.scan" => ErrorCode.YL2001,
                    "env.inspect" => ErrorCode.YL2002,
                    "bridge.toggle" => ErrorCode.YL3001,
                    _ => ErrorCode.YL3999
                }
            };
            Logs.Append(error.ToString());
            return Fail(request?.Id, -32603, error, "Host operation failed");
        }
    }

    private static void Empty(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Undefined &&
            (p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Any())) throw new JsonException();
    }

    private async Task<DiscoveryResult> ScanAsync(RelaySettings settings, CancellationToken ct)
    {
        var scan = await discovery.ScanAsync(ct).WaitAsync(ct);
        var found = scan.Installations.Concat(settings.CustomInstallations.Select(path =>
            new AppInstallation(InstallationKind.Custom, path, new(false, LocalExecutable.Valid(path)),
                Vendor: AiVendor.Custom, DisplayName: Path.GetFileNameWithoutExtension(path)))).ToArray();
        discovered = found;
        return scan with { Installations = found };
    }

    private async Task<object> ExecuteAsync(HostRpcRequest request, CancellationToken ct)
    {
        var p = request.Params;
        T Args<T>(params string[] required) where T : class
        {
            if (p.ValueKind != JsonValueKind.Object || required.Any(k => !p.TryGetProperty(k, out _))) throw new JsonException();
            return p.Deserialize<T>(Json) ?? throw new JsonException();
        }
        Task<SettingsResult> Change(Func<RelaySettings, RelaySettings> change) => Store.UpdateAsync(change, ct);
        switch (request.Method)
        {
            case "cage.status": Empty(p); return Cage.Status;
            case "cage.panicTrip": Empty(p); await Cage.PanicTripAsync(ct); return Cage.Status;
            case "cage.verifyNow":
            case "cage.pinCurrent":
            case "cage.resetBreaker":
                bool passed;
                if (request.Method == "cage.resetBreaker")
                    passed = await Cage.VerifyAndResetAsync(p.ValueKind != JsonValueKind.Undefined && Args<Reset>().AcceptNewIp, ct);
                else
                {
                    Empty(p);
                    passed = request.Method == "cage.pinCurrent" ? await Cage.PinCurrentBaselineAsync(ct) : await Cage.VerifyNowAsync(ct);
                }
                if (!passed) throw new ProxyException(bridge.IsBreakerTripped
                    ? ErrorCode.YL3020 : ErrorCode.YL3021);
                return Cage.Status;
            case "usage.scan":
                Empty(p);
                await scanning.WaitAsync(ct);
                try { return await (scanner ?? new()).ScanAsync((await Store.GetAsync(ct)).Settings.Subscriptions, ct); }
                finally { scanning.Release(); }
            case "bridge.connections": Empty(p); return bridge.GetConnectionsSnapshot();
            case "bridge.reconnectOld":
                Empty(p);
                return new { closed = await bridge.CloseOldConnectionsAsync(ct), bridge = bridge.Status };
            case "bridge.closeConnection":
                var connection = Args<ConnectionId>("id");
                return new { closed = await bridge.CloseConnectionAsync(connection.Id, ct), bridge = bridge.Status };
            case "bridge.toggle":
                if (Args<Toggle>("enabled").Enabled) await bridge.StartAsync(ct);
                else await bridge.StopAsync(ct);
                return bridge.Status;
            case "env.inspect": Empty(p); return await inspector.InspectAsync(ct).WaitAsync(ct);
            case "window.hideToTray": Empty(p); await Desktop.HideAsync(ct); return true;
            case "launch.createShortcut": Empty(p); Desktop.CreateShortcut(); return true;
            case "logs.recent": Empty(p); return Logs.Recent();
            case "shell.openLogsDir":
            case "shell.openReportsDir":
                Empty(p);
                var folder = Path.Combine(Root, request.Method == "shell.openLogsDir" ? "logs" : "reports");
                Directory.CreateDirectory(folder);
                Desktop.OpenFolder(folder);
                return true;
            case "shell.openConfigDir":
                Empty(p);
                Directory.CreateDirectory(Store.DirectoryPath);
                Desktop.OpenFolder(Store.DirectoryPath);
                return true;
        }
        var result = await Store.GetAsync(ct);
        var settings = result.Settings;
        async Task<SettingsResult> Publish(RelaySettings next)
        {
            var saved = await Change(_ => next);
            await bridge.SwitchRouteAsync(saved.Settings.Snapshot(), SwitchMode.Graceful);
            return saved;
        }
        Profile Find()
        {
            var id = Args<ById>("id").Id;
            return settings.Profiles.FirstOrDefault(item => item.Id == id) ?? throw new JsonException();
        }
        switch (request.Method)
        {
            case "system.getBootstrap": Empty(p); return new { app = "YueLing Relay", bridge = bridge.Status, config = result, hotkeyConflict = HotkeyConflict };
            case "settings.get": Empty(p); return result;
            case "settings.update":
                var ui = settings.UiPreferences;
                var args = p.ValueKind == JsonValueKind.Object && !p.TryGetProperty("theme", out _)
                    ? new UpdatePreferences(ui.Theme, ui.Language, ui.PersonaMode, ui.MinimizeToTrayOnClose,
                        Args<KeyboardPreferences>("hotkeys").Hotkeys)
                    : Args<UpdatePreferences>("theme", "language", "personaMode", "minimizeToTrayOnClose");
                var updated = settings with { UiPreferences = new(args.Theme, args.Language, args.PersonaMode,
                    args.MinimizeToTrayOnClose), Hotkeys = args.Hotkeys ?? settings.Hotkeys };
                updated.Validate();
                if (args.Hotkeys == null) return await Change(_ => updated);
                if (applyHotkeys == null) throw new ProxyException(ErrorCode.YL4002);
                await applyHotkeys(updated.Hotkeys);
                try
                {
                    var saved = await Change(_ => updated);
                    HotkeyConflict = false;
                    return saved;
                }
                catch { await applyHotkeys(settings.Hotkeys); throw; }
            case "cage.updatePolicy":
                var policy = Args<CagePolicy>("enabled");
                var guard = Cage;
                var policyResult = await Change(s => s with { CagePolicy = policy });
                guard.UpdatePolicy(policy);
                if (policy.Enabled)
                    await bridge.SwitchRouteAsync(policyResult.Settings.Snapshot(), SwitchMode.ReconnectOld);
                return policyResult;
            case "subscriptions.save":
                var plan = Args<SubscriptionPlan>("id", "vendor", "name", "planTier", "billingCycle", "renewalDate");
                return await Change(s => s with { Subscriptions = [.. s.Subscriptions.Where(x => x.Id != plan.Id), plan] });
            case "subscriptions.delete":
            case "subscriptions.renew":
                var key = Args<ById>("id").Id;
                var current = settings.Subscriptions.FirstOrDefault(x => x.Id == key) ?? throw new JsonException();
                return await Change(s => s with { Subscriptions = request.Method == "subscriptions.delete"
                    ? [.. s.Subscriptions.Where(x => x.Id != key)]
                    : [.. s.Subscriptions.Select(x => x == current ? x.Renew() : x)] });
            case "rules.applyMultiAiPreset":
                var targets = Args<Multi>("targets").Targets;
                return await Publish(settings with { Rules = RoutingRulePresets.CreateMultiAiPreset(targets) });
            case "rules.list": Empty(p); return settings.Rules.OrderBy(r => r.Priority);
            case "rules.save":
                var rule = Args<RoutingRule>("id", "name", "enabled", "priority", "matchType", "pattern", "action");
                return await Publish(settings with { Rules = [.. settings.Rules.Where(r => r.Id != rule.Id), rule] });
            case "rules.delete":
                var ruleId = Args<ById>("id").Id;
                return await Publish(settings with { Rules = [.. settings.Rules.Where(r => r.Id != ruleId)] });
            case "rules.applyPreset":
                var preset = Args<Preset>("proxyTargetId");
                return await Publish(settings with { Rules = RoutingRulePresets.CreateOpenAiSplitRules(preset.ProxyTargetId) });
            case "failover.list": Empty(p); return settings.FailoverGroups;
            case "failover.save":
                var group = Args<FailoverGroup>("id", "name", "profileIds");
                return await Publish(settings with { FailoverGroups = [.. settings.FailoverGroups.Where(g => g.Id != group.Id), group] });
            case "failover.delete":
                var groupId = Args<ById>("id").Id;
                return await Publish(settings with { FailoverGroups = [.. settings.FailoverGroups.Where(g => g.Id != groupId)] });
            case "failover.health":
                Empty(p);
                return settings.Profiles.ToDictionary(x => x.Id, x => Health?.Get(x.Id) ?? new ProfileHealth(HealthState.Healthy));
            case "diagnostics.run":
                var diagnostics = await new NetworkDoctor(secrets, inspector).RunAsync(Find(), bridge.Status, ct: ct);
                return latest = diagnostics;
            case "diagnostics.exportReport":
                Empty(p);
                return await new DiagnosticReportExporter(Path.Combine(Root, "reports"), Logs).ExportAsync(settings,
                    bridge.Status, await ScanAsync(settings, ct), latest, await inspector.InspectAsync(ct),
                    bridge.GetConnectionsSnapshot(), ct);
            case "env.repairPreview": Empty(p); return preview = await Repairer.PreviewAsync(ct);
            case "env.repairApply":
                var repair = Args<ApplyRepair>("selected", "confirmed");
                if (!repair.Confirmed || repair.Selected.Any(x => !preview.Contains(x))) throw new JsonException();
                preview = [];
                return await Repairer.ApplyAsync(repair.Selected, ct);
            case "env.repairTransactions": Empty(p); return await Repairer.ListTransactionsAsync(ct);
            case "env.repairRollback":
                var undo = Args<UndoRepair>("txId", "confirmed");
                if (!undo.Confirmed) throw new JsonException();
                return await Repairer.RollbackAsync(undo.TxId, ct);
            case "profiles.list": Empty(p); return settings.Profiles;
            case "profiles.save":
                return await SaveAsync(Args<SaveProfile>("id", "name", "protocol", "host", "port", "notes"), settings, ct);
            case "profiles.delete":
                var remove = Find();
                if (remove.Id == "direct") throw new JsonException();
                var deleted = await PersistAsync(settings with { Profiles = [.. settings.Profiles.Where(o => o != remove)],
                    ActiveProfileId = settings.ActiveProfileId == remove.Id ? "direct" : settings.ActiveProfileId },
                    remove.Id, null, ct);
                Health?.Reset(remove.Id);
                await bridge.SwitchRouteAsync(deleted.Settings.Snapshot(), SwitchMode.Graceful);
                return deleted;
            case "profiles.activate":
                var activation = Args<Activate>("id");
                var active = settings.Profiles.SingleOrDefault(x => x.Id == activation.Id) ?? throw new JsonException();
                if (!Enum.IsDefined(activation.SwitchMode)) throw new JsonException();
                var config = await Change(s => s with { ActiveProfileId = active.Id });
                var switched = await bridge.SwitchRouteAsync(config.Settings.Snapshot(), activation.SwitchMode);
                return new { config, switchResult = switched, bridge = bridge.Status };
            case "profiles.testHandshake":
                var profile = Find();
                if (profile.Protocol == ProxyProtocol.Direct) throw new JsonException();
                var probe = tester ?? new UpstreamHandshakeTester(new CompositeUpstreamConnector(secrets));
                var handshake = await probe.TestAsync(profile, IPEndPoint.TryParse(bridge.Status.Address ?? "", out var local) ? local : null, ct);
                Health?.Report(profile.Id, handshake.ErrorCode);
                return handshake;
            case "profiles.testTcp":
                var test = Find();
                if (test.Protocol == ProxyProtocol.Direct) throw new JsonException();
                return new { latencyMs = await LocalProxyScanner.TestTcpAsync(test.Host, test.Port, ct) };
            case "profiles.scanLocal":
                Empty(p); return await new LocalProxyScanner().ScanAsync(settings.Profiles, ct);
            case "legacy.preview": Empty(p); return previews = await importer.PreviewAsync(ct);
            case "legacy.import":
                var source = Args<BySource>("source").Source;
                var imported = previews.FirstOrDefault(v => v.Source == source && (v.Profile != null || v.CodexExePath != null))
                    ?? throw new JsonException();
                return await Publish(LegacyUpstreamImporter.Import(settings, imported));
            case "discovery.scan": Empty(p); return await ScanAsync(settings, ct);
            case "discovery.pickExecutable":
                Empty(p);
                picked = null;
                picked = await Desktop.PickAsync(ct).WaitAsync(ct);
                return new { path = picked };
            case "discovery.addCustom":
                var path = Args<ByPath>("path").Path;
                if (picked != path || !LocalExecutable.Valid(path)) throw new JsonException();
                picked = null;
                return await Change(s => s with { CustomInstallations = s.CustomInstallations.Append(path)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() });
            case "discovery.removeCustom":
                var drop = Args<ByPath>("path").Path;
                if (!settings.CustomInstallations.Contains(drop)) throw new JsonException();
                return await Change(s => s with { CustomInstallations = [.. s.CustomInstallations.Where(x => x != drop)] });
            case "launch.start":
            case "launch.startCli":
                if (bridge.IsBreakerTripped) throw new ProxyException(ErrorCode.YL3020);
                bool cli = request.Method == "launch.startCli";
                var start = cli ? Args<Cli>("mode") : null;
                var app = cli ? null : Args<Start>("mode");
                var mode = start?.Mode ?? app!.Mode;
                var launch = new LaunchOrchestrator(bridge, new ChildProcessLauncher(), secrets, sentinel);
                var target = start?.Target ?? app?.Target;
                var installs = (await ScanAsync(settings, ct)).Installations;
                var match = installs.FirstOrDefault(i => i.IsCli == cli &&
                    (target == null ? i.Vendor == AiVendor.Codex && (cli || i.PackageFamilyName != null) : target == (i.AppUserModelId ?? i.Executable)) &&
                    (cli ||
                        i.Capabilities.SupportsAliasLaunch || i.Capabilities.SupportsExeLaunch));
                return await launch.StartAsync(match ?? throw new FileNotFoundException(), mode, settings, ct, start?.WorkingDirectory);
            default: throw new MissingMethodException();
        }
    }

    private async Task<SettingsResult> SaveAsync(SaveProfile input, RelaySettings settings, CancellationToken ct)
    {
        if (input.Id == "direct") throw new JsonException();
        var item = new Profile(input.Id, input.Name, input.Protocol, input.Host, input.Port, input.Notes,
            input.AuthType, input.DnsMode);
        item.Validate();
        ProxyCredential? value = null;
        if (!input.ClearCredential && item.AuthType != ProxyAuthType.None)
        {
            var endpoint = item.ToRoute().Profile;
            if (!string.IsNullOrEmpty(input.Username) || !string.IsNullOrEmpty(input.Password))
            {
                if (string.IsNullOrEmpty(input.Username) || string.IsNullOrEmpty(input.Password) ||
                    (item.AuthType == ProxyAuthType.Basic && input.Username.Contains(':')) ||
                    (item.AuthType == ProxyAuthType.UsernamePassword &&
                        (Encoding.UTF8.GetByteCount(input.Username) > 255 || Encoding.UTF8.GetByteCount(input.Password) > 255)))
                    throw new JsonException();
                value = new(input.Username, input.Password) { Endpoint = endpoint };
            }
            else if (settings.Profiles.Any(p => p.Id == item.Id && p.HasCredential))
            {
                value = await secrets.GetAsync(item.Id, ct);
                if (value != null && value.Endpoint != endpoint) throw new JsonException();
            }
        }
        item = item with { HasCredential = value != null };
        var result = await PersistAsync(settings with { Profiles = [.. settings.Profiles.Where(o => o.Id != item.Id), item] },
            item.Id, value, ct);
        Health?.Reset(item.Id);
        await bridge.SwitchRouteAsync(result.Settings.Snapshot(), SwitchMode.Graceful);
        return result;
    }

    private async Task<SettingsResult> PersistAsync(RelaySettings settings, string id, ProxyCredential? value, CancellationToken ct)
    {
        settings.Validate();
        var previous = await secrets.GetAsync(id, ct);
        if (previous == value) return await Store.UpdateAsync(_ => settings, ct);
        Task Set(ProxyCredential? credential, CancellationToken token) => credential == null
            ? secrets.DeleteAsync(id, token) : secrets.SaveAsync(id, credential, token);
        await Set(value, ct);
        try { return await Store.UpdateAsync(_ => settings, ct); }
        catch
        {
            await Set(previous, CancellationToken.None);
            throw;
        }
    }
}
