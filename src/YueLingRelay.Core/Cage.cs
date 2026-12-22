using System.Net;

namespace YueLingRelay.Core;

public enum CageState { Disabled, Armed, Verifying, Clear, Tripped }
public enum CageTripReason { None, IpDrift, GeoViolation, DirectLeak, ProxyDropped, AuthFailed, ManualLock }
public enum AiVendor { Codex, Claude, Antigravity, Gemini, Cursor, Custom }

public sealed record CagePolicy
{
    public bool Enabled { get; init; }
    public bool FailClosedOnLaunch { get; init; } = true;
    public bool PinExitIp { get; init; } = true;
    public string? PinnedExitIp { get; init; }
    public bool TripOnIpDrift { get; init; } = true;
    public bool RejectDirectLeak { get; init; } = true;
    public string[] AllowedCountries { get; init; } = [];
    public string[] BlockedCountries { get; init; } = ["CN", "HK", "MO", "RU", "KP", "IR", "BY"];
    public int CheckIntervalSeconds { get; init; } = 30;

    public void Validate()
    {
        static bool Valid(string[] codes) => codes is { Length: <= 256 } &&
            codes.All(s => s is { Length: 2 } && s.All(char.IsAsciiLetter));
        if (!Valid(AllowedCountries) || !Valid(BlockedCountries) || CheckIntervalSeconds is < 10 or > 300 ||
            PinnedExitIp != null && !IPAddress.TryParse(PinnedExitIp, out _))
            throw new ArgumentException("Invalid cage policy");
    }
}
public sealed record EgressIdentity(string ExitIp, string? CountryCode, string? Region, string? Asn,
    string? Organization, DateTimeOffset CheckedAtUtc, string? DirectIp = null, bool DirectLeak = false);
public sealed record CageEvent(DateTimeOffset TimestampUtc, CageState State, CageTripReason Reason,
    string? PreviousIp, string? CurrentIp, string? CountryCode, int ClosedConnections, string Summary);
public sealed record CageStatus(CageState State, CageTripReason TripReason, EgressIdentity? Baseline,
    EgressIdentity? LastCheck, int ConsecutiveFailures, int TotalTrips, DateTimeOffset? LastTrippedAtUtc,
    CageEvent[] RecentEvents);
public interface IEgressProbe
{
    Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct);
}
public interface ICageGuard
{
    CageStatus Status { get; }
    Task<bool> VerifyNowAsync(CancellationToken ct = default);
}
