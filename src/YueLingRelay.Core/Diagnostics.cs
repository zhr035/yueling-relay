namespace YueLingRelay.Core;

public enum DiagnosticLayer
{
    LocalNetwork, ProxyConfig, ProxyDns, ProxyTcp, ProxyHandshake, ProxyAuth,
    TunnelConnect, TargetTls, HttpReachability
}
public enum DiagnosticState { Passed, Warning, Failed, Skipped }
public sealed record DiagnosticStep(DiagnosticLayer Layer, DiagnosticState State, long Milliseconds,
    string Detail, ErrorCode? ErrorCode = null, int? HttpStatus = null);
public sealed record EndpointReport(string Host, int Port, DiagnosticStep[] Steps);
public sealed record DiagnosticReport(string ProfileId, BindingState BindingState, EndpointReport[] Endpoints,
    EnvironmentSnapshot? Environment, DateTimeOffset CheckedAt);
public sealed record EnvironmentFinding(string Scope, string Key, string Status, bool Differs);
