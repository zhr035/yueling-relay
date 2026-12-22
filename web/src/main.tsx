import { useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Activity,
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
  type Installation,
  type Legacy,
  type Mode,
  type Prefs,
  type Profile,
  type Scan,
  type Snapshot,
  type Status,
} from './rpc'
import { Sky } from './Sky'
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
})
function Console() {
  const [page, go] = useState(0)
  const [config, update] = useState(initial)
  const [status, setStatus] = useState<Status>()
  const [scan, setScan] = useState<Scan>()
  const [env, setEnv] = useState<Snapshot>()
  const [legacy, setLegacy] = useState<Legacy[]>()
  const [local, setLocal] = useState<Candidate[]>()
  const [tests, setTests] = useState<Record<string, number>>({})
  const [draft, edit] = useState<Profile>()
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
  const phase = t(
    '上游协议转发将在 Phase 2 接通，当前可先以桥接直连或清理启动。',
    'Upstream forwarding arrives in Phase 2. Use Direct bridge or Clean launch for now.',
  )
  const blocked = !direct && mode === 'BridgeProxy'
  const errors: Record<string, string> = {
    YL1001: t(
      '请检查名称、地址、端口和路径。禁止输入凭据。',
      'Check the name, host, port and path. Credentials are prohibited.',
    ),
    YL3002: phase,
    YL3003: t('未找到可用入口，请检查应用管理。', 'No usable entry. Check Apps.'),
    YL3004: t('操作超时', 'Operation timed out'),
    YL4101: t('无法读取或解析', 'Unable to read or parse'),
    YL4102: t('已剔除凭据', 'Credentials removed'),
    YL4103: t('忽略无效路径', 'Invalid path skipped'),
  }
  async function run(action: () => Promise<void>) {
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
      setStatus(init.bridge)
      await discover()
    })
    const timer = setInterval(async () => {
      const tick = generation.current
      try {
        const s = await rpc('bridge.status')
        if (tick === generation.current) setStatus(s)
      } catch (e) {
        setStatus(undefined)
        fail((e as Error).message)
      }
    }, 2000)
    return () => clearInterval(timer)
  }, [])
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
    go(i)
    fail('')
    say('')
    edit(undefined)
    document.querySelector('main')?.scrollTo(0, 0)
    if (i === 3) void run(inspect)
    if (i === 2) void run(discover)
  }
  function save(p: Profile) {
    void run(async () => {
      update(await rpc('profiles.save', p))
      edit(undefined)
      setTests({})
      say(t('已保存节点', 'Profile saved'))
    })
  }
  function launch(cli: boolean, app?: Installation) {
    if (blocked) {
      fail('YL3002')
      return
    }
    void run(async () => {
      const target = app?.appUserModelId ?? app?.executable
      const result = cli
        ? await rpc('launch.startCli', { mode, workingDirectory: directory, target })
        : await rpc('launch.start', { mode, target })
      say(
        result.alreadyRunning
          ? t(
              '目标已运行，单实例应用可能复用已有环境。请保存工作后手动关闭旧窗口。',
              'Already running. A single instance may reuse its environment. Save your work and close the old window manually.',
            )
          : t('已启动进程', 'Process started') + ' · PID ' + result.pid,
      )
      setStatus(await rpc('bridge.status'))
    })
  }
  const toggle = () =>
    run(async () => {
      ++generation.current
      setStatus(await rpc('bridge.toggle', { enabled: !online }))
      ++generation.current
    })
  const nav = [
    t('概览', 'Overview'),
    t('代理节点', 'Profiles'),
    t('应用管理', 'Apps'),
    t('环境守护', 'Environment'),
    t('设置', 'Settings'),
  ]
  const icons = [LayoutDashboard, Waypoints, Boxes, ShieldCheck, Settings2]
  const themes = { Dark: t('深色月夜', 'Dark'), Light: t('浅色月银', 'Light'), System: t('跟随系统', 'System') }
  const personas = { Guardian: t('月玲守护语', 'Guardian'), Professional: t('专业模式', 'Professional') }
  const modes = {
    BridgeDirect: t('桥接直连 · 推荐', 'Direct bridge · Recommended'),
    BridgeProxy: t('桥接代理', 'Proxy bridge'),
    CleanLaunch: t('清理启动', 'Clean launch'),
    FollowDefault: t('跟随默认', 'Inherit defaults'),
  }
  const descriptions = {
    BridgeDirect: t(
      '自动开启本地桥，仅为新进程注入直连环境。',
      'Starts the local bridge for the new process only.',
    ),
    BridgeProxy: direct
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
          <option value={v} key={v}>
            {label}
          </option>
        ))}
      </select>
      <p className={blocked ? 'warn' : ''}>{descriptions[mode]}</p>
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
            {guardian ? t('月玲守护中', 'Guardian active') : t('工作台概览', 'Workspace overview')}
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
                      '本地桥已就绪，我会守好每一条直连通道。',
                      'Your bridge is ready. I’ll watch over each direct connection.',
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
          <button className="glass" onClick={() => navigate(1)}>
            <Layers />
            {t('当前节点', 'Profile')} · {active}
            <ArrowRight />
          </button>
        </div>
      </section>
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
            <button className="primary" onClick={() => launch(false)}>
              <Monitor />
              Codex Desktop
            </button>
            <button onClick={() => launch(true)}>
              <Terminal />
              Codex CLI
            </button>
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
      <section className="strip row">
        {badge}
        <p>
          {t('本应用 HKCU 写入次数', 'App HKCU writes')} · {env?.hkcuWrites ?? 0}
        </p>
        <button className="link" onClick={() => navigate(3)}>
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
          className="card stack"
          onSubmit={(e) => {
            e.preventDefault()
            save(draft)
          }}
        >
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
                onChange={(e) => edit({ ...draft, protocol: e.target.value as Profile['protocol'] })}
              >
                {['Http', 'Https', 'Socks5'].map((v) => (
                  <option key={v} value={v}>
                    {v.toUpperCase()}
                  </option>
                ))}
              </select>
            </label>
          </div>
          <p>{t('请勿输入任何用户名或密码。', 'Do not enter usernames or passwords.')}</p>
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
          </div>
          <div className="actions">
            {p.id !== activeProfileId && (
              <button onClick={() => run(async () => update(await rpc('profiles.activate', { id: p.id })))}>
                {t('激活', 'Activate')}
              </button>
            )}
            {p.id !== 'direct' && (
              <>
                <button
                  onClick={() =>
                    run(async () =>
                      setTests({ ...tests, [p.id]: (await rpc('profiles.testTcp', { id: p.id })).latencyMs }),
                    )
                  }
                >
                  <Activity />
                  TCP{' '}
                  {tests[p.id] === undefined
                    ? t('测速', 'Test')
                    : tests[p.id] === -2
                      ? t('超时', 'Timeout')
                      : tests[p.id] < 0
                        ? t('失败', 'Failed')
                        : tests[p.id] + ' ms'}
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
        <h1>{nav[2]}</h1>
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
      <section className="card compact stack">{selector}</section>
      {!scan ? (
        <p>{unknown}</p>
      ) : (
        !scan.installations.length && <p>{t('未发现安装项', 'No installations found')}</p>
      )}
      {scan?.installations.map((i) => {
        const cli = i.kind === 'CodexCli',
          custom = i.kind === 'Custom'
        const ready =
          i.capabilities.supportsAliasLaunch ||
          i.capabilities.supportsExeLaunch ||
          (cli && /\.cmd$/i.test(i.executable))
        const Icon = cli ? Terminal : Monitor
        return (
          <section key={i.appUserModelId ?? i.kind + i.executable} className="card compact stack">
            <div className="row">
              <h2>
                <Icon />
                {custom ? file(i.executable) : cli ? 'Codex CLI' : 'OpenAI Codex'}
                <small className="tag">
                  {custom
                    ? t('自定义', 'Custom')
                    : cli
                      ? file(i.executable)
                      : 'MSIX · ' +
                        (i.kind === 'MsixStore' ? t('商店', 'Store') : t('离线', 'Offline')) +
                        ' ' +
                        i.version}
                </small>
              </h2>
              <div className="actions">
                {ready && (
                  <span className="good tag">
                    <ShieldCheck />
                    {t('零污染就绪', 'Isolation ready')}
                  </span>
                )}
                {custom && (
                  <button
                    title={t('移除', 'Remove')}
                    onClick={() =>
                      run(async () => {
                        update(await rpc('discovery.removeCustom', { path: i.executable }))
                        await discover()
                      })
                    }
                  >
                    <Trash2 />
                  </button>
                )}
                {ready ? (
                  <button onClick={() => launch(cli, i)}>
                    <Rocket />
                    {t('启动', 'Launch')}
                  </button>
                ) : (
                  <small>{cli ? t('仅展示', 'Display only') : t('入口不可用', 'Entry unavailable')}</small>
                )}
              </div>
            </div>
            <p>
              {t('主入口', 'Entry')} · {i.executable}
            </p>
            {i.packageFamilyName && (
              <>
                <p>
                  {t('包族', 'Package family')} · {i.packageFamilyName}　{t('应用 ID', 'App ID')} ·{' '}
                  {i.appUserModelId?.split('!').pop()}
                </p>
                <p>
                  {t('执行别名', 'Alias')} · {i.executionAlias ?? t('未设置', 'Unset')}
                </p>
              </>
            )}
          </section>
        )
      })}
    </>
  )
  const present = (v?: boolean) => (v === undefined ? unknown : v ? t('已设置', 'Set') : t('未设置', 'Unset'))
  const environment = (
    <>
      <div className="row">
        <h1>{nav[3]}</h1>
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
          <span className="tag good">
            {t('本应用 HKCU 写入次数', 'App HKCU writes')} · {env?.hkcuWrites ?? '—'}
          </span>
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
              <h3>
                {v.source.split('\\').at(-2)}　
                <small>{v.exists ? t('已发现', 'Found') : t('未发现', 'Not found')}</small>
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
      <h1>{nav[4]}</h1>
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
        <div className="actions line">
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
      <section className="card row about">
        <div className="stack compact">
          <h2>
            <img alt="" width="35" src="/yueling-avatar.png" />
            {t('关于月玲灵枢', 'About YueLing Relay')} · v0.3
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
    <div className="shell">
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
      <aside>
        <div className="caption">{t('工作台', 'Workspace')}</div>
        {nav.map((n, i) => {
          const Icon = icons[i]
          return (
            <button disabled={busy} key={i} className={page === i ? 'current' : ''} onClick={() => navigate(i)}>
              <Icon />
              {n}
            </button>
          )
        })}
        <div className="foot">
          <Orbit />
          v0.3.0 <span>·</span> Phase 1
        </div>
      </aside>
      <main>
        <fieldset disabled={busy} className="content">
          {preview && (
            <div className="warn">
              {t(
                '浏览器预览 · 全部为模拟值，操作仅在内存生效',
                'Browser preview · simulated values and in-memory actions only',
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
          {[overview, nodes, apps, environment, settings][page]}
        </fieldset>
      </main>
      {busy && <div className="progress" />}
      {(error || notice) && (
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
createRoot(document.getElementById('root')!).render(<Console />)
