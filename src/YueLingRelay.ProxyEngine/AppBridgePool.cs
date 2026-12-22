using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class AppBridgePool : IAsyncDisposable
{
    public sealed record Lane(LoopbackProxyBridge Bridge, CageSentinel Cage) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await Cage.DisposeAsync(); }
            finally { await Bridge.DisposeAsync(); }
        }
    }

    private readonly Lock sync = new();
    private readonly Dictionary<string, Lane> lanes = new(StringComparer.OrdinalIgnoreCase);
    private readonly IUpstreamConnector connector;
    private readonly SharedEgressProbe probe;
    private readonly ISystemEventSource? events;
    private readonly Lane global;
    private readonly ProcessConnectionBudget budget;
    private RelaySettings current = RelaySettings.Default;
    private bool disposed;
    private long panicRevision;
    public LoopbackProxyBridge GlobalBridge => global.Bridge;
    public CageSentinel GlobalCage => global.Cage;
    public bool AnyTripped => Select(null).Any(l => l.Bridge.IsBreakerTripped);
    public event Action<CageEvent>? Alert;

    public AppBridgePool(IUpstreamConnector? connector = null, IEgressProbe? probe = null, ISystemEventSource? events = null)
        : this(new ConnectionLimits(), connector, probe, events) { }

    internal AppBridgePool(ConnectionLimits limits, IUpstreamConnector? connector = null,
        IEgressProbe? probe = null, ISystemEventSource? events = null)
    {
        budget = new(limits);
        this.connector = connector ?? new CompositeUpstreamConnector();
        this.probe = SharedEgressProbe.For(probe ?? new HttpEgressProbe(this.connector));
        this.events = events;
        global = Create(null);
        if (events != null)
        {
            events.SystemResumed += Resume;
            events.NetworkChanged += Network;
        }
    }

    private void Resume() => InvalidateNetwork(CageTripReason.SystemResumed);
    private void Network() => InvalidateNetwork(CageTripReason.NetworkChanged);

    private void InvalidateNetwork(CageTripReason reason)
    {
        lock (sync)
        {
            if (disposed) return;
            probe.NetworkChanged();
            foreach (var lane in Select(null)) lane.Cage.Invalidate(reason);
        }
    }

    private CagePolicy Policy(ClientChannelConfig? channel) => channel is { CageGuardEnabled: false }
        ? current.CagePolicy with { Enabled = false } : current.CagePolicy;

    private Lane Create(ClientChannelConfig? channel)
    {
        var store = new RouteSnapshotStore();
        store.Exchange(current.SnapshotFor(channel) with { Generation = 1 });
        var bridge = new LoopbackProxyBridge(store, connector, channel?.AppKey ?? "global", channel?.DisplayName ?? "Shared Bridge")
        {
            Capacity = new(budget)
        };
        var cage = new CageSentinel(bridge, probe, Policy(channel));
        cage.Alert += item => Alert?.Invoke(item);
        return new(bridge, cage);
    }

    public LoopbackProxyBridge CreateTemporaryBridge(RouteSnapshot route, IUpstreamConnector? customConnector = null)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return GlobalBridge.CreateTemporaryBridge(route, customConnector);
        }
    }

    public Lane GetOrCreateLane(string appKey)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (string.Equals(appKey, "global", StringComparison.OrdinalIgnoreCase)) return global;
            if (lanes.TryGetValue(appKey, out var lane)) return lane;
            var config = current.ClientChannels.SingleOrDefault(x => x.AppKey.Equals(appKey, StringComparison.OrdinalIgnoreCase));
            if (config is not { IsolateBridge: true }) throw new ArgumentException("Expected isolated channel");
            lane = Create(config);
            lanes.Add(appKey, lane);
            if (GlobalBridge.IsBreakerTripped) _ = lane.Cage.PanicTripAsync();
            return lane;
        }
    }

    public Lane? FindLane(string appKey)
    {
        lock (sync) return appKey.Equals("global", StringComparison.OrdinalIgnoreCase) ? global : lanes.GetValueOrDefault(appKey);
    }

    private Lane[] Select(string? appKey)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return appKey == null ? [global, .. lanes.Values] : [GetOrCreateLane(appKey)];
        }
    }

    public Task<SwitchResult> SwitchLaneRouteAsync(string appKey, RouteSnapshot next, SwitchMode mode,
        CancellationToken ct = default) => GetOrCreateLane(appKey).Bridge.SwitchRouteAsync(next, mode, ct);

    // Only enabled rules and their reachable nodes affect a live tunnel.
    private static bool SameRoute(RouteSnapshot a, RouteSnapshot b)
    {
        static bool SameNode(RouteSnapshot x, RouteSnapshot y) => x.ProfileId == y.ProfileId &&
            x.Profile == y.Profile && x.AuthType == y.AuthType && x.DnsMode == y.DnsMode &&
            x.HasCredential == y.HasCredential;
        if (!SameNode(a, b)) return false;
        var rules = a.Rules.Where(r => r.Enabled).ToArray();
        static (YueLingRelay.Core.MatchType, string, RuleAction, string?) Decision(RoutingRule rule) =>
            (rule.MatchType, rule.Pattern, rule.Action, rule.TargetId);
        if (!rules.Select(Decision).SequenceEqual(b.Rules.Where(r => r.Enabled).Select(Decision))) return false;
        var nodes = new HashSet<string>();
        foreach (var rule in rules)
        {
            if (rule.Action == RuleAction.Profile) nodes.Add(rule.TargetId!);
            if (rule.Action != RuleAction.FailoverGroup) continue;
            var x = a.FailoverGroups.Single(g => g.Id == rule.TargetId);
            var y = b.FailoverGroups.Single(g => g.Id == rule.TargetId);
            if (x.AllowDirectFallback != y.AllowDirectFallback ||
                !x.ProfileIds.SequenceEqual(y.ProfileIds)) return false;
            nodes.UnionWith(x.ProfileIds);
        }
        return nodes.All(id => SameNode(a.Profiles.Single(p => p.Id == id).ToRoute(),
            b.Profiles.Single(p => p.Id == id).ToRoute()));
    }

    private static bool SamePolicy(CagePolicy a, CagePolicy b) =>
        a.AllowedCountries.SequenceEqual(b.AllowedCountries) && a.BlockedCountries.SequenceEqual(b.BlockedCountries) &&
        (a with { AllowedCountries = b.AllowedCountries, BlockedCountries = b.BlockedCountries }) == b;

    public Task<SwitchResult> SyncSettingsAsync(RelaySettings settings, SwitchMode globalMode,
        CancellationToken ct = default) => SyncAsync(settings, globalMode, null, ct, replacing: false);

    // A sanitized replacement can retain every visible field of an authenticated node.
    public Task<SwitchResult> SyncBackupAsync(RelaySettings settings) =>
        SyncAsync(settings, SwitchMode.Graceful, null, CancellationToken.None, replacing: true);

    // Editing a channel must not restore the configured route on any other live listener.
    public Task SyncChannelAsync(RelaySettings settings, string appKey, SwitchMode mode,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appKey);
        return SyncAsync(settings, mode, appKey, ct, replacing: false);
    }

    private HashSet<string> CredentialChanges(RelaySettings next, bool replacing)
    {
        var previous = current.Profiles.ToDictionary(p => p.Id);
        HashSet<string> changed = [];
        foreach (var node in next.Profiles)
        {
            if (!previous.Remove(node.Id, out var old) ||
                old.HasCredential != node.HasCredential || old.AuthType != node.AuthType ||
                node.AuthType != ProxyAuthType.None && (replacing || old.ToRoute().Profile != node.ToRoute().Profile))
                changed.Add(node.Id);
        }
        changed.UnionWith(previous.Keys);
        return changed;
    }

    private async Task<SwitchResult> SyncAsync(RelaySettings settings, SwitchMode globalMode,
        string? only, CancellationToken ct, bool replacing)
    {
        settings.Validate();
        List<Task> pending = [];
        Task<SwitchResult> Apply(Lane lane, ClientChannelConfig? config, bool revoked)
        {
            var policy = Policy(config);
            if (!SamePolicy(lane.Cage.Policy, policy)) lane.Cage.UpdatePolicy(policy);
            var bridge = lane.Bridge;
            if (config != null) bridge.Registry.AppName = config.DisplayName;
            var next = settings.SnapshotFor(config);
            return bridge.Registry.SwitchAsync(next, globalMode, CancellationToken.None, revoked ? null : SameRoute);
        }

        Task<SwitchResult> result;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ct.ThrowIfCancellationRequested();
            var changed = CredentialChanges(settings, replacing);
            var revoked = InvalidateCredentials(changed);
            current = settings;
            var status = global.Bridge.Status;
            bool revokeGlobal = revoked.Contains(global);
            result = only == null || revokeGlobal
                ? Apply(global, null, revokeGlobal)
                : Task.FromResult(new SwitchResult(status.Generation, status.ActiveProfileId, status.OldGenerationTunnels, 0));
            pending.Add(result);
            foreach (var (key, lane) in lanes.ToArray())
            {
                bool revokeLane = revoked.Contains(lane);
                if (only != null && !only.Equals(key, StringComparison.OrdinalIgnoreCase) && !revokeLane) continue;
                var config = settings.ClientChannels.SingleOrDefault(x => x.AppKey.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (config is { IsolateBridge: true }) pending.Add(Apply(lane, config, revokeLane));
                else
                {
                    lanes.Remove(key);
                    pending.Add(lane.DisposeAsync().AsTask());
                }
            }
        }
        await Task.WhenAll(pending);
        return await result;
    }

    public BridgeConnectionsSnapshot GetCombinedConnectionsSnapshot(string? appKey = null)
    {
        var snapshots = Select(appKey).Select(lane => lane.Bridge.GetConnectionsSnapshot()).ToArray();
        if (snapshots.Length == 1) return snapshots[0];
        return new(snapshots[0].CurrentGeneration, snapshots.Sum(x => x.ActiveCount),
            snapshots.Sum(x => x.OldGenerationCount), snapshots.Sum(x => x.TotalBytesSent), snapshots.Sum(x => x.TotalBytesReceived),
            [.. snapshots.SelectMany(x => x.Active).OrderByDescending(x => x.StartedAtUtc)],
            [.. snapshots.SelectMany(x => x.Recent).OrderByDescending(x => x.EndedAtUtc)]);
    }

    public async Task<bool> CloseConnectionAsync(long connectionId, string? appKey = null, CancellationToken ct = default) =>
        (await Task.WhenAll(Select(appKey).Select(l => l.Bridge.CloseConnectionAsync(connectionId, ct)))).Any(x => x);

    public async Task<int> CloseOldConnectionsAsync(string? appKey = null, CancellationToken ct = default) =>
        (await Task.WhenAll(Select(appKey).Select(l => l.Bridge.CloseOldConnectionsAsync(ct)))).Sum();

    public Task PanicTripAsync(string? appKey = null, CancellationToken ct = default)
    {
        lock (sync)
        {
            var targets = Select(appKey);
            panicRevision++;
            return Task.WhenAll(targets.Select(l => l.Cage.PanicTripAsync(ct)));
        }
    }

    public Task<bool> VerifyLaneAsync(string? appKey = null, CancellationToken ct = default) =>
        CheckAsync(appKey, c => c.VerifyNowAsync(ct));

    public Task<bool> PinLaneBaselineAsync(string? appKey = null, CancellationToken ct = default) =>
        CheckAsync(appKey, c => c.PinCurrentBaselineAsync(ct));

    public async Task<bool> ResetLaneBreakerAsync(string? appKey = null, bool acceptNewIp = false,
        CancellationToken ct = default)
    {
        // A failed global recheck must not reopen any listener locked by the global panic.
        long revision;
        Task<bool>? first = null;
        lock (sync)
        {
            revision = panicRevision;
            if (appKey == null || appKey.Equals("global", StringComparison.OrdinalIgnoreCase))
                first = GlobalCage.VerifyAndResetAsync(acceptNewIp, ct);
            else if (GlobalBridge.IsBreakerTripped) return false;
        }
        if (first != null && !await first) return false;
        Task<bool>[] checks;
        lock (sync)
        {
            if (panicRevision != revision || GlobalBridge.IsBreakerTripped) return false;
            checks = Select(appKey).Where(l => l != global)
                .Select(l => l.Cage.VerifyAndResetAsync(acceptNewIp, ct)).ToArray();
        }
        return (await Task.WhenAll(checks)).All(ok => ok);
    }

    private async Task<bool> CheckAsync(string? key, Func<CageSentinel, Task<bool>> check) =>
        (await Task.WhenAll(Select(key).Select(l => check(l.Cage)))).All(ok => ok);

    public void CredentialChanged(string profileId)
    {
        lock (sync) InvalidateCredentials([profileId]);
    }

    private HashSet<Lane> InvalidateCredentials(HashSet<string> changed)
    {
        HashSet<Lane> revoked = [];
        if (changed.Count == 0) return revoked;
        probe.CredentialChanged();
        foreach (var lane in Select(null))
        {
            if (lane.Cage.CredentialChanged(changed)) revoked.Add(lane);
            foreach (var id in changed) lane.Bridge.Health.Reset(id);
        }
        return revoked;
    }

    public void ResetHealth(string id)
    {
        foreach (var lane in Select(null)) lane.Bridge.Health.Reset(id);
    }

    public async ValueTask DisposeAsync()
    {
        Lane[] snapshot;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            snapshot = [global, .. lanes.Values];
            lanes.Clear();
        }
        if (events != null)
        {
            events.SystemResumed -= Resume;
            events.NetworkChanged -= Network;
        }
        await Task.WhenAll(snapshot.Select(l => l.DisposeAsync().AsTask()));
    }
}
