using YueLingRelay.Core;
using static YueLingRelay.Core.SubscriptionLifecycleState;

public sealed class ForecastTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly SubscriptionPlan Plan = new("p", AiVendor.Codex, "Plan", "Plus",
        BillingCycle.Monthly, Today.AddDays(5), AutoRenew: true, Price: 10);

    [Theory]
    [InlineData(Active, 1, Active)]
    [InlineData(Trial, 1, Trial)]
    [InlineData(Expired, 1, Expired)]
    [InlineData(Paused, -1, Paused)]
    [InlineData(CanceledUntilExpiry, 0, CanceledUntilExpiry)]
    [InlineData(CanceledUntilExpiry, -1, Expired)]
    public void EvaluateLifecycle(SubscriptionLifecycleState state, int days, SubscriptionLifecycleState expected)
    {
        var status = (Plan with { RenewalDate = Today.AddDays(days), LifecycleState = state }).Evaluate(Today);
        Assert.Equal(expected, status.LifecycleState);
        if (expected == CanceledUntilExpiry) Assert.Contains("剩余 0 天", status.StatusHint);
    }

    [Fact]
    public void ForecastSeparatesMonthlyCostAndCash()
    {
        var promo = Plan with { IsStudentOrPromo = true, DiscountLabel = "EDU", NextRenewalPrice = 20,
            PromoEndsOn = Today.AddDays(14) };
        var status = promo.Evaluate(Today);
        Assert.True(status.PromoEndingSoon);
        Assert.True(status.HasPriceChange);
        Assert.Equal(20, status.EffectiveNextPrice);
        SubscriptionPlan[] plans = [promo, Plan with { Price = 72, Currency = "CNY", LifecycleState = Trial },
            Plan with { Currency = "EUR", ExchangeRateToBase = 2, BillingCycle = BillingCycle.Yearly, Price = 120 },
            Plan with { Currency = "XYZ" }, Plan with { LifecycleState = Paused },
            Plan with { LifecycleState = CanceledUntilExpiry }, Plan with { LifecycleState = Expired }];
        var f = ReferenceFxCatalog.Forecast([.. plans.Select(p => p.Evaluate(Today))], Today, "USD");
        Assert.True(f.HasUnconvertedCurrencies);
        Assert.Equal(10, f.PerCurrencyMonthly["XYZ"]);
        Assert.Equal(40, f.CurrentMonthlyEquivalent);
        Assert.Equal(50, f.NextMonthProjectedSpend);
        Assert.Equal(270, f.Upcoming30DayCashflow);
        Assert.Equal((4, 1, 1, 1), (f.ActiveCount, f.PausedCount, f.CanceledUntilExpiryCount, f.PriceChangeCount));
        Assert.Equal(150, ReferenceFxCatalog.Convert(7.2m, "CNY", "JPY"));
    }

    [Fact]
    public void CashIncludesRepeatedBillsAndSkipsManualRenewal()
    {
        var weekly = Plan with { BillingCycle = BillingCycle.CustomDays, CycleDays = 7 };
        var f = ReferenceFxCatalog.Forecast([weekly.Evaluate(Today), (Plan with { AutoRenew = false }).Evaluate(Today)], Today, "USD");
        Assert.Equal(40, f.Upcoming30DayCashflow);
    }

    [Fact]
    public void RejectsInvalidOverrides()
    {
        foreach (var plan in new[] { Plan with { DiscountLabel = new string('a', 65) }, Plan with { NextRenewalPrice = -1 },
            Plan with { ExchangeRateToBase = 0 }, Plan with { ExchangeRateToBase = 100001 },
            Plan with { LifecycleState = (SubscriptionLifecycleState)99 } })
            Assert.Throws<ArgumentException>(plan.Validate);
        Assert.False(ReferenceFxCatalog.ValidCurrency("usd"));
    }

    [Fact]
    public void PricingIsVersionedAndUnknownIsNotFree()
    {
        Assert.Equal("2026.12.1", PricingCatalog.Table.Version);
        Assert.Equal("2026-12-22", PricingCatalog.Table.UpdatedDate);
        foreach (var model in new[] { "claude-3-5-sonnet", "claude-opus-4", "haiku", "gpt-5.1-codex" })
        {
            var known = PricingCatalog.Estimate(model, new(Input: 100), 100);
            Assert.True(known.PricingMatched);
            Assert.True(known.EstimatedUsdNullable > 0);
        }
        var unknown = PricingCatalog.Estimate("mystery", new(Input: 100), 100);
        Assert.False(unknown.PricingMatched);
        Assert.Null(unknown.EstimatedUsdNullable);
        Assert.Equal(0, unknown.EstimatedUsd);
    }
}
