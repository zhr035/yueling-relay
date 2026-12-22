namespace YueLingRelay.Core;

public static class PricingCatalog
{
    public static PricingTableInfo Table => Catalog with { Rates = [.. Catalog.Rates] };
    private static readonly PricingTableInfo Catalog = new("2026.12.1", "2026-12-22", "USD",
        "预览 · 每百万 Token 静态估算，未收录单价显示未知。", [
        new("opus", "Claude Opus", 5, 25, .5m, 6.25m),
        new("sonnet", "Claude Sonnet", 3, 15, .3m, 3.75m),
        new("haiku", "Claude Haiku", 1, 5, .1m, 1.25m),
        new("gpt-5-mini", "GPT-5 mini", .25m, 2, .025m, 0),
        new("gpt-5.2", "GPT-5.2 / Codex", 1.75m, 14, .175m, 0),
        new("gpt-5.1", "GPT-5.1 / Codex", 1.25m, 10, .125m, 0),
        new("gpt-5", "GPT-5 / Codex", 1.25m, 10, .125m, 0),
        new("gpt-4o-mini", "GPT-4o mini", .15m, .6m, .075m, 0),
        new("gpt-4o", "GPT-4o", 2.5m, 10, 1.25m, 0),
        new("codex-mini", "Codex mini", 1.5m, 6, .375m, 0)
    ]);

    public const string UnrecognizedModel = "unrecognized-model";

    // Only fixed labels cross the scanner boundary. Allow numeric versions and date suffixes,
    // never arbitrary text after a known prefix.
    public static string ClassifyModelUtf8(ReadOnlySpan<byte> raw)
    {
        if (raw.Length is 0 or > 80) return UnrecognizedModel;
        static bool Version(ReadOnlySpan<byte> part) =>
            part.Length is 1 or 2 or 8 && part.IndexOfAnyExceptInRange((byte)'0', (byte)'9') < 0;

        int dash = raw.LastIndexOf((byte)'-');
        if (dash > 0 && raw.Length - dash == 9 && Version(raw[(dash + 1)..])) raw = raw[..dash];
        if (raw.StartsWith("claude-"u8)) raw = raw[7..];
        else
        {
            if (raw.SequenceEqual("gpt-5"u8) || raw.SequenceEqual("gpt-5-codex"u8)) return "gpt-5";
            if (raw.SequenceEqual("gpt-5-mini"u8)) return "gpt-5-mini";
            if (raw.SequenceEqual("gpt-5.1"u8) || raw.SequenceEqual("gpt-5.1-codex"u8)) return "gpt-5.1";
            if (raw.SequenceEqual("gpt-5.2"u8) || raw.SequenceEqual("gpt-5.2-codex"u8)) return "gpt-5.2";
            if (raw.SequenceEqual("gpt-4.1"u8)) return "gpt-4.1";
            if (raw.SequenceEqual("gpt-4o"u8)) return "gpt-4o";
            if (raw.SequenceEqual("gpt-4o-mini"u8)) return "gpt-4o-mini";
            if (raw.SequenceEqual("o3"u8)) return "o3";
            if (raw.SequenceEqual("o4-mini"u8)) return "o4-mini";
            if (raw.SequenceEqual("codex"u8)) return "codex";
            if (raw.SequenceEqual("codex-mini"u8)) return "codex-mini";
            if (raw.Contains((byte)'-')) return UnrecognizedModel;
        }
        string? family = null;
        foreach (var range in raw.Split((byte)'-'))
        {
            var part = raw[range];
            if (Version(part)) continue;
            if (family != null) return UnrecognizedModel;
            if (part.SequenceEqual("opus"u8)) family = "claude-opus";
            else if (part.SequenceEqual("sonnet"u8)) family = "claude-sonnet";
            else if (part.SequenceEqual("haiku"u8)) family = "claude-haiku";
            else return UnrecognizedModel;
        }
        return family ?? UnrecognizedModel;
    }

    public static ModelUsage Estimate(string model, Tokens t, double share)
    {
        string key = model.ToLowerInvariant();
        var rate = Catalog.Rates.FirstOrDefault(r => key == r.ModelPattern ||
            key.StartsWith(r.ModelPattern + "-", StringComparison.Ordinal) ||
            key.StartsWith("claude-", StringComparison.Ordinal) && key.Split('-').Contains(r.ModelPattern));
        if (rate == null) return new(model, t, share, 0, false);
        var cost = (t.Input * rate.InputPerMillion + t.Output * rate.OutputPerMillion +
            t.Cached * rate.CacheReadPerMillion + t.CacheWrite * rate.CacheWritePerMillion) / 1000000;
        return new(model, t, share, cost, true, cost);
    }
}

public static class ReferenceFxCatalog
{
    public const string UpdatedDate = "2026-12-22";
    // Illustrative local currency units per USD. No live quote or billing lookup.
    private static readonly Dictionary<string, decimal> Units = new()
    {
        ["USD"] = 1, ["CNY"] = 7.2m, ["EUR"] = .92m, ["GBP"] = .78m, ["JPY"] = 150,
        ["HKD"] = 7.8m, ["SGD"] = 1.35m, ["TWD"] = 32, ["CAD"] = 1.37m, ["AUD"] = 1.52m
    };

    public static bool ValidCurrency(string code) => code is { Length: 3 } && code.All(char.IsAsciiLetterUpper);
    public static decimal? Convert(decimal amount, string from, string to, decimal? manual = null) =>
        manual.HasValue ? amount * manual : from == to ? amount :
        Units.TryGetValue(from, out var source) && Units.TryGetValue(to, out var target) ? amount * target / source : null;

    public static SubscriptionForecast Forecast(SubscriptionStatus[] statuses, DateOnly today, string currency)
    {
        if (!ValidCurrency(currency)) throw new ArgumentException("Invalid budget currency");
        var nextMonthEnd = new DateOnly(today.Year, today.Month, 1).AddMonths(2).AddDays(-1);
        Dictionary<string, decimal> monthly = [];
        decimal current = 0, projected = 0, cash = 0;
        int active = 0, paused = 0, canceled = 0, soon = 0, changes = 0;
        bool unknown = false;
        foreach (var status in statuses)
        {
            if (status.LifecycleState == SubscriptionLifecycleState.Paused) { paused++; continue; }
            if (status.LifecycleState == SubscriptionLifecycleState.Expired) continue;
            if (status.DaysRemaining <= 7) soon++;
            if (status.LifecycleState == SubscriptionLifecycleState.CanceledUntilExpiry) { canceled++; continue; }
            active++;
            if (status.HasPriceChange) changes++;
            var p = status.Plan;
            var code = p.Currency.ToUpperInvariant();
            decimal Monthly(decimal price) => p.BillingCycle switch
            {
                BillingCycle.Monthly => price,
                BillingCycle.Yearly => price / 12,
                _ => price * 30 / p.CycleDays
            };
            var amount = Monthly(p.Price);
            monthly[code] = monthly.GetValueOrDefault(code) + amount;
            decimal? Base(decimal value) => Convert(value, code, currency, p.ExchangeRateToBase);
            if (Base(amount) is not decimal converted) { unknown = true; continue; }
            current += converted;
            var next = p.RenewalDate <= nextMonthEnd || p.PromoEndsOn <= nextMonthEnd ? status.EffectiveNextPrice : p.Price;
            projected += Base(Monthly(next))!.Value;
            if (!p.AutoRenew || p.BillingCycle == BillingCycle.Prepaid) continue;
            // Include today, exclude day 30. Anchor to the original date for month-end renewals.
            for (int n = 0; p.Shift(n).DayNumber - today.DayNumber < 30; n++)
                cash += Base(status.EffectiveNextPrice)!.Value;
        }
        return new(currency, UpdatedDate, unknown, current, projected, cash, monthly, active, paused, canceled, soon, changes);
    }
}
