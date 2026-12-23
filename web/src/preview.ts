import { samplePurity, previewUpdates } from './previewWave'
import type {
  Config,
  Methods,
  Backup,
  Connection,
  Channel,
  ChannelConfig,
  Cage,
  Identity,
  Reason,
  Status,
  Plan,
  Draft,
  Policy,
  Prefs,
  Hotkeys,
  Rule,
  Group,
  Report,
} from './rpc'
import { today, demoPlans, scanUsage, shift } from './previewUsage'
import { version, installations, custom, diagnose, sampleChannels } from './previewData'
const keys = ['HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY'].map((key) => ({
  key,
  present: false,
  hash: null,
}))

const now = () => new Date().toISOString()
function check(sg = false): Identity {
  return {
    exitIp: sg ? '203.0.113.18' : '198.51.100.24',
    countryCode: sg ? 'SG' : 'JP',
    region: sg ? 'Singapore' : 'Tokyo',
    asn: 'AS64496',
    organization: 'Demo Edge',
    checkedAtUtc: now(),
    directLeak: false,
    directIp: '192.0.2.15',
  }
}
function guard(): Cage {
  return {
    state: 'Clear',
    tripReason: 'None',
    lastCheck: check(),
    baseline: check(),
    totalTrips: 0,
    lastTrippedAtUtc: null,
    consecutiveFailures: 0,
    recentEvents: [],
  }
}
export function createPreview(initial: Config, fresh = false) {
  const config = structuredClone(initial),
    s = config.settings
  const excludedList = () => s.excludedVendors ?? []
  const apps = () =>
    installations(s.customInstallations.includes(custom)).filter(
      (a) => a.vendor === 'Custom' || !excludedList().includes(a.vendor),
    )
  s.profiles.push(
    { id: 'tokyo', name: 'Tokyo Edge', protocol: 'Https', host: '198.51.100.24', port: 8443, notes: '' },
    {
      id: 'sg',
      name: 'Singapore Low-Latency',
      protocol: 'Socks5',
      host: '203.0.113.18',
      port: 1080,
      notes: '',
    },
    { id: 'local', name: 'Local Clash', protocol: 'Http', host: 'localhost', port: 7890, notes: '' },
  )
  s.activeProfileId = 'tokyo'
  s.cagePolicy.enabled = true
  s.subscriptions = demoPlans()
  s.clientChannels = apps().map((app, i) => ({
    appKey: app.appKey,
    vendor: app.vendor,
    displayName: app.displayName!,
    isolateBridge: sampleChannels[i]?.scenario !== 'shared',
    profileId: sampleChannels[i]?.profileId ?? null,
    useGlobalRules: false,
    cageGuardEnabled: true,
  }))
  // The setup URL exercises the same first-run gate as a clean installation.
  if (fresh) Object.assign(s, structuredClone(initial.settings))
  const global = guard()
  if (fresh) Object.assign(global, { state: 'Disabled', lastCheck: null, baseline: null })
  if (!fresh)
    for (const reason of ['SystemResumed', 'NetworkChanged'] as const)
      global.recentEvents.push({
        timestampUtc: new Date(Date.now() - (global.recentEvents.length + 1) * 3600000).toISOString(),
        reason,
        state: 'Armed',
        previousIp: '198.51.100.24',
        currentIp: null,
        countryCode: null,
        closedConnections: 0,
        summary: reason,
      })
  const guards = new Map([['global', global]])
  const generations = new Map<string, number>()
  const gen = (key: string) => generations.get(key) ?? 3
  let external: string | undefined
  const managed = new Map<string, { lane: string | null; generation: number; established: number; started: string }>()
  let online = !fresh
  const globalAddress = () => (online ? 'localhost:52160' : null)
  const active: Connection[] = [],
    recent: Connection[] = []
  const laneConfig = (key: string) => s.clientChannels.find((c) => c.appKey === key)
  const profile = (key: string) =>
    s.profiles.find((p) => p.id === (laneConfig(key)?.profileId ?? s.activeProfileId))!
  function lane(key: string) {
    if (!guards.has(key)) {
      if (!laneConfig(key)?.isolateBridge) throw Error('YL1001')
      const c = guard()
      c.lastCheck = c.baseline = check(profile(key).id === 'sg')
      if (!s.cagePolicy.enabled || !laneConfig(key)?.cageGuardEnabled) c.state = 'Disabled'
      guards.set(key, c)
    }
    return guards.get(key)!
  }
  function snapshot(key?: string) {
    const filter = (r: Connection) => !key || r.appKey === key
    const records = active.filter(filter),
      past = recent.filter(filter)
    return {
      currentGeneration: gen(key ?? 'global'),
      active: records,
      recent: past,
      activeCount: records.length,
      oldGenerationCount: records.filter((x) => x.generation !== gen(x.appKey)).length,
      totalBytesSent: [...records, ...past].reduce((v, r) => v + r.bytesSent, 0),
      totalBytesReceived: [...records, ...past].reduce((v, r) => v + r.bytesReceived, 0),
    }
  }
  function status(key = 'global'): Status {
    const rows = snapshot(key),
      node = profile(key)
    const established = [...rows.active, ...rows.recent].filter((r) => r.state !== 'Failed')
    const address =
      key === 'global' ? globalAddress() : 'localhost:' + (53210 + apps().findIndex((a) => a.appKey === key))
    return {
      generation: gen(key),
      activeProfileId: node.id,
      activeProfileName: node.name,
      activeProtocol: node.protocol,
      bindingState: !address ? 'Unbound' : rows.activeCount ? 'Bound' : 'Listening',
      enabledRules: s.rules.filter((x) => x.enabled).length,
      oldGenerationTunnels: rows.oldGenerationCount,
      bytesSent: rows.totalBytesSent,
      bytesReceived: rows.totalBytesReceived,
      address,
      activeTunnels: rows.activeCount,
      totalConnections: rows.activeCount + rows.recent.length,
      establishedTunnels: established.length,
      localProxyAuthActive: false,
      currentGenerationEstablishedTunnels: established.filter((r) => r.generation === gen(key)).length,
      lastConnection: null,
      lastErrorCode: null,
    }
  }
  function channels(): Channel[] {
    return apps().map((a, i) => {
      const cfg = laneConfig(a.appKey),
        isolated = !!cfg?.isolateBridge
      const key = isolated ? a.appKey : 'global',
        bridge = status(key)
      const g = global.state === 'Tripped' ? global : lane(key)
      const launch = managed.get(a.appKey)
      const running = !!launch
      const channelTrafficObserved =
        isolated && launch?.lane === key && bridge.currentGenerationEstablishedTunnels > 0 &&
        (bridge.generation > launch.generation ||
          (bridge.generation === launch.generation && bridge.establishedTunnels > launch.established))
      let reason: Reason
      if (g.state === 'Tripped') reason = 'CageTripped'
      else if (a.appKey === external) reason = 'ExternalInstanceRunning'
      else if (!launch) reason = 'NotLaunchedByRelay'
      else if (!launch.lane) reason = 'UnguardedLaunchMode'
      else if (!bridge.address || launch.lane !== key) reason = 'BridgeStopped'
      else if (g.state === 'Disabled') reason = 'CageDisabled'
      else if (g.state !== 'Clear')
        reason = g.tripReason === 'NetworkChanged' || g.tripReason === 'SystemResumed' || g.tripReason === 'ProbeUnavailable'
          ? g.tripReason : 'ExitNotVerified'
      else if (!isolated) reason = 'SharedBridge'
      else reason = channelTrafficObserved ? 'None' : 'AwaitingTraffic'
      return {
        appKey: a.appKey,
        displayName: a.displayName!,
        vendor: a.vendor,
        isolated,
        configuredProfileId: cfg?.profileId ?? null,
        useGlobalRules: cfg?.useGlobalRules ?? false,
        effectiveProfileId: bridge.activeProfileId,
        effectiveProfileName: bridge.activeProfileName,
        effectiveProtocol: bridge.activeProtocol,
        bridgeAddress: bridge.address,
        bindingState: bridge.bindingState,
        generation: bridge.generation,
        activeTunnels: bridge.activeTunnels,
        oldGenerationTunnels: bridge.oldGenerationTunnels,
        totalConnections: bridge.totalConnections,
        establishedTunnels: bridge.establishedTunnels,
        exitVerified: g.state === 'Clear',
        channelTrafficObserved,
        processIdentityConfirmed: false,
        localProxyAuthActive: false,
        effectiveRulesCount: !isolated || cfg?.useGlobalRules ? s.rules.filter((x) => x.enabled).length : 0,
        effectiveGlobalRules: !isolated || !!cfg?.useGlobalRules,
        launchedBridgeAddress: launch ? bridge.address : null,
        staleListenerPort: !!launch && (!bridge.address || launch.lane !== key),
        explicitProxyArgSupported: a.vendor === 'Antigravity' && !a.isCli && a.kind === 'StandaloneExe',
        bytesSent: bridge.bytesSent,
        bytesReceived: bridge.bytesReceived,
        lastErrorCode: bridge.lastErrorCode,
        protection:
          reason === 'None'
            ? 'Verified'
            : reason === 'CageTripped'
              ? 'Tripped'
              : ['ExternalInstanceRunning', 'NotLaunchedByRelay', 'UnguardedLaunchMode'].includes(reason)
                ? 'Unprotected'
                : 'Unverified',
        protectionReason: reason,
        cageState: g.state,
        tripReason: g.tripReason,
        lastCheck: g.lastCheck,
        managedRunning: running,
        externalInstanceDetected: a.appKey === external,
        managedPid: running ? 4120 + i : null,
        lastLaunchedAtUtc: launch?.started ?? null,
      }
    })
  }
  function previewSupplement() {
    const maxRules = 2048
    const existing = s.rules
    if (!existing.length) return { additions: [] as Rule[], coveredVendors: [] as string[], conflicts: [] as string[], exceedsRuleLimit: false, maxRules, canApply: false }
    const ordered = [...existing].sort((a, b) => a.priority - b.priority)
    const usedIds = new Set(existing.map((r) => r.id))
    const usedPriorities = new Set(existing.map((r) => r.priority))
    const defaultIndex = ordered.findIndex((r) => r.enabled && r.matchType === 'Default')
    const firstDefault = defaultIndex >= 0 ? ordered[defaultIndex] : undefined
    const ceiling = firstDefault ? firstDefault.priority : Number.MAX_SAFE_INTEGER
    const effectiveBeforeDefault = defaultIndex >= 0 ? ordered.slice(0, defaultIndex) : ordered
    const excluded = new Set(s.excludedVendors ?? [])
    const matchesHost = (r: Rule, host: string) => {
      const p = r.pattern.toLowerCase()
      const h = host.toLowerCase()
      return r.matchType === 'ExactDomain' ? h === p : r.matchType === 'DomainSuffix' ? h === p || h.endsWith('.' + p) : false
    }
    const portContains443 = (pattern: string) => {
      const [loStr, hiStr] = pattern.split('-')
      const lo = Number(loStr)
      const hi = Number(hiStr ?? loStr)
      return Number.isFinite(lo) && Number.isFinite(hi) && 443 >= lo && 443 <= hi
    }
    const groups = [
      {
        label: 'Google / Antigravity / Gemini',
        idPrefix: 'supplement-google',
        vendors: ['Antigravity', 'Gemini'] as const,
        anchors: ['cloudcode-pa.googleapis.com', 'generativelanguage.googleapis.com', 'ai.google.dev', 'antigravity.google'],
        required: [
          ['oauth2', 'oauth2.googleapis.com'],
          ['www', 'www.googleapis.com'],
          ['daily-cloudcode', 'daily-cloudcode-pa.googleapis.com'],
        ] as const,
      },
      {
        label: 'Cursor',
        idPrefix: 'supplement-cursor',
        vendors: ['Cursor'] as const,
        anchors: ['api2.cursor.sh', 'cursor.sh', 'cursor.com'],
        required: [['marketplace', 'marketplace.cursorapi.com']] as const,
      },
    ]
    const pending: { idBase: string; host: string; action: Rule['action']; targetId: string; label: string }[] = []
    for (const g of groups) {
      if (g.vendors.every((v) => excluded.has(v))) continue
      const anchor = effectiveBeforeDefault.find(
        (r) =>
          r.enabled &&
          (r.action === 'Profile' || r.action === 'FailoverGroup') &&
          !!r.targetId &&
          (r.matchType === 'ExactDomain' || r.matchType === 'DomainSuffix') &&
          g.anchors.some((h) => matchesHost(r, h)),
      )
      if (!anchor || !anchor.targetId) continue
      for (const [slug, host] of g.required) {
        const covered = effectiveBeforeDefault.some(
          (r) =>
            r.enabled &&
            r.matchType !== 'Default' &&
            (r.matchType === 'Port' ? portContains443(r.pattern) : matchesHost(r, host)),
        )
        const explicit = existing.some(
          (r) => (r.matchType === 'ExactDomain' || r.matchType === 'DomainSuffix') && r.pattern.toLowerCase() === host.toLowerCase(),
        )
        if (!covered && !explicit) pending.push({ idBase: `${g.idPrefix}-${slug}`, host, action: anchor.action, targetId: anchor.targetId, label: g.label })
      }
    }
    if (!pending.length) return { additions: [] as Rule[], coveredVendors: [] as string[], conflicts: [] as string[], exceedsRuleLimit: false, maxRules, canApply: false }
    const coveredVendors = [...new Set(pending.map((x) => x.label))]
    if (existing.length + pending.length > maxRules) {
      return {
        additions: [] as Rule[],
        coveredVendors,
        conflicts: [`Rule limit exceeded: ${existing.length}/${maxRules} used, adding ${pending.length} exceeds ${maxRules}.`],
        exceedsRuleLimit: true,
        maxRules,
        canApply: false,
      }
    }
    const blockingPorts = effectiveBeforeDefault.filter((r) => r.enabled && r.matchType === 'Port')
    const safeFloor = blockingPorts.length ? Math.max(...blockingPorts.map((r) => r.priority)) + 1 : -2147483648
    const upperExclusive = firstDefault ? ceiling : 2147483648
    const nonDefaultBelow = effectiveBeforeDefault.filter((r) => r.matchType !== 'Default').map((r) => r.priority)
    const start = nonDefaultBelow.length ? Math.max(safeFloor, Math.max(...nonDefaultBelow) + 1) : Math.max(safeFloor, Math.min(100, upperExclusive - pending.length))
    let priorities: number[] | null = null
    if (upperExclusive - safeFloor >= pending.length) {
      if (start + pending.length <= upperExclusive) {
        const seq = pending.map((_, i) => start + i)
        if (seq.every((p) => !usedPriorities.has(p))) priorities = seq
      }
      if (!priorities) {
        const picked: number[] = []
        for (let c = upperExclusive - 1; c >= safeFloor && picked.length < pending.length; c--) {
          if (!usedPriorities.has(c)) picked.push(c)
        }
        if (picked.length === pending.length) priorities = picked.reverse()
      }
    }
    if (!priorities) {
      return {
        additions: [] as Rule[],
        coveredVendors,
        conflicts: [`Priority conflict before Default (${ceiling}) with port rule(s): ${pending.map((x) => x.host).join(', ')}`],
        exceedsRuleLimit: false,
        maxRules,
        canApply: false,
      }
    }
    const additions: Rule[] = pending.map((item, i) => {
      let id = item.idBase
      for (let n = 2; usedIds.has(id); n++) id = `${item.idBase}-${n}`
      usedIds.add(id)
      return { id, name: item.host, enabled: true, priority: priorities![i], matchType: 'ExactDomain', pattern: item.host, action: item.action, targetId: item.targetId }
    })
    return { additions, coveredVendors, conflicts: [] as string[], exceedsRuleLimit: false, maxRules, canApply: additions.length > 0 }
  }
  function connect(key: string, name: string, old = false) {
    const node = old ? s.profiles[2] : profile(key)
    const id = active.length + recent.length + 1
    active.push({
      id,
      appKey: key,
      appName: name,
      generation: gen(key) - (old ? 1 : 0),
      profileId: node.id,
      profileName: node.name,
      method: 'CONNECT',
      targetHost: 'api' + id + '.demo.example',
      targetPort: 443,
      startedAtUtc: now(),
      bytesSent: 21351 * id,
      bytesReceived: 523987 * id,
      state: 'Active',
      summary: null,
      endedAtUtc: null,
      ruleName: null,
      groupName: null,
      errorCode: null,
    })
  }
  function recordLaunch(appKey: string, key: string, bypass = false) {
    managed.set(appKey, {
      lane: bypass ? null : key,
      generation: gen(key),
      established: status(key).establishedTunnels,
      started: now(),
    })
  }
  if (!fresh) {
    apps().forEach((app, i) => {
      const scenario = sampleChannels[i]?.scenario
      if (!scenario) return
      const key = scenario === 'shared' ? 'global' : app.appKey
      const g = lane(key)
      if (scenario === 'external') {
        external = app.appKey
        return
      }
      recordLaunch(app.appKey, key)
      if (scenario !== 'idle') connect(key, key === 'global' ? 'Shared Bridge' : app.displayName!)
      if (scenario === 'networkChanged') {
        g.state = 'Armed'
        g.tripReason = 'NetworkChanged'
      }
    })
    connect(apps()[0].appKey, 'Codex Desktop', true)
  }
  function close(key?: string, id?: number, all = false) {
    const before = active.length
    for (const row of [...active]) {
      if (
        (key && row.appKey !== key) ||
        (!all && (id != null ? row.id !== id : row.generation === gen(row.appKey)))
      )
        continue
      active.splice(active.indexOf(row), 1)
      recent.unshift({ ...row, state: 'Closed', endedAtUtc: now() })
    }
    return before - active.length
  }
  function sync(key = 'global', reconnect = false) {
    generations.set(key, gen(key) + 1)
    if (reconnect) close(key)
    const c = lane(key)
    if (c.state !== 'Tripped') {
      c.state =
        s.cagePolicy.enabled && (key === 'global' || laneConfig(key)?.cageGuardEnabled) ? 'Armed' : 'Disabled'
      c.tripReason = 'None'
    }
  }
  const backups = new Map<string, { info: Backup; data: Config['settings'] }>()
  function sanitized() {
    const data = structuredClone(s)
    data.hasIpPurityApiKey = false
    for (const p of data.profiles) {
      p.hasCredential = false
      delete p.usernameHint
    }
    return data
  }
  function backup(prefix: string) {
    const fileName = prefix + '-demo-' + (backups.size + 1) + '.json',
      data = sanitized()
    backups.set(fileName, {
      info: { fileName, sizeBytes: JSON.stringify(data).length, createdAtUtc: now() },
      data,
    })
    return fileName
  }
  backup('pre-import')
  let exported = sanitized()
  if (!fresh) exported.profiles[1].authType = 'Basic'
  let pending: { token: string; data: Config['settings'] } | undefined
  let report: Report | undefined
  const snapshotTime = Date.now()
  const updates = previewUpdates()
  return function simulate(method: keyof Methods, params: unknown) {
    const p = (params ?? {}) as Draft & {
      appKey?: string
      profileId: string | null
      enabled: boolean
      switchMode: string
      path: string
      target?: string
      localProxyAuth?: boolean
      mode: string
      token: string
      fileName: string
      toBackupDir: boolean
    }
    const key = p.appKey
    if (
      key !== undefined &&
      method !== 'diagnostics.run' &&
      method !== 'purity.check' &&
      key !== 'global' &&
      !['channels.save', 'channels.delete', 'channels.activate'].includes(method) &&
      !laneConfig(key)?.isolateBridge
    )
      throw Error('YL1001')
    switch (method) {
      case 'system.getBootstrap':
        return {
          update: updates.latest,
          version: version.version,
          app: 'YueLing Relay',
          bridge: status(),
          config,
          hotkeyConflict: false,
        }
      case 'system.getVersionInfo':
        return version
      case 'purity.check': {
        const req = (params ?? {}) as Methods['purity.check'][0]
        const excluded = Array.from(new Set([...excludedList(), ...(req?.excludedVendors ?? [])]))
        const channel = channels().find((c) => c.appKey === key)
        if (key && key !== 'global' && (!channel || (channel.vendor !== 'Custom' && excluded.includes(channel.vendor))))
          throw Error('YL1001')
        const id = key ? (channel?.effectiveProfileId ?? s.activeProfileId) : (p.profileId ?? s.activeProfileId)
        const profile = s.profiles.find((x) => x.id === id)
        if (!profile) throw Error('YL1001')
        return samplePurity(profile, key ?? null, s.hasIpPurityApiKey, excluded)
      }
      case 'purity.setApiKey': {
        const input = params as Methods['purity.setApiKey'][0]
        if (
          input.clear
            ? 'apiKey' in input
            : !input.apiKey?.trim() || input.apiKey.length > 512 || /[\p{Cc}]/u.test(input.apiKey)
        )
          throw Error('YL1001')
        s.hasIpPurityApiKey = !input.clear
        return config
      }
      case 'updates.savePreferences': {
        const pref = params as Methods['updates.savePreferences'][0]
        if (pref.mirrorPreset === 'Custom' && !pref.customMirrorPrefix) throw Error('YL1001')
        if (pref.customMirrorPrefix) {
          const url = URL.parse(pref.customMirrorPrefix)
          if (
            pref.customMirrorPrefix.length > 128 ||
            url?.protocol !== 'https:' ||
            url.username ||
            url.password ||
            url.search ||
            url.hash ||
            url.hostname === 'localhost'
          )
            throw Error('YL1001')
        }
        s.updatePreferences = structuredClone(pref)
        return config
      }
      case 'updates.check':
      case 'system.checkUpdate':
        return updates.check(
          (params as Methods['updates.check'][0])?.routeMode ?? s.updatePreferences.routeMode,
          s.uiPreferences.language === 'en-US',
        )
      case 'updates.download':
        return updates.download(
          s.updatePreferences,
          (params as Methods['updates.download'][0])?.assetKind === 'Portable',
          s.uiPreferences.language === 'en-US',
        )
      case 'updates.status':
        return updates.status()
      case 'updates.cancel':
        return updates.cancel()
      case 'updates.apply':
        return updates.apply()
      case 'shell.openUpdatesDir':
        return true
      case 'config.exportBackup': {
        exported = sanitized()
        const fileName = p.toBackupDir ? backup('backup') : 'yueling-demo.json'
        return { path: '%USERPROFILE%\\' + fileName, fileName, savedToDisk: true }
      }
      case 'config.listBackups':
        return [...backups.values()].reverse().map((x) => x.info)
      case 'config.importPreview': {
        pending = { token: crypto.randomUUID(), data: exported }
        const needs = exported.profiles.some((p) => p.authType && p.authType !== 'None')
        return {
          sourceName: 'yueling-demo.json',
          token: pending.token,
          sourceAppVersion: version.version,
          exportedAtUtc: now(),
          profileCount: exported.profiles.length,
          channelCount: exported.clientChannels.length,
          ruleCount: exported.rules.length,
          failoverGroupCount: exported.failoverGroups.length,
          subscriptionCount: exported.subscriptions.length,
          needsCredentialReentry: needs,
          warnings: needs ? ['代理凭据未导入，请重新输入。'] : [],
        }
      }
      case 'config.restoreBackup':
      case 'config.importApply': {
        const restore = method === 'config.restoreBackup'
        const data = restore
          ? backups.get(p.fileName)?.data
          : pending && p.token === pending.token
            ? pending.data
            : null
        if (!data) throw Error('YL4102')
        pending = undefined
        const file = backup('pre-import')
        Object.assign(s, structuredClone(data))
        close(undefined, undefined, true)
        sync()
        for (const c of s.clientChannels) if (c.isolateBridge) sync(c.appKey)
        return restore ? { config, previousBackupFile: file } : { config, rollbackBackupFile: file }
      }
      case 'channels.list':
        return channels()
      case 'channels.save':
      case 'channels.activate':
      case 'channels.delete': {
        const prior = laneConfig(key!)
        const app = apps().find((a) => a.appKey === key)
        if (!app) throw Error('YL1001')
        const next =
          method === 'channels.save'
            ? (params as ChannelConfig)
            : method === 'channels.activate'
              ? {
                  displayName: app.displayName!,
                  vendor: app.vendor,
                  useGlobalRules: false,
                  cageGuardEnabled: true,
                  ...prior,
                  appKey: key!,
                  isolateBridge: true,
                  profileId: p.profileId,
                }
              : null
        if (next && !next.isolateBridge && (next.profileId !== null || !next.cageGuardEnabled))
          throw Error('YL1001')
        if (next?.profileId && !s.profiles.some((x) => x.id === next.profileId)) throw Error('YL1001')
        if (!!prior?.isolateBridge !== !!next?.isolateBridge) managed.delete(key!)
        s.clientChannels = s.clientChannels.filter((c) => c.appKey !== key)
        if (next) s.clientChannels.push(next)
        if (next?.isolateBridge) sync(key, p.switchMode === 'ReconnectOld')
        else {
          close(key, undefined, true)
          guards.delete(key!)
        }
        if (!next) return config
        return { config, status: channels().find((c) => c.appKey === key) }
      }
      case 'cage.status':
        return global
      case 'cage.updatePolicy':
        s.cagePolicy = params as Policy
        for (const k of guards.keys()) sync(k)
        break
      case 'channels.panicTrip':
      case 'cage.panicTrip':
      case 'channels.resetBreaker':
      case 'cage.resetBreaker':
      case 'channels.verifyNow':
      case 'cage.verifyNow':
      case 'channels.pinCurrent':
      case 'cage.pinCurrent': {
        const panic = method.endsWith('panicTrip')
        if (!panic && key && key !== 'global' && global.state === 'Tripped') throw Error('YL3020')
        for (const k of key ? [key] : guards.keys()) {
          const g = lane(k),
            previousIp = g.lastCheck?.exitIp ?? null
          if (panic) {
            g.state = 'Tripped'
            g.tripReason = 'ManualLock'
            g.totalTrips++
            g.lastTrippedAtUtc = now()
          } else {
            if (g.state === 'Tripped' && !method.endsWith('resetBreaker')) throw Error('YL3020')
            g.state =
              s.cagePolicy.enabled && (k === 'global' || laneConfig(k)?.cageGuardEnabled) ? 'Clear' : 'Disabled'
            g.tripReason = 'None'
            g.lastCheck = check(profile(k).id === 'sg')
            if (method.endsWith('pinCurrent')) g.baseline = g.lastCheck
          }
          g.recentEvents.unshift({
            state: g.state,
            reason: g.tripReason,
            timestampUtc: panic ? g.lastTrippedAtUtc! : now(),
            previousIp,
            currentIp: g.lastCheck?.exitIp ?? null,
            countryCode: g.lastCheck?.countryCode ?? null,
            closedConnections: panic ? close(k, undefined, true) : 0,
            summary: method,
          })
        }
        return lane(key ?? 'global')
      }

      case 'bridge.status':
        return status()
      case 'bridge.toggle':
        online = p.enabled
        if (!online) close('global', undefined, true)
        return status()
      case 'bridge.connections':
        return snapshot(key)
      case 'bridge.reconnectOld':
      case 'channels.reconnectOld':
        return { closed: close(key), bridge: status() }
      case 'bridge.closeConnection':
        return { closed: !!close(key, (params as { id: number }).id), bridge: status() }
      case 'discovery.scan':
        return { installations: apps(), cliConfigExists: true, legacyConfigExists: false }
      case 'launch.start':
      case 'launch.startCli': {
        if (p.localProxyAuth) throw Error('YL3024')
        const app = apps().find((a) =>
          p.target
            ? (a.appUserModelId ?? a.executable) === p.target
            : a.isCli === (method === 'launch.startCli'),
        )
        if (!app) throw Error('YL3003')
        const k = app.appKey,
          laneKey = laneConfig(k)?.isolateBridge ? k : 'global'
        if (global.state === 'Tripped' || lane(laneKey).state === 'Tripped') throw Error('YL3020')
        const alreadyRunning = managed.has(k) || k === external
        if (!alreadyRunning) {
          const bypass = p.mode === 'CleanLaunch' || p.mode === 'FollowDefault'
          recordLaunch(k, laneKey, bypass)
          if (!bypass) {
            if (laneKey === 'global') online = true
            const g = lane(laneKey)
            if (g.state !== 'Disabled') {
              g.state = 'Clear'
              g.lastCheck = check(profile(laneKey).id === 'sg')
              g.tripReason = 'None'
            }
            connect(laneKey, laneKey === 'global' ? 'Shared Bridge' : app.displayName!)
          }
        }
        const c = channels().find((x) => x.appKey === k)!
        return {
          pid: c.managedPid,
          alreadyRunning,
          externalInstanceDetected: c.externalInstanceDetected,
          appKey: k,
          laneAddress: c.bridgeAddress,
          protection: c.protection,
          protectionReason: c.protectionReason,
          singleInstanceReused: false,
        }
      }
      case 'diagnostics.run': {
        const q = params as Methods['diagnostics.run'][0]
        const excluded = Array.from(new Set([...excludedList(), ...(q.excludedVendors ?? [])]))
        const c = channels().find((x) => x.appKey === q.appKey)
        if (q.vendor && q.vendor !== 'All' && excluded.includes(q.vendor)) throw Error('YL1001')
        report = diagnose(
          q.vendor ?? (excluded.includes('Codex') ? 'All' : 'Codex'),
          c?.effectiveProfileId ?? (q.appKey ? s.activeProfileId : q.id!),
          c?.bindingState ?? status().bindingState,
          q.appKey,
          excluded,
        )
        return report
      }
      case 'diagnostics.exportReport':
        return {
          fileName: 'preview.md',
          markdown:
            '# YueLing Relay · Preview\n' +
            (report?.vendorSummaries.map((x) => x.vendor + ' · ' + x.summary).join('\n') ?? ''),
        }
      case 'logs.recent':
        return [
          '[Preview] bridge.toggle OK',
          '[Preview] channels.list OK',
          '[Preview] diagnostics.run · ProxyAuth/YL3010',
        ]
      case 'usage.scan':
        return scanUsage(s, snapshotTime)
      case 'subscriptions.renew':
      case 'subscriptions.save':
      case 'subscriptions.setLifecycle':
      case 'subscriptions.delete': {
        const row = s.subscriptions.find((x) => x.id === p.id)
        if (method === 'subscriptions.renew' && row) row.renewalDate = shift(row)
        else if (method === 'subscriptions.setLifecycle' && row) {
          row.lifecycleState = (params as Plan).lifecycleState
          row.pausedAt = row.lifecycleState === 'Paused' ? (row.pausedAt ?? today()) : null
          if (row.lifecycleState === 'CanceledUntilExpiry') row.autoRenew = false
        } else {
          s.subscriptions = s.subscriptions.filter((x) => x.id !== p.id)
          if (method === 'subscriptions.save') s.subscriptions.push(structuredClone(params as Plan))
        }
        break
      }
      case 'profiles.testHandshake':
        return { success: true, latencyMs: 3, stage: 'Ready', detail: 'Ready', errorCode: null }

      case 'env.inspect':
        return { process: keys, user: keys, hkcuWrites: 0 }
      case 'profiles.scanLocal':
        return [
          {
            host: 'localhost',
            port: 7897,
            suggestedProtocol: 'Http',
            clientHint: 'Clash Verge',
            latencyMs: 1,
            alreadyImported: s.profiles.some((x) => x.port === 7897),
          },
        ]
      case 'profiles.testTcp':
        return { latencyMs: 1 }
      case 'profiles.list':
        return s.profiles
      case 'profiles.save': {
        const { username, password, clearCredential, ...profile } = p
        const prior = s.profiles.find((n) => n.id === p.id)
        profile.hasCredential =
          !clearCredential && p.authType !== 'None' && (!!(username && password) || !!prior?.hasCredential)
        s.profiles = [...s.profiles.filter((i) => i.id !== p.id), profile]
        if (p.id === s.activeProfileId) sync()
        break
      }
      case 'profiles.delete':
        s.profiles = s.profiles.filter((i) => i.id !== p.id)
        for (const c of s.clientChannels)
          if (c.profileId === p.id) {
            c.profileId = null
            sync(c.appKey)
          }
        if (s.activeProfileId === p.id) {
          s.activeProfileId = 'direct'
          sync()
        }
        break

      case 'profiles.activate': {
        s.activeProfileId = p.id
        const n = active.length
        sync('global', p.switchMode === 'ReconnectOld')
        for (const c of s.clientChannels)
          if (c.isolateBridge && !c.profileId) sync(c.appKey, p.switchMode === 'ReconnectOld')
        return {
          config,
          bridge: status(),
          switchResult: {
            generation: gen('global'),
            activeProfileId: p.id,
            remainingOldConnections: snapshot('global').oldGenerationCount,
            closedOldConnections: n - active.length,
          },
        }
      }
      case 'rules.applyMultiAiPreset': {
        const { targets } = params as Methods['rules.applyMultiAiPreset'][0]
        const blocked = new Set<string>(s.excludedVendors ?? [])
        if (targets.some((x) => blocked.has(x.vendor)))
          throw new Error('YL3016 · Excluded vendor')
        s.rules = targets.map((x, i) => ({
          name: x.vendor,
          id: 'ai-' + i,
          enabled: true,
          priority: i + 10,
          pattern: x.vendor.toLowerCase() + '.example',
          matchType: 'DomainSuffix',
          action: x.action as Rule['action'],
          targetId: x.targetId,
        }))
        sync()
        break
      }
      case 'rules.previewSupplement':
        return previewSupplement()
      case 'rules.applySupplement': {
        const preview = previewSupplement()
        if (preview.exceedsRuleLimit || preview.conflicts.length > 0)
          throw new Error('YL1001 · ' + preview.conflicts.join('; '))
        if (preview.additions.length > 0) {
          s.rules.push(...preview.additions)
          sync()
        }
        return config
      }
      case 'settings.update': {
        const { hotkeys, excludedVendors, ...ui } = params as Prefs & {
          hotkeys?: Hotkeys
          excludedVendors?: Config['settings']['excludedVendors']
        }
        Object.assign(s.uiPreferences, ui)
        if (hotkeys) s.hotkeys = hotkeys
        if (excludedVendors) s.excludedVendors = [...excludedVendors]
        break
      }
      case 'rules.list':
        return s.rules
      case 'rules.save':
      case 'rules.delete':
        s.rules = s.rules.filter((r) => r.id !== p.id)
        if (method === 'rules.save') s.rules.push(params as Rule)
        sync()
        break
      case 'rules.applyPreset':
        s.rules = [
          'auth.openai.com',
          'ws.chatgpt.com',
          'chatgpt.com',
          'openai.com',
          'oaistatic.com',
          'oaiusercontent.com',
          '',
        ].map((host, i) => ({
          name: host || 'Direct',
          id: String(i),
          enabled: true,
          priority: host ? 10 + i : 10000,
          pattern: host,
          matchType: !host ? 'Default' : i < 2 ? 'ExactDomain' : 'DomainSuffix',
          action: host ? 'Profile' : 'Direct',
          targetId: host ? (params as { proxyTargetId: string }).proxyTargetId : null,
        }))
        sync()
        break
      case 'failover.list':
        return s.failoverGroups
      case 'failover.save':
      case 'failover.delete':
        s.failoverGroups = s.failoverGroups.filter((g) => g.id !== p.id)
        if (method === 'failover.save') s.failoverGroups.push(params as Group)
        sync()
        break
      case 'failover.health':
        return Object.fromEntries(
          s.profiles.map((x) => [x.id, { state: 'Healthy', failures: 0, observed: true }]),
        )

      case 'env.repairPreview':
      case 'env.repairTransactions':
        return []
      case 'shell.openLogsDir':
      case 'shell.openReportsDir':
        return true
      case 'discovery.pickExecutable':
        return { path: custom }
      case 'discovery.addCustom':
        s.customInstallations = [custom]
        break
      case 'discovery.removeCustom':
        s.customInstallations = []
        break

      case 'legacy.preview':
        return [
          {
            source: '%USERPROFILE%\\Legacy\\settings.json',
            exists: false,
            profile: null,
            codexExePath: null,
            conflict: false,
            warning: null,
          },
        ]
      case 'shell.openConfigDir':
      case 'launch.createShortcut':
      case 'window.hideToTray':
        return true
      case 'settings.get':
        break
      default:
        throw Error('YL1002')
    }
    return config
  }
}
