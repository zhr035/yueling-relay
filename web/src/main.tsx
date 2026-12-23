import { useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Activity,
  Stethoscope,
  ListTree,
  ArrowRight,
  Check,
  CircleDot,
  Copy,
  Download,
  FileSearch,
  FolderOpen,
  Globe2,
  Monitor,
  MoonStar,
  Pencil,
  Plus,
  Power,
  Radio,
  RefreshCw,
  ScanLine,
  ShieldCheck,
  Sparkles,
  Sun,
  Terminal,
  Trash2,
  X,
  PanelBottomClose,
  Cable,
} from 'lucide-react'
import {
  initial,
  preview,
  rpc,
  type Candidate,
  type Health,
  type Report,
  type Draft,
  type Handshake,
  type Installation,
  type Legacy,
  type Mode,
  type Prefs,
  type Profile,
  type Scan,
  type Snapshot,
  type Status,
} from './rpc'
import { MonitorPage } from './Connections'
import { Rules } from './Rules'
import { Doctor, Findings } from './Doctor'
import { Recovery } from './Recovery'
import { Sky } from './Sky'
import { Guard, LockBanner } from './Guard'
import { Summary, UsagePage } from './Usage'
import type { Cage, Usage } from './rpc'
import { Channels, ProtectionBadge, Totals, capacityError, globalLevel, reason } from './Channels'
import type { Channel, Scope, Vendor } from './rpc'
import { Onboarding } from './Onboarding'
import { Navigation, labels, launchModes } from './Navigation'
import { Purity, Grade, networkLabel } from './Purity'
import type { IpPurityReport, UpdateCheckResult } from './rpc'
import { Maintenance, UpdateCard, updateError, useDownload } from './Maintenance'
import './style.css'

const file = (path: string) => path.split(/[\\/]/).pop()
const endpoint = (p: Profile) => p.protocol.toUpperCase() + ' · ' + p.host + ':' + p.port
const blank = (): Profile => ({
  id: crypto.randomUUID(),
  name: '',
  protocol: 'Http',
  host: '127.0.0.1',
  port: 7897,
  notes: '',
  authType: 'None',
  dnsMode: 'Remote',
})
export function Console({ startConfig = initial }: { startConfig?: typeof initial }) {
  const [release, checked] = useState<UpdateCheckResult | null>(null)
  const [dismissed, dismiss] = useState('')
  const [jump, setJump] = useState(0)
  const latest = release?.hasUpdate && !release.error ? release.latestVersion : null
  function updates() {
    navigate(5)
    setJump((x) => x + 1)
  }
  useEffect(() => {
    if (jump) document.getElementById('updates')?.scrollIntoView({ block: 'start' })
  }, [jump])
  const [reports, setReports] = useState<IpPurityReport[]>([])
  function setPurity(report: IpPurityReport) {
    setReports((prev) =>
      [
        report,
        ...prev.filter((old) => old.profileId !== report.profileId || old.appKey !== report.appKey),
      ].slice(0, 32),
    )
  }
  const [checking, setChecking] = useState(false)
  const purityRequest = useRef(0)
  function resetPurity() {
    purityRequest.current++
    setChecking(false)
    setReports([])
  }
  async function checkPurity(target: {
    appKey?: string
    profileId?: string
    excludedVendors?: Exclude<Vendor, 'Custom'>[]
  }) {
    const id = ++purityRequest.current
    setChecking(true)
    fail('')
    try {
      const report = await rpc('purity.check', target)
      if (id === purityRequest.current) setPurity(report)
    } catch (e) {
      if (id === purityRequest.current) fail((e as Error).message)
    } finally {
      if (id === purityRequest.current) setChecking(false)
    }
  }

  const [awaitStartup, watchStartup] = useState(false)
  useEffect(() => {
    if (!awaitStartup || release) return
    let disposed = false,
      timer: number
    const deadline = Date.now() + 35000
    async function poll() {
      try {
        const { update } = await rpc('system.getBootstrap')
        if (disposed) return
        if (update) checked(update)
        else if (Date.now() < deadline) timer = window.setTimeout(poll, 2000)
      } catch (e) {
        if (!disposed) fail((e as Error).message)
      }
    }
    timer = window.setTimeout(poll, 1500)
    return () => {
      disposed = true
      clearTimeout(timer)
    }
  }, [awaitStartup, release])
  const [version, setVersion] = useState('')
  const [wizard, showWizard] = useState(false)
  const [channels, setChannels] = useState<Channel[]>([])
  const [launchWarning, warnLaunch] = useState('')
  const revision = useRef(0)
  async function loadChannels() {
    const n = ++revision.current
    try {
      const list = await rpc('channels.list')
      if (revision.current === n) setChannels(list)
    } catch (e) {
      if (revision.current === n) setChannels([])
      throw e
    }
  }
  async function reload() {
    await Promise.all([loadChannels(), rpc('cage.status').then(setCage), rpc('bridge.status').then(setStatus)])
  }
  const [cage, setCage] = useState<Cage>()
  const [usage, setUsage] = useState<Usage>()
  const pendingScan = useRef<Promise<void> | null>(null)
  const refreshUsage = async (force = false) => {
    if (pendingScan.current) {
      if (!force) return pendingScan.current
      await pendingScan.current
    }
    pendingScan.current = rpc('usage.scan')
      .then(setUsage)
      .catch((e) => {
        setUsage(undefined)
        throw e
      })
      .finally(() => {
        pendingScan.current = null
      })
    return pendingScan.current
  }
  const panic = () =>
    void rpc('cage.panicTrip')
      .then(setCage)
      .then(loadChannels)
      .catch((e) => fail(e.message))
  const controls = { cage, setCage, panic }
  const [health, track] = useState<Health>({})
  const [hotkeyConflict, flagConflict] = useState(false)
  const [hit, setHit] = useState('')
  const [report, diagnose] = useState<Report>()
  const [page, go] = useState(0)
  const transfer = useDownload(page === 5)
  const [config, update] = useState(startConfig)
  const [status, setStatus] = useState<Status>()
  const [scan, setScan] = useState<Scan>()
  const [env, setEnv] = useState<Snapshot>()
  const [legacy, setLegacy] = useState<Legacy[]>()
  const [local, setLocal] = useState<Candidate[]>()
  const [tests, setTests] = useState<Record<string, Handshake>>({})
  const [draft, edit] = useState<Draft>()
  const [busy, setBusy] = useState(false)
  const [error, fail] = useState('')
  const [notice, say] = useState('')
  const [mode, setMode] = useState<Mode>('BridgeProxy')
  const [directory, setDirectory] = useState('')
  const baseline = useRef<Snapshot | undefined>(undefined)
  const generation = useRef(0)
  const { uiPreferences: ui, profiles, activeProfileId } = config.settings
  const en = ui.language === 'en-US',
    guardian = ui.personaMode === 'Guardian'
  const t = (zh: string, eng: string) => (en ? eng : zh)
  const online = !!status?.address
  const direct = activeProfileId === 'direct'
  const name = (p: Profile) => (p.id === 'direct' ? t('直连', 'Direct') : p.name)
  const active = name(profiles.find((p) => p.id === activeProfileId)!)
  const unknown = error ? t('检测失败', 'Check failed') : t('未检测', 'Not checked')
  const split = config.settings.rules.some((r) => r.enabled)
  const panel = { config, t, run, update, say, channels, reload, status, cage }
  const start = (
    id: string,
    vendor: Scope = 'All',
    appKey?: string,
    excludedVendors?: Exclude<Vendor, 'Custom'>[],
  ) =>
    void run(async () => {
      diagnose(undefined)
      diagnose(
        await rpc('diagnostics.run', {
          id,
          vendor,
          appKey,
          ...(excludedVendors && excludedVendors.length > 0 ? { excludedVendors } : {}),
        }),
      )
    })
  const healthLabels: Record<string, string> = {
    Healthy: t('健康', 'Healthy'),
    Degraded: t('不稳定', 'Degraded'),
    Unavailable: t('不可用', 'Unavailable'),
    Recovering: t('待恢复', 'Recovering'),
    AuthError: t('认证异常', 'Auth error'),
  }
  const phase = split
    ? t('按规则选择出口，未命中使用当前节点。', 'Rules apply first. Unmatched traffic uses the active profile.')
    : t(
        '代理故障时连接会失败，不会自动转为直连。',
        'Upstream failures stop the connection. No direct fallback.',
      )
  const binding =
    status &&
    {
      Unbound: t('未启动', 'Stopped'),
      Listening: t('待命就绪', 'Ready'),
      Bound: t('正在转发', 'Forwarding') + ' · ' + status.activeTunnels + t(' 条连接', ' tunnels'),
      Degraded: t('代理异常', 'Proxy error'),
      Failed: t('启动失败', 'Start failed'),
    }[status.bindingState]
  useEffect(() => setMode('BridgeProxy'), [activeProfileId, split, config.settings.cagePolicy.enabled])
  const errors: Record<string, string> = {
    YL3020: t(
      '连接已被拦下，请到结界守卫查看原因并重新验证。',
      'Connections paused. Open Cage Guard to review and recheck.',
    ),
    YL3021: t(
      '出口未通过验证。请检查节点、IP 和允许的地区。',
      'Exit verification failed. Check the guard policy and route.',
    ),
    YL3022: capacityError(t),
    YL3023: reason(t, 'ProbeUnavailable'),
    YL3024: t(
      '本地认证模式不匹配，未启动。请使用独立通道、桥接模式、Gemini CLI 0.72.0 和 Node 24.19.0。切换认证模式前请重启月玲。',
      'Local authentication mismatch. Launch blocked. Use an isolated bridge, Gemini CLI 0.72.0 and Node 24.19.0. Restart Relay before changing authentication mode.',
    ),
    YL1001: t(
      '请检查输入与规则引用。更改代理地址或协议后，请重新输入或清除凭据。',
      'Check fields and rule references. Re-enter or clear credentials after changing the endpoint.',
    ),
    YL3002: t('不支持该协议', 'Unsupported protocol'),
    YL3010: t('HTTP 407 认证失败', 'HTTP 407 authentication failed'),
    YL3011: t('SOCKS5 认证失败', 'SOCKS5 authentication failed'),
    YL3012: t('连不上代理，请核对协议和端口。', 'Cannot connect. Check the proxy protocol and port.'),
    YL3013: t('缺少凭据', 'Missing credentials'),
    YL3014: t('TLS 证书验证失败', 'TLS certificate rejected'),
    YL3016: t('分流规则已拒绝连接', 'Connection rejected by rule'),
    YL4002: t(
      '全局快捷键冲突，请释放占用后重试。',
      'Global shortcut unavailable. Free the shortcut and retry.',
    ),
    YL3015: t('已阻止代理回环', 'Proxy loop blocked'),
    YL3003: t('找不到启动入口，请到应用独立通道重新扫描。', 'Rescan in App channels to find a launch target.'),
    YL3004: t('操作超时，请检查网络后重试。', 'Timed out. Check your network and try again.'),
    YL4104: updateError('YL4104', t),
    YL4101: t('无法读取或解析', 'Unable to read or parse'),
    YL4102: t('备份或路径未通过安全检查，请核对文件来源。', 'Unsafe backup or path. Check the file source.'),
    YL4103: t('忽略无效路径', 'Invalid path skipped'),
  }
  async function run(action: () => Promise<void>) {
    warnLaunch('')
    setBusy(true)
    fail('')
    say('')
    try {
      await action()
    } catch (e) {
      fail((e as Error).message)
    } finally {
      setBusy(false)
    }
  }
  async function discover() {
    setScan(undefined)
    setScan(await rpc('discovery.scan'))
    await loadChannels()
  }
  async function inspect() {
    setEnv(undefined)
    setLegacy(undefined)
    const data = await rpc('env.inspect')
    baseline.current ??= data
    setEnv(data)
    setLegacy(await rpc('legacy.preview'))
  }
  useEffect(() => {
    void run(async () => {
      const init = await rpc('system.getBootstrap')
      checked(init.update)
      watchStartup(!init.update && init.config.settings.updatePreferences.autoCheckOnStartup)
      update(init.config)
      setVersion(init.version)
      if (preview && init.config.settings.profiles.length > 1)
        void checkPurity({ profileId: init.config.settings.activeProfileId })
      showWizard(
        !init.config.settings.uiPreferences.onboardingCompleted && init.config.settings.profiles.length === 1,
      )
      if (init.hotkeyConflict) {
        flagConflict(true)
        fail('YL4002')
      }
      setStatus(init.bridge)
      setCage(await rpc('cage.status'))
      void refreshUsage().catch((e) => fail(e.message))
      await discover()
    })
  }, [])
  useEffect(() => {
    let disposed = false,
      pending = false
    const timer = setInterval(async () => {
      if (pending || busy) return
      pending = true
      const tick = generation.current
      try {
        const guard = await rpc('cage.status')
        if (!disposed) setCage(guard)
        const s = await rpc('bridge.status')
        if (!disposed && [0, 1, 2, 3, 7, 8].includes(page)) await loadChannels()
        if (page === 1) {
          const h = await rpc('failover.health')
          if (!disposed) track(h)
        }
        if (page === 0) {
          const c = await rpc('bridge.connections')
          const last = [...c.active, ...c.recent].filter((x) => x.ruleName).sort((a, b) => b.id - a.id)[0]
          if (!disposed)
            setHit(last ? [last.ruleName, last.groupName, last.profileName].filter(Boolean).join(' → ') : '')
        }
        if (!disposed && tick === generation.current) {
          if (status?.generation !== s.generation) {
            const config = await rpc('settings.get')
            if (disposed || tick !== generation.current) return
            update(config)
          }
          setStatus(s)
        }
      } catch (e) {
        if (!disposed) {
          setStatus(undefined)
          setCage(undefined)
          fail((e as Error).message)
        }
      } finally {
        pending = false
      }
    }, 1500)
    return () => {
      disposed = true
      clearInterval(timer)
    }
  }, [status?.generation, page, busy])
  useEffect(() => {
    if (page !== 9 && page !== 0) return
    const timer = setInterval(() => {
      void refreshUsage().catch((e) => fail(e.message))
    }, 60000)
    return () => clearInterval(timer)
  }, [page])
  useEffect(() => {
    document.documentElement.lang = ui.language
    const system = matchMedia('(prefers-color-scheme: light)')
    const apply = () => {
      document.documentElement.dataset.theme =
        ui.theme === 'System' ? (system.matches ? 'Light' : 'Dark') : ui.theme
    }
    apply()
    system.addEventListener('change', apply)
    return () => system.removeEventListener('change', apply)
  }, [ui])
  useEffect(() => {
    if (notice) {
      const id = setTimeout(() => say(''), 6500)
      return () => clearTimeout(id)
    }
  }, [notice])
  function prefs(patch: Partial<Prefs>) {
    void run(async () => update(await rpc('settings.update', { ...ui, ...patch })))
  }
  function navigate(i: number) {
    warnLaunch('')
    go(i)
    fail('')
    say('')
    edit(undefined)
    document.querySelector('main')?.scrollTo(0, 0)
    if (i === 9) void refreshUsage().catch((e) => fail(e.message))
    if (i === 1)
      void rpc('failover.health')
        .then(track)
        .catch((e) => fail(e.message))
    if (i === 4) void run(inspect)
    if (i === 3) void run(discover)
  }
  function activate(id: string, switchMode: 'Graceful' | 'ReconnectOld') {
    void run(async () => {
      const result = await rpc('profiles.activate', { id, switchMode })
      ++generation.current
      update(result.config)
      setStatus(result.bridge)
      await reload()
      say(
        result.bridge.activeProfileName +
          ' · ' +
          t(
            '当前第 ' + result.switchResult.generation + ' 批路由',
            'Route batch ' + result.switchResult.generation,
          ) +
          ' · ' +
          t(
            result.switchResult.remainingOldConnections + ' 条旧连接还在用上一个节点',
            result.switchResult.remainingOldConnections + ' connections still use the previous node',
          ),
      )
    })
  }
  function reconnect(appKey?: string) {
    void run(async () => {
      const result = await rpc('channels.reconnectOld', { appKey })
      setStatus(result.bridge)
      say(t('已断开旧连接 ', 'Old tunnels closed ') + result.closed)
    })
  }
  function save({ hasCredential, usernameHint, ...p }: Draft) {
    void run(async () => {
      update(await rpc('profiles.save', p))
      resetPurity()
      setStatus(await rpc('bridge.status'))
      edit(undefined)
      setTests({})
      say(t('已保存节点', 'Profile saved'))
    })
  }
  function launch(cli: boolean, app?: Installation, localProxyAuth = false) {
    void run(async () => {
      const target = app?.appUserModelId ?? app?.executable
      const result = cli
        ? await rpc('launch.startCli', { mode, workingDirectory: directory, target, localProxyAuth })
        : await rpc('launch.start', { mode, target })
      if (result.alreadyRunning || result.externalInstanceDetected || result.singleInstanceReused) {
        warnLaunch(
          (result.externalInstanceDetected
            ? reason(t, 'ExternalInstanceRunning')
            : result.singleInstanceReused
              ? reason(t, 'SingleInstanceReused')
              : t('目标已运行。', 'Already running.')) +
            ' · ' +
            t(
              '旧窗口可能复用原环境。请保存工作，手动关闭旧窗口再从这里启动。',
              'An existing window may reuse its environment. Save work, close it manually and relaunch here.',
            ),
        )
      } else
        say(
          t('已启动', 'Process started') +
            (result.pid ? ' · PID ' + result.pid : '') +
            (result.explicitProxyArgInjected
              ? ' · ' + t('已附加当前端口 --proxy-server 参数', 'Passed live --proxy-server port')
              : '') +
            ' · ' +
            reason(t, result.protectionReason),
        )
      await reload()
    })
  }
  const toggle = () =>
    run(async () => {
      ++generation.current
      const stopping = online
      setStatus(await rpc('bridge.toggle', { enabled: !online }))
      await reload()
      if (stopping)
        say(
          t(
            '共享桥已停止（独立通道不受影响）；依赖共享桥的旧进程需在重启后从月玲重新启动。',
            'Shared bridge stopped (isolated channels stay active). Relaunch clients that used the shared bridge after starting it again.',
          ),
        )
      ++generation.current
    })
  const nav = labels(t)
  const themes = { Dark: t('深色月夜', 'Dark'), Light: t('浅色月银', 'Light'), System: t('跟随系统', 'System') }
  const personas = { Guardian: t('月玲守护语', 'Guardian'), Professional: t('专业模式', 'Professional') }
  const modes = launchModes(t)
  const selector = (
    <>
      <select
        aria-label={t('启动模式', 'Launch mode')}
        value={mode}
        onChange={(e) => setMode(e.target.value as Mode)}
      >
        {Object.entries(modes).map(([v, label]) => (
          <option value={v} key={v} disabled={config.settings.cagePolicy.enabled && v !== 'BridgeProxy'}>
            {label[0]}
          </option>
        ))}
      </select>
      <p>
        {modes[mode][1]}
        {mode === 'BridgeProxy' && direct && !split && (
          <strong className="warn">
            {' '}
            · {t('当前选择了直连，未使用代理。', 'Direct selected. No proxy in use.')}
          </strong>
        )}
        {mode === 'BridgeDirect' &&
          t('。共享通道的新连接也会直连。', ' New connections on the shared channel also go direct.')}
        {mode.startsWith('Bridge') &&
          channels.some((c) => c.isolated) &&
          t(' · 专用通道按各自节点启动。', ' · Dedicated channels use their own nodes.')}
      </p>
    </>
  )
  const state = status
    ? online
      ? t('本地代理运行中', 'Bridge online')
      : t('本地代理已停止', 'Bridge stopped')
    : unknown
  const refresh = (action: () => Promise<void>) => (
    <button onClick={() => run(action)}>
      <RefreshCw />
      {t('刷新', 'Refresh')}
    </button>
  )
  const check = t('只读检查', 'Read-only')
  const badge = (
    <span className="good tag">
      <ShieldCheck />
      {t('不改系统代理', 'Environment isolated')}
    </span>
  )
  const recent = reports.find((r) => r.profileId === activeProfileId && !r.appKey)
  const scanLocal = () => {
    if (page !== 1) navigate(1)
    void run(async () => {
      setLocal(await rpc('profiles.scanLocal'))
      requestAnimationFrame(() => document.getElementById('localScan')?.scrollIntoView())
    })
  }
  const launchable = scan?.installations.filter(
    (i) => i.isCli || i.capabilities.supportsAliasLaunch || i.capabilities.supportsExeLaunch,
  )
  const overview = (
    <>
      <section className="hero">
        <Sky />
        <div className="heroText">
          <h1>
            {guardian ? t('你好，我是月玲', 'Hello, I’m YueLing') : nav[0]}
            <span> ✦</span>
          </h1>
          <p>
            {guardian
              ? t(
                  '选好出口，点一下就能启动。我不会改系统代理。',
                  'Pick a route and launch. I’ll leave system settings alone.',
                )
              : t(
                  '选择出口后启动工具，系统代理保持不变。',
                  'Choose a route and launch. System proxy settings stay unchanged.',
                )}
          </p>
        </div>
      </section>
      <section className="card routeCard">
        <div className="stack compact">
          <h2>
            <span className="step">1</span>
            {t('选择代理出口', 'Choose a route')}
            <button className="link" onClick={() => navigate(1)}>
              {t('管理节点', 'Manage')}
              <ArrowRight />
            </button>
          </h2>
          <div className="actions nodeList">
            {profiles.map((p) => (
              <button
                key={p.id}
                aria-pressed={p.id === activeProfileId}
                onClick={() => {
                  if (p.id !== activeProfileId) activate(p.id, 'Graceful')
                }}
              >
                {p.id === activeProfileId && <Check />}
                {name(p)}
              </button>
            ))}
            {profiles.length === 1 && (
              <button className="primary" onClick={scanLocal}>
                <ScanLine />
                {t('一键扫描本机 Clash / v2rayN', 'Find local Clash / v2rayN')}
              </button>
            )}
          </div>
          {config.settings.cagePolicy.enabled && (
            <small>
              {t(
                '结界开启时，切换会断开旧连接并重新验证。',
                'Guard is on. Switching disconnects old sessions and rechecks the exit.',
              )}
            </small>
          )}
        </div>
        <div className="stack compact exit">
          <div className="row">
            <strong className={status?.lastErrorCode === 'YL3022' ? 'warn' : online ? 'good' : ''}>
              {binding ?? unknown} {status?.lastErrorCode}
            </strong>
            <button
              disabled={checking}
              className="link"
              onClick={() => {
                navigate(1)
                void checkPurity({ profileId: activeProfileId })
              }}
            >
              {checking ? t('检测中…', 'Checking…') : t('测 IP 纯净度', 'Check IP purity')}
              <ArrowRight />
            </button>
          </div>
          {status?.lastErrorCode === 'YL3022' && <small role="status">{errors.YL3022}</small>}
          <div className="actions">
            {recent ? (
              <>
                <span>
                  {recent.exitIp ?? unknown} · {recent.countryCode ?? unknown}{' '}
                  {recent.region ?? recent.city}
                </span>
                <Grade report={recent} t={t} />
                <small>
                  {networkLabel(recent, t)} · {recent.asn ?? unknown} · {recent.organization ?? unknown}
                </small>
                <small>
                  {recent.providerSource && recent.providerSource !== 'Unknown' ? recent.providerSource : unknown} · {new Date(recent.checkedAtUtc).toLocaleString()} ·{' '}
                  {t('仅供参考', 'Estimate only')}
                </small>
              </>
            ) : cage?.lastCheck && cage.state === 'Clear' ? (
              <small>
                {t('最近核验的出口', 'Last verified exit')} · {cage.lastCheck.exitIp} · {cage.lastCheck.countryCode} ·{' '}
                {t('纯净度未检测', 'Purity not checked')}
              </small>
            ) : (
              <small>{t('出口 IP · 尚未检测纯净度', 'Exit IP · Purity not checked yet')}</small>
            )}
          </div>
        </div>
      </section>
      <section className="card stack compact">
        <div className="row">
          <h2>
            <span className="step">2</span>
            {t('点一下启动 AI 工具', 'Launch an AI tool')}
          </h2>
          <button className="link" onClick={() => navigate(3)}>
            {t('单独指定节点', 'Choose per-app routes')}
            <ArrowRight />
          </button>
        </div>
        <div className="actions launchMode">{selector}</div>
        <div className="launchGrid">
          {launchable?.map((i) => {
            const c = channels.find((x) => x.appKey.toLowerCase() === i.appKey.toLowerCase())
            return (
              <button
                className="quick"
                title={i.displayName ?? file(i.executable)}
                key={i.appKey}
                disabled={cage?.state === 'Tripped' || c?.cageState === 'Tripped'}
                onClick={() => launch(i.isCli, i)}
              >
                {i.isCli ? <Terminal /> : <Monitor />}
                <span>
                  {i.vendor === 'Custom'
                    ? (i.displayName ?? file(i.executable))
                    : i.vendor + (i.isCli ? ' CLI' : '')}
                  <small>{c?.isolated ? c.effectiveProfileName : c ? active : unknown}</small>
                </span>
              </button>
            )
          })}
          {!launchable?.length && <button onClick={() => navigate(3)}>{t('发现应用', 'Find apps')}</button>}
        </div>
      </section>
      <div className="snapshot">
        <h2>
          <span className="step">3</span>
          {t('安全与剩余额度', 'Protection & quota')}
        </h2>
        <Summary data={usage} t={t} open={() => navigate(9)} />
        <Totals channels={channels} t={t} open={() => navigate(8)} />
      </div>
      <details className="advancedHome">
        <summary>
          {t('连接详情与更多工具', 'Connection details & tools')} · {active} ·{' '}
          <ProtectionBadge t={t} level={globalLevel(cage, status)} />
        </summary>
        <div className="stack compact">
          <div className="row">
            <h2>{t('本地代理桥', 'Local bridge')}</h2>
            <button className={online ? 'on power' : 'power'} disabled={!status} onClick={toggle}>
              <Power />
              {online ? t('停止', 'Stop') : t('启动', 'Start')}
            </button>
          </div>
          <div className="readout">
            <small>{t('监听地址', 'Listening address')}</small>
            <div className="row">
              <strong>{status?.address ?? (status ? t('尚未监听', 'Not listening') : unknown)}</strong>
              {online ? (
                <button
                  aria-label={t('复制', 'Copy')}
                  onClick={() =>
                    run(async () => {
                      await navigator.clipboard.writeText(status!.address!)
                      say(t('已复制', 'Copied'))
                    })
                  }
                >
                  <Copy />
                </button>
              ) : (
                <Activity />
              )}
            </div>
          </div>
          <div className="metrics">
            <div>
              <small>{t('活跃连接', 'Active tunnels')}</small>
              <b>{status?.activeTunnels ?? '—'}</b>
            </div>
            <div>
              <small>{t('累计 TCP 接入', 'TCP accepts')}</small>
              <b>{status?.totalConnections ?? '—'}</b>
            </div>
            <div>
              <small>{t('已建隧道 · 当前代次 / 累计', 'Established tunnels · current route / total')}</small>
              <b>{status?.currentGenerationEstablishedTunnels ?? '—'} / {status?.establishedTunnels ?? '—'}</b>
            </div>
          </div>
          <details>
            <summary>{t('CLI 工作目录', 'CLI working directory')}</summary>
            <input
              value={directory}
              placeholder={t('默认使用用户目录', 'Defaults to home directory')}
              onChange={(e) => setDirectory(e.target.value)}
            />
          </details>
          <section className="strip row">
            <div className="grow">
              <h3>
                {t('已启用规则', 'Enabled rules')} · {status?.enabledRules ?? '—'}
              </h3>
              <p>
                {t('最近命中', 'Latest match')} · {hit || '—'}
              </p>
            </div>
            <button onClick={() => navigate(6)}>
              <ListTree />
              {nav[6]}
            </button>
            <button
              className="primary"
              onClick={() => {
                navigate(7)
                start(activeProfileId)
              }}
            >
              <Stethoscope />
              {t('一键体检', 'Run checks')}
            </button>
          </section>
          {!!status?.oldGenerationTunnels && (
            <section className="strip row warn">
              {status.oldGenerationTunnels} {t('条连接仍使用旧出口', 'tunnels still use the previous route')}
              <button onClick={() => reconnect('global')}>
                <RefreshCw />
                {t('一键重连旧连接', 'Reconnect old tunnels')}
              </button>
            </section>
          )}

          <div className="actions">
            {badge}
            <button className="link" onClick={() => navigate(4)}>
              {t('查看环境', 'Inspect environment')}
              <ArrowRight />
            </button>
          </div>
        </div>
      </details>
    </>
  )
  const nodes = (
    <>
      <div className="row">
        <h1>{nav[1]}</h1>
        <div className="actions">
          <button onClick={() => document.getElementById('profiles')?.scrollIntoView()}>
            {t('已保存节点', 'Saved nodes')}
          </button>
          <button onClick={scanLocal}>
            <ScanLine />
            {t('扫描本机代理', 'Scan local proxies')}
          </button>
          <button className="primary" onClick={() => edit(blank())}>
            <Plus />
            {t('新增节点', 'New profile')}
          </button>
        </div>
      </div>
      {draft && (
        <form
          className="card stack editor"
          autoComplete="off"
          onSubmit={(e) => {
            e.preventDefault()
            save(draft)
          }}
        >
          <h2>
            <span className="tile">
              <ShieldCheck />
            </span>
            {t('节点与认证', 'Profile and authentication')}
          </h2>
          <div className="fields">
            {(['name', 'host', 'port', 'notes'] as const).map((k, i) => (
              <label key={k}>
                {[t('名称', 'Name'), t('主机', 'Host'), t('端口', 'Port'), t('备注', 'Notes')][i]}
                <input
                  type={k === 'port' ? 'number' : 'text'}
                  min={1}
                  max={65535}
                  maxLength={k === 'notes' ? 512 : k === 'name' ? 96 : 253}
                  pattern={k === 'port' ? undefined : '[^@]*'}
                  required={k !== 'notes'}
                  value={draft[k]}
                  onChange={(e) =>
                    edit({ ...draft, [k]: k === 'port' ? Number(e.target.value) : e.target.value })
                  }
                />
              </label>
            ))}
            <label>
              {t('协议', 'Protocol')}
              <select
                value={draft.protocol}
                onChange={(e) =>
                  edit({
                    ...draft,
                    protocol: e.target.value as Profile['protocol'],
                    authType: 'None',
                    username: '',
                    password: '',
                  })
                }
              >
                {['Http', 'Https', 'Socks5'].map((v) => (
                  <option key={v} value={v}>
                    {v.toUpperCase()}
                  </option>
                ))}
              </select>
            </label>
            <label>
              {t('认证方式', 'Authentication')}
              <select
                value={draft.authType ?? 'None'}
                onChange={(e) =>
                  edit({
                    ...draft,
                    authType: e.target.value as Draft['authType'],
                    username: '',
                    password: '',
                    clearCredential: false,
                  })
                }
              >
                <option value="None">{t('无认证', 'No authentication')}</option>
                {draft.protocol === 'Socks5' ? (
                  <option value="UsernamePassword">{t('用户名密码', 'Username and password')}</option>
                ) : (
                  <option value="Basic">Basic</option>
                )}
              </select>
            </label>
            {draft.protocol === 'Socks5' && (
              <label>
                DNS
                <select
                  value={draft.dnsMode}
                  onChange={(e) => edit({ ...draft, dnsMode: e.target.value as Draft['dnsMode'] })}
                >
                  <option value="Remote">{t('由代理解析域名', 'Remote DNS')}</option>
                  <option value="Local">{t('由本机解析域名', 'Local DNS')}</option>
                </select>
              </label>
            )}
            {draft.authType && draft.authType !== 'None' && (
              <>
                <label>
                  {t('用户名', 'Username')}
                  <input
                    autoComplete="off"
                    disabled={draft.clearCredential}
                    value={draft.username ?? ''}
                    onChange={(e) => edit({ ...draft, username: e.target.value })}
                  />
                </label>
                <label>
                  {t('密码', 'Password')}
                  <input
                    type="password"
                    autoComplete="new-password"
                    disabled={draft.clearCredential}
                    value={draft.password ?? ''}
                    onChange={(e) => edit({ ...draft, password: e.target.value })}
                  />
                </label>
              </>
            )}
          </div>
          {draft.hasCredential && (
            <label className="actions">
              <input
                type="checkbox"
                checked={draft.clearCredential || draft.authType === 'None'}
                disabled={draft.authType === 'None'}
                onChange={(e) =>
                  edit({ ...draft, clearCredential: e.target.checked, username: '', password: '' })
                }
              />
              {t(
                '清除已保存的凭据（同一端点留空可保留）',
                'Clear credentials (leave both fields blank to keep for the same endpoint)',
              )}
            </label>
          )}
          {draft.authType && draft.authType !== 'None' && (
            <>
              <p>
                {t(
                  '凭据由 Windows DPAPI 为当前用户加密保存。',
                  'Windows DPAPI encrypts credentials for your account.',
                )}
              </p>
              {draft.protocol !== 'Https' && (
                <p className="warn readout">
                  {t(
                    '此协议不加密发往代理的凭据，请仅在可信网络使用。',
                    'Credentials travel unencrypted to this proxy. Use trusted networks only.',
                  )}
                </p>
              )}
            </>
          )}
          <div className="actions">
            <button type="button" onClick={() => edit(undefined)}>
              {t('取消', 'Cancel')}
            </button>
            <button className="primary">{t('保存', 'Save')}</button>
          </div>
        </form>
      )}
      {!draft && <Purity {...panel} reports={reports} check={checkPurity} checking={checking} />}
      <h2 id="profiles">{t('已保存节点', 'Saved nodes')}</h2>
      {profiles.map((p) => (
        <section key={p.id} className={'card row ' + (p.id === activeProfileId ? 'selected' : '')}>
          <div className="stack compact">
            <h2>
              <CircleDot />
              {name(p)}{' '}
              {p.id !== 'direct' && (
                <small className={'tag ' + (health[p.id]?.state === 'Healthy' ? 'good' : 'warn')}>
                  {health[p.id]?.observed ? healthLabels[health[p.id].state] : unknown} {health[p.id]?.error}
                </small>
              )}
              {p.id === activeProfileId && (
                <small className="tag">
                  <Check />
                  {t('使用中', 'Active')}
                </small>
              )}
            </h2>
            <p>
              {p.id === 'direct'
                ? t('内置 · 只读 · 不经过上游', 'Built-in · Read-only · No upstream')
                : endpoint(p)}{' '}
              {p.notes}
            </p>
            <div className="actions">
              {p.protocol === 'Socks5' && <small className="tag">{p.dnsMode} DNS</small>}
              {p.authType && p.authType !== 'None' && (
                <small className={'tag ' + (p.hasCredential ? 'good' : 'warn')}>
                  {p.authType === 'Basic' ? 'Basic' : 'RFC 1929'} ·{' '}
                  {p.hasCredential ? t('已加密保存', 'Encrypted') : errors.YL3013}
                </small>
              )}
              {tests[p.id] && (
                <small className={tests[p.id].success ? 'good' : 'warn'}>
                  {tests[p.id].stage} · {tests[p.id].latencyMs} ms {tests[p.id].errorCode}{' '}
                  {errors[tests[p.id].errorCode ?? '']}
                </small>
              )}
            </div>
          </div>
          <div className="actions">
            {p.id !== activeProfileId && (
              <>
                <button onClick={() => activate(p.id, 'Graceful')}>
                  {t('温和切换（不断对话）', 'Switch gently (keep chats)')}
                </button>
                <button onClick={() => activate(p.id, 'ReconnectOld')}>
                  {t('立即生效（重连旧连接）', 'Switch now (reconnect)')}
                </button>
              </>
            )}
            {p.id !== 'direct' && (
              <>
                <button
                  onClick={() =>
                    run(async () => {
                      const result = await rpc('profiles.testHandshake', { id: p.id })
                      setTests({ ...tests, [p.id]: result })
                    })
                  }
                >
                  <Activity />
                  {t('测试连接', 'Test connection')}
                </button>
                <button
                  title={t('编辑', 'Edit')}
                  onClick={() => {
                    edit(p)
                    document.querySelector('main')?.scrollTo(0, 0)
                  }}
                >
                  <Pencil />
                </button>
                <button
                  title={t('删除', 'Delete')}
                  onClick={() =>
                    run(async () => {
                      update(await rpc('profiles.delete', { id: p.id }))
                      resetPurity()
                      edit(undefined)
                    })
                  }
                >
                  <Trash2 />
                </button>
              </>
            )}
          </div>
        </section>
      ))}
      <section id="localScan" className="card stack">
        <div className="row">
          <h2>
            <span className="tile">
              <ScanLine />
            </span>
            {t('自动扫描本机代理', 'Local proxy scan')}
          </h2>
          <button
            className="primary"
            onClick={() => run(async () => setLocal(await rpc('profiles.scanLocal')))}
          >
            <Radio />
            {local ? t('重新扫描', 'Scan again') : t('开始扫描', 'Scan now')}
          </button>
        </div>
        <p>
          {t(
            '只检查本机端口。工具名和协议为推测，请核对后导入。',
            'Loopback TCP only. Protocols and clients are estimates.',
          )}
        </p>
        {local?.map((c) => {
          const imported = profiles.some((p) => p.port === c.port && [c.host, 'localhost'].includes(p.host))
          return (
            <div className="line row" key={c.host + c.port}>
              <div>
                <h3>{c.clientHint}</h3>
                <p>
                  {c.suggestedProtocol.toUpperCase()} · {c.host}:{c.port}
                </p>
              </div>
              <span className="good">{c.latencyMs} ms</span>
              <button
                disabled={imported}
                onClick={() =>
                  save({
                    ...blank(),
                    name: c.clientHint,
                    protocol: c.suggestedProtocol,
                    host: c.host,
                    port: c.port,
                  })
                }
              >
                <Download />
                {imported ? t('已导入', 'Imported') : t('导入', 'Import')}
              </button>
            </div>
          )
        })}
        {!local ? (
          <p>Clash Verge / Mihomo · Clash · v2rayN · Sing-box · NekoBox</p>
        ) : (
          !local.length && <p>{t('未发现可用端口', 'No open ports found')}</p>
        )}
      </section>
      <p className="hint">
        <Cable />
        {phase}
      </p>
    </>
  )
  const apps = (
    <>
      <div className="row">
        <h1>{nav[3]}</h1>
        <div className="actions">
          {refresh(discover)}
          <button
            className="primary"
            onClick={() =>
              run(async () => {
                const { path } = await rpc('discovery.pickExecutable')
                if (path) {
                  update(await rpc('discovery.addCustom', { path }))
                  await discover()
                }
              })
            }
          >
            <Plus />
            {t('添加自定义应用', 'Add custom app')}
          </button>
        </div>
      </div>
      <section className="card compact stack">
        {selector}
        <p>
          {guardian
            ? t('我只检查从这里启动的代理连接。', 'I check managed bridge exits only.')
            : t('只检查由月玲管理的代理连接。', 'Checks cover managed bridges only.')}{' '}
          {t(
            '检查会访问第三方 IP 服务，防裸连还会直连一次做对比。',
            'Checks contact third-party IP services. Leak checks also connect directly.',
          )}
        </p>
      </section>
      {!scan ? (
        <p>{unknown}</p>
      ) : (
        !scan.installations.length && <p>{t('未发现安装项', 'No installations found')}</p>
      )}
      <Channels {...panel} scan={scan} launch={launch} discover={discover} />
    </>
  )
  const present = (v?: boolean) => (v === undefined ? unknown : v ? t('已设置', 'Set') : t('未设置', 'Unset'))
  const environment = (
    <>
      <div className="row">
        <h1>{nav[4]}</h1>
        {refresh(async () => {
          await inspect()
          await discover()
        })}
      </div>
      <section className="card stack compact">
        <div className="row">
          <h2>
            <ShieldCheck />
            {t('代理环境变量对比', 'Proxy settings comparison')}
          </h2>
          <span className="tag good">{check}</span>
        </div>
        <table>
          <thead>
            <tr>
              <th>{t('变量', 'Variable')}</th>
              <th>{t('当前进程', 'Process')}</th>
              <th>{t('当前用户', 'User')} (HKCU)</th>
              <th>{t('与首次检查对比', 'Baseline hash')}</th>
            </tr>
          </thead>
          <tbody>
            {env?.process.map((k, i) => {
              const same =
                baseline.current?.process[i].hash === k.hash &&
                baseline.current?.user[i].hash === env.user[i].hash
              return (
                <tr key={k.key}>
                  <td>{k.key}</td>
                  <td>{present(k.present)}</td>
                  <td>{present(env.user[i].present)}</td>
                  <td className={same ? 'good' : 'warn'}>
                    {same ? t('一致', 'Unchanged') : t('已变化', 'Changed')}
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
        <p>
          ~/.codex/config.toml　·　
          {!scan ? unknown : scan.cliConfigExists ? t('存在', 'Found') : t('不存在', 'Absent')}　·　
          {t('仅检查存在性', 'Existence only')}
        </p>
      </section>
      <Findings env={env} t={t} />
      <Recovery {...panel} inspect={inspect} />
      <section className="card compact stack">
        <div className="row">
          <h2>
            <FileSearch />
            {t('旧版配置', 'Legacy settings')}
          </h2>
          <small className="tag">{check}</small>
        </div>
        {!legacy && <p>{unknown}</p>}
        {legacy?.map((v) => (
          <div className="line row" key={v.source}>
            <div className="grow">
              <h3 className="actions">
                {v.source.split('\\').at(-2)}　
                <small className={'tag ' + (v.exists ? 'good' : '')}>
                  {v.exists ? t('已发现', 'Found') : t('未发现', 'Not found')}
                </small>
              </h3>
              <p>{v.source}</p>
              {v.profile && <p>{endpoint(v.profile)}</p>}
              {v.codexExePath && <p>{v.codexExePath}</p>}
              {v.conflict && (
                <p className="warn">
                  {t(
                    'ProxyUrl 与 ProxyHost/ProxyPort 冲突，将按 ProxyUrl 导入。',
                    'ProxyUrl conflicts with ProxyHost/ProxyPort. Import uses ProxyUrl.',
                  )}
                </p>
              )}
              {v.warning && (
                <p className="warn">
                  {v.warning} ·{' '}
                  {v.warning === 'YL4102' ? t('已剔除凭据', 'Credentials removed') : errors[v.warning]}
                </p>
              )}
            </div>
            {(v.profile || v.codexExePath) && (
              <button
                onClick={() =>
                  run(async () => {
                    update(await rpc('legacy.import', { source: v.source }))
                    say(t('已导入，原文件未改动。', 'Imported. Source unchanged.'))
                  })
                }
              >
                <Download />
                {t('确认导入', 'Confirm import')}
              </button>
            )}
          </div>
        ))}
      </section>
    </>
  )
  function choice<K extends keyof Pick<Prefs, 'theme' | 'language' | 'personaMode'>>(
    key: K,
    label: string,
    options: Record<string, string>,
  ) {
    return (
      <label className="row line">
        {label}
        <select value={ui[key]} onChange={(e) => prefs({ [key]: e.target.value })}>
          {Object.entries(options).map(([v, n]) => (
            <option value={v} key={v}>
              {n}
            </option>
          ))}
        </select>
      </label>
    )
  }
  const settings = (
    <>
      <h1>{nav[5]}</h1>
      <UpdateCard
        {...panel}
        transfer={transfer}
        currentVersion={version}
        result={release}
        checked={(result) => {
          dismiss('')
          checked(result)
        }}
      />
      <section className="card stack compact">
        {choice('theme', t('外观主题', 'Theme'), themes)}
        {choice('language', t('界面语言', 'Language'), { 'zh-CN': '简体中文', 'en-US': 'English' })}
        {choice('personaMode', t('文案模式', 'Persona'), personas)}
        <label className="row line">
          {t('关闭主窗口时最小化到托盘', 'Minimize to tray on close')}
          <input
            type="checkbox"
            checked={ui.minimizeToTrayOnClose}
            onChange={(e) => prefs({ minimizeToTrayOnClose: e.target.checked })}
          />
        </label>
        <label className="row line">
          {t('全局快捷键', 'Global shortcuts')}
          <input
            type="checkbox"
            checked={config.settings.hotkeys.enabled}
            onChange={(e) => {
              const hotkeys = { ...config.settings.hotkeys, enabled: e.target.checked }
              void run(async () => {
                update(await rpc('settings.update', { ...ui, hotkeys }))
                flagConflict(false)
              })
            }}
          />
        </label>
        <div className="stack compact line">
          <strong>{t('按厂商排除（全面跳过）', 'Exclude vendors (global)')}</strong>
          <small>
            {t(
              '被勾选的厂商会同时在综合 IP/AI 检测、网络医生、启动发现（含已登记的同名已知厂商自定义路径）、托盘启动与后台本地用量扫描中完全跳过，不发起任何网络探测或本地目录读取。无法从路径辨识厂商的任意改名自定义程序仍按 Custom 处理。',
              'Checked vendors are skipped across IP/AI reachability, Network Doctor, discovery (including custom paths matching known vendor executables/folders), launch, and local usage scans. Arbitrarily renamed third-party custom binaries whose vendor cannot be inferred remain Custom.',
            )}
          </small>
          <div className="actions">
            {(['Codex', 'Claude', 'Gemini', 'Antigravity', 'Cursor'] as const).map((vendor) => {
              const current = config.settings.excludedVendors ?? []
              const checked = current.includes(vendor)
              return (
                <label key={vendor} className="checkline">
                  <input
                    type="checkbox"
                    checked={checked}
                    onChange={(e) => {
                      const next = e.target.checked
                        ? [...current, vendor]
                        : current.filter((v) => v !== vendor)
                      void run(async () => {
                        update(await rpc('settings.update', { excludedVendors: next }))
                        resetPurity()
                        diagnose(undefined)
                        await Promise.all([discover(), refreshUsage(true)])
                        say(t('已更新厂商排除范围', 'Vendor exclusions updated'))
                      })
                    }}
                  />
                  {vendor}
                </label>
              )
            })}
          </div>
        </div>
        {hotkeyConflict && <p className="warn">YL4002 · {errors.YL4002}</p>}
        <p>
          {config.settings.hotkeys.toggleWindow} · {t('显示或隐藏窗口', 'Show or hide window')}　
          {config.settings.hotkeys.toggleBridge} ·{' '}
          {t('启停代理桥，停止将断开连接', 'Toggle bridge. Stopping disconnects tunnels.')}
        </p>
        <div className="actions line">
          <button
            onClick={() =>
              run(async () => {
                await rpc('shell.openLogsDir')
              })
            }
          >
            <FolderOpen />
            {t('日志目录', 'Logs')}
          </button>
          <button
            onClick={() =>
              run(async () => {
                await rpc('shell.openConfigDir')
              })
            }
          >
            <FolderOpen />
            {t('打开配置目录', 'Open config folder')}
          </button>
          <button
            onClick={() =>
              run(async () => {
                await rpc('launch.createShortcut')
                say(t('已创建桌面快捷方式', 'Desktop shortcut created'))
              })
            }
          >
            <Monitor />
            {t('创建桌面快捷方式', 'Create desktop shortcut')}
          </button>
        </div>
      </section>
      <Maintenance
        {...panel}
        reopen={() => showWizard(true)}
        refresh={async () => {
          resetPurity()
          diagnose(undefined)
          setTests({})
          setLocal(undefined)
          await Promise.all([
            discover(),
            refreshUsage(true),
            rpc('cage.status').then(setCage),
            rpc('bridge.status').then(setStatus),
          ])
        }}
      />
      <section className="card row about">
        <div className="stack compact">
          <h2>
            <img alt="" width="35" src="/yueling-avatar.png" />
            {t('关于月玲灵枢', 'About YueLing Relay')} · {version && 'v' + version}
          </h2>
          <p>MIT © YueLing Relay Contributors</p>
          <p>{t('开源致谢', 'Acknowledgements')} · Codex Proxy Switcher Win · React · Tailwind CSS · Lucide</p>
          <p>{t('完整许可见应用目录', 'Licenses in the app directory')} · THIRD-PARTY-NOTICES.md</p>
        </div>
        <img alt="" width="94" src="/yueling-mascot.png" />
      </section>
    </>
  )
  const ThemeIcon = ui.theme === 'Dark' ? MoonStar : ui.theme === 'Light' ? Sun : Monitor
  return (
    <div className={cage?.state === 'Tripped' ? 'shell locked' : 'shell'}>
      <header>
        <div className="brand">
          <img alt="" src="/yueling-avatar.png" />
          <div>
            {t('月玲灵枢', 'YueLing Relay')}
            {!en && <small>YueLing Relay</small>}
          </div>
        </div>
        <span className={'tag signal ' + (online ? 'good' : '')}>
          <i />
          {state}
        </span>
        {latest && dismissed !== latest && (
          <div className="updateHint">
            <button className="link" disabled={busy} onClick={updates}>
              {t('发现新版本 v' + latest + ' · 去更新', 'v' + latest + ' available · Update')}
            </button>
            <button aria-label={t('关闭', 'Dismiss')} onClick={() => dismiss(latest)}>
              <X />
            </button>
          </div>
        )}
        <div className="toolbar">
          <button
            disabled={busy}
            onClick={() => prefs({ personaMode: guardian ? 'Professional' : 'Guardian' })}
          >
            <Sparkles />
            {personas[ui.personaMode]}
          </button>
          <button
            disabled={busy}
            title={themes[ui.theme]}
            onClick={() =>
              prefs({ theme: ui.theme === 'Dark' ? 'Light' : ui.theme === 'Light' ? 'System' : 'Dark' })
            }
          >
            <ThemeIcon />
          </button>
          <button
            disabled={busy}
            title={t('切换语言', 'Change language')}
            onClick={() => prefs({ language: en ? 'zh-CN' : 'en-US' })}
          >
            <Globe2 />
            {en ? 'ZH' : 'EN'}
          </button>
          <button
            title={t('隐藏到托盘', 'Hide to tray')}
            onClick={() =>
              run(async () => {
                await rpc('window.hideToTray')
              })
            }
          >
            <PanelBottomClose />
          </button>
        </div>
      </header>
      <LockBanner {...panel} {...controls} />
      <Navigation
        {...{ page, t, busy, panic, navigate, version, latest, updates }}
        locked={cage?.state === 'Tripped'}
        updateJump={jump}
      />
      <main>
        <fieldset disabled={busy} className={page === 0 ? 'content home' : 'content'}>
          {preview && (
            <div className="previewBar warn">
              {t(
                '预览模式（模拟数据）· 操作仅在内存生效',
                'Preview mode (simulated data) · In-memory changes only',
              )}
            </div>
          )}
          {config.warning && (
            <div className="warn">
              {config.warning.code} · {t('配置损坏，已隔离至', 'Corrupt settings quarantined at')}{' '}
              {config.warning.quarantinePath} ·{' '}
              {config.warning.restoredBackup
                ? t('已恢复备份', 'Backup restored')
                : t('使用默认值', 'Using defaults')}
            </div>
          )}
          {
            [
              overview,
              nodes,
              <MonitorPage
                channels={channels}
                status={status}
                t={t}
                reconnect={reconnect}
                close={(id, appKey) =>
                  run(async () => {
                    const reply = await rpc('bridge.closeConnection', { id, appKey })
                    setStatus(reply.bridge)
                    say(
                      reply.closed
                        ? t('连接已断开', 'Disconnected')
                        : t('连接已结束', 'Connection already ended'),
                    )
                  })
                }
              />,
              apps,
              environment,
              settings,
              <Rules {...panel} />,
              <Doctor {...panel} report={report} start={start} />,
              <Guard {...panel} {...controls} />,
              <UsagePage {...panel} data={usage} refresh={() => refreshUsage(true)} />,
            ][page]
          }
        </fieldset>
      </main>
      {wizard && (
        <Onboarding
          onPurity={setPurity}
          {...panel}
          busy={busy}
          error={error && error + ' · ' + (errors[error] ?? t('操作失败', 'Operation failed'))}
          scan={scan}
          discover={discover}
          finish={() => {
            showWizard(false)
            navigate(0)
          }}
        />
      )}
      {launchWarning && (
        <div role="alert" className="toast warn">
          {launchWarning}
          <button aria-label={t('关闭', 'Dismiss')} onClick={() => warnLaunch('')}>
            <X />
          </button>
        </div>
      )}
      {busy && <div className="progress" />}
      {!wizard && (error || notice) && (
        <div role="status" className={'toast ' + (error ? 'warn' : '')}>
          {error
            ? error + ' · ' + (errors[error] ?? t('操作失败，请重试', 'Operation failed. Please retry.'))
            : notice}
          <button
            onClick={() => {
              fail('')
              say('')
            }}
          >
            <X />
          </button>
        </div>
      )}
    </div>
  )
}
if (typeof document !== 'undefined') createRoot(document.getElementById('root')!).render(<Console />)
