namespace YueLingRelay.Core;

public enum SubscriptionLifecycleState { Active, Paused, CanceledUntilExpiry, Trial, Expired }
public enum BillingCycle { Monthly, Yearly, CustomDays, Prepaid }
public enum ExpiryStatus { Active, ExpiringSoon, Critical, Expired }
public sealed record SubscriptionStatus(SubscriptionPlan Plan, int DaysRemaining, double ProgressPercent, ExpiryStatus ExpiryStatus,
    SubscriptionLifecycleState LifecycleState = SubscriptionLifecycleState.Active, bool HasPriceChange = false,
    bool PromoEndingSoon = false, decimal EffectiveNextPrice = 0, string? StatusHint = null);
public sealed record SubscriptionPlan(string Id, AiVendor Vendor, string Name, string PlanTier, BillingCycle BillingCycle,
    DateOnly RenewalDate, int CycleDays = 30, bool AutoRenew = false, decimal Price = 0, string Currency = "USD",
    long? MonthlyTokenBudget = null, string Notes = "",
    SubscriptionLifecycleState LifecycleState = SubscriptionLifecycleState.Active, DateOnly? PausedAt = null,
    bool IsStudentOrPromo = false, string? DiscountLabel = null, DateOnly? PromoEndsOn = null,
    decimal? NextRenewalPrice = null, decimal? ExchangeRateToBase = null)
{
    public void Validate()
    {
        if (Id is not { Length: > 0 and <= 64 } || !Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            || string.IsNullOrWhiteSpace(Name) || Name.Length > 96 || PlanTier is not { Length: <= 96 }
            || Notes is not { Length: <= 512 } || !Enum.IsDefined(Vendor) || !Enum.IsDefined(BillingCycle)
            || Price < 0 || Currency is not { Length: 3 } || !Currency.All(char.IsAsciiLetter)
            || !Enum.IsDefined(LifecycleState) || DiscountLabel is { Length: > 64 } || DiscountLabel?.Any(char.IsControl) == true
            || NextRenewalPrice < 0 || ExchangeRateToBase is <= 0 or > 100000
            || PausedAt?.Year is < 100 or > 9989 || PromoEndsOn?.Year is < 100 or > 9989
            || PausedAt != null && LifecycleState != SubscriptionLifecycleState.Paused
            || MonthlyTokenBudget < 0 || CycleDays is < 1 or > 3650 || RenewalDate.Year is < 100 or > 9989)
            throw new ArgumentException("Invalid subscription");
    }

    internal DateOnly Shift(int n) => BillingCycle switch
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
        var state = days < 0 && LifecycleState != SubscriptionLifecycleState.Paused
            ? SubscriptionLifecycleState.Expired : LifecycleState;
        var hint = state switch
        {
            SubscriptionLifecycleState.Paused => "已暂停",
            SubscriptionLifecycleState.CanceledUntilExpiry => $"已取消 · 剩余 {days} 天到期",
            SubscriptionLifecycleState.Expired => "已到期",
            _ => null
        };
        return new(this, days, Math.Clamp(100d * (length - days) / length, 0, 100),
            state == SubscriptionLifecycleState.Expired ? ExpiryStatus.Expired :
            state == SubscriptionLifecycleState.Paused ? ExpiryStatus.Active : days switch
        {
            < 0 => ExpiryStatus.Expired, <= 3 => ExpiryStatus.Critical,
            <= 7 => ExpiryStatus.ExpiringSoon, _ => ExpiryStatus.Active
        }, state, NextRenewalPrice.HasValue && NextRenewalPrice != Price,
            PromoEndsOn?.DayNumber - today.DayNumber is >= 0 and <= 14, NextRenewalPrice ?? Price, hint);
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
public sealed record ModelUsage(string Model, Tokens Tokens, double SharePercent, decimal EstimatedUsd,
    bool PricingMatched = true, decimal? EstimatedUsdNullable = null);
public sealed record Activity(string Source, int Entries, int Day, int Week, int Month);
public sealed record UsageReport(DateTimeOffset ScannedAt, UsageWindows Codex, RateLimits? RateLimits,
    UsageWindows Claude, ModelUsage[] Models, Activity[] Activity, SubscriptionStatus[] Subscriptions, int Skipped,
    UsageSourceStatus? CodexStatus = null, UsageSourceStatus? ClaudeStatus = null, UsageSourceStatus? GeminiStatus = null,
    PricingTableInfo? PricingTable = null, SubscriptionForecast? Forecast = null, AiVendor[]? ExcludedVendors = null)
{
    public AiVendor[] ExcludedVendors { get; init; } = ExcludedVendors ?? [];
}

public enum MetricAvailability { Available, NoRecords, DirectoryMissing, ParsePartial, Unavailable, Excluded }
public enum DataConfidence { ExactIncremental, Estimated, ActivityOnly, Unknown }
public sealed record UsageSourceStatus(string Source, MetricAvailability Availability, DataConfidence Confidence,
    DateTimeOffset? LastEventAtUtc, int FilesScanned, int EventsParsed, int SkippedLines, string? Note);
public sealed record PricingRate(string ModelPattern, string Label, decimal InputPerMillion, decimal OutputPerMillion,
    decimal CacheReadPerMillion, decimal CacheWritePerMillion);
public sealed record PricingTableInfo(string Version, string UpdatedDate, string Currency, string Note, PricingRate[] Rates);
public sealed record SubscriptionForecast(string BaseCurrency, string FxRatesUpdatedDate, bool HasUnconvertedCurrencies,
    decimal CurrentMonthlyEquivalent, decimal NextMonthProjectedSpend, decimal Upcoming30DayCashflow,
    Dictionary<string, decimal> PerCurrencyMonthly, int ActiveCount, int PausedCount, int CanceledUntilExpiryCount,
    int ExpiringSoonCount, int PriceChangeCount);
