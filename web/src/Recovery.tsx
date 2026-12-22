import { useEffect, useState } from 'react'
import { rpc, type Preview, type Transaction } from './rpc'
import type { PanelProps } from './Rules'

export function Recovery({t, run, config, inspect, say}: PanelProps & {inspect:()=>Promise<void>}) {
  const [preview,set] = useState<Preview[]>()
  const [selected,choose] = useState<Preview[]>([])
  const [history,list] = useState<Transaction[]>()
  const [approved,approve] = useState('')
  const [error,fail] = useState('')
  async function load() {
    list(await rpc('env.repairTransactions'))
    fail('')
  }
  useEffect(()=>{void load().catch(e=>fail(e.message))},[])
  const warning=t('会更改当前用户环境。已运行的应用需重启，必要时注销后重新登录。','Changes the current user environment. Restart running apps. Sign out and back in if needed.')
  const states:Record<string,string>={Prepared:t('未完成','Prepared'),Committed:t('已提交','Committed'),
    Conflict:t('冲突，已跳过外部更改','Conflict, external edits skipped'),RolledBack:t('已回滚','Rolled back')}
  function execute(tx?:Transaction) {
    const keys = tx?.keys ?? selected.map(p=>p.name)
    if (!confirm((tx?t('确认恢复','Restore'):t('确认删除','Delete'))+' '+keys.join(', ')+'? '+warning)) return
    void run(async()=>{
      try {
        const result = tx ? await rpc('env.repairRollback',{txId:tx.id,confirmed:true}) :
          await rpc('env.repairApply',{selected,confirmed:true})
        say(states[result.state]+' '+result.conflicts.join(', '))
      } finally {
        choose([]);set(undefined);approve('')
        await load()
        await inspect()
      }
    })
  }
  return <section className="card stack compact">
    <h2>{t('历史代理修复与恢复','Legacy proxy repair and recovery')}</h2>
    <p>{config.settings.uiPreferences.personaMode==='Guardian'?t('我会先加密备份，再删除你选中的用户变量。','I’ll encrypt a backup before removing the selected user variables.')
      :t('先写入 DPAPI 加密 WAL，再删除选中的用户变量。','A DPAPI-encrypted WAL precedes removal of selected user variables.')}</p>
    <p className="warn">{warning} {t('仅选择明确废弃的变量。','Select obsolete variables only.')}</p>
    <button onClick={()=>run(async()=>{choose([]);set(await rpc('env.repairPreview'));await load()})}>{t('只读预览','Read-only preview')}</button>
    {preview?.length===0 && <p>{t('无可修复的字符串变量','No eligible string values')}</p>}
    {preview?.map(item=><label key={item.name}><input type="checkbox" checked={selected.includes(item)}
      onChange={e=>choose(e.target.checked?[...selected,item]:selected.filter(s=>s!==item))}/> {item.name} · {item.expectedHash.slice(0,10)}</label>)}
    {!!selected.length && <button className="warn" onClick={()=>execute()}>{t('备份并删除所选项','Back up and remove selection')}</button>}
    <h3>{t('恢复事务','Recovery transactions')}</h3>
    {error && <p className="warn">{error}</p>}
    {history?.length===0 && <small>{t('尚无事务','No transactions')}</small>}
    {history?.map(tx=><div className="line stack compact" key={tx.id}>
      <h3 className={['Prepared','Conflict'].includes(tx.state)?'warn':''}>{states[tx.state]} · {new Date(tx.created).toLocaleString()}</h3>
      <p>{tx.keys.join(' · ')}　{tx.conflicts.length>0 && '⚠ '+tx.conflicts.join(', ')}</p>
      {tx.state!=='RolledBack' && <div className="row">
        <label><input type="checkbox" checked={approved===tx.id} onChange={e=>approve(e.target.checked?tx.id:'')}/> {t('确认恢复未冲突项','Restore non-conflicting keys')}</label>
        <button disabled={approved!==tx.id} onClick={()=>execute(tx)}>{t('回滚','Roll back')}</button>
      </div>}
    </div>)}
  </section>
}
