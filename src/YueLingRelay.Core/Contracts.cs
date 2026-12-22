namespace YueLingRelay.Core;

public interface IProxyBridge : IAsyncDisposable
{
    BridgeStatus Status { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IInstallationProvider
{
    Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default);
}

public interface IInstallationDiscovery
{
    Task<DiscoveryResult> ScanAsync(CancellationToken cancellationToken = default);
}

public interface IProcessLauncher
{
    Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default);
}

public interface IEnvironmentInspector
{
    Task<EnvironmentSnapshot> InspectAsync(CancellationToken cancellationToken = default);
}
