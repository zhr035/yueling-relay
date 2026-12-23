import { useState, useEffect } from 'react'
import { CalendarDays, RefreshCw, Plus, ChartNoAxesColumn } from 'lucide-react'
import { rpc, type Usage, type Source, type Lifecycle, type Forecast, type Plan, type Rate } from './rpc'
import type { PanelProps } from './Rules'

type Text = PanelProps['t']
const n = (num: number) => num.toLocaleString()
function value(t: Text, s: Source | null, total: number) {
  if (!s || s.availability === 'DirectoryMissing' || s.availability === 'Unavailable')
    return t('未知', 'Unknown')
  if (s.availability === 'Excluded') return t('已排除（未扫描）', 'Excluded (not scanned)')
  if (s.availability === 'NoRecords') return t('0（近 30 天无记录）', '0 (no records in 30 days)')
  return (s.confidence === 'Estimated' ? '≈ ' : '') + n(total)
}
function SourceInfo({ s, t }: { s: Source | null; t: Text }) {
  if (!s) return <small>{t('未检测', 'Not checked')}</small>
  const availability = {
    Available: t('可用', 'Available'),
    NoRecords: t('近 30 天无记录', 'No records in 30 days'),
    DirectoryMissing: t('未发现目录', 'Directory missing'),
    ParsePartial: t('部分跳过', 'Partially parsed'),
    Unavailable: t('检测失败', 'Scan failed'),
    Excluded: t('已按厂商排除（未扫描）', 'Excluded (not scanned)'),
  }
  const confidence = {
    ExactIncremental: t('精确增量', 'Exact increments'),
    Estimated: t('估算', 'Estimated'),
    ActivityOnly: t('仅活跃度', 'Activity only'),
    Unknown: t('未知', 'Unknown'),
  }
  return (
    <div className="actions">
      <span className={'tag ' + (s.availability === 'Available' ? 'good' : 'warn')}>
        {availability[s.availability]}
      </span>
      <span className="tag">{confidence[s.confidence]}</span>
      <small>
        {s.filesScanned} {t('个文件', 'files')} · {s.eventsParsed} {t('条事件', 'events')} ·{' '}
        {t('跳过', 'Skipped')} {s.skippedLines} · {t('最近事件', 'Latest')}{' '}
        {s.lastEventAtUtc ? new Date(s.lastEventAtUtc).toLocaleString() : t('未知', 'Unknown')}
      </small>
    </div>
  )
}
function Budget({
  t,
  f,
  select,
  increases,
}: {
  t: Text
  f: Forecast
  increases: number
  select: (code: string) => void
}) {
  const codes = ['USD', 'CNY', 'EUR', 'GBP', 'JPY', 'HKD', 'SGD', 'TWD', 'CAD', 'AUD']
  const money = (v: number) => f.baseCurrency + ' ' + v.toFixed(2)
  return (
    <section className="card stack budget">
      <div className="row">
        <h2>{t('月度预算预测', 'Monthly forecast')}</h2>
        <label className="actions">
          {t('预算基准币种', 'Budget currency')}
          <select value={f.baseCurrency} onChange={(e) => select(e.target.value)}>
            {Array.from(new Set([...codes, f.baseCurrency])).map((x) => (
              <option key={x}>{x}</option>
            ))}
          </select>
        </label>
      </div>
      <small>
        {t('参考汇率估算', 'Reference FX estimate')} · {f.fxRatesUpdatedDate} ·{' '}
        {t(
          '变更币种后请核对手动汇率。暂停、取消和过期记录不计入支出，下月预测包含适用的续费调价。',
          'Review manual rates after changing currency. Paused, canceled and expired plans are excluded. Next month includes applicable price changes.',
        )}
      </small>
      {f.hasUnconvertedCurrencies && (
        <div className="scope warn">
          {t(
            '部分币种无法折算，合计不含这些金额。分币种月支出',
            'Totals exclude unconverted amounts. Monthly by currency',
          )}{' '}
          ·{' '}
          {Object.entries(f.perCurrencyMonthly)
            .map(([k, v]) => k + ' ' + v.toFixed(2))
            .join(' · ')}
        </div>
      )}
      <div className="readings">
        <div>
          {t('当前折算月支出', 'Current monthly')}
          <b>{money(f.currentMonthlyEquivalent)}</b>
        </div>
        <div>
          {t('下月预计月支出', 'Next month')}
          <b>{money(f.nextMonthProjectedSpend)}</b>
        </div>
        <div>
          {t('未来 30 天自动扣款', 'Auto-renewals · 30d')}
          <b>{money(f.upcoming30DayCashflow)}</b>
        </div>
        <div>
          {t('活跃 / 暂停 / 取消待到期', 'Active / paused / canceled')}
          <b>
            {f.activeCount} / {f.pausedCount} / {f.canceledUntilExpiryCount}
          </b>
          {t('临期', 'Due soon')} {f.expiringSoonCount} · {t('调价', 'Price changes')} {f.priceChangeCount} ·{' '}
          {t('涨价', 'Increases')} {increases}
        </div>
      </div>
    </section>
  )
}
function days(t: Text, d: number) {
  return d < 0 ? t('已过期 ' + -d + ' 天', -d + ' days overdue') : t('剩余 ' + d + ' 天', d + ' days left')
}
function snapshot(t: Text, timestamp?: string) {
  const time = timestamp && Number.isFinite(Date.parse(timestamp))
    ? new Date(timestamp).toLocaleString() : t('未知', 'Unknown')
  return t('快照采集时间', 'Snapshot captured') + ' · ' + time
}

// The RPC reports elapsed cycle time and consumed quota. All fills use the complement.
function remainingPercent(used: number) {
  return Math.round((100 - Math.min(100, Math.max(0, used))) * 10) / 10
}
function RemainingBar({ remaining, title }: { remaining: number; title: string }) {
  return (
    <progress
      aria-label={title}
      max={100}
      value={remaining}
      className={remaining > 40 ? 'full' : remaining >= 15 ? 'low' : 'urgent'}
    />
  )
}
function LedgerMeter({ t, label, used }: { t: Text; label: string; used: number | null }) {
  if (used == null || !Number.isFinite(used)) return <small>{label} · {t('未知', 'Unknown')}</small>
  const left = remainingPercent(used)
  const title = label + t(' · 剩余 ' + left + '%', ' · ' + left + '% remaining')
  const spent = Math.round(used * 10) / 10
  return (
    <div className="stack compact">
      <small>{title} · {t('已用 ' + spent + '%', spent + '% used')}</small>
      <RemainingBar remaining={left} title={title} />
    </div>
  )
}
function budgetUsed(data: Usage, plan: Plan) {
  const { vendor, monthlyTokenBudget: limit } = plan
  if (!limit || (vendor !== 'Codex' && vendor !== 'Claude')) return null
  // Local totals cannot be allocated to individual accounts or multiple plans.
  if (data.subscriptions.some((x) => x.plan.vendor === vendor && x.plan.id !== plan.id)) return null
  const source = vendor === 'Codex' ? data.codexStatus : data.claudeStatus
  if (source?.availability !== 'Available' || source.confidence !== 'ExactIncremental') return null
  return 100 * (vendor === 'Codex' ? data.codex : data.claude).thirtyDays.total / limit
}
function quota(data?: Usage) {
  return data?.codexStatus && ['Available', 'ParsePartial'].includes(data.codexStatus.availability)
    ? data.rateLimits : null
}
export function Summary({ data, t, open }: { data?: Usage; t: Text; open: () => void }) {
  const rate = quota(data)
  return (
    <button className="card stack compact batteryCard" onClick={open}>
      <span className="row">
        <strong>
          <ChartNoAxesColumn /> Codex · {t('剩余额度', 'Remaining quota')}
        </strong>{' '}
        ↗
      </span>
      {rate?.primary && <Meter rate={rate.primary} t={t} />}
      {rate?.secondary && <Meter rate={rate.secondary} t={t} />}
      {!rate?.primary && !rate?.secondary && (
        <span>{t('额度未知 · 尚无额度快照', 'Unknown · No quota snapshot')}</span>
      )}
      {data && (
        <small>
          {snapshot(t, rate?.timestamp)} · {t('今日 Token', 'Tokens today')} · {value(t, data.codexStatus, data.codex.today.total)}
        </small>
      )}
    </button>
  )
}
function duration(seconds: number, t: Text) {
  const d = Math.floor(seconds / 86400),
    h = Math.floor(seconds / 3600) % 24,
    m = Math.floor(seconds / 60) % 60
  if (d) return t(d + ' 天 ' + h + ' 小时', d + 'd ' + h + 'h')
  if (h) return t(h + ' 小时 ' + m + ' 分', h + 'h ' + m + 'm')
  return t((m ? m + ' 分 ' : '') + (seconds % 60) + ' 秒', (m ? m + 'm ' : '') + (seconds % 60) + 's')
}
export function Meter({ rate, t }: { rate: Rate; t: Text }) {
  const [now, tick] = useState(Date.now)
  useEffect(() => {
    const timer = setInterval(() => tick(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [])
  if (!Number.isFinite(rate.usedPercent) || !(rate.windowMinutes > 0))
    return <small>{t('额度未知', 'Quota unknown')}</small>
  const remaining = remainingPercent(rate.usedPercent)
  const used = Math.round((100 - remaining) * 10) / 10
  const mins = rate.windowMinutes
  const windowName =
    mins % 1440 === 0
      ? mins / 1440 + t(' 天', 'd')
      : mins % 60 === 0
        ? mins / 60 + t(' 小时', 'h')
        : mins + t(' 分', 'm')
  const seconds = rate.resetsAt ? Math.max(0, Math.ceil((Date.parse(rate.resetsAt) - now) / 1000)) : null
  const title = windowName + t('额度 · 剩余 ' + remaining + '%', ' quota · ' + remaining + '% remaining')
  const reset =
    seconds === null || !Number.isFinite(seconds)
      ? t('重置时间未知', 'Reset time unknown')
      : seconds === 0
        ? t('已到重置时间，等待新快照', 'Reset due, awaiting new data')
        : t('约 ' + duration(seconds, t) + '后重置', 'Resets in ' + duration(seconds, t))
  return (
    <span className="battery stack compact">
      <span className="row">
        <strong>{title}</strong>
        <small title={rate.resetsAt && Number.isFinite(seconds) ? new Date(rate.resetsAt).toLocaleString() : undefined}>
          {t('已用 ' + used + '% · ', used + '% used · ')}
          {reset}
        </small>
      </span>
      <RemainingBar remaining={remaining} title={title} />
    </span>
  )
}
function focusForm(form: HTMLFormElement | null) {
  form?.scrollIntoView({ block: 'nearest' })
}
function localDay() {
  const d = new Date()
  return new Date(+d - d.getTimezoneOffset() * 60000).toISOString().slice(0, 10)
}
function NewPlan(): Plan {
  const date = new Date()
  date.setDate(date.getDate() + 30)
  return {
    id: crypto.randomUUID(),
    vendor: 'Codex',
    name: '',
    planTier: '',
    billingCycle: 'Monthly',
    cycleDays: 30,
    renewalDate: new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 10),
    lifecycleState: 'Active',
    pausedAt: null,
    isStudentOrPromo: false,
    discountLabel: null,
    promoEndsOn: null,
    nextRenewalPrice: null,
    exchangeRateToBase: null,
    autoRenew: false,
    price: 0,
    currency: 'USD',
    monthlyTokenBudget: null,
    notes: '',
  }
}
export function UsagePage({
  data,
  t,
  run,
  update,
  refresh,
  config,
}: PanelProps & { data?: Usage; refresh: () => Promise<void> }) {
  const [draft, edit] = useState<Plan>()
  const change = (patch: Partial<Plan>) => edit({ ...draft!, ...patch })
  const save = (op: () => ReturnType<typeof rpc<'subscriptions.save'>>) =>
    run(async () => {
      update(await op())
      edit(undefined)
      await refresh()
    })
  const cycles: Record<string, string> = {
    Monthly: t('每月', 'Monthly'),
    Yearly: t('每年', 'Yearly'),
    CustomDays: t('自定义天数', 'Custom days'),
    Prepaid: t('预付', 'Prepaid'),
  }
  const header = (
    <div className="row">
      <h1>{t('额度与订阅', 'Quota & subscriptions')}</h1>
      <button onClick={() => run(refresh)}>
        <RefreshCw />
        {t('重新统计', 'Scan locally')}
      </button>
    </div>
  )
  if (!data)
    return (
      <>
        {header}
        <p>{t('额度未知 · 尚无快照', 'Unknown · No snapshot yet')}</p>
      </>
    )
  const { codex, claude, subscriptions } = data
  const rate = quota(data)
  const { forecast, pricingTable: pricing } = data
  const lifecycle = {
    Active: t('活跃', 'Active'),
    Paused: t('已暂停', 'Paused'),
    CanceledUntilExpiry: t('已取消 · 到期前可用', 'Canceled · usable until expiry'),
    Trial: t('试用中', 'Trial'),
    Expired: t('已过期', 'Expired'),
  }
  const transition = (id: string, lifecycleState: Lifecycle) =>
    save(() => rpc('subscriptions.setLifecycle', { id, lifecycleState }))
  const details = (x: Usage['codex']['today']) => (
    <p>
      {t('输入', 'Input')} {n(x.input)} · {t('缓存读 / 写', 'Cache read / write')} {n(x.cached)} /{' '}
      {n(x.cacheWrite)} · {t('输出', 'Output')} {n(x.output)} · {t('推理', 'Reasoning')} {n(x.reasoning)}
    </p>
  )
  const periods = (x: Usage['codex'], s: Source | null) => (
    <>
      <SourceInfo t={t} s={s} />
      {s && ['Available', 'ParsePartial'].includes(s.availability) ? (
        <>
          <div className="readings">
            {(['fiveHours', 'today', 'sevenDays', 'thirtyDays'] as const).map((k, i) => (
              <div key={k}>
                {['5h', t('今日', 'Today'), '7d', '30d'][i]}
                <b>{value(t, s, x[k].total)}</b>
              </div>
            ))}
          </div>
          {details(x.thirtyDays)}
        </>
      ) : (
        <h2>{value(t, s, 0)}</h2>
      )}
    </>
  )
  return (
    <>
      {header}
      <p>
        {config.settings.uiPreferences.personaMode === 'Guardian'
          ? t('我只在这台电脑上统计用量。', 'I summarize session metrics locally.')
          : t('本地离线快照', 'Offline snapshot')}
        {' · '}
        {new Date(data.scannedAt).toLocaleString()} · {t('跳过', 'Skipped')} {data.skipped}
      </p>
      <section className="card stack compact">
        <div className="row">
          <h2>
            Codex <span className="tag">{rate?.planType ?? t('套餐未检测', 'Plan unknown')}</span>
          </h2>
          <small>
            {rate?.primary || rate?.secondary ? snapshot(t, rate.timestamp) : t('额度未知 · 未发现配额快照', 'Unknown · No quota snapshot')}
          </small>
        </div>
        {rate?.primary && <Meter rate={rate.primary} t={t} />}
        {rate?.secondary && <Meter rate={rate.secondary} t={t} />}
        {rate?.credits && (
          <p>
            {t('点数', 'Credits')} ·{' '}
            {rate.credits.unlimited ? '∞' : rate.credits.hasCredits ? (rate.credits.balance ?? t('未知', 'Unknown')) : '0'}
          </p>
        )}
        {periods(codex, data.codexStatus)}
        <small>
          {t(
            '每次只计新增 Token，跨天也不会重复算。',
            'Event deltas are assigned to their time windows to avoid overcounting across days.',
          )}
        </small>
      </section>
      {forecast ? (
        <Budget
          increases={
            subscriptions.filter(
              (x) => ['Active', 'Trial'].includes(x.lifecycleState) && x.effectiveNextPrice > x.plan.price,
            ).length
          }
          f={forecast}
          t={t}
          select={(budgetCurrency) =>
            run(async () => {
              update(await rpc('settings.update', { budgetCurrency }))
              await refresh()
            })
          }
        />
      ) : (
        <p>{t('预测未知', 'Forecast unknown')}</p>
      )}

      <div className="row">
        <h2>
          <CalendarDays />
          {t('订阅台账', 'Subscription ledger')}
        </h2>
        <button onClick={() => edit(NewPlan())}>
          <Plus />
          {t('新增订阅', 'Add plan')}
        </button>
      </div>
      <p>
        {t(
          '仅更新本地台账，不会更改厂商订阅或实际扣款。',
          'Ledger changes only. Provider subscriptions and charges are unaffected.',
        )}
      </p>
      {draft && (
        <form
          key={draft.id}
          ref={focusForm}
          className="card stack"
          onSubmit={(e) => {
            e.preventDefault()
            void save(() => rpc('subscriptions.save', draft))
          }}
        >
          <div className="fields">
            <label>
              {t('名称', 'Name')}
              <input
                required
                maxLength={96}
                value={draft.name}
                onChange={(e) => change({ name: e.target.value })}
              />
            </label>
            <label>
              {t('厂商', 'Vendor')}
              <select
                value={draft.vendor}
                onChange={(e) => change({ vendor: e.target.value as Plan['vendor'] })}
              >
                {['Codex', 'Claude', 'Antigravity', 'Gemini', 'Cursor', 'Custom'].map((x) => (
                  <option key={x}>{x}</option>
                ))}
              </select>
            </label>
            <label>
              {t('套餐', 'Tier')}
              <input
                maxLength={96}
                value={draft.planTier}
                onChange={(e) => change({ planTier: e.target.value })}
              />
            </label>
            <label>
              {t('续费日期', 'Renewal date')}
              <input
                type="date"
                required
                value={draft.renewalDate}
                onChange={(e) => change({ renewalDate: e.target.value })}
              />
            </label>
            <label>
              {t('周期', 'Cycle')}
              <select
                value={draft.billingCycle}
                onChange={(e) => change({ billingCycle: e.target.value as Plan['billingCycle'] })}
              >
                {Object.entries(cycles).map(([key, x]) => (
                  <option key={key} value={key}>
                    {x}
                  </option>
                ))}
              </select>
            </label>
            {['CustomDays', 'Prepaid'].includes(draft.billingCycle) && (
              <label>
                {t('天数', 'Days')}
                <input
                  type="number"
                  required
                  min="1"
                  max="3650"
                  value={draft.cycleDays}
                  onChange={(e) => change({ cycleDays: +e.target.value })}
                />
              </label>
            )}
            <label>
              {t('周期价格', 'Cycle price')}
              <input
                required
                type="number"
                min="0"
                step="any"
                value={draft.price}
                onChange={(e) => change({ price: +e.target.value })}
              />
            </label>
            <label>
              {t('币种', 'Currency')}
              <input
                required
                pattern="[A-Z]{3}"
                value={draft.currency}
                onChange={(e) => change({ currency: e.target.value.toUpperCase() })}
              />
            </label>
            <label>
              {t('月 Token 预算', 'Monthly token budget')}
              <input
                type="number"
                min="0"
                value={draft.monthlyTokenBudget ?? ''}
                onChange={(e) => change({ monthlyTokenBudget: e.target.value ? +e.target.value : null })}
              />
            </label>
            <label>
              {t('备注 · 请勿填入密钥', 'Notes · no secrets')}
              <input maxLength={512} value={draft.notes} onChange={(e) => change({ notes: e.target.value })} />
            </label>
            <label>
              {t('生命周期', 'Lifecycle')}
              <select
                value={draft.lifecycleState}
                onChange={(e) => {
                  const lifecycleState = e.target.value as Lifecycle
                  change({
                    lifecycleState,
                    pausedAt: lifecycleState === 'Paused' ? (draft.pausedAt ?? localDay()) : null,
                    autoRenew: lifecycleState === 'CanceledUntilExpiry' ? false : draft.autoRenew,
                  })
                }}
              >
                {Object.entries(lifecycle).map(([k, v]) => (
                  <option key={k} value={k}>
                    {v}
                  </option>
                ))}
              </select>
            </label>
            {draft.lifecycleState === 'Paused' && (
              <label>
                {t('暂停日', 'Paused on')}
                <input
                  type="date"
                  value={draft.pausedAt ?? ''}
                  onChange={(e) => change({ pausedAt: e.target.value || null })}
                />
              </label>
            )}
            <label className="checkline">
              <input
                type="checkbox"
                checked={draft.isStudentOrPromo}
                onChange={(e) => change({ isStudentOrPromo: e.target.checked })}
              />
              {t('学生或促销优惠', 'Student or promo')}
            </label>
            <label>
              {t('优惠名称', 'Discount label')}
              <input
                maxLength={64}
                value={draft.discountLabel ?? ''}
                onChange={(e) => change({ discountLabel: e.target.value || null })}
              />
            </label>
            <label>
              {t('优惠结束', 'Promo ends')}
              <input
                type="date"
                value={draft.promoEndsOn ?? ''}
                onChange={(e) => change({ promoEndsOn: e.target.value || null })}
              />
            </label>
            <label>
              {t('下期价格', 'Next renewal price')}
              <input
                type="number"
                min="0"
                step="any"
                value={draft.nextRenewalPrice ?? ''}
                onChange={(e) => change({ nextRenewalPrice: e.target.value ? +e.target.value : null })}
              />
            </label>
            <label>
              {t('手动汇率 · 留空使用参考值', 'Manual rate · blank for reference')} {draft.currency} →{' '}
              {config.settings.uiPreferences.budgetCurrency}
              <input
                type="number"
                min="0.000000001"
                max="100000"
                step="any"
                value={draft.exchangeRateToBase ?? ''}
                onChange={(e) => change({ exchangeRateToBase: e.target.value ? +e.target.value : null })}
              />
            </label>
            <label className="checkline">
              <input
                type="checkbox"
                disabled={draft.lifecycleState === 'CanceledUntilExpiry'}
                checked={draft.autoRenew}
                onChange={(e) => change({ autoRenew: e.target.checked })}
              />
              {t('自动续费 · 仅记录', 'Auto-renew · record only')}
            </label>
          </div>
          <div className="actions">
            <button className="primary">{t('保存', 'Save')}</button>
            <button type="button" onClick={() => edit(undefined)}>
              {t('取消', 'Cancel')}
            </button>
          </div>
        </form>
      )}
      <div className="planGrid">
        {subscriptions.map(
          ({
            plan: p,
            daysRemaining: d,
            progressPercent,
            lifecycleState: state,
            hasPriceChange,
            promoEndingSoon,
            effectiveNextPrice,
          }) => (
            <section className="card stack compact" key={p.id}>
              <div className="row">
                <h2>
                  {p.name} · {p.planTier}
                </h2>
                {!['Paused', 'Expired'].includes(state) && (
                  <b className={'tag ' + (d <= 3 ? 'urgent' : d <= 7 ? 'warn' : 'good')}>{days(t, d)}</b>
                )}
              </div>
              <div className="actions">
                <span
                  className={'tag ' + (state === 'Active' ? 'good' : state === 'Expired' ? 'urgent' : 'warn')}
                >
                  {lifecycle[state]} {p.pausedAt}
                </span>
                {(p.isStudentOrPromo || p.promoEndsOn || p.discountLabel) && (
                  <span className={'tag ' + (promoEndingSoon ? 'warn' : '')}>
                    🎓 {p.discountLabel || t('优惠', 'Promo')} {p.promoEndsOn && t('优惠至 ', 'until ')}
                    {p.promoEndsOn} {promoEndingSoon && t('· 14 天内到期', '· ends within 14 days')}
                  </span>
                )}
                {hasPriceChange && (
                  <strong className="warn">
                    {effectiveNextPrice > p.price ? t('涨价', 'Increase') : t('调价', 'Change')} ·{' '}
                    {t('当前', 'Current')} {p.currency} {p.price} → {t('下期', 'Next')} {p.currency}{' '}
                    {effectiveNextPrice}
                  </strong>
                )}
              </div>
              <p>
                {p.vendor} · {p.renewalDate} · {cycles[p.billingCycle]} · {p.currency} {p.price}{' '}
                {p.autoRenew ? t('自动续费', 'Auto-renew') : ''}
              </p>
              {state !== 'Paused' && (
                <LedgerMeter t={t} label={t('订阅周期', 'Billing cycle')} used={progressPercent} />
              )}
              {p.monthlyTokenBudget != null && (
                <LedgerMeter
                  t={t}
                  label={t('月预算', 'Monthly budget') + ' ' + n(p.monthlyTokenBudget) +
                    t(' Token · 按本机该工具近 30 天估算', ' tokens · local 30-day app estimate')}
                  used={['Paused', 'Expired'].includes(state) ? null : budgetUsed(data, p)}
                />
              )}
              <div className="actions">
                {state !== 'Expired' && (
                  <button
                    onClick={() =>
                      transition(p.id, state === 'Active' || state === 'Trial' ? 'Paused' : 'Active')
                    }
                  >
                    {state === 'Active' || state === 'Trial' ? t('暂停', 'Pause') : t('恢复', 'Resume')}
                  </button>
                )}
                {!['CanceledUntilExpiry', 'Expired'].includes(state) && (
                  <button onClick={() => transition(p.id, 'CanceledUntilExpiry')}>
                    {t('标记已取消（保留至到期）', 'Mark canceled until expiry')}
                  </button>
                )}
                <button onClick={() => edit(p)}>{t('编辑', 'Edit')}</button>
                <button onClick={() => save(() => rpc('subscriptions.renew', { id: p.id }))}>
                  {t('续期下一周期', 'Advance one cycle')}
                </button>
                <button
                  onClick={() =>
                    confirm(t('删除订阅记录？', 'Delete record?')) &&
                    save(() => rpc('subscriptions.delete', { id: p.id }))
                  }
                >
                  {t('删除', 'Delete')}
                </button>
              </div>
            </section>
          ),
        )}
      </div>
      <details className="usageDetails">
        <summary>{t('更多本地统计 · Claude Code、Antigravity、Gemini 与模型分布', 'More local stats · Claude Code, Antigravity, Gemini and model breakdown')}</summary>
        <section className="card stack compact">
          <h2>Claude Code</h2>
          {periods(claude, data.claudeStatus)}
        </section>
        <section className="card stack compact">
          <h2>Antigravity / Gemini</h2>
          <SourceInfo t={t} s={data.geminiStatus} />
          <p>
            {t('按条目修改时间统计', 'Entry modification times')} · 24h / 7d / 30d / {t('全部', 'All')}
          </p>
          {data.geminiStatus && ['Available', 'ParsePartial'].includes(data.geminiStatus.availability) ? (
            data.activity.map((x) => (
              <div className="row line" key={x.source}>
                {x.source}
                <b>
                  {x.day} / {x.week} / {x.month} / {x.entries}
                </b>
              </div>
            ))
          ) : (
            <b>{value(t, data.geminiStatus, 0)}</b>
          )}
        </section>
        <section className="card stack">
          <h2>{t('Claude 模型分布', 'Claude model distribution')} · 30d</h2>
          {pricing ? (
            <details>
              <summary>
                {t('定价表', 'Pricing')} v{pricing.version} · {t('更新于', 'Updated')} {pricing.updatedDate} ·{' '}
                {t('参考估算，非实际账单', 'Reference estimates only, not a bill')}
              </summary>
              <div className="scroll">
                <table>
                  <thead>
                    <tr>
                      <th>{pricing.currency} / 1M Tokens</th>
                      <th>{t('输入', 'Input')}</th>
                      <th>{t('输出', 'Output')}</th>
                      <th>{t('缓存读', 'Cache read')}</th>
                      <th>{t('缓存写', 'Cache write')}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {pricing.rates.map((r) => (
                      <tr key={r.modelPattern}>
                        <td>{r.label}</td>
                        <td>{r.inputPerMillion}</td>
                        <td>{r.outputPerMillion}</td>
                        <td>{r.cacheReadPerMillion}</td>
                        <td>{r.cacheWritePerMillion}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </details>
          ) : (
            <p>{t('定价表未知', 'Pricing unavailable')}</p>
          )}
          {data.models.map((x) => (
            <div key={x.model}>
              <div className="row">
                <b>
                  {x.model === 'unrecognized-model' ? t('未识别模型', 'Unrecognized model') : x.model} ·{' '}
                  {x.sharePercent.toFixed(1)}%
                </b>
                <span>
                  {n(x.tokens.total)} ·{' '}
                  {x.pricingMatched && x.estimatedUsdNullable != null
                    ? '≈ USD ' + x.estimatedUsdNullable.toFixed(4)
                    : t('未收录单价 / 未知', 'Price unavailable / Unknown')}
                </span>
              </div>

              {details(x.tokens)}
            </div>
          ))}
          <small>
            {t(
              '30 天 API 等效费用为固定单价估算，订阅制不据此另扣费。',
              '30-day API equivalents use illustrative rates. No additional subscription charge is implied.',
            )}
          </small>
        </section>

      </details>
    </>
  )
}
