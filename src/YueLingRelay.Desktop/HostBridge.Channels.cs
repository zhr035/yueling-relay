using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

namespace YueLingRelay.Desktop;

public sealed partial class HostBridge
{
    private sealed record ChannelTarget(string? AppKey = null);
    private sealed record ChannelReset(string? AppKey = null, bool AcceptNewIp = false);
    private sealed record ChannelActivation(string AppKey, string? ProfileId, SwitchMode SwitchMode);
    private readonly ManagedProcessTracker tracker = new();
    private AppBridgePool Pool => pool ?? throw new NotSupportedException();

    private static bool SameKey(string key, string? other) => key.Equals(other, StringComparison.OrdinalIgnoreCase);

    private Task<SwitchResult> SyncAsync(RelaySettings settings, SwitchMode mode = SwitchMode.Graceful) =>
        pool?.SyncSettingsAsync(settings, mode) ?? bridge.SwitchRouteAsync(settings.Snapshot(), mode);

    private IEnumerable<ClientChannelConfig> Channels(RelaySettings settings) =>
        settings.ClientChannels.Concat(discovered.Select(app => new ClientChannelConfig(app.AppKey,
            app.DisplayName ?? app.Vendor.ToString(), app.Vendor, IsolateBridge: false)))
            .Where(x => !settings.IsChannelExcluded(x))
            .DistinctBy(x => x.AppKey, StringComparer.OrdinalIgnoreCase);

    public bool HasTrackedBridgeLaunches => tracker.HasTrackedBridgeLaunches;

    public Task<ManagedClientDependency[]> GetRunningDependentClientsAsync(CancellationToken ct = default) =>
        Task.Run(() => tracker.GetRunningDependentClients(discovered, ct), ct);

    private AppChannelStatus[] ChannelStatuses(RelaySettings settings, CancellationToken ct)
    {
        var running = tracker.InspectAll(discovered, ct);
        return [.. Channels(settings).Select(x => ChannelStatus(settings, x, running.GetValueOrDefault(x.AppKey)))];
    }

    private AppChannelStatus ChannelStatus(RelaySettings settings, ClientChannelConfig config, RunningProcessStatus? running)
    {
        var lane = Pool.FindLane(config.IsolateBridge ? config.AppKey : "global");
        bool managed = running?.ManagedPids.Length > 0, external = running?.ExternalPids.Length > 0;
        var launch = tracker.Last(config.AppKey);
        var status = lane?.Bridge.Status;
        var cage = lane?.Cage.Status;
        var global = Pool.GlobalCage.Status;
        bool tripped = global.State == CageState.Tripped || Pool.GlobalBridge.IsBreakerTripped ||
            lane?.Bridge.IsBreakerTripped == true;
        var protection = ManagedProcessTracker.EvaluateProtection(launch, managed, external, status?.Address, cage,
            tripped, config.IsolateBridge, status);
        if (global.State == CageState.Tripped) cage = global;
        var route = settings.Profiles.Single(x => x.Id == (config.ProfileId ?? settings.ActiveProfileId));
        var effectiveSnapshot = settings.SnapshotFor(config);
        int effectiveRulesCount = status?.Address != null ? status.EnabledRules : effectiveSnapshot.Rules.Count(r => r.Enabled);
        bool effectiveGlobalRules = !config.IsolateBridge || config.UseGlobalRules;
        bool stalePort = ManagedProcessTracker.IsStaleListenerPort(launch, managed, status);
        var app = discovered.FirstOrDefault(x => SameKey(x.AppKey, config.AppKey));
        bool explicitProxyArg = app != null && LaunchOrchestrator.SupportsExplicitProxyArgument(app);
        return new(config.AppKey, config.DisplayName, config.Vendor, config.IsolateBridge,
            config.ProfileId, config.UseGlobalRules, status?.ActiveProfileId ?? route.Id,
            status?.ActiveProfileName ?? route.Name, status?.ActiveProtocol ?? route.Protocol,
            status?.Address, status?.BindingState ?? BindingState.Unbound, status?.Generation ?? 0,
            status?.ActiveTunnels ?? 0, status?.OldGenerationTunnels ?? 0, status?.TotalConnections ?? 0,
            status?.BytesSent ?? 0, status?.BytesReceived ?? 0, status?.LastErrorCode,
            protection.Level, protection.Reason,
            cage?.State ?? (settings.CagePolicy.Enabled && config.CageGuardEnabled ? CageState.Armed : CageState.Disabled),
            cage?.TripReason ?? CageTripReason.None, cage?.LastCheck, managed, external,
            managed ? launch?.Pid : null, launch?.StartedAtUtc, status?.EstablishedTunnels ?? 0,
            ExitVerified: cage?.State == CageState.Clear && !tripped,
            ChannelTrafficObserved: launch?.HasObservedTraffic(config.IsolateBridge, status) == true,
            ProcessIdentityConfirmed: false, LocalProxyAuthActive: status?.LocalProxyAuthActive == true,
            EffectiveRulesCount: effectiveRulesCount, EffectiveGlobalRules: effectiveGlobalRules,
            LaunchedBridgeAddress: launch?.LaneAddress, StaleListenerPort: stalePort,
            ExplicitProxyArgSupported: explicitProxyArg);
    }

    private async Task<object> SaveChannelAsync(RelaySettings settings, ClientChannelConfig channel,
        SwitchMode mode, CancellationToken ct)
    {
        channel.Validate();
        if (settings.IsChannelExcluded(channel)) throw new ProxyException(ErrorCode.YL3016);
        // A shared listener cannot enforce separate routes or selectively disable its guard.
        if (!channel.IsolateBridge && (channel.ProfileId != null || !channel.CageGuardEnabled))
            throw new JsonException();
        var bridges = Pool;
        var priorIsolatedAddress = !channel.IsolateBridge ? bridges.FindLane(channel.AppKey)?.Bridge.Status.Address : null;
        var config = await Store.UpdateAsync(_ => settings with
        {
            ClientChannels = [.. settings.ClientChannels.Where(x => !SameKey(x.AppKey, channel.AppKey)), channel]
        }, ct);
        await bridges.SyncChannelAsync(config.Settings, channel.AppKey, mode);
        if (priorIsolatedAddress != null)
            Logs.Append($"channels.release reason=disableIsolation oldAddress={priorIsolatedAddress}");
        var app = discovered.FirstOrDefault(x => SameKey(x.AppKey, channel.AppKey));
        var running = app == null ? null : tracker.Inspect(app, ct);
        return new { config, status = ChannelStatus(config.Settings, channel, running) };
    }

    private async Task<LaunchOutcome> LaunchAsync(AppInstallation app, LaunchMode mode, RelaySettings settings,
        CancellationToken ct, string? workingDirectory, bool localProxyAuth)
    {
        if (settings.IsInstallationExcluded(app)) throw new ProxyException(ErrorCode.YL3016);
        var channel = settings.ClientChannels.SingleOrDefault(x => SameKey(x.AppKey, app.AppKey));
        var lane = channel is { IsolateBridge: true } ? Pool.GetOrCreateLane(channel.AppKey) : null;
        if (lane != null)
        {
            settings = settings with
            {
                ActiveProfileId = channel!.ProfileId ?? settings.ActiveProfileId,
                Rules = settings.SnapshotFor(channel).Rules,
                CagePolicy = lane.Cage.Policy
            };
            if (mode == LaunchMode.BridgeDirect && channel.ProfileId != null) mode = LaunchMode.BridgeProxy;
        }
        var launch = new LaunchOrchestrator(lane?.Bridge ?? bridge, launcher ?? new ChildProcessLauncher(), secrets,
            lane?.Cage ?? pool?.GlobalCage ?? sentinel, tracker, routePrepared: lane != null, isolated: lane != null);
        return await launch.StartAsync(app, mode, settings, ct, workingDirectory, localProxyAuth);
    }
}
