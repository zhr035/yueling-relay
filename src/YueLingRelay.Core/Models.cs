using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YueLingRelay.Core;

public enum ProxyProtocol { Direct, Http, Https, Socks5 }
public enum RouteMode { Direct, Proxy }
public enum InstallationKind { MsixStore, MsixOffline, Portable, StandaloneExe, CodexCli, Custom, ClaudeCli, AntigravityCli, GeminiCli }
public enum LaunchMode { FollowDefault, CleanLaunch, BridgeDirect, BridgeProxy }
public enum BindingState { Unbound, Listening, Bound, Degraded, Failed }
public enum ErrorCode
{
    YL1001 = 1001, // Invalid request
    YL1002 = 1002, // Unsupported method
    YL2001 = 2001, // Discovery
    YL2002 = 2002, // Inspection
    YL3001 = 3001, // Bridge
    YL3002 = 3002, // Unsupported upstream
    YL3003 = 3003, // Missing installation
    YL3004 = 3004, // Timeout
    YL3010 = 3010, // HTTP authentication
    YL3011 = 3011, // SOCKS authentication
    YL3012 = 3012, // Upstream transport or protocol
    YL3013 = 3013, // Missing credentials
    YL3014 = 3014, // TLS validation
    YL3015 = 3015, // Recursive route
    YL3016 = 3016, // Rejected by rule
    YL3020 = 3020, // Cage locked
    YL3021 = 3021, // Launch verification failed
    YL3022 = 3022, // Bridge capacity overloaded
    YL3023 = 3023, // Exit identity or same-family comparison unavailable
    YL3024 = 3024, // Local listener authentication unavailable or incompatible
    YL4002 = 4002, // Hotkey unavailable
    YL4102 = 4102, // Unsafe file path
    YL4104 = 4104, // Update integrity or policy violation
    YL3999 = 3999  // Unexpected host failure
}

public sealed record ProxyProfile
{
    public ProxyProtocol Protocol { get; }
    public string? Host { get; }
    public int Port { get; }

    public ProxyProfile(ProxyProtocol protocol, string? host = null, int port = 0)
    {
        if (!Enum.IsDefined(protocol) || (protocol == ProxyProtocol.Direct
            ? host != null || port != 0
            : Uri.CheckHostName(host) == UriHostNameType.Unknown || port is < 1 or > 65535))
            throw new ArgumentException("Invalid proxy endpoint");
        (Protocol, Host, Port) = (protocol, host, port);
    }
}

public sealed record RouteSnapshot(ProxyProfile Profile, long Generation = 0, string ProfileId = "direct",
    string ProfileName = "Direct", ProxyAuthType AuthType = ProxyAuthType.None, DnsMode DnsMode = DnsMode.Remote,
    bool HasCredential = false)
{
    public ProxyProfile Profile { get; } = Profile ?? throw new ArgumentNullException(nameof(Profile));
    public Profile[] Profiles { get; init; } = [];
    public RoutingRule[] Rules { get; init; } = [];
    public FailoverGroup[] FailoverGroups { get; init; } = [];
    public RouteMode Mode => Profile.Protocol == ProxyProtocol.Direct ? RouteMode.Direct : RouteMode.Proxy;
}

public sealed class RouteSnapshotStore
{
    private RouteSnapshot current = new(new(ProxyProtocol.Direct));
    public RouteSnapshot Current => Volatile.Read(ref current);
    public RouteSnapshot Exchange(RouteSnapshot next) =>
        Interlocked.Exchange(ref current, next ?? throw new ArgumentNullException(nameof(next)));
}

public sealed record LaunchCapabilities(bool SupportsAliasLaunch, bool SupportsExeLaunch);
public sealed record AppInstallation(InstallationKind Kind, string Executable, LaunchCapabilities Capabilities,
    string? Version = null, string? PackageFamilyName = null, string? AppUserModelId = null,
    string? ExecutionAlias = null, string? AliasPath = null, AiVendor Vendor = AiVendor.Codex, string? DisplayName = null)
{
    public string AppKey
    {
        get
        {
            string key = (AppUserModelId ?? Executable).Trim().Replace('/', '\\').ToLowerInvariant();
            return key.Length <= 256 ? key : "app-" + Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        }
    }
    public bool IsCli => Kind is InstallationKind.CodexCli or InstallationKind.ClaudeCli
        or InstallationKind.AntigravityCli or InstallationKind.GeminiCli;
}
public sealed record DiscoveryResult(IReadOnlyList<AppInstallation> Installations, bool CliConfigExists, bool LegacyConfigExists);
public sealed record BridgeStatus(string? Address, int ActiveTunnels, long TotalConnections, string? LastConnection,
    long Generation, string ActiveProfileId, string ActiveProfileName, ProxyProtocol ActiveProtocol,
    int OldGenerationTunnels, long BytesSent, long BytesReceived, BindingState BindingState, ErrorCode? LastErrorCode,
    int EnabledRules = 0, long EstablishedTunnels = 0, long CurrentGenerationEstablishedTunnels = 0, bool LocalProxyAuthActive = false);
public sealed record ProxyKeyState(string Key, bool Present, string? Hash);
public sealed record EnvironmentSnapshot(ProxyKeyState[] Process, ProxyKeyState[] User, int HkcuWrites = 0, EnvironmentFinding[]? Findings = null);
public sealed record LaunchRequest(string Executable, LaunchMode Mode, IPEndPoint? Bridge, TimeSpan Timeout,
    bool CaptureUntilExit = false, string? WorkingDirectory = null, string? CliPath = null, bool ObserveStartup = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ILocalProxyGrant? LocalProxyGrant { get; init; }
    public string[] Arguments { get; init; } = [];
}
public sealed record LaunchResult(int Pid, int? ExitCode, string Stdout, string Stderr)
{
    public DateTimeOffset? StartedAtUtc { get; init; }
    public TimeSpan? ExitAfter { get; init; }
}

public sealed record HostRpcRequest(string Jsonrpc, long Id, string Method, JsonElement Params);
public sealed record HostRpcError(int Code, string Message, ErrorCode Data);
public sealed record HostRpcResponse<T>(long? Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] T? Result,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HostRpcError? Error = null)
{
    public string Jsonrpc => "2.0";
}
