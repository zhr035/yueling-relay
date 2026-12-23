import { useRef, useState } from 'react'
import { Radar, KeyRound } from 'lucide-react'
import { rpc, type IpPurityReport, type Channel, type AiAvailabilityCheck, type Vendor } from './rpc'
import type { PanelProps } from './Rules'
type T = PanelProps['t']
type NamedVendor = Exclude<Vendor, 'Custom'>
const allVendors: NamedVendor[] = ['Codex', 'Claude', 'Gemini', 'Antigravity', 'Cursor']
type ReportProps = { report: IpPurityReport; t: T }

export function Grade({ report: r, t }: ReportProps) {
  const grade = {
    Clean: t('低风险', 'Low risk'),
    Good: t('较低风险', 'Lower risk'),
    Moderate: t('中等风险', 'Moderate risk'),
    HighRisk: t('高风险', 'High risk'),
    Unknown: t('未知', 'Unknown'),
  }
  return (
    <span className={'tag grade ' + r.grade}>
      {r.purityScore ?? t('暂无法评分', 'No score')} · {grade[r.grade]}
    </span>
  )
}

function Service({ service: s, t }: { service: AiAvailabilityCheck; t: T }) {
  const [label, hint] = {
    Available: [
      t('网络可达', 'Reachable'),
      t('入口可达，权限另计。', 'Reachable. Account access may vary.'),
    ],
    RegionRestricted: [
      t('地区受限', 'Region restricted'),
      t('请核对服务支持的地区。', 'Check supported regions.'),
    ],
    RateLimited: [
      t('限流 429', 'Rate limited 429'),
      t('请求过多，稍后再试。', 'Too many requests. Try again later.'),
    ],
    Blocked: [t('被拒绝 403', 'Blocked 403'), t('服务拒绝了本次请求。', 'The service refused this request.')],
    Unreachable: [
      t('无法连接', 'Unreachable'),
      t('请用网络医生检查连接。', 'Run Network Doctor to investigate.'),
    ],
    Unknown: [t('未知', 'Unknown'), t('未能判断，请稍后重试。', 'Inconclusive. Try again later.')],
  }[s.state]
  return (
    <article className="readout stack compact">
      <h3>{s.vendor === 'Codex' ? 'Codex (OpenAI)' : s.displayName}</h3>
      <strong className={s.state}>{label}</strong>
      <small>{[s.edgeLoc, s.edgeColo].filter(Boolean).join(' · ') || t('边缘地区未知', 'Edge unknown')}</small>
      <small>
        HTTP {s.httpStatus ?? '—'} · {s.latencyMs} ms
      </small>
      <p>{s.httpStatus === 401 ? t('401 = 已通达鉴权入口', '401 = sign-in endpoint reached') : hint}</p>
    </article>
  )
}

export function networkLabel(r: IpPurityReport, t: T) {
  const unknown = t('未知', 'Unknown')

  const network = {
    Residential: t('住宅家宽', 'Residential'),
    Isp: t('运营商宽带', 'ISP'),
    Mobile: t('移动网络', 'Mobile'),
    Business: t('商业宽带', 'Business'),
    Datacenter: t('机房托管', 'Datacenter'),
    Unknown: unknown,
  }
  return network[r.networkType]
}

export function PurityReport({ report: r, t }: ReportProps) {
  const unknown = t('未知', 'Unknown')
  const flags = [
    t('住宅', 'Home'),
    t('机房', 'Hosting'),
    t('VPN·代理', 'VPN / proxy'),
    'Tor',
    t('滥用记录', 'Abuse'),
  ]
  return (
    <>
      <div className="row">
        <h3>
          {r.profileName} · {t('最近检测', 'Last checked')} {new Date(r.checkedAtUtc).toLocaleString()}
        </h3>
        <small>
          {t('数据来源', 'Source')} · {r.providerSource && r.providerSource !== 'Unknown' ? r.providerSource : unknown}
        </small>
      </div>
      {r.error && (
        <p className="warn">
          {t(
            '未取得出口信息，仍可查看各服务的检测结果。',
            'Exit lookup failed. Service checks are still shown.',
          )}{' '}
          · {r.error}
        </p>
      )}
      <div className="purityGrid">
        <div className="score stack">
          <span>{t('IP 纯净度', 'IP purity')}</span>
          <Grade report={r} t={t} />
          <small>{t('第三方估算 · 仅供参考', 'Third-party estimate only')}</small>
        </div>
        <div>
          <small>{t('出口 IP 与地区', 'Exit IP & region')}</small>
          <h2>{r.exitIp ?? unknown}</h2>
          <p>
            {r.countryName ?? unknown} {r.countryCode && '(' + r.countryCode + ')'} ·{' '}
            {[r.region, r.city].filter(Boolean).join(' / ') || unknown}
          </p>
        </div>
        <div>
          <small>{t('网络属性与运营商', 'Network & provider')}</small>
          <h2>{networkLabel(r, t)}</h2>
          <p>
            {r.asn ?? unknown} · {r.organization ?? unknown}
          </p>
        </div>
        <div>
          <small>{t('风险标记', 'Risk signals')}</small>
          <div className="actions">
            {[r.isResidential, r.isHosting, r.isProxyOrVpn, r.isTor, r.isAbuser].map((flag, i) => (
              <span key={i} className={'tag ' + (flag === true && i > 0 ? 'warn' : '')}>
                {flags[i]} · {flag === null ? unknown : flag ? t('检出', 'Detected') : t('正常', 'Clear')}
              </span>
            ))}
          </div>
          {!r.hasDeepIntel && (
            <small>
              {t('配置可选免费 Key 可查看更多风险标记', 'An optional free key can reveal more signals.')}
            </small>
          )}
        </div>
        <div>
          <small>{t('Cloudflare 边缘出口对照', 'Cloudflare edge comparison')}</small>
          <h3>
            {r.cloudflareExitIp ?? unknown} · {r.cloudflareLoc ?? unknown} · {r.cloudflareColo ?? unknown}
          </h3>
          {r.routeConsistent === null ? (
            <p>{t('暂无法对照', 'Comparison unavailable')}</p>
          ) : r.routeConsistent ? (
            <p className="good">{t('本次查询出口一致', 'Exits match for these checks')}</p>
          ) : (
            <p className="warn">
              {t(
                '出口不同，请检查分流或 CDN 路径。仅凭差异无法判定 DNS 泄露。',
                'Exits differ. Check routing and CDN paths. This alone cannot establish a DNS leak.',
              )}
            </p>
          )}
        </div>
      </div>
      <small>
        {t(
          '出口查询只反映到查询服务的路径。分流或 CDN 可能让目标服务看到不同的出口。风险估计有误差，不代表厂商的风控裁决。',
          'Exit lookups reflect the path to the lookup service. Routing or CDNs can change the exit seen by a vendor. Risk estimates can be wrong and do not represent vendor decisions.',
        )}
      </small>
      <h3>{t('目标服务 · 网络可达性', 'Service endpoints · network reachability')}</h3>
      {r.excludedVendors && r.excludedVendors.length > 0 && (
        <small>
          {t('已按厂商排除（未发起任何网络探测）', 'Excluded by vendor filter (no requests sent)')}:{' '}
          {r.excludedVendors.join(', ')}
        </small>
      )}
      <div className="serviceGrid">
        {r.services.map((service) => (
          <Service key={service.vendor} service={service} t={t} />
        ))}
      </div>
      <small>
        {t(
          '仅检查网络连接、TLS 和 HTTP 状态，不读登录凭据、不消耗模型额度。可达不代表账号或模型可用。',
          'Checks cover connectivity, TLS and HTTP status only. They read no login credentials, use no model quota and cannot establish account or model access.',
        )}
      </small>
    </>
  )
}

export function Purity({
  config,
  t,
  channels,
  run,
  update,
  reports,
  check,
  checking,
}: PanelProps & {
  channels: Channel[]
  reports: IpPurityReport[]
  checking: boolean
  check: (target: { profileId?: string; appKey?: string; excludedVendors?: NamedVendor[] }) => void
}) {
  const [target, select] = useState('')
  const [extraExcluded, setExtraExcluded] = useState<NamedVendor[]>([])
  const key = useRef<HTMLInputElement>(null)
  const { profiles, activeProfileId, hasIpPurityApiKey, excludedVendors: globalExcluded = [] } = config.settings
  const excluded = Array.from(new Set([...globalExcluded, ...extraExcluded]))
  const options = [
    ...profiles.map((p) => ({ value: 'p:' + p.id, label: p.id === 'direct' ? t('直连', 'Direct') : p.name })),
    ...channels
      .filter((c) => c.isolated)
      .map((c) => ({
        value: 'a:' + c.appKey,
        label: t('独立通道 · ', 'Channel · ') + c.displayName + ' · ' + c.effectiveProfileName,
      })),
  ]
  const value = options.some((x) => x.value === target) ? target : 'p:' + activeProfileId
  const report = reports.find((r) =>
    r.appKey
      ? 'a:' + r.appKey === value &&
        channels.some((c) => c.appKey === r.appKey && c.effectiveProfileId === r.profileId)
      : 'p:' + r.profileId === value,
  )
  function save(clear: boolean) {
    const apiKey = key.current!.value.trim()
    key.current!.value = ''
    void run(async () => update(await rpc('purity.setApiKey', clear ? { clear: true } : { apiKey })))
  }
  return (
    <section id="purity" className="card stack">
      <h2>
        <Radar />
        {t('IP 纯净度与五大 AI 网络可达性', 'IP purity & network reachability for five AI services')}
      </h2>
      <div className="actions">
        <select
          disabled={checking}
          aria-label={t('检测出口', 'Exit to check')}
          value={value}
          onChange={(e) => select(e.target.value)}
        >
          {options.map((x) => (
            <option key={x.value} value={x.value}>
              {x.label}
            </option>
          ))}
        </select>
        <button
          className="primary"
          disabled={checking}
          onClick={() =>
            check({
              ...(value.startsWith('a:') ? { appKey: value.slice(2) } : { profileId: value.slice(2) }),
              ...(excluded.length > 0 ? { excludedVendors: excluded } : {}),
            })
          }
        >
          {checking
            ? t('正在检测…', 'Checking…')
            : t('检测 IP 与 AI 网络可达性', 'Check IP & AI reachability')}
        </button>
      </div>
      <div className="actions">
        <small>{t('本次排除厂商：', 'Exclude vendors:')}</small>
        {allVendors.map((v) => {
          const locked = globalExcluded.includes(v)
          const checked = excluded.includes(v)
          return (
            <label key={v} className="checkline">
              <input
                type="checkbox"
                disabled={checking || locked}
                checked={checked}
                onChange={(e) =>
                  setExtraExcluded(
                    e.target.checked ? [...extraExcluded, v] : extraExcluded.filter((x) => x !== v),
                  )
                }
              />
              {v}
              {locked && <small>({t('全局已排除', 'global')})</small>}
            </label>
          )
        })}
      </div>
      <small>
        {t(
          '只测所选出口，不切换节点。本工具尊重各服务商的服务条款及地区、账户政策。',
          'Tests the selected exit without switching. This tool respects each provider’s terms of service and regional and account policies.',
        )}
      </small>
      {report && <PurityReport report={report} t={t} />}
      <details className="line">
        <summary>
          {t('可选：配置 ipapi.is 免费 Key 解锁深度情报', 'Optional · Free ipapi.is key for deeper checks')} ·{' '}
          {hasIpPurityApiKey ? t('已加密保存', 'Encrypted') : t('未配置', 'Not set')}
        </summary>
        <form
          className="actions"
          autoComplete="off"
          onSubmit={(e) => {
            e.preventDefault()
            save(false)
          }}
        >
          <KeyRound />
          <input
            required
            ref={key}
            aria-label="ipapi.is API Key"
            type="password"
            autoComplete="new-password"
            maxLength={512}
          />
          <button>{t('加密保存', 'Save encrypted')}</button>
          <button type="button" disabled={!hasIpPurityApiKey} onClick={() => save(true)}>
            {t('清除', 'Clear')}
          </button>
        </form>
      </details>
    </section>
  )
}
