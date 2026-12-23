import { useState } from 'react'
import { Copy, Download, FolderOpen, Stethoscope } from 'lucide-react'
import { rpc, layers as order, type Channel, type Scope, type Report, type Snapshot, type Vendor } from './rpc'
import type { PanelProps } from './Rules'
type NamedVendor = Exclude<Vendor, 'Custom'>
const allVendors: NamedVendor[] = ['Codex', 'Claude', 'Gemini', 'Antigravity', 'Cursor']

export function Findings({ env, t }: { env?: Snapshot; t: PanelProps['t'] }) {
  const labels: Record<string, string> = {
    Present: t('已设置', 'Set'),
    Unset: t('未设置', 'Unset'),
    Unknown: t('无法解析', 'Unknown'),
    NoListener: t('未发现监听，请核实端口', 'No listener, verify port'),
    Listening: t('正在监听', 'Listening'),
  }
  return (
    <details className="card compact">
      <summary>{t('只读环境比对', 'Read-only environment comparison')} · HKCU / HKLM / WinINET</summary>
      {!env?.findings && <p>{t('未取得快照', 'Snapshot unavailable')}</p>}
      {env?.findings?.map((f, i) => (
        <div key={i} className="row line">
          <span>
            {f.scope} · {f.key}
          </span>
          <span className={f.differs || f.status === 'NoListener' ? 'warn' : ''}>
            {labels[f.status]} {f.differs && t('· 配置不同', '· differs')}
          </span>
        </div>
      ))}
    </details>
  )
}

export function Doctor({
  config,
  t,
  run,
  say,
  report,
  start,
  channels,
}: PanelProps & {
  report?: Report
  channels: Channel[]
  start: (id: string, vendor: Scope, appKey?: string, excludedVendors?: NamedVendor[]) => void
}) {
  const globalExcluded = config.settings.excludedVendors ?? []
  const [extraExcluded, setExtraExcluded] = useState<NamedVendor[]>([])
  const excluded = Array.from(new Set([...globalExcluded, ...extraExcluded]))
  const choices: Scope[] = ['All', ...allVendors.filter((v) => !excluded.includes(v))]
  const [vendor, choose] = useState<Scope>(choices.find((v) => v === report?.scopeVendor) ?? 'All')
  const effectiveVendor: Scope = choices.includes(vendor) ? vendor : 'All'
  const allExcluded = choices.length === 1
  const [key, target] = useState(report?.appKey ?? '')
  const [byApp, toggle] = useState(!!report?.appKey)
  const [id, select] = useState(
    config.settings.profiles.some((p) => p.id === report?.profileId)
      ? report!.profileId
      : config.settings.activeProfileId,
  )
  const [summary, show] = useState('')
  const [logs, setLogs] = useState<string[]>()
  const bindings: Record<string, string> = {
    Unbound: t('未启动', 'Stopped'),
    Listening: t('待命就绪', 'Ready'),
    Bound: t('正在转发', 'Forwarding'),
    Degraded: t('代理异常', 'Proxy error'),
    Failed: t('启动失败', 'Start failed'),
  }
  const layers: Record<string, [string, string]> = {
    LocalNetwork: [t('本机网络', 'Network'), t('检查网络适配器和连接。', 'Check the network adapter.')],
    ProxyConfig: [
      t('代理配置', 'Configuration'),
      t('检查协议、主机和已保存的凭据。', 'Verify protocol, host and saved credentials.'),
    ],
    ProxyDns: ['DNS', t('检查代理域名和 DNS 解析。', 'Check proxy hostname and DNS.')],
    ProxyTcp: ['TCP', t('确认代理已启动，核对端口与防火墙。', 'Check listener, port and firewall.')],
    ProxyHandshake: [
      t('代理握手', 'Handshake'),
      t('确认 TLS 证书与代理协议。', 'Verify proxy certificate and protocol.'),
    ],
    ProxyAuth: [
      t('代理认证', 'Proxy authentication'),
      t('重新保存代理账号和密码后再测。', 'Save credentials again and test the profile.'),
    ],
    TunnelConnect: [
      t('连接目标服务', 'Tunnel'),
      t('检查目标地址、出口与 CONNECT 权限。', 'Check destination, egress and CONNECT permissions.'),
    ],
    TargetTls: [
      t('目标证书', 'Target TLS'),
      t(
        '检查时钟、证书名称、信任链和 HTTPS 拦截。',
        'Check clock, hostname, trust chain and TLS interception.',
      ),
    ],
    HttpReachability: ['HTTP', t('检查服务状态与访问权限。', 'Check service availability and access.')],
  }
  const tips: Record<string, string> = {
    CertificateNameMismatch: t(
      '证书名称与目标不符，请核对域名并检查 HTTPS 拦截。',
      'Certificate name mismatch. Check the host and TLS interception.',
    ),
    CertificateChainError: t(
      '证书链校验失败，请核对系统时钟与受信任的签发机构。',
      'Certificate chain rejected. Check the clock and trusted issuers.',
    ),
    AuthenticationRequired: t('已连上服务，需要登录。', 'Reachable. Service authentication required.'),
    AccessDenied: t(
      '服务端拒绝，请核对权限与服务地区。',
      'Access denied. Verify permissions and service region.',
    ),
    RateLimited: t('请求受限，请稍后重试。', 'Rate limited. Retry later.'),
    ServerError: t('服务端异常，请稍后检查服务状态。', 'Server error. Check service status later.'),
  }
  const states: Record<string, string> = {
    Passed: t('通过', 'Passed'),
    Failed: t('失败', 'Failed'),
    Warning: t('注意', 'Warning'),
    Skipped: t('跳过', 'Skipped'),
  }
  return (
    <>
      <h1>{t('网络医生', 'Network doctor')}</h1>
      <section className="card stack compact">
        <h2>
          <Stethoscope />
          {t('九层体检', 'Nine-layer check')}
        </h2>
        <p>
          {config.settings.uiPreferences.personaMode === 'Guardian'
            ? t(
                '我只用所选出口检查服务能否连通，不读取登录文件，也不消耗 Token。',
                'I’ll check reachability on this route without reading sign-in files or using tokens.',
              )
            : t(
                '独立测试所选出口。仅发送 HEAD，不读取登录文件，不消耗 Token。',
                'Tests this route independently via HEAD. No sign-in files or tokens used.',
              )}
        </p>
        <div className="actions">
          {choices.map((v) => (
            <button
              key={v}
              aria-pressed={v === effectiveVendor}
              className={v === effectiveVendor ? 'selected' : ''}
              onClick={() => choose(v)}
            >
              {v === 'All' ? t('全厂商体检（已过滤排除项）', 'All included vendors') : v === 'Codex' ? 'Codex (OpenAI)' : v}
            </button>
          ))}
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
                  disabled={locked}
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
        <div className="actions">
          <button className={!byApp ? 'selected' : ''} onClick={() => toggle(false)}>
            {t('代理节点', 'Profile')}
          </button>
          <button
            className={byApp ? 'selected' : ''}
            onClick={() => {
              toggle(true)
              if (!key) target(channels[0]?.appKey ?? 'global')
            }}
          >
            {t('应用通道', 'App channel')}
          </button>
        </div>
        <div className="row">
          {byApp ? (
            <select
              aria-label={t('应用通道', 'App channel')}
              value={key}
              onChange={(e) => target(e.target.value)}
            >
              <option value="global">{t('共享通道', 'Shared channel')}</option>
              {channels.map((c) => (
                <option key={c.appKey} value={c.appKey}>
                  {c.displayName} · {c.effectiveProfileName}
                </option>
              ))}
            </select>
          ) : (
            <select
              aria-label={t('诊断出口', 'Diagnostic route')}
              value={id}
              onChange={(e) => select(e.target.value)}
            >
              {config.settings.profiles.map((p) => (
                <option key={p.id} value={p.id}>
                  {p.name}
                </option>
              ))}
            </select>
          )}
          <button
            className="primary"
            disabled={allExcluded}
            onClick={() => {
              show('')
              start(id, effectiveVendor, byApp ? key : undefined, excluded)
            }}
          >
            {t('开始体检', 'Run checks')}
          </button>
        </div>
        <div className="actions">
          <button
            onClick={() =>
              run(async () => {
                const result = await rpc('diagnostics.exportReport')
                show(result.markdown)
                say(result.fileName)
              })
            }
          >
            <Download />
            {t('导出脱敏报告', 'Export redacted report')}
          </button>
          <button
            onClick={() =>
              run(async () => {
                const text = summary || (await rpc('diagnostics.exportReport')).markdown
                show(text)
                await navigator.clipboard.writeText(text)
                say(t('已复制摘要', 'Summary copied'))
              })
            }
          >
            <Copy />
            {t('复制摘要', 'Copy summary')}
          </button>
          <button
            onClick={() =>
              run(async () => {
                await rpc('shell.openReportsDir')
              })
            }
          >
            <FolderOpen />
            {t('报告目录', 'Reports')}
          </button>
          <button onClick={() => run(async () => setLogs(await rpc('logs.recent')))}>
            {t('最近日志', 'Recent logs')}
          </button>
        </div>
        {summary && <pre>{summary}</pre>}
        {logs && <pre>{logs.join('\n') || '—'}</pre>}
      </section>
      {report && (
        <>
          <p>
            {t('最近报告', 'Last report')} ·{' '}
            {report.appKey
              ? (channels.find((c) => c.appKey === report.appKey)?.displayName ??
                t('共享通道', 'Shared channel'))
              : t('代理节点', 'Profile')}{' '}
            · {new Date(report.checkedAt).toLocaleString()} ·{' '}
            {config.settings.profiles.find((p) => p.id === report.profileId)?.name ?? '—'} ·{' '}
            {bindings[report.bindingState]}
            {report.excludedVendors && report.excludedVendors.length > 0 && (
              <>
                {' '}
                · {t('已排除厂商（未探测）', 'Excluded (not probed)')}: {report.excludedVendors.join(', ')}
              </>
            )}
          </p>
          <Findings env={report.environment ?? undefined} t={t} />
          <div className="vendorGrid">
            {report.vendorSummaries.map((v) => {
              const layer = v.firstFailedLayer
              const issue = v.endpoints
                .flatMap((e) => e.steps)
                .find((s) => s.layer === layer && s.state === v.overallState)
              const tone =
                v.overallState === 'Failed' ? 'urgent' : v.overallState === 'Passed' ? 'good' : 'warn'
              const skipped = v.endpoints.some((e) => e.steps.some((s) => s.state === 'Skipped'))
              return (
                <section key={v.vendor} className="card stack vendor">
                  <div className="row">
                    <h2>{v.vendorName}</h2>
                    <b className={'tag ' + tone}>{states[v.overallState]}</b>
                  </div>
                  <h3 className={tone}>
                    {layer
                      ? t(
                          '卡在第 ' + (order.indexOf(layer) + 1) + ' 层',
                          'Issue at L' + (order.indexOf(layer) + 1),
                        ) +
                        ' · ' +
                        layers[layer][0] +
                        ' (' +
                        layer +
                        ')'
                      : skipped
                        ? t('适用层均通过', 'Applicable layers passed')
                        : t('全部 9 层通过', 'All 9 layers passed')}
                  </h3>
                  <p>
                    {layer ? (
                      <>
                        {issue?.httpStatus && 'HTTP ' + issue.httpStatus + ' · '}
                        {issue?.errorCode ?? issue?.detail} ·{' '}
                        {(issue && tips[issue.detail]) || layers[layer][1]}
                      </>
                    ) : (
                      t(
                        '端点可达，认证要求请查看各端点的 HTTP 状态。',
                        'Endpoints reachable. See HTTP status for authentication requirements.',
                      )
                    )}
                  </p>
                  <details>
                    <summary>
                      {t('查看端点', 'Endpoints')} · {v.endpoints.length} · L1–L9
                    </summary>
                    {v.endpoints.map((endpoint) => (
                      <div className="line" key={endpoint.host + endpoint.port}>
                        <h2>
                          {endpoint.host}:{endpoint.port}
                        </h2>
                        <ol className="timeline">
                          {endpoint.steps.map((s, i) => {
                            const [label, advice] = layers[s.layer]
                            const alert = ['Warning', 'Failed'].includes(s.state)
                            const tip = tips[s.detail] ?? (alert ? advice : '')
                            return (
                              <li key={s.layer} className={alert ? 'warn' : s.state === 'Passed' ? 'good' : ''}>
                                <div className="row">
                                  <span className="grow">
                                    L{i + 1} · {label}
                                  </span>
                                  <span>
                                    {states[s.state]} {s.httpStatus && 'HTTP ' + s.httpStatus} {s.errorCode}
                                  </span>
                                  <small>{s.state === 'Skipped' ? '—' : s.milliseconds + ' ms'}</small>
                                </div>
                                {tip && <p>{tip}</p>}
                              </li>
                            )
                          })}
                        </ol>
                      </div>
                    ))}
                  </details>
                </section>
              )
            })}
          </div>
        </>
      )}
    </>
  )
}
