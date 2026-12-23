import type {
  AiAvailabilityCheck,
  IpPurityReport,
  Profile,
  ReleasePreferences,
  UpdateCheckResult,
  UpdateDownloadStatus,
  UpdateRouteMode,
} from './rpc'
import { version } from './previewData'

export function samplePurity(
  profile: Profile,
  appKey: string | null,
  deep: boolean,
  excludedVendors: AiAvailabilityCheck['vendor'][] = [],
): IpPurityReport {
  const sg = profile.id === 'sg'
  const exitIp = sg ? '203.0.113.18' : '198.51.100.24',
    countryCode = sg ? 'SG' : 'JP',
    city = sg ? 'Singapore' : 'Tokyo'
  const vendors: AiAvailabilityCheck['vendor'][] = ['Claude', 'Codex', 'Gemini', 'Antigravity', 'Cursor']
  const activeVendors = vendors.filter((v) => !excludedVendors.includes(v))
  const hasEdge = activeVendors.includes('Claude') || activeVendors.includes('Codex')
  return {
    profileId: profile.id,
    profileName: profile.name,
    appKey,
    exitIp,
    countryCode,
    countryName: sg ? 'Singapore' : 'Japan',
    region: city,
    city: sg ? city : 'Chiyoda',
    asn: 'AS64496',
    organization: 'Demo Fiber',
    networkType: sg ? 'Datacenter' : 'Residential',
    isResidential: !sg,
    isHosting: sg,
    isProxyOrVpn: deep ? sg : null,
    isTor: deep ? false : null,
    isAbuser: deep ? false : null,
    riskScore: sg ? 55 : 8,
    purityScore: sg ? 45 : 92,
    grade: sg ? 'Moderate' : 'Clean',
    providerSource: deep ? 'ipapi.is' : 'IPPure',
    hasDeepIntel: deep,
    cloudflareExitIp: hasEdge ? '198.51.100.24' : null,
    cloudflareColo: hasEdge ? 'NRT' : null,
    cloudflareLoc: hasEdge ? 'JP' : null,
    routeConsistent: hasEdge ? !sg : null,
    services: activeVendors.map((vendor) => {
      const i = vendors.indexOf(vendor)
      return {
        vendor,
        displayName: vendor,
        state: i === 2 ? 'RateLimited' : 'Available',
        httpStatus: [200, 401, 429, 200, 200][i],
        edgeLoc: i > 1 ? null : i === 0 ? 'JP' : countryCode,
        edgeColo: i > 1 ? null : i === 0 || !sg ? 'NRT' : 'SIN',
        latencyMs: [93, 78, 166, 107, 82][i],
        summary: i === 2 ? 'Rate limited' : 'Reachable',
      }
    }),
    checkedAtUtc: new Date().toISOString(),
    error: null,
    disclaimer:
      '第三方风险预估仅供参考，非厂商官方封禁裁决。匿名探测仅反映当前网络可达性，不保证账号或模型可用。',
    excludedVendors,
  }
}

export function previewUpdates() {
  let latest: UpdateCheckResult | null = null
  const releaseUrl = 'https://github.com/zhr035/yueling-relay/releases/tag/v2.3.0'
  const base = releaseUrl.replace('/tag/', '/download/') + '/'
  const prefix = 'YueLingRelay-v2.3.0-win-x64-'
  const check = (route: UpdateRouteMode, en: boolean): UpdateCheckResult =>
    (latest = {
      currentVersion: version.version,
      latestVersion: '2.3.0',
      hasUpdate: true,
      releaseUrl,
      publishedAtUtc: new Date().toISOString(),
      summary: en
        ? 'Preview · Faster app discovery and clearer connection history.'
        : '预览 · 更快找到已安装的工具，连接记录更清晰。',
      error: null,
      routeUsed: route === 'ProxyFirst' ? 'ProxyBridge' : 'DirectGitHub',
      installerAssetName: prefix + 'Setup.exe',
      installerDownloadUrl: base + prefix + 'Setup.exe',
      installerSizeBytes: 24 * 1048576,
      portableAssetName: prefix + 'portable.zip',
      portableDownloadUrl: base + prefix + 'portable.zip',
      checksumsDownloadUrl: base + 'SHA256SUMS.txt',
      isInstalledMode: true,
    })
  const idle: UpdateDownloadStatus = {
    stage: 'Idle',
    targetVersion: null,
    assetName: null,
    routeUsed: null,
    downloadedBytes: 0,
    totalBytes: null,
    progressPercent: 0,
    bytesPerSecond: 0,
    verifiedSha256: null,
    checksumSource: null,
    provenanceSource: null,
    provenanceVerified: false,
    error: null,
    errorCode: null,
  }
  let state = idle
  const active = () => ['Checking', 'Downloading', 'Verifying'].includes(state.stage)
  function download(p: ReleasePreferences, portable: boolean, en: boolean) {
    if (active()) return state
    const release = latest ?? check(p.routeMode, en)
    const mirror = { GhFast: 'ghfast.top', GhProxy: 'gh-proxy.com', Custom: 'mirror.example' }[p.mirrorPreset]
    state = {
      ...idle,
      stage: 'Checking',
      targetVersion: release.latestVersion,
      assetName: portable ? release.portableAssetName : release.installerAssetName,
      totalBytes: portable ? 32 * 1048576 : release.installerSizeBytes,
      routeUsed:
        p.routeMode === 'Mirror'
          ? 'Mirror:' + mirror
          : p.routeMode === 'ProxyFirst'
            ? 'ProxyBridge'
            : 'DirectGitHub',
      provenanceSource: p.routeMode === 'ProxyFirst' ? 'ProxyBridge' : 'DirectGitHub',
      checksumSource: p.routeMode === 'ProxyFirst' ? 'ProxyBridge' : 'DirectGitHub',
    }
    return state
  }
  function status() {
    if (state.stage === 'Verifying')
      state = { ...state, stage: 'ReadyToInstall', verifiedSha256: 'ad87c43162ff093b'.repeat(4) }
    else if (active()) {
      const percent = state.progressPercent + 10
      state = {
        ...state,
        provenanceVerified: true,
        stage: percent === 100 ? 'Verifying' : 'Downloading',
        progressPercent: percent,
        downloadedBytes: Math.round((state.totalBytes! * percent) / 100),
        bytesPerSecond: percent === 100 ? 0 : state.totalBytes! / 4,
      }
    }
    return state
  }
  return {
    check,
    download,
    status,
    get latest() {
      return latest
    },
    cancel: () => (active() ? (state = { ...state, stage: 'Cancelled', bytesPerSecond: 0 }) : state),
    apply: () => {
      if (state.stage !== 'ReadyToInstall' || !state.provenanceVerified) throw Error('YL4104')
      const launched = state.assetName!.endsWith('.exe')
      if (launched) state = idle
      return { launched, path: '%LOCALAPPDATA%\\YueLingRelay\\updates' + (launched ? '\\' + prefix + 'Setup.exe' : '') }
    },
  }
}
