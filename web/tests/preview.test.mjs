import { test, after } from 'node:test'
import assert from 'node:assert/strict'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'

// Vite transforms the same TSX as the app. Middleware mode opens no HTTP listener.
globalThis.window = {}
const server = await createServer({
  configFile: false,
  esbuild: { jsx: 'automatic' },
  server: { middlewareMode: true, hmr: false, ws: false, watch: null },
  optimizeDeps: { noDiscovery: true },
})
after(async () => {
  await server.close()
  delete globalThis.window
})
const { initial, rpc } = await server.ssrLoadModule('/src/rpc.ts')
const { createPreview } = await server.ssrLoadModule('/src/preview.ts')
const { Summary, UsagePage } = await server.ssrLoadModule('/src/Usage.tsx')
const { Doctor } = await server.ssrLoadModule('/src/Doctor.tsx')
const { Channels, Matrix } = await server.ssrLoadModule('/src/Channels.tsx')
const { Onboarding } = await server.ssrLoadModule('/src/Onboarding.tsx')
const { Navigation } = await server.ssrLoadModule('/src/Navigation.tsx')
const { Console } = await server.ssrLoadModule('/src/main.tsx')
const { Purity, PurityReport } = await server.ssrLoadModule('/src/Purity.tsx')
const { Meter } = await server.ssrLoadModule('/src/Usage.tsx')
const { UpdateCard } = await server.ssrLoadModule('/src/Maintenance.tsx')

const zh = (a) => a,
  en = (_, b) => b
const render = (component, props) => renderToStaticMarkup(createElement(component, props))

test('bootstrap, partial preferences, discovery and external launch boundary', async () => {
  const init = await rpc('system.getBootstrap')
  assert.equal(init.version, '2.2.1')
  const updated = await rpc('settings.update', { onboardingCompleted: true })
  assert.equal(updated.settings.uiPreferences.language, 'zh-CN')
  assert.equal(updated.settings.uiPreferences.onboardingCompleted, true)
  const { installations } = await rpc('discovery.scan')
  assert.equal(installations.length, 5)
  const app = installations.find((a) => a.vendor === 'Antigravity')
  const result = await rpc('launch.start', { target: app.executable, mode: 'BridgeProxy' })
  assert.equal(result.externalInstanceDetected, true)
  assert.equal(result.protection, 'Unprotected')
})
test('preview separates exit, isolated traffic and identity in both languages', () => {
  const call = createPreview(initial)
  const channels = call('channels.list')
  const observed = channels.find((c) => c.protection === 'Verified')
  assert.equal(observed.exitVerified, true)
  assert.equal(observed.channelTrafficObserved, true)
  assert.ok(observed.establishedTunnels > 0)
  assert.ok(channels.every((c) => c.processIdentityConfirmed === false))
  for (const reason of ['SharedBridge', 'AwaitingTraffic']) {
    const c = channels.find((c) => c.protectionReason === reason)
    assert.equal(c.protection, 'Unverified')
    assert.equal(c.exitVerified, true)
    assert.equal(c.channelTrafficObserved, false)
  }
  assert.ok(channels.some((c) => c.protection === 'Unprotected'))
  const pending = channels.find((c) => c.protectionReason === 'NetworkChanged')
  assert.equal(pending.exitVerified, false)
  assert.equal(pending.channelTrafficObserved, true)
  assert.equal(pending.protection, 'Unverified')
  assert.equal(call('bridge.status').currentGenerationEstablishedTunnels, 1)
  const idle = channels.find((c) => c.protectionReason === 'AwaitingTraffic')
  assert.equal(idle.establishedTunnels, 0)
  const shared = channels.find((c) => c.protectionReason === 'SharedBridge')
  assert.ok(shared.establishedTunnels > 0)
  call('channels.panicTrip', { appKey: observed.appKey })
  const tripped = call('channels.list')
  for (const t of [zh, en]) {
    const props = { channels, t, config: call('settings.get'), scan: call('discovery.scan'),
      cage: call('cage.status'), status: call('bridge.status') }
    const html = render(Channels, props)
    assert.match(html, t(/已观察到通道流量/, /Channel traffic observed/))
    assert.match(html, t(/共享桥无法区分具体应用流量/, /Shared bridge cannot attribute traffic/))
    assert.match(html, t(/等待观察到本次启动的新建隧道/, /awaiting new established traffic/))
    assert.match(html, t(/绕过代理直连/, /bypasses the proxy/))
    assert.match(html, t(/进程身份未证实/, /Process identity unconfirmed/))
    assert.match(html, t(/所有请求/, /all requests/))
    assert.match(html, t(/不受保护/, /Unprotected/))
    assert.match(render(Channels, { ...props, channels: tripped }), t(/已熔断/, /Tripped/))
    const matrix = render(Matrix, { ...props, channels: [] })
    assert.match(matrix, t(/出口已核验/, /Exit verified/))
    assert.doesNotMatch(matrix, /已观察到通道流量|Channel traffic observed/)
  }
})
test('local authentication and process identity remain separate in both languages', () => {
  const call = createPreview(initial)
  const channels = call('channels.list')
  assert.equal(call('bridge.status').localProxyAuthActive, false)
  assert.ok(channels.every(c => c.localProxyAuthActive === false))
  assert.throws(() => call('launch.startCli', { localProxyAuth: true }), /YL3024/)
  for (const t of [zh, en]) {
    const props = { t, config: call('settings.get'), status: call('bridge.status'), cage: call('cage.status') }
    const html = render(Channels, { ...props, channels: channels.map((c, i) => ({ ...c, localProxyAuthActive: i === 0 })) })
    assert.match(html, t(/已启用本地临时认证/, /Temporary local authentication enabled/))
    assert.match(html, t(/本地认证未启用/, /Local authentication off/))
    assert.match(html, t(/进程身份未证实/, /Process identity unconfirmed/))
    const channel = { ...channels[0], isolated: true }
    const scan = { installations: [{ appKey: channel.appKey, kind: 'GeminiCli', isCli: true, executable: 'gemini.cmd' }] }
    const before = render(Channels, { ...props, scan, channels: [channel] })
    assert.match(before, t(/带临时认证启动/, /Launch with temporary auth/))
    for (const view of [before, html]) {
      assert.match(view, t(/仅写入本次受管子进程的代理环境变量/, /only into the proxy variables of this managed child process/))
      assert.match(view, t(/不写入全局系统环境、配置、日志或备份/, /stay out of the global environment, settings, logs and backups/))
      assert.match(view, t(/同 Windows 账户下的其他代码仍可能读取进程环境/, /same Windows account may read the process environment/))
    }
  }
})
test('channel capacity refusal shows YL3022 and the reason in both languages', () => {
  const call = createPreview(initial)
  const channel = { ...call('channels.list')[0], lastErrorCode: 'YL3022' }
  for (const t of [zh, en]) {
    const html = render(Channels, {
      t, channels: [channel], config: call('settings.get'), status: call('bridge.status'), cage: call('cage.status'),
    })
    assert.match(html, /YL3022/)
    assert.match(html, t(/连接数已达上限，已拒绝新连接/, /Bridge capacity limit reached\. New connection rejected/))
  }
})
test('unavailable exit sources pause new connections without promising tunnel safety', () => {
  const call = createPreview(initial)
  assert.equal(call('settings.get').settings.cagePolicy.checkIntervalSeconds, 120)
  const cage = { ...call('cage.status'), state: 'Armed', tripReason: 'ProbeUnavailable' }
  const channel = { ...call('channels.list')[0], cageState: cage.state, tripReason: cage.tripReason,
    protection: 'Unverified', protectionReason: cage.tripReason, exitVerified: false }
  for (const t of [zh, en]) {
    const props = { t, config: call('settings.get'), status: call('bridge.status'), cage }
    for (const html of [render(Matrix, { ...props, channels: [] }), render(Channels, { ...props, channels: [channel] })]) {
      assert.match(html, /YL3023/)
      assert.match(html, t(/未验证（出口信息源暂不可用）/, /Unverified \(exit information temporarily unavailable\)/))
      assert.match(html, t(/新连接已暂停/, /New connections are paused/))
      assert.match(html, t(/已建立隧道的安全性无法保证/, /safety of existing tunnels cannot be guaranteed/))
    }
  }
})
test('channel isolation, graceful switching, scoped close, reconnect, panic and reset', () => {
  const call = createPreview(initial)
  const [a, b] = call('channels.list')
  const appKey = a.appKey
  const shared = call('bridge.connections', { appKey: 'global' })
  const { id } = call('bridge.connections', { appKey }).active[0]
  assert.equal(call('bridge.closeConnection', { id, appKey: b.appKey }).closed, false)
  assert.equal(call('bridge.closeConnection', { id, appKey }).closed, true)
  const result = call('channels.activate', { appKey, profileId: 'sg', switchMode: 'Graceful' })
  assert.equal(result.status.effectiveProfileName, 'Singapore Low-Latency')
  assert.equal(call('channels.reconnectOld', { appKey }).closed, 1)
  assert.deepEqual(call('bridge.connections', { appKey: 'global' }), shared)
  call('channels.panicTrip', { appKey })
  assert.equal(call('channels.list')[0].protection, 'Tripped')
  assert.equal(call('channels.list')[0].exitVerified, false)
  assert.equal(call('channels.list')[0].processIdentityConfirmed, false)
  assert.equal(call('channels.list')[1].protection, b.protection)
  call('channels.resetBreaker', { appKey })
  const reset = call('channels.list')[0]
  assert.equal(reset.protection, 'Unverified')
  assert.equal(reset.protectionReason, 'AwaitingTraffic')
  assert.equal(reset.exitVerified, true)
  assert.equal(reset.channelTrafficObserved, false)
  call('channels.delete', { appKey })
  assert.equal(call('channels.list')[0].isolated, false)
  call('channels.save', { ...initialChannel(a), profileId: null })
  assert.equal(call('channels.list')[0].isolated, true)
})
function initialChannel({ appKey, vendor, displayName }) {
  return { appKey, vendor, displayName, isolateBridge: true, cageGuardEnabled: true, useGlobalRules: false }
}
test('clean setup, isolated channel, local import, handshake, launch and completion', () => {
  const call = createPreview(initial, true)
  const { config } = call('system.getBootstrap')
  assert.equal(config.settings.profiles.length, 1)
  assert.equal(config.settings.uiPreferences.onboardingCompleted, false)
  const app = call('discovery.scan').installations[0]
  const channel = initialChannel(app)
  assert.throws(
    () => call('channels.save', { ...channel, isolateBridge: false, cageGuardEnabled: false }),
    /YL1001/,
  )
  call('channels.save', { ...channel, profileId: null })
  const node = call('profiles.scanLocal')[0]
  const id = 'preview'
  call('profiles.save', {
    id,
    name: node.clientHint,
    protocol: node.suggestedProtocol,
    host: node.host,
    port: node.port,
    notes: '',
  })
  call('profiles.activate', { id, switchMode: 'Graceful' })
  assert.ok(call('profiles.testHandshake', { id }).success)
  call('cage.updatePolicy', { ...config.settings.cagePolicy, enabled: true })
  call('settings.update', { onboardingCompleted: true })
  assert.equal(call('settings.get').settings.uiPreferences.onboardingCompleted, true)
  const outcome = call('launch.start', { mode: 'BridgeProxy', target: app.appUserModelId })
  assert.equal(outcome.protection, 'Verified')
  assert.equal(call('channels.list')[0].establishedTunnels, 1)
  assert.equal(call('channels.list')[0].channelTrafficObserved, true)
  assert.equal(call('bridge.connections', { appKey: app.appKey }).activeCount, 1)
  assert.equal(call('bridge.connections', { appKey: 'global' }).activeCount, 0)
})
test('vendor and lane targeting, all nine steps, bilingual component output', () => {
  const call = createPreview(initial),
    channels = call('channels.list')
  const config = call('settings.get'),
    scan = call('discovery.scan')
  const report = call('diagnostics.run', { appKey: channels[1].appKey, id: 'direct', vendor: 'All' })
  assert.equal(report.profileId, 'sg')
  assert.equal(report.vendorSummaries.length, 5)
  assert.ok(report.endpoints.every((e) => e.steps.length === 9))
  assert.equal(call('diagnostics.run', { id: 'tokyo', vendor: 'Gemini' }).vendorSummaries.length, 1)
  for (const t of [zh, en]) {
    const props = {
      config,
      channels,
      t,
      scan,
      report,
      cage: call('cage.status'),
      status: call('bridge.status'),
    }
    assert.match(render(Doctor, props), /ProxyAuth/)
    assert.match(render(Doctor, props), /HTTP 429/)
    assert.match(render(Channels, props), t(/外部实例/, /External instance/))
    assert.match(render(Matrix, props), t(/全局桥/, /Global bridge/))
    assert.match(render(Onboarding, props), t(/欢迎来到月玲灵枢/, /Welcome to YueLing Relay/))
  }
})
test('missing, failed and empty scans never masquerade as measured usage', () => {
  const call = createPreview(initial),
    config = call('settings.get'),
    data = call('usage.scan')
  for (const t of [zh, en]) {
    for (const availability of ['DirectoryMissing', 'Unavailable', 'NoRecords']) {
      data.codexStatus.availability = availability
      const expected =
        availability === 'NoRecords'
          ? t(/0（近 30 天无记录）/, /0 \(no records in 30 days\)/)
          : t(/未知/, /Unknown/)
      for (const component of [Summary, UsagePage])
        assert.match(render(component, { config, data, t }), expected)
    }
    const html = render(UsagePage, { config, data, t })
    assert.match(html, t(/未识别模型/, /Unrecognized model/))
    assert.doesNotMatch(html, /unrecognized-model/)
    assert.match(html, t(/未收录单价/, /Price unavailable/))
    assert.doesNotMatch(html, /USD 0\.0000/)
  }
})
test('lifecycle and FX affect forecasts, unknown currencies excluded', () => {
  const call = createPreview(initial)
  const forecast = () => call('usage.scan').forecast
  const prior = forecast()
  assert.equal((prior.nextMonthProjectedSpend - prior.currentMonthlyEquivalent).toFixed(2), '10.00')
  call('subscriptions.setLifecycle', { id: 'plus', lifecycleState: 'Paused' })
  assert.equal(forecast().pausedCount, prior.pausedCount + 1)
  call('settings.update', { budgetCurrency: 'CNY' })
  assert.equal(forecast().baseCurrency, 'CNY')
  const plan = call('usage.scan').subscriptions[0].plan
  call('subscriptions.save', { ...plan, id: 'demo', currency: 'XYZ', lifecycleState: 'Active', pausedAt: null })
  assert.equal(forecast().hasUnconvertedCurrencies, true)
})
test('backup preview, single-use import and rollback restore previous settings', () => {
  const call = createPreview(initial)
  const { token, needsCredentialReentry } = call('config.importPreview')
  assert.ok(needsCredentialReentry)
  call('settings.update', { budgetCurrency: 'JPY' })
  const { rollbackBackupFile } = call('config.importApply', { token })
  assert.throws(() => call('config.importApply', { token }), /YL4102/)
  assert.equal(call('usage.scan').forecast.baseCurrency, 'USD')
  call('config.restoreBackup', { fileName: rollbackBackupFile })
  assert.equal(call('usage.scan').forecast.baseCurrency, 'JPY')
})

test('four main destinations, six collapsed tools and bilingual quick launch', () => {
  for (const t of [zh, en]) {
    const startConfig = structuredClone(initial)
    startConfig.settings.uiPreferences.language = t('zh-CN', 'en-US')
    const home = render(Console, { startConfig })
    const nav = home.split('<nav>')[1].split('</nav>')[0]
    assert.equal(nav.split('class="more"')[0].match(/<button /g).length, 5)
    assert.equal(nav.split('id="advanced"')[1].match(/<button /g).length, 6)
    assert.match(nav, /aria-expanded="false"/)
    assert.match(
      nav,
      t(
        /首页 · 一键启动.*代理与 IP 检测.*额度与订阅.*结界守卫/,
        /Home · One-click launch.*Proxies &amp; IP checks.*Quota &amp; subscriptions.*Cage Guard/,
      ),
    )
    assert.match(home, t(/走代理启动（推荐）/, /Use proxy \(recommended\)/))
    assert.match(home, t(/仅该工具走代理，不改系统代理/, /Only this tool uses the proxy/))
    assert.match(home, /Clash \/ v2rayN/)
    assert.match(home, t(/尚无额度快照/, /No quota snapshot/))
    assert.match(home, t(/预览模式（模拟数据）/, /Preview mode \(simulated data\)/))
    const advanced = render(Navigation, { page: 5, t, version: '2.2.0', latest: '2.3.0' })
    assert.match(advanced, /aria-expanded="true"/)
    assert.match(advanced, t(/aria-current="page".*设置与更新/, /aria-current="page".*Settings &amp; updates/))
    assert.match(advanced, /v2.3.0/)
  }
})

test('purity targets, nullable intelligence and service reachability', () => {
  const call = createPreview(initial)
  const report = call('purity.check')
  assert.equal(report.exitIp, '198.51.100.24')
  assert.equal(report.purityScore, 92)
  assert.equal(report.routeConsistent, true)
  assert.equal(report.isTor, null)
  assert.deepEqual(
    report.services.map((s) => s.vendor),
    ['Claude', 'Codex', 'Gemini', 'Antigravity', 'Cursor'],
  )
  const channels = call('channels.list')
  const sg = call('purity.check', { appKey: channels[1].appKey, profileId: 'tokyo' })
  assert.equal(sg.exitIp, '203.0.113.18')
  assert.equal(sg.routeConsistent, false)
  assert.equal(call('purity.check', { profileId: 'sg' }).profileId, 'sg')
  assert.equal(call('settings.get').settings.activeProfileId, 'tokyo')
  for (const t of [zh, en]) {
    const html = render(Purity, { t, channels, config: call('settings.get'), reports: [report] })
    assert.match(html, t(/服务条款及地区、账户政策/, /terms of service and regional and account policies/))
    assert.match(html, t(/不读登录凭据、不消耗模型额度/, /no login credentials, use no model quota/))
    assert.match(html, t(/数据来源.*IPPure/, /Source.*IPPure/))
    assert.match(html, t(/低风险/, /Low risk/))
    assert.match(html, t(/401 = 已通达鉴权入口/, /401 = sign-in endpoint reached/))
    assert.match(html, t(/限流 429/, /Rate limited 429/))
    assert.match(html, t(/出口一致/, /Exits match/))
    assert.match(render(PurityReport, { report: sg, t }), t(/请检查分流/, /Exits differ/))
    const unknown = render(PurityReport, {
      report: {
        ...report,
        grade: 'Unknown',
        purityScore: null,
        routeConsistent: null,
        error: 'ExitIntelUnavailable',
      },
      t,
    })
    assert.match(unknown, t(/暂无法评分/, /No score/))
    assert.match(unknown, t(/暂无法对照/, /Comparison unavailable/))
    assert.match(unknown, /Cursor/)
  }
})

test('optional key is never returned, rendered or restored by backup', () => {
  const call = createPreview(initial),
    apiKey = crypto.randomUUID()
  assert.throws(() => call('purity.setApiKey', { apiKey: ' ' }), /YL1001/)
  const config = call('purity.setApiKey', { apiKey })
  assert.equal(config.settings.hasIpPurityApiKey, true)
  const report = call('purity.check')
  assert.equal(report.hasDeepIntel, true)
  assert.equal(report.isTor, false)
  const html = render(Purity, { t: zh, config, channels: call('channels.list'), reports: [report] })
  assert.match(html, /type="password"/)
  assert.ok(!html.includes(apiKey))
  const { fileName } = call('config.exportBackup', { toBackupDir: true })
  assert.ok(
    !JSON.stringify([config, report, call('system.getBootstrap'), call('config.listBackups')]).includes(apiKey),
  )
  assert.equal(call('purity.setApiKey', { clear: true }).settings.hasIpPurityApiKey, false)
  call('purity.setApiKey', { apiKey })
  assert.equal(call('config.restoreBackup', { fileName }).config.settings.hasIpPurityApiKey, false)
})

test('meters show remaining fill, used labels, human reset time and threshold boundaries', () => {
  const data = createPreview(initial)('usage.scan')
  const config = initial
  for (const t of [zh, en]) {
    const html = render(UsagePage, { config, data, t })
    assert.match(html, t(/5 小时额度 · 剩余 63%/, /5h quota · 63% remaining/))
    assert.match(html, t(/已用 37% · 约 1 小时 59 分后重置/, /37% used · Resets in 1h 59m/))
    assert.match(html, t(/已用 18%/, /18% used/))
    assert.match(render(Summary, { t, data }), t(/7 天额度 · 剩余 82%/, /7d quota · 82% remaining/))
  }
  for (const [used, remaining, level] of [
    [-1, 100, 'full'],
    [59.9, 40.1, 'full'],
    [60, 40, 'low'],
    [84.9, 15.1, 'low'],
    [85, 15, 'low'],
    [85.1, 14.9, 'urgent'],
    [105, 0, 'urgent'],
  ]) {
    const html = render(Meter, { t: zh, rate: { usedPercent: used, windowMinutes: 300, resetsAt: null } })
    assert.ok(html.includes('value="' + remaining + '"'))
    assert.ok(html.includes('class="' + level + '"'))
    assert.match(html, /重置时间未知/)
  }
})

test('quota and ledger use the capture timestamp and remaining fills in both languages', () => {
  for (const t of [zh, en]) {
    const data = createPreview(initial)('usage.scan')
    const page = () => render(UsagePage, { data, t, config: initial })
    const plan = data.subscriptions[0]
    const cycleLeft = Math.round((100 - plan.progressPercent) * 10) / 10
    assert.ok(page().includes('value="' + cycleLeft + '" class="low"'))
    plan.progressPercent = 80
    plan.plan.monthlyTokenBudget = 5000000
    data.codex.thirtyDays.total = 4500000
    data.rateLimits.timestamp = '2026-01-01T12:34:56Z'
    for (const html of [page(), render(Summary, { data, t })]) {
      assert.match(html, t(/快照采集时间/, /Snapshot captured/))
      assert.ok(html.includes(new Date(data.rateLimits.timestamp).toLocaleString()))
      assert.match(html, t(/已用 37%/, /37% used/))
    }
    assert.match(page(), t(/订阅周期 · 剩余 20%.*value="20" class="low"/, /Billing cycle · 20% remaining.*value="20" class="low"/))
    assert.match(page(), t(/月预算.*剩余 10%.*value="10" class="urgent"/, /Monthly budget.*10% remaining.*value="10" class="urgent"/))
    data.codex.thirtyDays.total = 6000000
    assert.match(page(), t(/月预算[^<]*剩余 0% · 已用 120%/, /Monthly budget[^<]*0% remaining · 120% used/))
    data.codex.thirtyDays.total = 4500000
    data.codexStatus.availability = 'Unavailable'
    assert.doesNotMatch(page(), /63%|value="10" class="urgent"/)
    assert.match(page(), t(/月预算[^<]*未知/, /Monthly budget[^<]*Unknown/))
    assert.doesNotMatch(render(Summary, { data, t }), /<progress/)
  }
})

test('release preferences, startup snapshot, official metadata and bilingual asset actions', () => {
  const call = createPreview(initial)
  assert.equal(call('system.getBootstrap').update, null)
  const prefs = call('settings.get').settings.updatePreferences
  for (const [routeMode, mirrorPreset] of [
    ['ProxyFirst', 'GhFast'],
    ['DirectGitHub', 'GhProxy'],
    ['Mirror', 'Custom'],
  ]) {
    const next = {
      ...prefs,
      routeMode,
      mirrorPreset,
      autoCheckOnStartup: true,
      customMirrorPrefix: mirrorPreset === 'Custom' ? 'https://mirror.example/' : null,
    }
    const config = call('updates.savePreferences', next)
    assert.deepEqual(config.settings.updatePreferences, next)
    const result = call('updates.check')
    assert.equal(result.routeUsed, routeMode === 'ProxyFirst' ? 'ProxyBridge' : 'DirectGitHub')
    assert.deepEqual(call('system.getBootstrap').update, result)
    for (const t of [zh, en]) {
      const props = { result, t, currentVersion: '2.2.0', config, transfer: {} }
      const html = render(UpdateCard, props)
      assert.match(html, /v2.3.0/)
      assert.match(html, t(/标准安装版/, /Installed/))
      assert.match(html, /\.exe/)
      const portable = render(UpdateCard, {
        ...props,
        result: {
          ...result,
          isInstalledMode: false,
          installerAssetName: null,
          installerDownloadUrl: null,
          installerSizeBytes: null,
        },
      })
      assert.doesNotMatch(portable, /\.exe/)
      assert.match(portable, /\.zip/)
      assert.match(
        render(UpdateCard, { ...props, result: { ...result, error: 'YL4104' } }),
        t(/YL4104 · 更新包指纹核验失败/, /YL4104 · The fingerprint/),
      )
    }
  }
  assert.throws(
    () =>
      call('updates.savePreferences', {
        ...prefs,
        mirrorPreset: 'Custom',
        customMirrorPrefix: 'http://mirror.example/',
      }),
    /YL1001/,
  )
  assert.equal(call('system.checkUpdate', { routeMode: 'ProxyFirst' }).routeUsed, 'ProxyBridge')
})

test('download cancel, verification gate, installer and portable handoff', () => {
  const call = createPreview(initial)
  call('updates.savePreferences', {
    routeMode: 'Mirror',
    mirrorPreset: 'GhProxy',
    customMirrorPrefix: null,
    autoCheckOnStartup: false,
  })
  call('updates.check')
  const start = call('updates.download', { assetKind: 'Installer' })
  assert.equal(start.stage, 'Checking')
  assert.equal(call('updates.status').stage, 'Downloading')
  assert.equal(call('updates.cancel').stage, 'Cancelled')
  assert.equal(call('updates.status').stage, 'Cancelled')
  assert.throws(() => call('updates.apply', { silent: true }), /YL4104/)
  for (const assetKind of ['Portable', 'Installer']) {
    let status = call('updates.download', { assetKind })
    assert.equal(status.routeUsed, 'Mirror:gh-proxy.com')
    assert.equal(status.checksumSource, 'DirectGitHub')
    assert.equal(status.provenanceSource, 'DirectGitHub')
    assert.equal(status.provenanceVerified, false)
    let verified = false
    for (let i = 0; i < 20 && status.stage !== 'ReadyToInstall'; i++) {
      if (status.stage === 'Verifying') verified = true
      assert.throws(() => call('updates.apply'), /YL4104/)
      const next = call('updates.status')
      assert.ok(next.downloadedBytes >= status.downloadedBytes)
      status = next
    }
    assert.ok(verified)
    assert.equal(status.stage, 'ReadyToInstall')
    assert.equal(status.provenanceVerified, true)
    assert.equal(status.progressPercent, 100)
    assert.match(status.verifiedSha256, /^[a-f0-9]{64}$/)
    assert.equal(call('updates.apply', { silent: true }).launched, assetKind === 'Installer')
    if (assetKind === 'Portable') assert.equal(call('shell.openUpdatesDir'), true)
  }
})

test('progress, unknown lengths, verified actions and release safety in both languages', () => {
  const call = createPreview(initial)
  const result = call('updates.check')
  const config = call('settings.get')
  for (const t of [zh, en]) {
    const card = (status, active = false, release = result) =>
      render(UpdateCard, { t, config, result: release, currentVersion: '2.2.0', transfer: { status, active } })
    const missing = card(undefined, false, { ...result, checksumsDownloadUrl: null })
    assert.doesNotMatch(missing, /\.exe|\.zip/)
    for (const kind of ['Installer', 'Portable']) {
      call('updates.download', { assetKind: kind })
      let status = call('updates.status')
      const html = card(status, true)
      assert.match(html, /MiB\/s/)
      assert.match(html, t(/取消下载/, /Cancel download/))
      assert.doesNotMatch(card({ ...status, totalBytes: null }, true), /<progress[^>]+value=/)
      for (let i = 0; i < 15 && status.stage === 'Downloading'; i++) status = call('updates.status')
      assert.match(card(status, true), t(/正在核验 SHA-256/, /Verifying official SHA-256/))
      const completed = call('updates.status')
      const ready = card(completed)
      assert.match(ready, /Authenticode/)
      assert.match(ready, /SmartScreen/)
      assert.match(ready, t(/SLSA 构建来源证明已通过验证/, /SLSA build provenance verified/))
      assert.doesNotMatch(card({ ...completed, provenanceVerified: false }), /class="primary install"/)
      assert.match(ready, t(/SHA-256 指纹核验通过/, /SHA-256 verified/))
      if (kind === 'Installer') assert.match(ready, t(/立即安装并重启升级/, /Install and restart now/))
      else {
        assert.match(ready, t(/打开下载目录/, /Open download folder/))
        assert.doesNotMatch(ready, /class="primary install"/)
      }
    }
  }
})
