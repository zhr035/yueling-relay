using System.Diagnostics;
using System.Net;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public static class ProcessInspector
{
    public static bool IsRunning(AppInstallation app, CancellationToken token)
    {
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!process.ProcessName.Equals(Path.GetFileNameWithoutExtension(app.Executable),
                        StringComparison.OrdinalIgnoreCase)) continue;
                    // Alias and package image paths differ. Conservatively warn on matching image name.
                    if (app.PackageFamilyName != null || string.Equals(process.MainModule?.FileName,
                        app.Executable, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                { Trace.TraceInformation("Process inspection unavailable: {0}", e.GetType().Name); }
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }
}

public sealed record LaunchOutcome(int? Pid, bool AlreadyRunning);
public sealed class LaunchOrchestrator(IProxyBridge bridge, IProcessLauncher launcher, ICredentialStore? credentials = null)
{
    public async Task<LaunchOutcome> StartAsync(AppInstallation app, LaunchMode mode, RelaySettings settings,
        CancellationToken token, string? workingDirectory = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var ct = deadline.Token;
        var route = mode == LaunchMode.BridgeProxy
            ? settings.Profiles.Single(p => p.Id == settings.ActiveProfileId) : Profile.Direct;
        if (route.AuthType != ProxyAuthType.None && (credentials == null || !await credentials.HasAsync(route.Id, ct)))
            throw new ProxyException(ErrorCode.YL3013, HandshakeStage.Auth);
        bool cli = app.Kind == InstallationKind.CodexCli;
        string target = app.AliasPath ?? app.Executable;
        if (cli)
        {
            if (!Path.IsPathFullyQualified(target) || !File.Exists(target) ||
                Path.GetFileName(target).ToLowerInvariant() is not ("codex.exe" or "codex.cmd") ||
                target.IndexOfAny(['\u2018','\u2019','\u201a','\u201b']) >= 0)
                throw new FileNotFoundException();
            workingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : workingDirectory;
            if (!Path.IsPathFullyQualified(workingDirectory) || workingDirectory.StartsWith(@"\\", StringComparison.Ordinal) ||
                !Directory.Exists(workingDirectory))
                throw new ArgumentException("Invalid working directory");
            target = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        }
        else
        {
            if (!LocalExecutable.Valid(target) || (app.PackageFamilyName != null && app.AliasPath == null))
                throw new FileNotFoundException();
            if (await Task.Run(() => ProcessInspector.IsRunning(app, ct), ct).WaitAsync(ct))
                return new(null, true);
        }
        IPEndPoint? endpoint = null;
        if (mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy)
        {
            if (settings.Rules.Length > 0 || bridge.Status.ActiveProfileId != route.Id || bridge.Status.ActiveProtocol != route.Protocol)
                await bridge.SwitchRouteAsync(mode == LaunchMode.BridgeProxy ? settings.Snapshot() : route.ToRoute(), SwitchMode.Graceful, ct);
            await bridge.StartAsync(ct);
            endpoint = IPEndPoint.Parse(bridge.Status.Address!);
        }
        var result = await launcher.LaunchAsync(new(target, mode, endpoint, TimeSpan.FromSeconds(5),
            WorkingDirectory: workingDirectory, CliPath: cli ? app.Executable : null), ct);
        return new(result.Pid, false);
    }
}
