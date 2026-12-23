namespace YueLingRelay.Core;

public enum DiagnosticLayer
{
    LocalNetwork, ProxyConfig, ProxyDns, ProxyTcp, ProxyHandshake, ProxyAuth,
    TunnelConnect, TargetTls, HttpReachability
}
public enum DiagnosticState { Passed, Warning, Failed, Skipped }
public sealed record DiagnosticStep(DiagnosticLayer Layer, DiagnosticState State, long Milliseconds,
    string Detail, ErrorCode? ErrorCode = null, int? HttpStatus = null);
public sealed record EndpointReport(string Host, int Port, DiagnosticStep[] Steps,
    AiVendor Vendor = AiVendor.Codex, DiagnosticLayer? FailedLayer = null, string? FailedReason = null,
    ErrorCode? PrimaryError = null);
public sealed record VendorDiagnosticSummary(AiVendor Vendor, string VendorName, DiagnosticState OverallState,
    DiagnosticLayer? FirstFailedLayer, string Summary, EndpointReport[] Endpoints);
public sealed record DiagnosticReport(string ProfileId, BindingState BindingState, EndpointReport[] Endpoints,
    EnvironmentSnapshot? Environment, DateTimeOffset CheckedAt, string? ScopeVendor = null,
    VendorDiagnosticSummary[] VendorSummaries = null!, string? AppKey = null, AiVendor[]? ExcludedVendors = null)
{
    public VendorDiagnosticSummary[] VendorSummaries { get; init; } = VendorSummaries ?? [];
    public AiVendor[] ExcludedVendors { get; init; } = ExcludedVendors ?? [];
}
public sealed record EnvironmentFinding(string Scope, string Key, string Status, bool Differs);
