# 月玲灵枢 v2.2.0 使用指南

[安装](#install) · [第一次启动](#start) · [IP 检测](#purity) · [应用独立通道](#channels) · [结界守卫](#cage) · [额度与订阅](#usage) · [路由与故障转移](#rules) · [九层诊断](#doctor) · [修复与回滚](#repair) · [备份与更新](#backup) · [错误码](#errors) · [English](#walkthrough)

<a id="install"></a>
## 1　下载、校验与编译

适用于 Windows 10 2004（19041）及以上和 Windows 11 x64。两种包都包含 .NET 运行时，仍需 Microsoft Edge WebView2 Runtime。打开[最新发行页](https://github.com/zhr035/yueling-relay/releases/latest)，在 Assets 中按文件名选择。月玲不提供代理节点。

| 选择 | 使用方法 |
| --- | --- |
| **推荐：Windows 安装包（`Setup.exe`）** | 双击 `YueLingRelay-v2.2.0-win-x64-Setup.exe`，按英文向导安装。默认装到 `%LOCALAPPDATA%\Programs\YueLingRelay`，无需管理员权限。开始菜单会出现快捷方式，桌面图标默认勾选。以后可以在应用内更新。 |
| **便携版（`portable.zip`）** | 把 `YueLingRelay-v2.2.0-win-x64-portable.zip` 完整解压到新目录，运行 `YueLingRelay.Desktop.exe`，保留同目录依赖。可以移动程序目录，用户数据和加密凭据仍属于本机当前用户。 |

### 手动核对来源

以下以 v2.2.0 为例，请按实际发布版本替换标签。完整核验需要从[同一个版本](https://github.com/zhr035/yueling-relay/releases/latest)下载以上两个包和 `SHA256SUMS.txt`。在这个目录用 Windows PowerShell 5.1 和已配置的 [GitHub CLI](https://cli.github.com/manual/gh_attestation_verify) 执行。先逐行核对两个摘要，再验证三份文件的 GitHub SLSA 构建来源。失败或缺少证明时请停止安装与解压，详见[安全策略](../SECURITY.md)。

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

### 从源码运行

准备 .NET 10 SDK、Node.js 24、pnpm 11 和 WebView2 Runtime。在仓库根目录执行以下命令。

```powershell
dotnet --version
node --version
pnpm --version
.\eng\test.ps1
.\eng\publish.ps1
```

- `test.ps1` 使用锁文件安装前端依赖，执行 TypeScript 检查和 Vite 构建，以警告视为错误的方式构建解决方案，再运行前端预览测试和 .NET 测试。首次还原依赖需要可用的软件源。网络集成测试仅使用本地 Mock。
- 已打开 Release 时可执行 `.\eng\test.ps1 -Configuration Debug`。无需关闭运行中的应用。`publish.ps1` 独立输出到 `artifacts\publish-build` 与 `artifacts\release`，重新生成当前版本的 staging 目录、便携 ZIP 和校验清单。检测到 Inno Setup 6 时还生成安装包。未找到编译器时会提示并只写 ZIP 一行。显式跳过用 `.\eng\publish.ps1 -SkipInstaller`，正式发布用 `.\eng\publish.ps1 -RequireInstaller`，缺少编译器会立即失败。
- 单独调试前端可在 `web` 目录执行 `pnpm dev`。普通浏览器的 `/` 展示工作台，`/?setup` 展示向导。页面标有预览，所有结果均为模拟值，刷新后重置。只有 Debug 宿主接受 `--dev-url http://127.0.0.1:5173`，仅连接自己控制的开发服务器，它会获得宿主 RPC 能力。

<a id="start"></a>
## 2　第一次启动与确认流量

> 截图均为模拟数据预览，非实机联网截图。全部八款完整客户端的联网过桥启动和流量均未测试。详见 [Windows 实机验收矩阵](../README.md#features)。

### 4+1 导航

左侧常用的四项是「首页 · 一键启动」「代理与 IP 检测」「额度与订阅」「结界守卫」。展开「进阶工具」，依次可见「应用独立通道」「连接监控」「分流规则」「网络医生」「环境守护」「设置与更新」。

首页从上到下选节点、启动 AI、看安全与剩余额度。首次只有直连时可点「一键扫描本机 Clash / v2rayN」。有独立出口的工具以卡片上的节点为准。首页只显示最近一次纯净度摘要，切换出口后按需重新检测。

![预览中的首页三步一键启动](media/home-quickstart.png)

### 初次启动的四步向导

首次进入且只有内置直连节点时会显示向导。选择「稍后再说」可以先浏览工作台，在「进阶工具 → 设置与更新」中可重新打开。下图为生产前端的模拟数据预览。

1. **欢迎来到月玲灵枢**　选择语言、月夜或月白主题、守护语或专业模式。
2. **选择要单独设置的 AI 工具**　核对入口，勾选需要隔离的客户端。点「下一步」即创建跟随全局出口的独立通道，保留已有独立配置。未发现时可重新扫描或稍后手动添加。
3. **选个出口，试试连接**　选择全局出口，或扫描本机代理端口，确认来源和协议后导入并启用。点「测试连接」，还可以选「顺手测一下 IP 纯净度」。有认证要求时在「代理与 IP 检测」补齐凭据。
4. **决定要不要开启保护**　阅读范围说明并按需开启守卫。仅有直连时先配置可信代理，再开启防裸连。进入工作台后，仍需用「走代理启动（推荐）」启动客户端并确认流量。

![月白主题的第一步，语言、外观与文案](media/onboarding-light.png)

### 添加节点

1. 打开「代理与 IP 检测」，先确认上游代理程序已运行。使用「扫描本机代理」查找候选监听端口，或手动新增。端口开放只表示有程序监听，协议提示可能不准确。
2. 填写名称、协议、主机和端口。主机只填域名或 IP，不要附带 URL 路径、账号或密码。本机代理可填 `127.0.0.1`，端口以代理客户端实际配置为准。
3. HTTP 与 HTTPS 代理可选择 Basic。HTTPS 表示到**上游代理**这一段使用 TLS。SOCKS5 支持用户名密码认证和远程或本地 DNS。普通 HTTP Basic 和 SOCKS5 用户名密码无法自行加密这一段传输，请仅在可信网络使用。
4. 在专用凭据框输入并保存。密码不会回填，凭据由 DPAPI 按当前用户加密。变更协议或地址时重新输入或清除旧凭据。不要在名称、备注和规则名中填写敏感信息。
5. 点「测试连接」检查握手。HTTP 使用 `OPTIONS *`，部分代理会拒绝这一方法。若握手失败，可在「网络医生」用目标端点进一步判断。SOCKS5 测活验证协商与认证。
6. 选择「温和切换（不断对话）」。未受守卫约束时，已打开的隧道继续使用旧出口。选择重连会关闭旧代次隧道，由客户端决定何时重试。保存未完成的工作后再执行。

<a id="purity"></a>
### IP 纯净度与五大 AI 网络可达性

在「代理与 IP 检测」选保存的节点或应用通道，点「检测 IP 与 AI 网络可达性」。也可在首页点「测 IP 纯净度」。检测只测所选出口，不会切换当前节点。选直连会暴露本机公网出口。服务能看到相应来源 IP。

1. **看来源。** 默认免费免 Key，先请求 `my.ippure.com`，无可用结果时依次尝试 `ipwho.is` 和 `ipinfo.io`。回退结果可能只有归属地和运营商，空白风险项表示未知。需要 VPN、Tor 等标记时可选填自己的 `ipapi.is` Key，由当前用户 DPAPI 加密保存。配置后先查 `api.ipapi.is`，失败再走默认顺序。第三方可能限流。
2. **读分数。** 纯净分 = `100 - riskScore`。IPPure 采用有效的 `fraudScore`，深度检测按网络类型、滥用和代理标记在本地估算。无风险分时不会凭空给出满分。Tor、滥用、纯净分低于 35 或地区属于 `CN / HK / MO / RU / KP / IR / BY` 时优先判高风险。机房、代理或低于 60 分也会影响等级。这个集合用于风险提示，与可编辑的结界策略分开。评分不能保证账号不会受限。
3. **对照出口。** 比较情报服务与 `claude.ai/cdn-cgi/trace` 看到的 IP，两边都有值才判断是否一致。上游分流、CDN 和出口轮换都可能造成差异。查询服务看到的 IP 未必是目标服务看到的 IP，单凭不一致无法判定 DNS 泄露。Cloudflare 的地区与机房代号描述本次请求。Codex 另看 `chatgpt.com` 的 trace。
4. **看具体工具。** Claude、Codex、Gemini、Antigravity、Cursor 分别匿名探测，不读取 AI 登录凭据，不请求模型，不消耗 Token。Claude 或 Codex 的边缘地区命中上述集合时优先提示受限。200 或 401 可表示入口可达，403 提示地区受限或阻止，429 表示限流。无响应或 5xx 提示不可达。即便显示网络可达，也未验证账号权限、套餐和模型。需要定位失败位置时打开「网络医生」。

本工具尊重各服务商的服务条款及地区、账户政策。出口风险估计仅供参考，不代表厂商风控裁决。检测时间和来源见结果上方。匿名检测只看网络连接、TLS 与 HTTP 状态，不承诺账号解锁。

![模拟出口与五家 AI 检测结果](media/ip-purity-ai.png)

### 选择启动方式

下表描述共享桥。独立通道按已生效的通道配置选路，启用守卫的通道请使用「走代理启动（推荐）」。

| 工作台选项 | 子进程获得什么 | 对共享桥的影响 |
| --- | --- | --- |
| 跟随系统默认 | 继承当前进程环境，包括已有代理设置 | 无 |
| 纯净启动 | 移除 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY、NO_PROXY | 无 |
| 直连启动 | 三个代理变量指向本地桥，排除 localhost、127.0.0.1、::1 | 新连接统一直连，暂时绕过分流 |
| 走代理启动（推荐） | 相同的本地桥环境 | 使用已保存的节点与规则，未命中走当前节点 |

「直连启动」影响这座桥接收的所有新连接。需要分流时选「走代理启动（推荐）」，即使当前节点显示 Direct。停桥会断开现有连接，重启桥可能换端口，原进程持有的旧地址不会自动更新。

「应用独立通道」可刷新当前用户注册的 MSIX、CLI 和自定义 EXE。MSIX 以包清单中可见的主入口和执行别名为准。缺少可用别名时检查应用执行别名设置。CLI 可指定已存在的本地工作目录。普通 CLI 启动使用独立 PowerShell 终端，支持 EXE、CMD 和 PS1，脚本仍受系统执行策略限制。请先检查发现的路径是否可信。自定义 EXE 用文件选择器添加，移除只删除列表记录。

从首页或应用独立通道启动后，让目标应用产生一次新请求。到「连接监控」看活跃隧道和最近 100 条记录，核对目标、命中规则、故障组、实际出口、代次和流量。「待命就绪」表示本地端口已打开。「正在转发」表示观察到连接，无法据此识别具体进程。客户端不使用环境变量、命中 NO_PROXY、复用单实例或保持原隧道时，新请求可能不会出现。请自行保存工作、正常退出旧实例并重新启动。

<a id="channels"></a>
### 应用级独立回环通道

**本地临时认证**　共享桥、桌面端与普通 CLI 启动默认未认证。同机能访问回环端口的进程均可能使用它。对于可信的 npm 版 Gemini CLI 0.72.0，选择 gemini.cmd 并保存独立通道，使用桥接模式，点击「带临时认证启动」。月玲直接以 Program Files 下的 Node 24.19.0 运行 bundle/gemini.js。仅[代理组件通过了本机实测](P2-6.md)，其他网络库、扩展和完整应用行为未验证。

每次生成新的随机短寿命口令，认证启动会让上一份口令失效。子进程退出、启动失败或桥停止时也会撤销，已建立隧道不会因此自动关闭。监听仍要求认证时，没有有效口令的新请求返回 407。切换认证模式请先关闭相关会话并重启月玲。进程身份始终未证实。临时随机凭据仅写入本次受管子进程的代理环境变量，不写入全局系统环境、配置、日志或备份。同 Windows 账户下的其他代码仍可能读取进程环境，子进程也可能继续传递这些变量。请只启动可信软件。

需要让 Codex 换出口、Claude 保持原连接时，先打开「应用独立通道」。每张卡对应一个安装入口。同厂商的桌面端和 CLI 可以分别配置。

1. 勾选「独立专用通道（互不干扰）」，选择「专属出口」，并明确决定是否「沿用全局分流规则」。即使选择「跟随首页节点」，也按此复选框决定是否继承全局分流规则，卡片会直接标出当前是否启用全局规则及生效条数。开启结界防裸连且启用含默认直连的全局规则时，未匹配域名会按策略返回 `YL3016`。
2. 勾选「启用结界守卫」前先确认全局策略已开启。点「保存通道」。共享桥统一使用全局节点与守卫，无法在同一个监听端口分别指定出口。隔离通道监听时独占 `127.0.0.1` 上系统分配的端口，端口可能随重启改变。
3. 对于经验证支持 `--proxy-server` 的桌面程序（当前仅限 `Antigravity Desktop`），经月玲桥接启动时会自动附加当前通道动态端口 `--proxy-server=http://127.0.0.1:<当前端口>`，避免不兼容应用统一传参。建议为 Antigravity Desktop 启用独立专用通道并**关闭「沿用全局分流规则」**（直走所选代理节点），因为全局分流预设仅覆盖核心账号与 Cloud Code 域名，不含桌面启动服务/字体/版本相关更新主机（如 `play.googleapis.com`、`fonts.googleapis.com`、`fonts.gstatic.com`、`*.run.app`），开启结界防裸连时这些请求会按策略返回 `YL3016`。若客户端某网络子进程绕过月玲直连系统代理或本机上游（如 `127.0.0.1:7897`），说明脱离了月玲通道控制，但不等同于已证实公网 IP 泄漏。
4. 区分四种状态：手动熔断（端口仍监听并返回 `503/YL3020`，复检解锁沿用原端口）、停止共享桥（仅停止全局桥，不影响其他独立通道）、释放独立通道或退出月玲（旧动态端口会关闭并拒绝连接，退出前即使活跃隧道为 0 也会提示仍在依赖端口的受管进程；月玲不会自动关闭用户应用，请手动保存并退出后重新从月玲启动）、复用旧实例（旧窗口忽略新注入的环境变量和 `--proxy-server` 参数）。
5. 仅切换节点时选「温和切换（不断对话）」或「立即生效（重连旧连接）」。前者通常只影响新连接，后者关闭旧代次隧道，重试由客户端决定。守卫要求重验时会关闭旧隧道。改变全局节点还会影响跟随全局的通道。
6. 需要立即止流时，在该卡点「紧急熔断」，核对其他卡的状态。处理原因后点同一卡的「复检解锁」。侧栏紧急操作和「全部通道紧急熔断」的作用范围更大。

[查看受保护范围与各通道核验结果](media/cage-guard.png)

### 多 AI 应用与分流

「应用独立通道」根据注册包清单识别 Codex Desktop 和 Claude Desktop 的可见 MSIX 主入口并查找对应别名。扫描范围还包括独立版 Claude、Antigravity Desktop、Cursor IDE、Codex CLI、Claude Code、Antigravity CLI（agy）、Gemini CLI。托盘可以重新扫描和启动已发现的应用。

在「分流规则」为一个或多个厂商指定节点或故障组。Google / Antigravity / Gemini 模板包含 `oauth2.googleapis.com`、`www.googleapis.com`、`daily-cloudcode-pa.googleapis.com` 等精确域名；Cursor 模板包含 `marketplace.cursorapi.com` 并保留主服务路由。对于已有旧规则配置，页面会检测缺失的配套精确域名，提供不覆盖现有自定义规则和优先级的一键补齐入口；若检测到与现有端口规则存在优先级冲突或会超出 2048 条规则上限，会自动阻止应用并明确列出原因。规则按域名匹配，使用同一域名的工具共享规则。可在「设置与更新」或检测页按厂商排除不需要探测、发现或扫描的厂商（同时覆盖路径匹配已知厂商可执行文件或安装目录的自定义登记项；任意改名的未知第三方程序仍归为 Custom）。

<a id="cage"></a>
### 结界守卫

**把出口核验、通道流量和进程身份分开看。** 进程身份始终未证实。端口监听、失败握手、旧隧道和共享桥流量均不能充当特定应用的新流量证据。 全局桥通过核验只说明该桥的状态。历史 IP 与地区不代表客户端此刻仍在使用该出口。

| 保护状态 | 如何判断 | 下一步 |
| --- | --- | --- |
| 已观察到通道流量 | 出口核验有效，本次启动后专属通道在当前路由代次成功建立新隧道 | 核对目标与时间，不能据此确认进程身份或全部请求均过桥 |
| 未验证 | 共享桥无法归属、等待通道流量、出口信息源暂不可用、桥停止、地址变化、守卫未开启或出口待重验 | 检查监听与策略，核验出口。地址改变时重启客户端 |
| 已熔断 | 对应通道或全局结界已锁定 | 查看巡检记录，修正节点或策略后复检解锁 |
| 不受保护 | 外部实例、复用旧实例、非受管启动或进程已退出 | 保存工作，从客户端正常退出旧实例，经工作台重新启动 |

**Electron / Chromium 与 MSIX。** 客户端可能忽略代理环境变量。 再次启动可能只唤醒原窗口，新进程很快退出。原进程不会接收这次的代理环境。发现外部实例时工具可能直接返回提示。请检查托盘中是否仍有原实例，自行保存后正常退出，再从对应卡片启动，核对徽章和新连接。工具不会代你终止其他应用。

**休眠唤醒与切网。** 每次收到唤醒、网络可用性或地址变化通知，守卫立即撤销新连接授权并取消过时探测。启用守卫的桥在复检通过前对新连接返回 503 / YL3020。连续通知只合并后台重检，最后一次通知后等待约 200 毫秒再探测。通知本身不会切断已有隧道。复检触发熔断或手动锁定时会关闭这些隧道。已有熔断不会自动解除。网络恢复后仍未验证，可在对应通道点「核验出口」，对照巡检时间线。重要任务恢复前再检查实际出口。

[查看四态、单通道控制与唤醒、切网记录](media/cage-guard.png)

#### 配置巡检与恢复

1. 新建配置默认关闭，升级时先检查原有策略。先选好可信代理，再到「结界守卫」设置地区、固定 IP 与巡检间隔。允许地区留空时仅按禁止列表过滤，禁止列表优先。默认禁止 CN、HK、MO、RU、KP、IR、BY。使用两位国家或地区代码。
2. 保存并启用后仅允许使用「走代理启动（推荐）」。默认每次启动前实时核验。取消「启动前先查出口 IP（不通过就不启动）」允许提前启动进程，桥仍需通过该路由代次的核验才转发。**启用结界、变更已启用的策略或更换受守卫保护的有效路由时会关闭旧隧道**，包括平滑切换。开启防裸连会拒绝所有直连规则及故障组直连回退。
3. 手动检查及后台检查依次尝试 ipinfo.io、api.ip.sb 和 ipwho.is 的 HTTPS 服务，每次出口探测总超时 8 秒。检查活动代理及启用规则引用的节点，包括组内备用节点。任一节点违规都会影响该节点所在的受检桥。防裸连还会直连探测服务比较主机 IP，服务方可以看到相应来源 IP。探测不发送 AI 会话或账号信息。
4. 固定 IP 适用于所有受检节点。留空时首次通过会在本次运行中按节点建立基线。「记住当前出口 IP」或通道的「核验并锁定基线」会重新核验后更新自动基线。启用锁定或漂移熔断任一项都会拦截自动基线变化。常规巡检在桥监听时运行，间隔 10 至 300 秒，新配置默认 120 秒，保留已保存的合法值。同节点自动巡检合并请求，各信息源单独退避，`Retry-After` 在本地限为 1 至 300 秒，超过 300 秒按 300 秒执行。探测未成功时，混合故障或有来源处于退避窗口均按 `YL3023`（未验证）处理。仅当全部候选信息源均在代理建链阶段失败时，才归类为 `ProxyDropped`。手动和启动前核验发起新探测。IPv4 与 IPv6 分族保存基线，首次切换地址族需复检。防裸连要求同族直连对照。探测本身另耗时。代理出口和直连 IP 相同也可能由共享出口导致。
5. IP 漂移、地区违规、裸连风险、代理认证失败立即触发熔断，常规巡检连续两次代理建链失败会熔断，唤醒或切网后的复检遇到此类失败一次即可熔断。单纯信息源限流、超时、不可用或缺少同族直连对照（YL3023）时保持未验证，暂停新连接，不因此切断现有隧道，也无法保证它们的安全。托盘或侧栏可以手动熔断。单桥锁定后取消该桥的受管隧道，对新请求返回 503 和 YL3020。最近 50 条事件、锁定状态与自动基线在内存中，固定 IP 随策略保存。切换节点、停启桥或关闭策略不会解除本次锁定。修复原因后在该通道「复检解锁」。若全局已熔断，先处理全局原因，再用「复检并解锁全部通道」，逐项检查结果。更换可信出口时可以接受新自动基线，仍须通过显式固定 IP、地区与防裸连检查。
6. **检测与断流有时间差**。桥能在发现异常后立即发出取消，无法保证毫秒级发现公网变化。已发出的数据无法撤回。忽略代理环境的客户端、未通过本桥的连接和探测间隙的出口变化不在保护范围内。

<a id="usage"></a>
### 额度与订阅

**条长表示还剩多少。** Codex 按 `100 - 已用百分比` 显示剩余量。超过 40% 为翡翠青，15% 至 40%（含两端）为琥珀色，低于 15% 为警示红。首页与详情都显示剩余、已用、快照采集时间和重置倒计时。采集时间取自额度事件，与本机重新扫描的时间分开。例如「5 小时额度 · 剩余 63%」「已用 37% · 约 1 小时 59 分后重置」，7 天窗口另算。到点后等待新快照，缺少时间显示未知。下方 Token 增量和订阅预算另行计算。

应用启动初始化和进入「额度与订阅」时会自动扫描，停留在首页或「额度与订阅」期间每 60 秒刷新一次。也可点「重新统计」。更改订阅或预算币种、导入或恢复配置后也会刷新。先看最近事件、文件数、事件数与跳过数，再看合计。所有数据来自本地，未请求计费接口。**今日**按系统本地自然日统计，5 小时、7 天和 30 天按滚动窗口统计。

| 显示 | 应如何理解 |
| --- | --- |
| 未检测 / 未知 | 尚无快照、目录缺失或无法读取。先确认该客户端在当前账户下产生过本地记录 |
| 0（近 30 天无记录） | 可检查的来源在窗口内没有记录，无法据此判断账户在其他设备上的用量 |
| 精确增量 | 按本机可解析的事件统计。某个窗口为 0 表示该窗口未观察到增量 |
| ≈ 估算 | 部分记录无法读取、计数不一致或有跳过项。查看时间和跳过数 |
| 仅活跃度 | 目录项修改时间统计，不能换算为 Token 或费用 |

- **Codex**　读取 `sessions` 与 `archived_sessions`，每个文件内按事件时间排序，累计值相减得到增量。只有当次值时按当次值计入，首次记录或计数重置时优先采用可用的当次值。例如午夜前累计 10,000，次日首条累计 10,300，今日计入 300。额度与重置倒计时取自最近的 `rate_limits` 快照，窗口过期后要等待新事件。
- **Claude Code**　从 `projects` 读取使用指标，以 UUID 或请求标识的不可逆 SHA-256 哈希在本次扫描中去重。模型按固定类别汇总，未知名称统一显示「未识别模型」。展开「Claude 模型分布」下的「定价表 v2026.12.1」，查看每百万 Token 的美元输入、输出、缓存读写单价。30 天 API 等效费用是静态估算。未收录的模型单价显示未知，不能当作免费，也不会据此扣费。
- **Antigravity / Gemini**　只统计相关目录直接子项的修改时间与数量，同一会话可能涉及多个目录。网络医生支持 Cursor 不意味着本地扫描能提供 Cursor Token 数据。
- **隐私边界**　会话扫描只处理近 30 天修改的 JSONL，仅提取时间戳、Token 与额度数值、重置时间、点数布尔标志与数值余额、固定模型与套餐分类及去重哈希。未知套餐显示「套餐未检测」，非数值余额丢弃。跳过正文、提示词、重解析点、异常行和大于 4 MiB 的行。原始字节会暂存于扫描器缓冲区。每行结束时用 `ZeroMemory` 清零已用行缓冲，每个文件结束时再次清零整行和整块缓冲，异常与取消也执行清理。不打开 AI 认证或登录凭据文件，不修改会话，勿将原始文件用于公开排障。

在台账下展开「更多本地统计」，可看 Claude Code、Antigravity、Gemini 和模型分布。模型数字表示用量占比，不计入额度条。

#### 订阅台账与多币种预测

周期条为剩余天数除以本周期天数，按实际月长、年长或指定天数计算。例如 30 天还剩 6 天，填充 20%。暂停期间不画周期条。月预算条用 100% 减去本机该工具近 30 天 Token 总量占手填月预算的比例，最低为 0%，超支仍显示实际已用比例。它是滚动估算，不能代替自然月账单或账号余额。仅在 Codex 或 Claude 对应单条台账、有正预算、来源可用且为精确增量时计算。暂停、过期、多条同厂商记录或缺少可靠数据时显示未知。

1. 点「新增订阅」，填写厂商、套餐、续费日期、周期价格与币种。可填月度 Token 预算。启用「学生或促销优惠」后填写优惠名称、结束日期和下期价格。优惠在 14 天内结束会提示，续费价变化单独标记。不要在备注中写凭据。
2. **活跃、试用中**按填写价格参与预算，免费试用可填 0 并另填转正价格。**已暂停**暂不计支出。**已取消 · 到期前可用**保留剩余天数，不计后续支出。**已过期**不纳入预测。剩余 7 天进入临期，3 天内重点提示。续期只推进台账日期，自动续费标记也只用于预测。
3. 在「月度预算预测」选择基准币种。月付取原价，年付除以 12，自定义和预付按周期价格 × 30 ÷ 周期天数折算。手动汇率表示一单位原币对应的基准币金额，优先于内置参考汇率。更换基准币后重新核对。缺少换算率的金额未纳入折算合计。
4. 区分**当前折算月支出**、**下月预计月支出**和**未来 30 天自动扣款**。下月底前续费或优惠结束时，预测采用已填的下期价格。未来扣款只计从今天起 30 天内标记自动续费的非预付项目。例如年付 120 USD 折算每月 10 USD，但续费当天可能一次支付 120 USD。

[查看模拟用量、剩余周期和预算](media/quota-remaining.png)

<a id="rules"></a>
## 3　分流规则与故障组

### 只代理 OpenAI / Codex

选择已保存的代理，按「载入模板」。已有规则会弹出替换确认。模板没有自动合并，重要规则请先记录。加载后无需重启。六条规则指向所选节点，最后一条为 `Default → Direct`。

| 优先级 | 匹配 | 示例 |
| --- | --- | --- |
| 10–11 | 完整域名 | `auth.openai.com`、`ws.chatgpt.com` |
| 12–15 | 域名后缀，包含根域 | `chatgpt.com`、`openai.com`、`oaistatic.com`、`oaiusercontent.com` |
| 10000 | 所有剩余目标 | 直连 |

`api.openai.com` 会命中 `openai.com`，`badopenai.com` 不会。后缀只填域名，不加星号、前导点、协议或端口。国际化域名请使用 ASCII 形式。客户端如果只提交 IP，规则无法得知原域名。网络医生的内置端点和模板域名都有固定范围，第三方登录、CDN 与新域名可能需要额外规则。

### 自定义策略

1. 点击「新增规则」，填写名称和优先级。数字越小越先检查。只使用第一条已启用的命中规则。相同优先级按存储顺序，编辑会把该项放到同级末尾，建议留出间隔。
2. 完整域名只匹配本身。端口可以填 `443` 或 `8000-8100`，范围两端都包含。所有目标无需填内容。一个匹配项只检查一种条件。
3. 动作可以是直连、代理节点、故障转移组或拒绝。拒绝返回 HTTP 403 和 `YL3016`，不会向上游建链。未命中任何规则时使用当前节点。
4. 希望避免任何未匹配流量直连时，把模板末项改成指定代理、禁止直连的故障组或拒绝。把例外规则放到兜底之前。切换当前节点不会重写模板中固定的目标。
5. 保存后用新连接检查。已建立的隧道不会被重新路由。删除组或节点前，先修改或删除引用它的规则和组，包括停用的规则。

### 代理协议与容量

CONNECT 仅双向复制字节，不解密 HTTPS。明文 HTTP 只转发标准 HTTP/1.x 绝对 URI 请求（当前仅接受 HTTP/1.1），正文需固定长度，不覆盖 HTTP/2 或任意协议升级。请求开始写出后绝不自动重放。有效的 502 / 503 原样返回，407 为认证错误，响应头前断连、畸形响应或超时计入节点健康。

监听遇临时错误按 10 毫秒到 1 秒退避，连续 5 次失败报告 YL3001，恢复后开启守卫的桥须重新核验。致命错误释放端口，可重启桥。握手和转发分别计数。双向打开的空闲隧道保留，半关闭 CONNECT 连续 5 分钟无数据才回收。

### 有序故障转移

先建两个代理节点。在「分流规则 → 故障转移组」新增组，依次添加主节点和备用节点，用上移调整顺序。保存组后，编辑对应规则，把动作改成故障转移组并选中它。仅创建组不会改变流量。

默认全部失败时返回代理错误。**勾选允许直连会在所有候选失败时暴露本机出口**。组内禁止把 Direct 冒充代理成员。建立连接时按顺序尝试，使用有限的握手预算。不会重放已经发出的业务请求或迁移已建立的会话。

| 状态 | 含义与处理 |
| --- | --- |
| 未检测 | 暂无测活或连接记录 |
| Healthy | 最近一次成功 |
| Degraded | 连接连续失败一至两次 |
| Unavailable | 连续失败达到三次，等待 30 秒 |
| Recovering | 冷却期满，后续请求可尝试恢复 |
| AuthError | 认证、缺凭据或上游证书错误。跳过该节点，修正后保存或主动测活 |

<a id="doctor"></a>
## 4　五厂商九层网络医生

在「网络医生」选择单个厂商或「全厂商体检」。按「代理节点」选择保存的节点或 Direct，也可按「应用通道」选取当前生效的出口。点「开始体检」，核对最近报告的节点与时间。**体检向目标发送真实 HTTPS 请求**，不读取 AI 登录文件，不携带服务令牌，不调用模型。Direct 使用本机出口。探测独立于业务分流规则，实际分流仍要看「连接监控」。

| 厂商 | 内置检查目标（443） |
| --- | --- |
| Codex | `api.openai.com`、`chatgpt.com`、`auth.openai.com`、`ws.chatgpt.com` |
| Claude | `api.anthropic.com`、`claude.ai` |
| Gemini | `generativelanguage.googleapis.com`、`oauth2.googleapis.com` |
| Antigravity | `cloudcode-pa.googleapis.com`、`oauth2.googleapis.com`、`generativelanguage.googleapis.com` |
| Cursor | `api2.cursor.sh`、`cursor.com` |

先比较厂商卡片，再点「查看端点」定位首个异常层。多家都卡在 L3 或 L4，先排查共用代理。只有一家卡在 L9，先看 HTTP 返回码。例如 Claude 故障若位于 L6，`YL3010` 指向代理认证，修改 AI 账号密码无法解决。Direct 跳过 L3–L6。失败后未执行的层标为跳过，目标 DNS 与 TCP 归入建链层。

| 层 | 观察项 | 首先检查 |
| --- | --- | --- |
| 1 LocalNetwork | 活动接口 | 网卡、无线连接、离线环境。无活动外网接口仍可能访问本地服务。 |
| 2 ProxyConfig | 配置与凭据是否可用 | 主机、端口、认证方式、DPAPI 所属用户 |
| 3 ProxyDns | 代理主机解析 | 域名拼写、当前 DNS |
| 4 ProxyTcp | 代理端口建链 | 客户端是否启动、端口是否监听、防火墙 |
| 5 ProxyHandshake | HTTPS 上游证书或 SOCKS 协商 | 协议是否选对、证书名称与信任链。明文 HTTP 无单独 TLS。 |
| 6 ProxyAuth | HTTP 407 或 SOCKS5 认证 | 账号状态、代理凭据，HTTP 认证结果与 CONNECT 共享一次响应 |
| 7 TunnelConnect | CONNECT、SOCKS5 或 Direct 建链 | 目标解析、代理访问策略和出口 |
| 8 TargetTls | 目标 TLS | 系统时钟、主机名、信任链、HTTPS 拦截。校验失败不应跳过证书验证。 |
| 9 HttpReachability | `HEAD /` 返回码 | 根据下表决定下一步 |

| HTTP | 判断 |
| --- | --- |
| 2xx / 3xx | HTTP 可达，重定向不继续跟随 |
| 401 | 服务要求鉴权，网络链路已通 |
| 403 | 对端拒绝，检查访问策略和服务地区。单个状态码无法证明具体原因 |
| 429 | 请求被限流，稍后重试 |
| 5xx | 服务端或网关异常，稍后复查 |

HEAD 不验证模型调用、账号权益或 WebSocket 升级。证书校验遵循操作系统信任链，无法识别所有已受系统信任的中间设备。诊断面板同时显示桥状态，探测本身不会启动代理桥。

**导出和分享**　先运行诊断，再点击「导出脱敏报告」。JSON 位于 `%LOCALAPPDATA%\YueLingRelay\reports\`，包含版本、OS、桥、数量统计、安装摘要、最近诊断、只读环境状态、最近连接摘要与日志。没有运行过体检时诊断部分为空。「复制摘要」生成 Markdown，未导出时会先本地导出。日志在 `logs\relay.log`，含当前日志最多五份，每份不超过 2 MiB。分享前仍请核对文件名、时间和诊断目标是否适合公开。不要分享整个数据目录、凭据或恢复文件。

<a id="repair"></a>
## 5　环境守护、修复与恢复

### 判断是否需要操作

环境快照分别展示当前进程与用户代理键，用哈希比较本次页面会话的首次快照。只读环境比对还包括 HKLM 与 WinINET。监听表中未发现本地端口会提示风险，可能只是代理尚未启动。端口在监听也无法证明协议正确。配置不同不表示必须删除。企业策略、仍在使用的代理和 NO_PROXY 排除列表都可能有意保留。

旧版配置预览从 `%APPDATA%\CodexProxySwitcher\settings.json` 和 `%APPDATA%\CodexLauncher\settings.json` 读取可识别字段。确认导入前核对地址和路径。冲突时优先 ProxyUrl，移除嵌入的认证信息，原文件不动。

### 只清理明确废弃的用户变量

1. 暂停其他会自动改写代理环境的客户端。打开「环境守护 → 清理或恢复旧代理设置」并点「只读预览」。只允许 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY 和 NO_PROXY 的用户级字符串值。
2. 逐项勾选，核对名称与摘要。操作会影响当前用户日后启动的其他应用。不要把「未发现监听」当作自动删除建议。
3. 点击「备份并删除所选项」，在第二次确认中核对键名。取消不会删除。确认后获取本地命名互斥锁，先在 `%LOCALAPPDATA%\YueLingRelay\recovery\tx-<id>.json` 落盘 Prepared，再逐键比对预览哈希、值与类型。原值使用当前用户 DPAPI 加密。
4. 查看结果。Committed 表示已提交。Conflict 表示至少一个键因外部变化被跳过，其他键可能已经处理。不要直接重试覆盖，请刷新快照。
5. 需要撤销时，在对应事务下勾选「只恢复仍缺失的变量」，点「回滚」并再次确认。恢复保留原始字符串和 ExpandString 类型，不展开变量。被其他程序重新设置的不同值不会被覆盖。
6. 如果写入中断，重新打开环境守护，找到 Prepared 项并执行回滚。RolledBack 表示回滚完成。保留恢复目录，跨机器或更换用户后 DPAPI 可能无法解密。

**生效范围**　修复不广播环境变化，也不会改变已运行的父进程环境。保存工作、正常重启应用，必要时注销并重新登录。只操作用户键，不修改机器级、WinINET、WinHTTP、hosts 或路由。互斥锁协调本工具实例。普通注册表读取和写入是分开的调用，不能保证阻止未使用该锁的其他程序在最后一次比对和写入间竞争。

<a id="backup"></a>
## 6　备份、更新、升级与回滚

启动时仅对系统 LocalAppData 基准目录解析一次，支持本地盘迁移联接。应用数据统一放在其物理目录下的 YueLingRelay（隔离模式再加 Isolated）。仅信任解析后的本地物理根，不接受 UNC 或映射网络盘。子级仍严格拒绝重解析点（含联接）和多硬链接文件。手动选取导入导出文件时仍应使用物理路径。

### 无凭据备份和导入

- 在「进阶工具 → 设置与更新 → 本地配置备份」点「导出配置备份（无凭据）」选择文件，或「快速保存到本地备份目录」。本地文件位于 `%LOCALAPPDATA%\YueLingRelay\backups\`。备份和自动回滚快照不含代理凭据或 IP 检测 Key，但可能包含节点地址、路径、规则和订阅信息，请私密保存。
- 请选择普通 `.json` 文件，导入上限 512 KiB。避开应用的 `config\settings.json`、`secrets`、`recovery` 和 `.codex`、`.claude`、`.gemini` 目录。目标或任何祖先均不得是重解析点（含目录联接和符号链接），也不接受多硬链接文件。程序打开后核验最终路径，使用同一句柄读写。快照只允许备份目录下符合命名规则的文件。遇到 YL4102 时，检查文件格式、大小和路径，改用普通目录中的可信副本。
- 点「从备份文件导入」，核对来源版本、导出时间及节点、规则、故障组、通道、订阅数量。仅导入可信文件。预览令牌一次有效，10 分钟内点击「确认导入（自动预备份）」，过期需重新预览。
- 导入和恢复都会**替换当前配置**，可能断开连接。替换前会写入 `pre-import-*.json`，自动快照保留最近 20 份。要撤销导入，展开「本地备份与自动回滚快照」，选择操作前的文件并确认「恢复此快照」。重新输入所需代理凭据和检测 Key、测活并核对通道状态。
- 这里的快照只恢复应用配置。历史用户变量须在[环境守护](#repair)中单独恢复。请勿将导出包直接覆盖到 `settings.json`。

### 应用内自动更新

进入「进阶工具 → 设置与更新」，点「检查新版本」。可选的「启动时自动检查新版本」默认关闭，只检查，不会自动下载或安装。检查失败不能说明已是最新版。

| 下载线路 | 版本信息、构建证明和 `SHA256SUMS.txt` | 安装包与便携包 |
| --- | --- | --- |
| 经月玲代理桥优先（`ProxyFirst`，默认） | 能用桥时先经桥访问 GitHub，网络失败再直连 GitHub | 优先用桥，再直连 GitHub，网络失败再尝试备用镜像 |
| GitHub 官方直连（`DirectGitHub`） | 直连 GitHub | 仅直连 GitHub |
| 国内镜像加速（`Mirror`） | 直连 GitHub | 只向选定镜像发起下载 |

桥尚未启动时，若当前节点非直连且桥未熔断，可临时启桥。可选 `ghfast.top`、`gh-proxy.com` 或自定义公开 HTTPS 前缀，不可带账号、密码、查询参数或片段。镜像无法替代官方版本接口和摘要。安全校验失败不会通过换源放行。

**应用内离线验签。** 获取元数据、官方清单和证明需要联网。应用随后用内置 Fulcio 信任链和 Rekor 公钥离线验证 Sigstore 证明。同一份 GitHub SLSA v1 声明须同时绑定所选资产和 `SHA256SUMS.txt` 原始字节的 SHA-256，并匹配 `zhr035/yueling-relay`、对应发布标签和 `.github/workflows/release.yml`。证明缺失、被篡改或不匹配即以 YL4104 终止。SLSA 说明构建来源，Authenticode 用于验证 Windows 发布者身份。

1. 有新版时选「一键下载安装包 (.exe)」或「下载绿色便携包 (.zip)」。下载前核对发行地址和文件名，先从 GitHub 获取官方清单和 SLSA 构建来源证明，核验发布工作流、仓库、标签及所选包和清单的摘要，再边下载边计算 SHA-256。单包最大 200 MiB，保存在 `%LOCALAPPDATA%\YueLingRelay\updates\`。界面分别显示下载线路、指纹与证明来源、SLSA 验证结果和通过后的摘要前缀。SLSA 不能替代 Windows Authenticode 代码签名，未签名程序仍可能触发 SmartScreen。
2. **安装包**　保存工作，点「立即安装并重启升级」。启动前还会复核大小和完整摘要。安装程序启动失败时旧版继续运行。启动成功后旧版自动退出，静默安装完成后启动新版。勾选「打开安装向导界面」可自行完成向导。若跨版本手动安装，先从托盘彻底退出旧版，再运行已核验的安装包原地升级。同一 Windows 用户的配置和 DPAPI 凭据保留。
3. **便携包**　校验后点「打开下载目录」，完整解压到新目录，退出旧版后再启动。月玲不会自动覆盖便携目录。便携版用户也可改用安装包，共享同一用户数据，请勿同时运行两版。
4. **回退**　升级前导出并标明原版本。若需要退版，另存新版配置并彻底退出，使用已验证的旧版便携包和匹配的旧配置。只能通过兼容的界面导入导出包，重新填写凭据，再核对出口。旧版没有导入功能时见[回滚步骤](../CHANGELOG.md#upgrade)。

![预览模拟的更新校验与安装选项](media/auto-update.png)

### 设置与卸载

「进阶工具 → 设置与更新」支持中文与英文、深色月夜、浅色月银、跟随系统、守护语和专业模式。关闭窗口默认驻留托盘，双击可恢复，选择「彻底退出」才会停止桥。退出前检查活跃隧道。

全局快捷键默认关闭。启用后 `Ctrl+Alt+Y` 显示或隐藏窗口，`Ctrl+Alt+Shift+Y` 启停代理桥。停止会断开隧道。发生 `YL4002` 时释放占用的组合再重新启用。退出时释放注册。

配置位于 `%LOCALAPPDATA%\YueLingRelay\config\settings.json`。旧版没有规则和故障组时默认为空，快捷键关闭。保存配置采用临时文件和备份。发现损坏时查看隔离提示和备份恢复状态。需要卸载时，先处理仍需回滚的事务，从托盘彻底退出。安装版在 Windows「已安装的应用」中卸载，便携版移除程序目录和自行创建的快捷方式。卸载安装版保留 `%LOCALAPPDATA%\YueLingRelay\` 下的配置、备份、凭据和恢复记录。删除用户数据会失去凭据与恢复能力。

<a id="errors"></a>
## 7　错误码速查

| 代码 | 含义与操作 |
| --- | --- |
| YL1001 / YL1002 | 输入或 RPC 无效 / 方法未知。检查引用、域名、端口、前后端版本。 |
| YL2001 / YL2002 | 安装发现 / 环境检查失败。检查当前用户权限和安装情况。 |
| YL3001 | 本地桥或转发异常。检查桥状态后重新启动。 |
| YL3002 / YL3003 | 协议或能力不支持 / 入口不存在。确认协议、别名和 EXE。 |
| YL3004 | 操作超时。检查阶段耗时，避免连续重复触发。 |
| YL3010 | 上游 HTTP 407，核对代理认证。 |
| YL3011 | SOCKS5 认证失败，核对服务端允许的方法与账号。 |
| YL3012 | 上游传输或协议失败，检查 DNS、监听端口和目标策略。 |
| YL3013 | 缺少匹配的凭据，请重新保存。 |
| YL3014 | TLS 验证失败，按失败层区分上游与目标证书。 |
| YL3015 | 检测到自递归，代理不能指向本桥。 |
| YL3016 | 本地规则拒绝。查看命中记录和优先级。 |
| YL3020 | 结界已熔断或桥正在等待核验。确认策略、出口和事件记录，修复后复检解锁。 |
| YL3021 | 启动前出口核验未通过，未创建子进程。检查代理、地区和启动模式。 |
| YL3022 | 握手并发达到单通道 256 或全进程 512，或活跃隧道达到单通道 2048 或全进程 4096。超额请求立即返回 HTTP 503，请减少并发后重试。 |
| YL3023 | 出口信息源限流、超时、不可用或缺少同族直连对照。保持未验证，暂停新连接，现有隧道安全性无法保证。稍后复检。 |
| YL3024 | 请求本地监听临时认证，但客户端或运行时不在已验证范围，或通道与监听模式冲突。检查独立通道和已测版本，不自动降级。 |
| YL3999 | 宿主发生未归类错误。保留脱敏报告与复现步骤。 |
| YL4001 / YL4002 | 配置损坏被隔离 / 全局快捷键不可用。 |
| YL4101 / YL4102 / YL4103 | 旧版配置读取失败 / 已剔除凭据或拒绝不安全的备份操作 / 已忽略无效路径。导入报 YL4102 时请检查格式并重新预览。 |
| YL4104 | 更新资产、官方摘要、SLSA 证明或安全边界校验失败，或安装程序未能启动。请勿跳过校验，可切换线路重试。 |

<a id="walkthrough"></a>
## English walkthrough

All screenshots are simulated. Live end-to-end acceptance testing has not been performed for any client. See the [test matrix](../README.md#features).

**Install.** On x64 Windows 10 (2004+) or Windows 11 with WebView2, choose the per-user Setup EXE or fully extract the portable ZIP and run `YueLingRelay.Desktop.exe`. Both share per-user settings. For full verification download both packages and SHA256SUMS.txt, then run the first PowerShell block in section 1 to verify two checksums and all three provenance subjects.

**Setup.** Choose language, theme and voice. Select clients for isolated listeners, test the global route and decide whether to enable Cage Guard. The four main pages cover one-click launch, proxies, quota and Cage Guard. Expand Advanced tools for App channels, Connections, Routing rules, Network doctor, Environment and Settings & updates. Reopen setup there.

**IP and AI checks.** Select an exit without switching it. The default lookup uses my.ippure.com, then ipwho.is and ipinfo.io. An optional DPAPI-protected ipapi.is key enables a deeper lookup first. Purity is 100 minus the risk score when known. Compare the exit with Claude's Cloudflare trace. Routing or CDNs can change the observed exit. A mismatch alone cannot establish a DNS leak. Respect each provider’s terms and regional and account policies. Anonymous checks of five AI services use no model tokens and cannot establish account eligibility.

**Connect.** Add a profile with a bare hostname, port and matching protocol. Store authentication only in the credential fields. Test the handshake and switch profiles. Proxy bridge uses rules. Direct bridge temporarily bypasses them for all new connections on the shared listener. Clean launch removes four proxy variables from the child. Inherit defaults keeps the parent environment. Some apps reuse an existing process or ignore proxy variables. Check Connections after generating fresh traffic.

**App channels.** Save isolation before choosing a dedicated route. Following the global route also inherits its rules. Switch or trip an isolated channel independently. After a listener change or Electron/MSIX instance reuse, save work, exit the old client normally and launch again through Relay.

**Bridge.** Plain HTTP supports absolute-URI HTTP/1.x requests (currently HTTP/1.1) with fixed-length bodies only. No HTTP/2 or arbitrary upgrades. Relay never replays a request once writing begins. Transient listener failures back off from 10 ms to 1 s. Five consecutive failures raise YL3001. Excess load returns HTTP 503 immediately (YL3022). Handshake and tunnel limits are 256 and 2,048 per channel, 512 and 4,096 per process.

**Route.** Lower numbers win. Domain suffix includes the root and subdomains at label boundaries. Port ranges are inclusive. The preset replaces rules and defaults other traffic to Direct. For stricter routing change the default to Reject or a group. Create an ordered group, add profiles, then assign a rule to the group. Direct fallback is opt-in. Three consecutive failures trigger a 30-second cooldown. Authentication and certificate errors require attention. Existing sessions are never replayed.

**Cage Guard.** Exit verification, channel traffic and process identity are separate. Channel traffic observed means a new tunnel on the isolated route after launch with a verified exit. Process identity is always unconfirmed. Shared bridges cannot attribute traffic. Checks default to 120 seconds, with separate IPv4 and IPv6 baselines. Each source backs off independently. Relay limits `Retry-After` to 1–300 seconds and caps longer waits at 300 seconds. If verification fails, mixed failures or a source in backoff yield `YL3023` (unverified). `ProxyDropped` requires proxy connection failures for every candidate source. Source failures, throttling, timeouts or missing same-family direct comparisons leave the exit unverified (YL3023). New connections pause and existing tunnels may stay open without assurance. Every resume or network notification immediately revokes new-connection approval. Guarded bridges reject new connections with 503 / YL3020 until verified. Only the automatic probe waits for about 200 ms of quiet. Existing tunnels survive the notification and close if the recheck trips the breaker or you lock the bridge. A proxy connection failure on that recheck can trip it. Tripped requires a successful reset. External or reused processes are Unprotected. External HTTPS IP checks cover the active proxy and vendor targets. Leak checks also disclose the direct exit to the probe service. Guarded route changes close old tunnels. A failed launch check blocks process creation (YL3021). A trip locks the bridge (YL3020) until a successful recheck. Polling cannot protect traffic between checks or clients bypassing the bridge.

**Quota & subscriptions.** The Codex bar shows remaining capacity (100% minus used). Above 40% is green, 15% through 40% inclusive is amber, and below 15% is red. Check the used figure, capture time and reset timer. Cycle bars show days left. Budget bars estimate the remaining share against local rolling 30-day totals for a single Codex or Claude plan with reliable counts. Local scans run at startup, when opening this page, every 60 seconds on Home or this page and on manual refresh. Plan and budget currency changes, imports and restores also refresh usage. For Codex and Claude JSONL modified in the past 30 days, scans keep numeric metrics, flags, timestamps and fixed plan and model categories. Unknown names appear as Unrecognized model or Plan unknown. Invalid balances are discarded. One-way SHA-256 hashes deduplicate Claude records during the scan. Bodies and prompts are skipped. `ZeroMemory` clears each used line and both full buffers at file exit, including failures and cancellation. Antigravity / Gemini contribute only modification times and counts. Read event deltas alongside source confidence. Unknown means missing evidence. Zero means no observed usage in the window. Compare the current monthly equivalent, next month's forecast and 30-day auto-renewals. Paused, canceled and expired plans are excluded from spending. Advancing a cycle only edits the ledger.

**Diagnose.** Select a profile or app channel and run one or all of Codex, Claude, Gemini, Antigravity and Cursor. Follow the first failed layer from network, configuration, DNS, TCP, proxy handshake and authentication through tunnel, target TLS and HTTP. A 401 confirms reachability. Check access for 403, wait on 429 and investigate service availability for 5xx. HEAD does not test model usage or WebSocket upgrades. Export locally, review the redacted JSON and copy the Markdown summary.

**Local authentication.** Shared, desktop and ordinary CLI launches leave loopback accessible to other local processes. Only the isolated npm Gemini CLI 0.72.0 gemini.cmd entry has an opt-in launch button. Use a bridge mode. Relay runs its script directly with Node 24.19.0 under Program Files. Only the [proxy component](P2-6.md) was tested. Relaunch, process exit, launch failure and bridge shutdown revoke the password for new requests. Existing tunnels may persist. Missing or invalid credentials receive 407. Restart Relay to change listener modes. YL3024 blocks unsupported launches. Temporary random credentials go only into the proxy variables of this managed child process. They stay out of the global environment, settings, logs and backups. Other code running under the same Windows account may read the process environment. Child processes may pass these variables on. Authentication cannot establish process identity.

**Migrated profiles.** Relay resolves the local LocalAppData base once and uses its physical path. Network paths and child junctions are rejected. Select physical paths for manual imports and exports.

**Backups and upgrades.** Export without credentials. Choose a regular .json file (512 KiB import limit). Avoid the app's config/settings.json and directories named secrets, recovery, .codex, .claude or .gemini. Relay rejects multiple hard links and reparse points at the file or any ancestor, including junctions and symlinks. It verifies the final path and uses that handle for I/O. Snapshots require approved filenames directly under backups. For YL4102 check the format, size and path. Review an import and confirm within ten minutes. Restore the pre-import snapshot in Settings to undo it, then re-enter proxy credentials. The IP lookup key is excluded too. Startup checks are optional. ProxyFirst can fall back to direct GitHub and then a mirror for binaries. DirectGitHub skips mirrors. Mirror still gets metadata, checksums and SLSA provenance directly from GitHub. Offline Sigstore verification requires one SLSA statement binding both the selected asset and SHA256SUMS.txt to the release workflow, repository and tag before download. Missing or invalid proof blocks the update with YL4104. SLSA cannot replace Authenticode. Unsigned software may trigger SmartScreen warnings. After download verification, Setup is checked again before launch. Save work before confirming the restart. For ZIP updates, open the download folder and extract separately. Run one edition at a time because both share settings and credentials. YL4104 indicates a verification or launch failure. If Setup fails to start, Relay stays open. Stop and retry via a trusted route. See [Upgrade & Rollback](../CHANGELOG.md#upgrade) for shared settings and downgrade instructions.

**Recover.** Compare the read-only snapshots. A stopped local proxy can explain a missing listener. Preview obsolete user keys, tick only those you recognize, and confirm removal. An encrypted recovery record is written first. Open Environment again to roll back a Prepared or Committed record. Select recovery and confirm. Conflict means external changes were skipped, possibly alongside successful changes. Restart applications or sign out and back in. The registry comparison and write are separate operations. Keep the recovery directory under the same Windows account.

**Shortcuts.** Enable in Settings if desired. Ctrl+Alt+Y toggles the window, Ctrl+Alt+Shift+Y toggles the bridge and may disconnect active sessions. YL4002 means the shortcut is unavailable.
