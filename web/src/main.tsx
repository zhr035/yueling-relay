import { useEffect, useRef, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { Activity, ArrowRightLeft, Boxes, Check, CircleHelp, Command, Copy, Fingerprint,
  Info, Layers3, MoonStar, Power, RefreshCw, ScanLine, ShieldCheck, Sparkles, Terminal, Zap } from 'lucide-react'
import { preview, rpc, type Scan, type Snapshot, type Status } from './rpc'
import './style.css'

const file = (path: string) => path.split(/[\\/]/).pop()
const time = () => new Date().toTimeString().slice(0, 8)
function Console() {
  const [guardian, style] = useState(true)
  const [online, connect] = useState(false)
  const [status, update] = useState<Status>()
  const [scan, found] = useState<Scan>()
  const [env, inspect] = useState<Snapshot>()
  const baseline = useRef<Snapshot | undefined>(undefined)
  const [checked, stamp] = useState('')
  const [errors, report] = useState<Record<string,string>>({})
  const [busy, work] = useState<Record<string,boolean>>({})
  const [copied, copy] = useState(false)
  const generation = useRef(0)
  async function run(name: string, fn: () => Promise<void>) {
    work(old => ({ ...old, [name]: true }))
    try {
      await fn()
      report(old => ({ ...old, [name]: '' }))
    } catch (error) {
      if (name === '宿主') connect(false)
      report(old => ({ ...old, [name]: String(error) }))
    } finally { work(old => ({ ...old, [name]: false })) }
  }
  function discover() { return run('扫描', async () => found(await rpc('discovery.scan'))) }
  function check() { return run('环境', async () => {
    const snapshot = await rpc('env.inspect')
    baseline.current ??= snapshot
    inspect(snapshot)
    stamp(time())
  }) }
  function toggle() { return run('代理桥', async () => {
    ++generation.current
    const next = await rpc('bridge.toggle', { enabled: !status?.address })
    ++generation.current
    update(next)
    await check()
  }) }
  useEffect(() => {
    let disposed = false
    let timer: number
    async function refresh(initial: boolean) {
      const seq = generation.current
      await run('宿主', async () => {
        const next = initial ? (await rpc('system.getBootstrap')).bridge : await rpc('bridge.status')
        if (seq === generation.current) update(next)
        connect(true)
      })
      if (!disposed) timer = window.setTimeout(() => refresh(false), 1500)
    }
    void refresh(true)
    void discover()
    void check()
    return () => { disposed = true; clearTimeout(timer) }
  }, [])
  const address = status?.address
  const cli = scan?.installations.filter(item => item.kind === 'CodexCli') ?? []
  const apps = scan?.installations.filter(item => item.kind !== 'CodexCli') ?? []
  const changed = JSON.stringify(baseline.current) !== JSON.stringify(env)
  const state = !online ? '连接中' : address ? '监听中' : '已停止'
  const hint = guardian
    ? address ? '桥已接通，月玲会替你守着每一条隧道。' : '月玲在这里！启动代理桥，试试本地直连吧。'
    : '仅监听 IPv4 回环地址，使用动态端口。'
  return <main>
    <header className="flex flex-wrap items-center justify-between gap-4">
      <div className="flex items-center gap-3">
        <div className="logo"><MoonStar size={29}/></div>
        <div><h1>月玲灵枢</h1><small>YUELING RELAY</small></div>
      </div>
      <div className="flex flex-wrap items-center gap-5">
        <span className="host inline-flex items-center gap-2"><i className={online && !preview ? 'live' : ''}/>
          {preview ? '浏览器预览' : online ? 'WebView2 已连接' : '宿主未连接'}</span>
        <div className="switch flex">
          <button aria-pressed={guardian} onClick={() => style(true)}><Sparkles/>月玲守护语</button>
          <button aria-pressed={!guardian} onClick={() => style(false)}><Command/>专业模式</button>
        </div>
      </div>
    </header>
    {preview && <div className="notice"><Info/>浏览器预览 · 以下均为模拟数据，操作不会启动真实代理桥或访问本机。</div>}
    {Object.entries(errors).map(([key, error]) => error && <div role="alert" key={key} className="notice">{key}失败 · {error}</div>)}
    <section className="hero">
      <div className="scales" />
      <img src="/yueling.svg" alt="月玲" className="badge"/>
      <div className="relative grow min-w-0">
        <div className="flex items-center gap-3"><h2>本地代理桥</h2>
          <span className={'tag ' + (online && address ? 'ok' : '')}><i/>{state}</span></div>
        <p className="hint">{hint}</p>
        <div className="metrics flex flex-wrap">
          <div><label><ArrowRightLeft/>监听地址</label><strong>
            {online ? address ?? '尚未监听' : '—'}
            {address && online && <button title="复制代理地址" onClick={() => run('复制', async () => {
              await navigator.clipboard.writeText('http://' + address)
              copy(true); setTimeout(() => copy(false), 1600)
            })}>{copied ? <Check/> : <Copy/>}</button>}</strong></div>
          <div><label><Activity/>活跃隧道</label><strong>{online ? status?.activeTunnels : '—'}</strong></div>
          <div><label><Layers3/>累计连接</label><strong>{online ? status?.totalConnections : '—'}</strong></div>
        </div>
      </div>
      <div className="actions relative">
        <button className={'primary ' + (address ? 'stop' : '')} onClick={toggle} disabled={!online || busy['代理桥']}>
          <Power/>{busy['代理桥'] ? '切换中…' : address ? '停止代理桥' : '启动代理桥'}
        </button>
        <span><Zap/>Direct · 直连模式</span>
      </div>
    </section>
    <div className="panels grid gap-5">
      <section>
        <div className="heading"><span><Boxes/>安装发现</span>
          <button onClick={discover} disabled={busy['扫描']}><ScanLine/>重新扫描</button>
        </div>
        <div className="body">
          {!scan ? <p>等待扫描结果</p> : !apps.length ? <p>未发现 Codex 桌面版</p> :
            apps.map(app => <article key={app.appUserModelId || app.executable}>
              <div className="row"><span className="appIcon"><Layers3/></span><b>OpenAI Codex</b>
                <span className="tag">MSIX {app.kind === 'MsixStore' ? 'Store' : 'Offline'}</span>
                <code className="ml-auto">v{app.version}</code></div>
              <dl><dt>包族名称</dt><dd title={app.appUserModelId}>{app.packageFamilyName}</dd>
                <dt>主入口</dt><dd>{app.executable}</dd>
                <dt>执行别名</dt><dd title={app.aliasPath}>{app.executionAlias ?? '未注册'}
                  {app.capabilities.supportsAliasLaunch && <span className="tag ok"><Check/>零污染就绪</span>}</dd></dl>
            </article>)}
          <article>
            <div className="row"><span className="appIcon violet"><Terminal/></span><b>Codex CLI</b>
              <span className={'tag ml-auto ' + (cli.length ? 'ok' : '')}>{!scan ? '扫描中' : cli.length ? '已发现' : '未发现'}</span></div>
            <dl><dt>命令入口</dt><dd>{cli.length ? cli.map(item =>
              <code key={item.executable} title={item.executable}>{file(item.executable)}</code>) : '—'}</dd>
              <dt>配置文件</dt><dd>{scan?.cliConfigExists ? '~/.codex/config.toml' : scan ? '未发现' : '—'}</dd></dl>
          </article>
        </div>
        <div className="foot"><Info/>旧版配置 · CodexProxySwitcher <span className="ml-auto">{!scan ? '—' : scan.legacyConfigExists ? '已检测到，未导入' : '未发现'}</span></div>
      </section>
      <section>
        <div className="heading"><span><ShieldCheck/>环境守护</span>
          <button onClick={check} disabled={busy['环境']}><RefreshCw className={busy['环境'] ? 'animate-spin' : ''}/>再次检测</button></div>
        <div className="body">
          <div className={'summary ' + (changed ? 'changed' : '')}>
            <Fingerprint size={38}/><div><b>{!env ? '等待读取' : changed ? '环境快照有变化' : '环境快照一致'}</b>
              <p>{guardian ? '月玲只读检查，不改动你的设置。' : '与首次读取的代理键哈希比对。'}</p></div>
          </div>
          <table><thead><tr><th>代理变量</th><th>当前进程</th><th>HKCU</th></tr></thead>
            <tbody>{env?.process.map((item, i) => <tr key={item.key}><td>{item.key}</td>
              {(['process','user'] as const).map(source => <td key={source}>
                <span className={env[source][i].hash !== baseline.current?.[source][i].hash ? 'changed' : ''}>
                  {env[source][i].present ? '已设置' : '未设置'}</span></td>)}</tr>)}</tbody>
          </table>
          <div className="writes"><ShieldCheck/>HKCU 写入次数: {env?.hkcuWrites ?? '—'}
            <span title="仅统计本应用对用户环境的写入，不监控其他程序。" className="ml-auto"><CircleHelp/></span></div>
        </div>
        <div className="foot"><Activity/>最近检测 <code>{checked || '—'}</code><span className="ml-auto">只读 · 已脱敏</span></div>
      </section>
    </div>
    <footer className="flex justify-between gap-4"><span>最近连接　{status?.lastConnection ?? '暂无记录'}</span>
      <span>YUELING RELAY　/　PHASE 0</span></footer>
  </main>
}

createRoot(document.getElementById('root')!).render(<Console />)
