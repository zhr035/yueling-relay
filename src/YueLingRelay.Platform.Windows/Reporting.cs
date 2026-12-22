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
    private string FileAt(int index) => Path.Combine(directory, index == 0 ? "relay.log" : $"relay.{index}.log");

    public void Append(string message)
    {
        try
        {
            string line = $"{DateTimeOffset.UtcNow:O} {LogRedactor.Clean(message).ReplaceLineEndings(" ")}";
            if (line.Length > 4096) line = line[..4096];
            var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                if (File.Exists(FileAt(0)) && new FileInfo(FileAt(0)).Length + bytes.Length > Limit)
                    for (int i = 4; i >= 1; i--)
                        if (File.Exists(FileAt(i - 1))) File.Move(FileAt(i - 1), FileAt(i), true);
                using var file = new FileStream(FileAt(0), FileMode.Append, FileAccess.Write, FileShare.Read);
                file.Write(bytes);
            }
        }
        catch (Exception e) { System.Diagnostics.Trace.TraceError("Log write: {0}", e.GetType().Name); }
    }

    public string[] Recent()
    {
        lock (Gate)
            return [.. Enumerable.Range(0, 5).Select(FileAt).Where(File.Exists)
                .SelectMany(path => File.ReadLines(path).TakeLast(100).Reverse()).Take(100).Select(LogRedactor.Clean)];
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
            bridge = new { bridge.BindingState, bridge.ActiveProtocol, bridge.ActiveTunnels, bridge.LastErrorCode, bridge.Generation },
            rules = settings.Rules.Length, groups = settings.FailoverGroups.Length,
            installations = scan.Installations.Select(i => new { i.Kind, i.Version, path = InstallationPath(i.Executable) }),
            diagnostics = report == null ? null : new { report.CheckedAt, report.BindingState, report.ScopeVendor, report.Endpoints, report.VendorSummaries },
            environment = new { environment.Findings, process = environment.Process.Select(k => new { k.Key, k.Present }),
                user = environment.User.Select(k => new { k.Key, k.Present }) },
            recent = connections.Recent.Select(r => new { r.Method, r.State, r.ErrorCode, r.BytesReceived, r.BytesSent, r.EndedAtUtc }),
            logs = logs.Recent()
        };
        Directory.CreateDirectory(directory);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { WriteIndented = true, Converters = { new JsonStringEnumConverter(), new SafeString() } };
        await File.WriteAllTextAsync(Path.Combine(directory, name), JsonSerializer.Serialize(data, json), ct);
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
