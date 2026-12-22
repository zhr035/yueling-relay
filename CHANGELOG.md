# 变更日志 · Changelog

[升级与回滚 / Upgrade & Rollback](#upgrade) · [操作指南 / User guide](docs/USER-GUIDE.md) · [安全策略 / Security](SECURITY.md)

## v2.1.0

| 类别 / Category | 中文 | English |
| --- | --- | --- |
| 新增 / Added | 独立应用通道、单通道切换与熔断、四态保护、四步向导、无凭据备份与手动更新检查。 | Per-client listeners, route changes and circuit breakers, four protection states, four-step setup, credential-free backups and manual release checks. |
| 变更 / Changed | 网络医生覆盖五家厂商。用量页显示数据可信度与 v2026.12.1 价目表。订阅 2.0 引入生命周期、学生优惠、续费调价与多币种预测。 | Diagnostics cover five vendors. Usage shows source confidence and versioned pricing. Plans track lifecycle, student offers, renewal price changes and currency forecasts. |
| 修复 / Fixed | Codex 跨日会话按事件增量归窗，目录不可用时显示未知。外部实例或单实例复用无法沿用受管启动的保护标记。 | Cross-day sessions contribute event deltas. Unavailable sources show unknown. External or reused instances no longer qualify for verified coverage. |
| 守卫 / Guard | 每次唤醒或切网通知立即撤销新连接授权。仅后台重检等待约 200 毫秒。复检熔断或手动锁定时关闭已有隧道。 | Each resume or network notification immediately revokes new-connection approval. Only automatic probes wait for about 200 ms of quiet. A trip or manual lock closes existing tunnels. |
| 本地用量 / Local usage | 启动初始化、进入用量页和手动刷新时扫描本地用量。停留在用量页期间每 60 秒扫描一次。修改订阅或预算币种、导入或恢复配置后也会重新扫描。 | Local usage scans run at startup, on opening Usage & Plans, every 60 seconds while the page is open and on manual refresh. Changes to subscriptions or the budget currency, configuration imports and backup restores also trigger a scan. |
| 隐私 / Privacy | 用量扫描按类型解析数值、布尔值和时间戳，模型和套餐只保留固定分类。用 SHA-256 哈希去重，逐行和逐文件清零缓冲。 | Usage scans parse typed numbers, flags and timestamps, retain fixed model and plan categories, deduplicate by SHA-256 digest and clear buffers after each line and file. |
| 备份 / Backups | 导入和恢复前保存快照。备份操作拒绝目标和祖先路径中的重解析点，用已核验的句柄读写和清理快照。 | Imports and restores save a snapshot first. Backup operations reject reparse points at the target and all ancestors. Reads, writes and snapshot cleanup use verified handles. |
| 活动配置 / Active settings | 从盘符根目录逐级核验并持有目录句柄，拒绝重解析点和多硬链接文件。通过已核验的句柄读取配置、隔离损坏文件，并将临时文件刷盘后用同一句柄分别原子替换 `settings.json.bak` 和 `settings.json`。 | Directory handles stay open from the drive root through `config`. Reparse points and files with multiple hard links are rejected. Reads and quarantine use verified handles. Each temporary file is flushed to disk and atomically renamed using the same handle to replace `settings.json.bak` or `settings.json`. |
| 安全 / Security | 发布前校验标签、摘要并为 ZIP 和清单生成 SLSA 来源证明，复核后创建草稿。 | The release workflow checks the tag and digests, attests both assets and rechecks them before drafting. |

## v2.0.0

| 类别 / Category | 中文 | English |
| --- | --- | --- |
| 新增 / Added | 结界守卫、本地用量统计、订阅台账和到期提醒。 | Cage Guard, offline usage metrics, a subscription ledger and renewal reminders. |
| 变更 / Changed | 从 Codex 扩展到多个 AI 客户端，支持按厂商域名分流。 | Discovery and domain rules expanded beyond Codex to multiple AI clients. |
| 修复 / Fixed | 守卫开启时，改变路由会关闭旧隧道，防止旧出口继续沿用。 | Guarded route changes retire old tunnels to prevent continued use of the previous exit. |
| 安全 / Security | 启动前核验、地区限制、IP 基线、防裸连和紧急熔断。 | Pre-launch checks, region policies, IP pinning, direct fallback protection and emergency lock. |

## v1.0.0

| 类别 / Category | 中文 | English |
| --- | --- | --- |
| 新增 / Added | 本地回环代理桥、隔离启动、托盘、规则、故障转移组和九层网络诊断。 | Loopback proxy, isolated launch, tray controls, routing rules, failover groups and nine-layer diagnostics. |
| 变更 / Changed | 以子进程环境指定桥地址，支持平滑切换或断开旧连接。 | Child processes receive the bridge address. Route switches can drain or close old connections. |
| 修复 / Fixed | 为历史遗留的用户代理变量提供只读预览、按键清理和冲突感知回滚。 | Read-only preview, selective cleanup and conflict-aware rollback address stale user proxy variables. |
| 安全 / Security | DPAPI 加密代理凭据和修复原值。注册表修复须单独确认并先写恢复记录。 | DPAPI protects proxy credentials and repair values. Explicit confirmation and a recovery record precede registry repair. |

<a id="upgrade"></a>
## 升级与回滚 / Upgrade & Rollback

**各便携目录共享同一 Windows 用户的数据。** 只保留旧程序目录无法还原配置。不要同时运行两版。

1. **升级前**　在「设置 → 本地配置备份」选择「导出配置备份（无凭据）」并标记来源版本。旧版没有此入口时，先彻底退出，再在本机私密保留该版 `%LOCALAPPDATA%\YueLingRelay\config\` 的副本。旧版原始配置与无凭据导出包格式不同。
2. **并行目录升级**　[核验发行包](SECURITY.md)后解压到新目录。保存工作，从托盘彻底退出旧版，再启动新版。核对节点、规则、通道与保护状态。监听地址变化时，重新从工作台启动客户端。
3. **撤销配置导入**　在「本地备份与自动回滚快照」按时间选择导入前的 `pre-import-*.json`，确认「恢复此快照」。也可从文件导入兼容的无凭据备份。快照位于 `%LOCALAPPDATA%\YueLingRelay\backups\`。恢复会替换配置，可能断开连接，须重新输入代理凭据并测活。
4. **退回旧版**　备份当前状态并彻底退出。使用目标版本匹配的配置。若保留的是旧版原始副本，在程序退出时另存当前配置，再放回旧版副本。若使用导出包，仅通过支持该格式的版本导入。不要直接把导出包改名为 `settings.json`。启动已核验的旧便携版，复查出口。无需修改系统代理、用户环境或 AI 客户端设置，也无需执行历史环境修复。

**Portable folders share per-user data.** Run one version at a time.

1. Export a credential-free backup in Settings and label it with the source version. For older builds without export, fully exit and keep a private local copy of the original `config` directory.
2. [Verify both assets](SECURITY.md), extract into a separate folder, exit the old tray process and start the new build. Check profiles, rules, channels and coverage. Relaunch clients if listener addresses changed.
3. To undo an import, restore the preceding `pre-import-*.json` snapshot from the local backup list or import a compatible export. Snapshots live in `%LOCALAPPDATA%\YueLingRelay\backups\`. Replacement may disconnect tunnels. Re-enter proxy credentials and test the route.
4. To downgrade, save current settings and exit. Use a matching configuration with the verified older build. Restore a raw directory copy only while stopped. Import an export through a compatible UI and never rename it to `settings.json`. Leave system proxies, user environment, repair records and AI settings alone.
