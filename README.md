<p align="center"><img src="web/public/yueling-mascot.png" width="136" alt="月玲"></p>
<h1 align="center">月玲灵枢 · YueLing Relay</h1>

<p align="center"><strong>在 Windows 上给不同 AI 工具选择代理，查看出口、通道流量和本机额度快照。</strong><br>
月玲灵枢只给从这里启动的工具传入代理设置。你需要自备节点，日常使用不改系统代理。</p>

<p align="center">
  <a href="https://github.com/zhr035/yueling-relay/releases/tag/v2.2.1"><img height="38" alt="下载 v2.2.1 预发布版 Windows 安装包 (.exe)" src="https://img.shields.io/badge/v2.2.1_预发布_·_Setup.exe_安装包-6940B5?style=for-the-badge"></a>
  <a href="https://github.com/zhr035/yueling-relay/releases/tag/v2.2.1"><img height="38" alt="下载 v2.2.1 预发布版绿色便携包 (.zip)" src="https://img.shields.io/badge/v2.2.1_预发布_·_portable.zip_便携版-413961?style=for-the-badge"></a>
</p>

<p align="center">
  <a href="https://github.com/zhr035/yueling-relay/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/zhr035/yueling-relay/actions/workflows/ci.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-B896FF"></a>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-65559C">
  <a href="SECURITY.md"><img alt="Security" src="https://img.shields.io/badge/Security-Policy-21796B"></a>
</p>
<p align="center"><a href="#start">三步上手</a> · <a href="#features">实机验收与限制</a> · <a href="#faq">常见问题</a> · <a href="docs/USER-GUIDE.md">完整指南</a> · <a href="CHANGELOG.md">变更日志</a> · <a href="#english">English</a></p>

**[下载 v2.2.1 Pre-release（含 Setup.exe 与 portable.zip）](https://github.com/zhr035/yueling-relay/releases/tag/v2.2.1)　｜　[稳定版 Latest (v2.1.0)](https://github.com/zhr035/yueling-relay/releases/latest)　｜　[全部发行版](https://github.com/zhr035/yueling-relay/releases)**

`Setup.exe` 安装包、应用内更新、IP 纯净度检测、Google/Cursor 规则补齐、桌面动态 `--proxy-server` 及按厂商排除功能位于 **`v2.2.1`（Pre-release）**。在对应发行页 **Assets** 按文件名末尾选择安装包或便携包。适用 Windows 10 2004 及以上或 Windows 11 x64，需要 WebView2 Runtime。

> **以下六张截图和演示 GIF 均为 v2.2.0 界面前端模拟数据预览，非实机联网截图。** IP、检测结果、额度、通道状态和示例更新版本都来自内置演示，不能作为客户端兼容或发行证明。`v2.2.1` 在此基础上新增了缺失精确域名无损补齐（含冲突与 2048 上限保护）、独立通道规则继承修复、Antigravity Desktop 动态 `--proxy-server`、退出依赖提示及全入口按厂商排除。

![模拟预览 · 首页一键启动、通道证据和剩余额度](docs/media/home-quickstart.png)

<a id="start"></a>
## 三步上手

| ① 安装与配置 | ② 选择出口 | ③ 启动并核对 |
| --- | --- | --- |
| 运行已核验的 **Setup.exe**，或完整解压 ZIP 后打开 **YueLingRelay.Desktop.exe**。按向导选择工具。 | 先打开自己的代理软件。在「代理与 IP 检测」添加节点，或扫描本机 Clash / v2rayN 后核对端口和协议。 | 回「首页 · 一键启动」，选「走代理启动（推荐）」。发起新请求，到「进阶工具 → 连接监控」查看新隧道。 |

![模拟预览 · 从首页到出口检测、额度、结界、更新与月白向导](docs/media/demo-walkthrough.gif)

<a id="features"></a>
## 实机验收与限制

**v2.2.1 仍处于 Pre-release，尚未通过全部桌面客户端的完整实机验收。** 以下按 2026-12-23 Windows 实机首轮测试及修复后 Codex 复验边界如实记录当前状态（未实测项标为「未测试」，TCP 采样不覆盖极短连接、IPv6、UDP 及上游最终节点选择）：

| 客户端 | 2026-12-23 实测与修复复验观察 | 仍待实机验收范围 |
| --- | --- | --- |
| Codex CLI (0.179.0) | 原规则及修复后网络自检均经月玲建立 2 条到 `chatgpt.com` 的双向隧道，HTTP 与 WebSocket 101 通过，采样 0 次旁路、0 次 `YL3001` | 真实对话/生成与 Codex Desktop（MSIX）**未测试** |
| Antigravity CLI (1.6.2) | 修复后继承新预设录得 6 条双向隧道（含 `daily-cloudcode-pa`、`oauth2`、`www.googleapis.com`），模型列表返回，首轮 4 次 `YL3001` 归零，采样 0 次旁路 | 完整模型对话生成**未测试** |
| Gemini CLI (0.72.0) | 离线组件通过回环认证；修复后新预设录得 4 条双向隧道（`oauth2` 与 `cloudcode-pa`），退出码 0，采样 0 次旁路 | 真实登录交互与模型生成**未测试** |
| Cursor IDE (3.33.23) | 修复后隔离启动录得 21 条双向隧道（含 `marketplace.cursorapi.com` 2 条 + 匿名 HEAD `200`），首轮 3–6 次 `YL3001` 归零，采样 0 次旁路 | 安装扩展与对话**未测试** |
| Antigravity Desktop (2.43.0) | 修复后复验（仅限内置独立版入口、空白隔离配置）：独立通道关闭全局规则继承时，新版 `LaunchOrchestrator` 自动动态注入 `--proxy-server=http://127.0.0.1:<当前端口>`，23 秒观察窗录得 4 条双向隧道、采样 0 次直连本机上游；开启全局规则继承时，内置预设仅覆盖核心账号与 Cloud Code 域名（不含桌面字体/启动/更新主机），相关请求按结界策略返回 `YL3016` | 桌面登录后的模型请求、已有窗口接管、正式宿主窗口交互**未测试** |
| Codex Desktop / Claude Desktop / Claude Code | 本轮未运行（Claude / Anthropic 按测试范围排除） | **未测试** |

- **客户端可能直连。** Electron / Chromium 应用可能忽略代理环境变量或复用已有单实例进程。绕过月玲直连系统代理或本机上游（如 `127.0.0.1:7897`）意味着不受月玲通道控制，但不等同于已证实公网 IP 泄漏。目前仅对已验证支持的 `Antigravity Desktop` 在桥接启动时附加动态 `--proxy-server` 参数。结界仅能控制实际过桥的流量，两次巡检间出口仍可能变化。
- **同机回环边界。** 仅上述已测 Gemini CLI 运行时的独立通道可自选短寿命随机认证。共享桥、桌面客户端与普通 CLI 监听无本地认证，能连接该端口的同机进程也可能使用它。
- **协议范围。** CONNECT 只转发字节，不解密 HTTPS。明文 HTTP 仅转发使用绝对 URI 的标准 HTTP/1.x 请求（当前解析器仅接受 HTTP/1.1），有正文时须提供固定长度。不覆盖 HTTP/2 或任意协议升级。请求开始写出后绝不自动重放，以免重复产生副作用。
- **出口与目标可能不同。** 上游分流或 CDN 可能让查询服务和目标厂商看到不同 IP。单凭差异无法判定 DNS 泄露。第三方风险估计有误差，不能代表厂商风控裁决。
- **本工具尊重各服务商的服务条款及地区、账户政策。** 不提供规避限制的功能，也不承诺账号安全或解锁。请按服务商规则使用。

## 看懂检测和状态

### 出口查询与 AI 网络可达性

选中出口，点「检测 IP 与 AI 网络可达性」。先核对来源、时间、ASN、运营商和网络类型，再看 Cloudflare 对照。下图中 Codex 返回 401，说明鉴权入口可达，Gemini 的 429 表示限流。匿名探测只看连接、TLS 和 HTTP 状态，不读登录凭据，不消耗模型额度。

![模拟预览 · IP 来源、风险估计和五家服务网络结果](docs/media/ip-purity-ai.png)

### 额度与订阅

**满格代表满额。** 例如 5 小时窗口剩余 63%，已用 37%。先看快照采集时间和重置倒计时。订阅周期剩余 6 天、周期共 30 天时只填 20%。月预算按本机该工具近 30 天用量估算，无法可靠计算时显示未知。

![模拟预览 · 剩余额度、月支出预测、周期和预算](docs/media/quota-remaining.png)

### 结界守卫

新配置默认关闭守卫，启用后默认每 120 秒巡检。未验证时先看原因。共享桥无法归属应用，独立通道可能仍在等待流量。出口信息源暂不可用时暂停新连接，既有隧道的安全性无法保证。已熔断时先排查，再复检解锁。

![模拟预览 · 结界状态图例、各通道原因和巡检策略](docs/media/cage-guard.png)

<a id="faq"></a>
## 常见问题

**怎么安装或覆盖升级？**

安装版按当前用户安装。手动升级先导出无凭据备份，从托盘彻底退出旧版，再运行核验过的安装包原地覆盖。同一 Windows 用户的配置和 DPAPI 加密凭据保留在 `%LOCALAPPDATA%\YueLingRelay\`。导入备份后需重填凭据。便携包请完整解压到新目录。**切勿同时运行安装版和便携版。**

**更新通过 SLSA 验证，为什么 Windows 还会提示风险？**

「进阶工具 → 设置与更新」可选代理桥优先、GitHub 直连或镜像。镜像只传软件包。应用从 GitHub 取得清单和证明，离线验证 SLSA 构建来源，并核对包的 SHA-256。缺失或篡改会以 `YL4104` 阻止更新。Windows Authenticode 用来验证程序发布者，SLSA 不能替代它。当前安装包未签名，SmartScreen 仍可能警告。核验失败请停止安装。确认来源并保存工作后，再点「立即安装并重启升级」。

![模拟预览 · 三种更新线路、SHA-256、SLSA 与安装选项](docs/media/auto-update.png)

**会改系统代理或用户环境变量吗？**

日常启动、切换、扫描与诊断只在需要时给子进程传入代理环境。只有主动进入「环境守护」，逐项勾选并二次确认后，才会先加密备份，再清理选定的历史用户代理变量。

**用量和隐私怎么处理？**

本机扫描提取工具会话中的用量指标或活动元数据，跳过正文，不上传会话，不查询厂商账单。IP 查询服务会看到对应出口，防裸连对照还会暴露直连 IP。可选 ipapi.is Key 由当前用户 DPAPI 加密保存。

**出现「已观察到通道流量」就能确认是这个进程吗？**

不能。它表示出口核验有效，且本次启动后专属通道在当前路由代次建立了新隧道。进程身份始终未证实，也无法推断所有请求都过桥。发现外部窗口时，先保存工作并正常退出旧实例，再从月玲启动。

**如何重开浅色向导？**

在「进阶工具 → 设置与更新」重开四步向导，第一步选「月白」。

![模拟预览 · 月白紫四步向导的第一步](docs/media/onboarding-light.png)

<details>
<summary>🔐 进阶校验：手动验证安装包 SHA-256 与 GitHub SLSA 构建来源证明</summary>

以下以 v2.2.1 为例。请将标签换成实际发布版本，从同一发行页下载安装包、便携包和 `SHA256SUMS.txt`。在三份文件所在目录打开 PowerShell，先配置好 [GitHub CLI](https://cli.github.com/)。以下脚本同时检查两行摘要和三份文件的来源。任何一步失败都请停止运行或解压，参阅[安全策略](SECURITY.md)。

```powershell
$ErrorActionPreference = 'Stop'
$tag = 'v2.2.1'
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

</details>

<details>
<summary>🧰 进阶工具箱一览（应用独立通道 / 连接监控 / 分流规则 / 五厂商网络医生 / 环境守护）</summary>

| 从「进阶工具」进入 | 什么时候用 |
| --- | --- |
| [应用独立通道](docs/USER-GUIDE.md#channels) | 给 Codex 和 Claude 指定不同的出口 |
| 连接监控 | 看新请求走了哪个节点、命中了哪条规则 |
| [分流规则](docs/USER-GUIDE.md#rules) | 按域名选线路，给主节点配备用节点 |
| [网络医生](docs/USER-GUIDE.md#doctor) | 看五家服务在哪一步连接失败 |
| [环境守护](docs/USER-GUIDE.md#repair) | 只读检查历史设置，必要时单独修复 |
| [设置与更新](docs/USER-GUIDE.md#backup) | 切换主题、备份配置、检查版本 |

</details>

<details>
<summary>💻 开发者指南：本地构建、测试与打包</summary>

准备 .NET 10 SDK、Node.js 24、pnpm 11、WebView2 Runtime 和支持 x64compatible 的 Inno Setup 6。在仓库根目录用 Windows PowerShell 5.1 执行。

```powershell
.\eng\build.ps1
.\eng\test.ps1
.\eng\publish.ps1 -RequireInstaller
```

测试包含完整构建。只打便携版可用 `-SkipInstaller`。输出在 `artifacts\release`。详见[本地构建](docs/USER-GUIDE.md#install)和[架构基线](docs/adr/ADR-001-architecture-baseline.md)。

</details>

<a id="english"></a>
<details>
<summary>🌍 English Overview & Quickstart</summary>

YueLing Relay supplies per-app proxy settings on Windows x64. Bring your own proxy. All screenshots and the GIF show simulated data, including the update and verification results.

1. [Download v2.2.1 Pre-release](https://github.com/zhr035/yueling-relay/releases/tag/v2.2.1) (Setup.exe & portable.zip) or [stable Latest v2.1.0](https://github.com/zhr035/yueling-relay/releases/latest), and [verify](SECURITY.md) digests and SLSA provenance. Use Windows 10 2004+ or 11 with WebView2. Run Setup or extract the entire ZIP and open `YueLingRelay.Desktop.exe`. Exit the old edition before upgrading. Both share settings and DPAPI credentials. Never run them together.
2. Add a profile in **Proxies & IP checks**. Check the source and time. Routing or CDNs can lead to different exit IPs without proving a DNS leak. Anonymous probes check connectivity, TLS and HTTP only. They read no login credentials and consume no model quota. Respect providers’ terms and regional and account policies. No account access or protection is promised.
3. Choose **Home · One-click launch**, start the client and check new tunnels in **Connections**. **Channel traffic observed** requires a verified exit and new isolated traffic on the current route after launch. Process identity stays unconfirmed. Exit old instances first. Electron and Chromium clients may ignore proxy variables; `v2.2.1` passes dynamic `--proxy-server=http://127.0.0.1:<port>` only for verified standalone `Antigravity Desktop` bridge launches, adds conflict-safe Google/Cursor exact-domain rule supplements, warns before exit when managed clients still depend on Relay ports (even at 0 active tunnels), and supports global/per-run vendor exclusions. Cage Guard checks every 120 seconds by default. An unavailable source pauses new connections while existing tunnels may remain open.

[Windows acceptance matrix](#features) — On 2026-12-23 Windows retesting, Codex CLI, Antigravity CLI, Gemini CLI, Cursor IDE (including marketplace), and blank isolated Antigravity Desktop (`UseGlobalRules=false` with dynamic `--proxy-server`) established bidirectional tunnels through Relay with 0 sampled direct-7897 bypasses; full logged-in desktop chats, extension installs, Codex Desktop (MSIX), and Claude Desktop / Claude Code (excluded from testing) remain untested. Only the offline Gemini CLI 0.72.0 proxy component on Node 24.19.0 passed loopback temporary authentication. Other local processes may use unauthenticated desktop and shared listeners. Plain HTTP supports standard absolute-URI HTTP/1.x requests (currently HTTP/1.1) with fixed-length bodies. HTTP/2 and arbitrary upgrades are outside scope. Requests are never replayed after writing begins.

Normal use leaves system proxies and persistent variables unchanged. Explicit repair needs selection, confirmation and an encrypted snapshot. Local usage scans skip message bodies. Bars show remaining quota, cycle time or estimated budget. Check capture time and reset separately. Unknown means insufficient evidence.

Updates require confirmation. Only binaries can use a mirror. Relay verifies GitHub SLSA provenance and SHA-256. Provenance cannot replace Windows Authenticode. SmartScreen may warn about unsigned installers. See the [English walkthrough](docs/USER-GUIDE.md#walkthrough) and [rollback steps](CHANGELOG.md#upgrade).

</details>

## 许可与致谢

[MIT](LICENSE) © YueLing Relay Contributors · [私密报告安全问题](https://github.com/zhr035/yueling-relay/security/advisories/new) · [变更日志](CHANGELOG.md)

感谢 hloolx、.NET、WebView2、React、Tailwind CSS 和 Lucide 的贡献者。月玲灵枢是独立项目。详见[第三方声明](THIRD-PARTY-NOTICES.md)与[依赖许可](licenses/)。
