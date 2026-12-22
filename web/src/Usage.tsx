import { useState,useEffect } from 'react'
import { CalendarDays, RefreshCw, Plus, ChartNoAxesColumn } from 'lucide-react'
import { rpc,type Usage,type Plan,type Rate } from './rpc'
import type { PanelProps } from './Rules'

type Text=PanelProps['t']
const n=(num:number)=>num.toLocaleString()
function days(t:Text,d:number) {
  return d<0?t('已过期 '+-d+' 天',-d+' days overdue'):t('剩余 '+d+' 天',d+' days left')
}
export function Summary({data,t,open}:{data?:Usage;t:Text;open:()=>void}) {
  const next=data?.subscriptions.find(x=>x.daysRemaining>=0)??data?.subscriptions[0]
  return <div className="readings">
    <button className="card row" onClick={open}><ChartNoAxesColumn/>{t('今日 Token','Tokens today')}
      <b>{data?n(data.codex.today.total+data.claude.today.total):'—'}</b></button>
    <button className="card row" onClick={open}><CalendarDays/>{next?.plan.name??t('最近到期','Next renewal')}
      <b className={next&&next.daysRemaining<=7?'urgent':''}>{next?days(t,next.daysRemaining):data?t('未设置','No plans'):'—'}</b></button>
  </div>
}
function Meter({rate,t}:{rate:Rate;t:Text}) {
  const [now,tick]=useState(Date.now)
  useEffect(()=>{const timer=setInterval(()=>tick(Date.now()),1000);return ()=>clearInterval(timer)},[])
  const s=rate.resetsAt?Math.max(0,Math.ceil((Date.parse(rate.resetsAt)-now)/1000)):null
  return <div>
    <div className="row"><strong>{rate.windowMinutes%1440===0?rate.windowMinutes/1440+'d':rate.windowMinutes/60+'h'} · {rate.usedPercent}%</strong>
      <small>{t('重置','Reset')} · {s===null?'—':s===0?t('窗口已结束，等待新快照','Window ended, awaiting snapshot'):
        [Math.floor(s/3600),Math.floor(s/60)%60,s%60].map(x=>String(x).padStart(2,'0')).join(':')}</small></div>
    <progress max="100" value={rate.usedPercent} className={rate.usedPercent>=90?'urgent':''}/>
  </div>
}
function NewPlan():Plan {
  const date=new Date()
  date.setDate(date.getDate()+30)
  return {id:crypto.randomUUID(),vendor:'Codex',name:'',planTier:'',billingCycle:'Monthly',cycleDays:30,
    renewalDate: new Date(date.getTime()-date.getTimezoneOffset()*60000).toISOString().slice(0,10),
    autoRenew:false,price:0,currency:'USD',monthlyTokenBudget:null,notes:''}
}
export function UsagePage({data,t,run,update,refresh,config}:PanelProps & {data?:Usage; refresh:()=>Promise<void>}) {
  const [draft,edit]=useState<Plan>()
  const change=(patch:Partial<Plan>)=>edit({...draft!,...patch})
  const save=(op:()=>ReturnType<typeof rpc<'subscriptions.save'>>)=>run(async()=>{
    update(await op())
    edit(undefined)
    await refresh()
  })
  const cycles:Record<string,string>={Monthly:t('每月','Monthly'),Yearly:t('每年','Yearly'),CustomDays:t('自定义天数','Custom days'),Prepaid:t('预付','Prepaid')}
  const header=<div className="row"><h1>{t('用量与订阅','Usage & Plans')}</h1>
    <button onClick={()=>run(refresh)}><RefreshCw/>{t('刷新本地指标','Scan locally')}</button></div>
  if(!data) return <>{header}<p>{t('尚无快照','No snapshot yet')}</p></>
  const {codex,claude,rateLimits:rate,subscriptions}=data
  const costs=new Map<string,number>()
  for(const {plan:p,daysRemaining} of subscriptions) {
    if(daysRemaining<0) continue
    const perMonth=p.billingCycle==='Monthly'?p.price:p.billingCycle==='Yearly'?p.price/12:p.price*30/p.cycleDays
    costs.set(p.currency,(costs.get(p.currency)??0)+perMonth)
  }
  const details=(x:Usage['codex']['today'])=><p>{t('输入','Input')} {n(x.input)} · {t('缓存读 / 写','Cache read / write')} {n(x.cached)} / {n(x.cacheWrite)} · {t('输出','Output')} {n(x.output)} · {t('推理','Reasoning')} {n(x.reasoning)}</p>
  const periods=(x:Usage['codex'])=><div className="readings">
    <div>5h<b>{n(x.fiveHours.total)}</b></div><div>{t('今日','Today')}<b>{n(x.today.total)}</b></div>
    <div>7d<b>{n(x.sevenDays.total)}</b></div><div>30d<b>{n(x.thirtyDays.total)}</b></div>
  </div>
  return <>{header}
    <p>{config.settings.uiPreferences.personaMode==='Guardian'?t('我只在本机汇总会话指标。','I summarize session metrics locally.'):t('本地离线快照','Offline snapshot')}
      {' · '}{new Date(data.scannedAt).toLocaleString()} · {t('跳过','Skipped')} {data.skipped}</p>
    <div className="card readings">
      <div>{t('今日 Token','Tokens today')}<b>{n(codex.today.total+claude.today.total)}</b></div>
      <div>30d Token<b>{n(codex.thirtyDays.total+claude.thirtyDays.total)}</b></div>
      <div>{t('临期 / 过期','Due / overdue')}<b className="urgent">{subscriptions.filter(x=>x.daysRemaining<=7).length}</b></div>
      <div>{t('折算月支出','Monthly estimate')}<b>{[...costs].map(([currency,sum])=>currency+' '+sum.toFixed(2)).join(' · ')||'—'}</b></div>
    </div>
    <section className="card stack compact">
      <div className="row"><h2>Codex <span className="tag">{rate?.planType??t('套餐未检测','Plan unknown')}</span></h2>
        <small>{rate?new Date(rate.timestamp).toLocaleString():t('未发现配额快照','No quota snapshot')}</small></div>
      {rate?.primary&&<Meter rate={rate.primary} t={t}/>}
      {rate?.secondary&&<Meter rate={rate.secondary} t={t}/>}
      {rate?.credits&&<p>{t('点数','Credits')} · {rate.credits.unlimited?'∞':rate.credits.hasCredits?rate.credits.balance??'—':'0'}</p>}
      {periods(codex)}
      <small>30d · {t('按文件最新累计值归入对应窗口，跨日会话可能高估当日消耗。','Latest total per file. Multi-day sessions may inflate daily totals.')}</small>
      {details(codex.thirtyDays)}
    </section>
    <section className="card stack compact">
      <h2>Claude Code</h2>{periods(claude)}
      {data.models.map(x=><div key={x.model}>
        <div className="row"><b>{x.model} · {x.sharePercent.toFixed(1)}%</b><span>{n(x.tokens.total)} · ≈ USD {x.estimatedUsd.toFixed(4)}</span></div>
        <progress value={x.sharePercent} max="100"/>{details(x.tokens)}
      </div>)}
      <small>{t('30 天 API 等效费用为固定单价估算，订阅制不据此另扣费。','30-day API equivalents use illustrative rates. No additional subscription charge is implied.')}</small>
    </section>
    <section className="card stack compact"><h2>Antigravity / Gemini</h2>
      <p>{t('按条目修改时间统计','Entry modification times')} · 24h / 7d / 30d / {t('全部','All')}</p>
      {data.activity.map(x=><div className="row line" key={x.source}>{x.source}<b>{x.day} / {x.week} / {x.month} / {x.entries}</b></div>)}
    </section>
    <div className="row"><h2><CalendarDays/>{t('订阅台账','Subscription ledger')}</h2>
      <button onClick={()=>edit(NewPlan())}><Plus/>{t('新增订阅','Add plan')}</button></div>
    {draft&&<form className="card stack" onSubmit={e=>{e.preventDefault();void save(()=>rpc('subscriptions.save',draft))}}>
      <div className="fields">
        <label>{t('名称','Name')}<input required maxLength={96} value={draft.name} onChange={e=>change({name:e.target.value})}/></label>
        <label>{t('厂商','Vendor')}<select value={draft.vendor} onChange={e=>change({vendor:e.target.value})}>
          {['Codex','Claude','Antigravity','Gemini','Cursor','Custom'].map(x=><option key={x}>{x}</option>)}</select></label>
        <label>{t('套餐','Tier')}<input maxLength={96} value={draft.planTier} onChange={e=>change({planTier:e.target.value})}/></label>
        <label>{t('续费日期','Renewal date')}<input type="date" required value={draft.renewalDate} onChange={e=>change({renewalDate:e.target.value})}/></label>
        <label>{t('周期','Cycle')}<select value={draft.billingCycle} onChange={e=>change({billingCycle:e.target.value})}>
          {Object.entries(cycles).map(([key,x])=><option key={key} value={key}>{x}</option>)}</select></label>
        {['CustomDays','Prepaid'].includes(draft.billingCycle)&&<label>{t('天数','Days')}<input type="number" required min="1" max="3650" value={draft.cycleDays} onChange={e=>change({cycleDays:+e.target.value})}/></label>}
        <label>{t('周期价格','Cycle price')}<input required type="number" min="0" step="any" value={draft.price} onChange={e=>change({price:+e.target.value})}/></label>
        <label>{t('币种','Currency')}<input required pattern="[A-Z]{3}" value={draft.currency} onChange={e=>change({currency:e.target.value.toUpperCase()})}/></label>
        <label>{t('月 Token 预算','Monthly token budget')}<input type="number" min="0" value={draft.monthlyTokenBudget??''} onChange={e=>change({monthlyTokenBudget:e.target.value?+e.target.value:null})}/></label>
        <label>{t('备注 · 请勿填入密钥','Notes · no secrets')}<input maxLength={512} value={draft.notes} onChange={e=>change({notes:e.target.value})}/></label>
        <label className="checkline"><input type="checkbox" checked={draft.autoRenew} onChange={e=>change({autoRenew:e.target.checked})}/>{t('自动续费 · 仅记录','Auto-renew · record only')}</label>
      </div>
      <div className="actions"><button className="primary">{t('保存','Save')}</button>
        <button type="button" onClick={()=>edit(undefined)}>{t('取消','Cancel')}</button></div>
    </form>}
    {subscriptions.map(({plan:p,daysRemaining:d,progressPercent})=><section className="card stack compact" key={p.id}>
      <div className="row"><h2>{p.name} · {p.planTier}</h2><b className={'tag '+(d<=3?'urgent':d<=7?'warn':'good')}>{days(t,d)}</b></div>
      <p>{p.vendor} · {p.renewalDate} · {cycles[p.billingCycle]} · {p.currency} {p.price} {p.autoRenew?t('自动续费','Auto-renew'):''}</p>
      <progress max="100" value={progressPercent} className={d<=7?'urgent':''}/>
      {p.monthlyTokenBudget!=null&&<p>{t('月预算','Monthly budget')} · {n(p.monthlyTokenBudget)}</p>}
      <div className="actions">
        <button onClick={()=>edit(p)}>{t('编辑','Edit')}</button>
        <button onClick={()=>save(()=>rpc('subscriptions.renew',{id:p.id}))}>{t('续期下一周期','Advance one cycle')}</button>
        <button onClick={()=>confirm(t('删除订阅记录？','Delete record?'))&&save(()=>rpc('subscriptions.delete',{id:p.id}))}>{t('删除','Delete')}</button>
      </div>
    </section>)}
  </>
}
