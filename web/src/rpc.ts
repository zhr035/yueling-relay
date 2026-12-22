export interface Status {
  address: string | null
  activeTunnels: number
  totalConnections: number
  lastConnection: string | null
}
interface Installation {
  kind: 'MsixStore' | 'MsixOffline' | 'CodexCli' | 'Portable' | 'StandaloneExe' | 'Custom'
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
interface Key { key: string; present: boolean; hash: string | null }
export interface Snapshot { process: Key[]; user: Key[]; hkcuWrites: number }
interface Methods {
  'system.getBootstrap': { app: string; bridge: Status }
  'discovery.scan': Scan
  'bridge.status': Status
  'bridge.toggle': Status
  'env.inspect': Snapshot
}
type Method = keyof Methods
interface Response { id: number; jsonrpc: '2.0'; result?: Methods[Method]; error?: { data: string; message: string } }
interface WebView {
  postMessage(request: { jsonrpc: '2.0'; id: number; method: Method; params?: { enabled: boolean } }): void
  addEventListener(type: 'message', callback: (event: MessageEvent<Response>) => void): void
}
const host = (window as Window & { chrome?: { webview?: WebView } }).chrome?.webview
export const preview = !host
let id = 0
const pending = new Map<number, (reply: Response) => void>()
host?.addEventListener('message', ({ data }) => {
  if (data.jsonrpc === '2.0') pending.get(data.id)?.(data)
})

const keys = ['HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY'].map(key => ({ key, present: false, hash: null }))
const mock: Status = { address: null, activeTunnels: 0, totalConnections: 0, lastConnection: null }
const sample: Scan = {
  installations: [
    { kind: 'MsixStore', executable: 'app/ChatGPT.exe', version: '26.1215.9514.0',
      packageFamilyName: 'OpenAI.Codex_2p2nqsd0c76g0', executionAlias: 'chatgpt-desktop.exe',
      capabilities: { supportsAliasLaunch: true, supportsExeLaunch: false } },
    ...['cmd', 'ps1'].map(ext => ({ kind: 'CodexCli' as const, executable: '%APPDATA%\\npm\\codex.' + ext,
      capabilities: { supportsAliasLaunch: false, supportsExeLaunch: false } })),
  ], cliConfigExists: true, legacyConfigExists: true,
}

export function rpc<M extends Method>(method: M,
  ...args: M extends 'bridge.toggle' ? [{ enabled: boolean }] : []): Promise<Methods[M]> {
  if (!host) {
    if (method === 'bridge.toggle') mock.address = args[0]?.enabled ? '127.0.0.1:52160' : null
    const fallback: Methods = {
      'system.getBootstrap': { app: 'YueLing Relay', bridge: { ...mock } },
      'discovery.scan': sample, 'bridge.status': { ...mock }, 'bridge.toggle': { ...mock },
      'env.inspect': { process: keys, user: keys, hkcuWrites: 0 },
    }
    return Promise.resolve(fallback[method])
  }
  const requestId = ++id
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      pending.delete(requestId)
      reject(new Error('宿主响应超时'))
    }, 13000)
    pending.set(requestId, reply => {
      clearTimeout(timer)
      pending.delete(requestId)
      if (reply.error || !reply.result) reject(new Error(reply.error?.data ?? '响应异常'))
      else resolve(reply.result as Methods[M])
    })
    host.postMessage({ jsonrpc: '2.0', id: requestId, method, params: args[0] })
  })
}
