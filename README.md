<div align="center">
  <img src="web/public/yueling-mascot.png" width="132" alt="月玲 · YueLing">
  <h1>月玲灵枢 · YueLing Relay</h1>
  <p><strong>给每个 AI 客户端选一条出口，随时查看它走的路。</strong><br>Per-app routing, exit verification and offline usage tracking for Windows.</p>
  <p>
    <a href="https://github.com/zhr035/yueling-relay/releases/latest"><img alt="下载最新便携版 · Latest Release" src="https://img.shields.io/badge/Download-Latest%20Release-4EE2C4?style=for-the-badge&amp;logo=github&amp;labelColor=131024"></a>
    <a href="https://github.com/zhr035/yueling-relay/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/zhr035/yueling-relay/actions/workflows/ci.yml/badge.svg"></a>
    <a href="LICENSE"><img alt="MIT License" src="https://img.shields.io/badge/license-MIT-B896FF"></a>
    <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-6751A4">
    <a href="SECURITY.md"><img alt="Security Policy" src="https://img.shields.io/badge/Security-Policy-D9C7FF"></a>
  </p>
  <p><a href="docs/USER-GUIDE.md">使用指南</a> · <a href="CHANGELOG.md">变更日志</a> · <a href="SECURITY.md">安全策略</a> · <a href="docs/adr/ADR-001-architecture-baseline.md">架构基线</a> · <a href="#english">English</a></p>
</div>

让 Codex 走一个代理，Claude 走另一个，给 Gemini CLI、Antigravity 和 Cursor 各留一条独立通道。某个出口出了问题，你可以只断开那条通道，让其他客户端继续工作。日常启动与切换只调整子进程环境。

## [下载 Windows x64 便携版 ↗](https://github.com/zhr035/yueling-relay/releases/latest)

适用于 Windows 10 版本 2004（19041）及以上。已包含 .NET 运行时，另需 Microsoft Edge WebView2 Runtime。下载同一发行页的 ZIP 和 `SHA256SUMS.txt`，在下载目录打开 PowerShell。以下以 **v2.1.0** 为例，其他版本请同步替换文件名与标签。

```powershell
$file = 'YueLingRelay-v2.1.0-win-x64-portable.zip'
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file -ErrorAction Stop).Hash.ToLowerInvariant()
if ((Get-Content .\SHA256SUMS.txt -Raw -ErrorAction Stop).TrimEnd() -cne "$hash  $file") { throw 'SHA256 mismatch' }
gh attestation verify $file --repo zhr035/yueling-relay --source-ref refs/tags/v2.1.0
```

**校验失败时停止运行。** [完整校验步骤](SECURITY.md)还会核对清单的来源证明和签发工作流。确认通过后完整解压，运行 `YueLingRelay.Desktop.exe`。

1. **选客户端**　在四步向导中勾选需要隔离的客户端，扫描本机代理或在「代理节点」添加 HTTP、HTTPS、SOCKS5 节点并测活。
2. **选出口**　在「应用与通道」选择专属节点并保存。若要按域名或端口分流，检查「沿用全局分流规则」与兜底动作。载入模板会替换现有规则，未匹配目标默认直连。
3. **确认流量**　按需开启结界，用「桥接代理」启动。发起一次新请求，在「连接监控」核对通道、命中规则与实际出口。仅看到端口监听还不足以确认流量经过代理。

## 30 秒演示 · Walkthrough

从概览进入独立通道，单独熔断并复检 Codex，再定位 Claude 的代理认证故障，查看预算、备份和月白主题向导。所有画面来自 v2.1.0 前端预览，使用内置模拟数据。

![月玲灵枢从独立通道到诊断、订阅、备份与引导的无头预览演示](docs/media/demo-walkthrough.gif)

## 真实界面画廊 · Screenshots

点击查看原图。长页面保留全部卡片和巡检记录。 / Open each preview for the full page. All data is simulated.

| 路由与保护 / Routing & protection | 设置、用量与排障 / Setup, usage & diagnostics |
| :---: | :---: |
| [![月夜概览](docs/media/overview-dark.png)](docs/media/overview-dark.png) | [![月白引导](docs/media/onboarding-light.png)](docs/media/onboarding-light.png) |
| **概览** · 一眼看清四态覆盖和本地监听地址 | **四步向导** · 从语言与主题开始配置 |
| [![各客户端独立回环端口](docs/media/channels-isolation.png)](docs/media/channels-isolation.png) | [![订阅台账与模型用量](docs/media/usage-subscriptions.png)](docs/media/usage-subscriptions.png) |
| **应用与通道** · 五个端口，各自选路 | **用量与订阅** · 核对数据来源与下期涨价 |
| [![结界四态与巡检时间线](docs/media/cage-guard.png)](docs/media/cage-guard.png) | [![五厂商体检与第六层认证故障](docs/media/network-doctor.png)](docs/media/network-doctor.png) |
| **结界守卫** · 单通道熔断、唤醒与切网记录 | **网络医生** · 展开 Claude 卡片，定位 L6 认证失败 |

## v2.1.0 工作台

- [**独立通道**](docs/USER-GUIDE.md#channels)　按安装入口分配回环端口，支持专属节点、跟随全局、分流与有序故障转移。平滑切换通常只改变新建连接，也可手动断开旧代次隧道。
- [**结界守卫**](docs/USER-GUIDE.md#cage)　区分已验证、未验证、已熔断和不受保护。支持启动前核验、IP 基线、地区限制与防裸连。每次唤醒或切网通知立即撤销新连接授权，复检通过前返回 YL3020。已有隧道在复检触发熔断或手动锁定时关闭。
- [**九层网络医生**](docs/USER-GUIDE.md#doctor)　按节点或通道对 Codex、Claude、Gemini、Antigravity、Cursor 逐家检查。从本机网络查到目标 HTTP，区分代理认证失败、证书错误、访问被拒和限流。
- [**用量与订阅 2.0**](docs/USER-GUIDE.md#usage)　启动初始化、进入用量页和手动刷新时扫描本地用量。停留在用量页期间每 60 秒扫描一次。修改订阅或预算币种、导入或恢复配置后也会重新扫描。模型与套餐只保留固定分类，去重仅用 SHA-256 哈希。区分未知与零。查看模型单价版本、学生优惠、续费调价、多币种月度预测和未来 30 天自动扣款。
- [**设置与迁移**](docs/USER-GUIDE.md#backup)　可重开向导、导出无凭据配置、恢复导入前快照或手动直连 GitHub 检查更新。备份操作拒绝目标和祖先路径中的重解析点，核验打开的句柄后才读写。

> **保护边界**　仅覆盖由月玲灵枢启动、核验通过且实际经过受管桥的流量。Electron / MSIX 复用旧窗口时，请先保存工作，正常退出旧实例，再从工作台启动。外部启动和绕过代理的请求不受保护。巡检有时间间隔，已发出的数据无法撤回。

## 设计取舍

| 设计 | 对使用者的影响 |
| --- | --- |
| 仅独占绑定 `127.0.0.1:0`，由系统分配端口 | 无需开放局域网端口。地址变化后须重新启动客户端。 |
| CONNECT 只转发字节，管理走来源验证的 WebView2 JSON-RPC | 不解密客户端 HTTPS，不安装根证书，没有 HTTP 管理端口。 |
| 守卫核验出口，路由改变后重新授权 | 受守卫约束时平滑切换也可能关闭旧隧道。第三方探测服务会看到出口 IP，防裸连另做直连对照。 |
| 代理凭据用当前用户 DPAPI 加密，备份排除凭据 | 导入后要重新输入代理凭据。备份仍可能含路径和节点信息，请私密保存。 |
| 用量与订阅在本机计算，不打开 AI 凭据文件 | 费用和汇率为参考估算。台账操作不会更改厂商订阅或发起付款。 |

## 升级、回滚与安全报告

先导出无凭据备份，把核验后的便携包解压到新目录，彻底退出旧版再启动新版。**版本目录分开，用户数据共享。** 导入有误时从「设置」恢复操作前的自动快照。退回旧版时配套使用该版配置，详见[升级与回滚](CHANGELOG.md#upgrade)。

正常操作不写 `HKCU\Environment`。仅[独立的历史环境修复](docs/adr/ADR-002-explicit-environment-repair-boundary.md)允许逐项勾选、二次确认并加密备份后清理指定用户代理键。升级和退版均无需修复环境。

发现安全问题请[私密报告](https://github.com/zhr035/yueling-relay/security/advisories/new)，不要在公开 Issue 披露未修复漏洞。参见[安全策略](SECURITY.md)。

## 构建与验证 · Build & test

准备 .NET 10 SDK、Node.js 24、pnpm 11 和 WebView2 Runtime。在仓库根目录使用 Windows PowerShell 5.1。

```powershell
.\eng\build.ps1
.\eng\test.ps1 -Configuration Debug
.\eng\publish.ps1
```

`test.ps1` 已包含完整构建，可单独执行。前端使用锁文件、TypeScript、Vite 和预览测试，.NET 将警告视为错误。测试使用本地模拟服务与隔离存储。`publish.ps1` 在 `artifacts\release\` 生成自包含 ZIP 和摘要。GitHub 标签发布流程另行生成 SLSA 构建来源证明，并创建待审核草稿。

## English

YueLing Relay is a Windows x64 launcher and loopback proxy for Codex, Claude, Gemini CLI, Antigravity, Cursor and custom executables. Assign a listener and upstream to each client, or share domain and port rules. You can switch a single channel or lock it while other clients continue working.

1. [Download the latest portable release](https://github.com/zhr035/yueling-relay/releases/latest) and its checksum. [Verify the files and build provenance](SECURITY.md) before extraction. Windows 10 build 19041 or newer and WebView2 Runtime are required. The package includes .NET.
2. Start `YueLingRelay.Desktop.exe`. Use the four-step wizard to discover clients and test an HTTP, HTTPS or SOCKS5 profile. Save isolation and routing in **App channels**. Presets replace rules and default unmatched traffic to Direct.
3. Launch with **Proxy bridge** and check a fresh request in Connections. **Cage Guard** distinguishes Verified, Unverified, Tripped and Unprotected. Every resume or network notification immediately revokes new-connection approval. New requests receive YL3020 until verified. Existing tunnels close if the recheck trips the breaker or you lock the bridge. Recheck a tripped channel before unlocking.
4. Compare five vendors in **Network doctor** and expand an endpoint to find the first failing layer. **Usage & Plans** separates unavailable data from zero, tracks local event deltas and forecasts renewals across currencies. Local usage scans run at startup, when you open Usage & Plans, every 60 seconds while the page is open and when you refresh manually. Scans also run after you change a subscription or the budget currency, import settings or restore a backup. Scans retain fixed model and plan categories and use SHA-256 digests for deduplication. Prices and exchange rates are estimates.

Coverage is limited to verified, Relay-launched traffic through the managed bridge. Save your work and exit reused instances normally before relaunching. Bypasses and changes between polls can escape detection. IP checks contact external services, with a direct comparison for leak detection. Relay does not intercept TLS or modify system proxy settings. Only separately confirmed historical repair can change selected user proxy variables.

Before upgrading, export settings without credentials. Backup operations reject reparse points at the target or any ancestor and verify open handles before reading or writing. Extract into a separate directory and exit the previous tray process. Restore a matching snapshot for rollback and re-enter proxy credentials. See the [English walkthrough](docs/USER-GUIDE.md#walkthrough), [changelog](CHANGELOG.md) and [private reporting policy](SECURITY.md).

For development, use the PowerShell commands above with .NET 10 SDK, Node.js 24 and pnpm 11. The test script builds both layers and runs preview and .NET tests. Tagged builds attest the ZIP and checksum before creating a draft release.

## 许可与致谢 · License & credits

[MIT](LICENSE) © YueLing Relay Contributors. 感谢 hloolx、.NET、WebView2、React、Tailwind CSS 和 Lucide 的贡献者。YueLing Relay is an independent project. See [third-party notices](THIRD-PARTY-NOTICES.md) and [bundled licenses](licenses/).
