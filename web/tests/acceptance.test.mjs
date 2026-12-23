import { test, after } from 'node:test'
import assert from 'node:assert/strict'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { createServer } from 'vite'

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

const { initial } = await server.ssrLoadModule('/src/rpc.ts')
const { createPreview } = await server.ssrLoadModule('/src/preview.ts')
const { Channels } = await server.ssrLoadModule('/src/Channels.tsx')
const { Doctor } = await server.ssrLoadModule('/src/Doctor.tsx')
const { PurityReport } = await server.ssrLoadModule('/src/Purity.tsx')
const { UsagePage } = await server.ssrLoadModule('/src/Usage.tsx')

const zh = (a) => a
const en = (_, b) => b
const render = (component, props) => renderToStaticMarkup(createElement(component, props))

test('isolated channel UI shows effective rule status, stale port warning, and explicit desktop proxy note', () => {
  const call = createPreview(initial)
  const config = call('settings.get')
  const agApp = {
    appKey: 'c:\\local\\programs\\antigravity\\antigravity.exe',
    vendor: 'Antigravity',
    displayName: 'Antigravity Desktop',
    kind: 'StandaloneExe',
    isCli: false,
    executable: 'C:\\Local\\Programs\\Antigravity\\Antigravity.exe',
    capabilities: { supportsAliasLaunch: false, supportsExeLaunch: true },
  }
  const channel = {
    appKey: agApp.appKey,
    displayName: agApp.displayName,
    vendor: 'Antigravity',
    isolated: true,
    configuredProfileId: null,
    useGlobalRules: false,
    effectiveProfileId: 'tokyo',
    effectiveProfileName: 'Tokyo Edge',
    effectiveProtocol: 'Https',
    bridgeAddress: '127.0.0.1:51232',
    bindingState: 'Listening',
    generation: 2,
    activeTunnels: 0,
    oldGenerationTunnels: 0,
    totalConnections: 0,
    establishedTunnels: 0,
    localProxyAuthActive: false,
    bytesSent: 0,
    bytesReceived: 0,
    lastErrorCode: null,
    protection: 'Unverified',
    protectionReason: 'BridgeStopped',
    exitVerified: true,
    channelTrafficObserved: false,
    processIdentityConfirmed: false,
    cageState: 'Clear',
    tripReason: 'None',
    lastCheck: null,
    managedRunning: true,
    externalInstanceDetected: false,
    managedPid: 4200,
    lastLaunchedAtUtc: new Date().toISOString(),
    effectiveRulesCount: 0,
    effectiveGlobalRules: false,
    launchedBridgeAddress: '127.0.0.1:51196',
    staleListenerPort: true,
    explicitProxyArgSupported: true,
  }
  for (const t of [zh, en]) {
    const html = render(Channels, {
      t,
      config,
      channels: [channel],
      scan: { installations: [agApp], cliConfigExists: false, legacyConfigExists: false },
      status: call('bridge.status'),
      cage: call('cage.status'),
    })
    assert.match(html, t(/不套用全局分流规则/, /Dedicated node only/))
    assert.match(html, /127\.0\.0\.1:51196/)
    assert.match(html, /127\.0\.0\.1:51232/)
    assert.match(html, /--proxy-server=http:\/\/127\.0\.0\.1:/)
    assert.match(html, t(/不会自动关闭你的应用/, /will not close your app/))

    // When Antigravity Desktop inherits global rules, UI warns about desktop bootstrap/updater hosts.
    const withGlobalHtml = render(Channels, {
      t,
      config,
      channels: [{ ...channel, useGlobalRules: true, effectiveGlobalRules: true, effectiveRulesCount: 18 }],
      scan: { installations: [agApp], cliConfigExists: false, legacyConfigExists: false },
      status: call('bridge.status'),
      cage: call('cage.status'),
    })
    assert.match(withGlobalHtml, t(/关闭「沿用全局分流规则」/, /Global rules OFF/))
    assert.match(withGlobalHtml, /play\.googleapis\.com/)
  }
})

test('preview rule supplement adds missing exact domains and blocks port-priority conflicts or 2048 limit', () => {
  const call = createPreview(initial)
  // Seed legacy split rules missing exact domains.
  call('rules.save', {
    id: 'r-ag',
    name: 'cloudcode',
    enabled: true,
    priority: 10,
    matchType: 'DomainSuffix',
    pattern: 'cloudcode-pa.googleapis.com',
    action: 'Profile',
    targetId: 'tokyo',
  })
  call('rules.save', {
    id: 'r-cur',
    name: 'cursor',
    enabled: true,
    priority: 20,
    matchType: 'DomainSuffix',
    pattern: 'cursor.sh',
    action: 'Profile',
    targetId: 'tokyo',
  })
  call('rules.save', {
    id: 'r-def',
    name: 'Direct',
    enabled: true,
    priority: 10000,
    matchType: 'Default',
    pattern: '',
    action: 'Direct',
    targetId: null,
  })
  const preview = call('rules.previewSupplement')
  assert.equal(preview.canApply, true)
  assert.equal(preview.additions.length, 4)
  call('rules.applySupplement')
  assert.equal(call('rules.previewSupplement').additions.length, 0)

  // Tight port Reject conflict before Default blocks auto-apply.
  const tight = createPreview(initial)
  for (const r of [...tight('rules.list')]) tight('rules.delete', { id: r.id })
  tight('rules.save', { id: 'a1', name: 'ag', enabled: true, priority: 1, matchType: 'DomainSuffix', pattern: 'cloudcode-pa.googleapis.com', action: 'Profile', targetId: 'tokyo' })
  tight('rules.save', { id: 'p8443', name: 'Block 8443', enabled: true, priority: 2, matchType: 'Port', pattern: '8443', action: 'Reject', targetId: null })
  tight('rules.save', { id: 'def', name: 'Direct', enabled: true, priority: 3, matchType: 'Default', pattern: '', action: 'Direct', targetId: null })
  const conflict = tight('rules.previewSupplement')
  assert.equal(conflict.canApply, false)
  assert.equal(conflict.additions.length, 0)
  assert.ok(conflict.conflicts.length > 0)
  assert.throws(() => tight('rules.applySupplement'), /YL1001/)

  // Same-priority Port 8443 Reject placed ahead of Default @ 10 also blocks unsafe insertion.
  const samePrio = createPreview(initial)
  for (const r of [...samePrio('rules.list')]) samePrio('rules.delete', { id: r.id })
  samePrio('rules.save', { id: 'a1', name: 'ag', enabled: true, priority: 1, matchType: 'DomainSuffix', pattern: 'cloudcode-pa.googleapis.com', action: 'Profile', targetId: 'tokyo' })
  samePrio('rules.save', { id: 'p8443', name: 'Block 8443', enabled: true, priority: 10, matchType: 'Port', pattern: '8443', action: 'Reject', targetId: null })
  samePrio('rules.save', { id: 'def', name: 'Direct', enabled: true, priority: 10, matchType: 'Default', pattern: '', action: 'Direct', targetId: null })
  const sameConflict = samePrio('rules.previewSupplement')
  assert.equal(sameConflict.canApply, false)
  assert.equal(sameConflict.additions.length, 0)
  assert.ok(sameConflict.conflicts.length > 0)
  assert.throws(() => samePrio('rules.applySupplement'), /YL1001/)

  // 2048-rule capacity limit blocks auto-apply cleanly.
  const full = createPreview(initial)
  for (const r of [...full('rules.list')]) full('rules.delete', { id: r.id })
  full('rules.save', { id: 'a1', name: 'ag', enabled: true, priority: 1, matchType: 'DomainSuffix', pattern: 'cloudcode-pa.googleapis.com', action: 'Profile', targetId: 'tokyo' })
  for (let i = 0; i < 2046; i++) {
    full('rules.save', { id: `f-${i}`, name: `h${i}`, enabled: true, priority: 2 + i, matchType: 'ExactDomain', pattern: `h${i}.example`, action: 'Profile', targetId: 'tokyo' })
  }
  full('rules.save', { id: 'def', name: 'Direct', enabled: true, priority: 10000, matchType: 'Default', pattern: '', action: 'Direct', targetId: null })
  const over = full('rules.previewSupplement')
  assert.equal(over.canApply, false)
  assert.equal(over.exceedsRuleLimit, true)
  assert.equal(over.additions.length, 0)
  assert.throws(() => full('rules.applySupplement'), /YL1001/)
})

test('vendor exclusion hides excluded vendors in Doctor, Purity, and Usage without touching excluded sources', () => {
  const call = createPreview(initial)
  const updated = call('settings.update', { excludedVendors: ['Cursor'] })
  assert.deepEqual(updated.settings.excludedVendors, ['Cursor'])

  // Doctor with Cursor excluded omits Cursor card and rejects explicit Cursor request.
  const docReport = call('diagnostics.run', { id: 'tokyo', vendor: 'Gemini', excludedVendors: ['Cursor'] })
  assert.deepEqual(docReport.excludedVendors, ['Cursor'])
  assert.equal(docReport.vendorSummaries.length, 1)
  assert.equal(docReport.vendorSummaries[0].vendor, 'Gemini')
  assert.throws(() => call('diagnostics.run', { id: 'tokyo', vendor: 'Cursor' }), /YL1001/)

  // Usage marks excluded Codex source as Excluded without returning fabricated zeros.
  call('settings.update', { excludedVendors: ['Codex', 'Cursor'] })
  const usage = call('usage.scan')
  assert.equal(usage.codexStatus.availability, 'Excluded')
  assert.equal(usage.codexStatus.filesScanned, 0)

  // Synthetic Purity report with Cursor excluded renders exclusion notice and omits excluded service.
  const syntheticPurity = {
    profileId: 'tokyo',
    profileName: 'Tokyo Edge',
    appKey: null,
    exitIp: '198.51.100.24',
    countryCode: 'JP',
    countryName: 'Japan',
    region: 'Tokyo',
    city: 'Chiyoda',
    asn: 'AS64496',
    organization: 'Demo Fiber',
    networkType: 'Residential',
    isResidential: true,
    isHosting: false,
    isProxyOrVpn: false,
    isTor: false,
    isAbuser: false,
    riskScore: 8,
    purityScore: 92,
    grade: 'Clean',
    providerSource: 'IPPure',
    hasDeepIntel: false,
    cloudflareExitIp: '198.51.100.24',
    cloudflareLoc: 'JP',
    cloudflareColo: 'NRT',
    routeConsistent: true,
    services: [
      {
        vendor: 'Gemini',
        displayName: 'Gemini',
        state: 'Available',
        httpStatus: 404,
        edgeLoc: null,
        edgeColo: null,
        latencyMs: 80,
        summary: 'Reachable',
      },
      {
        vendor: 'Antigravity',
        displayName: 'Antigravity',
        state: 'Available',
        httpStatus: 200,
        edgeLoc: null,
        edgeColo: null,
        latencyMs: 95,
        summary: 'Reachable',
      },
    ],
    checkedAtUtc: new Date().toISOString(),
    error: null,
    disclaimer: 'Estimate only.',
    excludedVendors: ['Cursor'],
  }

  for (const t of [zh, en]) {
    const docHtml = render(Doctor, {
      t,
      config: updated,
      channels: [],
      report: docReport,
      start: () => {},
    })
    assert.match(docHtml, t(/已排除厂商（未探测）/, /Excluded \(not probed\)/))
    assert.match(docHtml, /Cursor/)

    const purityHtml = render(PurityReport, { t, report: syntheticPurity })
    assert.match(purityHtml, t(/已按厂商排除（未发起任何网络探测）/, /Excluded by vendor filter/))
    assert.match(purityHtml, /Gemini/)
    assert.match(purityHtml, /Antigravity/)

    const usageHtml = render(UsagePage, {
      t,
      config: call('settings.get'),
      data: usage,
      refresh: async () => {},
    })
    assert.match(usageHtml, t(/已排除（未扫描）/, /Excluded \(not scanned\)/))
  }
})
