# 变更日志 · Changelog

[升级与回滚 / Upgrade & Rollback](#upgrade) · [操作指南 / User guide](docs/USER-GUIDE.md) · [安全策略 / Security](SECURITY.md)

## v2.2.1

| 类别 / Category | 中文 | English |
| --- | --- | --- |
| 发布流程 / Release CI | 将 `.github/workflows/release.yml` 创建草稿步骤切换为 `pwsh` 原生 UTF-8，修复云端草稿发行说明中文乱码。 | Switched the `.github/workflows/release.yml` draft-creation step to `pwsh` (native UTF-8) to eliminate Chinese release-note mojibake. |
| 分流与规则继承 / Routing | 修复 `RelaySettings.SnapshotFor` 在独立通道跟随全局节点时无视 `UseGlobalRules=false` 强行套用全局规则的问题，并在通道卡片明示实际生效的规则条数。多 AI 预设补齐 `oauth2.googleapis.com`、`www.googleapis.com`、`daily-cloudcode-pa.googleapis.com` 与 `marketplace.cursorapi.com` 精确域名；为已有配置提供不覆盖自定义规则与优先级的缺失域名一键补齐，若检测到与端口规则冲突或超出 2048 条上限则拒绝自动应用并列出冲突。 | Fixed `RelaySettings.SnapshotFor` so isolated channels following the global profile honor `UseGlobalRules=false`, and surfaced effective rule counts in the UI. Added exact domains `oauth2.googleapis.com`, `www.googleapis.com`, `daily-cloudcode-pa.googleapis.com`, and `marketplace.cursorapi.com` to multi-AI presets plus a non-destructive supplement that blocks auto-apply and reports conflicts when port-rule priorities or the 2,048-rule limit would be violated. |
| 桌面端接管 / Desktop proxy | 仅为已验证支持的 `Antigravity Desktop` 桥接启动动态附加 `--proxy-server=http://127.0.0.1:<当前端口>`，避免向不兼容应用统一传参；在通道页与文档明确建议其独立通道关闭全局规则继承（说明内置预设不含桌面字体/启动/更新主机）；完善已有实例复用与旧端口失效提示，明确区分绕过月玲直连本机上游与公网 IP 泄漏。 | Dynamically pass `--proxy-server=http://127.0.0.1:<current-port>` only for verified `Antigravity Desktop` bridge launches, without applying flags uniformly to incompatible apps; documented and surfaced in UI that Antigravity Desktop works best on a dedicated channel with global rules off because split presets omit desktop bootstrap/font/updater hosts; improved existing-instance and stale-port warnings. |
| 停止与退出提示 / Lifecycle | 彻底退出前即使当前活跃隧道为 0，也按已登记受管进程（含多实例与运行期间被排除的厂商）异步检查仍在依赖月玲端口的客户端并给出明确提示（绝不自动结束用户程序）；在日志与界面清晰区分手动熔断（端口仍监听返回 503/YL3020）、停止共享桥、释放独立通道与复用旧实例。 | Before exiting, check all tracked running managed bridge clients (including multiple instances and vendors excluded mid-session) even when active tunnels are 0, and warn without auto-terminating user apps; distinguish manual lock, stopping the shared bridge, releasing an isolated lane, and single-instance reuse in UI and logs. |
| 隧道异常与按厂商排除 / Teardown & exclusions | 仅在双向传数后将客户端正常断开或半关闭后对端 RST 归为正常 `Closed`，半关闭后的 `0/0` 或 `4/0` 远端 RST 与流中途上游复位仍准确报 `Failed / YL3001`。新增全局与单次按厂商排除入口，覆盖综合 IP/AI 检测（含 Cloudflare trace）、九层网络医生、启动发现（含匹配已知厂商路径的自定义项）、启动阻断与本地后台用量扫描。 | Classify client resets or post-EOF peer resets as normal `Closed` only after bidirectional CONNECT traffic, preserving `Failed / YL3001` for `0/0` or `4/0` half-close upstream resets and mid-stream upstream drops. Added global and per-run vendor exclusions across IP/AI checks, Network Doctor, discovery (including custom paths matching known vendors), launch gating, and local background usage scans. |

## v2.2.0

| 类别 / Category | 中文 | English |
| --- | --- | --- |
| B01 连接预算 / Capacity | 临时更新桥有独立通道配额，与共享桥和独立通道共用全进程 512 个握手、4096 条隧道的上限。满额立即返回 503 / YL3022。 | Temporary update bridges have separate lane quotas and share the process limits of 512 handshakes and 4,096 tunnels. Excess connections receive 503 / YL3022 immediately. |
| B02 出口核验 / Exit checks | 导入或恢复无凭据配置时，受影响的共享桥、独立通道及规则和故障转移组会立即撤销旧授权。启用守卫时，复检通过前新连接返回 YL3020。 | Credential-free imports and restores revoke prior approval on affected shared and isolated routes, including rules and failover groups. Guarded routes reject new connections with YL3020 until verified again. |
| B03 明文 HTTP / HTTP | 即时转发临时响应，最多 8 份、合计不超过 64 KiB。最终响应决定健康状态和建链计数。请求开始写出后不重放。 | The bridge forwards up to eight interim responses totaling at most 64 KiB. The final response determines health and tunnel evidence. Once writing starts, requests are never replayed. |
| B04 更新验证 / Updates | Sigstore v0.3 强制核验 SET、Merkle 包含证明和签名检查点。缺失或校验失败返回 YL4104。重复的目标资产名也会被拒绝。 | Sigstore v0.3 requires a valid SET, Merkle inclusion proof and signed checkpoint. Missing or invalid evidence returns YL4104. Duplicate target asset names are rejected. |
| 三.B 界面 / UI | 主入口统一为「首页 · 一键启动」「代理与 IP 检测」「额度与订阅」「结界守卫」。六项进阶工具默认折叠。通道页区分共享桥、等待流量和信息源暂不可用。 | Four main entries with six collapsed tools. Guard distinguishes shared bridges, pending traffic and unavailable probes. |
| 三.B 额度 / Quota | 首页与详情标注额度快照采集时间、已用与剩余比例、重置倒计时。订阅周期与本机近 30 天预算估算均按剩余量填充。高于 40% 为青，15% 至 40% 为琥珀，低于 15% 为红。证据不足显示未知。 | Home and details show capture time, remaining and used shares and reset countdowns. Cycle and rolling 30-day budget bars show remaining shares. Amber includes both 15% and 40%. Missing evidence shows as unknown. |
| 三.C 检测 / Checks | 标明第三方出口信息的来源、时间和局限，区分出口查询和目标服务网络可达性。匿名探测不验证账号权限。 | Exit estimates show source, time and limits. Endpoint checks establish network reachability only. |
| 三.D 文档 / Docs | 重拍[六张模拟预览和演示 GIF](README.md#start)，补充[实机验收矩阵](README.md#features)、协议限制、[错误码](docs/USER-GUIDE.md#errors)与[信任边界](SECURITY.md)。完整客户端联网均未测试。 | Refreshed six simulated screenshots and the walkthrough. Documented Windows test coverage, protocol limits, error codes and trust boundaries. Full live client testing remains outstanding. |
| 三.A 安全更新 / Secure updates | 下载前从 GitHub 获取官方清单与 SLSA 构建来源证明，离线核验仓库、标签、发布工作流及目标包和清单的摘要。证明缺失或无效时以 YL4104 阻止下载。界面区分构建证明与 Authenticode，提示 SmartScreen 风险。 | Before downloading, Relay obtains the manifest and SLSA provenance from GitHub and verifies the repository, tag, release workflow and both digests offline. Missing or invalid proof blocks the download with YL4104. The UI explains Authenticode and possible SmartScreen warnings. |
| 三.A 测试 / Tests | 覆盖包与清单同时被替换、签名和证书篡改、截断与断网、启动失败、升级保留 DPAPI 凭据及无凭据快照回滚。 | Added tests for simultaneous package and manifest replacement, tampered signatures and certificates, truncation, disconnects, launch failures, DPAPI retention and credential-free rollback. |
| P2-6 修复 / Fix | 启动时仅解析本机 LocalAppData 基准目录，支持迁移联接。配置、凭据、日志、备份、恢复、报告、更新和 WebView2 共用物理根，子级联接仍拒绝（YL4102）。 | Resolve only the local LocalAppData base at startup. Settings, credentials, logs, backups, recovery, reports, updates and WebView2 share one physical root after a junction migration. Child junctions remain blocked (YL4102). |
| P2-6 安全 / Security | 仅经离线代理组件验证的 Gemini CLI 独立通道可显式启用每次启动的临时认证。认证失败返回 407，口令不转发。共享桥和桌面端保持未认证，状态单独显示。模式不兼容时阻止认证启动（YL3024）。[实测范围](docs/P2-6.md) | Isolated Gemini CLI launches with the offline-tested proxy component can opt into a fresh local password. Failed authentication returns 407. Local credentials stay off upstream requests. Desktop and shared listeners remain unauthenticated. Status reports authentication separately from identity. Incompatible requests fail with YL3024. [Test scope](docs/P2-6.md) |
| P1-5 修复 / Fix | 握手与转发分开计数。每通道最多同时握手 256 条、转发 2048 条，全进程分别为 512 条和 4096 条。达到上限时立即返回 HTTP 503（YL3022）。半关闭的 CONNECT 隧道连续 5 分钟无数据才回收，双向打开的空闲隧道保持连接。停止或重启时等待任务结束并释放配额。 | Handshakes and tunnels have separate limits of 256 and 2,048 per channel, with 512 and 4,096 shared across the process. Excess connections receive HTTP 503 (YL3022) immediately. Half-closed CONNECT tunnels expire after five minutes without data. Fully open idle tunnels stay connected. Stop and restart wait for tasks to finish and release their slots. |
| P1-4 修复 / Fix | 新配置默认每 120 秒巡检，保留已保存的合法间隔。同节点自动巡检合并请求，各信息源单独退避，`Retry-After` 在本地限为 1 至 300 秒，超过 300 秒按 300 秒执行。探测未成功时，混合故障或有来源处于退避窗口均按 `YL3023`（未验证）处理。仅当全部候选信息源均在代理建链阶段失败时，才归类为 `ProxyDropped`。手动和启动前核验使用新探测。IPv4、IPv6 分别记录基线，首次切换地址族需复检，防裸连要求同族对照。切网、唤醒、路由或凭据变化后立即暂停相关新连接。信息源暂不可用时显示「未验证」（YL3023），不因此切断已有隧道，其安全性无法保证。 | New policies check every 120 seconds. Saved intervals remain unchanged. Automatic checks share requests per node. Each source backs off independently. Relay limits `Retry-After` to 1–300 seconds and caps longer waits at 300 seconds. If verification fails, mixed failures or a source in backoff yield `YL3023` (unverified). `ProxyDropped` requires proxy connection failures for every candidate source. Manual and pre-launch checks use fresh probes. IPv4 and IPv6 have separate baselines. A new family needs confirmation and leak checks require a same-family comparison. Network changes, resume, route changes and credential changes pause affected new connections immediately. A source outage leaves the exit unverified (YL3023). Existing tunnels stay open without a safety guarantee. |
| P0-2 修复 / Fix | 通道状态分别显示出口核验、通道流量与进程身份。仅当出口核验有效，且专属通道在本次启动后、当前路由代次成功建立新隧道时，才显示「已观察到通道流量」。共享桥、端口扫描、失败握手和旧隧道均不算应用流量证据。回环端口无法证实进程身份或保证所有请求都经过代理。 | Channel status separates exit verification, traffic and process identity. “Channel traffic observed” requires a verified exit and a new tunnel on the isolated channel in the current route generation after launch. Shared traffic, port scans, failed handshakes and old tunnels do not qualify. Loopback ports cannot prove process identity or guarantee that all requests use the proxy. |
| 安装 / Installation | 新增当前用户级 Windows x64 安装包，支持原地升级。保留自包含便携包，两版共用用户数据。 | Per-user Windows x64 Setup supports in-place upgrades. The self-contained portable ZIP shares the same user data. |
| 更新 / Updates | 支持代理桥优先、GitHub 直连与镜像下载。启动检查可选，下载和安装需确认。官方摘要随下载核验，安装前再次核对大小与 SHA-256。 | Choose Relay first, direct GitHub or a binary mirror. Startup checks are optional. Users initiate downloads and installation. Setup size and SHA-256 are rechecked before launch. |
| 首页 / Home | 四个常用入口加一个可展开的进阶工具菜单。首页三步选节点、启动 AI、看保护范围与额度。 | Four main pages and one expandable menu put route selection, launch, coverage and quota on Home. |
| 检测 / Checks | 新增 IP 纯净度估算、可选深度情报、Cloudflare 出口对照与五家 AI 匿名连通性检测。 | Exit risk estimates, optional deep lookup, Cloudflare comparisons and anonymous checks cover five AI services. |
| 额度 / Quota | 电量条改为显示剩余比例，详情同时标注已用比例和重置倒计时，可对照增量统计与多币种订阅预测。 | Bars now show remaining quota alongside usage, reset timers, local deltas and multi-currency forecasts. |
| 入门 / Quickstart | 更新四步向导、六张模拟预览截图、演示动图与图文上手指南。 | Updated four-step setup, six preview screenshots, a walkthrough GIF and an illustrated guide. |
| 测试与安全 / Tests & security | 增加更新来源与文件校验、IP 情报、凭据排除和界面预览测试。发布流程在证明前与下载后复核双包与清单，为三份文件生成 SLSA 构建来源证明。 | Added update, IP lookup, secret exclusion and preview tests. Release checks run before attestation and after artifact download. Provenance covers both binaries and the manifest. |
| 监听修复 / Listener fix (P0-1) | 代理桥遇到临时套接字错误时按 10 毫秒至 1 秒指数退避重试。连续失败 5 次后报告 YL3001，启用结界时须在恢复后重新验证。不可恢复的故障会释放监听端口，旧隧道结束不再覆盖失败状态，支持安全重启。 | The bridge retries transient socket errors with exponential backoff from 10 ms to 1 s. Five consecutive failures trigger YL3001. Cage Guard requires fresh verification after recovery. Fatal errors release the listening port for a safe restart, and closing old tunnels no longer overwrites the failure state. |
| P0-3 修复 / Fix | 明文 HTTP 请求开始写入后不再自动重放。有效的 502/503 原样透传，407 标记认证错误（YL3010），收到响应头前断连、响应头损坏（YL3012）或超时（YL3004）会计入节点健康。新增本地回环测试，覆盖 CONNECT 故障转移与 30 秒冷却恢复。 | Plain HTTP requests are never retried once writing begins. Valid 502/503 responses pass through unchanged. A 407 marks an authentication error (YL3010). Disconnects before the response, malformed headers (YL3012) and response timeouts (YL3004) count toward upstream health. Local loopback tests cover CONNECT failover and recovery after the 30-second cooldown. |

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

**安装版和各便携目录共享同一 Windows 用户的 `%LOCALAPPDATA%\YueLingRelay\` 数据。** 卸载安装版不会删除配置、凭据、备份和恢复记录。只保留旧程序目录无法还原配置。不要同时运行两版。

1. **升级前**　在「进阶工具 → 设置与更新 → 本地配置备份」（旧版在「设置」）选择「导出配置备份（无凭据）」并标记来源版本。旧版没有此入口时，先彻底退出，再在本机私密保留该版 `%LOCALAPPDATA%\YueLingRelay\config\` 的副本。旧版原始配置与无凭据导出包格式不同。
2. **升级或从便携版转安装版**　保存工作。应用内升级在「设置与更新」下载，校验通过后确认安装并重启。手动升级先[核验发行包](SECURITY.md)，从托盘彻底退出旧版，再双击 Setup 原地覆盖或首次安装。继续使用便携版时完整解压到新目录再启动。核对节点、规则、通道与保护状态。监听地址变化时，重新从工作台启动客户端。
3. **撤销配置导入**　在「本地备份与自动回滚快照」按时间选择导入前的 `pre-import-*.json`，确认「恢复此快照」。也可从文件导入兼容的无凭据备份。快照位于 `%LOCALAPPDATA%\YueLingRelay\backups\`。恢复会替换配置，可能断开连接，须重新输入代理凭据及可选检测 Key 并测活。
4. **退回旧版**　备份当前状态并彻底退出。使用目标版本匹配的配置。若保留的是旧版原始副本，在程序退出时另存当前配置，再放回旧版副本。若使用导出包，仅通过支持该格式的版本导入。不要直接把导出包改名为 `settings.json`。启动已核验的旧便携版，复查出口。无需修改系统代理、用户环境或 AI 客户端设置，也无需执行历史环境修复。

**Setup and portable builds share per-user data.** Uninstalling Setup preserves settings, secrets, backups and recovery records. Run one version at a time.

1. Export a credential-free backup in Settings and label it with the source version. For older builds without export, fully exit and keep a private local copy of the original `config` directory.
2. Save work and confirm a verified in-app update, or [verify the release](SECURITY.md) and exit the tray app before manual installation. Run Setup to upgrade in place or switch from portable. For a portable upgrade, extract into a separate folder. Check profiles, rules, channels and coverage. Relaunch clients if listener addresses changed.
3. To undo an import, restore the preceding `pre-import-*.json` snapshot from the local backup list or import a compatible export. Snapshots live in `%LOCALAPPDATA%\YueLingRelay\backups\`. Replacement may disconnect tunnels. Re-enter proxy credentials and the optional lookup key, then test the route.
4. To downgrade, save current settings and exit. Use a matching configuration with the verified older build. Restore a raw directory copy only while stopped. Import an export through a compatible UI and never rename it to `settings.json`. Leave system proxies, user environment, repair records and AI settings alone.
