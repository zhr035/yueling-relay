import { useEffect, useState } from 'react'
import {
  Activity,
  Boxes,
  ChevronDown,
  LayoutDashboard,
  Layers,
  ListTree,
  Orbit,
  Power,
  Settings2,
  ShieldCheck,
  Stethoscope,
  Waypoints,
  Shield,
} from 'lucide-react'
import type { PanelProps } from './Rules'
type T = PanelProps['t']
export const labels = (t: T) => [
  t('首页 · 一键启动', 'Home · One-click launch'),
  t('代理与 IP 检测', 'Proxies & IP checks'),
  t('连接监控', 'Connections'),
  t('应用独立通道', 'App channels'),
  t('环境守护', 'Environment'),
  t('设置与更新', 'Settings & updates'),
  t('分流规则', 'Routing rules'),
  t('网络医生', 'Network doctor'),
  t('结界守卫', 'Cage Guard'),
  t('额度与订阅', 'Quota & subscriptions'),
]
const icons = [
  LayoutDashboard,
  Waypoints,
  Activity,
  Boxes,
  Shield,
  Settings2,
  ListTree,
  Stethoscope,
  ShieldCheck,
  Layers,
]
const advanced = [3, 2, 6, 7, 4, 5]
export function Navigation({
  page,
  t,
  busy,
  panic,
  locked,
  navigate,
  version,
  latest,
  updates,
  updateJump,
}: {
  page: number
  t: T
  busy: boolean
  panic: () => void
  locked: boolean
  navigate: (id: number) => void
  version: string
  latest?: string | null
  updates: () => void
  updateJump: number
}) {
  const [open, expand] = useState(advanced.includes(page))
  useEffect(() => {
    if (advanced.includes(page)) expand(true)
  }, [page, updateJump])
  const nav = labels(t)
  const item = (i: number) => {
    const Icon = icons[i]
    return (
      <button
        key={i}
        disabled={busy}
        className={page === i ? 'current' : ''}
        aria-current={page === i ? 'page' : undefined}
        onClick={() => navigate(i)}
      >
        <Icon />
        {nav[i]}
      </button>
    )
  }
  return (
    <aside>
      <nav>
        {[0, 1, 9, 8].map(item)}
        <button className="more" aria-expanded={open} aria-controls="advanced" onClick={() => expand(!open)}>
          {t('进阶工具', 'Advanced tools')}
          <ChevronDown />
        </button>
        <div id="advanced" inert={!open} className={open ? 'expanded' : ''}>
          <div>{advanced.map(item)}</div>
        </div>
      </nav>
      <button className="panic" disabled={locked} onClick={panic}>
        <Power />
        {t('一键急停', 'Emergency stop')}
      </button>
      <button className={'foot ' + (latest ? 'newVersion' : '')} disabled={busy} onClick={updates}>
        <Orbit />
        {latest
          ? t('发现新版 v' + latest + ' · 点此更新', 'v' + latest + ' available · Update')
          : version && 'v' + version}
      </button>
    </aside>
  )
}
export function launchModes(t: T) {
  return {
    BridgeProxy: [
      t('走代理启动（推荐）', 'Use proxy (recommended)'),
      t(
        '客户端遵循配置时，仅该工具走代理，不改系统代理。客户端仍可能直连。',
        'Only this tool uses the proxy settings supplied at launch. System settings stay unchanged. The client may still connect directly.',
      ),
    ],
    BridgeDirect: [
      t('直连启动', 'Start direct'),
      t('不走上游代理，仅记录连接', 'Skip the proxy and track connections.'),
    ],
    CleanLaunch: [
      t('纯净启动', 'Clean launch'),
      t('清空代理环境变量后直连启动', 'Clear proxy variables for this launch.'),
    ],
    FollowDefault: [
      t('跟随系统默认', 'Use system defaults'),
      t('沿用电脑原有环境', 'Keep the existing environment.'),
    ],
  }
}
