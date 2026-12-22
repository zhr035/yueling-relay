# 月玲灵枢 · YueLing Relay

**v2.0.0 · Windows x64 · MIT**　[使用指南 / User guide](docs/USER-GUIDE.md) · [架构 / Architecture](docs/adr/ADR-001-architecture-baseline.md) · [English](#english)

<img src="web/public/yueling-mascot.png" width="148" align="right" alt="月玲 · YueLing">

为 Codex、Claude、Antigravity、Gemini CLI、Cursor 和自定义 Windows 应用选择网络出口。让新进程连接本地代理桥，随后按域名或端口切换上游。已经建立的隧道可以自然结束，也可以由你主动断开。

**月玲守护语**　“我会先告诉你连接走了哪里。只有你选中旧变量并再次确认，我才会备份并清理它们。”

## 从第一次连接开始

1. 在仓库的 Releases 中取得 `YueLingRelay-v2.0.0-win-x64-portable.zip` 和 `SHA256SUMS.txt`。[校验](docs/USER-GUIDE.md#install) 后完整解压。需要 WebView2 Runtime，自包含包内含 .NET。
2. 启动 `YueLingRelay.Desktop.exe`。在「代理节点」添加 HTTP、HTTPS 或 SOCKS5 上游，保存并测活。若不需要代理，可直接选择内置直连。
3. 在「分流规则」选择代理并载入 OpenAI / Codex 模板。**模板会替换现有规则，其他目标默认直连**。需要全量代理时请按指南调整兜底。
4. 在「概览」用「桥接代理」启动应用。在「连接监控」确认实际出口、规则和代次。仅显示监听状态时，尚未证明目标应用使用了桥。

## v2.0.0 工作台

- **结界守卫**默认关闭。启用后，桥接代理启动前核验出口 IP 和地区，后台巡检活动节点和分流目标。漂移、地区违规、裸连、认证失败或连续两次探测失败触发熔断。YL3020 表示受管连接被阻断，YL3021 表示启动核验未通过。托盘可以紧急熔断，恢复需要重新实测。
- **多 AI 分流**可分别为 Codex、Claude、Antigravity 和 Cursor 指定节点或故障组。防裸连会拦截直连规则和直连回退。
- **用量与订阅**离线汇总 Codex、Claude Code 指标，展示本地配额快照、重置倒计时、模型分布和 Antigravity / Gemini 活跃度。手动记录套餐、预算和续订日，查看剩余天数及临期提醒。

**保护范围仅限经过本桥的连接。** 巡检访问第三方 HTTPS 服务，防裸连会额外发起直连对照请求。轮询存在时间间隔，无法阻止应用绕过代理或在两次检查之间改变出口。详见[结界与用量说明](docs/USER-GUIDE.md#cage)。

## 设计取舍

| 你要解决的问题 | 月玲灵枢的处理方式 |
| --- | --- |
| 只为一个应用设置代理 | 仅构造子进程环境。运行、切换、探测不写用户或机器环境。 |
| 代理失效时保护出口 | 有序故障组、三次失败冷却、认证失败隔离。全部失败默认返回错误。 |
| 分清网络问题与服务拒绝 | 网络医生对四个端点分别跑九层检查。区分 401、403、429 和 5xx。 |
| 提交排障信息 | 导出本地脱敏 JSON，复制 Markdown 摘要。日志每份最多 2 MiB，含当前文件共五份。 |
| 处理遗留配置 | 只读预览旧配置，确认后导入。独立修复操作只支持四个用户代理变量，写前保存 DPAPI 加密原值，逐键比较，遇冲突跳过。 |

本项目以 [Codex Proxy Switcher Win](https://github.com/hloolx/codex-proxy-switcher-win/tree/2c0999c) 的旧配置为兼容参考。这里把启动环境、代理桥路由和历史变量修复分开管理。导入不会改写原文件或迁移内嵌密码。应用数据位于 `%LOCALAPPDATA%\YueLingRelay\`，不会修改 `%USERPROFILE%\.codex`。

## 构建与验证 / Build and verify

Windows PowerShell 5.1 · .NET 10 SDK · Node.js 24 · pnpm 11 · WebView2 Runtime

```powershell
.\eng\build.ps1
.\eng\test.ps1
.\eng\publish.ps1
```

测试脚本包含构建。Release 文件被占用时可运行 `.\eng\test.ps1 -Configuration Debug`。发布脚本单独构建前端和自包含 Release，写入 `artifacts\release\`。CI 在主分支推送和 PR 时测试。形如 `v2.0.0` 的三段数字版本标签触发只读构建和测试。发布任务校验包名与 SHA-256 后仅创建 GitHub Release 草稿，须经人工复核后再公开。

```text
React / TypeScript  ── WebView2 JSON-RPC ──  Desktop (WPF)
                                               ├─ ProxyEngine ─────┐
                                               └─ Platform.Windows ┴─ Core
```

- Core 与 ProxyEngine 目标框架均为 `net10.0`。Windows 注册表、DPAPI、包发现与桌面交互留在 Windows 层。
- 代理桥仅独占监听 `127.0.0.1:0`。CONNECT 双向转发字节，不解密客户端 HTTPS。管理仅通过验证来源的 WebView2 消息。没有管理 HTTP 端口。
- 正常操作不广播环境更改，不修改 WinINET、WinHTTP、hosts 或路由表，不关闭用户进程。修复是需单独确认的例外。详见[恢复边界](docs/USER-GUIDE.md#repair)。

## English

YueLing Relay is a Windows launcher and loopback proxy for Codex, Claude, Antigravity, Gemini CLI, Cursor and custom executables. Cage Guard can verify exits before launch, monitor vendor routes and lock bridge traffic until a successful recheck. Usage & Plans reads local metrics offline and tracks renewal dates. Its compatibility reference is the legacy settings format of Codex Proxy Switcher Win. Preview and import leave the source untouched. Launch isolation, live routing and legacy environment repair have separate controls.

1. Download the portable ZIP and checksum from Releases. Verify the hash and extract the entire folder. The .NET runtime is included. Install WebView2 Runtime separately if necessary.
2. Save and test an HTTP, HTTPS or SOCKS5 profile. Select it in Rules and apply the OpenAI / Codex preset. **This replaces existing rules and sends unmatched traffic directly.**
3. Choose **Proxy bridge** to launch. Inspect the actual profile, rule and generation in Connections. Existing tunnels keep their route until closed.
4. Run Diagnostics to distinguish network failures from authentication, access restrictions, rate limits and server errors. Review the redacted report before sharing.

The ordered failover group blocks direct fallback by default. Launch and diagnostics never write global proxy variables. Only a confirmed repair can remove selected user values, after recording an encrypted recovery snapshot. Rollback skips conflicting changes. No TLS interception, root certificates or HTTP control port. The app does not terminate other applications.

Use the PowerShell commands above from the repository root. Tests include a build, local mock proxies and an isolated environment backend. For a locked Release folder use `.\eng\test.ps1 -Configuration Debug`. Publishing uses a separate build tree. See the [English walkthrough](docs/USER-GUIDE.md#walkthrough).

## 许可与致谢 / License and credits

[MIT](LICENSE) © YueLing Relay Contributors. 感谢 hloolx、.NET、WebView2、React、Tailwind CSS 和 Lucide 的贡献者。See [third-party notices](THIRD-PARTY-NOTICES.md) and [licenses](licenses/). YueLing Relay is an independent project.
