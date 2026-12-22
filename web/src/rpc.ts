export type Rule = {
  id: string; name: string; enabled: boolean; priority: number
  matchType: 'ExactDomain' | 'DomainSuffix' | 'Port' | 'Default'; pattern: string
  action: 'Direct' | 'Profile' | 'FailoverGroup' | 'Reject'; targetId?: string | null
}
export type Group = { id: string; name: string; profileIds: string[]; allowDirectFallback: boolean }
export type Hotkeys = { enabled: boolean; toggleWindow: string; toggleBridge: string }
export type Health = Record<string, {state: string; error?: string; failures: number; observed: boolean}>
export type Preview = { name: string; expectedHash: string }
export type Transaction = { id: string; created: string; state: string; keys: string[]; conflicts: string[] }
export type Report = {
  bindingState: string; checkedAt: string; profileId: string; environment?: Snapshot
  endpoints: {host: string; port: number; steps: {
    layer: string; state: string; milliseconds: number; detail: string; errorCode?: string; httpStatus?: number
  }[]}[]
}
export type Connection = {
  ruleName?: string; groupName?: string
  id: number; generation: number; profileId: string; profileName: string; method: string
  targetHost: string; targetPort: number; startedAtUtc: string; endedAtUtc?: string
  bytesSent: number; bytesReceived: number; state: 'Active' | 'Failed' | 'Closed'; errorCode?: string
}
export type Connections = {
  active: Connection[]; recent: Connection[]; currentGeneration: number; activeCount: number
  oldGenerationCount: number; totalBytesSent: number; totalBytesReceived: number
}
export type Handshake = { success: boolean; latencyMs: number; stage: string; errorCode?: string; detail: string }
export interface Status {
  generation: number
  activeProfileId: string
  enabledRules?: number
  activeProfileName: string
  activeProtocol: Profile['protocol']
  bindingState: 'Unbound' | 'Listening' | 'Bound' | 'Degraded' | 'Failed'
  oldGenerationTunnels: number
  bytesSent: number
  bytesReceived: number
  lastErrorCode?: string
  address: string | null
  activeTunnels: number
  totalConnections: number
  lastConnection: string | null
}
export interface Installation {
  kind: 'MsixStore' | 'MsixOffline' | 'CodexCli' | 'ClaudeCli' | 'AntigravityCli' | 'GeminiCli' | 'Portable' | 'StandaloneExe' | 'Custom'
  vendor: string
  displayName?: string
  isCli: boolean
  executable: string
  version?: string
  packageFamilyName?: string
  appUserModelId?: string
  executionAlias?: string
  aliasPath?: string
  capabilities: { supportsAliasLaunch: boolean; supportsExeLaunch: boolean }
}
export interface Scan {
  installations: Installation[]
  cliConfigExists: boolean
  legacyConfigExists: boolean
}
interface Key {
  key: string
  present: boolean
  hash: string | null
}
export interface Snapshot {
  process: Key[]
  user: Key[]
  hkcuWrites: number
  findings?: {scope: string; key: string; status: string; differs: boolean}[]
}
export type Mode = 'BridgeDirect' | 'BridgeProxy' | 'CleanLaunch' | 'FollowDefault'
export type Prefs = {
  theme: 'Dark' | 'Light' | 'System'
  language: 'zh-CN' | 'en-US'
  personaMode: 'Guardian' | 'Professional'
  minimizeToTrayOnClose: boolean
}
export type Profile = {
  id: string
  name: string
  protocol: 'Direct' | 'Http' | 'Https' | 'Socks5'
  host: string
  port: number
  notes: string
  authType?: 'None' | 'Basic' | 'UsernamePassword'
  dnsMode?: 'Remote' | 'Local'
  hasCredential?: boolean
  usernameHint?: string
}
export type Draft = Profile & { username?: string; password?: string; clearCredential?: boolean }
export type Policy = {
  enabled:boolean; failClosedOnLaunch:boolean; pinExitIp:boolean; pinnedExitIp:string|null
  tripOnIpDrift:boolean; rejectDirectLeak:boolean; allowedCountries:string[]; blockedCountries:string[]; checkIntervalSeconds:number
}
type Identity = {exitIp:string; countryCode?:string; region?:string; organization?:string; asn?:string; checkedAtUtc:string; directLeak:boolean; directIp?:string}
export type Cage = {
  state:string; lastTrippedAtUtc?:string; tripReason:string; baseline?:Identity; lastCheck?:Identity; consecutiveFailures:number; totalTrips:number
  recentEvents:{timestampUtc:string; state:string; reason:string; previousIp?:string; currentIp?:string; countryCode?:string; closedConnections:number}[]
}
export type Plan = {
  id:string; name:string; vendor:string; planTier:string; renewalDate:string; billingCycle:string; cycleDays:number
  autoRenew:boolean; price:number; currency:string; monthlyTokenBudget:number|null; notes:string
}
type Tokens = {input:number; cached:number; cacheWrite:number; output:number; reasoning:number; total:number}
type Windows = {today:Tokens; fiveHours:Tokens; sevenDays:Tokens; thirtyDays:Tokens}
export type Rate = {usedPercent:number; windowMinutes:number; resetsAt?:string}
export type Usage = {
  scannedAt:string; skipped:number; codex:Windows; claude:Windows
  rateLimits?:{timestamp:string; planType?:string; primary?:Rate; secondary?:Rate; credits?:{balance?:string; unlimited:boolean; hasCredits:boolean}}
  models:{model:string; tokens:Tokens; sharePercent:number; estimatedUsd:number}[]
  activity:{source:string; entries:number; day:number; week:number; month:number}[]
  subscriptions:{plan:Plan; daysRemaining:number; progressPercent:number; expiryStatus:string}[]
}
export type Config = {
  settings: { cagePolicy:Policy; subscriptions:Plan[]; rules: Rule[]; failoverGroups: Group[]; hotkeys: Hotkeys; activeProfileId: string; uiPreferences: Prefs; profiles: Profile[]; customInstallations: string[] }
  warning?: { code: string; quarantinePath: string; restoredBackup: boolean }
}
export type Legacy = {
  source: string
  exists: boolean
  profile?: Profile
  codexExePath?: string
  conflict: boolean
  warning?: string
}
export type Candidate = {
  host: string
  port: number
  suggestedProtocol: Profile['protocol']
  clientHint: string
  latencyMs: number
  alreadyImported: boolean
}
type Launch = { pid?: number; alreadyRunning: boolean }
type Methods = {
  'cage.status':[undefined,Cage]
  'cage.panicTrip':[undefined,Cage]
  'cage.verifyNow':[undefined,Cage]
  'cage.pinCurrent':[undefined,Cage]
  'cage.resetBreaker':[{acceptNewIp:boolean},Cage]
  'cage.updatePolicy':[Policy,Config]
  'usage.scan':[undefined,Usage]
  'subscriptions.save':[Plan,Config]
  'subscriptions.delete':[{id:string},Config]
  'subscriptions.renew':[{id:string},Config]
  'rules.applyMultiAiPreset':[{targets:{vendor:string; action:string; targetId:string}[]},Config]
  'system.getBootstrap': [undefined, { app: string; hotkeyConflict?: boolean; bridge: Status; config: Config }]
  'discovery.scan': [undefined, Scan]
  'discovery.pickExecutable': [undefined, { path?: string }]
  'discovery.addCustom': [{ path: string }, Config]
  'discovery.removeCustom': [{ path: string }, Config]
  'bridge.status': [undefined, Status]
  'bridge.toggle': [{ enabled: boolean }, Status]
  'env.inspect': [undefined, Snapshot]
  'settings.get': [undefined, Config]
  'settings.update': [Prefs & { hotkeys?: Hotkeys }, Config]
  'rules.list': [undefined, Rule[]]
  'rules.save': [Rule, Config]
  'rules.delete': [{ id: string }, Config]
  'rules.applyPreset': [{ proxyTargetId: string }, Config]
  'failover.list': [undefined, Group[]]
  'failover.save': [Group, Config]
  'failover.delete': [{ id: string }, Config]
  'failover.health': [undefined, Health]
  'diagnostics.run': [{ id: string }, Report]
  'diagnostics.exportReport': [undefined, { fileName: string; markdown: string }]
  'env.repairPreview': [undefined, Preview[]]
  'env.repairApply': [{ selected: Preview[]; confirmed: true }, Transaction]
  'env.repairTransactions': [undefined, Transaction[]]
  'env.repairRollback': [{ txId: string; confirmed: true }, Transaction]
  'logs.recent': [undefined, string[]]
  'shell.openLogsDir': [undefined, boolean]
  'shell.openReportsDir': [undefined, boolean]
  'profiles.list': [undefined, Profile[]]
  'profiles.save': [Draft, Config]
  'profiles.delete': [{ id: string }, Config]
  'profiles.activate': [{ id: string; switchMode: 'Graceful' | 'ReconnectOld' },
    { config: Config; bridge: Status; switchResult: { generation: number; remainingOldConnections: number; closedOldConnections: number } }]
  'profiles.testHandshake': [{ id: string }, Handshake]
  'bridge.connections': [undefined, Connections]
  'bridge.reconnectOld': [undefined, { bridge: Status; closed: number }]
  'bridge.closeConnection': [{ id: number }, { bridge: Status; closed: boolean }]
  'profiles.testTcp': [{ id: string }, { latencyMs: number }]
  'profiles.scanLocal': [undefined, Candidate[]]
  'legacy.preview': [undefined, Legacy[]]
  'legacy.import': [{ source: string }, Config]
  'launch.start': [{ mode: Mode; target?: string }, Launch]
  'launch.startCli': [{ mode: Mode; workingDirectory?: string; target?: string }, Launch]
  'launch.createShortcut': [undefined, boolean]
  'shell.openConfigDir': [undefined, boolean]
  'window.hideToTray': [undefined, boolean]
}
type Method = keyof Methods
interface Response {
  id: number
  jsonrpc: '2.0'
  result?: unknown
  error?: { data: string }
}
interface WebView {
  postMessage(request: { jsonrpc: '2.0'; id: number; method: Method; params?: unknown }): void
  addEventListener(type: 'message', callback: (event: MessageEvent<Response>) => void): void
}
const host = (window as Window & { chrome?: { webview?: WebView } }).chrome?.webview
export const preview = !host
let id = 0
const pending = new Map<number, (reply: Response) => void>()
host?.addEventListener('message', ({ data }) => {
  if (data.jsonrpc === '2.0') pending.get(data.id)?.(data)
})

const keys = ['HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY'].map((key) => ({
  key,
  present: false,
  hash: null,
}))
const mock: Status = { generation: 1, activeProfileId: 'direct', activeProfileName: 'Direct', activeProtocol: 'Direct',
  bindingState: 'Unbound', oldGenerationTunnels: 0, bytesSent: 0, bytesReceived: 0, address: null, activeTunnels: 0, totalConnections: 0, lastConnection: null }
export const initial: Config = {
  settings: {
    cagePolicy:{ enabled:false, failClosedOnLaunch:true, pinExitIp:true, pinnedExitIp:null, tripOnIpDrift:true,
      rejectDirectLeak:true, allowedCountries:[], blockedCountries:['CN','HK','MO','RU','KP','IR','BY'], checkIntervalSeconds:30 },
    subscriptions:[],
    hotkeys: { enabled: false, toggleWindow: 'Ctrl+Alt+Y', toggleBridge: 'Ctrl+Alt+Shift+Y' },
    rules: [], failoverGroups: [],
    activeProfileId: 'direct',
    uiPreferences: {
      theme: 'Dark',
      language: 'zh-CN',
      personaMode: 'Guardian',
      minimizeToTrayOnClose: true,
    },
    profiles: [{ id: 'direct', name: 'Direct', host: '', port: 0, protocol: 'Direct', notes: '' }],
    customInstallations: [],
  },
}
const config = structuredClone(initial)
const custom = 'C:\\path\\to\\Portable.exe'
const simulated:Cage = {state:'Disabled',tripReason:'None',totalTrips:0,consecutiveFailures:0,recentEvents:[]}
function simulate(method: Method, params: unknown) {
  const s = config.settings
  function sync() {
    const node = s.profiles.find(n => n.id === s.activeProfileId)!
    Object.assign(mock, { activeProfileId: node.id, activeProfileName: node.name, activeProtocol: node.protocol })
    mock.enabledRules = s.rules.filter(r=>r.enabled).length
    mock.generation++
  }
  const p = params as Draft & Prefs & { enabled: boolean; path: string }
  switch (method) {
    case 'cage.status': return simulated
    case 'cage.panicTrip':
      simulated.state='Tripped'
      simulated.tripReason='ManualLock'
      return simulated
    case 'cage.resetBreaker':
    case 'cage.verifyNow':
    case 'cage.pinCurrent':
      simulated.state=s.cagePolicy.enabled?'Clear':'Disabled'
      simulated.tripReason='None'
      return simulated
    case 'cage.updatePolicy': s.cagePolicy=params as Policy; break
    case 'subscriptions.save':
    case 'subscriptions.delete':
      s.subscriptions=s.subscriptions.filter(x=>x.id!==p.id)
      if(method==='subscriptions.save') s.subscriptions.push(params as Plan)
      break
    case 'usage.scan': {
      const token={input:0,output:0,cached:0,cacheWrite:0,reasoning:0,total:0}
      const usage={today:token,sevenDays:token,thirtyDays:token,fiveHours:token}
      return {scannedAt:new Date().toISOString(),skipped:0,codex:usage,claude:usage,models:[],activity:[],
        subscriptions:s.subscriptions.map(plan=>({plan,daysRemaining:Math.ceil((Date.parse(plan.renewalDate)-Date.now())/86400000),progressPercent:0}))}
    }
    case 'system.getBootstrap':
      return { app: 'YueLing Relay', bridge: mock, config }
    case 'bridge.toggle':
      mock.bindingState = p.enabled ? 'Listening' : 'Unbound'
      mock.address = p.enabled ? '127.0.0.1:52160' : null
      return mock
    case 'bridge.connections':
      return { currentGeneration: mock.generation, activeCount: 0, oldGenerationCount: 0,
        totalBytesSent: 0, totalBytesReceived: 0, active: [], recent: [] }
    case 'bridge.reconnectOld':
    case 'bridge.closeConnection':
      return { closed: 0, bridge: mock }
    case 'profiles.testHandshake':
      return { success: true, latencyMs: 3, stage: 'Ready', detail: 'Ready' }
    case 'bridge.status':
      return mock
    case 'env.inspect':
      return { process: keys, user: keys, hkcuWrites: 0 }
    case 'profiles.scanLocal':
      return [
        {
          host: '127.0.0.1',
          port: 7897,
          suggestedProtocol: 'Http',
          clientHint: 'Clash Verge',
          latencyMs: 1,
          alreadyImported: false,
        },
      ]
    case 'profiles.testTcp':
      return { latencyMs: 1 }
    case 'profiles.list':
      return s.profiles
    case 'profiles.save': {
      const { username, password, clearCredential, ...profile } = p
      const prior = s.profiles.find(n => n.id === p.id)
      profile.hasCredential = !clearCredential && p.authType !== 'None' && (!!(username && password) || !!prior?.hasCredential)
      s.profiles = [...s.profiles.filter((i) => i.id !== p.id), profile]
      if (p.id === s.activeProfileId) sync()
      break
    }
    case 'profiles.delete':
      s.profiles = s.profiles.filter((i) => i.id !== p.id)
      if (s.activeProfileId === p.id) { s.activeProfileId = 'direct'; sync() }
      break
    case 'profiles.activate':
      s.activeProfileId = p.id
      sync()
      return { config, bridge: mock, switchResult: { generation: mock.generation, remainingOldConnections: 0, closedOldConnections: 0 } }
    case 'settings.update': {
      const { hotkeys, ...ui } = params as Prefs & { hotkeys?: Hotkeys }
      s.uiPreferences = ui
      if (hotkeys) s.hotkeys = hotkeys
      break
    }
    case 'rules.list': return s.rules
    case 'rules.save':
    case 'rules.delete':
      s.rules = s.rules.filter(r => r.id !== p.id)
      if (method === 'rules.save') s.rules.push(params as Rule)
      sync()
      break
    case 'rules.applyPreset':
      s.rules = ['auth.openai.com', 'ws.chatgpt.com', 'chatgpt.com', 'openai.com', 'oaistatic.com', 'oaiusercontent.com', ''].map((host, i) =>
        ({ name: host || 'Direct', id: String(i), enabled: true, priority: host ? 10+i : 10000, pattern: host,
          matchType: !host ? 'Default' : i < 2 ? 'ExactDomain' : 'DomainSuffix',
          action: host ? 'Profile' : 'Direct', targetId: host ? (params as {proxyTargetId:string}).proxyTargetId : null }))
      sync()
      break
    case 'failover.list': return s.failoverGroups
    case 'failover.save':
    case 'failover.delete':
      s.failoverGroups = s.failoverGroups.filter(g => g.id !== p.id)
      if (method === 'failover.save') s.failoverGroups.push(params as Group)
      sync()
      break
    case 'failover.health': return {}
    case 'diagnostics.run':
      return { bindingState: mock.bindingState, checkedAt: new Date().toISOString(), profileId: p.id,
        endpoints: [{host:'api.openai.com', port:443, steps: ['LocalNetwork','ProxyConfig','ProxyDns','ProxyTcp',
          'ProxyHandshake','ProxyAuth','TunnelConnect','TargetTls','HttpReachability'].map(layer =>
          ({ layer, state:'Passed', milliseconds:3, detail:'OK' }))}] }
    case 'diagnostics.exportReport': return { fileName:'Preview', markdown:'# YueLing Relay · Preview' }
    case 'logs.recent':
    case 'env.repairPreview':
    case 'env.repairTransactions': return []
    case 'shell.openLogsDir':
    case 'shell.openReportsDir': return true
    case 'discovery.pickExecutable':
      return { path: custom }
    case 'discovery.addCustom':
      s.customInstallations = [custom]
      break
    case 'discovery.removeCustom':
      s.customInstallations = []
      break
    case 'discovery.scan':
      return {
        installations: [
          {
            vendor:'Codex', displayName:'Codex Desktop', isCli:false, kind: 'MsixStore',
            executable: 'app/ChatGPT.exe',
            version: '26.1215.9514.0',
            packageFamilyName: 'OpenAI.Codex_demo',
            executionAlias: 'chatgpt-desktop.exe',
            capabilities: { supportsAliasLaunch: true },
          },
          ...[...s.customInstallations, 'C:\\path\\to\\codex.cmd'].map((executable) => ({
            executable,
            vendor:executable===custom?'Custom':'Codex',isCli:executable!==custom,displayName:executable===custom?'Portable':'Codex CLI',
            kind: executable === custom ? 'Custom' : 'CodexCli',
            capabilities: { supportsExeLaunch: true },
          })),
        ],
        cliConfigExists: true,
      }
    case 'legacy.preview':
      return [{ source: '%APPDATA%\\CodexProxySwitcher\\settings.json', exists: false }]
    case 'launch.start':
    case 'launch.startCli':
      return { pid: 1234, alreadyRunning: false }
    case 'window.hideToTray':
    case 'launch.createShortcut':
    case 'shell.openConfigDir':
      return true
  }
  return config
}
export function rpc<M extends Method>(
  method: M,
  ...args: Methods[M][0] extends undefined ? [] : [Methods[M][0]]
): Promise<Methods[M][1]> {
  if (!host) return Promise.resolve(structuredClone(simulate(method, args[0])) as Methods[M][1])
  const requestId = ++id
  return new Promise((resolve, reject) => {
    const timer = setTimeout(
      () => {
        pending.delete(requestId)
        reject(new Error('YL3004'))
      },
      method === 'discovery.pickExecutable' ? 181000 : method.startsWith('launch.') || method.startsWith('cage.') || method === 'usage.scan' ? 111000 : method === 'diagnostics.run' ? 61000 : 16000,
    )
    pending.set(requestId, (reply) => {
      clearTimeout(timer)
      pending.delete(requestId)
      if (reply.error || reply.result === undefined) reject(new Error(reply.error?.data ?? 'YL3999'))
      else resolve(reply.result as Methods[M][1])
    })
    host.postMessage({ jsonrpc: '2.0', id: requestId, method, params: args[0] })
  })
}
