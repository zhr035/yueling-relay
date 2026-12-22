using System.Text.Json;
using System.Text.Json.Serialization;
using YueLingRelay.Core;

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
    public string DirectoryPath { get; } = directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YueLingRelay", "config");
    private string FilePath => Path.Combine(DirectoryPath, "settings.json");
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile SettingsResult? current;
    public RelaySettings Current => current?.Settings ?? RelaySettings.Default;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    private static RelaySettings Validate(RelaySettings data)
    {
        data.Validate();
        if (data.CustomInstallations.Any(path => !LocalExecutable.Valid(path, false)))
            throw new ArgumentException("Invalid executable");
        return data;
    }

    private static RelaySettings Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 8 * 1024 * 1024) throw new JsonException();
        return Validate(JsonSerializer.Deserialize<RelaySettings>(file, Json) ?? throw new JsonException());
    }

    private SettingsResult Load()
    {
        if (!File.Exists(FilePath)) return new(RelaySettings.Default, null);
        try { return new(Read(FilePath), null); }
        catch (Exception e) when (e is ArgumentException or JsonException)
        {
            string quarantine = Path.Combine(DirectoryPath, $"settings.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfffffff}.json");
            File.Move(FilePath, quarantine);
            RelaySettings? backup = null;
            if (File.Exists(FilePath + ".bak"))
            {
                try { backup = Read(FilePath + ".bak"); }
                catch (Exception bad) when (bad is ArgumentException or JsonException)
                { System.Diagnostics.Trace.TraceWarning("Invalid backup: {0}", bad.GetType().Name); }
            }
            if (backup != null) Save(backup, default);
            return new(backup ?? RelaySettings.Default, new("YL4001", quarantine, backup != null));
        }
    }

    private void Save(RelaySettings settings, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(Validate(settings), Json);
        if (bytes.Length > 8 * 1024 * 1024) throw new ArgumentException("Settings too large");
        Directory.CreateDirectory(DirectoryPath);
        string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(FilePath)) File.Replace(temp, FilePath, FilePath + ".bak");
            else File.Move(temp, FilePath);
        }
        finally { File.Delete(temp); }
    }

    public Task<SettingsResult> GetAsync(CancellationToken token = default) => UpdateAsync(null, token);

    public async Task<SettingsResult> UpdateAsync(Func<RelaySettings, RelaySettings>? change, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                current ??= Load();
                if (change != null)
                {
                    var next = change(current.Settings);
                    Save(next, token);
                    current = current with { Settings = next };
                }
                return current;
            }, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }
}
