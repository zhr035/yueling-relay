namespace YueLingRelay.Core;

public enum BillingCycle { Monthly, Yearly, CustomDays, Prepaid }
public enum ExpiryStatus { Active, ExpiringSoon, Critical, Expired }
public sealed record SubscriptionStatus(SubscriptionPlan Plan, int DaysRemaining, double ProgressPercent, ExpiryStatus ExpiryStatus);
public sealed record SubscriptionPlan(string Id, AiVendor Vendor, string Name, string PlanTier, BillingCycle BillingCycle,
    DateOnly RenewalDate, int CycleDays = 30, bool AutoRenew = false, decimal Price = 0, string Currency = "USD",
    long? MonthlyTokenBudget = null, string Notes = "")
{
    public void Validate()
    {
        if (Id is not { Length: > 0 and <= 64 } || !Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            || string.IsNullOrWhiteSpace(Name) || Name.Length > 96 || PlanTier is not { Length: <= 96 }
            || Notes is not { Length: <= 512 } || !Enum.IsDefined(Vendor) || !Enum.IsDefined(BillingCycle)
            || Price < 0 || Currency is not { Length: 3 } || !Currency.All(char.IsAsciiLetter)
            || MonthlyTokenBudget < 0 || CycleDays is < 1 or > 3650 || RenewalDate.Year is < 100 or > 9989)
            throw new ArgumentException("Invalid subscription");
    }

    private DateOnly Shift(int n) => BillingCycle switch
    {
        BillingCycle.Monthly => RenewalDate.AddMonths(n),
        BillingCycle.Yearly => RenewalDate.AddYears(n),
        _ => RenewalDate.AddDays(n * CycleDays)
    };

    public SubscriptionPlan Renew() => this with { RenewalDate = Shift(1) };
    public SubscriptionStatus Evaluate(DateOnly today)
    {
        int days = RenewalDate.DayNumber - today.DayNumber;
        int length = RenewalDate.DayNumber - Shift(-1).DayNumber;
        return new(this, days, Math.Clamp(100d * (length - days) / length, 0, 100), days switch
        {
            < 0 => ExpiryStatus.Expired, <= 3 => ExpiryStatus.Critical,
            <= 7 => ExpiryStatus.ExpiringSoon, _ => ExpiryStatus.Active
        });
    }
}

public sealed record Tokens(long Input = 0, long Cached = 0, long CacheWrite = 0, long Output = 0,
    long Reasoning = 0, long Total = 0)
{
    public static Tokens operator +(Tokens a, Tokens b) => new(a.Input + b.Input, a.Cached + b.Cached,
        a.CacheWrite + b.CacheWrite, a.Output + b.Output, a.Reasoning + b.Reasoning, a.Total + b.Total);
}
public sealed record UsageWindows(Tokens FiveHours, Tokens Today, Tokens SevenDays, Tokens ThirtyDays);
public sealed record RateWindow(double UsedPercent, int WindowMinutes, DateTimeOffset? ResetsAt, long? RemainingSeconds);
public sealed record Credits(bool HasCredits, bool Unlimited, string? Balance);
public sealed record RateLimits(DateTimeOffset Timestamp, string? PlanType, RateWindow? Primary, RateWindow? Secondary, Credits? Credits);
public sealed record ModelUsage(string Model, Tokens Tokens, double SharePercent, decimal EstimatedUsd);
public sealed record Activity(string Source, int Entries, int Day, int Week, int Month);
public sealed record UsageReport(DateTimeOffset ScannedAt, UsageWindows Codex, RateLimits? RateLimits,
    UsageWindows Claude, ModelUsage[] Models, Activity[] Activity, SubscriptionStatus[] Subscriptions, int Skipped);
