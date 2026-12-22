namespace YueLingRelay.Core;

public enum ProxyAuthType { None, Basic, UsernamePassword }
public enum DnsMode { Remote, Local }
public enum SwitchMode { Graceful, ReconnectOld }
public enum ConnectionState { Active, Closed, Failed }
public enum HandshakeStage { Tcp, Tls, Auth, Protocol, Ready }

public sealed record ProxyCredential(string Username, string Password)
{
    public ProxyProfile? Endpoint { get; init; }
    public override string ToString() => "[credential]";
}

public interface ICredentialProvider
{
    Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct = default);
}

public interface ICredentialStore : ICredentialProvider
{
    Task SaveAsync(string profileId, ProxyCredential value, CancellationToken ct = default);
    Task DeleteAsync(string profileId, CancellationToken ct = default);
    Task<bool> HasAsync(string profileId, CancellationToken ct = default);
}

public sealed class ProxyException(ErrorCode code, HandshakeStage stage = HandshakeStage.Protocol)
    : IOException(code.ToString())
{
    public ErrorCode Code => code;
    public HandshakeStage Stage => stage;
}

public sealed record HandshakeResult(bool Success, long LatencyMs, HandshakeStage Stage, ErrorCode? ErrorCode, string Detail);
public sealed record ConnectionRecord(long Id, long Generation, string ProfileId, string ProfileName, string Method,
    string TargetHost, int TargetPort, DateTimeOffset StartedAtUtc, DateTimeOffset? EndedAtUtc, long BytesSent,
    long BytesReceived, ConnectionState State, ErrorCode? ErrorCode, string? Summary, string? RuleName = null, string? GroupName = null,
    string AppKey = "global", string AppName = "Shared Bridge");
public sealed record BridgeConnectionsSnapshot(long CurrentGeneration, int ActiveCount, int OldGenerationCount,
    long TotalBytesSent, long TotalBytesReceived, ConnectionRecord[] Active, ConnectionRecord[] Recent);
public sealed record SwitchResult(long Generation, string ActiveProfileId, int RemainingOldConnections, int ClosedOldConnections);
