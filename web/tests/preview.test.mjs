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
  server: { middlewareMode: true, hmr: false, watch: null },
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
const zh = (a) => a,
  en = (_, b) => b
const render = (component, props) => renderToStaticMarkup(createElement(component, props))

test('bootstrap, partial preferences, discovery and external launch boundary', async () => {
  const init = await rpc('system.getBootstrap')
  assert.equal(init.version, '2.1.0')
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
  assert.equal(call('channels.list')[1].protection, b.protection)
  call('channels.resetBreaker', { appKey })
  assert.equal(call('channels.list')[0].protection, 'Verified')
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
    const props = { config, channels, t, scan, report, cage: call('cage.status'), status: call('bridge.status') }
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
      for (const component of [Summary, UsagePage]) assert.match(render(component, { config, data, t }), expected)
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
