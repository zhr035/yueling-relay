# 安全策略 · Security policy

| 版本 / Version | 支持范围 / Support |
| --- | --- |
| 2.2.x | 接受安全报告，建议使用最新补丁版 / Supported. Use the latest patch. |
| < 2.2.0 | 建议备份后升级 / Back up settings and upgrade. |

## 私密报告 / Private disclosure

请使用 [GitHub Private Vulnerability Reporting](https://github.com/zhr035/yueling-relay/security/advisories/new)。**请勿在公开 Issue、讨论或 PR 中披露未修复漏洞。** 若入口不可用，请先公开询问如何建立私密联系，省略漏洞细节。

请提供受影响的版本、Windows 版本、启动方式、预期与实际结果、最小复现步骤和影响范围。使用模拟节点与虚构路径。请勿附上真实地址、账号、密钥、会话、未审核的日志、配置备份或恢复快照。

我们的目标是 **3 个工作日内确认收到，7 个工作日内给出初步评估**，随后至少每 14 天同步进度，直到修复或结案。修复时间取决于影响和复现情况。请在私密报告中协商披露日期与署名。

Use the [private reporting form](https://github.com/zhr035/yueling-relay/security/advisories/new). **Keep unpatched issues out of public issues, discussions and pull requests.** If the form is unavailable, ask publicly for a private contact channel without disclosing details.

Include the app and Windows versions, launch mode, expected and actual behavior, minimal reproduction and impact. Use synthetic data. Omit credentials, personal identifiers, real addresses, session files, raw logs, backups and recovery records.

We aim to acknowledge reports within **3 business days**, provide an initial assessment within **7 business days** and update reporters at least every 14 days until resolution. Fix dates depend on impact and reproducibility. Coordinate disclosure and credit privately.

## 信任边界 / Trust boundaries

| 范围 / Area | 行为与限制 / Behavior and limits |
| --- | --- |
| 监听与管理 / Listener | 仅独占绑定 `127.0.0.1:0`，由系统分配端口。监听地址不能证明调用进程的身份。管理仅经来源验证的 WebView2 JSON-RPC。Exclusive, ephemeral loopback listeners cannot authenticate the caller. Management uses origin-checked WebView2 messages with no HTTP control port. |
| 传输 / Transport | CONNECT 只转发字节，不解密客户端 HTTPS，不安装根证书。明文 HTTP Basic 和 SOCKS5 密码认证需要可信传输环境。CONNECT forwards bytes without TLS interception or root certificates. Plain HTTP Basic and SOCKS5 password authentication need a trusted transport. |
| 凭据 / Credentials | 当前用户 DPAPI 加密保存代理凭据，无法防御同一账户下的恶意代码。用量扫描只提取本地会话指标和活动元数据，不打开 AI 登录或凭据文件。DPAPI protects stored proxy credentials within the current Windows account. Malicious code running as that user is outside this boundary. Usage scanning extracts metrics and activity metadata without opening AI credential files. |
| 环境 / Environment | 启动、切换、扫描、测活和诊断不写 `HKCU\Environment`。代理覆盖仅用于子进程。仅[显式环境修复](docs/adr/ADR-002-explicit-environment-repair-boundary.md)经二次确认与加密备份后可清理选定用户代理键。回滚单独确认，跳过冲突。Normal operations override only child environments. Only explicit repair can remove selected user proxy keys after a second confirmation and an encrypted recovery snapshot. Rollback needs separate confirmation and skips conflicts. |
| 结界 / Cage Guard | 控制范围仅限受管桥上的流量。无法覆盖外部启动、复用单实例或忽略代理导致的直连，巡检间隙也可能发生变化。Only bridge traffic is in scope. External or reused processes may bypass it. Changes can occur between checks. |
| 出站请求 / Outbound requests | 出口核验会联系第三方 IP 服务，防裸连会另做直连对照。网络医生访问所选厂商，更新按所选线路访问 GitHub 或软件包镜像。IP checks expose the corresponding exit address to the probe provider. Leak checks also expose the direct exit. Diagnostics contact vendor endpoints and updates use the selected route to GitHub or a binary mirror. |

工具不广播环境变更，不改动 WinINET、WinHTTP、hosts 或路由表。Relay never broadcasts environment changes or modifies WinINET, WinHTTP, hosts or routing tables.

### 运行时边界 / Runtime boundaries

**监听与转发**　临时监听错误按 10 毫秒至 1 秒退避，连续 5 次失败报告 YL3001，启用守卫时恢复后重新核验。致命错误释放监听端口。明文 HTTP 仅支持标准 HTTP/1.x 绝对 URI 请求（当前仅接受 HTTP/1.1）和固定长度正文，不覆盖 HTTP/2 或任意协议升级。请求开始写出后绝不自动重放，避免重复操作。有效的 502 / 503 原样透传，407 标记代理认证失败。半关闭 CONNECT 连续 5 分钟无数据才回收。

**Listener and forwarding** use a 10 ms to 1 s backoff for transient accept failures. Five consecutive failures report YL3001. Guarded bridges must reverify after recovery. Fatal failures release the listener. Plain HTTP supports standard absolute-URI HTTP/1.x requests (currently HTTP/1.1) and fixed-length bodies only. HTTP/2 and arbitrary upgrades are outside scope. Once writing begins Relay never replays a request. Half-closed CONNECT tunnels expire after five idle minutes.

**证据与本地认证**　出口核验、通道流量、进程身份是三项独立证据。只有出口核验有效，且本次启动后专属通道在当前路由代次成功建立新隧道，才显示「已观察到通道流量」。共享桥和失败握手无法提供此证据。进程身份始终未证实。Electron / Chromium 可能忽略环境代理或复用旧窗口。

共享桥、桌面客户端和普通 CLI 的回环监听不要求本地认证，同机进程可能使用它。仅[离线验证过的 Gemini CLI 0.72.0 代理组件与 Node 24.19.0](docs/P2-6.md)对应的独立通道可选临时随机认证。新认证启动、子进程退出、启动失败或停桥会撤销口令，既有隧道可能仍在。无有效认证返回 407。该口令不转发给上游。临时随机凭据仅写入本次受管子进程的代理环境变量，不写入全局系统环境、配置、日志或备份。同 Windows 账户下的其他代码仍可能读取进程环境，子进程也可能继续传递这些变量。完整客户端联网均[未测试](README.md#features)。

**Evidence and local authentication.** Channel traffic observed requires a verified exit and a newly established tunnel on the isolated route after launch. Neither proves process identity. Electron or Chromium may reuse a process or ignore proxy variables. Other local processes can use unauthenticated listeners. Only the isolated Gemini CLI 0.72.0 and Node 24.19.0 combination permits opt-in random authentication based on offline component tests. Relaunch with authentication, exit, launch failure or bridge shutdown revokes the secret for new requests. Temporary random credentials go only into the proxy variables of this managed child process. They stay out of the global environment, settings, logs and backups. Other code running under the same Windows account may read the process environment. Child processes may pass these variables on. No full client received live acceptance testing.

**结界守卫**　每次收到唤醒、网络可用性或地址变化通知，开启守卫的桥都会立即撤销新连接授权并取消旧探测。复检通过前，新连接返回 503 / YL3020。只有后台重检等待最后一次通知后约 200 毫秒。通知本身不会关闭已有隧道，复检触发熔断或手动锁定时会切断。已熔断的桥须复检解锁。

**Cage Guard** immediately revokes new-connection approval and cancels stale probes on every resume, network availability or address notification. Guarded bridges reject new requests with 503 / YL3020 until verification succeeds. Only automatic probes wait for about 200 ms of quiet. Existing tunnels survive the notification and close if the recheck trips the breaker or you lock the bridge. A tripped bridge requires a successful reset.

新配置默认每 120 秒巡检，保留已保存的合法值。按节点及 IPv4 / IPv6 分族记录基线，首次切换地址族需复检，防裸连要求同族直连对照。单纯信息源故障不会触发熔断。New configurations default to 120 seconds. Baselines are separate per route node and IP family. Switching families requires rechecking. Leak detection requires a same-family direct comparison.

| 代码 / Code | 处置与范围 / Behavior |
| --- | --- |
| YL3022 | 握手并发上限为单通道 256、全进程 512，活跃隧道为单通道 2048、全进程 4096。过载立即返回 HTTP 503。Excess handshakes or tunnels receive HTTP 503 immediately. |
| YL3023 | 出口信息源限流、超时、不可用或缺少同族直连对照。状态停留未验证，新连接暂停，现有隧道安全性无法保证。Missing same-family evidence or a probe outage pauses new connections. Existing tunnels may remain open without assurance. |
| YL3024 | 请求临时认证的客户端、运行时或监听模式不在已验证范围，拒绝启动，不自动降级。Unsupported authentication requests fail without fallback. |
| YL4104 | 更新资产、官方摘要、SLSA 构建来源证明或安装校验失败，或安装程序启动失败。停止更新。Invalid assets, digests, provenance, installation checks or Setup launch failures stop the update. |

**本地用量**　应用启动初始化和进入「额度与订阅」时会请求本地扫描。在首页或「额度与订阅」停留期间每 60 秒再请求一次。手动刷新、修改订阅或预算币种、导入或恢复配置后也会刷新。对近 30 天修改的 Codex 和 Claude JSONL，仅提取时间戳、Token 计数、额度窗口与重置时间、点数布尔标志和数值余额，以及固定模型族与套餐分类。未知模型统一为 `unrecognized-model`，未知套餐和无效余额为空。UUID 与请求标识仅以不可逆 SHA-256 摘要在本次扫描中去重。Antigravity / Gemini 仅统计目录项数量和修改时间。

**Local usage** refreshes at startup, on entry to Quota & subscriptions and every 60 seconds on Home or that page. Manual refresh, plan or budget currency changes, imports and restores also trigger scans. For Codex and Claude JSONL modified in the last 30 days, the scanner extracts timestamps, token counts, quota windows and resets, credit flags and numeric balances, plus fixed model and plan categories. Unknown models become `unrecognized-model`. Unknown plans and invalid balances become null. Only one-way SHA-256 digests of UUIDs and request IDs are used for deduplication during a scan. Antigravity / Gemini contribute only entry counts and modification times.

原始字节会暂存于复用缓冲区。解析器跳过正文与提示词，不将任意字段名或原始文本转成字符串。每行处理结束清零已用行缓冲，文件读取结束时再清零整块和整行缓冲，两处均通过 `finally` 调用 `CryptographicOperations.ZeroMemory`。这只覆盖扫描器管理的缓冲区。

Raw bytes temporarily occupy reusable buffers. The parser skips message bodies and prompts without materializing arbitrary names or values as strings. Two `finally` blocks call `CryptographicOperations.ZeroMemory` on the used line after each record and on both full buffers when file processing ends. This covers scanner-owned buffers only.

**数据根目录 / Data root**　仅在启动时解析本机 LocalAppData 基准目录的迁移联接，使用核验后的物理根。拒绝网络根，子级仍拒绝重解析点和多硬链接文件。Only the local LocalAppData base may resolve through a migration junction at startup. Network roots, descendant reparse points and files with multiple hard links remain blocked.

**配置备份 / Backups**　导入、导出、快照恢复与清理拒绝目标或任何祖先的重解析点。读写与清理使用已核验最终路径的同一句柄。Imports, exports, restores and snapshot cleanup reject reparse points at the target or any ancestor. Reads, writes and cleanup use the same handle whose final path was verified.

### 自动更新 / Auto-updater

- **来源与线路**　`ProxyFirst` 优先经月玲代理桥访问 GitHub，可因网络错误回退到直连，二进制包还可回退到镜像。`DirectGitHub` 只走官方直连。`Mirror` 仅把安装包或便携包交给镜像传输。版本元数据、构建来源证明与 `SHA256SUMS.txt` 始终来自官方 GitHub。镜像可见下载者的来源地址和所选文件。可选的启动检查只查版本，下载、安装需要用户操作。
- **网络边界**　自定义镜像限公开 HTTPS 前缀，禁止用户信息、查询参数和片段。直连和镜像请求在建立连接时解析域名，任何结果属于私网、回环或被拒绝的保留地址时中止，套接字只连接已验证的地址列表。经代理桥时由该路径负责目标解析。关闭自动重定向和 Cookie，版本和证明 API 禁止跳转，文件请求最多手动跟随五次 HTTPS 跳转，拒绝用户信息与片段。只允许默认端口的 `github.com`、`*.githubusercontent.com`，镜像请求另允许原镜像的同一主机与端口。
- **落盘与执行**　按版本和文件名核对官方资产 URL。先核验官方清单和构建证明，再流式计算下载摘要，单包限 200 MiB。在 `%LOCALAPPDATA%\YueLingRelay\updates\` 内通过 `VerifiedFilePath` 持有已验证的目录和文件句柄，拒绝重解析点及多硬链接。启动安装包前再核对最终路径、大小和 SHA-256，保持不共享写入或删除的句柄，使用 `UseShellExecute = false` 直接启动。ZIP 只提供打开目录的入口。`YL4104` 表示资产、摘要、证明或安全边界检查未通过，或安装程序启动失败，请停止使用该文件。
- **构建证明**　按所选包的 SHA-256 向 GitHub 请求证明。同一份 SLSA v1 声明必须绑定包和清单原始字节的摘要、仓库、发布标签与工作流。限定仓库 `zhr035/yueling-relay`、对应的 `refs/tags/<版本标签>` 和 `.github/workflows/release.yml`。缺失或篡改即以 YL4104 终止。应用使用内置 Fulcio 证书链及 Rekor 公钥离线验证 Sigstore v0.3、签名时间戳、日志正文、证书身份和 DSSE 签名。每份被接受的证明都必须通过 Rekor 签名条目时间戳（SET）、`inclusionProof` 的 Merkle 路径和签名检查点（`checkpoint.envelope`）校验。检查点须绑定日志来源、树大小与根哈希，任一项缺失或无效均拒绝。信任根轮换须随应用更新。
- **剩余风险**　构建证明依赖仓库和发布工作流本身的安全，不能保证代码无缺陷。SLSA 不能替代验证 Windows 发布者身份的 Authenticode 代码签名。当前安装包未签名，仍可能触发 [SmartScreen 警告](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)。

Metadata, attestations and checksums always come from GitHub. The metadata and attestation APIs reject redirects. Only binaries may use a mirror. Custom prefixes require public HTTPS without credentials, queries or fragments. Direct and mirror connections reject non-public DNS results and connect to the vetted addresses. File redirects are limited to five trusted HTTPS hops. Proxy routes delegate target resolution to the bridge path.

Relay streams and hashes each download against its official digest. Verified directory and file handles reject reparse points and multiple hard links. Before starting Setup, Relay checks the path, length and digest again and prevents write/delete sharing through process creation. ZIP updates open the folder for manual extraction. Before downloading either binary, Relay requires one SLSA v1 statement binding its digest and the raw manifest digest to this repository, release tag and workflow. Offline Sigstore v0.3 checks use pinned Fulcio and Rekor keys, the signed entry timestamp, log body, certificate identity and DSSE signature. Every accepted bundle requires a valid signed entry timestamp (SET), Merkle inclusion path (`inclusionProof`) and signed checkpoint (`checkpoint.envelope`) binding the log origin, tree size and root hash. Missing or invalid evidence fails verification. Key rotation requires an app update.

Provenance relies on the security of the repository and workflow. It cannot guarantee bug-free code. The installer lacks a Windows Authenticode publisher signature and may trigger SmartScreen warnings.

### IP 纯净度与 AI 检测 / IP Purity & AI Checks

| 用途 / Purpose | HTTPS 目标 / Destinations |
| --- | --- |
| 出口情报 / Exit information | `my.ippure.com/v1/info`，回退至 `ipwho.is`、`ipinfo.io/json`。配置 Key 后先查 `api.ipapi.is`。 |
| 出口对照 / Edge traces | `claude.ai/cdn-cgi/trace`、`chatgpt.com/cdn-cgi/trace` |
| Claude、Codex | `api.anthropic.com/v1/models`、`api.openai.com/v1/models` |
| Gemini、Antigravity、Cursor | `generativelanguage.googleapis.com`、`cloudcode-pa.googleapis.com`、`api2.cursor.sh` |

本工具尊重各服务商的服务条款及地区、账户政策。用户触发的检测会向上述服务暴露所选出口的 IP。上游分流或 CDN 可能让查询服务和目标厂商看到不同的出口，单凭不一致无法判定 DNS 泄露。匿名 AI 探测不读取或发送 AI 账号凭据、会话或提示词，不调用模型。可达性不代表账号权限。纯净度是风险预估，无法保证免受风控。可选的 `ipapi.is` Key 只用于该服务的 HTTPS 查询，当前用户 DPAPI 加密保存，不写入应用日志，也不进入无凭据导出和配置回滚快照。请勿分享含 Key 的请求地址。

Relay respects provider terms and regional and account policies. Checks expose the selected exit IP to third parties. Routing and CDNs can change the observed exit. A mismatch alone cannot establish a DNS leak. Anonymous AI probes send no AI credentials, session content or prompts and do not invoke models. Reachability cannot confirm account access. The optional ipapi.is key goes to that provider over HTTPS. Current-user DPAPI protects it at rest. Application logs, credential-free exports and rollback snapshots exclude the key.

## 验证发行包 / Verify a release

以 v2.2.0 为例，请按实际发布版本替换标签，从[同一发行页](https://github.com/zhr035/yueling-relay/releases/latest)下载 `YueLingRelay-v2.2.0-win-x64-Setup.exe`、`YueLingRelay-v2.2.0-win-x64-portable.zip` 与 `SHA256SUMS.txt`。在三份文件所在目录用 Windows PowerShell 和已配置的 [GitHub CLI](https://cli.github.com/manual/gh_attestation_verify) 执行。

Download all three files from the same release. Check the two exact SHA-256 lines in order, then verify GitHub SLSA provenance for the installer, portable archive and manifest.

```powershell
$ErrorActionPreference = 'Stop'
$tag = 'v2.2.0'
$repo = 'zhr035/yueling-relay'
$setup = "YueLingRelay-$tag-win-x64-Setup.exe"
$zip = "YueLingRelay-$tag-win-x64-portable.zip"
$setupHash = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$lines = @(Get-Content -LiteralPath SHA256SUMS.txt -Encoding ASCII)
if ($lines.Count -ne 2 -or $lines[0] -cne "$setupHash  $setup" -or $lines[1] -cne "$zipHash  $zip") {
    throw 'SHA256 mismatch'
}
foreach ($asset in @($setup, $zip, 'SHA256SUMS.txt')) {
    gh attestation verify $asset --repo $repo --source-ref "refs/tags/$tag" --signer-workflow "$repo/.github/workflows/release.yml"
    if ($LASTEXITCODE -ne 0) { throw "Provenance verification failed for $asset" }
}
```

若已独立确认发布提交，可在循环内的验证命令末尾追加 `--source-digest <commit-sha>`，将占位符替换为该提交的完整 SHA。此处使用源码提交值，不使用 ZIP 摘要。

Optionally append `--source-digest <commit-sha>` to the verification command inside the loop. Replace the placeholder with the independently verified full source commit SHA for the release.

摘要匹配只能说明与清单一致。进一步核对仓库、标签和签发工作流。缺少证明或任一检查失败时，请停止解压和运行，重新核对版本与来源。

A matching digest establishes consistency with the manifest. Verify the repository, tag and signing workflow as well. If evidence is missing or verification fails, stop before extraction or execution and check the source. Provenance does not guarantee defect-free software.
