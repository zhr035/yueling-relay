using System.Diagnostics;
using System.Net;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed record LaunchOutcome(int? Pid, bool AlreadyRunning, bool ExternalInstanceDetected = false,
    string? AppKey = null, string? LaneAddress = null, ProtectionLevel Protection = ProtectionLevel.Unprotected,
    ProtectionReason ProtectionReason = ProtectionReason.NotLaunchedByRelay, bool SingleInstanceReused = false,
    bool ExplicitProxyArgInjected = false);
public sealed class LaunchOrchestrator(IProxyBridge bridge, IProcessLauncher launcher, ICredentialStore? credentials = null,
    ICageGuard? cage = null, ManagedProcessTracker? tracker = null, bool routePrepared = false, bool isolated = false)
{
    private readonly ManagedProcessTracker processes = tracker ?? new();

    // Only pass Chromium --proxy-server to desktop executables verified to honor it.
    public static bool SupportsExplicitProxyArgument(AppInstallation app) =>
        !app.IsCli &&
        app.Kind == InstallationKind.StandaloneExe &&
        app.Vendor == AiVendor.Antigravity &&
        Path.GetFileName(app.Executable).Equals("Antigravity.exe", StringComparison.OrdinalIgnoreCase);

    internal static string[] DesktopProxyArguments(AppInstallation app, LaunchMode mode, IPEndPoint? endpoint, bool localProxyAuth) =>
        !localProxyAuth && SupportsExplicitProxyArgument(app) &&
        mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy && endpoint != null
            ? [$"--proxy-server=http://{endpoint}"]
            : [];

    // Run the tested npm entry with Node directly. No long-lived interactive shell inherits the URL.
    internal static (string Node, string Script) GeminiRuntime(string shim)
    {
        var node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        var package = Path.Combine(Path.GetDirectoryName(shim)!, "node_modules", "@google", "gemini-cli");
        var script = Path.Combine(package, "bundle", "gemini.js");
        var manifest = Path.Combine(package, "package.json");
        if (!Path.GetFileName(shim).Equals("gemini.cmd", StringComparison.OrdinalIgnoreCase) ||
            !LocalExecutable.Valid(node) || FileVersionInfo.GetVersionInfo(node).ProductVersion != "24.19.0" ||
            !File.Exists(script) || !File.Exists(manifest) || new FileInfo(manifest).Length > 65536)
            throw new ProxyException(ErrorCode.YL3024);
        using var metadata = JsonDocument.Parse(File.ReadAllBytes(manifest));
        if (!metadata.RootElement.TryGetProperty("name", out var name) || name.GetString() != "@google/gemini-cli" ||
            !metadata.RootElement.TryGetProperty("version", out var version) || version.GetString() != "0.72.0")
            throw new ProxyException(ErrorCode.YL3024);
        return (node, script);
    }

    public async Task<LaunchOutcome> StartAsync(AppInstallation app, LaunchMode mode, RelaySettings settings,
        CancellationToken token, string? workingDirectory = null, bool localProxyAuth = false)
    {
        if (settings.IsInstallationExcluded(app)) throw new ProxyException(ErrorCode.YL3016);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        bool guarded = mode == LaunchMode.BridgeProxy && settings.CagePolicy.Enabled && settings.CagePolicy.FailClosedOnLaunch;
        if (bridge.IsBreakerTripped || cage?.Status.State == CageState.Tripped) throw new ProxyException(ErrorCode.YL3020);
        if (settings.CagePolicy.Enabled && mode != LaunchMode.BridgeProxy) throw new ProxyException(ErrorCode.YL3021);
        if (settings.CagePolicy.Enabled && cage == null) throw new ProxyException(ErrorCode.YL3021);
        deadline.CancelAfter(TimeSpan.FromSeconds(guarded ? 90 : 8));
        var ct = deadline.Token;
        var route = mode == LaunchMode.BridgeProxy
            ? settings.Profiles.Single(p => p.Id == settings.ActiveProfileId) : Profile.Direct;
        if (!guarded && route.AuthType != ProxyAuthType.None && (!route.HasCredential || credentials == null || !await credentials.HasAsync(route.Id, ct)))
            throw new ProxyException(ErrorCode.YL3013, HandshakeStage.Auth);
        bool cli = app.IsCli;
        if (localProxyAuth && (!isolated || app.Kind != InstallationKind.GeminiCli ||
            mode is not (LaunchMode.BridgeProxy or LaunchMode.BridgeDirect) || bridge is not IAuthenticatedListener))
            throw new ProxyException(ErrorCode.YL3024);
        string? cliPath = cli ? app.Executable : null;
        string target = app.AliasPath ?? app.Executable;
        if (cli)
        {
            string stem = app.Kind switch
            {
                InstallationKind.ClaudeCli => "claude", InstallationKind.GeminiCli => "gemini",
                InstallationKind.AntigravityCli => "agy", _ => "codex"
            };
            if (!Path.IsPathFullyQualified(target) || target != app.Executable || !File.Exists(target) ||
                !Path.GetFileNameWithoutExtension(target).Equals(stem, StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(target).ToLowerInvariant() is not (".exe" or ".cmd" or ".ps1") ||
                target.IndexOfAny(['\u2018','\u2019','\u201a','\u201b']) >= 0)
                throw new FileNotFoundException();
            workingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : workingDirectory;
            if (!Path.IsPathFullyQualified(workingDirectory) || workingDirectory.StartsWith(@"\\", StringComparison.Ordinal) ||
                !Directory.Exists(workingDirectory))
                throw new ArgumentException("Invalid working directory");
            if (localProxyAuth)
                (target, cliPath) = await Task.Run(() => GeminiRuntime(app.Executable), ct);
            else target = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        }
        else
        {
            if (!LocalExecutable.Valid(target) || (app.PackageFamilyName != null && app.AliasPath == null))
                throw new FileNotFoundException();
            var running = await Task.Run(() => processes.Inspect(app, ct), ct).WaitAsync(ct);
            if (running.ExternalPids.Length != 0)
                return new(null, true, true, app.AppKey, bridge.Status.Address, ProtectionLevel.Unprotected,
                    ProtectionReason.ExternalInstanceRunning);
            if (running.ManagedPids.Length != 0)
            {
                var current = bridge.Status;
                var state = ManagedProcessTracker.EvaluateProtection(processes.Last(app.AppKey), true, false,
                    current.Address, cage?.Status, bridge.IsBreakerTripped, isolated, current);
                return new(null, true, false, app.AppKey, current.Address, state.Level, state.Reason);
            }
        }
        IPEndPoint? endpoint = null;
        ILocalProxyGrant? grant = null;
        if (mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy)
        {
            if (!routePrepared && (settings.Rules.Length > 0 && !settings.CagePolicy.Enabled ||
                settings.CagePolicy.Enabled && bridge.Status.EnabledRules != settings.Rules.Count(x => x.Enabled) ||
                bridge.Status.ActiveProfileId != route.Id || bridge.Status.ActiveProtocol != route.Protocol))
                await bridge.SwitchRouteAsync(mode == LaunchMode.BridgeProxy ? settings.Snapshot() : route.ToRoute(), SwitchMode.Graceful, ct);
            if (localProxyAuth) grant = await ((IAuthenticatedListener)bridge).StartAuthenticatedAsync(ct);
            else await bridge.StartAsync(ct);
        }
        DateTimeOffset started;
        BridgeStatus before;
        LaunchResult result;
        string[] extraArgs;
        try
        {
            if (guarded)
            {
                try
                {
                    if (cage == null || !await cage.VerifyNowAsync(ct)) throw new ProxyException(ErrorCode.YL3021);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ProxyException(ErrorCode.YL3021); }
            }
            if (bridge.IsBreakerTripped || cage?.Status.State == CageState.Tripped) throw new ProxyException(ErrorCode.YL3020);
            started = DateTimeOffset.UtcNow;
            before = bridge.Status;
            if (mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy)
            {
                if (localProxyAuth != before.LocalProxyAuthActive) throw new ProxyException(ErrorCode.YL3024);
                endpoint = IPEndPoint.Parse(before.Address!);
            }
            if (guarded && cage?.Status.State != CageState.Clear) throw new ProxyException(ErrorCode.YL3021);
            extraArgs = DesktopProxyArguments(app, mode, endpoint, localProxyAuth);
            result = await launcher.LaunchAsync(new(target, mode, endpoint, TimeSpan.FromSeconds(5),
                WorkingDirectory: workingDirectory, CliPath: cliPath, ObserveStartup: !cli)
                { LocalProxyGrant = grant, Arguments = extraArgs }, ct);
            if (result.ExitCode != null) grant?.Dispose();
        }
        catch { grant?.Dispose(); throw; }
        var launch = processes.Record(app.AppKey, result, mode, started, endpoint?.ToString(), before.TotalConnections,
            bridge.Status.TotalConnections, cli, before.EstablishedTunnels, before.Generation, isolated, app);
        bool live = !launch.Exited, external = false;
        if (live && result.StartedAtUtc != null)
        {
            var observed = await Task.Run(() => processes.Inspect(app, ct), ct);
            live = observed.ManagedPids.Length > 0;
            external = observed.ExternalPids.Length > 0;
        }
        var status = bridge.Status;
        var protection = ManagedProcessTracker.EvaluateProtection(launch, live, external,
            status.Address, cage?.Status, bridge.IsBreakerTripped, isolated, status);
        return new(result.Pid, false, external, app.AppKey, launch.LaneAddress, protection.Level,
            protection.Reason, launch.SingleInstanceReused, extraArgs.Length > 0);
    }
}
