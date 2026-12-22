import { useEffect, useState } from 'react'
import { Archive, History, Download, Upload, RefreshCw, Copy } from 'lucide-react'
import { rpc, type Backup, type ImportPreview, type VersionInfo, type UpdateResult } from './rpc'
import type { PanelProps } from './Rules'
type Props = PanelProps & { refresh: () => Promise<void>; reopen: () => void }
export function Maintenance({ config, t, run, update, say, refresh, reopen }: Props) {
  const [info, version] = useState<VersionInfo>()
  const [result, checked] = useState<UpdateResult>()
  const [files, list] = useState<Backup[]>()
  const [pending, review] = useState<ImportPreview | null>(null)
  const [note, message] = useState('')
  const [failure, fail] = useState('')
  const load = async () => {
    list(await rpc('config.listBackups'))
  }
  useEffect(() => {
    void Promise.all([load(), rpc('system.getVersionInfo').then(version)]).catch((e) => fail(e.message))
  }, [])
  const date = (s: string | null) => (s ? new Date(s).toLocaleString() : t('未知', 'Unknown'))
  const save = (toBackupDir: boolean) =>
    run(async () => {
      const res = await rpc('config.exportBackup', { toBackupDir })
      message(res.savedToDisk ? t('已保存', 'Saved') + ' · ' + res.fileName : t('已取消', 'Canceled'))
      if (toBackupDir) await load()
    })
  const replace = (fileName?: string) =>
    run(async () => {
      const res = fileName
        ? await rpc('config.restoreBackup', { fileName })
        : await rpc('config.importApply', { token: pending!.token })
      review(null)
      update(res.config)
      const rollback = 'previousBackupFile' in res ? res.previousBackupFile : res.rollbackBackupFile
      message(t('已替换配置，回滚快照', 'Settings replaced. Rollback snapshot') + ' · ' + rollback)
      await Promise.all([refresh(), load()])
    })
  const copy = () =>
    run(async () => {
      if (
        !result ||
        !/^https:\/\/github\.com\/zhr035\/yueling-relay\/releases(?:\/tag\/[a-zA-Z0-9._-]+)?\/?$/.test(
          result.releaseUrl,
        )
      )
        throw Error('YL1001')
      await navigator.clipboard.writeText(result.releaseUrl)
      say(t('已复制，请在浏览器核对仓库后打开。', 'Copied. Verify the repository in your browser before opening.'))
    })
  return (
    <>
      <section className="card stack">
        <h2>
          <Archive />
          {t('本地配置备份', 'Local backups')}
        </h2>
        <p>
          {config.settings.uiPreferences.personaMode === 'Guardian'
            ? t('我会在替换配置前保存快照。', 'I’ll save a snapshot before replacing settings.')
            : t('替换前自动备份。', 'A snapshot is saved before replacement.')}
          {t(
            ' 备份与回滚快照均不含代理凭据。导入或恢复会覆盖当前配置，可能断开连接，之后需重新输入凭据。',
            ' Backups and snapshots exclude proxy credentials. Import and restore replace settings and may disconnect tunnels. Re-enter credentials afterwards.',
          )}
        </p>
        <div className="actions">
          <button onClick={() => save(false)}>
            <Download />
            {t('导出配置备份（无凭据）', 'Export without credentials')}
          </button>
          <button onClick={() => save(true)}>{t('快速保存到本地备份目录', 'Quick local backup')}</button>
          <button
            onClick={() =>
              run(async () => {
                review(null)
                message('')
                review(await rpc('config.importPreview'))
              })
            }
          >
            <Upload />
            {t('从备份文件导入', 'Import from file')}
          </button>
        </div>
        {pending && (
          <div className="scope stack">
            <h3>
              {t('导入预览', 'Import preview')} · {pending.sourceName} · v{pending.sourceAppVersion ?? '—'}
            </h3>
            <p>
              {date(pending.exportedAtUtc)} · {t('请在 10 分钟内确认', 'Confirm within 10 minutes')}
            </p>
            <div className="readings">
              {[
                t('节点', 'Profiles'),
                t('规则', 'Rules'),
                t('故障转移组', 'Groups'),
                t('通道', 'Channels'),
                t('订阅', 'Plans'),
              ].map((label, i) => (
                <div key={label}>
                  {label}
                  <b>
                    {
                      [
                        pending.profileCount,
                        pending.ruleCount,
                        pending.failoverGroupCount,
                        pending.channelCount,
                        pending.subscriptionCount,
                      ][i]
                    }
                  </b>
                </div>
              ))}
            </div>
            {pending.needsCredentialReentry && (
              <strong className="warn">
                {t('需要重新输入代理凭据', 'Proxy credentials required after import')}
              </strong>
            )}
            {pending.warnings.map((w, i) => (
              <p key={i} className="warn">
                {w === '代理凭据未导入，请重新输入。'
                  ? t(w, 'Proxy credentials were excluded. Enter them again.')
                  : w}
              </p>
            ))}
            <div className="actions">
              <button className="primary" onClick={() => replace()}>
                {t('确认导入（自动预备份）', 'Confirm import with snapshot')}
              </button>
              <button onClick={() => review(null)}>{t('取消', 'Cancel')}</button>
            </div>
          </div>
        )}
        {note && (
          <p role="status" className="good">
            {note}
          </p>
        )}
        <details>
          <summary>
            {t('本地备份与自动回滚快照', 'Local backups and rollback snapshots')} · {files?.length ?? '—'}
          </summary>
          {files?.map((x) => (
            <div className="row line" key={x.fileName}>
              <strong>{x.fileName}</strong>
              <small>
                {date(x.createdAtUtc)} · {x.sizeBytes.toLocaleString()} B
              </small>
              <button
                disabled={!!pending}
                onClick={() =>
                  confirm(
                    x.fileName +
                      '\n' +
                      t(
                        '确认覆盖当前配置？恢复前会自动备份，代理凭据需重新输入。',
                        'Replace current settings? A backup will be saved first. Re-enter proxy credentials.',
                      ),
                  ) && replace(x.fileName)
                }
              >
                {t('恢复此快照', 'Restore snapshot')}
              </button>
            </div>
          ))}
        </details>
        {failure && (
          <p className="warn">
            {t('读取失败', 'Read failed')} · {failure}
          </p>
        )}
      </section>
      <section className="card stack">
        <div className="row">
          <h2>
            <History />
            {t('版本与变更日志', 'Version & changelog')} {info && 'v' + info.version}
          </h2>
          <button
            onClick={() =>
              run(async () => {
                checked(undefined)
                try {
                  checked(await rpc('system.checkUpdate'))
                } catch (e) {
                  checked({
                    error: (e as Error).message,
                    currentVersion: info?.version ?? '',
                    latestVersion: null,
                    hasUpdate: false,
                    releaseUrl: '',
                    publishedAtUtc: null,
                    summary: null,
                  })
                }
              })
            }
          >
            <RefreshCw />
            {t('检查 GitHub 更新', 'Check GitHub releases')}
          </button>
        </div>
        {result &&
          (result.error != null ? (
            <p className="warn">
              {t('网络检查失败', 'Update check failed')} · {result.error}
            </p>
          ) : result.hasUpdate ? (
            <div className="scope stack">
              <h3 className="good">
                {t('发现新版本', 'Update available')} · v{result.latestVersion}
              </h3>
              <p>{result.summary}</p>
              <button onClick={copy}>
                <Copy />
                {t('复制 GitHub 发布地址，在浏览器中打开', 'Copy release URL to open in your browser')}
              </button>
            </div>
          ) : (
            <p>{t('已是最新版本', 'Up to date')}</p>
          ))}
        {info && (
          <>
            <p>
              {t(info.upgradeNoteZh, info.upgradeNoteEn)} {t(info.rollbackNoteZh, info.rollbackNoteEn)}
            </p>
            {info.changelog.map((x) => (
              <details className="line" key={x.version} open={x.version === info.version}>
                <summary>v{x.version}</summary>
                {(config.settings.uiPreferences.language === 'zh-CN' ? x.highlightsZh : x.highlightsEn).map(
                  (s) => (
                    <p key={s}>· {s}</p>
                  ),
                )}
              </details>
            ))}
          </>
        )}
        <button onClick={reopen}>{t('重新打开初次启动向导', 'Reopen setup wizard')}</button>
      </section>
    </>
  )
}
