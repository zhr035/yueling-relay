using System.Net;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

namespace YueLingRelay.Desktop;

public sealed partial class HostBridge
{
    private sealed record PurityTarget(string? ProfileId = null, string? AppKey = null);
    private sealed record PurityKey(string? ApiKey = null, bool Clear = false)
    {
        public override string ToString() => "[purity input]";
    }
    private sealed record ApplyUpdate(bool Silent = false);
    private sealed record CheckUpdate(UpdateRouteMode? RouteMode = null);
    private sealed record DownloadUpdate(string? AssetKind = null);
    private UpdateInstallerService? updateService = installer;
    private UpdateInstallerService Installer => LazyInitializer.EnsureInitialized(ref updateService, () =>
        new UpdateInstallerService(updates ?? new(), root ?? store?.DirectoryPath, onLaunched: onUpdateLaunched,
            temporaryBridge: TemporaryBridgeAsync));

    private IPEndPoint? UpdateEndpoint() => IPEndPoint.TryParse(bridge.Status.Address ?? "", out var address)
        ? address : null;

    private async Task<IProxyBridge?> TemporaryBridgeAsync(CancellationToken ct)
    {
        var settings = Store.Current;
        if (bridge.IsBreakerTripped || settings.ActiveProfileId == "direct") return null;
        var temporary = new LoopbackProxyBridge(connector: new CompositeUpstreamConnector(new ConfiguredCredentials(Store, secrets)));
        try
        {
            await temporary.SwitchRouteAsync(settings.Snapshot(), SwitchMode.Graceful, ct);
            await temporary.StartAsync(ct);
            return temporary;
        }
        catch { await temporary.DisposeAsync(); throw; }
    }

    public ValueTask StopUpdatesAsync() => updateService?.DisposeAsync() ?? ValueTask.CompletedTask;

    private async Task<IpPurityReport> CheckPurityAsync(RelaySettings settings, PurityTarget target, CancellationToken ct)
    {
        var status = bridge.Status;
        var id = target.ProfileId ?? settings.ActiveProfileId;
        if (target.AppKey is { } key)
        {
            if (!SameKey("global", key))
            {
                var channel = Channels(settings).FirstOrDefault(x => SameKey(key, x.AppKey)) ?? throw new JsonException();
                if (channel.IsolateBridge) status = Pool.GetOrCreateLane(channel.AppKey).Bridge.Status;
            }
            id = status.ActiveProfileId;
        }
        var profile = settings.Profiles.FirstOrDefault(x => x.Id == id) ?? throw new JsonException();
        var apiKey = settings.HasIpPurityApiKey ? await secrets.GetAsync(Profile.PurityCredentialId, ct) : null;
        var engine = purity ?? new IpPurityChecker(new CompositeUpstreamConnector(new ConfiguredCredentials(Store, secrets)));
        return await engine.CheckAsync(profile, IPEndPoint.TryParse(status.Address ?? "", out var local) ? local : null,
            target.AppKey, apiKey?.Password, ct);
    }
}
