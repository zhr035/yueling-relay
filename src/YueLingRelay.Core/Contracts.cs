namespace YueLingRelay.Core;

// A launch receives a single-use capability, never the verifier or a serializable password.
public interface ILocalProxyGrant : IDisposable
{
    string TakeProxyUrl(System.Net.IPEndPoint endpoint);
}

public interface IAuthenticatedListener
{
    Task<ILocalProxyGrant> StartAuthenticatedAsync(CancellationToken cancellationToken = default);
}

public interface IProxyBridge : IAsyncDisposable
{
    bool IsBreakerTripped { get; }
    ErrorCode? BreakerError { get; }
    Task<int> TripBreakerAsync(ErrorCode code, CancellationToken ct = default);
    void ResetBreaker();
    Task<SwitchResult> SwitchRouteAsync(RouteSnapshot next, SwitchMode mode, CancellationToken ct = default);
    BridgeConnectionsSnapshot GetConnectionsSnapshot();
    Task<int> CloseOldConnectionsAsync(CancellationToken ct = default);
    Task<bool> CloseConnectionAsync(long connectionId, CancellationToken ct = default);
    BridgeStatus Status { get; }
    Task StartAsync(CancellationToken cancellationToken = default);
    Task StopAsync(CancellationToken cancellationToken = default);
}

public interface IInstallationProvider
{
    Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppInstallation>> FindAsync(IReadOnlyCollection<AiVendor>? excludedVendors,
        CancellationToken cancellationToken = default) => FindAsync(cancellationToken);
}

public interface IInstallationDiscovery
{
    Task<DiscoveryResult> ScanAsync(CancellationToken cancellationToken = default);
    Task<DiscoveryResult> ScanAsync(IReadOnlyCollection<AiVendor>? excludedVendors,
        CancellationToken cancellationToken = default) => ScanAsync(cancellationToken);
}

public interface IProcessLauncher
{
    Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default);
}

public interface IEnvironmentInspector
{
    Task<EnvironmentSnapshot> InspectAsync(CancellationToken cancellationToken = default);
}
