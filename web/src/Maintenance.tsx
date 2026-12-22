import { useEffect, useState } from 'react'
import { Archive, History, Download, Upload, RefreshCw, Copy } from 'lucide-react'
import {
  rpc,
  preview,
  type Backup,
  type ImportPreview,
  type VersionInfo,
  type UpdateCheckResult,
  type UpdateDownloadStatus,
  type ReleasePreferences,
} from './rpc'
import type { PanelProps } from './Rules'
type Props = PanelProps & { refresh: () => Promise<void>; reopen: () => void }
export function Maintenance({ config, t, run, update, refresh, reopen }: Props) {
  const [info, version] = useState<VersionInfo>()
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
            ' 备份和回滚快照不含代理密码或检测 Key。导入或恢复会覆盖当前配置，可能断开连接，之后需重新输入凭据。',
            ' Backups and snapshots exclude proxy credentials and the IP check key. Import and restore replace settings and may disconnect tunnels. Re-enter credentials afterwards.',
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
        </div>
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

export function useDownload(visible: boolean) {
  const [status, setStatus] = useState<UpdateDownloadStatus>()
  const [pollFailure, setPollFailure] = useState('')
  const active = !!status && ['Checking', 'Downloading', 'Verifying'].includes(status.stage)
  useEffect(() => {
    if (!active && (status || !visible)) return
    let disposed = false,
      timer: number
    async function poll() {
      try {
        const next = await rpc('updates.status')
        if (!disposed) {
          setStatus(next)
          setPollFailure('')
        }
      } catch (e) {
        if (!disposed) {
          setPollFailure((e as Error).message)
          timer = window.setTimeout(poll, 1500)
        }
      }
    }
    timer = window.setTimeout(poll, status ? 400 : 0)
    return () => {
      disposed = true
      clearTimeout(timer)
    }
  }, [status, active, visible])
  return { status, setStatus, pollFailure, setPollFailure, active }
}

type UpdateProps = PanelProps & {
  transfer: ReturnType<typeof useDownload>
  currentVersion: string
  result: UpdateCheckResult | null
  checked: (r: UpdateCheckResult) => void
}
export function updateError(code: string, t: PanelProps['t']) {
  const messages: Record<string, string> = {
    YL4104: t(
      '更新包指纹核验失败、SLSA 证明缺失或无效，或安装程序未能启动。当前版本仍可使用。',
      'The fingerprint or SLSA proof could not be verified, or Setup failed to start. Your current version remains available.',
    ),
    YL4102: t('更新路径未通过安全检查，请检查下载目录。', 'Unsafe file path. Check the update directory.'),
    YL3004: t('请求超时，请切换线路重试。', 'Timed out. Try another route.'),
    YL3012: t('网络连接失败，请切换线路重试。', 'Connection failed. Try another route.'),
    YL1001: t(
      '请检查镜像地址，使用公开 HTTPS 前缀，不含账号、参数或片段。',
      'Use a public HTTPS prefix without credentials, queries or fragments.',
    ),
    Timeout: t('检查更新超时，请切换线路重试。', 'Check timed out. Try another route.'),
    NetworkError: t(
      '连不上 GitHub，请检查网络或切换线路重试。',
      'Cannot reach GitHub. Check your network or try another route.',
    ),
    InvalidVersion: t('无法识别版本号，请稍后重试。', 'Invalid release version. Try later.'),
    InvalidResponse: t('无法读取版本信息。', 'Could not read release information.'),
  }
  return messages[code] ?? t('检查网络或切换线路重试。', 'Check your network or try another route.')
}
export function UpdateCard({
  config,
  t,
  run,
  update,
  say,
  result,
  checked,
  currentVersion,
  transfer,
}: UpdateProps) {
  const { status, setStatus, pollFailure, setPollFailure, active } = transfer
  const saved = config.settings.updatePreferences
  const [prefs, edit] = useState(saved)
  const [failure, fail] = useState('')
  const [checking, setChecking] = useState(false)
  const [wizard, setWizard] = useState(false)
  const [cancelling, cancel] = useState(false)
  const locked = active || checking || status?.stage === 'Launching'
  const dirty = (Object.keys(saved) as (keyof ReleasePreferences)[]).some((key) => prefs[key] !== saved[key])
  useEffect(
    () => edit(saved),
    [saved.routeMode, saved.mirrorPreset, saved.customMirrorPrefix, saved.autoCheckOnStartup],
  )
  const save = (next: ReleasePreferences) => {
    if (next.mirrorPreset !== 'Custom') next = { ...next, customMirrorPrefix: saved.customMirrorPrefix }
    edit(next)
    if (next.mirrorPreset === 'Custom' && !next.customMirrorPrefix?.trim()) return
    if (next.customMirrorPrefix && !/^https:\/\/[^@?#\s\\]+$/i.test(next.customMirrorPrefix)) {
      fail('YL1001')
      return
    }
    void run(async () => {
      fail('')
      try {
        update(await rpc('updates.savePreferences', next))
        say(t('已保存更新偏好', 'Update preferences saved'))
      } catch (e) {
        fail((e as Error).message)
      }
    })
  }
  const check = async () => {
    setChecking(true)
    fail('')
    try {
      checked(await rpc('updates.check'))
    } catch (e) {
      fail((e as Error).message)
    } finally {
      setChecking(false)
    }
  }
  const download = (assetKind: 'Installer' | 'Portable') =>
    run(async () => {
      fail('')
      cancel(false)
      try {
        setStatus(await rpc('updates.download', { assetKind }))
        setPollFailure('')
      } catch (e) {
        fail((e as Error).message)
        setStatus(undefined)
      }
    })
  const apply = () =>
    run(async () => {
      if (
        !confirm(
          (preview ? t('模拟安装 · ', 'Simulated installation · ') : '') +
            t(
              '安装将退出月玲灵枢并断开现有连接，请先保存工作。确认继续？',
              'Installation closes Relay and disconnects current sessions. Save your work first. Continue?',
            ),
        )
      )
        return
      try {
        const res = await rpc('updates.apply', { silent: !wizard })
        if (preview) say(t('预览模拟完成，未运行安装包。', 'Preview complete. No installer was run.'))
        else if (!res.launched) fail('YL4104')
      } catch (e) {
        fail((e as Error).message)
      } finally {
        setStatus(await rpc('updates.status'))
      }
    })
  const mib = (n: number | null) => (n === null ? '—' : (n / 1048576).toFixed(2) + ' MiB')
  const route = (name: string | null) =>
    name === 'ProxyBridge'
      ? t('月玲代理桥', 'Relay proxy')
      : name === 'DirectGitHub'
        ? t('GitHub 官方直连', 'GitHub direct')
        : (name ?? '—')
  const error =
    failure ||
    pollFailure ||
    result?.error ||
    (status?.stage === 'Failed' && (status.errorCode || status.error || 'YL3012'))
  const stages = {
    Idle: '',
    Checking: t('正在核验官方清单与 SLSA 证明…', 'Checking the official manifest and SLSA proof…'),
    Downloading: t('正在下载…', 'Downloading…'),
    Verifying: t('正在核验 SHA-256 官方指纹…', 'Verifying official SHA-256…'),
    ReadyToInstall: t('SHA-256 指纹核验通过', 'SHA-256 verified'),
    Launching: t('正在启动安装程序…', 'Opening installer…'),
    Failed: t('更新失败', 'Update failed'),
    Cancelled: t('下载已取消', 'Download cancelled'),
  }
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
      say(
        t(
          '已复制，请在浏览器核对仓库后打开。',
          'Copied. Verify the repository in your browser before opening.',
        ),
      )
    })

  return (
    <section className="card stack lane" id="updates">
      <div className="row">
        <h2>
          <Download />
          {preview && <span className="tag">{t('预览模拟', 'Preview simulation')}</span>}
          {t('软件更新', 'Software updates')} · v{currentVersion}
          <span className="tag">
            {!result
              ? t('检查后识别安装方式', 'Check to identify installation')
              : result.isInstalledMode
                ? t('标准安装版', 'Installed')
                : t('绿色便携版', 'Portable')}
          </span>
        </h2>
        <button className="primary" disabled={locked || dirty} onClick={check}>
          <RefreshCw />
          {checking ? t('正在检查…', 'Checking…') : t('检查新版本', 'Check for updates')}
        </button>
      </div>
      <fieldset className="stack compact" disabled={locked}>
        <div className="actions">
          <label>
            {t('下载线路', 'Download route')}{' '}
            <select
              value={prefs.routeMode}
              onChange={(e) =>
                save({
                  ...prefs,
                  ...(e.target.value === 'DirectGitHub' && {
                    mirrorPreset: saved.mirrorPreset,
                    customMirrorPrefix: saved.customMirrorPrefix,
                  }),
                  routeMode: e.target.value as ReleasePreferences['routeMode'],
                })
              }
            >
              <option value="ProxyFirst">
                {t('经月玲代理桥优先（推荐）', 'Relay proxy first (recommended)')}
              </option>
              <option value="DirectGitHub">{t('GitHub 官方直连', 'GitHub direct')}</option>
              <option value="Mirror">{t('国内镜像加速', 'Regional mirror')}</option>
            </select>
          </label>
          {prefs.routeMode !== 'DirectGitHub' && (
            <label>
              {prefs.routeMode === 'Mirror' ? t('镜像源', 'Mirror') : t('备用镜像', 'Fallback mirror')}{' '}
              <select
                value={prefs.mirrorPreset}
                onChange={(e) =>
                  save({ ...prefs, mirrorPreset: e.target.value as ReleasePreferences['mirrorPreset'] })
                }
              >
                <option value="GhFast">ghfast.top</option>
                <option value="GhProxy">gh-proxy.com</option>
                <option value="Custom">{t('自定义镜像', 'Custom mirror')}</option>
              </select>
            </label>
          )}
        </div>
        {prefs.routeMode !== 'DirectGitHub' && prefs.mirrorPreset === 'Custom' && (
          <div className="actions">
            <input
              aria-label={t('公开 HTTPS 镜像前缀', 'Public HTTPS mirror prefix')}
              type="url"
              placeholder="https://mirror.example/"
              autoComplete="off"
              maxLength={128}
              value={prefs.customMirrorPrefix ?? ''}
              onChange={(e) => edit({ ...prefs, customMirrorPrefix: e.target.value || null })}
              onBlur={(e) => {
                if (
                  dirty &&
                  !(
                    e.relatedTarget instanceof HTMLButtonElement &&
                    e.currentTarget.parentElement?.contains(e.relatedTarget)
                  )
                )
                  save(prefs)
              }}
            />
            <button disabled={!prefs.customMirrorPrefix || !dirty} onClick={() => save(prefs)}>
              {t('保存镜像', 'Save mirror')}
            </button>
            <button
              disabled={!dirty}
              onClick={() => {
                edit(saved)
                fail('')
              }}
            >
              {t('放弃修改', 'Discard changes')}
            </button>
            <small>
              {t(
                '请填公开 HTTPS 前缀，不含账号或参数。',
                'Use a public HTTPS prefix without credentials or queries.',
              )}
            </small>
          </div>
        )}
        <label className="actions">
          <input
            type="checkbox"
            checked={prefs.autoCheckOnStartup}
            onChange={(e) => save({ ...prefs, autoCheckOnStartup: e.target.checked })}
          />
          {t('启动时自动检查新版本', 'Check for updates on startup')}
          <small>
            {t(
              '仅查询最新版本号，绝不自动下载或安装',
              'Checks only. Never downloads or installs automatically.',
            )}
          </small>
        </label>
      </fieldset>
      <small>
        {t(
          '线路可选代理桥优先、GitHub 直连或国内镜像。下载前核验 GitHub 官方清单与 SLSA 构建来源证明，确认目标包和清单来自指定仓库、标签与发布工作流。镜像仅传输软件包。',
          'Choose proxy first, GitHub direct or a regional mirror. Before downloading, Relay checks the GitHub manifest and SLSA build provenance for both files against the repository, tag and release workflow. Mirrors only serve packages.',
        )}
      </small>
      <small>
        {t(
          'Windows Authenticode 代码签名用于验证程序发布者。SLSA 不能替代此签名，未签名程序仍可能触发 SmartScreen 警告。',
          'Windows Authenticode identifies the software publisher. SLSA cannot replace this signature. SmartScreen may still warn about unsigned software.',
        )}
      </small>
      <small>
        {t(
          '安装版与便携版共用 %LOCALAPPDATA%\\YueLingRelay 下的配置和凭据，请勿同时运行。安装程序启动失败时，当前版本会继续运行。',
          'Installed and portable editions share settings and credentials in %LOCALAPPDATA%\\YueLingRelay. Run only one at a time. If Setup fails to start, Relay stays open.',
        )}
      </small>
      {error && (
        <p className="warn" role="alert">
          {error} · {updateError(error, t)}
        </p>
      )}
      {result &&
        !result.error &&
        !checking &&
        (result.hasUpdate ? (
          <div className="readout stack compact">
            <div className="row">
              <h2 className="good">
                {t('发现新版本', 'Update available')} · v{result.latestVersion}
              </h2>
              <button onClick={copy}>
                <Copy />
                {t('复制发布地址', 'Copy release URL')}
              </button>
            </div>
            <small>
              {result.publishedAtUtc && new Date(result.publishedAtUtc).toLocaleDateString()}{' '}
              {result.installerSizeBytes && ' · ' + mib(result.installerSizeBytes)} ·{' '}
              {t('检查线路', 'Checked via')} · {route(result.routeUsed)}
            </small>
            {result.summary && (
              <div>
                <strong>{t('更新亮点', 'Release highlights')}</strong>
                <p className="releaseNotes">{result.summary}</p>
              </div>
            )}
            {!result.checksumsDownloadUrl && (
              <p className="warn">
                {t('缺少 GitHub 官方指纹，无法安全下载。', 'Official checksums missing. Download unavailable.')}
              </p>
            )}
            {!locked && result.checksumsDownloadUrl && (
              <div className="actions">
                {result.installerAssetName && result.installerDownloadUrl && (
                  <button className="primary" disabled={dirty} onClick={() => download('Installer')}>
                    {t('一键下载安装包 (.exe)', 'Download installer (.exe)')}
                  </button>
                )}
                {result.portableAssetName && result.portableDownloadUrl && (
                  <button
                    className={result.installerAssetName ? '' : 'primary'}
                    disabled={dirty}
                    onClick={() => download('Portable')}
                  >
                    {t('下载绿色便携包 (.zip)', 'Download portable (.zip)')}
                  </button>
                )}
                {!result.installerAssetName && !result.portableAssetName && (
                  <p>{t('暂未发布适用的下载包。', 'No compatible downloads published.')}</p>
                )}
              </div>
            )}
          </div>
        ) : (
          <p>
            {t('已是最新版本', 'Up to date')} · {route(result.routeUsed)}
          </p>
        ))}
      {status && status.stage !== 'Idle' && (
        <div className="stack compact line">
          <div className="actions">
            <strong role="status" className={status.stage === 'ReadyToInstall' ? 'tag good' : ''}>
              {stages[status.stage]}
            </strong>
            {status.targetVersion && 'v' + status.targetVersion} {status.assetName}
          </div>
          <small>
            {t('下载线路', 'Downloaded via')} · {route(status.routeUsed)}　{t('官方指纹来源', 'Checksum via')} ·{' '}
            {route(status.checksumSource)}　{t('证明来源', 'Provenance via')} ·{' '}
            {route(status.provenanceSource ?? null)}
          </small>
          {status.provenanceVerified && (
            <div className="actions">
              <span className="tag good">
                {preview && t('预览模拟 · ', 'Preview · ')}
                {t('SLSA 构建来源证明已通过验证', 'SLSA build provenance verified')}
              </span>
            </div>
          )}
          {active && (
            <>
              <progress
                aria-label={t('下载进度', 'Download progress')}
                max={100}
                value={status.totalBytes ? status.progressPercent : undefined}
              />
              <div className="row">
                <span>
                  {status.totalBytes ? status.progressPercent.toFixed(1) + '% · ' : ''}
                  {mib(status.downloadedBytes)} / {mib(status.totalBytes)} · {mib(status.bytesPerSecond)}/s
                </span>
                <button
                  disabled={cancelling}
                  onClick={() =>
                    run(async () => {
                      setStatus(await rpc('updates.cancel'))
                      cancel(true)
                    })
                  }
                >
                  {cancelling ? t('正在取消…', 'Cancelling…') : t('取消下载', 'Cancel download')}
                </button>
              </div>
            </>
          )}
          {status.stage === 'ReadyToInstall' && status.provenanceVerified && status.verifiedSha256 && (
            <>
              <code>{status.verifiedSha256.slice(0, 16)}…</code>
              {status.assetName?.endsWith('.exe') ? (
                <div className="actions">
                  <button
                    disabled={
                      checking || !!(result?.latestVersion && status.targetVersion !== result.latestVersion)
                    }
                    className="primary install"
                    onClick={apply}
                  >
                    {wizard
                      ? t('启动安装向导', 'Launch installer')
                      : t('立即安装并重启升级', 'Install and restart now')}
                  </button>
                  <label className="actions">
                    <input type="checkbox" checked={wizard} onChange={(e) => setWizard(e.target.checked)} />
                    {t('打开安装向导界面', 'Show setup wizard')}
                  </label>
                </div>
              ) : (
                <button
                  className="primary"
                  onClick={() =>
                    run(async () => {
                      await rpc('shell.openUpdatesDir')
                      if (preview) say(t('预览模拟 · 未打开目录', 'Preview · No folder opened'))
                    })
                  }
                >
                  {t('打开下载目录', 'Open download folder')}
                </button>
              )}
            </>
          )}
        </div>
      )}
    </section>
  )
}
