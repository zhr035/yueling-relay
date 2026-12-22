using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;

namespace YueLingRelay.Desktop;

public interface IDesktopActions
{
    Task<string?> PickAsync(CancellationToken token);
    Task HideAsync(CancellationToken token);
    void CreateShortcut();
    void OpenFolder(string path);
}

public sealed class HostBridge(IProxyBridge bridge, IInstallationDiscovery discovery, IEnvironmentInspector inspector,
    AtomicSettingsStore? store = null, IDesktopActions? desktop = null, LegacyUpstreamImporter? legacy = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        AllowDuplicateProperties = false, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public AtomicSettingsStore Store { get; } = store ?? new();
    private readonly LegacyUpstreamImporter importer = legacy ?? new();
    private readonly LaunchOrchestrator launch = new(bridge, new ChildProcessLauncher());
    private readonly SemaphoreSlim operations = new(1, 1);
    private LegacyPreview[] previews = [];
    private string? picked;
    private IDesktopActions Desktop => desktop ?? throw new InvalidOperationException();

    private sealed record Toggle(bool Enabled);
    private sealed record ById(string Id);
    private sealed record ByPath(string Path);
    private sealed record Start(LaunchMode Mode, string? Target = null);
    private sealed record Cli(LaunchMode Mode, string? WorkingDirectory = null, string? Target = null);
    private sealed record BySource(string Source);

    private static string Fail(long? id, int code, ErrorCode error, string message) =>
        JsonSerializer.Serialize(new HostRpcResponse<object>(id, null, new(code, message, error)), Json);

    public Task<string> DispatchAsync(string message, CancellationToken token) =>
        Task.Run(() => DispatchCoreAsync(message, token), token);

    private async Task<string> DispatchCoreAsync(string message, CancellationToken token)
    {
        HostRpcRequest? request = null;
        try
        {
            if (message.Length > 262144 || Encoding.UTF8.GetByteCount(message) > 262144) throw new JsonException();
            request = JsonSerializer.Deserialize<HostRpcRequest>(message, Json);
            if (request is not { Jsonrpc: "2.0", Method.Length: > 0, Id: > 0 }) throw new JsonException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(request.Method == "discovery.pickExecutable" ? 180 : 15));
            var ct = deadline.Token;
            object value;
            if (request.Method == "bridge.status")
            {
                Empty(request.Params);
                value = bridge.Status;
            }
            else
            {
                await operations.WaitAsync(ct);
                try { value = await ExecuteAsync(request, ct); }
                finally { operations.Release(); }
            }
            return JsonSerializer.Serialize(new HostRpcResponse<object>(request.Id, value), Json);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        { return Fail(request?.Id, -32600, ErrorCode.YL1001, "Invalid request"); }
        catch (MissingMethodException) { return Fail(request?.Id, -32601, ErrorCode.YL1002, "Unknown method"); }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("RPC failure: {0}", ex.GetType().Name);
            var error = ex switch
            {
                TimeoutException or OperationCanceledException => ErrorCode.YL3004,
                NotSupportedException => ErrorCode.YL3002,
                FileNotFoundException => ErrorCode.YL3003,
                _ => request?.Method switch
                {
                    "discovery.scan" => ErrorCode.YL2001,
                    "env.inspect" => ErrorCode.YL2002,
                    "bridge.toggle" => ErrorCode.YL3001,
                    _ => ErrorCode.YL3999
                }
            };
            return Fail(request?.Id, -32603, error, "Host operation failed");
        }
    }

    private static void Empty(JsonElement p)
    {
        if (p.ValueKind != JsonValueKind.Undefined &&
            (p.ValueKind != JsonValueKind.Object || p.EnumerateObject().Any())) throw new JsonException();
    }

    private async Task<DiscoveryResult> ScanAsync(RelaySettings settings, CancellationToken ct)
    {
        var scan = await discovery.ScanAsync(ct).WaitAsync(ct);
        return scan with { Installations = [.. scan.Installations, .. settings.CustomInstallations.Select(path =>
            new AppInstallation(InstallationKind.Custom, path, new(false, LocalExecutable.Valid(path))))] };
    }

    private async Task<object> ExecuteAsync(HostRpcRequest request, CancellationToken ct)
    {
        var p = request.Params;
        T Args<T>(params string[] required) where T : class
        {
            if (p.ValueKind != JsonValueKind.Object || required.Any(k => !p.TryGetProperty(k, out _))) throw new JsonException();
            return p.Deserialize<T>(Json) ?? throw new JsonException();
        }
        Task<SettingsResult> Change(Func<RelaySettings, RelaySettings> change) => Store.UpdateAsync(change, ct);
        switch (request.Method)
        {
            case "bridge.toggle":
                if (Args<Toggle>("enabled").Enabled) await bridge.StartAsync(ct);
                else await bridge.StopAsync(ct);
                return bridge.Status;
            case "env.inspect": Empty(p); return await inspector.InspectAsync(ct).WaitAsync(ct);
            case "window.hideToTray": Empty(p); await Desktop.HideAsync(ct); return true;
            case "launch.createShortcut": Empty(p); Desktop.CreateShortcut(); return true;
            case "shell.openConfigDir":
                Empty(p);
                Directory.CreateDirectory(Store.DirectoryPath);
                Desktop.OpenFolder(Store.DirectoryPath);
                return true;
        }
        var result = await Store.GetAsync(ct);
        var settings = result.Settings;
        Profile Find()
        {
            var id = Args<ById>("id").Id;
            return settings.Profiles.FirstOrDefault(item => item.Id == id) ?? throw new JsonException();
        }
        switch (request.Method)
        {
            case "system.getBootstrap": Empty(p); return new { app = "YueLing Relay", bridge = bridge.Status, config = result };
            case "settings.get": Empty(p); return result;
            case "settings.update":
                var ui = Args<UiPreferences>("theme", "language", "personaMode", "minimizeToTrayOnClose");
                return await Change(s => s with { UiPreferences = ui });
            case "profiles.list": Empty(p); return settings.Profiles;
            case "profiles.save":
                var item = Args<Profile>("id", "name", "protocol", "host", "port", "notes");
                if (item.Id == "direct") throw new JsonException();
                return await Change(s => s with { Profiles = [.. s.Profiles.Where(o => o.Id != item.Id), item] });
            case "profiles.delete":
                var remove = Find();
                if (remove.Id == "direct") throw new JsonException();
                return await Change(s => s with { Profiles = [.. s.Profiles.Where(o => o != remove)],
                    ActiveProfileId = s.ActiveProfileId == remove.Id ? "direct" : s.ActiveProfileId });
            case "profiles.activate":
                var active = Find();
                return await Change(s => s with { ActiveProfileId = active.Id });
            case "profiles.testTcp":
                var test = Find();
                if (test.Protocol == ProxyProtocol.Direct) throw new JsonException();
                return new { latencyMs = await LocalProxyScanner.TestTcpAsync(test.Host, test.Port, ct) };
            case "profiles.scanLocal":
                Empty(p); return await new LocalProxyScanner().ScanAsync(settings.Profiles, ct);
            case "legacy.preview": Empty(p); return previews = await importer.PreviewAsync(ct);
            case "legacy.import":
                var source = Args<BySource>("source").Source;
                var preview = previews.FirstOrDefault(v => v.Source == source && (v.Profile != null || v.CodexExePath != null))
                    ?? throw new JsonException();
                return await Change(s => LegacyUpstreamImporter.Import(s, preview));
            case "discovery.scan": Empty(p); return await ScanAsync(settings, ct);
            case "discovery.pickExecutable":
                Empty(p);
                picked = null;
                picked = await Desktop.PickAsync(ct).WaitAsync(ct);
                return new { path = picked };
            case "discovery.addCustom":
                var path = Args<ByPath>("path").Path;
                if (picked != path || !LocalExecutable.Valid(path)) throw new JsonException();
                picked = null;
                return await Change(s => s with { CustomInstallations = s.CustomInstallations.Append(path)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() });
            case "discovery.removeCustom":
                var drop = Args<ByPath>("path").Path;
                if (!settings.CustomInstallations.Contains(drop)) throw new JsonException();
                return await Change(s => s with { CustomInstallations = [.. s.CustomInstallations.Where(x => x != drop)] });
            case "launch.start":
            case "launch.startCli":
                bool cli = request.Method == "launch.startCli";
                var start = cli ? Args<Cli>("mode") : null;
                var app = cli ? null : Args<Start>("mode");
                var mode = start?.Mode ?? app!.Mode;
                if (mode == LaunchMode.BridgeProxy && settings.ActiveProfileId != "direct") throw new NotSupportedException();
                var target = start?.Target ?? app?.Target;
                var installs = (await ScanAsync(settings, ct)).Installations;
                var match = installs.FirstOrDefault(i => (i.Kind == InstallationKind.CodexCli) == cli &&
                    (target == null ? cli || i.PackageFamilyName != null : target == (i.AppUserModelId ?? i.Executable)) &&
                    (cli ? !i.Executable.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) :
                        i.Capabilities.SupportsAliasLaunch || i.Capabilities.SupportsExeLaunch));
                return await launch.StartAsync(match ?? throw new FileNotFoundException(), mode, settings, ct, start?.WorkingDirectory);
            default: throw new MissingMethodException();
        }
    }
}
