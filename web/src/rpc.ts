export type Rule = {
  id: string
  name: string
  enabled: boolean
  priority: number
  matchType: 'ExactDomain' | 'DomainSuffix' | 'Port' | 'Default'
  pattern: string
  action: 'Direct' | 'Profile' | 'FailoverGroup' | 'Reject'
  targetId?: string | null
}
export type RuleSupplementPreview = {
  additions: Rule[]
  coveredVendors: string[]
  conflicts?: string[]
  exceedsRuleLimit?: boolean
  maxRules?: number
  canApply?: boolean
}
export type Group = { id: string; name: string; profileIds: string[]; allowDirectFallback: boolean }
export type Hotkeys = { enabled: boolean; toggleWindow: string; toggleBridge: string }
export type Health = Record<string, { state: string; error?: string; failures: number; observed: boolean }>
export type Preview = { name: string; expectedHash: string }
export type Transaction = { id: string; created: string; state: string; keys: string[]; conflicts: string[] }
export type ErrorCode =
  | 'YL1001'
  | 'YL1002'
  | 'YL2001'
  | 'YL2002'
  | 'YL3001'
  | 'YL3002'
  | 'YL3003'
  | 'YL3004'
  | 'YL3010'
  | 'YL3011'
  | 'YL3012'
  | 'YL3013'
  | 'YL3014'
  | 'YL3015'
  | 'YL3016'
  | 'YL3020'
  | 'YL3021'
  | 'YL3022'
  | 'YL3023'
  | 'YL3024'
  | 'YL4002'
  | 'YL4102'
  | 'YL4104'
  | 'YL3999'
export type Vendor = 'Codex' | 'Claude' | 'Antigravity' | 'Gemini' | 'Cursor' | 'Custom'
export type Scope = 'All' | Exclude<Vendor, 'Custom'>
export const layers = [
  'LocalNetwork',
  'ProxyConfig',
  'ProxyDns',
  'ProxyTcp',
  'ProxyHandshake',
  'ProxyAuth',
  'TunnelConnect',
  'TargetTls',
  'HttpReachability',
] as const
type Layer = (typeof layers)[number]
type DiagnosisState = 'Passed' | 'Warning' | 'Failed' | 'Skipped'
type Endpoint = {
  host: string
  port: number
  vendor: Vendor
  failedLayer: Layer | null
  failedReason: string | null
  primaryError: ErrorCode | null
  steps: {
    layer: Layer
    state: DiagnosisState
    milliseconds: number
    detail: string
    errorCode: ErrorCode | null
    httpStatus: number | null
  }[]
}
export type Report = {
  profileId: string
  bindingState: Status['bindingState']
  checkedAt: string
  environment: Snapshot | null
  endpoints: Endpoint[]
  scopeVendor: string | null
  appKey: string | null
  excludedVendors?: Exclude<Vendor, 'Custom'>[]
  vendorSummaries: {
    vendor: Vendor
    vendorName: string
    overallState: DiagnosisState
    firstFailedLayer: Layer | null
    summary: string
    endpoints: Endpoint[]
  }[]
}
export type Connection = {
  appKey: string
  appName: string
  summary: string | null
  ruleName: string | null
  groupName: string | null
  id: number
  generation: number
  profileId: string
  profileName: string
  method: string
  targetHost: string
  targetPort: number
  startedAtUtc: string
  endedAtUtc: string | null
  bytesSent: number
  bytesReceived: number
  state: 'Active' | 'Failed' | 'Closed'
  errorCode: ErrorCode | null
}
export type Connections = {
  active: Connection[]
  recent: Connection[]
  currentGeneration: number
  activeCount: number
  oldGenerationCount: number
  totalBytesSent: number
  totalBytesReceived: number
}
export type Handshake = {
  success: boolean
  latencyMs: number
  stage: 'Tcp' | 'Tls' | 'Auth' | 'Protocol' | 'Ready'
  errorCode: ErrorCode | null
  detail: string
}
export interface Status {
  generation: number
  activeProfileId: string
  enabledRules: number
  activeProfileName: string
  activeProtocol: Profile['protocol']
  bindingState: 'Unbound' | 'Listening' | 'Bound' | 'Degraded' | 'Failed'
  oldGenerationTunnels: number
  bytesSent: number
  bytesReceived: number
  lastErrorCode: ErrorCode | null
  address: string | null
  activeTunnels: number
  totalConnections: number
  establishedTunnels: number
  currentGenerationEstablishedTunnels: number
  localProxyAuthActive: boolean
  lastConnection: string | null
}
export interface Installation {
  kind:
    | 'MsixStore'
    | 'MsixOffline'
    | 'CodexCli'
    | 'ClaudeCli'
    | 'AntigravityCli'
    | 'GeminiCli'
    | 'Portable'
    | 'StandaloneExe'
    | 'Custom'
  appKey: string
  vendor: Vendor
  displayName?: string | null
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
  findings?: { scope: string; key: string; status: string; differs: boolean }[] | null
}
export type Mode = 'BridgeDirect' | 'BridgeProxy' | 'CleanLaunch' | 'FollowDefault'
export type Prefs = {
  theme: 'Dark' | 'Light' | 'System'
  language: 'zh-CN' | 'en-US'
  personaMode: 'Guardian' | 'Professional'
  minimizeToTrayOnClose: boolean
  budgetCurrency: string
  onboardingCompleted: boolean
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
  enabled: boolean
  failClosedOnLaunch: boolean
  pinExitIp: boolean
  pinnedExitIp: string | null
  tripOnIpDrift: boolean
  rejectDirectLeak: boolean
  allowedCountries: string[]
  blockedCountries: string[]
  checkIntervalSeconds: number
}
export type Identity = {
  exitIp: string
  countryCode: string | null
  region: string | null
  organization: string | null
  asn: string | null
  checkedAtUtc: string
  directLeak: boolean
  directIp: string | null
}
type CageState = 'Disabled' | 'Armed' | 'Verifying' | 'Clear' | 'Tripped'
type Trip =
  | 'None'
  | 'IpDrift'
  | 'GeoViolation'
  | 'DirectLeak'
  | 'ProxyDropped'
  | 'ProbeUnavailable'
  | 'AuthFailed'
  | 'ManualLock'
  | 'SystemResumed'
  | 'NetworkChanged'
export type Cage = {
  state: CageState
  lastTrippedAtUtc: string | null
  tripReason: Trip
  baseline: Identity | null
  lastCheck: Identity | null
  consecutiveFailures: number
  totalTrips: number
  recentEvents: {
    timestampUtc: string
    state: CageState
    reason: Trip
    previousIp: string | null
    currentIp: string | null
    countryCode: string | null
    closedConnections: number
    summary: string
  }[]
}
export type Protection = 'Verified' | 'Unverified' | 'Tripped' | 'Unprotected'
export type Reason =
  | 'None'
  | 'NotLaunchedByRelay'
  | 'ExternalInstanceRunning'
  | 'SingleInstanceReused'
  | 'UnguardedLaunchMode'
  | 'CageDisabled'
  | 'ExitNotVerified'
  | 'ProbeUnavailable'
  | 'SystemResumed'
  | 'NetworkChanged'
  | 'BridgeStopped'
  | 'CageTripped'
  | 'SharedBridge'
  | 'AwaitingTraffic'
export type ChannelConfig = {
  appKey: string
  displayName: string
  vendor: Vendor
  profileId: string | null
  isolateBridge: boolean
  useGlobalRules: boolean
  cageGuardEnabled: boolean
}
export type Channel = Pick<ChannelConfig, 'appKey' | 'displayName' | 'vendor' | 'useGlobalRules'> &
  Pick<
    Status,
    | 'generation'
    | 'bindingState'
    | 'activeTunnels'
    | 'oldGenerationTunnels'
    | 'totalConnections'
    | 'establishedTunnels'
    | 'localProxyAuthActive'
    | 'bytesSent'
    | 'bytesReceived'
    | 'lastErrorCode'
  > & {
    isolated: boolean
    configuredProfileId: string | null
    effectiveProfileId: string
    effectiveProfileName: string
    effectiveProtocol: Profile['protocol']
    bridgeAddress: string | null
    protection: Protection
    protectionReason: Reason
    exitVerified: boolean
    channelTrafficObserved: boolean
    processIdentityConfirmed: boolean
    cageState: CageState
    tripReason: Trip
    lastCheck: Identity | null
    managedRunning: boolean
    externalInstanceDetected: boolean
    managedPid: number | null
    lastLaunchedAtUtc: string | null
    effectiveRulesCount?: number
    effectiveGlobalRules?: boolean
    launchedBridgeAddress?: string | null
    staleListenerPort?: boolean
    explicitProxyArgSupported?: boolean
  }
export type Lifecycle = 'Active' | 'Paused' | 'CanceledUntilExpiry' | 'Trial' | 'Expired'
export type Plan = {
  id: string
  name: string
  vendor: Vendor
  planTier: string
  renewalDate: string
  billingCycle: 'Monthly' | 'Yearly' | 'CustomDays' | 'Prepaid'
  cycleDays: number
  autoRenew: boolean
  price: number
  currency: string
  monthlyTokenBudget: number | null
  notes: string
  lifecycleState: Lifecycle
  pausedAt: string | null
  isStudentOrPromo: boolean
  discountLabel: string | null
  promoEndsOn: string | null
  nextRenewalPrice: number | null
  exchangeRateToBase: number | null
}
export type Source = {
  source: string
  availability: 'Available' | 'NoRecords' | 'DirectoryMissing' | 'ParsePartial' | 'Unavailable' | 'Excluded'
  confidence: 'ExactIncremental' | 'Estimated' | 'ActivityOnly' | 'Unknown'
  lastEventAtUtc: string | null
  filesScanned: number
  eventsParsed: number
  skippedLines: number
  note: string | null
}
export type Forecast = {
  baseCurrency: string
  fxRatesUpdatedDate: string
  hasUnconvertedCurrencies: boolean
  currentMonthlyEquivalent: number
  nextMonthProjectedSpend: number
  upcoming30DayCashflow: number
  perCurrencyMonthly: Record<string, number>
  activeCount: number
  pausedCount: number
  canceledUntilExpiryCount: number
  expiringSoonCount: number
  priceChangeCount: number
}
type Pricing = {
  version: string
  updatedDate: string
  currency: string
  note: string
  rates: {
    modelPattern: string
    label: string
    inputPerMillion: number
    outputPerMillion: number
    cacheReadPerMillion: number
    cacheWritePerMillion: number
  }[]
}
type Tokens = {
  input: number
  cached: number
  cacheWrite: number
  output: number
  reasoning: number
  total: number
}
type Windows = { today: Tokens; fiveHours: Tokens; sevenDays: Tokens; thirtyDays: Tokens }
export type Rate = {
  usedPercent: number
  windowMinutes: number
  resetsAt: string | null
  remainingSeconds: number | null
}
export type Usage = {
  scannedAt: string
  skipped: number
  codex: Windows
  claude: Windows
  rateLimits: {
    timestamp: string
    planType: string | null
    primary: Rate | null
    secondary: Rate | null
    credits: { balance: string | null; unlimited: boolean; hasCredits: boolean } | null
  } | null
  codexStatus: Source | null
  claudeStatus: Source | null
  geminiStatus: Source | null
  excludedVendors?: Exclude<Vendor, 'Custom'>[]
  pricingTable: Pricing | null
  forecast: Forecast | null
  models: {
    model: string
    tokens: Tokens
    sharePercent: number
    estimatedUsd: number
    pricingMatched: boolean
    estimatedUsdNullable: number | null
  }[]
  activity: { source: string; entries: number; day: number; week: number; month: number }[]
  subscriptions: {
    plan: Plan
    daysRemaining: number
    progressPercent: number
    expiryStatus: 'Active' | 'ExpiringSoon' | 'Critical' | 'Expired'
    lifecycleState: Lifecycle
    hasPriceChange: boolean
    promoEndingSoon: boolean
    effectiveNextPrice: number
    statusHint: string | null
  }[]
}
export type Config = {
  settings: {
    hasIpPurityApiKey: boolean
    updatePreferences: ReleasePreferences
    schemaVersion: number
    clientChannels: ChannelConfig[]
    cagePolicy: Policy
    subscriptions: Plan[]
    rules: Rule[]
    failoverGroups: Group[]
    hotkeys: Hotkeys
    activeProfileId: string
    uiPreferences: Prefs
    profiles: Profile[]
    customInstallations: string[]
    excludedVendors?: Exclude<Vendor, 'Custom'>[]
  }
  warning?: { code: string; quarantinePath: string; restoredBackup: boolean } | null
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
export type LaunchOutcome = {
  pid: number | null
  alreadyRunning: boolean
  externalInstanceDetected: boolean
  appKey: string | null
  laneAddress: string | null
  protection: Protection
  protectionReason: Reason
  singleInstanceReused: boolean
  explicitProxyArgInjected?: boolean
}
export type VersionInfo = {
  version: string
  changelog: { version: string; highlightsZh: string[]; highlightsEn: string[] }[]
  upgradeNoteZh: string
  upgradeNoteEn: string
  rollbackNoteZh: string
  rollbackNoteEn: string
}
export type WaveAErrorCode = ErrorCode | 'YL4104'
export type IpNetworkType = 'Unknown' | 'Residential' | 'Isp' | 'Mobile' | 'Business' | 'Datacenter'
export type IpPurityGrade = 'Unknown' | 'Clean' | 'Good' | 'Moderate' | 'HighRisk'
export type AiAvailabilityState =
  | 'Unknown'
  | 'Available'
  | 'RegionRestricted'
  | 'RateLimited'
  | 'Blocked'
  | 'Unreachable'

export type AiAvailabilityCheck = {
  vendor: Exclude<Vendor, 'Custom'>
  displayName: string
  state: AiAvailabilityState
  httpStatus: number | null
  edgeLoc: string | null
  edgeColo: string | null
  latencyMs: number
  summary: string
}

export type IpPurityReport = {
  profileId: string
  profileName: string
  appKey: string | null
  exitIp: string | null
  countryCode: string | null
  countryName: string | null
  region: string | null
  city: string | null
  asn: string | null
  organization: string | null
  networkType: IpNetworkType
  isResidential: boolean | null
  isHosting: boolean | null
  isProxyOrVpn: boolean | null
  isTor: boolean | null
  isAbuser: boolean | null
  riskScore: number | null
  purityScore: number | null
  grade: IpPurityGrade
  providerSource: string
  hasDeepIntel: boolean
  cloudflareExitIp: string | null
  cloudflareLoc: string | null
  cloudflareColo: string | null
  routeConsistent: boolean | null
  services: AiAvailabilityCheck[]
  checkedAtUtc: string
  error: string | null
  disclaimer: string
  excludedVendors?: Exclude<Vendor, 'Custom'>[]
}

export type UpdateRouteMode = 'ProxyFirst' | 'DirectGitHub' | 'Mirror'
export type UpdateMirrorPreset = 'GhFast' | 'GhProxy' | 'Custom'
export type UpdateDownloadStage =
  | 'Idle'
  | 'Checking'
  | 'Downloading'
  | 'Verifying'
  | 'ReadyToInstall'
  | 'Launching'
  | 'Failed'
  | 'Cancelled'

// 现有 UpdatePreferences 是 UI 偏好补丁。单独命名更新线路偏好。
export type ReleasePreferences = {
  routeMode: UpdateRouteMode
  mirrorPreset: UpdateMirrorPreset
  customMirrorPrefix: string | null
  autoCheckOnStartup: boolean
}

export type SettingsResult = Config & {
  settings: {
    hasIpPurityApiKey: boolean
    updatePreferences: ReleasePreferences
  }
}

export type UpdateCheckResult = {
  currentVersion: string
  latestVersion: string | null
  hasUpdate: boolean
  releaseUrl: string
  publishedAtUtc: string | null
  summary: string | null
  error: string | null
  routeUsed: string | null
  installerAssetName: string | null
  installerDownloadUrl: string | null
  installerSizeBytes: number | null
  portableSizeBytes?: number | null
  portableAssetName: string | null
  portableDownloadUrl: string | null
  checksumsDownloadUrl: string | null
  isInstalledMode: boolean
}

export type UpdateDownloadStatus = {
  stage: UpdateDownloadStage
  targetVersion: string | null
  assetName: string | null
  routeUsed: string | null
  downloadedBytes: number
  totalBytes: number | null
  progressPercent: number
  bytesPerSecond: number
  verifiedSha256: string | null
  checksumSource: string | null
  provenanceSource?: string | null
  provenanceVerified?: boolean
  error: string | null
  errorCode: WaveAErrorCode | null
}

type Check = [{ routeMode?: UpdateRouteMode } | undefined, UpdateCheckResult]
type Empty = Record<string, never> | undefined
export type WaveAMethods = {
  'purity.check': [
    { profileId?: string; appKey?: string; excludedVendors?: Exclude<Vendor, 'Custom'>[] } | undefined,
    IpPurityReport,
  ]
  'purity.setApiKey': [{ apiKey: string; clear?: false } | { clear: true }, SettingsResult]
  'updates.savePreferences': [ReleasePreferences, SettingsResult]
  'updates.check': Check
  'system.checkUpdate': Check
  'updates.download': [{ assetKind?: 'Installer' | 'Portable' } | undefined, UpdateDownloadStatus]
  'updates.status': [Empty, UpdateDownloadStatus]
  'updates.cancel': [Empty, UpdateDownloadStatus]
  'updates.apply': [{ silent?: boolean } | undefined, { launched: boolean; path: string }]
  'shell.openUpdatesDir': [Empty, boolean]
  'settings.get': [undefined, SettingsResult]
  'system.getBootstrap': [
    undefined,
    {
      app: string
      version: string
      hotkeyConflict: boolean
      bridge: Status
      config: SettingsResult
      update: UpdateCheckResult | null
    },
  ]
}

export type Backup = { fileName: string; createdAtUtc: string; sizeBytes: number }
export type ImportPreview = {
  token: string
  sourceName: string
  exportedAtUtc: string | null
  sourceAppVersion: string | null
  profileCount: number
  ruleCount: number
  failoverGroupCount: number
  channelCount: number
  subscriptionCount: number
  needsCredentialReentry: boolean
  warnings: string[]
}
type Target = { appKey?: string }
type Changed = { config: Config; status: Channel }
type OptionalPrefs = Partial<Pick<Prefs, 'budgetCurrency' | 'onboardingCompleted'>> & {
  hotkeys?: Hotkeys
  excludedVendors?: Exclude<Vendor, 'Custom'>[]
}
type PreferencesPatch = OptionalPrefs &
  (
    | { budgetCurrency: string }
    | { onboardingCompleted: boolean }
    | { hotkeys: Hotkeys }
    | { excludedVendors: Exclude<Vendor, 'Custom'>[] }
  )
type UpdatePreferences = Omit<Prefs, 'budgetCurrency' | 'onboardingCompleted'> & OptionalPrefs
export type Methods = WaveAMethods & {
  'channels.list': [undefined, Channel[]]
  'channels.save': [ChannelConfig, Changed]
  'channels.delete': [{ appKey: string }, Config]
  'channels.activate': [
    { appKey: string; profileId: string | null; switchMode: 'Graceful' | 'ReconnectOld' },
    Changed,
  ]
  'channels.verifyNow': [Target, Cage]
  'channels.pinCurrent': [Target, Cage]
  'channels.panicTrip': [Target, Cage]
  'channels.resetBreaker': [Target & { acceptNewIp?: boolean }, Cage]
  'channels.reconnectOld': [Target, { closed: number; bridge: Status }]
  'subscriptions.setLifecycle': [{ id: string; lifecycleState: Lifecycle }, Config]
  'config.exportBackup': [
    { toBackupDir: boolean },
    { path: string | null; fileName: string | null; savedToDisk: boolean },
  ]
  'config.importPreview': [{ json?: string; sourceName?: string } | undefined, ImportPreview | null]
  'config.importApply': [{ token: string }, { config: Config; rollbackBackupFile: string }]
  'config.listBackups': [undefined, Backup[]]
  'config.restoreBackup': [{ fileName: string }, { config: Config; previousBackupFile: string }]
  'system.getVersionInfo': [undefined, VersionInfo]
  'cage.status': [undefined, Cage]
  'cage.panicTrip': [undefined, Cage]
  'cage.verifyNow': [undefined, Cage]
  'cage.pinCurrent': [undefined, Cage]
  'cage.resetBreaker': [{ acceptNewIp: boolean }, Cage]
  'cage.updatePolicy': [Policy, Config]
  'usage.scan': [undefined, Usage]
  'subscriptions.save': [Plan, Config]
  'subscriptions.delete': [{ id: string }, Config]
  'subscriptions.renew': [{ id: string }, Config]
  'rules.applyMultiAiPreset': [{ targets: { vendor: string; action: string; targetId: string }[] }, Config]
  'rules.previewSupplement': [undefined, RuleSupplementPreview]
  'rules.applySupplement': [undefined, Config]
  'discovery.scan': [undefined, Scan]
  'discovery.pickExecutable': [undefined, { path?: string }]
  'discovery.addCustom': [{ path: string }, Config]
  'discovery.removeCustom': [{ path: string }, Config]
  'bridge.status': [undefined, Status]
  'bridge.toggle': [{ enabled: boolean }, Status]
  'env.inspect': [undefined, Snapshot]
  'settings.update': [UpdatePreferences | PreferencesPatch, Config]
  'rules.list': [undefined, Rule[]]
  'rules.save': [Rule, Config]
  'rules.delete': [{ id: string }, Config]
  'rules.applyPreset': [{ proxyTargetId: string }, Config]
  'failover.list': [undefined, Group[]]
  'failover.save': [Group, Config]
  'failover.delete': [{ id: string }, Config]
  'failover.health': [undefined, Health]
  'diagnostics.run': [
    ({ id: string; appKey?: string } | { id?: string; appKey: string }) & {
      vendor?: Scope
      excludedVendors?: Exclude<Vendor, 'Custom'>[]
    },
    Report,
  ]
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
  'profiles.activate': [
    { id: string; switchMode: 'Graceful' | 'ReconnectOld' },
    {
      config: Config
      bridge: Status
      switchResult: {
        generation: number
        activeProfileId: string
        remainingOldConnections: number
        closedOldConnections: number
      }
    },
  ]
  'profiles.testHandshake': [{ id: string }, Handshake]
  'bridge.connections': [Target | undefined, Connections]
  'bridge.reconnectOld': [undefined, { bridge: Status; closed: number }]
  'bridge.closeConnection': [{ id: number; appKey?: string }, { bridge: Status; closed: boolean }]
  'profiles.testTcp': [{ id: string }, { latencyMs: number }]
  'profiles.scanLocal': [undefined, Candidate[]]
  'legacy.preview': [undefined, Legacy[]]
  'legacy.import': [{ source: string }, Config]
  'launch.start': [{ mode: Mode; target?: string }, LaunchOutcome]
  'launch.startCli': [{ mode: Mode; workingDirectory?: string; target?: string; localProxyAuth?: boolean }, LaunchOutcome]
  'launch.createShortcut': [undefined, boolean]
  'shell.openConfigDir': [undefined, boolean]
  'window.hideToTray': [undefined, boolean]
}
type Method = keyof Methods
interface Response {
  id: number
  jsonrpc: '2.0'
  result?: unknown
  error?: { data: ErrorCode; message: string; code: number }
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

export const initial: Config = {
  settings: {
    cagePolicy: {
      enabled: false,
      failClosedOnLaunch: true,
      pinExitIp: true,
      pinnedExitIp: null,
      tripOnIpDrift: true,
      rejectDirectLeak: true,
      allowedCountries: [],
      blockedCountries: ['CN', 'HK', 'MO', 'RU', 'KP', 'IR', 'BY'],
      checkIntervalSeconds: 120,
    },
    hasIpPurityApiKey: false,
    updatePreferences: {
      routeMode: 'ProxyFirst',
      mirrorPreset: 'GhFast',
      customMirrorPrefix: null,
      autoCheckOnStartup: false,
    },
    schemaVersion: 1,
    clientChannels: [],
    subscriptions: [],
    hotkeys: { enabled: false, toggleWindow: 'Ctrl+Alt+Y', toggleBridge: 'Ctrl+Alt+Shift+Y' },
    rules: [],
    failoverGroups: [],
    activeProfileId: 'direct',
    uiPreferences: {
      theme: 'Dark',
      language: 'zh-CN',
      personaMode: 'Guardian',
      minimizeToTrayOnClose: true,
      budgetCurrency: 'USD',
      onboardingCompleted: false,
    },
    profiles: [{ id: 'direct', name: 'Direct', host: '', port: 0, protocol: 'Direct', notes: '' }],
    customInstallations: [],
    excludedVendors: [],
  },
}
const simulation = preview
  ? import('./preview').then((module) =>
      module.createPreview(initial, new URLSearchParams(window.location?.search).has('setup')),
    )
  : null
export function rpc<M extends Method>(
  method: M,
  ...args: undefined extends Methods[M][0] ? [Methods[M][0]?] : [Methods[M][0]]
): Promise<Methods[M][1]> {
  if (!host) return simulation!.then((simulate) => structuredClone(simulate(method, args[0])) as Methods[M][1])
  const requestId = ++id
  return new Promise((resolve, reject) => {
    const timer = setTimeout(
      () => {
        pending.delete(requestId)
        reject(new Error('YL3004'))
      },
      ['discovery.pickExecutable', 'config.exportBackup', 'config.importPreview'].includes(method)
        ? 181000
        : method.startsWith('channels.') ||
            method.startsWith('launch.') ||
            method.startsWith('cage.') ||
            method === 'usage.scan'
          ? 111000
          : method === 'purity.check' || method === 'updates.apply'
            ? 65000
            : method === 'updates.check'
              ? 35000
              : method === 'updates.download'
                ? 30000
                : method === 'diagnostics.run'
                  ? 61000
                  : 16000,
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
