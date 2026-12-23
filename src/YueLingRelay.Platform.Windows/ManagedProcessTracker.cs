using System.Collections.Concurrent;
using System.Diagnostics;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed record RunningProcessStatus(int[] ManagedPids, int[] ExternalPids);
public sealed record ManagedClientDependency(string AppKey, string DisplayName, int Pid,
    string LaneAddress, bool IsolatedLane);
public sealed record ExitPromptInfo(bool ShouldPrompt, string Message);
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
    private sealed record TrackedBridgeLaunch(string AppKey, string DisplayName, string? Executable,
        string? PackageFamilyName, bool IsCli, int Pid, DateTimeOffset StartedAtUtc, string LaneAddress,
        bool IsolatedLane);

    private readonly ConcurrentDictionary<string, ManagedLaunch> launches = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(int Pid, long StartTicks), TrackedBridgeLaunch> trackedBridgeLaunches = new();

    public ManagedLaunch? Last(string appKey) => launches.GetValueOrDefault(appKey);
    public bool HasTrackedBridgeLaunches => !trackedBridgeLaunches.IsEmpty;

    public ManagedLaunch Record(string key, LaunchResult result, LaunchMode mode, DateTimeOffset started,
        string? address, long before, long after, bool cli, long initialEstablishedTunnels = 0,
        long launchGeneration = 0, bool isolatedLane = false, AppInstallation? app = null)
    {
        bool reused = !cli && result.ExitCode == 0 && before == after &&
            (result.ExitAfter ?? DateTimeOffset.UtcNow - started) <= TimeSpan.FromMilliseconds(2500);
        var startedAtUtc = result.StartedAtUtc ?? started;
        var launch = new ManagedLaunch(result.Pid, mode, startedAtUtc, address, before,
            reused, result.ExitCode != null, initialEstablishedTunnels, launchGeneration, isolatedLane);
        launches[key] = launch;
        if (!reused && result.ExitCode == null && address != null &&
            mode is LaunchMode.BridgeProxy or LaunchMode.BridgeDirect)
        {
            var tracked = new TrackedBridgeLaunch(key, app?.DisplayName ?? app?.Vendor.ToString() ?? key,
                app?.Executable, app?.PackageFamilyName, cli, result.Pid, startedAtUtc, address, isolatedLane);
            trackedBridgeLaunches[(result.Pid, startedAtUtc.UtcTicks)] = tracked;
        }
        return launch;
    }

    public RunningProcessStatus Inspect(AppInstallation app, CancellationToken token)
    {
        return InspectAll([app], token)[app.AppKey];
    }

    public IReadOnlyDictionary<string, RunningProcessStatus> InspectAll(IEnumerable<AppInstallation> apps,
        CancellationToken token) => ProcessInspector.WithProcesses(token, processes =>
        apps.DistinctBy(app => app.AppKey, StringComparer.OrdinalIgnoreCase).ToDictionary(app => app.AppKey,
            app => Inspect(app, processes, token), StringComparer.OrdinalIgnoreCase));

    public ManagedClientDependency[] GetRunningDependentClients(CancellationToken token) =>
        GetRunningDependentClients([], token);

    public ManagedClientDependency[] GetRunningDependentClients(IEnumerable<AppInstallation> apps, CancellationToken token)
    {
        if (trackedBridgeLaunches.IsEmpty) return [];
        var appMap = apps.DistinctBy(app => app.AppKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.AppKey, StringComparer.OrdinalIgnoreCase);
        var snapshot = trackedBridgeLaunches.ToArray();
        return ProcessInspector.WithProcesses<ManagedClientDependency[]>(token, processes =>
        {
            var byPid = new Dictionary<int, Process>(processes.Length);
            foreach (var p in processes) byPid.TryAdd(p.Id, p);
            List<ManagedClientDependency> dependent = [];
            foreach (var (key, entry) in snapshot)
            {
                token.ThrowIfCancellationRequested();
                if (!byPid.TryGetValue(entry.Pid, out var process))
                {
                    trackedBridgeLaunches.TryRemove(key, out _);
                    continue;
                }
                try
                {
                    if (process.StartTime.ToUniversalTime() != entry.StartedAtUtc.UtcDateTime)
                    {
                        trackedBridgeLaunches.TryRemove(key, out _);
                        continue;
                    }
                    var fallback = appMap.GetValueOrDefault(entry.AppKey);
                    if (!entry.IsCli)
                    {
                        var exe = entry.Executable ?? fallback?.Executable;
                        var packageFamily = entry.PackageFamilyName ?? fallback?.PackageFamilyName;
                        if (exe != null)
                        {
                            var image = Path.GetFileNameWithoutExtension(exe);
                            if (!process.ProcessName.Equals(image, StringComparison.OrdinalIgnoreCase))
                            {
                                trackedBridgeLaunches.TryRemove(key, out _);
                                continue;
                            }
                            if (packageFamily == null && !string.Equals(process.MainModule?.FileName,
                                exe, StringComparison.OrdinalIgnoreCase))
                            {
                                trackedBridgeLaunches.TryRemove(key, out _);
                                continue;
                            }
                        }
                    }
                    var displayName = fallback?.DisplayName ?? entry.DisplayName;
                    dependent.Add(new(entry.AppKey, displayName, entry.Pid, entry.LaneAddress, entry.IsolatedLane));
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                { Trace.TraceInformation("Dependent process inspection unavailable: {0}", e.GetType().Name); }
            }
            return [.. dependent];
        });
    }

    public static bool IsStaleListenerPort(ManagedLaunch? launch, bool managedRunning, BridgeStatus? status) =>
        managedRunning &&
        launch is { Exited: false, SingleInstanceReused: false, LaneAddress: not null, Mode: LaunchMode.BridgeProxy or LaunchMode.BridgeDirect } &&
        (status?.Address == null || launch.LaneAddress != status.Address || status.BindingState is BindingState.Unbound or BindingState.Failed);

    public static ExitPromptInfo EvaluateExitPrompt(int activeTunnels, ManagedClientDependency[] dependentClients, string language)
    {
        bool en = language == "en-US";
        if (activeTunnels <= 0 && dependentClients.Length == 0) return new(false, "");
        var parts = new List<string>();
        if (activeTunnels > 0)
            parts.Add(en
                ? $"{activeTunnels} active tunnel(s) will be disconnected."
                : $"当前有 {activeTunnels} 条活跃连接将被断开。");
        if (dependentClients.Length > 0)
        {
            var counts = dependentClients.GroupBy(c => (c.DisplayName, c.LaneAddress))
                .ToDictionary(g => g.Key, g => g.Count());
            var names = string.Join(en ? ", " : "、",
                dependentClients.Select(c => counts[(c.DisplayName, c.LaneAddress)] > 1
                    ? $"{c.DisplayName} [PID {c.Pid}] ({c.LaneAddress})"
                    : $"{c.DisplayName} ({c.LaneAddress})"));
            parts.Add(en
                ? $"Managed client(s) still depend on Relay ports that will close on exit: {names}. Existing clients will get connection refused on those old ports. Relay will not close your apps automatically—save your work and relaunch them from Relay next time to receive a new port."
                : $"仍有受管客户端依赖即将释放的月玲端口：{names}。退出后旧端口会拒绝连接，月玲不会自动关闭你的程序；请先保存工作，下次启动月玲后再从工作台重新启动这些客户端以获取新端口。");
        }
        parts.Add(en ? "Exit YueLing Relay anyway?" : "确定仍要彻底退出月玲灵枢吗？");
        return new(true, string.Join("\n\n", parts));
    }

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
