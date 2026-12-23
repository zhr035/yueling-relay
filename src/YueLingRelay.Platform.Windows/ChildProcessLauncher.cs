using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class ChildProcessLauncher : IProcessLauncher
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string path, StringBuilder buffer, int length);

    // CreateProcess with a null application name limits the first command-line token to MAX_PATH.
    private static string LaunchPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Length < 260) return full;
        var buffer = new StringBuilder(32768);
        string extended = full.StartsWith(@"\\?\", StringComparison.Ordinal) ? full : @"\\?\" + full;
        if (GetShortPathName(extended, buffer, buffer.Capacity) is > 0 and < 260) return buffer.ToString();
        throw new PathTooLongException("No short path available");
    }

    public async Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(request.Executable) ||
            !string.Equals(Path.GetExtension(request.Executable), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected an absolute EXE or execution alias");
        if (request.Timeout <= TimeSpan.Zero || request.Timeout > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(request));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(request.Timeout);
        var token = deadline.Token;
        try
        {
            return await Task.Run(async () =>
            {
                string executable = LaunchPath(request.Executable);
                var grant = request.LocalProxyGrant;
                if (grant != null && (request.CaptureUntilExit || request.CliPath == null))
                    throw new ProxyException(ErrorCode.YL3024);
                var info = ChildEnvironmentBuilder.Build(executable, request.Mode, request.Bridge, grant);
                if (request.WorkingDirectory != null) info.WorkingDirectory = request.WorkingDirectory;
                if (grant != null) info.ArgumentList.Add(request.CliPath!);
                else if (request.CliPath is { } cli)
                {
                    info.ArgumentList.Add("-NoProfile");
                    info.ArgumentList.Add("-NoExit");
                    info.ArgumentList.Add("-Command");
                    info.ArgumentList.Add("& '" + cli.Replace("'", "''") + "'");
                }
                if (request.Arguments is { Length: > 0 })
                {
                    if (grant != null || request.CliPath != null)
                        throw new ArgumentException("Unexpected arguments");
                    foreach (var arg in request.Arguments)
                    {
                        if (string.IsNullOrWhiteSpace(arg) || arg.Length > 512 || arg.Any(char.IsControl) || arg.Contains('@'))
                            throw new ArgumentException("Invalid argument");
                        info.ArgumentList.Add(arg);
                    }
                }
                if (!request.CaptureUntilExit)
                {
                    token.ThrowIfCancellationRequested();
                    using var child = Process.Start(info) ?? throw new InvalidOperationException("Launch failed");
                    if (grant != null)
                    {
                        foreach (var key in ChildEnvironmentBuilder.Keys) info.Environment.Remove(key);
                        // A separate handle watches only this child. An old exit cannot revoke a newer grant.
                        var watch = Process.GetProcessById(child.Id);
                        try
                        {
                            if (watch.StartTime != child.StartTime) throw new ProxyException(ErrorCode.YL3024);
                            watch.Exited += (_, _) => { grant.Dispose(); watch.Dispose(); };
                            watch.EnableRaisingEvents = true;
                        }
                        catch { watch.Dispose(); throw; }
                    }
                    var started = child.StartTime.ToUniversalTime();
                    if (request.ObserveStartup)
                    {
                        using var observe = CancellationTokenSource.CreateLinkedTokenSource(token);
                        observe.CancelAfter(TimeSpan.FromMilliseconds(2500));
                        try { await child.WaitForExitAsync(observe.Token); }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* still running */ }
                    }
                    else await Task.Delay(350, token);
                    if (child.HasExited && child.ExitCode != 0) throw new InvalidOperationException("Launch failed");
                    return new LaunchResult(child.Id, child.HasExited ? child.ExitCode : null, "", "")
                    {
                        StartedAtUtc = started, ExitAfter = child.HasExited ? child.ExitTime.ToUniversalTime() - started : null
                    };
                }
                info.RedirectStandardOutput = info.RedirectStandardError = true;
                info.CreateNoWindow = true;
                token.ThrowIfCancellationRequested();
                using var process = Process.Start(info) ?? throw new InvalidOperationException("Launch failed");
                using var capture = CancellationTokenSource.CreateLinkedTokenSource(token);
                var stdout = ReadAsync(process.StandardOutput, capture.Token);
                var stderr = ReadAsync(process.StandardError, capture.Token);
                var exited = process.WaitForExitAsync(capture.Token);
                await Task.WhenAll(exited, stdout, stderr);
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new InvalidOperationException($"Exit code {process.ExitCode}");
                return new LaunchResult(process.Id, process.ExitCode, await stdout, await stderr);
            }, token).WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Launch verification timed out", ex);
        }
    }

    private static async Task<string> ReadAsync(StreamReader reader, CancellationToken token)
    {
        var output = new System.Text.StringBuilder();
        var buffer = new char[4096];
        try
        {
            while (await reader.ReadAsync(buffer, token) is int n && n > 0)
                output.Append(buffer, 0, Math.Min(n, 65536 - output.Length));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return output.ToString(); }
        return output.ToString();
    }
}
