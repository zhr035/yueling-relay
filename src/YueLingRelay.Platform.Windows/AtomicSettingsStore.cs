using System.Text.Json;
using System.Text.Json.Serialization;
using YueLingRelay.Core;
using static YueLingRelay.Platform.Windows.VerifiedFilePath;

namespace YueLingRelay.Platform.Windows;

public static class LocalExecutable
{
    public static bool Valid(string path, bool checkFile = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        var normal = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        return normal.Length >= 7 && char.IsAsciiLetter(normal[0]) && normal[1] == ':' &&
            normal[2] is '\\' or '/' && !normal[2..].Contains(':') && !normal.Contains('\0') &&
            (!checkFile || new DriveInfo(normal[..3]).DriveType != DriveType.Network && File.Exists(path));
    }
}

public sealed class AtomicSettingsStore(string? directory = null)
{
    public string DirectoryPath { get; } = directory ?? Path.Combine(AppDataRootResolver.DataRoot(), "config");
    public string DataRoot => Path.GetFileName(DirectoryPath) == "config"
        ? Path.GetDirectoryName(Path.GetFullPath(DirectoryPath))! : DirectoryPath;
    private const string Active = "settings.json", Backup = "settings.json.bak";
    private const int MaxSettingsBytes = 8 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile SettingsResult? current;
    public RelaySettings Current => current?.Settings ?? RelaySettings.Default;

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal static RelaySettings Validate(RelaySettings data)
    {
        data.Validate();
        if (data.CustomInstallations.Any(path => !LocalExecutable.Valid(path, false)))
            throw new ArgumentException("Invalid executable");
        return data;
    }

    private static RelaySettings Read(FileStream file)
    {
        // The verified handle excludes concurrent writers for the entire read.
        if (file.Length > MaxSettingsBytes) throw new JsonException();
        return Validate(JsonSerializer.Deserialize<RelaySettings>(file, Json) ?? throw new JsonException());
    }

    private SettingsResult Load(DirectoryLease parent)
    {
        // Check both names even for cached reads, before invoking any update callback.
        using var backup = parent.OpenExisting(Backup);
        using var active = parent.OpenExisting(Active, deleteAccess: current == null);
        if (current != null) return current;
        if (active == null) return new(RelaySettings.Default, null);
        try { return new(Read(active), null); }
        catch (Exception e) when (e is ArgumentException or JsonException)
        {
            string quarantine = $"settings.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}.json";
            parent.Rename(active, Active, quarantine, replace: false);
            RelaySettings? restored = null;
            if (backup != null)
            {
                try { restored = Read(backup); }
                catch (Exception bad) when (bad is ArgumentException or JsonException)
                { System.Diagnostics.Trace.TraceWarning("Invalid backup: {0}", bad.GetType().Name); }
            }
            if (restored != null) Save(parent, restored, default);
            return new(restored ?? RelaySettings.Default,
                new("YL4001", Path.Combine(parent.FinalDirectory, quarantine), restored != null));
        }
    }

    internal static void WriteAtomic(DirectoryLease parent, string target, Action<FileStream> write,
        Action? beforeRename = null)
    {
        string temp = $"{target}.{Guid.NewGuid():N}.tmp";
        using var file = parent.OpenFile(temp, FileMode.CreateNew, write: true, deleteAccess: true);
        try
        {
            write(file);
            file.Flush(flushToDisk: true);
            beforeRename?.Invoke();
            parent.Rename(file, temp, target, replace: true);
        }
        catch
        {
            DeleteOnClose(file, true);
            throw;
        }
    }

    private static void Save(DirectoryLease parent, RelaySettings settings, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Validate(settings), Json);
        if (bytes.Length > MaxSettingsBytes) throw new ArgumentException("Settings too large");
        Guard(() =>
        {
            // The callback may have run after the initial load. Recheck both targets.
            parent.OpenExisting(Backup)?.Dispose();
            using var previous = parent.OpenExisting(Active);
            if (previous?.Length > MaxSettingsBytes) throw Unsafe();
            WriteAtomic(parent, Active, file => file.Write(bytes), () =>
            {
                token.ThrowIfCancellationRequested();
                if (previous == null) return;
                WriteAtomic(parent, Backup, previous.CopyTo);
                previous.Dispose();
            });
            return true;
        });
    }

    public Task<SettingsResult> GetAsync(CancellationToken token = default) => UpdateAsync(null, token);

    public async Task<SettingsResult> UpdateAsync(Func<RelaySettings, RelaySettings>? change, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var parent = Guard(() =>
                {
                    try { return new DirectoryLease(DirectoryPath, create: change != null); }
                    catch (DirectoryNotFoundException) when (change == null) { return null; }
                });
                if (parent == null) return current ??= new(RelaySettings.Default, null);
                current = Guard(() => Load(parent));
                if (change != null)
                {
                    var next = change(current.Settings);
                    Save(parent, next, token);
                    current = current with { Settings = next };
                }
                return current;
            }, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
