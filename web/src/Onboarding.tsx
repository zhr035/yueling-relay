import { useEffect, useRef, useState } from 'react'
import { ArrowRight, ScanLine, ShieldCheck } from 'lucide-react'
import { rpc, preview, type Candidate, type Scan, type Prefs, type Handshake } from './rpc'
import { Grade } from './Purity'
import type { IpPurityReport } from './rpc'
import { defaults, ScopeNote, type Live } from './Channels'
import type { PanelProps } from './Rules'
type Props = PanelProps &
  Live & {
    onPurity: (r: IpPurityReport) => void
    busy: boolean
    error: string
    scan?: Scan
    discover: () => Promise<void>
    finish: () => void
  }
export function Onboarding({
  onPurity,
  config,
  t,
  update,
  run,
  reload,
  scan,
  discover,
  finish,
  busy,
  error,
}: Props) {
  const dialog = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const el = dialog.current!
    el.showModal()
    return () => el.close()
  }, [])
  const [purity, report] = useState<IpPurityReport>()
  const [step, go] = useState(0)
  const [selected, select] = useState<string[]>([])
  const [nodes, list] = useState<Candidate[]>()
  const [test, show] = useState<Handshake>()
  const { uiPreferences: ui, cagePolicy, profiles, activeProfileId, clientChannels } = config.settings
  const prefs = (patch: Partial<Prefs>) =>
    run(async () => update(await rpc('settings.update', { ...ui, ...patch })))
  const done = () =>
    run(async () => {
      update(await rpc('settings.update', { onboardingCompleted: true }))
      finish()
    })
  const next = () =>
    run(async () => {
      if (step === 0) await discover()
      if (step === 1) {
        for (const app of scan?.installations ?? []) {
          if (
            !selected.includes(app.appKey) ||
            clientChannels.some((c) => c.appKey.toLowerCase() === app.appKey.toLowerCase() && c.isolateBridge)
          )
            continue
          const result = await rpc('channels.save', defaults(app))
          update(result.config)
        }
        await reload()
      }
      go(step + 1)
    })
  const activate = async (id: string) => {
    report(undefined)
    show(undefined)
    const result = await rpc('profiles.activate', { id, switchMode: 'Graceful' })
    update(result.config)
    await reload()
  }
  const titles = [
    t('欢迎来到月玲灵枢', 'Welcome to YueLing Relay'),
    t('选择要单独设置的 AI 工具', 'Discover AI clients'),
    t('选个出口，试试连接', 'Choose and test a route'),
    t('决定要不要开启保护', 'Cage Guard & coverage'),
  ]
  return (
    <dialog
      ref={dialog}
      aria-labelledby="introTitle"
      onCancel={(e) => {
        e.preventDefault()
        if (!busy) void done()
      }}
    >
      <fieldset disabled={busy} className="stack">
        <div className="row">
          <span className="eyebrow">YueLing Relay · 0{step + 1} / 04</span>
          <button className="link" onClick={done}>
            {t('稍后再说', 'Skip for now')}
          </button>
        </div>
        <div className="steps">
          {titles.map((x, i) => (
            <i className={i <= step ? 'lit' : ''} key={x} />
          ))}
        </div>
        {preview && (
          <small className="warn">{t('预览模式（模拟数据）', 'Preview mode (simulated data)')}</small>
        )}
        <div className="actions">
          <img src="/yueling-avatar.png" width="64" alt="" />
          <h1 id="introTitle">{titles[step]}</h1>
        </div>
        {step === 0 && (
          <>
            <p>
              {ui.personaMode === 'Guardian'
                ? t(
                    '我是月玲。我只给从这里启动的工具设置代理，不改系统代理，也不会关闭你的应用。',
                    'I’m YueLing. I set the proxy only for tools launched here. Your system proxy and open apps stay untouched.',
                  )
                : t(
                    '代理仅作用于从这里启动的工具。不改系统代理，不关闭已有应用。',
                    'Proxy environment changes apply only to new processes. Local loopback only. No forced app termination.',
                  )}
            </p>
            <label className="row line">
              {t('语言', 'Language')}
              <select
                value={ui.language}
                onChange={(e) => prefs({ language: e.target.value as Prefs['language'] })}
              >
                <option value="zh-CN">简体中文</option>
                <option value="en-US">English</option>
              </select>
            </label>
            <label className="row line">
              {t('外观', 'Appearance')}
              <select value={ui.theme} onChange={(e) => prefs({ theme: e.target.value as Prefs['theme'] })}>
                <option value="Dark">{t('月夜', 'Dark')}</option>
                <option value="Light">{t('月白', 'Light')}</option>
                <option value="System">{t('系统', 'System')}</option>
              </select>
            </label>
            <label className="row line">
              {t('文案', 'Voice')}
              <select
                value={ui.personaMode}
                onChange={(e) => prefs({ personaMode: e.target.value as Prefs['personaMode'] })}
              >
                <option value="Guardian">{t('月玲守护语', 'Guardian')}</option>
                <option value="Professional">{t('专业模式', 'Professional')}</option>
              </select>
            </label>
          </>
        )}
        {step === 1 && (
          <>
            <p>
              {t(
                '勾选后点下一步，各工具就有自己的专用通道。默认使用首页节点，保留已有设置。',
                'Continue to isolate selected clients using the global route. Existing isolated channels are preserved.',
              )}
            </p>
            {scan?.installations.map((i) => {
              const saved = clientChannels.some(
                (c) => c.appKey.toLowerCase() === i.appKey.toLowerCase() && c.isolateBridge,
              )
              return (
                <label key={i.appKey} className="actions line">
                  <input
                    type="checkbox"
                    disabled={saved}
                    checked={saved || selected.includes(i.appKey)}
                    onChange={(e) =>
                      select(
                        e.target.checked ? [...selected, i.appKey] : selected.filter((k) => k !== i.appKey),
                      )
                    }
                  />
                  {i.displayName ?? i.vendor}
                  <small>
                    {i.kind} · {i.executable}
                  </small>
                </label>
              )
            })}
            {!scan?.installations.length && (
              <p>{t('未发现客户端，可稍后添加。', 'No clients found. Add them later.')}</p>
            )}
            <button onClick={() => run(discover)}>
              <ScanLine />
              {t('重新扫描', 'Scan again')}
            </button>
          </>
        )}
        {step === 2 && (
          <>
            <p>
              {t(
                '选择后立即切换首页节点。选直连就不走代理。',
                'Selection immediately changes the global route. Direct skips the proxy.',
              )}
            </p>
            <div className="actions">
              <select
                value={activeProfileId}
                aria-label={t('全局出口', 'Global route')}
                onChange={(e) => {
                  const id = e.target.value
                  void run(() => activate(id))
                }}
              >
                {profiles.map((x) => (
                  <option key={x.id} value={x.id}>
                    {x.id === 'direct' ? t('直连', 'Direct') : x.name}
                  </option>
                ))}
              </select>
              <button
                disabled={activeProfileId === 'direct'}
                onClick={() =>
                  run(async () => {
                    show(undefined)
                    show(await rpc('profiles.testHandshake', { id: activeProfileId }))
                  })
                }
              >
                {t('测试连接', 'Test connection')}
              </button>
            </div>
            <div className="actions">
              <button
                onClick={() =>
                  run(async () => {
                    const result = await rpc('purity.check', { profileId: activeProfileId })
                    report(result)
                    onPurity(result)
                  })
                }
              >
                {t('顺手测一下 IP 纯净度', 'Optional · Check IP purity')}
              </button>
              <small>{t('匿名访问第三方，不消耗 Token', 'Anonymous third-party check · no tokens')}</small>
              {purity && (
                <>
                  <span>
                    {purity.exitIp ?? t('检测失败', 'Check failed')} {purity.countryCode}
                  </span>
                  <Grade t={t} report={purity} />
                  <small>{t('第三方预估，仅供参考。', 'Third-party estimate only.')}</small>
                </>
              )}
            </div>
            {test && (
              <p className={test.success ? 'good' : 'warn'}>
                {test.success ? t('连接成功', 'Handshake passed') : t('连接失败', 'Handshake failed')} ·{' '}
                {test.stage} · {test.latencyMs} ms {test.errorCode}
              </p>
            )}
            <button onClick={() => run(async () => list(await rpc('profiles.scanLocal')))}>
              <ScanLine />
              {t('扫描本机代理端口', 'Scan local proxy ports')}
            </button>
            {nodes?.length === 0 && <p>{t('未发现本机代理', 'No local proxy detected')}</p>}
            {nodes?.map((n) => (
              <div className="row" key={n.host + n.port + n.suggestedProtocol}>
                {n.clientHint} · {n.suggestedProtocol} · {n.host}:{n.port}
                <button
                  disabled={
                    n.alreadyImported ||
                    profiles.some(
                      (p) => p.host === n.host && p.port === n.port && p.protocol === n.suggestedProtocol,
                    )
                  }
                  onClick={() =>
                    run(async () => {
                      const id = crypto.randomUUID()
                      update(
                        await rpc('profiles.save', {
                          id,
                          name: n.clientHint + ' ' + n.port,
                          host: n.host,
                          port: n.port,
                          protocol: n.suggestedProtocol,
                          notes: '',
                        }),
                      )
                      await activate(id)
                    })
                  }
                >
                  {t('导入并启用', 'Import & activate')}
                </button>
              </div>
            ))}
          </>
        )}
        {step === 3 && (
          <>
            <ScopeNote legend t={t} />
            <p>
              {t(
                '启用后会访问第三方 IP 服务，防裸连还会直连对照，可能断开旧连接。',
                'Enabling guard contacts third-party IP services. Leak checks also connect directly. Existing tunnels may close.',
              )}
            </p>
            <button
              disabled={cagePolicy.enabled}
              onClick={() =>
                run(async () => {
                  update(await rpc('cage.updatePolicy', { ...cagePolicy, enabled: true }))
                  await reload()
                })
              }
            >
              <ShieldCheck />
              {cagePolicy.enabled
                ? t('结界守卫已开启', 'Guard enabled')
                : t('开启结界守卫（可选）', 'Enable guard (optional)')}
            </button>
          </>
        )}
        {error && (
          <p className="warn" role="alert">
            {error}
          </p>
        )}
        <div className="row line">
          <button disabled={!step} onClick={() => go(step - 1)}>
            {t('上一步', 'Back')}
          </button>
          <button className="primary" onClick={step === 3 ? done : next}>
            {step === 3 ? t('进入首页', 'Enter workspace') : t('下一步', 'Continue')}
            <ArrowRight />
          </button>
        </div>
      </fieldset>
    </dialog>
  )
}
