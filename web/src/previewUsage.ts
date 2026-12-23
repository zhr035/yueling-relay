import type { Config, Plan, Usage, Forecast, Source } from './rpc'
const day = 86400000
function today() {
  const d = new Date()
  return new Date(+d - d.getTimezoneOffset() * 60000).toISOString().slice(0, 10)
}
const offset = (days: number) => new Date(Date.parse(today()) + days * day).toISOString().slice(0, 10)
export function shift(p: Plan, n = 1) {
  const d = new Date(p.renewalDate)
  if (p.billingCycle === 'Monthly' || p.billingCycle === 'Yearly') {
    const date = d.getUTCDate()
    d.setUTCMonth(d.getUTCMonth() + n * (p.billingCycle === 'Monthly' ? 1 : 12) + 1, 0)
    d.setUTCDate(Math.min(date, d.getUTCDate()))
  } else d.setUTCDate(d.getUTCDate() + n * p.cycleDays)
  return d.toISOString().slice(0, 10)
}
export function demoPlans(): Plan[] {
  const base: Plan = {
    id: 'plus',
    vendor: 'Codex',
    name: 'Codex',
    planTier: 'Plus',
    billingCycle: 'Monthly',
    cycleDays: 30,
    renewalDate: offset(6),
    price: 10,
    currency: 'USD',
    autoRenew: true,
    monthlyTokenBudget: 9000000,
    notes: '',
    lifecycleState: 'Active',
    pausedAt: null,
    isStudentOrPromo: true,
    discountLabel: 'Student 50%',
    promoEndsOn: offset(6),
    nextRenewalPrice: 20,
    exchangeRateToBase: null,
  }
  const regular: Plan = {
    ...base,
    isStudentOrPromo: false,
    discountLabel: null,
    promoEndsOn: null,
    nextRenewalPrice: null,
    monthlyTokenBudget: null,
  }
  return [
    base,
    {
      ...regular,
      id: 'pro',
      name: 'Claude',
      vendor: 'Claude',
      planTier: 'Pro',
      currency: 'EUR',
      price: 18,
      renewalDate: offset(17),
    },
    {
      ...regular,
      id: 'gem',
      name: 'Gemini',
      vendor: 'Gemini',
      planTier: 'Advanced',
      price: 1500,
      currency: 'JPY',
      lifecycleState: 'Paused',
      pausedAt: offset(-5),
    },
    {
      ...regular,
      id: 'cursor',
      name: 'Cursor',
      vendor: 'Cursor',
      planTier: 'Pro',
      price: 20,
      autoRenew: false,
      lifecycleState: 'CanceledUntilExpiry',
      renewalDate: offset(12),
    },
    {
      ...regular,
      id: 'ag',
      name: 'Antigravity',
      vendor: 'Antigravity',
      planTier: 'Trial',
      price: 0,
      lifecycleState: 'Trial',
      renewalDate: offset(7),
      autoRenew: false,
    },
  ]
}
const fx: Record<string, number> = {
  USD: 1,
  CNY: 7.2,
  EUR: 0.92,
  GBP: 0.78,
  JPY: 150,
  HKD: 7.8,
  SGD: 1.35,
  TWD: 32,
  CAD: 1.37,
  AUD: 1.52,
}
function forecast(rows: Usage['subscriptions'], baseCurrency: string) {
  const f: Forecast = {
    baseCurrency,
    fxRatesUpdatedDate: '2026-12-22',
    currentMonthlyEquivalent: 0,
    nextMonthProjectedSpend: 0,
    upcoming30DayCashflow: 0,
    hasUnconvertedCurrencies: false,
    perCurrencyMonthly: {},
    activeCount: 0,
    pausedCount: 0,
    canceledUntilExpiryCount: 0,
    expiringSoonCount: 0,
    priceChangeCount: 0,
  }
  const end = new Date(today())
  end.setUTCMonth(end.getUTCMonth() + 2, 0)
  for (const { plan: p, lifecycleState, daysRemaining, hasPriceChange, effectiveNextPrice } of rows) {
    if (lifecycleState === 'Expired') continue
    if (lifecycleState === 'Paused') {
      f.pausedCount++
      continue
    }
    if (daysRemaining <= 7) f.expiringSoonCount++
    if (lifecycleState === 'CanceledUntilExpiry') {
      f.canceledUntilExpiryCount++
      continue
    }
    f.activeCount++
    if (hasPriceChange) f.priceChangeCount++
    const code = p.currency.toUpperCase()
    const factor = p.billingCycle === 'Yearly' ? 1 / 12 : p.billingCycle === 'Monthly' ? 1 : 30 / p.cycleDays
    f.perCurrencyMonthly[code] = (f.perCurrencyMonthly[code] ?? 0) + p.price * factor
    const rate = p.exchangeRateToBase ?? (code === baseCurrency ? 1 : fx[baseCurrency] / fx[code])
    if (!rate) {
      f.hasUnconvertedCurrencies = true
      continue
    }
    f.currentMonthlyEquivalent += factor * p.price * rate
    const change = Date.parse(p.renewalDate) <= +end || (p.promoEndsOn && Date.parse(p.promoEndsOn) <= +end)
    f.nextMonthProjectedSpend += factor * (change ? effectiveNextPrice : p.price) * rate
    if (p.autoRenew && p.billingCycle !== 'Prepaid')
      for (let i = 0; i < 30 && Date.parse(shift(p, i)) < Date.parse(offset(30)); i++)
        f.upcoming30DayCashflow += effectiveNextPrice * rate
  }
  return f
}
const rates: [string, string, number, number, number, number][] = [
  ['opus', 'Claude Opus', 5, 25, 0.5, 6.25],
  ['sonnet', 'Claude Sonnet', 3, 15, 0.3, 3.75],
  ['haiku', 'Claude Haiku', 1, 5, 0.1, 1.25],
  ['gpt-5-mini', 'GPT-5 mini', 0.25, 2, 0.025, 0],
  ['gpt-5.2', 'GPT-5.2 / Codex', 1.75, 14, 0.175, 0],
  ['gpt-5.1', 'GPT-5.1 / Codex', 1.25, 10, 0.125, 0],
  ['gpt-5', 'GPT-5 / Codex', 1.25, 10, 0.125, 0],
  ['gpt-4o-mini', 'GPT-4o mini', 0.15, 0.6, 0.075, 0],
  ['gpt-4o', 'GPT-4o', 2.5, 10, 1.25, 0],
  ['codex-mini', 'Codex mini', 1.5, 6, 0.375, 0],
]
export function scanUsage(s: Config['settings'], snapshotTime: number): Usage {
  const subscriptions: Usage['subscriptions'] = s.subscriptions.map((plan): Usage['subscriptions'][number] => {
    const daysRemaining = (Date.parse(plan.renewalDate) - Date.parse(today())) / day
    const lifecycleState =
      daysRemaining < 0 && plan.lifecycleState !== 'Paused' ? 'Expired' : plan.lifecycleState
    const promo = plan.promoEndsOn ? (Date.parse(plan.promoEndsOn) - Date.parse(today())) / day : -1
    const length = (Date.parse(plan.renewalDate) - Date.parse(shift(plan, -1))) / day
    return {
      plan,
      daysRemaining,
      lifecycleState,
      expiryStatus:
        lifecycleState === 'Paused'
          ? 'Active'
          : lifecycleState === 'Expired'
            ? 'Expired'
            : daysRemaining <= 3
              ? 'Critical'
              : daysRemaining <= 7
                ? 'ExpiringSoon'
                : 'Active',
      progressPercent: Math.max(0, Math.min(100, 100 * (1 - daysRemaining / length))),
      hasPriceChange: plan.nextRenewalPrice != null && plan.price !== plan.nextRenewalPrice,
      promoEndingSoon: promo >= 0 && promo <= 14,
      effectiveNextPrice: plan.nextRenewalPrice ?? plan.price,
      statusHint: null,
    }
  })
  const tokens = (n: number) => ({
    input: 6 * n,
    output: 2 * n,
    cached: n,
    cacheWrite: n,
    reasoning: 0,
    total: 10 * n,
  })
  const windows = (n: number) => ({
    fiveHours: tokens(n * 8),
    today: tokens(n * 17),
    sevenDays: tokens(n * 149),
    thirtyDays: tokens(n * 500),
  })
  const source = (
    source: string,
    filesScanned: number,
    eventsParsed: number,
    confidence: Source['confidence'] = 'ExactIncremental',
  ): Source => ({
    source,
    availability: 'Available',
    confidence,
    filesScanned,
    eventsParsed,
    skippedLines: 0,
    note: null,
    lastEventAtUtc: new Date(Date.now() - filesScanned * 3000).toISOString(),
  })
  const excluded = s.excludedVendors ?? []
  const excludedSource = (name: string): Source => ({
    source: name,
    availability: 'Excluded',
    confidence: 'Unknown',
    filesScanned: 0,
    eventsParsed: 0,
    skippedLines: 0,
    note: 'Excluded',
    lastEventAtUtc: null,
  })
  const scannedAt = new Date().toISOString()
  return {
    subscriptions,
    forecast: forecast(subscriptions, s.uiPreferences.budgetCurrency),
    scannedAt,
    skipped: 0,
    codex: excluded.includes('Codex') ? windows(0) : windows(1582),
    claude: excluded.includes('Claude') ? windows(0) : windows(630),
    codexStatus: excluded.includes('Codex') ? excludedSource('Codex') : source('Codex', 86, 2917),
    claudeStatus: excluded.includes('Claude') ? excludedSource('Claude') : source('Claude', 42, 1395),
    geminiStatus:
      excluded.includes('Gemini') && excluded.includes('Antigravity')
        ? excludedSource('Gemini')
        : source('Gemini', 73, 73, 'ActivityOnly'),
    excludedVendors: excluded,
    rateLimits: excluded.includes('Codex')
      ? null
      : {
          timestamp: new Date(snapshotTime).toISOString(),
          planType: 'Plus',
          primary: {
            usedPercent: 37,
            windowMinutes: 300,
            resetsAt: new Date(snapshotTime + 7198000).toISOString(),
            remainingSeconds: Math.max(0, Math.ceil((snapshotTime + 7198000 - Date.now()) / 1000)),
          },
          secondary: {
            usedPercent: 18,
            windowMinutes: 10080,
            resetsAt: new Date(snapshotTime + 309600000).toISOString(),
            remainingSeconds: Math.max(0, Math.ceil((snapshotTime + 309600000 - Date.now()) / 1000)),
          },
          credits: null,
        },
    pricingTable: {
      version: '2026.12.1',
      updatedDate: '2026-12-22',
      note: 'Preview',
      currency: 'USD',
      rates: rates.map(
        ([
          modelPattern,
          label,
          inputPerMillion,
          outputPerMillion,
          cacheReadPerMillion,
          cacheWritePerMillion,
        ]) => ({
          modelPattern,
          label,
          inputPerMillion,
          outputPerMillion,
          cacheReadPerMillion,
          cacheWritePerMillion,
        }),
      ),
    },
    models: excluded.includes('Claude')
      ? []
      : ['claude-sonnet', 'claude-opus', 'unrecognized-model'].map((model, i) => {
          const sharePercent = [63, 32, 5][i],
            n = 3150 * sharePercent
          const estimatedUsd = (n * [52.05, 86.75, 0][i]) / 1e6
          return {
            model,
            tokens: tokens(n),
            sharePercent,
            pricingMatched: i < 2,
            estimatedUsd,
            estimatedUsdNullable: i === 2 ? null : estimatedUsd,
          }
        }),
    activity: [
      ...(excluded.includes('Antigravity')
        ? []
        : [{ source: 'antigravity/conversations', day: 3, week: 9, month: 24, entries: 35 }]),
      ...(excluded.includes('Gemini') ? [] : [{ source: 'history', day: 2, week: 15, month: 26, entries: 38 }]),
    ],
  }
}
export { today }
