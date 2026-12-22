<p align="center"><img src="web/public/yueling-mascot.png" width="136" alt="月玲"></p>
<h1 align="center">月玲灵枢 · YueLing Relay</h1>

<p align="center"><strong>给 Codex、Claude、Gemini、Antigravity、Cursor 单独挂代理的 Windows 小工具。</strong><br>
不改系统代理，一键测 IP 纯净度和 Claude 可用性，一眼看清 Codex 剩余额度。开启「结界防封锁」后，发现出口违规会自动拦截受保护的连接。</p>

<p align="center">
  <a href="https://github.com/zhr035/yueling-relay/releases/latest"><img height="38" alt="下载 Windows 安装包 (.exe) · 推荐" src="https://img.shields.io/badge/下载_Windows_安装包_(.exe)_·_推荐-6940B5?style=for-the-badge"></a>
  <a href="https://github.com/zhr035/yueling-relay/releases/latest"><img height="38" alt="下载绿色便携版 (.zip)" src="https://img.shields.io/badge/下载绿色便携版_(.zip)-413961?style=for-the-badge"></a>
</p>

<p align="center">
  <a href="https://github.com/zhr035/yueling-relay/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/zhr035/yueling-relay/actions/workflows/ci.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="MIT" src="https://img.shields.io/badge/license-MIT-B896FF"></a>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-65559C">
  <a href="SECURITY.md"><img alt="Security" src="https://img.shields.io/badge/Security-Policy-21796B"></a>
</p>
<p align="center"><a href="#start">3 分钟图文上手</a> · <a href="#features">核心亮点</a> · <a href="#faq">常见问题</a> · <a href="docs/USER-GUIDE.md">完整指南</a> · <a href="#english">English</a></p>

![月夜首页，选出口、启动 AI、看保护范围和剩余额度](docs/media/home-quickstart.png)

> 截图与动图均来自 v2.2.0 真实界面，使用内置脱敏模拟数据。节点、检测结果、账单和更新版本仅供演示。

<a id="features"></a>
## 为什么用它？

| 你可能遇到的麻烦 | 月玲能帮你做什么 |
| --- | --- |
| 🚫 只想让 AI 走代理，怕影响微信、游戏和浏览器？ | 从这里启动 AI，单独给它选出口。其他已打开的软件保留原来的网络设置。 |
| 🛡️ 怕节点被滥用，Claude 或 OpenAI 触发风控？ | 先看 IP 评分和五家服务的实测结果。开启结界后，切网会暂停放行新连接，发现违反策略的 IP 漂移或地区变化会断开受管连接。任何评分都不能保证账号安全。 |
| 🔋 每次都要猜进度条是已用还是剩余？ | 条越长，剩得越多。比如「剩余 63% · 已用 37% · 约 1 小时 59 分后重置」。还能把不同币种的订阅折算成每月预算。 |
| 🚀 不想反复解压，下载又慢？ | 双击安装后，在软件里点更新。可优先走代理桥、直连 GitHub 或用国内镜像。应用内下载会对照官方 SHA-256，运行安装包前再核一次。 |

<a id="start"></a>
## 3 分钟图文上手

### 第 1 步　双击安装，以后在软件里更新

打开[最新发行页](https://github.com/zhr035/yueling-relay/releases/latest)，在 **Assets** 找文件名以 **`-Setup.exe`** 结尾的安装包。以 v2.2.0 为例，双击 `YueLingRelay-v2.2.0-win-x64-Setup.exe`，按向导安装，无需管理员权限。

适用 Windows 10 2004 及以上或 Windows 11 的 x64 电脑，需要 WebView2 Runtime。想免安装就选 `-portable.zip`，完整解压后打开 `YueLingRelay.Desktop.exe`。

以后打开 **进阶工具 → 设置与更新 → 检查新版本**。发现新版后点「一键下载安装包 (.exe)」。看到「SHA-256 指纹校验通过」后，保存工作再点「立即安装并重启升级」。可选的启动检查只查版本，下载和安装都由你决定。

![三种线路可选，图中使用代理桥优先，预览中的新版已通过校验](docs/media/auto-update.png)

### 第 2 步　选好代理，看看 Claude 能不能连上

先打开你自己的代理软件。月玲帮你选线路，不提供节点。只有直连时，点首页 **一键扫描本机 Clash / v2rayN**，确认端口和协议后导入。也可以到 **代理与 IP 检测 → 新增节点** 手动填写。

选中要测的出口，点 **检测 IP 纯净度与 AI 可用性**。先看住宅家宽还是机房，再看 Cloudflare 看到的出口是否一致，最后找到你要用的 AI。下图中 Claude 可达，Gemini 返回 429，表示请求受限，可以稍后再试。

![Tokyo Edge 纯净度 92 分、出口一致，五家服务分开显示](docs/media/ip-purity-ai.png)

### 第 3 步　回首页启动 AI，看剩余额度和保护状态

选好首页节点，保持 **走代理启动（推荐）**，点 Codex 或其他工具。卡片下方显示它用的节点。发起一次新请求，在「进阶工具 → 连接监控」确认它经过了月玲。

**还够用多久？** 打开「额度与订阅」。下图中 Codex 的 5 小时额度还剩 63%，7 天额度还剩 82%。往下看订阅台账和下月预算，金额来自你的记录。

![剩余额度、增量统计、月度预算与多币种订阅台账](docs/media/quota-remaining.png)

**哪个工具受保护？** 打开「结界防封锁」，按需启用并保存策略。看每个工具那一行。未验证时先核验出口，已熔断时先查巡检记录，解决原因后再复检解锁。

![已验证、未验证、已熔断、不受保护，以及 IP 漂移设置和巡检记录](docs/media/cage-guard.png)

## 30 秒动图一览

![从首页到检测、额度、结界、更新和浅色向导的模拟演示](docs/media/demo-walkthrough.gif)

偏爱浅色？首次打开时，在四步向导的「外观」选 **月白**。不确定的选项可以稍后再配。

![月白紫主题的首次使用向导，内置模拟数据](docs/media/onboarding-light.png)

<a id="faq"></a>
## 常见问题

**1. 会改我的系统代理或电脑环境变量吗？**

日常启动、切换和检测都不会。月玲只给新启动的工具传代理设置。唯一例外是你主动进入「环境守护」修复历史代理变量，逐项勾选并二次确认后才会备份并清理选中的用户变量。正常使用无需修复。

**2. 从便携版换到安装版，配置会丢吗？**

同一 Windows 用户共用 `%LOCALAPPDATA%\YueLingRelay\`。先导出无凭据备份，从托盘彻底退出旧版，再安装。卸载安装版也保留用户数据。如果导入无凭据备份，请重新填写代理密码和可选的检测 Key。

**3. 国内检查或下载更新慢怎么办？走镜像安全吗？**

先试「经月玲代理桥优先」。如果能查到新版但下载慢，可选「国内镜像加速」。镜像只传软件包，版本、指纹和 SLSA 构建来源证明仍取自 GitHub。应用会在下载前核验所选包和清单的证明。SLSA 不能替代 Windows Authenticode 代码签名，未签名程序仍可能触发 SmartScreen。若连检查都失败，先排查 GitHub 连接。指纹不符就停下，换线路重试。首次手动下载可用下方脚本核验。

**4. IP 检测收费吗？需要注册吗？**

默认免费、免注册、免 Key，第三方服务可能限流。想看更细的 VPN、Tor 等标记，可选填自己的 `ipapi.is` 免费 Key，由 Windows 当前用户的 DPAPI 加密保存在本机。检测服务能看到所测出口 IP。匿名探测不消耗 AI Token，也不能验证账号权限。

**5. 结界能保护哪些流量？**

只覆盖从这里启动、通过核验且实际经过本地代理桥的连接。后台旧窗口可能沿用原线路。先保存工作、正常退出旧实例，再从这里启动。绕开代理的流量和巡检间隙的变化无法保证拦截。请遵守服务商的地区和使用规则。

<details>
<summary>🔐 进阶校验：手动验证安装包 SHA-256 与 GitHub SLSA 构建来源证明</summary>

从同一 v2.2.0 发行页下载安装包、便携包和 `SHA256SUMS.txt`。在三份文件所在目录打开 PowerShell，先配置好 [GitHub CLI](https://cli.github.com/)。以下脚本同时检查两行摘要和三份文件的来源。任何一步失败都请停止运行或解压，参阅[安全策略](SECURITY.md)。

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
.\eng\test.ps1 -Configuration Debug
.\eng\publish.ps1 -RequireInstaller
```

测试包含完整构建。只打便携版可用 `-SkipInstaller`。输出在 `artifacts\release`。详见[本地构建](docs/USER-GUIDE.md#install)和[架构基线](docs/adr/ADR-001-architecture-baseline.md)。

</details>

<a id="english"></a>
<details>
<summary>🌍 English Overview & Quickstart</summary>

YueLing Relay starts Codex, Claude, Gemini, Antigravity and Cursor with per-app proxy settings on Windows x64. Bring your own proxy. Normal use leaves system proxies and persistent environment variables unchanged. Optional repair requires explicit selection, confirmation and a recovery snapshot.

1. [Download](https://github.com/zhr035/yueling-relay/releases/latest) the per-user Setup EXE or extract the full portable ZIP. Both require WebView2. [Verify the release](SECURITY.md) before running.
2. Add a proxy under **Proxies & IP checks**. Check the exit and five services. The score estimates risk. Anonymous probes only show network reachability.
3. Start your client with **Use proxy**. Confirm fresh traffic in Connections. Check Codex quota and enable Cage Guard as needed. Only verified traffic from Relay-launched clients using the managed bridge is covered. Exit old instances first. Bypasses and changes between checks can escape detection.

Updates require confirmation. Mirrors serve binaries only. Relay verifies GitHub checksums and SLSA provenance before download. Unsigned installers may still trigger SmartScreen. See the [English walkthrough](docs/USER-GUIDE.md#walkthrough) and [rollback steps](CHANGELOG.md#upgrade).

</details>

## 许可与致谢

[MIT](LICENSE) © YueLing Relay Contributors · [私密报告安全问题](https://github.com/zhr035/yueling-relay/security/advisories/new) · [变更日志](CHANGELOG.md)

感谢 hloolx、.NET、WebView2、React、Tailwind CSS 和 Lucide 的贡献者。月玲灵枢是独立项目。详见[第三方声明](THIRD-PARTY-NOTICES.md)与[依赖许可](licenses/)。
