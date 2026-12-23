namespace YueLingRelay.Core;

public enum IpNetworkType { Unknown, Residential, Isp, Mobile, Business, Datacenter }
public enum IpPurityGrade { Unknown, Clean, Good, Moderate, HighRisk }
public enum AiAvailabilityState { Unknown, Available, RegionRestricted, RateLimited, Blocked, Unreachable }

public sealed record AiAvailabilityCheck(AiVendor Vendor, string DisplayName, AiAvailabilityState State,
    int? HttpStatus, string? EdgeLoc, string? EdgeColo, long LatencyMs, string Summary);

public sealed record IpPurityReport(string ProfileId, string ProfileName, string? AppKey,
    string? ExitIp, string? CountryCode, string? CountryName, string? Region, string? City,
    string? Asn, string? Organization, IpNetworkType NetworkType, bool? IsResidential, bool? IsHosting,
    bool? IsProxyOrVpn, bool? IsTor, bool? IsAbuser, int? RiskScore, int? PurityScore, IpPurityGrade Grade,
    string ProviderSource, bool HasDeepIntel, string? CloudflareExitIp, string? CloudflareLoc,
    string? CloudflareColo, bool? RouteConsistent, AiAvailabilityCheck[] Services,
    DateTimeOffset CheckedAtUtc, string? Error, string Disclaimer, AiVendor[]? ExcludedVendors = null)
{
    public AiVendor[] ExcludedVendors { get; init; } = ExcludedVendors ?? [];
}
