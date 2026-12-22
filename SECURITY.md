# 安全策略 · Security policy

| 版本 / Version | 支持范围 / Support |
| --- | --- |
| 2.1.x | 接受安全报告，建议使用最新补丁版 / Supported. Use the latest patch. |
| < 2.1.0 | 建议备份后升级 / Back up settings and upgrade. |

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
| 结界 / Cage Guard | 只保护由本工具启动、经核验且实际通过受管桥的流量。外部启动、单实例复用、绕过代理和巡检间隙的变化不受保证。Only verified, Relay-launched traffic through the managed bridge is covered. External launches, reused instances, bypass traffic and changes between checks remain outside this guarantee. |
| 出站请求 / Outbound requests | 出口核验会联系第三方 IP 服务，防裸连会另做直连对照。网络医生访问所选厂商，手动更新检查直连 GitHub。IP checks expose the corresponding exit address to the probe provider. Leak checks also expose the direct exit. Diagnostics contact vendor endpoints and manual update checks contact GitHub directly. |

工具不广播环境变更，不改动 WinINET、WinHTTP、hosts 或路由表。Relay never broadcasts environment changes or modifies WinINET, WinHTTP, hosts or routing tables.

### 运行时边界 / Runtime boundaries

**结界守卫**　每次收到唤醒、网络可用性或地址变化通知，开启守卫的桥都会立即撤销新连接授权并取消旧探测。复检通过前，新连接返回 503 / YL3020。只有后台重检等待最后一次通知后约 200 毫秒。通知本身不会关闭已有隧道，复检触发熔断或手动锁定时会切断。已熔断的桥须复检解锁。

**Cage Guard** immediately revokes new-connection approval and cancels stale probes on every resume, network availability or address notification. Guarded bridges reject new requests with 503 / YL3020 until verification succeeds. Only automatic probes wait for about 200 ms of quiet. Existing tunnels survive the notification and close if the recheck trips the breaker or you lock the bridge. A tripped bridge requires a successful reset.

**本地用量**　应用启动初始化、进入用量页及停留期间每 60 秒都会请求本地扫描。手动刷新、修改订阅或预算币种、导入或恢复配置后也会刷新。对近 30 天修改的 Codex 和 Claude JSONL，仅提取时间戳、Token 计数、额度窗口与重置时间、点数布尔标志和数值余额，以及固定模型族与套餐分类。未知模型统一为 `unrecognized-model`，未知套餐和无效余额为空。UUID 与请求标识仅以不可逆 SHA-256 摘要在本次扫描中去重。Antigravity / Gemini 仅统计目录项数量和修改时间。

**Local usage** refreshes at startup, on entry to Usage & Plans and every 60 seconds while that page is open. Manual refresh, plan or budget currency changes, imports and restores also trigger scans. For Codex and Claude JSONL modified in the last 30 days, the scanner extracts timestamps, token counts, quota windows and resets, credit flags and numeric balances, plus fixed model and plan categories. Unknown models become `unrecognized-model`. Unknown plans and invalid balances become null. Only one-way SHA-256 digests of UUIDs and request IDs are used for deduplication during a scan. Antigravity / Gemini contribute only entry counts and modification times.

原始字节会暂存于复用缓冲区。解析器跳过正文与提示词，不将任意字段名或原始文本转成字符串。每行处理结束清零已用行缓冲，文件读取结束时再清零整块和整行缓冲，两处均通过 `finally` 调用 `CryptographicOperations.ZeroMemory`。这只覆盖扫描器管理的缓冲区。

Raw bytes temporarily occupy reusable buffers. The parser skips message bodies and prompts without materializing arbitrary names or values as strings. Two `finally` blocks call `CryptographicOperations.ZeroMemory` on the used line after each record and on both full buffers when file processing ends. This covers scanner-owned buffers only.

**配置备份 / Backups**　导入、导出、快照恢复与清理拒绝目标或任何祖先的重解析点。读写与清理使用已核验最终路径的同一句柄。Imports, exports, restores and snapshot cleanup reject reparse points at the target or any ancestor. Reads, writes and cleanup use the same handle whose final path was verified.

## 验证发行包 / Verify a release

从[同一发行页](https://github.com/zhr035/yueling-relay/releases/latest)下载 ZIP 与 `SHA256SUMS.txt`。在两份文件所在目录用 Windows PowerShell 和已配置的 [GitHub CLI](https://cli.github.com/manual/gh_attestation_verify) 执行以下步骤。示例适用于 v2.1.0。

Download both assets from the same release. In their directory, verify the exact filename and SHA-256, then check GitHub SLSA build provenance for both assets.

```powershell
$file = 'YueLingRelay-v2.1.0-win-x64-portable.zip'
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file -ErrorAction Stop).Hash.ToLowerInvariant()
$lines = @(Get-Content -LiteralPath .\SHA256SUMS.txt -Encoding ASCII -ErrorAction Stop)
if ($lines.Count -ne 1 -or $lines[0] -cne "$hash  $file") { throw 'SHA256 mismatch' }
gh attestation verify YueLingRelay-v2.1.0-win-x64-portable.zip --owner zhr035
if ($LASTEXITCODE -ne 0) { throw 'Owner verification failed' }
foreach ($asset in @($file, 'SHA256SUMS.txt')) {
    gh attestation verify $asset --repo zhr035/yueling-relay --source-ref refs/tags/v2.1.0 --signer-workflow zhr035/yueling-relay/.github/workflows/release.yml
    if ($LASTEXITCODE -ne 0) { throw "Provenance verification failed for $asset" }
}
```

若已独立确认发布提交，可在循环内的验证命令末尾追加 `--source-digest <commit-sha>`，将占位符替换为该提交的完整 SHA。此处使用源码提交值，不使用 ZIP 摘要。

Optionally append `--source-digest <commit-sha>` to the verification command inside the loop. Replace the placeholder with the independently verified full source commit SHA for the release.

摘要匹配只能说明与清单一致。进一步核对仓库、标签和签发工作流。缺少证明或任一检查失败时，请停止解压和运行，重新核对版本与来源。

A matching digest establishes consistency with the manifest. Verify the repository, tag and signing workflow as well. If evidence is missing or verification fails, stop before extraction or execution and check the source. Provenance does not guarantee defect-free software.
