import { useEffect, useState } from 'react'
import { ArrowUp, Pencil, Plus, Trash2, WandSparkles } from 'lucide-react'
import { rpc, type Config, type Group, type Rule, type RuleSupplementPreview } from './rpc'

export type PanelProps = {
  config: Config
  t: (zh: string, en: string) => string
  run: (action: () => Promise<void>) => Promise<void>
  update: (config: Config) => void
  say: (text: string) => void
}

export function Rules({config, t, run, update, say}: PanelProps) {
  const { rules, failoverGroups: groups, profiles, uiPreferences, excludedVendors = [] } = config.settings
  const nodes = profiles.slice(1)
  const [routes, route] = useState<Record<string,string>>({})
  const [supplement, setSupplement] = useState<RuleSupplementPreview>()
  const [supplementError, setSupplementError] = useState('')
  const visibleVendors = (['Codex', 'Claude', 'Antigravity', 'Gemini', 'Cursor'] as const).filter(
    (v) => !excludedVendors.includes(v),
  )
  useEffect(() => {
    let cancelled = false
    setSupplementError('')
    void rpc('rules.previewSupplement')
      .then((res) => { if (!cancelled) setSupplement(res) })
      .catch((err: unknown) => {
        if (!cancelled) {
          setSupplement(undefined)
          setSupplementError(err instanceof Error ? err.message : String(err))
        }
      })
    return () => { cancelled = true }
  }, [rules, excludedVendors.join(',')])
  const selected = Object.entries(routes).filter(([v, val]) => val && !excludedVendors.includes(v as typeof visibleVendors[number])).map(([vendor,v])=>{
    const [action,targetId] = v.split(':')
    return {vendor,action,targetId}
  })
  const [node, choose] = useState(nodes[0]?.id ?? '')
  const [rule, edit] = useState<Rule>()
  const [group, change] = useState<Group>()
  const match = { ExactDomain:t('完整域名','Exact domain'), DomainSuffix:t('域名后缀','Domain suffix'),
    Port:t('端口或范围','Port or range'), Default:t('所有目标','Default') }
  const actions = { Direct:t('直连','Direct'), Profile:t('代理节点','Profile'),
    FailoverGroup:t('故障转移组','Failover group'), Reject:t('拒绝','Reject') }
  const targets = (action: string) => action === 'Profile' ? nodes : action === 'FailoverGroup' ? groups : []
  const save = (call: () => Promise<Config>) => run(async () => {
    update(await call())
    edit(undefined)
    change(undefined)
    say(t('已更新，新连接立即生效。','Saved for new connections.'))
  })
  return <>
    <div className="row"><h1>{t('分流规则','Routing rules')}</h1>
      <button className="primary" onClick={() => edit({ id:crypto.randomUUID(), name:'', enabled:true,
        priority:1, matchType:'DomainSuffix', pattern:'', action:'Reject' })}><Plus/>{t('新增规则','Add rule')}</button></div>
    <section className="card stack compact">
      <h2><WandSparkles/>{t('为不同 AI 工具选择出口','Multi-AI vendor routes')}</h2>
      <p>{t('可单选或组合。其余目标直连，结界防裸连开启时会拒绝直连。','Select one or more. Unmatched traffic goes direct unless Cage blocks direct connections.')}</p>
      <div className="fields">{visibleVendors.map(v=><label key={v}>{v}
        <select value={routes[v]??''} onChange={e=>route({...routes,[v]:e.target.value})}>
          <option value="">{t('跳过','Skip')}</option>
          {(['Profile','FailoverGroup'] as const).map(a=><optgroup key={a} label={actions[a]}>
            {targets(a).map(x=><option key={x.id} value={a+':'+x.id}>{x.name}</option>)}
          </optgroup>)}
        </select></label>)}</div>
      <button className="primary" disabled={!selected.length} onClick={()=>{
        if(!rules.length || confirm(t('替换全部规则？','Replace all rules?')))
          void save(()=>rpc('rules.applyMultiAiPreset',{targets:selected}))
      }}>{t('生成分流规则','Apply routes')}</button>
    </section>
    {supplementError && (
      <section role="alert" className="card stack compact">
        <h2><WandSparkles/>{t('缺失精确域名检测失败','Missing domain check failed')}</h2>
        <p className="warn">{t(`无法生成补齐预览：${supplementError}`, `Could not preview rule supplement: ${supplementError}`)}</p>
      </section>
    )}
    {supplement && (supplement.additions.length > 0 || (supplement.conflicts?.length ?? 0) > 0 || supplement.exceedsRuleLimit) && (
      <section className="card stack compact">
        <h2><WandSparkles/>{t('检测到缺失的精确域名（保留自定义规则）','Missing essential domains detected (preserves custom rules)')}</h2>
        {supplement.exceedsRuleLimit || (supplement.conflicts?.length ?? 0) > 0 ? (
          <div role="alert" className="stack compact">
            <p className="warn">
              {supplement.exceedsRuleLimit
                ? t(
                    `规则数量将超过上限（当前 ${rules.length} / ${supplement.maxRules ?? 2048} 条），已阻止自动补齐。请先删除不需要的规则再重试。`,
                    `Rule limit would be exceeded (${rules.length} / ${supplement.maxRules ?? 2048} used). Remove unused rules before applying.`,
                  )
                : t(
                    '检测到优先级冲突：自动插入可能覆盖现有的端口自定义规则，已拒绝自动应用。请先调整优先级留出安全区间，或手动添加规则：',
                    'Priority conflict detected: auto-inserting could override an existing custom port rule. Auto-apply is blocked; adjust priorities or add manually:',
                  )}
            </p>
            {(supplement.conflicts ?? []).map((item, idx) => <small key={idx} className="warn">{item}</small>)}
          </div>
        ) : (
          <>
            <p>
              {t(
                '当前已配置的代理规则缺少以下精确域名；开启结界防直连时，未匹配请求会按策略返回 YL3016：',
                'Your active split rules are missing these exact domains; with Cage anti-direct leak on, unmatched requests return YL3016:',
              )}{' '}
              <code>{supplement.additions.map((r) => r.pattern).join(', ')}</code>
            </p>
            <div className="actions">
              <button
                className="primary"
                disabled={supplement.canApply === false}
                onClick={() => void save(() => rpc('rules.applySupplement'))}
              >
                {t(
                  `一键补齐 ${supplement.additions.length} 条精确域名（不覆盖现有规则）`,
                  `Add ${supplement.additions.length} exact domains (keep existing rules)`,
                )}
              </button>
            </div>
          </>
        )}
      </section>
    )}
    <section className="card stack compact">
      <h2><WandSparkles/>{t('OpenAI / Codex 智能分流模板','OpenAI / Codex split routing')}</h2>
      <p>{uiPreferences.personaMode === 'Guardian' ? t('我会把指定域名送到所选节点，其余目标直连。','I’ll route selected domains via this profile and connect directly elsewhere.')
        : t('指定域名走所选代理，其余目标直连。','Selected domains use this proxy. Other destinations connect directly.')}</p>
      <div className="row"><select aria-label={actions.Profile} value={node} onChange={e=>choose(e.target.value)}>
        {!nodes.length && <option>{t('请先添加节点','Add a profile first')}</option>}
        {nodes.map(n=><option key={n.id} value={n.id}>{n.name}</option>)}</select>
        <button disabled={!node} onClick={()=>{
          if (!rules.length || confirm(t('载入将替换全部现有规则，继续吗？','Replace all existing rules?')))
            void save(()=>rpc('rules.applyPreset',{proxyTargetId:node}))
        }}>{t('载入模板','Apply preset')}</button></div>
    </section>
    {rule && <form className="card stack compact" onSubmit={e=>{ e.preventDefault(); void save(()=>rpc('rules.save',rule)) }}>
      <div className="fields">
        <label>{t('名称','Name')}<input required maxLength={96} value={rule.name} onChange={e=>edit({...rule,name:e.target.value})}/></label>
        <label>{t('优先级 · 小数字优先','Priority · lowest first')}<input type="number" required value={rule.priority}
          onChange={e=>edit({...rule,priority:Number(e.target.value)})}/></label>
        <label>{t('匹配方式','Match')}<select value={rule.matchType} onChange={e=>edit({...rule,matchType:e.target.value as Rule['matchType'],pattern:''})}>
          {Object.entries(match).map(([id,n])=><option key={id} value={id}>{n}</option>)}</select></label>
        {rule.matchType !== 'Default' && <label>{t('匹配内容','Pattern')}<input required value={rule.pattern}
          placeholder={rule.matchType === 'Port' ? '443 / 8000-8100' : 'openai.com'} onChange={e=>edit({...rule,pattern:e.target.value.trim().toLowerCase()})}/></label>}
        <label>{t('动作','Action')}<select value={rule.action} onChange={e=>edit({...rule,action:e.target.value as Rule['action'],targetId:null})}>
          {Object.entries(actions).map(([id,n])=><option key={id} value={id}>{n}</option>)}</select></label>
        {['Profile','FailoverGroup'].includes(rule.action) && <label>{t('目标','Target')}<select required value={rule.targetId ?? ''}
          onChange={e=>edit({...rule,targetId:e.target.value})}><option value="">—</option>
          {targets(rule.action).map(n=><option key={n.id} value={n.id}>{n.name}</option>)}</select></label>}
      </div>
      <div className="actions"><button className="primary">{t('保存规则','Save rule')}</button>
        <button type="button" onClick={()=>edit(undefined)}>{t('取消','Cancel')}</button></div>
    </form>}
    <section className="card stack compact">
      <h2>{t('按顺序检查，只用第一条匹配的规则','First match by priority')} · {rules.length} / 2048</h2>
      <p>{t('没有匹配时走当前出口。删除节点或组前，先移除使用它的规则。','Unmatched traffic uses the current route. Remove references before deleting a profile or group.')}</p>
      {[...rules].sort((a,b)=>a.priority-b.priority).map(r=><div key={r.id} className="row line">
        <span className="tag">{r.priority}</span><div className="grow"><h3>{r.name}</h3>
          <p>{match[r.matchType]} {r.pattern} → {actions[r.action]} {targets(r.action).find(n=>n.id===r.targetId)?.name}</p></div>
        <button className={r.enabled?'good':''} onClick={()=>save(()=>rpc('rules.save',{...r,enabled:!r.enabled}))}>
          {r.enabled?t('已启用','Enabled'):t('已停用','Disabled')}</button>
        <button aria-label={t('编辑','Edit')} onClick={()=>edit(r)}><Pencil/></button>
        <button aria-label={t('删除','Delete')} onClick={()=>save(()=>rpc('rules.delete',{id:r.id}))}><Trash2/></button>
      </div>)}
    </section>
    <section className="card stack compact">
      <div className="row"><h2>{actions.FailoverGroup}</h2>
        <button onClick={()=>change({id:crypto.randomUUID(),name:'',profileIds:[],allowDirectFallback:false})}><Plus/>{t('新增组','New group')}</button></div>
      <p className="warn">{t('所有代理失效时默认断开。允许直连会暴露本机出口。','All proxies down? Direct fallback is off by default. Enabling it exposes your own network address.')}</p>
      {group && <form className="stack compact" onSubmit={e=>{ e.preventDefault(); void save(()=>rpc('failover.save',group)) }}>
        <input required placeholder={t('组名','Group name')} maxLength={96} value={group.name} onChange={e=>change({...group,name:e.target.value})}/>
        {group.profileIds.map((id,i)=>{
          const ids = [...group.profileIds]
          return <div className="row" key={id}><span className="grow">{i+1} · {nodes.find(n=>n.id===id)?.name}</span>
            <button type="button" disabled={!i} aria-label={t('上移','Move up')} onClick={()=>{
              ids.splice(i,1); ids.splice(i-1,0,id); change({...group,profileIds:ids})
            }}><ArrowUp/></button>
            <button type="button" aria-label={t('移除','Remove')} onClick={()=>change({...group,profileIds:ids.filter(x=>x!==id)})}><Trash2/></button></div>
        })}
        <div className="actions">{nodes.filter(n=>!group.profileIds.includes(n.id)).map(n=>
          <button type="button" key={n.id} onClick={()=>change({...group,profileIds:[...group.profileIds,n.id]})}><Plus/>{n.name}</button>)}</div>
        <label><input type="checkbox" checked={group.allowDirectFallback}
          onChange={e=>change({...group,allowDirectFallback:e.target.checked})}/> {t('全部失败时允许直连','Allow direct fallback after all failures')}</label>
        <div className="actions"><button disabled={!group.profileIds.length}>{t('保存组','Save group')}</button>
          <button type="button" onClick={()=>change(undefined)}>{t('取消','Cancel')}</button></div>
      </form>}
      {groups.map(g=><div className="row line" key={g.id}><div className="grow"><h3>{g.name}</h3>
        <p>{g.profileIds.map(id=>nodes.find(n=>n.id===id)?.name).join(' → ')}
          {g.allowDirectFallback && <span className="warn"> → {actions.Direct}</span>}</p></div>
        <button aria-label={t('编辑','Edit')} onClick={()=>change(g)}><Pencil/></button>
        <button aria-label={t('删除','Delete')} onClick={()=>save(()=>rpc('failover.delete',{id:g.id}))}><Trash2/></button>
      </div>)}
    </section>
  </>
}
