import { Matrix, reason, type Live } from './Channels'
import { useState } from 'react'
import { LockKeyhole, ShieldCheck, ShieldAlert, ScanLine } from 'lucide-react'
import { rpc, type Cage, type Policy } from './rpc'
import type { PanelProps } from './Rules'

type Text = PanelProps['t']
export function label(t: Text, code?: string) {
  const names: Record<string, string> = {
    Disabled: '已关闭',
    Armed: '待核验',
    Verifying: '核验中',
    Tripped: '已熔断',
    None: '通过',
    IpDrift: '出口 IP 漂移',
    GeoViolation: '地区受限',
    DirectLeak: '裸连风险',
    ProxyDropped: '代理建链失败',
    AuthFailed: '代理认证失败',
    ManualLock: '手动锁定',
    SystemResumed: '系统休眠唤醒',
    NetworkChanged: '网络变动',
  }
  if (code === 'Clear') return t('出口已核验', 'Exit verified')
  if (code === 'ProbeUnavailable')
    return t('未验证（出口信息源暂不可用）', 'Unverified (exit information temporarily unavailable)')
  return code ? t(names[code] ?? code, code.replace(/([a-z])([A-Z])/g, '$1 $2')) : '—'
}
type Controls = { cage?: Cage; setCage: (s: Cage) => void; panic: () => void }
export function LockBanner({ cage, setCage, t, run, reload }: PanelProps & Controls & Live) {
  if (cage?.state === 'Armed' && cage.tripReason === 'ProbeUnavailable')
    return (
      <div role="alert" className="lockBanner sourceWarning">
        {t('全局桥', 'Global bridge')} · {reason(t, 'ProbeUnavailable')}
      </div>
    )
  if (cage?.state !== 'Tripped') return null
  const event =
    cage.recentEvents.find(
      (x) => x.state === 'Tripped' && x.reason === cage.tripReason && x.timestampUtc === cage.lastTrippedAtUtc,
    ) ??
    cage.recentEvents.find((x) => x.closedConnections > 0) ??
    cage.recentEvents[0]
  return (
    <div role="alert" className="lockBanner row">
      <strong>YL3020 · {label(t, cage.tripReason)}</strong>
      <span>
        {event?.previousIp ?? '—'} → {event?.currentIp ?? '—'} {event?.countryCode} · {t('已切断', 'Closed')}{' '}
        {event?.closedConnections ?? 0}
      </span>
      <button
        onClick={() =>
          run(async () => {
            setCage(await rpc('cage.resetBreaker', { acceptNewIp: false }))
            await reload()
          })
        }
      >
        <ShieldCheck />
        {t('复检并解锁全部通道', 'Recheck & unlock all channels')}
      </button>
    </div>
  )
}

export function Guard(props: PanelProps & Controls & Live) {
  const { cage, setCage, panic, config, run, t, update, say } = props
  const [policy, set] = useState(config.settings.cagePolicy)
  const [accept, allow] = useState(false)
  const last = cage?.lastCheck
  const locked = cage?.state === 'Tripped'
  const guardian = config.settings.uiPreferences.personaMode === 'Guardian'
  const checks = {
    enabled: t('启用结界（定期检查出口）', 'Enable periodic exit checks'),
    failClosedOnLaunch: t('启动前核验出口，失败则停止启动', 'Check IP before launch (stop if it fails)'),
    pinExitIp: t('锁定出口 IP（只用指定地址）', 'Lock to one exit IP'),
    tripOnIpDrift: t('出口 IP 变化时断开连接', 'Disconnect when the exit IP changes'),
    rejectDirectLeak: t('代理失败时禁止回退到直连', 'Block direct fallback if the proxy fails'),
  }
  const patch = (p: Partial<Policy>) => set({ ...policy, ...p })
  const verify = (pin: boolean) =>
    run(async () => {
      setCage(await (pin ? rpc('cage.pinCurrent') : rpc('cage.verifyNow')))
      await props.reload()
      say(
        pin
          ? t('已核验并锁定本次出口 IP', 'Exit IP verified and pinned for this run')
          : t('出口核验通过', 'Exit verified'),
      )
    })
  return (
    <>
      <div className="row">
        <h1>{t('结界守卫', 'Cage Guard')}</h1>
        <button className="danger" type="button" onClick={panic}>
          <ShieldAlert />
          {t('全部通道紧急熔断', 'Trip all channels')}
        </button>
      </div>
      <Matrix {...props} />
      <section className="card stack compact">
        <div className="row">
          <h2>
            <ShieldCheck />
            {label(t, cage?.state === 'Armed' && cage.tripReason === 'ProbeUnavailable' ? cage.tripReason : cage?.state)}
          </h2>
          <span className="tag">
            {last?.checkedAtUtc ? new Date(last.checkedAtUtc).toLocaleString() : t('未检测', 'Not checked')}
          </span>
        </div>
        <div className="readings">
          <div>
            IP<b>{last?.exitIp ?? '—'}</b>
            {last?.countryCode} {last?.region}
          </div>
          <div>
            ASN<b>{last?.asn ?? '—'}</b>
            {last?.organization}
          </div>
          <div>
            {t('直连对照', 'Direct comparison')}
            <b>{last?.directIp ?? '—'}</b>
            {last?.directLeak
              ? t('裸连风险', 'Leak risk')
              : last?.directIp
                ? t('IP 不同', 'Different IP')
                : t('未检测', 'Not checked')}
          </div>
        </div>
        <p>
          {guardian
            ? t('我只守护经过代理桥的连接。', 'I guard connections through this bridge only.')
            : t('范围仅限代理桥。', 'Scope limited to bridge traffic.')}
          {t(
            ' 探测会访问第三方 IP 服务，防裸连会额外做同族直连对照。两次检查之间 IP 仍可能变化。出口通过核验不代表 AI 服务可用。',
            ' Checks contact external IP services. Leak checks compare direct traffic in the same address family. Drift can occur between checks. A verified exit does not confirm AI service availability.',
          )}
        </p>
        <div className="actions">
          <button className="primary" disabled={locked} onClick={() => verify(false)}>
            <ScanLine />
            {t('检查共享出口', 'Verify global bridge')}
          </button>
          <button disabled={locked} onClick={() => verify(true)}>
            <LockKeyhole />
            {t('记住当前出口 IP', 'Pin global exit')}
          </button>
          <small>
            {t('基线', 'Baseline')} · {cage?.baseline?.exitIp ?? '—'}
          </small>
        </div>
      </section>
      {locked && (
        <section className="card stack compact">
          <h2>{t('恢复受管连接', 'Restore managed traffic')}</h2>
          <label className="actions">
            <input type="checkbox" checked={accept} onChange={(e) => allow(e.target.checked)} />
            {t(
              '接受本次检测到的 IP，仍须符合固定 IP、地区和防裸连策略',
              'Accept new automatic baselines. Fixed IP, region and leak checks still apply.',
            )}
          </label>
          <button
            onClick={() =>
              run(async () => {
                setCage(await rpc('cage.resetBreaker', { acceptNewIp: accept }))
                await props.reload()
              })
            }
          >
            {t('复检并解锁全部通道', 'Recheck & unlock all channels')}
          </button>
        </section>
      )}
      <form
        className="card stack"
        onSubmit={(e) => {
          e.preventDefault()
          const form = new FormData(e.currentTarget)
          const codes = (key: string) =>
            String(form.get(key))
              .toUpperCase()
              .split(/[\s,，]+/)
              .filter(Boolean)
          void run(async () => {
            const result = await rpc('cage.updatePolicy', {
              ...policy,
              allowedCountries: codes('allow'),
              blockedCountries: codes('block'),
            })
            update(result)
            set(result.settings.cagePolicy)
            await props.reload()
            say(t('结界策略已保存', 'Cage policy saved'))
          })
        }}
      >
        <h2>{t('出口策略', 'Exit policy')}</h2>
        <div className="fields">
          {(Object.keys(checks) as (keyof typeof checks)[]).map((key) => (
            <label className="checkline" key={key}>
              <input
                type="checkbox"
                checked={policy[key]}
                onChange={(e) => patch({ [key]: e.target.checked })}
              />
              {checks[key]}
            </label>
          ))}
        </div>
        <div className="fields">
          <label>
            {t('固定 IP · 留空按节点自动锁定', 'Fixed IP · blank for per-node pinning')}
            <input
              value={policy.pinnedExitIp ?? ''}
              onChange={(e) => patch({ pinnedExitIp: e.target.value.trim() || null })}
            />
          </label>
          <label>
            {t('巡检间隔 · 秒（默认 120）', 'Interval · seconds (default 120)')}
            <input
              type="number"
              min="10"
              max="300"
              required
              value={policy.checkIntervalSeconds}
              onChange={(e) => patch({ checkIntervalSeconds: Number(e.target.value) })}
            />
          </label>
          <label>
            {t('允许地区 · 留空不限', 'Allowed · blank for all')}
            <input
              name="allow"
              placeholder="US, JP, SG, TW"
              defaultValue={policy.allowedCountries.join(', ')}
            />
          </label>
          <label>
            {t('禁止地区 · 优先拦截', 'Blocked · takes priority')}
            <input name="block" defaultValue={policy.blockedCountries.join(', ')} />
          </label>
        </div>
        <p>
          {t(
            '开启保护后，保存设置或切换节点会断开旧连接。出口验证通过后才能重新连接。',
            'Enabling or saving an active policy and changing routes close old tunnels until exits are verified.',
          )}
        </p>
        <div className="actions">
          {policy.allowedCountries.map((code) => (
            <span className="good tag" key={'a' + code}>
              + {code}
            </span>
          ))}
          {policy.blockedCountries.map((code) => (
            <span className="tag urgent" key={'b' + code}>
              − {code}
            </span>
          ))}
        </div>
        <button className="primary">{t('保存策略', 'Save policy')}</button>
      </form>
      <section className="card stack compact">
        <h2>
          {t('巡检记录', 'Audit timeline')} · {t('连续失败', 'Failures')} {cage?.consecutiveFailures ?? 0} ·{' '}
          {t('熔断', 'Trips')} {cage?.totalTrips ?? 0}
        </h2>
        {!cage?.recentEvents.length && <p>{t('暂无记录', 'No checks yet')}</p>}
        <p>
          {t(
            '唤醒或切网后，旧核验自动失效，需重验出口。',
            'Wake or network changes invalidate previous checks. Verify again before relying on the exit.',
          )}
        </p>
        {cage?.recentEvents.map((ev, i) => (
          <div className="row line" key={i}>
            <small>{new Date(ev.timestampUtc).toLocaleString()}</small>
            <b className={ev.reason === 'None' ? 'good' : 'warn'}>{label(t, ev.reason)}</b>
            <span>
              {ev.previousIp ?? '—'} → {ev.currentIp ?? '—'} {ev.countryCode} · {t('切断', 'Closed')}{' '}
              {ev.closedConnections}
            </span>
          </div>
        ))}
      </section>
    </>
  )
}
