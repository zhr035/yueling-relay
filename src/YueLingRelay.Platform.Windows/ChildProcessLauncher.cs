using System.Diagnostics;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class ChildProcessLauncher : IProcessLauncher
{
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
                var info = ChildEnvironmentBuilder.Build(request.Executable, request.Mode, request.Bridge);
                info.RedirectStandardOutput = info.RedirectStandardError = true;
                info.CreateNoWindow = true;
                token.ThrowIfCancellationRequested();
                using var process = Process.Start(info) ?? throw new InvalidOperationException("Launch failed");
                using var capture = CancellationTokenSource.CreateLinkedTokenSource(token);
                var stdout = ReadAsync(process.StandardOutput, capture.Token);
                var stderr = ReadAsync(process.StandardError, capture.Token);
                var exited = process.WaitForExitAsync(capture.Token);
                if (!request.CaptureUntilExit)
                {
                    // A desktop app may remain running, or hand off to a registered instance.
                    await Task.WhenAny(exited, Task.Delay(350, token));
                    token.ThrowIfCancellationRequested();
                    if (!process.HasExited)
                    {
                        await capture.CancelAsync();
                        await Task.WhenAll(stdout, stderr);
                        return new LaunchResult(process.Id, null, await stdout, await stderr);
                    }
                }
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
