import { useEffect, useState } from 'react'
import { Activity, ArrowDown, ArrowUp, Cable, RefreshCw } from 'lucide-react'
import { rpc, type Connections, type Channel, type Status } from './rpc'

type Props = {
  status?: Status
  t: (zh: string, en: string) => string
  channels: Channel[]
  reconnect: (appKey?: string) => void
  close: (id: number, appKey: string) => void
}

function size(n: number) {
  const power = Math.min(4, Math.floor(Math.log(Math.max(1, n)) / Math.log(1024)))
  return (n / 1024 ** power).toFixed(power ? 1 : 0) + ' ' + ['B', 'KiB', 'MiB', 'GiB', 'TiB'][power]
}

export function MonitorPage({ status, t, reconnect, close, channels }: Props) {
  const [filter, choose] = useState('')
  const lane = (key: string) => channels.find((c) => c.isolated && c.appKey.toLowerCase() === key.toLowerCase())
  const [recent, select] = useState(false)
  const [snapshot, update] = useState<Connections>()
  const [error, fail] = useState('')
  useEffect(() => {
    let running = false,
      disposed = false
    async function refresh() {
      if (running) return
      running = true
      try {
        const next = await rpc('bridge.connections', { appKey: filter || undefined })
        if (!disposed) {
          update(next)
          fail('')
        }
      } catch (e) {
        if (!disposed) fail((e as Error).message)
      } finally {
        running = false
      }
    }
    void refresh()
    const timer = setInterval(refresh, 1500)
    return () => {
      disposed = true
      clearInterval(timer)
    }
  }, [filter, status?.address, status?.generation, status?.activeTunnels])
  const rows = recent ? snapshot?.recent : snapshot?.active
  const states = { Active: t('活跃', 'Active'), Closed: t('已关闭', 'Closed'), Failed: t('失败', 'Failed') }
  const old = snapshot?.oldGenerationCount
  return (
    <>
      <div className="row">
        <h1>{t('连接监控', 'Connections')}</h1>
        <select
          aria-label={t('筛选通道', 'Filter channels')}
          value={filter}
          onChange={(e) => {
            update(undefined)
            choose(e.target.value)
          }}
        >
          <option value="">{t('全部通道', 'All channels')}</option>
          <option value="global">{t('共享通道', 'Shared channel')}</option>
          {channels
            .filter((c) => c.isolated)
            .map((c) => (
              <option key={c.appKey} value={c.appKey}>
                {c.displayName}
              </option>
            ))}
        </select>
        <button disabled={!old} onClick={() => reconnect(filter || undefined)}>
          <RefreshCw />
          {t('重连旧连接', 'Reconnect old tunnels')}
        </button>
      </div>
      <section className="card kpis">
        <div>
          <small>{t('当前出口', 'Current route')}</small>
          <h2>
            {!filter
              ? t('全部通道', 'All channels')
              : filter === 'global'
                ? status?.activeProfileName
                : lane(filter)?.effectiveProfileName}
          </h2>
          {filter && (
            <span className="tag">
              {t(
                '当前第 ' + (snapshot?.currentGeneration ?? '—') + ' 批路由',
                'Route batch ' + (snapshot?.currentGeneration ?? '—'),
              )}
            </span>
          )}
        </div>
        <div>
          <small>{t('活跃连接', 'Active tunnels')}</small>
          <b className="good">{snapshot?.activeCount ?? '—'}</b>
        </div>
        <div>
          <small>{t('仍在使用上一个节点', 'On the previous node')}</small>
          <b className={old ? 'warn' : ''}>
            {old == null ? '—' : t(old + ' 条旧连接', old + ' older connections')}
          </b>
        </div>
        <div>
          <small>{t('累计流量', 'Total traffic')}</small>
          <h3 className="actions">
            <ArrowUp />
            {snapshot ? size(snapshot.totalBytesSent) : '—'}
          </h3>
          <h3 className="actions">
            <ArrowDown />
            {snapshot ? size(snapshot.totalBytesReceived) : '—'}
          </h3>
        </div>
      </section>
      <section className="card stack">
        <div className="row">
          <div className="actions">
            <button className={!recent ? 'selected' : ''} onClick={() => select(false)}>
              <Activity />
              {t('活跃连接', 'Active')}
            </button>
            <button className={recent ? 'selected' : ''} onClick={() => select(true)}>
              {t('最近记录', 'Recent')} · {snapshot?.recent.length ?? '—'}
            </button>
          </div>
          <small>{t('每 1.5 秒刷新', 'Refresh every 1.5 s')}</small>
        </div>
        {error && (
          <p className="warn">
            {error} · {t('读取失败', 'Read failed')}
          </p>
        )}
        <div className="scroll">
          <table>
            <thead>
              <tr>
                {[
                  t('所属通道', 'Channel'),
                  t('目标 / 协议', 'Target / Method'),
                  t('出口 / 批次', 'Route / batch'),
                  t('上行 / 下行', 'Sent / Received'),
                  t('持续时间', 'Duration'),
                  t('状态', 'Status'),
                ].map((h) => (
                  <th key={h}>{h}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows?.map((r) => {
                const current =
                  r.generation ===
                  (filter
                    ? snapshot?.currentGeneration
                    : r.appKey === 'global'
                      ? status?.generation
                      : lane(r.appKey)?.generation)
                const elapsed =
                  (r.endedAtUtc ? Date.parse(r.endedAtUtc) : Date.now()) - Date.parse(r.startedAtUtc)
                return (
                  <tr key={r.id}>
                    <td>
                      <span className="tag">
                        {r.appKey === 'global' ? t('共享通道', 'Shared channel') : r.appName}
                      </span>
                    </td>
                    <td>
                      {r.targetHost.includes(':') ? '[' + r.targetHost + ']' : r.targetHost}:{r.targetPort}
                      <br />
                      <small>{r.method}</small>
                    </td>
                    <td>
                      {r.profileName}
                      <br />
                      {r.ruleName && <small className="tag">{r.ruleName}</small>}
                      {r.groupName && <small className="tag">{r.groupName}</small>}
                      <span className={'tag ' + (current ? '' : 'warn')}>
                        #{r.generation} {current ? t('当前', 'Current') : t('旧出口', 'Old')}
                      </span>
                    </td>
                    <td>
                      ↑ {size(r.bytesSent)}
                      <br />↓ {size(r.bytesReceived)}
                    </td>
                    <td>{Math.max(0, elapsed / 1000).toFixed(1)} s</td>
                    <td className={r.errorCode ? 'warn' : ''}>
                      {states[r.state]} {r.errorCode}
                      {!recent && (
                        <button className="link" onClick={() => close(r.id, r.appKey)}>
                          {t('断开', 'Disconnect')}
                        </button>
                      )}
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
        {rows?.length === 0 && !error && (
          <div className="empty">
            <Cable />
            <h3>{recent ? t('暂无最近记录', 'No recent records') : t('暂无活跃连接', 'No active tunnels')}</h3>
            <p>
              {t(
                '通过本地桥的连接会显示在这里，最近记录保留 100 条。',
                'Bridge traffic appears here. The latest 100 records are kept.',
              )}
            </p>
          </div>
        )}
      </section>
    </>
  )
}
