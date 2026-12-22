using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public static class LogRedactor
{
    private static readonly Regex Filter = new(
        """(?i)(?:proxy-)?authorization["']?\s*[:=][^\r\n]*|\bbasic\s+\S+|(?:password|passwd|token|api[_-]?key)["']?\s*[:=]\s*(?:"[^"]*"|'[^']*'|[^\r\n,;]+)|[^\s/:@]+:[^\s/@]*@""",
        RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));

    public static string Clean(string input)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0)
            input = input.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                .Replace(home.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return Filter.Replace(input, "[redacted]");
    }
}

public sealed class RedactingLogStore(string directory)
{
    private const int Limit = 2 * 1024 * 1024;
    private static readonly Lock Gate = new();
    private static string FileAt(int index) => index == 0 ? "relay.log" : $"relay.{index}.log";

    public void Append(string message)
    {
        try
        {
            string line = $"{DateTimeOffset.UtcNow:O} {LogRedactor.Clean(message).ReplaceLineEndings(" ")}";
            if (line.Length > 4096) line = line[..4096];
            var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
            lock (Gate)
            {
                using var parent = VerifiedFilePath.OpenDirectoryLease(directory, create: true);
                bool rotate;
                using (var current = parent.OpenExisting(FileAt(0))) rotate = current?.Length + bytes.Length > Limit;
                if (rotate)
                    for (int i = 4; i >= 1; i--)
                    {
                        using var old = parent.OpenExisting(FileAt(i - 1), deleteAccess: true);
                        if (old != null) parent.Rename(old, FileAt(i - 1), FileAt(i), replace: true);
                    }
                using var file = parent.OpenFile(FileAt(0), FileMode.OpenOrCreate, write: true, deleteAccess: false);
                file.Seek(0, SeekOrigin.End);
                file.Write(bytes);
            }
        }
        catch (Exception e) { System.Diagnostics.Trace.TraceError("Log write: {0}", e.GetType().Name); }
    }

    public string[] Recent()
    {
        lock (Gate)
        {
            if (!Directory.Exists(directory)) return [];
            using var parent = VerifiedFilePath.OpenDirectoryLease(directory);
            List<string> recent = [];
            for (int i = 0; i < 5 && recent.Count < 100; i++)
            {
                using var file = parent.OpenExisting(FileAt(i));
                if (file == null) continue;
                using var reader = new StreamReader(file);
                IEnumerable<string> Lines()
                {
                    while (reader.ReadLine() is { } line) yield return line;
                }
                recent.AddRange(Lines().TakeLast(100 - recent.Count).Reverse().Select(LogRedactor.Clean));
            }
            return [.. recent];
        }
    }
}

public sealed record ReportExport(string FileName, string Markdown);
public sealed class DiagnosticReportExporter(string directory, RedactingLogStore logs)
{
    public async Task<ReportExport> ExportAsync(RelaySettings settings, BridgeStatus bridge,
        DiscoveryResult scan, DiagnosticReport? report, EnvironmentSnapshot environment,
        BridgeConnectionsSnapshot connections, CancellationToken ct = default)
    {
        var name = $"diagnostic-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.json";
        var data = new
        {
            version = VersionInfo.CurrentVersion, os = Environment.OSVersion.VersionString,
            bridge = new { bridge.BindingState, bridge.ActiveProtocol, bridge.ActiveTunnels, bridge.LastErrorCode, bridge.Generation, bridge.LocalProxyAuthActive },
            rules = settings.Rules.Length, groups = settings.FailoverGroups.Length,
            installations = scan.Installations.Select(i => new { i.Kind, i.Version, path = InstallationPath(i.Executable) }),
            diagnostics = report == null ? null : new { report.CheckedAt, report.BindingState, report.ScopeVendor, report.Endpoints, report.VendorSummaries },
            environment = new { environment.Findings, process = environment.Process.Select(k => new { k.Key, k.Present }),
                user = environment.User.Select(k => new { k.Key, k.Present }) },
            recent = connections.Recent.Select(r => new { r.Method, r.State, r.ErrorCode, r.BytesReceived, r.BytesSent, r.EndedAtUtc }),
            logs = logs.Recent()
        };
        using var parent = VerifiedFilePath.OpenDirectoryLease(directory, create: true);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { WriteIndented = true, Converters = { new JsonStringEnumConverter(), new SafeString() } };
        using (var file = parent.OpenFile(name, FileMode.CreateNew, write: true, deleteAccess: false))
            await JsonSerializer.SerializeAsync(file, data, json, ct);
        var summary = new StringBuilder($"# YueLing Relay {VersionInfo.CurrentVersion} · {data.os}\n\n{bridge.BindingState} · Rules {data.rules} · Groups {data.groups}\n");
        foreach (var card in report?.VendorSummaries ?? [])
            summary.AppendLine($"- {card.VendorName} · {card.OverallState} · {card.Summary}");
        foreach (var endpoint in report?.Endpoints ?? [])
        {
            var steps = endpoint.Steps.Where(s => s.State != DiagnosticState.Skipped);
            summary.AppendLine($"- {endpoint.Vendor} · {endpoint.Host}:{endpoint.Port} · " + string.Join(" / ",
                steps.Select(s => $"{s.Layer} {s.Detail} {s.HttpStatus} ({s.Milliseconds} ms)")));
        }
        return new(name, LogRedactor.Clean(summary.ToString()));
    }

    private static string InstallationPath(string executable)
    {
        var path = LogRedactor.Clean(executable);
        var prefix = path.StartsWith("%USERPROFILE%", StringComparison.OrdinalIgnoreCase) ? "%USERPROFILE%/…/" : "";
        return prefix + Path.GetFileName(path);
    }

    private sealed class SafeString : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(LogRedactor.Clean(value));
    }
}
