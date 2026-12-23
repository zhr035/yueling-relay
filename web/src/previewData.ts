import {
  layers,
  type Installation,
  type Report,
  type Scope,
  type Status,
  type VersionInfo,
  type Vendor,
} from './rpc'
export const version: VersionInfo = {
  version: '2.2.1',
  upgradeNoteZh: '升级前请备份配置，导入后重新输入代理凭据。',
  upgradeNoteEn: 'Back up first and re-enter proxy credentials after import.',
  rollbackNoteZh: '回退请使用原版本配置快照。',
  rollbackNoteEn: 'Use a matching snapshot to roll back.',
  changelog: [
    {
      version: '2.2.1',
      highlightsZh: ['Google/Cursor 规则补齐与独立通道规则继承修复', '桌面动态代理参数、退出保护与按厂商排除'],
      highlightsEn: ['Google/Cursor rule supplement and isolated-channel rule inheritance', 'Dynamic desktop proxy arg, exit dependency protection and vendor exclusions'],
    },
    {
      version: '2.2.0',
      highlightsZh: ['一键启动与剩余额度', '出口 IP 检测与应用内更新'],
      highlightsEn: ['One-click launch and remaining quota', 'Exit IP checks and in-app updates'],
    },
    {
      version: '2.1.0',
      highlightsZh: ['独立通道与五厂商体检', '增量用量、订阅预测和无凭据备份'],
      highlightsEn: [
        'Isolated channels and five-vendor diagnostics',
        'Incremental usage, forecasts and credential-free backups',
      ],
    },
    {
      version: '2.0.0',
      highlightsZh: ['结界守卫与订阅台账'],
      highlightsEn: ['Cage Guard and subscription ledger'],
    },
    {
      version: '1.0.0',
      highlightsZh: ['本地回环桥与隔离启动'],
      highlightsEn: ['Loopback bridge and isolated launch'],
    },
  ],
}
export const vendors: Exclude<Vendor, 'Custom'>[] = ['Codex', 'Claude', 'Gemini', 'Antigravity', 'Cursor']
// Simulated launches in installation order. Only successful connections supply traffic evidence.
export const sampleChannels = [
  { profileId: 'tokyo', scenario: 'connected' },
  { profileId: 'sg', scenario: 'networkChanged' },
  { profileId: 'local', scenario: 'idle' },
  { profileId: null, scenario: 'external' },
  { profileId: null, scenario: 'shared' },
] as const
export const custom = '%ProgramFiles%\\Demo\\Portable.exe'
export function installations(withCustom: boolean): Installation[] {
  const apps: Vendor[] = withCustom ? [...vendors, 'Custom'] : vendors
  return apps.map((vendor, i) => {
    const executable =
      vendor === 'Custom'
        ? custom
        : '%ProgramFiles%\\' + vendor + '\\' + vendor + (vendor === 'Gemini' ? '.cmd' : '.exe')
    const appUserModelId = i === 0 ? 'Demo.Codex!App' : undefined
    return {
      vendor,
      appKey: (appUserModelId ?? executable).toLowerCase(),
      executable,
      appUserModelId,
      displayName: ['Codex Desktop', 'Claude Desktop', 'Gemini CLI', 'Antigravity', 'Cursor', 'Portable'][i],
      kind:
        i === 0
          ? 'MsixStore'
          : vendor === 'Gemini'
            ? 'GeminiCli'
            : vendor === 'Custom'
              ? 'Custom'
              : 'StandaloneExe',
      isCli: vendor === 'Gemini',
      capabilities: { supportsAliasLaunch: i === 0, supportsExeLaunch: i !== 0 },
      packageFamilyName: i === 0 ? 'Demo.Codex' : undefined,
    }
  })
}
export function diagnose(
  scope: Scope,
  profileId: string,
  bindingState: Status['bindingState'],
  appKey?: string,
  excludedVendors: Exclude<Vendor, 'Custom'>[] = [],
): Report {
  const vendorSummaries: Report['vendorSummaries'] = vendors
    .filter((v) => !excludedVendors.includes(v) && (scope === 'All' || scope === v))
    .map((vendor) => {
      const auth = vendor === 'Claude' && profileId !== 'direct'
      const http = { Codex: 401, Claude: 200, Gemini: 429, Antigravity: 403, Cursor: 200 }[vendor]
      const overallState = auth ? 'Failed' : http > 401 ? 'Warning' : 'Passed'
      const firstFailedLayer = auth ? 'ProxyAuth' : http > 401 ? 'HttpReachability' : null
      const detail = auth
        ? 'ProxyAuthFailed'
        : http === 429
          ? 'RateLimited'
          : http === 403
            ? 'AccessDenied'
            : http === 401
              ? 'AuthenticationRequired'
              : 'Reachable'
      const endpoints: Report['endpoints'] = ['api', 'auth'].map((prefix) => ({
        host: prefix + '.' + vendor.toLowerCase() + '.example',
        port: 443,
        vendor,
        failedLayer: firstFailedLayer,
        failedReason: firstFailedLayer ? detail : null,
        primaryError: auth ? 'YL3010' : null,
        steps: layers.map((layer, i) => {
          const skipped = (auth && i > 5) || (profileId === 'direct' && i >= 2 && i <= 5)
          return {
            layer,
            state: skipped ? 'Skipped' : layer === firstFailedLayer ? overallState : 'Passed',
            milliseconds: skipped ? 0 : [1, 1, 7, 22, 14, 3, 48, 32, 61][i],
            detail: skipped ? 'Skipped' : layer === firstFailedLayer || i === 8 ? detail : 'OK',
            httpStatus: !skipped && i === 8 ? http : null,
            errorCode: auth && i === 5 ? 'YL3010' : null,
          }
        }),
      }))
      return {
        vendor,
        vendorName: vendor,
        overallState,
        firstFailedLayer,
        summary: firstFailedLayer ? detail : 'Passed',
        endpoints,
      }
    })
  return {
    checkedAt: new Date().toISOString(),
    vendorSummaries,
    endpoints: vendorSummaries.flatMap((v) => v.endpoints),
    profileId,
    bindingState,
    appKey: appKey ?? null,
    scopeVendor: scope,
    excludedVendors,
    environment: {
      process: [],
      user: [],
      hkcuWrites: 0,
      findings: [{ scope: 'HKCU', key: 'HTTP_PROXY', status: 'Unset', differs: false }],
    },
  }
}
