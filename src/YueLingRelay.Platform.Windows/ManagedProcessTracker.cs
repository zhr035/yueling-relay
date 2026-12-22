using System.Collections.Concurrent;
using System.Diagnostics;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed record RunningProcessStatus(int[] ManagedPids, int[] ExternalPids);
public sealed record ManagedLaunch(int Pid, LaunchMode Mode, DateTimeOffset StartedAtUtc, string? LaneAddress,
    long InitialConnections, bool SingleInstanceReused, bool Exited, long InitialEstablishedTunnels = 0,
    long LaunchGeneration = 0, bool IsolatedLane = false)
{
    // Traffic is a fact about this listener, independent of any later exit recheck.
    public bool HasObservedTraffic(bool isolated, BridgeStatus? status) =>
        isolated && IsolatedLane && !SingleInstanceReused && Mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy &&
        status is { Address: not null, CurrentGenerationEstablishedTunnels: > 0 } && status.Address == LaneAddress &&
        (status.Generation > LaunchGeneration ||
         status.Generation == LaunchGeneration && status.EstablishedTunnels > InitialEstablishedTunnels);
}

public sealed class ManagedProcessTracker
{
    private readonly ConcurrentDictionary<string, ManagedLaunch> launches = new(StringComparer.OrdinalIgnoreCase);
    public ManagedLaunch? Last(string appKey) => launches.GetValueOrDefault(appKey);

    public ManagedLaunch Record(string key, LaunchResult result, LaunchMode mode, DateTimeOffset started,
        string? address, long before, long after, bool cli, long initialEstablishedTunnels = 0,
        long launchGeneration = 0, bool isolatedLane = false)
    {
        bool reused = !cli && result.ExitCode == 0 && before == after &&
            (result.ExitAfter ?? DateTimeOffset.UtcNow - started) <= TimeSpan.FromMilliseconds(2500);
        return launches[key] = new(result.Pid, mode, result.StartedAtUtc ?? started, address, before,
            reused, result.ExitCode != null, initialEstablishedTunnels, launchGeneration, isolatedLane);
    }

    public RunningProcessStatus Inspect(AppInstallation app, CancellationToken token)
    {
        return InspectAll([app], token)[app.AppKey];
    }

    public IReadOnlyDictionary<string, RunningProcessStatus> InspectAll(IEnumerable<AppInstallation> apps,
        CancellationToken token) => ProcessInspector.WithProcesses(token, processes =>
        apps.DistinctBy(app => app.AppKey, StringComparer.OrdinalIgnoreCase).ToDictionary(app => app.AppKey,
            app => Inspect(app, processes, token), StringComparer.OrdinalIgnoreCase));

    private RunningProcessStatus Inspect(AppInstallation app, Process[] processes, CancellationToken token)
    {
        var last = Last(app.AppKey);
        var ids = new HashSet<int>();
        if (last is { Exited: false }) ids.Add(last.Pid);
        return ProcessInspector.InspectRunning(app, ids, token, last?.StartedAtUtc, processes);
    }

    public static (ProtectionLevel Level, ProtectionReason Reason) EvaluateProtection(ManagedLaunch? launch,
        bool running, bool external, string? address, CageStatus? cage, bool globalTripped = false,
        bool isolated = false, BridgeStatus? status = null)
    {
        if (globalTripped || cage?.State == CageState.Tripped)
            return (ProtectionLevel.Tripped, ProtectionReason.CageTripped);
        if (launch?.SingleInstanceReused == true)
            return (ProtectionLevel.Unprotected, ProtectionReason.SingleInstanceReused);
        if (external) return (ProtectionLevel.Unprotected, ProtectionReason.ExternalInstanceRunning);
        if (launch == null) return (ProtectionLevel.Unprotected, ProtectionReason.NotLaunchedByRelay);
        if (launch.Mode is LaunchMode.FollowDefault or LaunchMode.CleanLaunch)
            return (ProtectionLevel.Unprotected, ProtectionReason.UnguardedLaunchMode);
        if (!running || launch.Exited) return (ProtectionLevel.Unprotected, ProtectionReason.NotLaunchedByRelay);
        if (address == null || launch.LaneAddress != address || status?.BindingState is BindingState.Failed or BindingState.Unbound)
            return (ProtectionLevel.Unverified, ProtectionReason.BridgeStopped);
        if (cage == null || cage.State == CageState.Disabled)
            return (ProtectionLevel.Unverified, ProtectionReason.CageDisabled);
        if (cage.State != CageState.Clear)
            return (ProtectionLevel.Unverified, cage.TripReason switch
            {
                CageTripReason.SystemResumed => ProtectionReason.SystemResumed,
                CageTripReason.NetworkChanged => ProtectionReason.NetworkChanged,
                CageTripReason.ProbeUnavailable => ProtectionReason.ProbeUnavailable,
                _ => ProtectionReason.ExitNotVerified
            });
        if (!isolated || !launch.IsolatedLane)
            return (ProtectionLevel.Unverified, ProtectionReason.SharedBridge);
        return launch.HasObservedTraffic(isolated, status)
            ? (ProtectionLevel.Verified, ProtectionReason.None)
            : (ProtectionLevel.Unverified, ProtectionReason.AwaitingTraffic);
    }
}

public static class ProcessInspector
{
    public static bool IsRunning(AppInstallation app, CancellationToken token) =>
        InspectRunning(app, new HashSet<int>(), token).ExternalPids.Length != 0;

    public static RunningProcessStatus InspectRunning(AppInstallation app, IReadOnlySet<int> managedPids,
        CancellationToken token) => WithProcesses(token, all => InspectRunning(app, managedPids, token, null, all));

    internal static T WithProcesses<T>(CancellationToken token, Func<Process[], T> inspect)
    {
        token.ThrowIfCancellationRequested();
        var processes = Process.GetProcesses();
        try { return inspect(processes); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static RunningProcessStatus InspectRunning(AppInstallation app, IReadOnlySet<int> managedPids,
        CancellationToken token, DateTimeOffset? started, Process[] processes)
    {
        List<int> managed = [], external = [];
        string image = Path.GetFileNameWithoutExtension(app.Executable);
        foreach (var process in processes)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                bool owned = managedPids.Contains(process.Id) &&
                    (started == null || process.StartTime.ToUniversalTime() == started.Value.UtcDateTime);
                // Track the CLI host (PowerShell or the directly launched Node runtime) by PID and start time.
                if (!(owned && app.IsCli))
                {
                    if (!process.ProcessName.Equals(image, StringComparison.OrdinalIgnoreCase)) continue;
                    if (app.PackageFamilyName == null && !string.Equals(process.MainModule?.FileName,
                        app.Executable, StringComparison.OrdinalIgnoreCase)) continue;
                }
                (owned ? managed : external).Add(process.Id);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            { Trace.TraceInformation("Process inspection unavailable: {0}", e.GetType().Name); }
        }
        return new([.. managed], [.. external]);
    }
}
