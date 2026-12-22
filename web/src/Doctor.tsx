import { useState } from 'react'
import { Copy, Download, FolderOpen, Stethoscope } from 'lucide-react'
import { rpc, type Report, type Snapshot } from './rpc'
import type { PanelProps } from './Rules'

export function Findings({env,t}:{env?:Snapshot; t:PanelProps['t']}) {
  const labels:Record<string,string> = { Present:t('已设置','Set'), Unset:t('未设置','Unset'), Unknown:t('无法解析','Unknown'),
    NoListener:t('未发现监听，请核实端口','No listener, verify port'), Listening:t('正在监听','Listening') }
  return <details className="card compact">
    <summary>{t('只读环境比对','Read-only environment comparison')} · HKCU / HKLM / WinINET</summary>
    {!env?.findings && <p>{t('未取得快照','Snapshot unavailable')}</p>}
    {env?.findings?.map((f,i)=><div key={i} className="row line">
      <span>{f.scope} · {f.key}</span><span className={f.differs || f.status==='NoListener'?'warn':''}>
        {labels[f.status]} {f.differs && t('· 配置不同','· differs')}</span></div>)}
  </details>
}

export function Doctor({config,t,run,say,report,start}: PanelProps & {report?:Report; start:(id:string)=>void}) {
  const [id,select] = useState(config.settings.profiles.some(p=>p.id===report?.profileId) ? report!.profileId : config.settings.activeProfileId)
  const [summary,show] = useState('')
  const [logs,setLogs] = useState<string[]>()
  const bindings:Record<string,string> = { Unbound:t('未启动','Stopped'), Listening:t('监听中','Listening'),
    Bound:t('已绑定','Bound'), Degraded:t('上游异常','Upstream error'), Failed:t('启动失败','Start failed') }
  const layers:Record<string,[string,string]> = {
    LocalNetwork:[t('本机网络','Network'),t('检查网络适配器和连接。','Check the network adapter.')],
    ProxyConfig:[t('代理配置','Configuration'),t('检查协议、主机和已保存的凭据。','Verify protocol, host and saved credentials.')],
    ProxyDns:['DNS',t('检查代理域名和 DNS 解析。','Check proxy hostname and DNS.')],
    ProxyTcp:['TCP',t('确认代理已启动，核对端口与防火墙。','Check listener, port and firewall.')],
    ProxyHandshake:[t('代理握手','Handshake'),t('确认 TLS 证书与代理协议。','Verify proxy certificate and protocol.')],
    ProxyAuth:[t('代理认证','Proxy authentication'),t('重新保存代理凭据后测活。','Save credentials again and test the profile.')],
    TunnelConnect:[t('目标隧道','Tunnel'),t('检查目标地址、出口与 CONNECT 权限。','Check destination, egress and CONNECT permissions.')],
    TargetTls:[t('目标证书','Target TLS'),t('检查时钟、证书名称、信任链和 HTTPS 拦截。','Check clock, hostname, trust chain and TLS interception.')],
    HttpReachability:['HTTP',t('检查服务状态与访问权限。','Check service availability and access.')]
  }
  const tips:Record<string,string> = {
    CertificateNameMismatch:t('证书名称与目标不符，请核对域名并检查 HTTPS 拦截。','Certificate name mismatch. Check the host and TLS interception.'),
    CertificateChainError:t('证书链校验失败，请核对系统时钟与受信任的签发机构。','Certificate chain rejected. Check the clock and trusted issuers.'),
    AuthenticationRequired:t('通路可达，服务要求鉴权。','Reachable. Service authentication required.'),
    AccessDenied:t('服务端拒绝，请核对权限与服务地区。','Access denied. Verify permissions and service region.'),
    RateLimited:t('请求受限，请稍后重试。','Rate limited. Retry later.'),
    ServerError:t('服务端异常，请稍后检查服务状态。','Server error. Check service status later.')
  }
  const states:Record<string,string> = {Passed:t('通过','Passed'), Failed:t('失败','Failed'), Warning:t('注意','Warning'), Skipped:t('跳过','Skipped')}
  return <>
    <h1>{t('网络医生','Network doctor')}</h1>
    <section className="card stack compact">
      <h2><Stethoscope/>OpenAI / Codex · {t('九层体检','Nine-layer check')}</h2>
      <p>{config.settings.uiPreferences.personaMode==='Guardian'?t('我只用所选出口发送 HEAD，不读取登录文件，也不消耗 Token。','I’ll send HEAD through this route without reading sign-in files or using tokens.')
        :t('独立测试所选出口。仅发送 HEAD，不读取登录文件，不消耗 Token。','Tests this route independently via HEAD. No sign-in files or tokens used.')}</p>
      <div className="row"><select aria-label={t('诊断出口','Diagnostic route')} value={id} onChange={e=>select(e.target.value)}>
        {config.settings.profiles.map(p=><option key={p.id} value={p.id}>{p.name}</option>)}</select>
        <button className="primary" onClick={()=>{show('');start(id)}}>{t('开始体检','Run checks')}</button></div>
      <div className="actions">
        <button onClick={()=>run(async()=>{const result=await rpc('diagnostics.exportReport');show(result.markdown);say(result.fileName)})}>
          <Download/>{t('导出脱敏报告','Export redacted report')}</button>
        <button onClick={()=>run(async()=>{
          const text = summary || (await rpc('diagnostics.exportReport')).markdown
          show(text); await navigator.clipboard.writeText(text); say(t('已复制摘要','Summary copied'))
        })}><Copy/>{t('复制摘要','Copy summary')}</button>
        <button onClick={()=>run(async()=>{await rpc('shell.openReportsDir')})}><FolderOpen/>{t('报告目录','Reports')}</button>
        <button onClick={()=>run(async()=>setLogs(await rpc('logs.recent')))}>{t('最近日志','Recent logs')}</button>
      </div>
      {summary && <pre>{summary}</pre>}
      {logs && <pre>{logs.join('\n') || '—'}</pre>}
    </section>
    {report && <>
      <p>{new Date(report.checkedAt).toLocaleString()} · {config.settings.profiles.find(p=>p.id===report.profileId)?.name ?? '—'} · {bindings[report.bindingState]}</p>
      <Findings env={report.environment} t={t}/>
      {report.endpoints.map(endpoint=><section className="card stack compact" key={endpoint.host}>
        <h2>{endpoint.host}:{endpoint.port}</h2>
        <ol className="timeline">{endpoint.steps.map((s,i)=>{
          const [label,advice] = layers[s.layer]
          const alert = ['Warning','Failed'].includes(s.state)
          const tip = tips[s.detail] ?? (alert ? advice : '')
          return <li key={s.layer} className={alert?'warn':s.state==='Passed'?'good':''}>
            <div className="row"><span className="grow">{i+1} · {label}</span>
              <span>{states[s.state]} {s.httpStatus} {s.errorCode}</span><small>{s.state==='Skipped'?'—':s.milliseconds+' ms'}</small></div>
            {tip && <p>{tip}</p>}
          </li>
        })}</ol>
      </section>)}
    </>}
  </>
}
