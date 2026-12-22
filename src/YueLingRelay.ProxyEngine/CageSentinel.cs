using System.Diagnostics;
using System.Net;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class CageSentinel : ICageGuard, IAsyncDisposable
{
    private readonly LoopbackProxyBridge bridge;
    private readonly IEgressProbe probe;
    private readonly Lock sync = new();
    private readonly SemaphoreSlim checks = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task worker;
    private readonly ISystemEventSource? events;
    private readonly SemaphoreSlim wake = new(0, 1);
    private CancellationTokenSource? activeCheck;
    private bool disposed;
    private CageTripReason invalidated;
    private readonly Dictionary<string, EgressIdentity> baselines = [];
    private long revision;
    private long lastCheckedGeneration = -1;
    private long lastCheckedListener = -1;
    private DateTimeOffset nextCheck;
    private long recheckAfter;
    private volatile CagePolicy policy = new();
    private volatile CageStatus status = new(CageState.Disabled, CageTripReason.None, null, null, 0, 0, null, []);
    public CageStatus Status
    {
        get
        {
            var snapshot = status;
            return snapshot.State == CageState.Clear && bridge.Registry.NeedsApproval
                ? snapshot with { State = CageState.Armed } : snapshot;
        }
    }
    public CagePolicy Policy => policy;
    public event Action<CageEvent>? Alert;

    public CageSentinel(LoopbackProxyBridge bridge, IEgressProbe probe, CagePolicy? initial = null, ISystemEventSource? events = null)
    {
        this.bridge = bridge;
        this.probe = probe;
        UpdatePolicy(initial ?? new());
        this.events = events;
        if (events != null)
        {
            events.SystemResumed += Resume;
            events.NetworkChanged += Network;
        }
        worker = Task.Run(() => PollAsync(lifetime.Token));
    }

    private void Resume() => Invalidate(CageTripReason.SystemResumed);
    private void Network() => Invalidate(CageTripReason.NetworkChanged);

    private void Invalidate(CageTripReason reason)
    {
        lock (sync)
        {
            if (disposed) return;
            bridge.Registry.InvalidateApproval();
            revision++;
            // Only automatic probes wait for a quiet period. Never defer revocation.
            recheckAfter = Environment.TickCount64 + 200;
            nextCheck = default;
            if (!bridge.IsBreakerTripped && policy.Enabled)
            {
                invalidated = reason;
                status = status with { State = CageState.Armed, TripReason = reason };
            }
            Record(reason, status.Baseline, null, 0);
            if (activeCheck != null)
                _ = activeCheck.CancelAsync().ContinueWith(t =>
                    Trace.TraceError("Probe cancellation: {0}", t.Exception!.GetType().Name),
                    TaskContinuationOptions.OnlyOnFaulted);
            if (wake.CurrentCount == 0) wake.Release();
        }
    }

    public void UpdatePolicy(CagePolicy next)
    {
        next.Validate();
        lock (sync)
        {
            revision++;
            nextCheck = default;
            policy = next;
            if (!next.Enabled) invalidated = CageTripReason.None;
            bridge.Registry.Guard(next.Enabled, next.RejectDirectLeak);
            if (!bridge.IsBreakerTripped)
                status = status with { State = next.Enabled ? CageState.Armed : CageState.Disabled, TripReason = invalidated };
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        int delay = 500;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await wake.WaitAsync(delay, ct);
                delay = 500;
                var current = bridge.Status;
                if (!policy.Enabled || bridge.IsBreakerTripped || current.BindingState == BindingState.Failed) continue;
                lock (sync)
                {
                    if (current.Address == null && (invalidated == CageTripReason.None || status.LastCheck == null))
                    {
                        lastCheckedGeneration = -1;
                        continue;
                    }
                    long remaining = recheckAfter - Environment.TickCount64;
                    if (remaining > 0)
                    {
                        delay = (int)Math.Min(remaining, 500);
                        continue;
                    }
                    if (checks.CurrentCount == 0 ||
                        current.Generation == lastCheckedGeneration &&
                        bridge.Registry.ListenerRevision == lastCheckedListener &&
                        !(status.State == CageState.Clear && bridge.Registry.NeedsApproval) &&
                        DateTimeOffset.UtcNow < nextCheck) continue;
                }
                await CheckAsync(false, false, ct, automatic: true);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e) { Trace.TraceError("Cage polling: {0}", e.GetType().Name); }
        }
    }

    public Task<bool> VerifyNowAsync(CancellationToken ct = default) => CheckAsync(false, false, ct);
    public Task<bool> VerifyAndResetAsync(bool acceptCurrentIpAsBaseline, CancellationToken ct = default) =>
        CheckAsync(true, acceptCurrentIpAsBaseline, ct);
    public Task<bool> PinCurrentBaselineAsync(CancellationToken ct = default) => CheckAsync(false, true, ct);

    private CageEvent Record(CageTripReason reason, EgressIdentity? previous, EgressIdentity? current, int closed)
    {
        var item = new CageEvent(DateTimeOffset.UtcNow, status.State, reason, previous?.ExitIp,
            current?.ExitIp, current?.CountryCode, closed, reason.ToString());
        status = status with { RecentEvents = [item, .. status.RecentEvents.Take(49)] };
        return item;
    }

    private void Trip(CageTripReason reason, EgressIdentity? previous, EgressIdentity? current)
    {
        revision++;
        int count = bridge.Registry.Trip(ErrorCode.YL3020).Count;
        status = status with { State = CageState.Tripped, TripReason = reason, LastTrippedAtUtc = DateTimeOffset.UtcNow,
            TotalTrips = status.TotalTrips + 1 };
        var item = Record(reason, previous, current, count);
        status = status with { LastTrippedAtUtc = item.TimestampUtc };
        try { Alert?.Invoke(item); }
        catch (Exception ex) { Trace.TraceError("Cage notification: {0}", ex.GetType().Name); }
    }

    public Task PanicTripAsync(CancellationToken ct = default)
    {
        lock (sync)
        {
            if (!bridge.IsBreakerTripped) Trip(CageTripReason.ManualLock, status.Baseline, status.LastCheck);
            else revision++; // Invalidate any recheck already in flight.
        }
        return Task.CompletedTask;
    }

    private static IEnumerable<RouteSnapshot> Candidates(RouteSnapshot route)
    {
        if (route.Mode != RouteMode.Direct) yield return route;
        foreach (var rule in route.Rules.Where(r => r.Enabled))
        {
            if (rule.Action == RuleAction.Profile) yield return route.Profiles.Single(p => p.Id == rule.TargetId).ToRoute();
            if (rule.Action == RuleAction.FailoverGroup)
                foreach (var id in route.FailoverGroups.Single(g => g.Id == rule.TargetId).ProfileIds)
                    yield return route.Profiles.Single(p => p.Id == id).ToRoute();
        }
    }

    private static bool Same(string a, string b) => IPAddress.Parse(a).MapToIPv6().Equals(IPAddress.Parse(b).MapToIPv6());

    private async Task<bool> CheckAsync(bool reset, bool accept, CancellationToken ct, bool automatic = false)
    {
        long ticket;
        using var check = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        lock (sync) ticket = revision;
        await checks.WaitAsync(check.Token);
        try
        {
            CagePolicy p;
            CageState prior;
            long listener;
            lock (sync)
            {
                if (ticket != revision || bridge.IsBreakerTripped && !reset) return false;
                if (bridge.Registry.ListenerRevision is not long available) return false;
                listener = available;
                // A notification may have arrived between the poll and acquiring the check slot.
                if (automatic && (!policy.Enabled || Environment.TickCount64 < recheckAfter)) return false;
                activeCheck = check;
                p = policy;
                prior = status.State;
                if (!bridge.IsBreakerTripped) status = status with { State = CageState.Verifying };
            }
            var route = bridge.Registry.Current;
            IPEndPoint.TryParse(bridge.Status.Address ?? "", out var local);
            var nodes = Candidates(route).DistinctBy(r => r.ProfileId).DefaultIfEmpty(route);
            Dictionary<string, EgressIdentity> measured = [];
            EgressIdentity? current = null, previous = null;
            string? direct = null;
            var reason = CageTripReason.None;
            try
            {
                foreach (var node in nodes)
                {
                    lock (sync)
                        if (revision != ticket || bridge.Registry.Current.Generation != route.Generation) return false;
                    previous = baselines.GetValueOrDefault(node.ProfileId);
                    current = null;
                    // Only a disabled guard may explicitly reset an intentionally direct route.
                    bool checkLeak = p.RejectDirectLeak && !(reset && !p.Enabled && node.Mode == RouteMode.Direct);
                    if (node.Mode == RouteMode.Direct && checkLeak)
                    {
                        reason = CageTripReason.DirectLeak;
                        break;
                    }
                    current = await probe.ProbeAsync(node, false, local, check.Token);
                    if (!IPAddress.TryParse(current.ExitIp, out _)) throw new InvalidDataException();
                    if (current.CountryCode is not { Length: 2 } code || !code.All(char.IsAsciiLetter) ||
                        p.BlockedCountries.Contains(code, StringComparer.OrdinalIgnoreCase) ||
                        p.AllowedCountries.Length > 0 && !p.AllowedCountries.Contains(code, StringComparer.OrdinalIgnoreCase))
                    {
                        reason = CageTripReason.GeoViolation;
                        break;
                    }
                    if (checkLeak && (current.DirectLeak || current.DirectIp is { } known &&
                        Same(known, current.ExitIp)))
                    {
                        current = current with { DirectIp = current.DirectIp, DirectLeak = true };
                        reason = CageTripReason.DirectLeak;
                        break;
                    }
                    var pin = p.PinExitIp ? p.PinnedExitIp : null;
                    if (pin != null && !Same(pin, current.ExitIp) ||
                        !accept && (p.PinExitIp || p.TripOnIpDrift) && previous != null && !Same(previous.ExitIp, current.ExitIp))
                    {
                        reason = p.RejectDirectLeak && previous?.DirectIp is { } priorDirect && Same(priorDirect, current.ExitIp)
                            ? CageTripReason.DirectLeak : CageTripReason.IpDrift;
                        if (reason == CageTripReason.DirectLeak)
                            current = current with { DirectIp = previous?.DirectIp, DirectLeak = true };
                        break;
                    }
                    if (checkLeak)
                    {
                        direct ??= current.DirectIp ?? (await probe.ProbeAsync(node, true, local, check.Token)).ExitIp;
                        current = current with { DirectIp = direct, DirectLeak = current.DirectLeak || Same(current.ExitIp, direct) };
                        if (current.DirectLeak) { reason = CageTripReason.DirectLeak; break; }
                    }
                    measured.Add(node.ProfileId, current);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) when (check.IsCancellationRequested) { return false; }
            catch (Exception e)
            {
                reason = e is ProxyException { Code: ErrorCode.YL3010 or ErrorCode.YL3011 or ErrorCode.YL3013 }
                    ? CageTripReason.AuthFailed : CageTripReason.ProxyDropped;
                Trace.TraceWarning("Cage verification: {0}", e.GetType().Name);
            }
            lock (sync)
            {
                ct.ThrowIfCancellationRequested();
                if (revision != ticket || route.Generation != bridge.Registry.Current.Generation ||
                    bridge.Registry.ListenerRevision != listener) return false;
                lastCheckedGeneration = route.Generation;
                lastCheckedListener = listener;
                nextCheck = DateTimeOffset.UtcNow.AddSeconds(p.CheckIntervalSeconds);
                if (reason != CageTripReason.None)
                {
                    bridge.Registry.InvalidateApproval();
                    int failures = reason == CageTripReason.ProxyDropped ? status.ConsecutiveFailures + 1 : 0;
                    var failedState = prior == CageState.Tripped ? prior : p.Enabled ? CageState.Armed : CageState.Disabled;
                    status = status with { LastCheck = current, ConsecutiveFailures = failures, State = failedState };
                    if (!bridge.IsBreakerTripped && p.Enabled && (reason != CageTripReason.ProxyDropped || failures >= 2 || invalidated != CageTripReason.None))
                        Trip(reason, previous, current);
                    else Record(reason, previous, current, 0);
                    return false;
                }
                if (!bridge.Registry.Approve(route.Generation, listener, reset)) return false;
                invalidated = CageTripReason.None;
                var first = measured.First();
                previous = baselines.GetValueOrDefault(first.Key);
                foreach (var (key, identity) in measured)
                {
                    baselines[key] = identity;
                    bridge.Health.Reset(key);
                }
                status = status with { State = p.Enabled ? CageState.Clear : CageState.Disabled, Baseline = first.Value,
                    LastCheck = first.Value, ConsecutiveFailures = 0, TripReason = CageTripReason.None };
                Record(CageTripReason.None, previous, first.Value, 0);
                return true;
            }
        }
        finally
        {
            lock (sync)
            {
                activeCheck = null;
                if (status.State == CageState.Verifying)
                    status = status with { State = policy.Enabled ? CageState.Armed : CageState.Disabled };
                checks.Release();
                if (!disposed && invalidated != CageTripReason.None && wake.CurrentCount == 0) wake.Release();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            revision++;
        }
        if (events != null)
        {
            events.SystemResumed -= Resume;
            events.NetworkChanged -= Network;
        }
        await lifetime.CancelAsync();
        await worker;
        await checks.WaitAsync();
        wake.Dispose();
        lifetime.Dispose();
        checks.Dispose();
    }
}
