import { useState } from 'react'
import { ShieldCheck, Rocket, Trash2, Network, ShieldAlert } from 'lucide-react'
import {
  rpc,
  type Cage,
  type Channel,
  type ChannelConfig,
  type Installation,
  type Protection,
  type Reason,
  type Scan,
  type Status,
} from './rpc'
import type { PanelProps } from './Rules'
type T = PanelProps['t']
export type Live = { channels: Channel[]; reload: () => Promise<void>; cage?: Cage; status?: Status }
export function capacityError(t: T) {
  return t(
    '连接数已达上限，已拒绝新连接。请稍后重试。',
    'Bridge capacity limit reached. New connection rejected. Try again shortly.',
  )
}
export function reason(t: T, r: Reason) {
  const reasons: Record<Reason, string> = {
    None: t(
      '已观察到通道流量。专属通道在本次启动后、当前路由下已建立新隧道，出口核验有效。回环端口无法证明进程身份，也不能保证该应用的所有请求都经过代理。',
      'Channel traffic observed. The isolated channel established a new tunnel on the current route after launch and the exit is verified. A loopback port cannot prove process identity or guarantee that all requests from this app use the proxy.',
    ),
    SharedBridge: t(
      '共享桥无法区分具体应用流量，请为该客户端开启独立通道。',
      'Shared bridge cannot attribute traffic to a specific app; enable an isolated channel.',
    ),
    AwaitingTraffic: t(
      '出口已核验，等待观察到本次启动的新建隧道（若客户端绕过代理直连，状态将停留在此）。',
      'Exit verified; awaiting new established traffic from this launch (stays here if the client bypasses the proxy).',
    ),
    NotLaunchedByRelay: t('尚未经月玲灵枢启动', 'Not launched through YueLing Relay.'),
    ExternalInstanceRunning: t(
      '检测到外部直接运行的实例，未经过月玲灵枢；单实例复用会忽略月玲注入的环境变量和代理端口参数。',
      'An external instance is running outside Relay. Single-instance reuse ignores injected proxy variables and port arguments.',
    ),
    SingleInstanceReused: t(
      '疑似单实例复用旧窗口，当前连接不受保护（旧窗口会忽略新注入的端口和 --proxy-server 参数）。',
      'An existing window may have been reused. This connection is unprotected because the old window ignores new ports and --proxy-server.',
    ),
    UnguardedLaunchMode: t('本次启动未使用月玲的代理', 'Launch mode bypasses the managed bridge.'),
    CageDisabled: t('结界守卫未开启', 'Cage Guard is disabled.'),
    ExitNotVerified: t('出口尚未通过核验', 'Exit verification pending.'),
    ProbeUnavailable: t(
      'YL3023 · 未验证（出口信息源暂不可用）。新连接已暂停，已建立隧道的安全性无法保证。',
      'YL3023 · Unverified (exit information temporarily unavailable). New connections are paused. The safety of existing tunnels cannot be guaranteed.',
    ),
    SystemResumed: t('系统休眠唤醒，需重新核验出口', 'System resumed. Verify the exit again.'),
    NetworkChanged: t('网络变化，需重新核验出口', 'Network changed. Verify the exit again.'),
    BridgeStopped: t(
      '本地代理已停止或监听端口已变化；仍在运行的旧客户端可能继续请求旧端口并连接失败，请手动关闭后从月玲重启。',
      'Bridge stopped or listener port changed. Running clients may still target the old closed port; close and relaunch them from Relay.',
    ),
    CageTripped: t(
      '结界已熔断（端口仍在监听并拒绝新连接，返回 503/YL3020）；核验解锁后仍沿用原端口，无需重启客户端。',
      'Guard tripped (the port stays open and rejects new traffic with 503/YL3020). Rechecking and unlocking restores the same port without relaunching.',
    ),
  }
  return reasons[r]
}
const levels: Protection[] = ['Verified', 'Unverified', 'Tripped', 'Unprotected']
type BadgeLevel = Protection | 'ExitVerified'
export function globalLevel(c?: Cage, s?: Status): BadgeLevel | undefined {
  if (!c) return
  if (c.state === 'Tripped') return 'Tripped'
  if (!s) return
  if (!s.address || c.state === 'Disabled') return 'Unprotected'
  if (s.bindingState === 'Failed' || s.bindingState === 'Unbound') return 'Unverified'
  return c.state === 'Clear' ? 'ExitVerified' : 'Unverified'
}
export function ProtectionBadge({ t, level, count }: { t: T; level?: BadgeLevel; count?: number }) {
  const names = {
    ExitVerified: t('出口已核验', 'Exit verified'),
    Verified: t('已观察到通道流量', 'Channel traffic observed'),
    Unverified: t('未验证', 'Unverified'),
    Tripped: t('已熔断', 'Tripped'),
    Unprotected: t('不受保护', 'Unprotected'),
  }
  return (
    <span className={'tag protection ' + level}>
      <i />
      {level ? names[level] : t('未检测', 'Not checked')} {count}
    </span>
  )
}
export function ScopeNote({ t, legend = false }: { t: T; legend?: boolean }) {
  return (
    <div className="scope stack compact">
      {legend && (
        <div className="actions">
          {levels.map((x) => (
            <ProtectionBadge key={x} t={t} level={x} />
          ))}
          <small>
            {t('未验证可能源于共享桥、等待通道流量或出口信息源暂不可用。熔断会阻止桥接流量。', 'Unverified can mean a shared bridge, awaiting traffic or unavailable exit data. A trip blocks bridge traffic.')}
          </small>
        </div>
      )}
      <p>
        {t(
          '通道流量只说明本次启动后，专属通道在当前路由建立了新隧道。回环端口无法证明进程身份或保证所有请求都经过代理。部分桌面进程若绕过月玲直连系统代理或本机上游（如 127.0.0.1:7897），代表脱离月玲通道控制，但不等同于已证实公网 IP 泄漏。外部实例或旧窗口可能绕过代理，请保存工作，关闭旧窗口后从这里重启。',
          'Traffic means a new tunnel opened on the isolated channel and current route after launch. A loopback port cannot prove process identity or guarantee that all requests use the proxy. A desktop subprocess bypassing Relay to reach the system or local upstream proxy (such as 127.0.0.1:7897) is outside Relay control, which is not by itself proof of a public IP leak. For external or reused windows, save your work, close them and relaunch here.',
        )}
      </p>
    </div>
  )
}
export function Totals({ channels, t, open }: { channels: Channel[]; t: T; open: () => void }) {
  return (
    <section className="strip stack compact">
      <div className="row">
        <button className="link" onClick={open}>
          <ShieldCheck />
          {t('通道状态总览', 'Channel overview')}
        </button>
        <div className="actions">
          {levels.map((x) => (
            <ProtectionBadge
              key={x}
              t={t}
              level={x}
              count={channels.filter((c) => c.protection === x).length}
            />
          ))}
        </div>
      </div>
      <small>
        {channels.some((c) => c.externalInstanceDetected)
          ? t(
              '进程身份未证实。外部窗口不受保护，请保存工作，关闭旧窗口后从这里重启。',
              'Process identity unconfirmed. External windows are unprotected. Save, close them and relaunch here.',
            )
          : t(
              '通道流量不能证明进程身份，也不能保证所有请求都经过代理。',
              'Channel traffic cannot prove process identity or guarantee that all requests use the proxy.',
            )}
      </small>
    </section>
  )
}
export function defaults(i: Installation): ChannelConfig {
  return {
    appKey: i.appKey,
    displayName: i.displayName ?? i.vendor,
    vendor: i.vendor,
    isolateBridge: true,
    useGlobalRules: false,
    profileId: null,
    cageGuardEnabled: true,
  }
}
type Actions = Pick<PanelProps, 'run' | 't' | 'say'> & Pick<Live, 'reload' | 'cage'>
function LaneActions({
  appKey,
  locked,
  old,
  t,
  run,
  reload,
  say,
  cage,
}: Actions & { appKey: string; locked: boolean; old?: number }) {
  const act = (op: 'verifyNow' | 'panicTrip' | 'resetBreaker' | 'pinCurrent' | 'reconnectOld') =>
    run(async () => {
      try {
        const result = await rpc(`channels.${op}`, { appKey })
        say(
          'closed' in result
            ? t('已断开旧连接 ', 'Old tunnels closed ') + result.closed
            : op === 'panicTrip'
              ? t('已熔断', 'Tripped')
              : t('出口核验通过', 'Exit verified'),
        )
      } finally {
        await reload()
      }
    })
  return (
    <div className="actions">
      {locked ? (
        <button disabled={appKey !== 'global' && cage?.state === 'Tripped'} onClick={() => act('resetBreaker')}>
          {t('复检解锁', 'Recheck & unlock')}
        </button>
      ) : (
        <>
          <button onClick={() => act('verifyNow')}>{t('核验出口', 'Verify exit')}</button>
          <button onClick={() => act('pinCurrent')}>{t('核验并锁定基线', 'Verify & pin')}</button>
          <button className="urgent" onClick={() => act('panicTrip')}>
            <ShieldAlert />
            {t('紧急熔断', 'Trip guard')}
          </button>
        </>
      )}
      {old !== undefined && (
        <button disabled={!old} onClick={() => act('reconnectOld')}>
          {t('重连旧连接', 'Reconnect old')} · {old}
        </button>
      )}
    </div>
  )
}
export function Matrix(props: Live & PanelProps) {
  const { channels, t, cage, status } = props
  const rows = [
    {
      appKey: 'global',
      displayName: t('全局桥', 'Global bridge'),
      protection: globalLevel(cage, status),
      lastCheck: cage?.lastCheck,
      cageState: cage?.state,
      tripReason: cage?.tripReason,
    },
    ...channels,
  ]
  return (
    <section className="card stack">
      <h2>
        <Network />
        {t('通道结界', 'Channel protection')}
      </h2>
      <ScopeNote t={t} legend={channels.length > 0} />
      <p>
        {t(
          '下方是最近验证的 IP。验证会访问第三方 IP 服务，防裸连还会直连一次做对比。全局熔断后无法启动任何工具。',
          'IPs show the last check. Verification contacts third-party IP services and leak detection compares a direct connection. A global trip blocks all launches.',
        )}
      </p>
      {rows.map((row) => (
        <div className="line stack compact" key={row.appKey}>
          <div className="row">
            <h3>{row.displayName}</h3>
            <ProtectionBadge t={t} level={row.protection} />
            <small>
              {row.lastCheck
                ? [
                    row.lastCheck.exitIp,
                    row.lastCheck.countryCode,
                    row.lastCheck.region,
                    new Date(row.lastCheck.checkedAtUtc).toLocaleString(),
                  ]
                    .filter(Boolean)
                    .join(' · ')
                : t('未检测', 'Not checked')}
            </small>
          </div>
          {'protectionReason' in row && <small>{reason(t, row.protectionReason)}</small>}
          {row.cageState === 'Armed' && row.tripReason === 'ProbeUnavailable' &&
            (!('protectionReason' in row) || row.protectionReason !== 'ProbeUnavailable') && (
              <small role="alert">{reason(t, 'ProbeUnavailable')}</small>
            )}
          {(!('isolated' in row) || row.isolated) && (
            <LaneActions {...props} appKey={row.appKey} locked={row.cageState === 'Tripped'} />
          )}
        </div>
      ))}
    </section>
  )
}
type Workspace = Live &
  PanelProps & { scan?: Scan; launch: (cli: boolean, app: Installation, localProxyAuth?: boolean) => void; discover: () => Promise<void> }
export function Channels(props: Workspace) {
  return (
    <>
      {props.channels.map((c) => {
        const same = (v: { appKey: string }) => c.appKey.toLowerCase() === v.appKey.toLowerCase()
        const saved = props.config.settings.clientChannels.find(same)
        return (
          <Lane
            key={JSON.stringify([c.appKey, saved])}
            {...props}
            c={c}
            saved={saved}
            app={props.scan?.installations.find(same)}
          />
        )
      })}
    </>
  )
}
function Lane({
  c,
  app,
  saved,
  launch,
  discover,
  ...props
}: Workspace & { c: Channel; app?: Installation; saved?: ChannelConfig }) {
  const { run, update, t, say, reload, config } = props
  const [draft, set] = useState<ChannelConfig>(
    saved ?? {
      appKey: c.appKey,
      displayName: c.displayName,
      vendor: c.vendor,
      isolateBridge: false,
      profileId: null,
      useGlobalRules: false,
      cageGuardEnabled: true,
    },
  )
  const isolated = draft.isolateBridge
  const binding = {
    Unbound: t('未启动', 'Stopped'),
    Listening: t('待命就绪', 'Ready'),
    Bound: t('正在转发', 'Forwarding'),
    Degraded: t('代理异常', 'Proxy error'),
    Failed: t('启动失败', 'Start failed'),
  }
  const ready = app && (app.isCli || app.capabilities.supportsAliasLaunch || app.capabilities.supportsExeLaunch)
  const canLaunchWithAuth = c.isolated && app?.kind === 'GeminiCli' && app.executable.toLowerCase().endsWith('.cmd')
  const authNotice = t(
    '临时随机凭据仅写入本次受管子进程的代理环境变量，不写入全局系统环境、配置、日志或备份。同 Windows 账户下的其他代码仍可能读取进程环境，子进程也可能继续传递这些变量。',
    'Temporary random credentials go only into the proxy variables of this managed child process. They stay out of the global environment, settings, logs and backups. Other code running under the same Windows account may read the process environment. Child processes may pass these variables on.',
  )
  const save = (mode?: 'Graceful' | 'ReconnectOld') =>
    run(async () => {
      const result = mode
        ? await rpc('channels.activate', { appKey: c.appKey, profileId: draft.profileId, switchMode: mode })
        : await rpc('channels.save', draft)
      update(result.config)
      await reload()
      say(t('通道已保存', 'Channel saved') + ' · ' + result.status.effectiveProfileName)
    })
  const structural =
    !c.isolated ||
    !isolated ||
    saved?.useGlobalRules !== draft.useGlobalRules ||
    saved?.cageGuardEnabled !== draft.cageGuardEnabled
  return (
    <section className="card stack lane">
      <div className="row">
        <h2>
          <span className="tile">
            <Network />
          </span>
          {c.displayName}
          <small className="tag">{c.vendor}</small>
          <small>
            {!app
              ? t('未发现安装项', 'Installation missing')
              : app.isCli
                ? 'CLI'
                : app.packageFamilyName
                  ? 'MSIX'
                  : app.kind === 'Custom'
                    ? t('自定义', 'Custom')
                    : t('独立版', 'Standalone')}{' '}
            {app?.version}
          </small>
        </h2>
        <ProtectionBadge level={c.protection} t={t} />
      </div>
      <div className="actions">
        <span className={c.externalInstanceDetected ? 'tag warn' : 'tag'}>
          {c.externalInstanceDetected
            ? t('外部实例', 'External instance')
            : t('未检测到外部实例', 'No external instance detected')}
        </span>
        <p>
          {reason(t, c.protectionReason)} {c.lastErrorCode}
          {c.lastErrorCode === 'YL3022' && <span className="warn"> · {capacityError(t)}</span>}
          {c.cageState === 'Armed' && c.tripReason === 'ProbeUnavailable' &&
            c.protectionReason !== 'ProbeUnavailable' && reason(t, 'ProbeUnavailable')}
        </p>
      </div>
      <div className="actions">
        <span className="tag">
          {c.exitVerified ? t('出口已核验', 'Exit verified') : t('出口未核验', 'Exit unverified')}
        </span>
        <span className="tag">
          {!c.isolated
            ? t('共享流量无法归属', 'Shared traffic unattributable')
            : c.channelTrafficObserved
              ? t('已观察到新隧道', 'New tunnel observed')
              : t('未观察到新隧道', 'No new tunnel observed')}
        </span>
        <span className="tag warn">
          {c.localProxyAuthActive
            ? t('已启用本地临时认证', 'Temporary local authentication enabled')
            : t('本地认证未启用 · 同机进程可访问回环端口', 'Local authentication off · other local processes can reach the port')}
        </span>
        <span className="tag warn">
          {c.processIdentityConfirmed
            ? t('进程身份已证实', 'Process identity confirmed')
            : t('进程身份未证实', 'Process identity unconfirmed')}
        </span>
      </div>
      {c.localProxyAuthActive && <p className="warn">{authNotice}</p>}
      {c.staleListenerPort && c.launchedBridgeAddress && (
        <p role="alert" className="warn">
          {c.bridgeAddress && c.bridgeAddress !== c.launchedBridgeAddress
            ? t(
                `旧端口已失效：当前运行进程仍持有旧端口 ${c.launchedBridgeAddress}，通道新端口为 ${c.bridgeAddress}。月玲不会自动关闭你的应用，请保存工作并手动退出旧进程，再从月玲重新启动。`,
                `Stale port: the running client still targets old port ${c.launchedBridgeAddress} while the lane now listens on ${c.bridgeAddress}. Relay will not close your app; save your work, close it manually and relaunch here.`,
              )
            : c.isolated
              ? t(
                  `独立通道端口 ${c.launchedBridgeAddress} 已释放。仍在运行的受管进程访问该端口会被拒绝；月玲不会自动关闭它，请保存工作后手动关闭并从月玲重启。`,
                  `Isolated lane port ${c.launchedBridgeAddress} was released. The running client will receive connection refused on that port; save your work, close it manually and relaunch here.`,
                )
              : t(
                  `共享桥端口 ${c.launchedBridgeAddress} 已停止（其他独立通道不受影响）。依赖共享桥的旧进程需在重启共享桥后从月玲重新启动。`,
                  `Shared bridge port ${c.launchedBridgeAddress} stopped (isolated channels are unaffected). Relaunch clients that used the shared bridge after starting it again.`,
                )}
        </p>
      )}
      {c.explicitProxyArgSupported && (
        <small>
          {t(
            '桌面接管：从月玲启动该应用时会自动附加当前通道的 --proxy-server=http://127.0.0.1:<当前端口> 参数，不会写死端口，也不影响其他不兼容应用；如已有外部窗口，请先关闭再启动。',
            'Desktop takeover: launching this verified app from Relay passes --proxy-server=http://127.0.0.1:<current-port> for the live port without applying flags to incompatible apps. Close any existing window first.',
          )}
        </small>
      )}
      {c.explicitProxyArgSupported &&
        (c.effectiveGlobalRules ?? (!c.isolated || c.useGlobalRules)) &&
        (c.effectiveRulesCount ?? 0) > 0 && (
          <p className="warn">
            {t(
              '建议为 Antigravity Desktop 启用「独立专用通道」并关闭「沿用全局分流规则」（直走所选代理节点）。内置分流预设仅覆盖核心账号与 Cloud Code 域名，不含桌面启动字体/更新主机（play.googleapis.com、fonts.googleapis.com、fonts.gstatic.com 及版本相关更新域名），开启结界防直连时这些请求会按策略返回 YL3016。',
              'Recommended: enable a Dedicated channel for Antigravity Desktop with Global rules OFF (direct via selected proxy). Built-in split presets cover core account and Cloud Code hosts only and omit desktop bootstrap/font/updater hosts (play.googleapis.com, fonts.googleapis.com, fonts.gstatic.com, versioned updater hosts), which Cage anti-direct-leak rejects with YL3016.',
            )}
          </p>
        )}
      <div className="readings">
        <div>
          {c.isolated ? t('独立专用通道', 'Dedicated channel') : t('共享通道', 'Shared channel')} ·{' '}
          {binding[c.bindingState]}
          <b>{c.bridgeAddress ?? t('未监听', 'Not listening')}</b>
        </div>
        <div>
          {t('当前第 ' + c.generation + ' 批路由', 'Route batch ' + c.generation)}
          <b>{c.effectiveProfileName}</b>
          <small>
            {c.effectiveGlobalRules ?? (!c.isolated || c.useGlobalRules)
              ? t(
                  `沿用全局分流规则（${c.effectiveRulesCount ?? 0} 条启用）`,
                  `Global rules active (${c.effectiveRulesCount ?? 0} enabled)`,
                )
              : t('不套用全局分流规则（直走当前所选节点）', 'Dedicated node only (global rules off)')}
          </small>
        </div>
        <div>
          {t('活跃连接 / 旧连接', 'Active / old')}
          <b>
            {c.activeTunnels} / {c.oldGenerationTunnels}
          </b>
        </div>
      </div>
      <div className="fields line">
        <label className="checkline">
          <input
            type="checkbox"
            checked={isolated}
            onChange={(e) =>
              set({
                ...draft,
                isolateBridge: e.target.checked,
                ...(!e.target.checked && { profileId: null, cageGuardEnabled: true, useGlobalRules: false }),
              })
            }
          />
          {t('独立专用通道（互不干扰）', 'Dedicated channel (isolated)')}
        </label>
        <label>
          {t('专属出口', 'Dedicated route')}
          <select
            disabled={!isolated}
            value={draft.profileId ?? ''}
            onChange={(e) => set({ ...draft, profileId: e.target.value || null })}
          >
            <option value="">{t('跟随首页节点', 'Follow global')}</option>
            {config.settings.profiles.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
        </label>
        <label className="checkline">
          <input
            type="checkbox"
            disabled={!isolated}
            checked={!isolated || draft.useGlobalRules}
            onChange={(e) => set({ ...draft, useGlobalRules: e.target.checked })}
          />
          {t('沿用全局分流规则', 'Use global rules')}
        </label>
        <label className="checkline">
          <input
            type="checkbox"
            disabled={!isolated}
            checked={draft.cageGuardEnabled}
            onChange={(e) => set({ ...draft, cageGuardEnabled: e.target.checked })}
          />
          {t('启用结界守卫', 'Enable Cage Guard')}
        </label>
      </div>
      <p>
        {!isolated
          ? t(
              '共享通道使用首页节点、全局分流规则和全局保护。想单独设置，请勾选专用通道并保存。',
              'Shared bridges inherit global routing, rules and guard. Save isolation before switching routes or disabling global rules independently.',
            )
          : draft.useGlobalRules
            ? t(
                '当前通道启用全局分流规则。若规则含默认直连且结界开启防裸连，未匹配域名将返回 YL3016。修改后请先保存。',
                'Global split rules are enabled for this channel. With a Default -> Direct rule and Cage anti-direct leak on, unmatched domains return YL3016. Save changes first.',
              )
            : t(
                '当前通道仅走所选节点（即使跟随首页节点，也不套用全局分流规则）。修改后请先保存，切换只影响此通道。',
                'This isolated channel routes directly through its selected node without global split rules (even when following the global profile). Save changes first.',
              )}
      </p>
      {!structural && draft.profileId !== c.configuredProfileId && (
        <small>
          {t(
            '出口尚未切换。启动和核验仍使用上方生效出口。',
            'Route change pending. Launch and verification still use the effective route above.',
          )}
        </small>
      )}
      {!config.settings.cagePolicy.enabled && (
        <small className="warn">{t('全局守卫未开启', 'Global guard is off')}</small>
      )}
      {isolated !== c.isolated && (
        <small className="warn">
          {t('更换监听地址后需手动重启客户端。', 'Relaunch the client manually after the listener changes.')}
        </small>
      )}
      <div className="actions">
        <button className="primary" onClick={() => save()}>
          {t('保存通道', 'Save channel')}
        </button>
        <button disabled={structural} onClick={() => save('Graceful')}>
          {t('温和切换（不断对话）', 'Switch gently (keep chats)')}
        </button>
        <button disabled={structural} onClick={() => save('ReconnectOld')}>
          {t('立即生效（重连旧连接）', 'Switch now (reconnect)')}
        </button>
        {canLaunchWithAuth && (
          <button disabled={c.cageState === 'Tripped'} onClick={() => launch(true, app, true)}>
            {t('带临时认证启动 · 旧口令失效', 'Launch with temporary auth · revokes previous password')}
          </button>
        )}
        <button disabled={!ready || c.cageState === 'Tripped'} onClick={() => app && launch(app.isCli, app)}>
          <Rocket />
          {t('启动应用', 'Launch app')}
        </button>
      </div>
      {canLaunchWithAuth && !c.localProxyAuthActive && <p className="warn">{authNotice}</p>}
      {c.isolated && (
        <LaneActions
          {...props}
          appKey={c.appKey}
          locked={c.cageState === 'Tripped'}
          old={c.oldGenerationTunnels}
        />
      )}
      <details>
        <summary>{t('安装详情与管理', 'Installation & management')}</summary>
        <p>
          {app?.executable} {app?.appUserModelId} {app?.executionAlias} {app?.packageFamilyName}
        </p>
        <div className="actions">
          {saved && (
            <button
              onClick={() =>
                confirm(
                  t(
                    '改回共享通道并删除这份设置？现有专用连接将断开。',
                    'Delete this configuration and use the shared bridge? Dedicated connections will close.',
                  ),
                ) &&
                run(async () => {
                  update(await rpc('channels.delete', { appKey: c.appKey }))
                  await reload()
                })
              }
            >
              {t('删除通道配置', 'Delete configuration')}
            </button>
          )}
          {app?.kind === 'Custom' && (
            <button
              onClick={() =>
                run(async () => {
                  update(await rpc('discovery.removeCustom', { path: app.executable }))
                  await discover()
                })
              }
            >
              <Trash2 />
              {t('移除应用', 'Remove app')}
            </button>
          )}
        </div>
      </details>
    </section>
  )
}
