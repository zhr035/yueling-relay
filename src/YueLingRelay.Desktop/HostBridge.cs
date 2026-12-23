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
    Task<string?> PickSaveJsonAsync(string suggestedFileName, CancellationToken token);
    Task<string?> PickOpenJsonAsync(CancellationToken token);
    Task HideAsync(CancellationToken token);
    void CreateShortcut();
    void OpenFolder(string path);
}

public sealed partial class HostBridge(IProxyBridge bridge, IInstallationDiscovery discovery, IEnvironmentInspector inspector,
    AtomicSettingsStore? store = null, IDesktopActions? desktop = null, LegacyUpstreamImporter? legacy = null,
    ICredentialStore? credentials = null, UpstreamHandshakeTester? tester = null, string? root = null,
    Func<Hotkeys, Task>? applyHotkeys = null, TransactionalEnvironmentRepairer? repairer = null,
    CageSentinel? sentinel = null, LocalAiUsageScanner? scanner = null, AppBridgePool? pool = null,
    IProcessLauncher? launcher = null, ReleaseUpdateChecker? updates = null,
    IpPurityChecker? purity = null, UpdateInstallerService? installer = null, Action? onUpdateLaunched = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public AtomicSettingsStore Store { get; } = store ?? new(root == null ? null : Path.Combine(root, "config"));
    private readonly LegacyUpstreamImporter importer = legacy ?? new();
    private readonly ICredentialStore secrets = credentials ?? new DpapiCredentialStore(
        Path.Combine(root ?? store?.DataRoot ?? AppDataRootResolver.DataRoot(), "secrets"));
    private readonly SemaphoreSlim operations = new(1, 1);
    private LegacyPreview[] previews = [];
    private string? picked;
    private IDesktopActions Desktop => desktop ?? throw new InvalidOperationException();

    private string Root => root ?? Store.DataRoot;
    private RedactingLogStore Logs => new(Path.Combine(Root, "logs"));
    private TransactionalEnvironmentRepairer Repairer => repairer ?? throw new NotSupportedException();
    private ProfileHealthTracker? Health => (bridge as LoopbackProxyBridge)?.Health;
    private volatile DiagnosticReport? latest;
    private RepairPreview[] preview = [];
    public bool HotkeyConflict { get; set; }

    private sealed record UiUpdatePreferences(Theme Theme, string Language, PersonaMode PersonaMode,
        bool MinimizeToTrayOnClose, Hotkeys? Hotkeys = null,
        string? BudgetCurrency = null, bool? OnboardingCompleted = null, AiVendor[]? ExcludedVendors = null);
    private sealed record PartialPreferences(Hotkeys? Hotkeys = null, string? BudgetCurrency = null,
        bool? OnboardingCompleted = null, AiVendor[]? ExcludedVendors = null);
    private sealed record Lifecycle(string Id, SubscriptionLifecycleState LifecycleState);
    private sealed record Diagnosis(string? Id = null, string? Vendor = null, string? AppKey = null,
        AiVendor[]? ExcludedVendors = null);
    private sealed record ExportOptions(bool ToBackupDir = false);
    private sealed record ImportOptions(string? Json = null, string? SourceName = null);
    private sealed record ImportToken(string Token);
    private sealed record RestoreOptions(string FileName);
    private ConfigBackupService? backups;
    private ConfigBackupService Backups => backups ??= new(Store, Root);
    private sealed record ApplyRepair(RepairPreview[] Selected, bool Confirmed);
    private sealed record UndoRepair(Guid TxId, bool Confirmed);
    private CageSentinel Cage => pool?.GlobalCage ?? sentinel ?? throw new NotSupportedException();
    private readonly SemaphoreSlim scanning = new(1, 1);
    private volatile AppInstallation[] discovered = [];
    public AppInstallation[] Discovered => discovered;
    private sealed record Reset(bool AcceptNewIp = false);
    private sealed record Multi(VendorRoute[] Targets);
    private sealed record Preset(string ProxyTargetId);

    private sealed record Toggle(bool Enabled);
    private sealed record Activate(string Id, SwitchMode SwitchMode = SwitchMode.Graceful);
    private sealed record ConnectionId(long Id, string? AppKey = null);
    private sealed record SaveProfile(string Id, string Name, ProxyProtocol Protocol, string Host, int Port, string Notes,
        ProxyAuthType AuthType = ProxyAuthType.None, DnsMode DnsMode = DnsMode.Remote, string? Username = null,
        string? Password = null, bool ClearCredential = false)
    {
        public override string ToString() => "[profile input]";
    }

    private sealed record ById(string Id);
    private sealed record ByPath(string Path);
    private sealed record Start(LaunchMode Mode, string? Target = null);
    private sealed record Cli(LaunchMode Mode, string? WorkingDirectory = null, string? Target = null,
        bool LocalProxyAuth = false);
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
            if (message.Length > 3200000) throw new JsonException();
            request = JsonSerializer.Deserialize<HostRpcRequest>(message, Json);
            if (request is not { Jsonrpc: "2.0", Method.Length: > 0, Id: > 0 }) throw new JsonException();
            if (request.Method != "config.importPreview" && Encoding.UTF8.GetByteCount(message) > 262144)
                throw new JsonException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(request.Method is "discovery.pickExecutable" or "config.exportBackup" or "config.importPreview" ? 180 : request.Method.StartsWith("launch.", StringComparison.Ordinal)
                || request.Method.StartsWith("channels.", StringComparison.Ordinal) || request.Method.StartsWith("cage.", StringComparison.Ordinal) || request.Method == "usage.scan" ? 110 :
                request.Method is "diagnostics.run" or "purity.check" or "updates.apply" ? 60 :
                request.Method == "updates.check" ? 30 : 15));
            var ct = deadline.Token;
            object value;
            if (request.Method is "system.checkUpdate" or "updates.check" or "updates.cancel" or "updates.status" or
                "purity.check" or "channels.panicTrip" or "cage.panicTrip" or "cage.status" or "usage.scan" or "diagnostics.run" or "bridge.connections" or "profiles.testHandshake" or "bridge.closeConnection" or "bridge.reconnectOld")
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
            if (request.Method is not ("updates.status" or "channels.list" or "cage.status" or "usage.scan" or "bridge.connections" or "bridge.status" or "settings.get" or "logs.recent" or "failover.health"))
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
        var scan = await discovery.ScanAsync(settings.ExcludedVendors, ct).WaitAsync(ct);
        var found = scan.Installations
            .Where(app => !settings.IsInstallationExcluded(app))
            .Concat(settings.CustomInstallations
                .Where(path => !settings.IsCustomPathExcluded(path))
                .Select(path =>
                {
                    var inferred = RelaySettings.InferVendorFromPath(path);
                    return new AppInstallation(InstallationKind.Custom, path, new(false, LocalExecutable.Valid(path)),
                        Vendor: inferred, DisplayName: Path.GetFileNameWithoutExtension(path));
                })).ToArray();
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
        string? ChannelKey()
        {
            if (p.ValueKind == JsonValueKind.Undefined) return null;
            var key = Args<ChannelTarget>().AppKey;
            if (key == null && p.TryGetProperty("appKey", out _)) throw new JsonException();
            return key;
        }
        switch (request.Method)
        {
            case "channels.panicTrip":
            case "channels.verifyNow":
            case "channels.pinCurrent":
            case "channels.resetBreaker":
            case "channels.reconnectOld":
                var reset = request.Method == "channels.resetBreaker" && p.ValueKind != JsonValueKind.Undefined
                    ? Args<ChannelReset>() : null;
                var laneKey = reset == null ? ChannelKey() : reset.AppKey;
                if (reset != null && laneKey == null && p.TryGetProperty("appKey", out _)) throw new JsonException();
                if (request.Method == "channels.reconnectOld")
                    return new { closed = await Pool.CloseOldConnectionsAsync(laneKey, ct), bridge = bridge.Status };
                if (request.Method == "channels.panicTrip")
                {
                    await Pool.PanicTripAsync(laneKey, ct);
                    Logs.Append($"guard.manualLock scope={laneKey ?? "global"} portStillListening=true");
                }
                else
                {
                    bool ok = request.Method switch
                    {
                        "channels.pinCurrent" => await Pool.PinLaneBaselineAsync(laneKey, ct),
                        "channels.resetBreaker" => await Pool.ResetLaneBreakerAsync(laneKey, reset?.AcceptNewIp ?? false, ct),
                        _ => await Pool.VerifyLaneAsync(laneKey, ct)
                    };
                    if (!ok)
                    {
                        bool locked = laneKey == null ? Pool.AnyTripped :
                            bridge.IsBreakerTripped || Pool.GetOrCreateLane(laneKey).Bridge.IsBreakerTripped;
                        if (!locked && laneKey != null &&
                            Pool.GetOrCreateLane(laneKey).Cage.Status.TripReason == CageTripReason.ProbeUnavailable)
                            throw new ProxyException(ErrorCode.YL3023);
                        throw new ProxyException(locked ? ErrorCode.YL3020 : ErrorCode.YL3021);
                    }
                }
                return laneKey == null ? Cage.Status : Pool.GetOrCreateLane(laneKey).Cage.Status;
            case "cage.status": Empty(p); return Cage.Status;
            case "cage.panicTrip": Empty(p);
                await (pool?.PanicTripAsync(ct: ct) ?? Cage.PanicTripAsync(ct));
                Logs.Append("guard.manualLock scope=global portStillListening=true");
                return Cage.Status;
            case "cage.verifyNow":
            case "cage.pinCurrent":
            case "cage.resetBreaker":
                bool passed;
                if (request.Method == "cage.resetBreaker")
                {
                    bool accept = p.ValueKind != JsonValueKind.Undefined && Args<Reset>().AcceptNewIp;
                    passed = await (pool?.ResetLaneBreakerAsync(acceptNewIp: accept, ct: ct) ?? Cage.VerifyAndResetAsync(accept, ct));
                }
                else
                {
                    Empty(p);
                    passed = request.Method == "cage.pinCurrent" ? await Cage.PinCurrentBaselineAsync(ct) : await Cage.VerifyNowAsync(ct);
                }
                if (!passed) throw new ProxyException(bridge.IsBreakerTripped ? ErrorCode.YL3020 :
                    Cage.Status.TripReason == CageTripReason.ProbeUnavailable ? ErrorCode.YL3023 : ErrorCode.YL3021);
                return Cage.Status;
            case "usage.scan":
                Empty(p);
                await scanning.WaitAsync(ct);
                try
                {
                    var workspace = (await Store.GetAsync(ct)).Settings;
                    return await (scanner ?? new()).ScanAsync(workspace.Subscriptions, ct,
                        workspace.UiPreferences.BudgetCurrency, workspace.ExcludedVendors);
                }
                finally { scanning.Release(); }
            case "bridge.connections":
                if (pool != null) return pool.GetCombinedConnectionsSnapshot(ChannelKey());
                Empty(p);
                return bridge.GetConnectionsSnapshot();
            case "bridge.reconnectOld":
                Empty(p);
                return new { closed = await (pool?.CloseOldConnectionsAsync(ct: ct) ?? bridge.CloseOldConnectionsAsync(ct)), bridge = bridge.Status };
            case "bridge.closeConnection":
                var connection = Args<ConnectionId>("id");
                if (p.TryGetProperty("appKey", out _) && (connection.AppKey == null || pool == null))
                    throw new JsonException();
                return new { closed = await (pool?.CloseConnectionAsync(connection.Id, connection.AppKey, ct) ?? bridge.CloseConnectionAsync(connection.Id, ct)), bridge = bridge.Status };
            case "bridge.toggle":
                var enableBridge = Args<Toggle>("enabled").Enabled;
                var priorBridgeAddress = bridge.Status.Address;
                if (enableBridge) await bridge.StartAsync(ct);
                else await bridge.StopAsync(ct);
                Logs.Append(enableBridge
                    ? $"bridge.toggle started global address={bridge.Status.Address ?? "none"}"
                    : $"bridge.toggle stopped global oldAddress={priorBridgeAddress ?? "none"} isolatedChannelsUnaffected=true");
                return bridge.Status;
            case "env.inspect": Empty(p); return await inspector.InspectAsync(ct).WaitAsync(ct);
            case "window.hideToTray": Empty(p); await Desktop.HideAsync(ct); return true;
            case "launch.createShortcut": Empty(p); Desktop.CreateShortcut(); return true;
            case "logs.recent": Empty(p); return Logs.Recent();
            case "updates.status": Empty(p); return Installer.Status;
            case "updates.cancel": Empty(p); return Installer.Cancel();
            case "updates.apply":
                var apply = p.ValueKind == JsonValueKind.Undefined ? new ApplyUpdate() : Args<ApplyUpdate>();
                return await Installer.ApplyUpdateAsync(apply.Silent, ct);
            case "shell.openUpdatesDir": Empty(p); return Installer.OpenDirectory(Desktop.OpenFolder);
            case "shell.openLogsDir":
            case "shell.openReportsDir":
                Empty(p);
                var folder = Path.Combine(Root, request.Method == "shell.openLogsDir" ? "logs" : "reports");
                using (AppDataRootResolver.PinDirectory(folder)) Desktop.OpenFolder(folder);
                return true;
            case "shell.openConfigDir":
                Empty(p);
                using (AppDataRootResolver.PinDirectory(Store.DirectoryPath)) Desktop.OpenFolder(Store.DirectoryPath);
                return true;
        }
        var result = await Store.GetAsync(ct);
        var settings = result.Settings;
        async Task<SettingsResult> Publish(RelaySettings next)
        {
            var saved = await Change(_ => next);
            await SyncAsync(saved.Settings);
            return saved;
        }
        Profile Find()
        {
            var id = Args<ById>("id").Id;
            return settings.Profiles.FirstOrDefault(item => item.Id == id) ?? throw new JsonException();
        }
        switch (request.Method)
        {
            case "channels.list":
                Empty(p);
                if (discovered.Length == 0) await ScanAsync(settings, ct);
                return ChannelStatuses(settings, ct);
            case "channels.save":
                var channel = Args<ClientChannelConfig>("appKey", "displayName", "vendor");
                return await SaveChannelAsync(settings, channel, SwitchMode.Graceful, ct);
            case "channels.activate":
                var select = Args<ChannelActivation>("appKey", "profileId", "switchMode");
                var prior = Channels(settings).SingleOrDefault(x => SameKey(x.AppKey, select.AppKey)) ?? throw new JsonException();
                return await SaveChannelAsync(settings, prior with { IsolateBridge = true, ProfileId = select.ProfileId },
                    select.SwitchMode, ct);
            case "channels.delete":
                var deleteKey = Args<ChannelTarget>("appKey").AppKey;
                if (!settings.ClientChannels.Any(x => SameKey(x.AppKey, deleteKey))) throw new JsonException();
                var bridges = Pool;
                var oldLaneAddress = bridges.FindLane(deleteKey!)?.Bridge.Status.Address;
                var remaining = await Change(s => s with
                {
                    ClientChannels = [.. s.ClientChannels.Where(x => !SameKey(x.AppKey, deleteKey))]
                });
                await bridges.SyncChannelAsync(remaining.Settings, deleteKey!, SwitchMode.Graceful);
                if (oldLaneAddress != null)
                    Logs.Append($"channels.release reason=delete oldAddress={oldLaneAddress}");
                return remaining;
            case "system.getVersionInfo": Empty(p); return VersionInfo.Current;
            case "purity.setApiKey":
                var secret = Args<PurityKey>();
                if (secret.Clear ? secret.ApiKey != null : string.IsNullOrWhiteSpace(secret.ApiKey) ||
                    secret.ApiKey.Length > 512 || secret.ApiKey.Any(char.IsControl)) throw new JsonException();
                return await PersistAsync(settings with { HasIpPurityApiKey = !secret.Clear }, Profile.PurityCredentialId,
                    secret.Clear ? null : new ProxyCredential("ipapi.is", secret.ApiKey!), ct);
            case "purity.check":
                return await CheckPurityAsync(settings, p.ValueKind == JsonValueKind.Undefined ? new() : Args<PurityTarget>(), ct);
            case "updates.savePreferences":
                var preferences = Args<UpdatePreferences>();
                preferences.Validate();
                return await Change(s => s with { UpdatePreferences = preferences });
            case "system.checkUpdate":
            case "updates.check":
                var check = p.ValueKind == JsonValueKind.Undefined ? new CheckUpdate() : Args<CheckUpdate>();
                return await Installer.CheckAsync(settings.UpdatePreferences with
                    { RouteMode = check.RouteMode ?? settings.UpdatePreferences.RouteMode }, UpdateEndpoint(), ct);
            case "updates.download":
                var download = p.ValueKind == JsonValueKind.Undefined ? new DownloadUpdate() : Args<DownloadUpdate>();
                ct.ThrowIfCancellationRequested();
                _ = Installer.DownloadAsync(settings.UpdatePreferences, UpdateEndpoint(), download.AssetKind);
                return Installer.Status;
            case "config.exportBackup":
                var options = p.ValueKind == JsonValueKind.Undefined ? new ExportOptions() : Args<ExportOptions>();
                string? destination;
                if (options.ToBackupDir) destination = Backups.ExportLocal(settings);
                else
                {
                    destination = await Desktop.PickSaveJsonAsync($"yueling-{DateTime.Now:yyyyMMdd-HHmmss}.json", ct);
                    if (destination != null)
                        Backups.WriteExportFile(destination, ConfigBackupService.Export(settings));
                }
                return new { path = destination, fileName = Path.GetFileName(destination), savedToDisk = destination != null };
            case "config.importPreview":
                var input = p.ValueKind == JsonValueKind.Undefined ? new ImportOptions() : Args<ImportOptions>();
                if (input.Json != null) return Backups.PreviewImport(input.Json, input.SourceName ?? "backup.json");
                var backupPath = await Desktop.PickOpenJsonAsync(ct);
                if (backupPath == null) return JsonSerializer.SerializeToElement<object?>(null);
                return Backups.PreviewImport(Backups.ReadImportFile(backupPath), Path.GetFileName(backupPath));
            case "config.importApply":
                var appliedBackup = await Backups.ApplyImportAsync(Args<ImportToken>("token").Token, ct);
                await SyncBackupAsync(appliedBackup.Config.Settings);
                return appliedBackup;
            case "config.listBackups": Empty(p); return Backups.ListBackups();
            case "config.restoreBackup":
                var restored = await Backups.RestoreBackupAsync(Args<RestoreOptions>("fileName").FileName, ct);
                await SyncBackupAsync(restored.Config.Settings);
                return new { restored.Config, previousBackupFile = restored.RollbackBackupFile };
            case "system.getBootstrap": Empty(p); return new { app = "YueLing Relay", version = VersionInfo.CurrentVersion, update = Installer.Latest, bridge = bridge.Status, config = result, hotkeyConflict = HotkeyConflict };
            case "settings.get": Empty(p); return result;
            case "settings.update":
                var ui = settings.UiPreferences;
                UiUpdatePreferences args;
                if (p.ValueKind == JsonValueKind.Object && !p.TryGetProperty("theme", out _))
                {
                    var patch = Args<PartialPreferences>();
                    if (patch == new PartialPreferences()) throw new JsonException();
                    args = new(ui.Theme, ui.Language, ui.PersonaMode, ui.MinimizeToTrayOnClose, patch.Hotkeys,
                        patch.BudgetCurrency, patch.OnboardingCompleted, patch.ExcludedVendors);
                }
                else args = Args<UiUpdatePreferences>("theme", "language", "personaMode", "minimizeToTrayOnClose");
                var updated = settings with
                {
                    UiPreferences = new(args.Theme, args.Language, args.PersonaMode,
                        args.MinimizeToTrayOnClose, args.BudgetCurrency ?? ui.BudgetCurrency,
                        args.OnboardingCompleted ?? ui.OnboardingCompleted),
                    Hotkeys = args.Hotkeys ?? settings.Hotkeys,
                    ExcludedVendors = args.ExcludedVendors ?? settings.ExcludedVendors
                };
                updated.Validate();
                if (args.Hotkeys == null)
                {
                    var savedPrefs = await Change(_ => updated);
                    if (args.ExcludedVendors != null)
                        discovered = [.. discovered.Where(app => !savedPrefs.Settings.IsInstallationExcluded(app))];
                    return savedPrefs;
                }
                if (applyHotkeys == null) throw new ProxyException(ErrorCode.YL4002);
                await applyHotkeys(updated.Hotkeys);
                try
                {
                    var saved = await Change(_ => updated);
                    if (args.ExcludedVendors != null)
                        discovered = [.. discovered.Where(app => !saved.Settings.IsInstallationExcluded(app))];
                    HotkeyConflict = false;
                    return saved;
                }
                catch { await applyHotkeys(settings.Hotkeys); throw; }
            case "cage.updatePolicy":
                var policy = Args<CagePolicy>("enabled");
                var guard = Cage;
                var policyResult = await Change(s => s with { CagePolicy = policy });
                if (pool != null)
                {
                    await SyncAsync(policyResult.Settings);
                    return policyResult;
                }
                guard.UpdatePolicy(policy);
                if (policy.Enabled)
                    await bridge.SwitchRouteAsync(policyResult.Settings.Snapshot(), SwitchMode.ReconnectOld);
                return policyResult;
            case "subscriptions.setLifecycle":
                var transition = Args<Lifecycle>("id", "lifecycleState");
                var priorPlan = settings.Subscriptions.SingleOrDefault(x => x.Id == transition.Id) ?? throw new JsonException();
                var changed = priorPlan with
                {
                    LifecycleState = transition.LifecycleState,
                    PausedAt = transition.LifecycleState == SubscriptionLifecycleState.Paused
                        ? priorPlan.PausedAt ?? DateOnly.FromDateTime(DateTime.Today) : null,
                    AutoRenew = transition.LifecycleState != SubscriptionLifecycleState.CanceledUntilExpiry && priorPlan.AutoRenew
                };
                return await Change(s => s with { Subscriptions = [.. s.Subscriptions.Select(x => x == priorPlan ? changed : x)] });
            case "subscriptions.save":
                var plan = Args<SubscriptionPlan>("id", "vendor", "name", "planTier", "billingCycle", "renewalDate");
                if (settings.Subscriptions.FirstOrDefault(x => x.Id == plan.Id) is { } previous)
                {
                    // A v2.0 editor does not send lifecycle or pricing overrides.
                    bool Has(string key) => p.TryGetProperty(key, out _);
                    plan = plan with
                    {
                        LifecycleState = Has("lifecycleState") ? plan.LifecycleState : previous.LifecycleState,
                        PausedAt = Has("pausedAt") || Has("lifecycleState") && plan.LifecycleState != SubscriptionLifecycleState.Paused
                            ? plan.PausedAt : previous.PausedAt,
                        IsStudentOrPromo = Has("isStudentOrPromo") ? plan.IsStudentOrPromo : previous.IsStudentOrPromo,
                        DiscountLabel = Has("discountLabel") ? plan.DiscountLabel : previous.DiscountLabel,
                        PromoEndsOn = Has("promoEndsOn") ? plan.PromoEndsOn : previous.PromoEndsOn,
                        NextRenewalPrice = Has("nextRenewalPrice") ? plan.NextRenewalPrice : previous.NextRenewalPrice,
                        ExchangeRateToBase = Has("exchangeRateToBase") ? plan.ExchangeRateToBase : previous.ExchangeRateToBase
                    };
                }
                if (plan.LifecycleState == SubscriptionLifecycleState.CanceledUntilExpiry) plan = plan with { AutoRenew = false };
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
                if (targets.Any(t => settings.IsVendorExcluded(t.Vendor))) throw new ProxyException(ErrorCode.YL3016);
                return await Publish(settings with { Rules = RoutingRulePresets.CreateMultiAiPreset(targets) });
            case "rules.previewSupplement":
                Empty(p);
                return RoutingRulePresets.PreviewMissingEssentialRules(settings);
            case "rules.applySupplement":
                Empty(p);
                return await Publish(RoutingRulePresets.ApplyMissingEssentialRules(settings));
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
                var diagnosis = Args<Diagnosis>();
                AiVendor[] excluded = [.. settings.ExcludedVendors.Concat(diagnosis.ExcludedVendors ?? []).Distinct()];
                if (excluded.Any(v => !Enum.IsDefined(v) || v == AiVendor.Custom)) throw new JsonException();
                var status = bridge.Status;
                if (diagnosis.AppKey != null && !SameKey("global", diagnosis.AppKey))
                {
                    var lane = Channels(settings).FirstOrDefault(x => SameKey(x.AppKey, diagnosis.AppKey)) ?? throw new JsonException();
                    if (excluded.Contains(lane.Vendor)) throw new JsonException();
                    if (lane.IsolateBridge) status = Pool.GetOrCreateLane(lane.AppKey).Bridge.Status;
                }
                var profileId = diagnosis.AppKey == null ? diagnosis.Id : status.ActiveProfileId;
                var node = settings.Profiles.FirstOrDefault(x => x.Id == profileId) ?? throw new JsonException();
                AiVendor[]? vendors = diagnosis.Vendor switch
                {
                    null when excluded.Contains(AiVendor.Codex) => null,
                    null => [AiVendor.Codex],
                    "All" => null,
                    var vendor when Enum.TryParse<AiVendor>(vendor, out var v) && v.ToString() == vendor => [v],
                    _ => throw new JsonException()
                };
                var doctor = new NetworkDoctor(new ConfiguredCredentials(Store, secrets), inspector);
                var diagnostics = await doctor.RunForVendorsAsync(node, status, vendors, ct, excluded);
                return latest = diagnostics with { AppKey = diagnosis.AppKey };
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
                    ClientChannels = [.. settings.ClientChannels.Select(x => x.ProfileId == remove.Id ? x with { ProfileId = null } : x)],
                    ActiveProfileId = settings.ActiveProfileId == remove.Id ? "direct" : settings.ActiveProfileId },
                    remove.Id, null, ct);
                if (pool != null) pool.ResetHealth(remove.Id); else Health?.Reset(remove.Id);
                await SyncAsync(deleted.Settings);
                return deleted;
            case "profiles.activate":
                var activation = Args<Activate>("id");
                var active = settings.Profiles.SingleOrDefault(x => x.Id == activation.Id) ?? throw new JsonException();
                if (!Enum.IsDefined(activation.SwitchMode)) throw new JsonException();
                var config = await Change(s => s with { ActiveProfileId = active.Id });
                var switched = await SyncAsync(config.Settings, activation.SwitchMode);
                return new { config, switchResult = switched, bridge = bridge.Status };
            case "profiles.testHandshake":
                var profile = Find();
                if (profile.Protocol == ProxyProtocol.Direct) throw new JsonException();
                var probe = tester ?? new UpstreamHandshakeTester(new CompositeUpstreamConnector(new ConfiguredCredentials(Store, secrets)));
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
                if (picked != path) throw new JsonException();
                if (settings.IsCustomPathExcluded(path)) { picked = null; throw new ProxyException(ErrorCode.YL3016); }
                if (!LocalExecutable.Valid(path)) throw new JsonException();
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
                var target = start?.Target ?? app?.Target;
                if ((target == null && settings.IsVendorExcluded(AiVendor.Codex)) ||
                    (target != null && settings.IsCustomPathExcluded(target)))
                    throw new ProxyException(ErrorCode.YL3016);
                var installs = (await ScanAsync(settings, ct)).Installations;
                var match = installs.FirstOrDefault(i => i.IsCli == cli &&
                    (target == null ? i.Vendor == AiVendor.Codex && (cli || i.PackageFamilyName != null) : target == (i.AppUserModelId ?? i.Executable)) &&
                    (cli ||
                        i.Capabilities.SupportsAliasLaunch || i.Capabilities.SupportsExeLaunch));
                return await LaunchAsync(match ?? throw new FileNotFoundException(), mode, settings, ct,
                    start?.WorkingDirectory, start?.LocalProxyAuth == true);
            default: throw new MissingMethodException();
        }
    }

    // Once persisted, finish revocation even if the RPC deadline expires.
    private Task<SwitchResult> SyncBackupAsync(RelaySettings settings) =>
        pool?.SyncBackupAsync(settings) ?? SyncAsync(settings);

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
        if (pool != null) pool.ResetHealth(item.Id); else Health?.Reset(item.Id);
        await SyncAsync(result.Settings);
        return result;
    }

    private async Task<SettingsResult> PersistAsync(RelaySettings settings, string id, ProxyCredential? value, CancellationToken ct)
    {
        settings.Validate();
        var previous = await secrets.GetAsync(id, ct);
        if (previous == value) return await Store.UpdateAsync(_ => settings, ct);
        async Task Set(ProxyCredential? credential, CancellationToken token)
        {
            if (credential == null) await secrets.DeleteAsync(id, token);
            else await secrets.SaveAsync(id, credential, token);
            if (id != Profile.PurityCredentialId) pool?.CredentialChanged(id);
        }
        await Set(value, ct);
        try { return await Store.UpdateAsync(_ => settings, ct); }
        catch
        {
            await Set(previous, CancellationToken.None);
            throw;
        }
    }
}


// An imported profile ID must never grant access to a previously stored credential.
internal sealed class ConfiguredCredentials(AtomicSettingsStore store, ICredentialProvider credentials) : ICredentialProvider
{
    public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct = default) =>
        store.Current.Profiles.Any(p => p.Id == profileId && p.HasCredential)
            ? credentials.GetAsync(profileId, ct) : Task.FromResult<ProxyCredential?>(null);
}
