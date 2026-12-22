import { useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Activity,
  Stethoscope,
  ListTree,
  ArrowRight,
  Boxes,
  Check,
  CircleDot,
  Copy,
  Download,
  FileSearch,
  FolderOpen,
  Globe2,
  Layers,
  LayoutDashboard,
  Monitor,
  MoonStar,
  Network,
  Pencil,
  Plus,
  Power,
  Radio,
  RefreshCw,
  Rocket,
  ScanLine,
  Settings2,
  ShieldCheck,
  Sparkles,
  Sun,
  Terminal,
  Trash2,
  X,
  PanelBottomClose,
  Cable,
  Orbit,
  Waypoints,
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
import { Channels, ProtectionBadge, Totals, globalLevel, reason } from './Channels'
import type { Channel, Scope } from './rpc'
import { Onboarding } from './Onboarding'
import { Maintenance } from './Maintenance'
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
function Console() {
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
  const [config, update] = useState(initial)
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
  const [mode, setMode] = useState<Mode>('BridgeDirect')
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
  const start = (id: string, vendor: Scope = 'All', appKey?: string) =>
    void run(async () => {
      diagnose(undefined)
      diagnose(await rpc('diagnostics.run', { id, vendor, appKey }))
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
    : t('代理故障时连接会失败，不会自动转为直连。', 'Upstream failures stop the connection. No direct fallback.')
  const binding =
    status &&
    {
      Unbound: t('未启动', 'Stopped'),
      Listening: t('监听中', 'Listening'),
      Bound: t('已绑定', 'Bound') + ' · ' + status.activeTunnels + t(' 条隧道', ' tunnels'),
      Degraded: t('上游异常', 'Upstream error'),
      Failed: t('启动失败', 'Start failed'),
    }[status.bindingState]
  useEffect(
    () => setMode(!config.settings.cagePolicy.enabled && direct && !split ? 'BridgeDirect' : 'BridgeProxy'),
    [activeProfileId, split, config.settings.cagePolicy.enabled],
  )
  const errors: Record<string, string> = {
    YL3020: t(
      '结界熔断或出口尚未放行，请检查巡检记录。',
      'Cage locked or exit pending. Check the audit timeline.',
    ),
    YL3021: t(
      '出口未通过核验，请检查守卫策略和出口状态。',
      'Exit verification failed. Check the guard policy and route.',
    ),
    YL1001: t(
      '请检查输入与规则引用。更改代理地址或协议后，请重新输入或清除凭据。',
      'Check fields and rule references. Re-enter or clear credentials after changing the endpoint.',
    ),
    YL3002: t('不支持该协议', 'Unsupported protocol'),
    YL3010: t('HTTP 407 认证失败', 'HTTP 407 authentication failed'),
    YL3011: t('SOCKS5 认证失败', 'SOCKS5 authentication failed'),
    YL3012: t('上游不可达或协议失败', 'Upstream unreachable or protocol failed'),
    YL3013: t('缺少凭据', 'Missing credentials'),
    YL3014: t('TLS 证书验证失败', 'TLS certificate rejected'),
    YL3016: t('分流规则已拒绝连接', 'Connection rejected by rule'),
    YL4002: t('全局快捷键冲突，请释放占用后重试。', 'Global shortcut unavailable. Free the shortcut and retry.'),
    YL3015: t('已阻止代理回环', 'Proxy loop blocked'),
    YL3003: t('未找到可用入口，请检查应用管理。', 'No usable entry. Check Apps.'),
    YL3004: t('操作超时', 'Operation timed out'),
    YL4101: t('无法读取或解析', 'Unable to read or parse'),
    YL4102: t('已剔除凭据', 'Credentials removed'),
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
      update(init.config)
      setVersion(init.version)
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
        if (!disposed && [0, 2, 3, 7, 8].includes(page)) await loadChannels()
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
    if (page !== 9) return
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
    if (i === 1) void run(async () => track(await rpc('failover.health')))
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
          ' · Gen #' +
          result.switchResult.generation +
          ' · ' +
          t('剩余旧连接 ', 'Old tunnels remaining ') +
          result.switchResult.remainingOldConnections,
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
      setStatus(await rpc('bridge.status'))
      edit(undefined)
      setTests({})
      say(t('已保存节点', 'Profile saved'))
    })
  }
  function launch(cli: boolean, app?: Installation) {
    void run(async () => {
      const target = app?.appUserModelId ?? app?.executable
      const result = cli
        ? await rpc('launch.startCli', { mode, workingDirectory: directory, target })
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
          t('已启动进程', 'Process started') +
            (result.pid ? ' · PID ' + result.pid : '') +
            ' · ' +
            reason(t, result.protectionReason),
        )
      await reload()
    })
  }
  const toggle = () =>
    run(async () => {
      ++generation.current
      setStatus(await rpc('bridge.toggle', { enabled: !online }))
      await reload()
      ++generation.current
    })
  const nav = [
    t('概览', 'Overview'),
    t('代理节点', 'Profiles'),
    t('连接监控', 'Connections'),
    t('应用与通道', 'App channels'),
    t('环境守护', 'Environment'),
    t('设置', 'Settings'),
    t('分流规则', 'Rules'),
    t('网络医生', 'Diagnostics'),
    t('结界守卫', 'Cage Guard'),
    t('用量与订阅', 'Usage & Plans'),
  ]
  const icons = [
    LayoutDashboard,
    Waypoints,
    Activity,
    Boxes,
    ShieldCheck,
    Settings2,
    ListTree,
    Stethoscope,
    ShieldCheck,
    Layers,
  ]
  const themes = { Dark: t('深色月夜', 'Dark'), Light: t('浅色月银', 'Light'), System: t('跟随系统', 'System') }
  const personas = { Guardian: t('月玲守护语', 'Guardian'), Professional: t('专业模式', 'Professional') }
  const modes = {
    BridgeDirect: t('桥接直连', 'Direct bridge'),
    BridgeProxy: t('桥接代理', 'Proxy bridge') + ' · ' + t('全局', 'Global') + ' ' + active,
    CleanLaunch: t('清理启动', 'Clean launch'),
    FollowDefault: t('跟随默认', 'Inherit defaults'),
  }
  const descriptions = {
    BridgeDirect: t(
      '将共享桥切到直连，影响所有经桥新建的连接。',
      'Sets the shared bridge to Direct for all new connections.',
    ),
    BridgeProxy:
      direct && !split
        ? t('当前节点为直连，流量将通过本地桥直连。', 'Direct profile selected. The bridge will connect directly.')
        : phase,
    CleanLaunch: t('移除子进程的四个代理变量。', 'Removes all four proxy variables from the child.'),
    FollowDefault: t('新进程继承当前环境。', 'The new process inherits the current environment.'),
  }
  const selector = (
    <>
      <select
        aria-label={t('启动模式', 'Launch mode')}
        value={mode}
        onChange={(e) => setMode(e.target.value as Mode)}
      >
        {Object.entries(modes).map(([v, label]) => (
          <option value={v} key={v} disabled={config.settings.cagePolicy.enabled && v !== 'BridgeProxy'}>
            {label}
          </option>
        ))}
      </select>
      <p>
        {mode.startsWith('Bridge') && channels.some((c) => c.isolated)
          ? t(
              '独立通道使用各自生效的出口。以下说明仅适用于共享桥。',
              'Isolated channels use their own routes. The following applies to the shared bridge only.',
            ) + ' '
          : ''}
        {descriptions[mode]}
      </p>
    </>
  )
  const state = status
    ? online
      ? t('代理桥运行中', 'Bridge online')
      : t('代理桥已停止', 'Bridge stopped')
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
      {t('零污染守护', 'Environment isolated')}
    </span>
  )
  const overview = (
    <>
      <section className="hero">
        <Sky />
        <div className="heroText">
          <div className="eyebrow">
            <Sparkles />
            YueLing Relay {version && 'v' + version} · {t('全局桥', 'Global bridge')}{' '}
            <ProtectionBadge t={t} level={globalLevel(cage, status)} />
          </div>
          <h1>
            {guardian ? t('你好，我是月玲', 'Hello, I’m YueLing') : t('月玲灵枢', 'YueLing Relay')}
            <span> ✦</span>
          </h1>
          <p>
            {guardian
              ? !status
                ? unknown
                : online
                  ? t(
                      '我会跟踪桥接连接的出口，切换节点无需重启。',
                      'I’ll track your bridge routes as you switch without restarting.',
                    )
                  : t(
                      '我会为新进程准备独立环境，守护你的系统设置。',
                      'I’ll isolate new processes and keep your system settings intact.',
                    )
              : t(
                  '代理环境仅作用于新建子进程，系统设置保持不变。',
                  'Only child process environments change. System settings remain intact.',
                )}
          </p>
          <div className="actions route">
            <button className="glass" onClick={() => navigate(1)}>
              <Layers />
              {t('当前出口', 'Route')} · {status?.activeProfileName ?? unknown}
              <ArrowRight />
            </button>
            <span className={'tag ' + (status?.lastErrorCode ? 'warn' : online ? 'good' : '')}>
              {binding ?? unknown} {status?.lastErrorCode} · Gen #{status?.generation ?? '—'}
            </span>
          </div>
        </div>
      </section>
      {channels.length > 0 && <Totals channels={channels} t={t} open={() => navigate(3)} />}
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
      <div className="pair">
        <section className="card stack">
          <div className="row">
            <h2>
              <span className="tile">
                <Network />
              </span>
              {t('本地代理桥', 'Local bridge')}
            </h2>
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
              <small>{t('累计连接', 'Total connections')}</small>
              <b>{status?.totalConnections ?? '—'}</b>
            </div>
          </div>
        </section>
        <section className="card stack">
          <h2>
            <span className="tile">
              <Rocket />
            </span>
            {t('快捷启动', 'Quick launch')}
          </h2>
          {selector}
          <div className="actions">
            {scan?.installations
              .filter((i) => i.isCli || i.capabilities.supportsAliasLaunch || i.capabilities.supportsExeLaunch)
              .map((i) => {
                const c = channels.find((x) => x.appKey.toLowerCase() === i.appKey.toLowerCase())
                return (
                  <button
                    className="quick"
                    key={i.appKey}
                    disabled={cage?.state === 'Tripped' || c?.cageState === 'Tripped'}
                    onClick={() => launch(i.isCli, i)}
                  >
                    {i.isCli ? <Terminal /> : <Monitor />}
                    <span>
                      {i.displayName ?? file(i.executable)}
                      <small>
                        {c?.isolated ? c.effectiveProfileName : c ? t('共享桥', 'Shared bridge') : unknown}
                      </small>
                    </span>
                    <ProtectionBadge t={t} level={c?.protection} />
                  </button>
                )
              })}
            {!scan?.installations.length && (
              <button onClick={() => navigate(3)}>{t('发现应用', 'Find apps')}</button>
            )}
          </div>
          <details>
            <summary>{t('CLI 工作目录', 'CLI working directory')}</summary>
            <input
              value={directory}
              placeholder={t('默认使用用户目录', 'Defaults to home directory')}
              onChange={(e) => setDirectory(e.target.value)}
            />
          </details>
        </section>
      </div>
      <Summary data={usage} t={t} open={() => navigate(9)} />
      <section className="strip row">
        {badge}
        <p>{t('启动与切换不写入 HKCU', 'Launch and switching leave HKCU unchanged')}</p>
        <button className="link" onClick={() => navigate(4)}>
          {t('查看环境', 'Inspect')}
          <ArrowRight />
        </button>
      </section>
    </>
  )
  const nodes = (
    <>
      <div className="row">
        <h1>{nav[1]}</h1>
        <button className="primary" onClick={() => edit(blank())}>
          <Plus />
          {t('新增节点', 'New profile')}
        </button>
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
                  onChange={(e) => edit({ ...draft, [k]: k === 'port' ? Number(e.target.value) : e.target.value })}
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
                  <option value="Remote">Remote DNS</option>
                  <option value="Local">Local DNS</option>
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
                onChange={(e) => edit({ ...draft, clearCredential: e.target.checked, username: '', password: '' })}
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
                  {t('已激活', 'Active')}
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
                <button onClick={() => activate(p.id, 'Graceful')}>{t('切换（平滑）', 'Switch smoothly')}</button>
                <button onClick={() => activate(p.id, 'ReconnectOld')}>
                  {t('切换并重连旧连接', 'Switch and reconnect')}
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
                  {t('握手测活', 'Handshake')}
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
      <section className="card stack">
        <div className="row">
          <h2>
            <span className="tile">
              <ScanLine />
            </span>
            {t('自动扫描本机代理', 'Local proxy scan')}
          </h2>
          <button className="primary" onClick={() => run(async () => setLocal(await rpc('profiles.scanLocal')))}>
            <Radio />
            {local ? t('重新扫描', 'Scan again') : t('开始扫描', 'Scan now')}
          </button>
        </div>
        <p>
          {t(
            '只测回环端口 TCP 建链，协议和客户端为推测值。',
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
            ? t('我只核验受管桥的出口。', 'I check managed bridge exits only.')
            : t('核验范围仅限受管桥。', 'Checks cover managed bridges only.')}{' '}
          {t(
            '核验会访问第三方 IP 服务，防裸连会额外直连对照。',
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
            {t('代理变量快照', 'Proxy snapshot')}
          </h2>
          <span className="tag good">{check}</span>
        </div>
        <table>
          <thead>
            <tr>
              <th>{t('变量', 'Variable')}</th>
              <th>{t('当前进程', 'Process')}</th>
              <th>HKCU</th>
              <th>{t('对比首次哈希', 'Baseline hash')}</th>
            </tr>
          </thead>
          <tbody>
            {env?.process.map((k, i) => {
              const same =
                baseline.current?.process[i].hash === k.hash && baseline.current?.user[i].hash === env.user[i].hash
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
                  {v.warning} · {errors[v.warning]}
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
            <option value={v} key={v} disabled={config.settings.cagePolicy.enabled && v !== 'BridgeProxy'}>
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
        <div className="toolbar">
          <button disabled={busy} onClick={() => prefs({ personaMode: guardian ? 'Professional' : 'Guardian' })}>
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
      <aside>
        <div className="caption">{t('工作台', 'Workspace')}</div>
        {[0, 8, 9, 1, 2, 6, 7, 3, 4, 5].map((i) => {
          const n = nav[i]
          const Icon = icons[i]
          return (
            <button disabled={busy} key={i} className={page === i ? 'current' : ''} onClick={() => navigate(i)}>
              <Icon />
              {n}
            </button>
          )
        })}
        <button className="panic" disabled={cage?.state === 'Tripped'} onClick={panic}>
          <Power />
          {t('紧急熔断', 'Lock now')}
        </button>
        <div className="foot">
          <Orbit />
          {version && 'v' + version}
        </div>
      </aside>
      <main>
        <fieldset disabled={busy} className="content">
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
                      reply.closed ? t('连接已断开', 'Disconnected') : t('连接已结束', 'Connection already ended'),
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
            ? error +
              ' · ' +
              ((error === 'YL4102' ? t('备份或路径未通过安全检查', 'Unsafe backup or path') : errors[error]) ??
                t('操作失败，请重试', 'Operation failed. Please retry.'))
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
createRoot(document.getElementById('root')!).render(<Console />)
