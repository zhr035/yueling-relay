using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using YueLingRelay.Core;
using static YueLingRelay.Platform.Windows.VerifiedFilePath;

namespace YueLingRelay.Platform.Windows;

public sealed record ConfigBackupBundle(int FormatVersion, string AppVersion, DateTimeOffset ExportedAtUtc,
    bool ContainsCredentials, RelaySettings Settings);
public sealed record ConfigImportPreview(string Token, string SourceName, DateTimeOffset? ExportedAtUtc,
    string? SourceAppVersion, int ProfileCount, int RuleCount, int FailoverGroupCount, int ChannelCount,
    int SubscriptionCount, bool NeedsCredentialReentry, string[] Warnings);
public sealed record BackupFileInfo(string FileName, DateTimeOffset CreatedAtUtc, long SizeBytes);
public sealed record ImportResult(SettingsResult Config, string RollbackBackupFile);

public sealed class ConfigBackupService(AtomicSettingsStore store, string? root = null)
{
    private const int MaxImportBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Json = new(AtomicSettingsStore.Json) { WriteIndented = false };
    static ConfigBackupService() => Json.Converters.Insert(0, new BackupAuthMode());

    // Format 1 uses the RFC identifier for SOCKS authentication so the entire export is safe to inspect.
    private sealed class BackupAuthMode : JsonConverter<ProxyAuthType>
    {
        public override ProxyAuthType Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.GetString() switch
            {
                "None" => ProxyAuthType.None,
                "Basic" => ProxyAuthType.Basic,
                "RFC1929" or nameof(ProxyAuthType.UsernamePassword) => ProxyAuthType.UsernamePassword,
                _ => throw new JsonException()
            };

        public override void Write(Utf8JsonWriter writer, ProxyAuthType value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value == ProxyAuthType.UsernamePassword ? "RFC1929" : value.ToString());
    }

    private static readonly Regex FilePattern = new(@"\A(?:pre-import|backup)-[0-9]{8}-[0-9]{6}(?:-[0-9]{7})?\.json\z");
    private readonly string directory = Path.Combine(root ?? (Path.GetFileName(store.DirectoryPath) == "config"
        ? Path.GetDirectoryName(Path.GetFullPath(store.DirectoryPath))! : store.DirectoryPath), "backups");
    private sealed record Pending(string Token, RelaySettings Settings, DateTimeOffset Deadline);
    private Pending? pending;

    private static RelaySettings Sanitize(RelaySettings data)
    {
        if (data.Profiles == null || data.Profiles.Any(p => p == null) ||
            data.ClientChannels?.Any(c => c is { IsolateBridge: false } && (c.ProfileId != null || !c.CageGuardEnabled)) == true) throw Unsafe();
        return AtomicSettingsStore.Validate(data with
        {
            HasIpPurityApiKey = false,
            Profiles = [.. data.Profiles.Select(p => p with { HasCredential = false, UsernameHint = null })]
        });
    }

    private static void Check(JsonElement item)
    {
        switch (item.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in item.EnumerateObject())
                {
                    if (prop.Name == "hasIpPurityApiKey" && prop.Value.ValueKind == JsonValueKind.False) continue;
                    if (prop.Name is not ("containsCredentials" or "hasCredential" or "monthlyTokenBudget") &&
                        Regex.IsMatch(prop.Name, "password|passwd|secret|token|credential|api.?key|authorization",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) throw Unsafe();
                    if (prop.Name == "authType" && prop.Value.ValueKind == JsonValueKind.String &&
                        prop.Value.GetString() == nameof(ProxyAuthType.UsernamePassword)) continue;
                    Check(prop.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var child in item.EnumerateArray()) Check(child);
                break;
            case JsonValueKind.String:
                var text = item.GetString()!;
                if (text.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                    Regex.IsMatch(text, @"(?i)(?:auth|credentials|creds|accounts)\.json|(?:secret|token|api.?key)\s*[:=]",
                        RegexOptions.NonBacktracking) || LogRedactor.Clean(text).Contains("[redacted]", StringComparison.Ordinal))
                    throw Unsafe();
                break;
        }
    }

    public static string Export(RelaySettings settings)
    {
        var bundle = new ConfigBackupBundle(1, VersionInfo.CurrentVersion, DateTimeOffset.UtcNow, false, Sanitize(settings));
        string json = JsonSerializer.Serialize(bundle, Json);
        if (json.Contains("password", StringComparison.OrdinalIgnoreCase)) throw Unsafe();
        _ = Parse(json);
        return json;
    }

    private static ConfigBackupBundle Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxImportBytes) throw Unsafe();
        try
        {
            using var document = JsonDocument.Parse(json);
            Check(document.RootElement);
            var bundle = document.RootElement.Deserialize<ConfigBackupBundle>(Json);
            if (bundle is not { FormatVersion: 1, ContainsCredentials: false, AppVersion.Length: > 0 and <= 64 } ||
                bundle.ExportedAtUtc == default) throw Unsafe();
            return bundle with { Settings = Sanitize(bundle.Settings) };
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        { throw Unsafe(); }
    }

    public ConfigImportPreview PreviewImport(string json, string sourceName)
    {
        Interlocked.Exchange(ref pending, null);
        var bundle = Parse(json);
        var s = bundle.Settings;
        var token = Guid.NewGuid().ToString("N");
        bool needs = s.Profiles.Any(p => p.AuthType != ProxyAuthType.None);
        Interlocked.Exchange(ref pending, new(token, s, DateTimeOffset.UtcNow.AddMinutes(10)));
        return new(token, Path.GetFileName(sourceName), bundle.ExportedAtUtc, bundle.AppVersion, s.Profiles.Length,
            s.Rules.Length, s.FailoverGroups.Length, s.ClientChannels.Length, s.Subscriptions.Length, needs,
            needs ? ["代理凭据未导入，请重新输入。"] : []);
    }

    public Task<ImportResult> ApplyImportAsync(string token, CancellationToken ct = default)
    {
        var item = Volatile.Read(ref pending);
        if (item == null || item.Token != token || item.Deadline <= DateTimeOffset.UtcNow ||
            Interlocked.CompareExchange(ref pending, null, item) != item) throw Unsafe();
        return ReplaceAsync(item.Settings, ct);
    }

    private async Task<ImportResult> ReplaceAsync(RelaySettings next, CancellationToken ct)
    {
        string rollback = "";
        var result = await store.UpdateAsync(current =>
        {
            rollback = Path.GetFileName(SaveLocal(current, "pre-import"));
            return next;
        }, ct);
        return new(result, rollback);
    }

    private void CheckExternal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal) || path[2..].Contains(':') ||
            !SamePath(Path.GetExtension(path), ".json") ||
            path.Split('\\', '/').Any(p => p.EndsWith('.') || p.EndsWith(' ') ||
                p.ToLowerInvariant() is ".codex" or ".claude" or ".gemini" or "secrets" or "recovery") ||
            SamePath(path, Path.GetFullPath(Path.Combine(store.DirectoryPath, "settings.json"))) ||
            SamePath(path, Path.GetFullPath(Path.Combine(directory, "..", "config", "settings.json"))))
            throw Unsafe();
        string relative = Path.GetRelativePath(directory, path);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith(@"..\", StringComparison.Ordinal) &&
            !FilePattern.IsMatch(relative)) throw Unsafe();
    }

    private enum Operation { Import, Export, Snapshot, Restore, Inspect, Prune }

    private T WithFile<T>(DirectoryLease parent, string name, Operation operation, Func<FileStream, T> action)
    {
        bool external = operation is Operation.Import or Operation.Export;
        bool write = operation is Operation.Export or Operation.Snapshot;
        if (!external && !FilePattern.IsMatch(name)) throw Unsafe();
        string path = Path.Combine(parent.FinalDirectory, name);
        if (external) CheckExternal(path);
        // OPEN_ALWAYS preserves existing bytes until the final handle has passed every check.
        var mode = operation switch
        {
            Operation.Export => FileMode.OpenOrCreate,
            Operation.Snapshot => FileMode.CreateNew,
            _ => FileMode.Open
        };
        using var stream = parent.OpenFile(name, mode, write, operation is Operation.Prune or Operation.Snapshot,
            actual =>
            {
                if (external) CheckExternal(actual);
                else if (!FilePattern.IsMatch(Path.GetFileName(actual))) throw Unsafe();
            });
        return action(stream);
    }

    private T External<T>(string path, Operation operation, Func<FileStream, T> action) => Guard(() =>
    {
        CheckExternal(path);
        var full = Path.GetFullPath(path);
        CheckExternal(full);
        using var parent = new DirectoryLease(Path.GetDirectoryName(full)!, false);
        return WithFile(parent, Path.GetFileName(full), operation, action);
    });

    private static string Read(FileStream stream)
    {
        byte[] buffer = new byte[MaxImportBytes + 1];
        int count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (count > MaxImportBytes) throw Unsafe();
        return new UTF8Encoding(false, true).GetString(buffer, 0, count).TrimStart('\uFEFF');
    }

    private static void Write(FileStream stream, string json)
    {
        stream.SetLength(0);
        stream.Write(Encoding.UTF8.GetBytes(json));
        stream.Flush(true);
    }

    public string ReadImportFile(string sourcePath) => External(sourcePath, Operation.Import, Read);

    public void WriteExportFile(string targetPath, string json)
    {
        _ = Parse(json);
        External(targetPath, Operation.Export, stream => { Write(stream, json); return true; });
    }

    public string ExportLocal(RelaySettings settings) => SaveLocal(settings, "backup");

    private string SaveLocal(RelaySettings settings, string prefix) => Guard(() =>
    {
        var json = Export(settings);
        using var parent = new DirectoryLease(directory, true);
        var name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff", System.Globalization.CultureInfo.InvariantCulture);
        name = $"{prefix}-{name}.json";
        WithFile(parent, name, Operation.Snapshot, stream =>
        {
            // An interrupted write must not leave a partial restore point.
            DeleteOnClose(stream, true);
            Write(stream, json);
            DeleteOnClose(stream, false);
            return true;
        });
        if (prefix == "pre-import")
            foreach (var file in ListBackups(parent).Where(b => b.FileName.StartsWith("pre-import-", StringComparison.Ordinal)).Skip(20))
                WithFile(parent, file.FileName, Operation.Prune, stream => { DeleteOnClose(stream, true); return true; });
        return Path.Combine(parent.FinalDirectory, name);
    });

    public BackupFileInfo[] ListBackups() => Guard(() =>
    {
        using var parent = new DirectoryLease(directory, true);
        return ListBackups(parent);
    });

    private BackupFileInfo[] ListBackups(DirectoryLease parent) =>
        [.. Directory.EnumerateFiles(parent.FinalDirectory, "*.json")
            .Select(f => Path.GetFileName(f)).Where(name => FilePattern.IsMatch(name))
            .Select(name => WithFile(parent, name, Operation.Inspect, stream =>
                new BackupFileInfo(name, File.GetLastWriteTimeUtc(stream.SafeFileHandle), stream.Length)))
            .OrderByDescending(f => f.CreatedAtUtc).ThenByDescending(f => f.FileName)];

    public async Task<ImportResult> RestoreBackupAsync(string fileName, CancellationToken ct = default)
    {
        var json = Guard(() =>
        {
            if (!FilePattern.IsMatch(fileName)) throw Unsafe();
            using var parent = new DirectoryLease(directory, false);
            return WithFile(parent, fileName, Operation.Restore, Read);
        });
        return await ReplaceAsync(Parse(json).Settings, ct);
    }
}
