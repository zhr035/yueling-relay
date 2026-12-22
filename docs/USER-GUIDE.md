# 月玲灵枢 v2.0.0 使用指南

[安装](#install) · [第一次启动](#start) · [结界守卫](#cage) · [用量与订阅](#usage) · [路由与故障转移](#rules) · [九层诊断](#doctor) · [修复与回滚](#repair) · [错误码](#errors) · [English](#walkthrough)

<a id="install"></a>
## 1　下载、校验与编译

使用 Windows x64，目标平台为 Windows 10 版本 2004（19041）及以上。便携版包含 .NET 运行时，仍需要 Microsoft Edge WebView2 Runtime。便携指程序目录可以移动，用户数据和加密密钥仍属于本机当前用户。

从同一 Release 下载 `YueLingRelay-v2.0.0-win-x64-portable.zip` 和 `SHA256SUMS.txt`，放到同一个空目录。在该目录打开 Windows PowerShell 5.1，运行以下命令。

```powershell
$file = 'YueLingRelay-v2.0.0-win-x64-portable.zip'
$expected = ((Get-Content -LiteralPath .\SHA256SUMS.txt -First 1) -split '\s+')[0]
$actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash
if ($expected -ne $actual) { throw 'SHA256 mismatch' }
Expand-Archive -LiteralPath $file -DestinationPath .\Relay
```

校验失败就停止，重新确认来源、版本和下载完整性。散列只能核对内容，仍要确认下载来源可信。进入解压后的版本目录，双击 `YueLingRelay.Desktop.exe`。保留整个目录，包括 `wwwroot`、`Assets`、本机加载器和运行时文件。缺少页面或加载器时请重新完整解压。

### 从源码运行

准备 .NET 10 SDK、Node.js 24、pnpm 11 和 WebView2 Runtime。在仓库根目录执行以下命令。

```powershell
dotnet --version
node --version
pnpm --version
.\eng\test.ps1
.\eng\publish.ps1
```

- `test.ps1` 使用锁文件安装前端依赖，执行 TypeScript 检查和 Vite 构建，以警告视为错误的方式构建解决方案，再运行测试。首次还原依赖需要可用的软件源。网络集成测试仅使用本地 Mock。
- 已打开 Release 时可执行 `.\eng\test.ps1 -Configuration Debug`。无需关闭运行中的应用。`publish.ps1` 独立输出到 `artifacts\publish-build` 与 `artifacts\release`，重新生成当前版本的 staging 目录、便携 ZIP 和校验清单。
- 单独调试前端可在 `web` 目录执行 `pnpm dev`。普通浏览器有预览标记，结果均为模拟值。只有 Debug 宿主接受 `--dev-url http://127.0.0.1:5173`，仅连接自己控制的开发服务器，它会获得宿主 RPC 能力。

<a id="start"></a>
## 2　第一次启动与确认流量

### 添加节点

1. 打开「代理节点」，先确认上游代理程序已运行。使用「本机扫描」查找候选监听端口，或手动新增。端口开放只表示有程序监听，协议提示可能不准确。
2. 填写名称、协议、主机和端口。主机只填域名或 IP，不要附带 URL 路径、账号或密码。本机代理可填 `127.0.0.1`，端口以代理客户端实际配置为准。
3. HTTP 与 HTTPS 代理可选择 Basic。HTTPS 表示到**上游代理**这一段使用 TLS。SOCKS5 支持用户名密码认证和远程或本地 DNS。普通 HTTP Basic 和 SOCKS5 用户名密码无法自行加密这一段传输，请仅在可信网络使用。
4. 在专用凭据框输入并保存。密码不会回填，凭据由 DPAPI 按当前用户加密。变更协议或地址时重新输入或清除旧凭据。不要在名称、备注和规则名中填写敏感信息。
5. 运行握手测活。HTTP 使用 `OPTIONS *`，部分代理会拒绝这一方法。若握手失败，可在「网络医生」用目标端点进一步判断。SOCKS5 测活验证协商与认证。
6. 选择「切换（平滑）」。已打开的隧道继续使用旧出口。选择重连会关闭旧代次隧道，由客户端决定何时重试。保存未完成的工作后再执行。

### 选择启动方式

| 工作台选项 | 子进程获得什么 | 对共享桥的影响 |
| --- | --- | --- |
| 跟随默认 | 继承当前进程环境，包括已有代理设置 | 无 |
| 清理启动 | 移除 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY、NO_PROXY | 无 |
| 桥接直连 | 三个代理变量指向本地桥，排除 localhost、127.0.0.1、::1 | 新连接统一直连，暂时绕过分流 |
| 桥接代理 | 相同的本地桥环境 | 使用已保存的节点与规则，未命中走当前节点 |

「桥接直连」影响这座桥接收的所有新连接。需要分流时选「桥接代理」，即使当前节点显示 Direct。停桥会断开现有连接，重启桥可能换端口，原进程持有的旧地址不会自动更新。

「应用管理」可刷新当前用户注册的 MSIX、CLI 和自定义 EXE。MSIX 以包清单中可见的主入口和执行别名为准。缺少可用别名时检查应用执行别名设置。CLI 可指定已存在的本地工作目录。CLI 使用独立 PowerShell 终端，支持 EXE、CMD 和 PS1，脚本仍受系统执行策略限制。请先检查发现的路径是否可信。自定义 EXE 用文件选择器添加，移除只删除列表记录。

从概览或应用管理启动后，让目标应用产生一次新请求。到「连接监控」看活跃隧道和最近 100 条记录，核对目标、命中规则、故障组、实际出口、代次和流量。监听中表示本地端口已打开。已绑定表示观察到连接，无法据此识别具体进程。客户端不使用环境变量、命中 NO_PROXY、复用单实例或保持原隧道时，新请求可能不会出现。请自行保存工作、正常退出旧实例并重新启动。

### 多 AI 应用与分流

「应用管理」按厂商标识 Codex Desktop 和 Claude Desktop 的 MSIX 主入口，优先查找包下的 chatgpt-desktop.exe 和 claude-desktop.exe，再查全局别名。还支持独立版 Claude、Antigravity Desktop、Cursor IDE、Codex CLI、Claude Code、Antigravity CLI（agy）、Gemini CLI。托盘可以重新扫描和启动已发现的应用。

在「分流规则」为一个或多个厂商指定节点或故障组。Antigravity 模板覆盖相应 Google AI 域名。载入会替换现有规则，其他目标默认直连。规则按域名匹配，使用同一域名的工具共享规则。可手工补充域名，或将默认规则改为拒绝。

<a id="cage"></a>
### 结界守卫

1. 旧配置升级后默认关闭。先选好可信代理，再到「结界守卫」设置地区、固定 IP 与巡检间隔。允许地区留空时仅按禁止列表过滤，禁止列表优先。默认禁止 CN、HK、MO、RU、KP、IR、BY。使用两位国家或地区代码。
2. 保存并启用后仅允许桥接代理启动。默认每次启动前实时核验。关闭先检后放允许提前启动进程，桥仍需通过该路由代次的核验才转发。**启用或重新保存开启状态的策略、结界开启时更换路由都会关闭旧隧道**，包括平滑切换。开启防裸连会拒绝所有直连规则及故障组直连回退。
3. 手动检查及后台检查依次尝试 ipinfo.io、api.ip.sb 和 ipwho.is 的 HTTPS 服务，每次出口探测总超时 8 秒。检查活动代理及启用规则引用的节点，包括组内备用节点。任一节点违规都会影响整个桥。防裸连还会直连探测服务比较主机 IP，服务方可以看到相应来源 IP。探测不发送 AI 会话或账号信息。
4. 固定 IP 适用于所有受检节点。留空时首次通过会在本次运行中按节点建立基线。「锁定当前出口为基线」会重新核验后更新自动基线。启用锁定或漂移熔断任一项都会拦截自动基线变化。只有桥监听时自动巡检，间隔 10 至 300 秒，默认 30 秒。探测本身另耗时。代理出口和直连 IP 相同也可能由共享出口导致。
5. IP 漂移、地区违规、裸连风险、代理认证失败立即触发熔断，普通探测失败连续两次触发。托盘或侧栏可以手动熔断。桥锁定后取消所有受管隧道，对新请求返回 503 和 YL3020。最近 50 条事件、锁定状态与自动基线在内存中，固定 IP 随策略保存。切换节点、停启桥或关闭策略不会解除本次锁定。修复原因后选择「复检出口并解锁」。更换可信出口时可以接受新自动基线，仍须通过显式固定 IP、地区与防裸连检查。
6. **检测与断流有时间差**。桥能在发现异常后立即发出取消，无法保证毫秒级发现公网变化。已发出的数据无法撤回。忽略代理环境的客户端、未通过本桥的连接和探测间隙的出口变化不在保护范围内。

<a id="usage"></a>
### 用量与订阅

打开工作台、进入「用量与订阅」或点击刷新时离线读取本地指标，停留在用量页时每分钟更新一次。不会请求计费接口，也不打开 AI 凭据或登录文件。只扫描近 30 天修改的 JSONL，按字段跳过正文，跳过重解析点、异常行和超过 4 MiB 的行。今日按本地自然日，其他窗口按滚动时长。无可用记录时合计为零，不代表账号实际用量为零。

- Codex 读取 sessions 和 archived_sessions。每个文件只取最新累计 Token，按该记录时间归入窗口。跨日会话可能高估当日用量。5 小时和 7 天窗口以最新 rate_limits 的实际分钟数为准，重置倒计时来自本机快照，窗口结束后需等新事件。套餐与点数缺失时不推断权益。
- Claude Code 从 projects 读取使用指标，按 uuid 或请求标识去重。模型占比按近 30 天计算。仅为比较，示例输入单价按每百万 Token 的 USD 金额设为 Opus 5、Haiku 1、其他 3，输出、缓存读写分别乘 5、0.1、1.25。估算不代表官方价格或账单，订阅制不据此另扣费。
- Antigravity 的 conversations、brain 与 Gemini 的 history 分开统计直接子项总数和近 24 小时、7 天、30 天修改量。只看元数据，同一会话可能在多处出现。
- 手动填写订阅台账，备注勿含凭据。剩余 7 天进入临期，3 天及以内高亮，过期显示逾期天数。月度和年度按日历顺延，自定义与预付按周期天数顺延。续期只更新本地记录，不付款、不操作厂商账号。月支出按币种分别统计未过期记录，年付除以 12，天数制按 30 天折算。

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
## 4　九层网络医生

概览「一键体检」检查当前节点。要对照不同出口，在「网络医生」单独选 Direct 或代理，再点「开始体检」。**这会主动向目标发起真实网络请求**，独立于分流规则。探测不读取登录文件，不带服务令牌，不调用模型。直接测试将使用本机网络出口。

按顺序检查 `api.openai.com`、`chatgpt.com`、`auth.openai.com`、`ws.chatgpt.com` 的 443 端口。每个目标有独立超时。检查停止后未执行的层标为跳过。Direct 会跳过代理的 DNS、TCP、协议和认证阶段。目标 DNS 和 TCP 归入建链阶段。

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

1. 暂停其他会自动改写代理环境的客户端。打开「环境守护 → 历史代理修复与恢复」并点「只读预览」。只允许 HTTP_PROXY、HTTPS_PROXY、ALL_PROXY 和 NO_PROXY 的用户级字符串值。
2. 逐项勾选，核对名称与摘要。操作会影响当前用户日后启动的其他应用。不要把「未发现监听」当作自动删除建议。
3. 点击「备份并删除所选项」，在第二次确认中核对键名。取消不会删除。确认后获取本地命名互斥锁，先在 `%LOCALAPPDATA%\YueLingRelay\recovery\tx-<id>.json` 落盘 Prepared，再逐键比对预览哈希、值与类型。原值使用当前用户 DPAPI 加密。
4. 查看结果。Committed 表示已提交。Conflict 表示至少一个键因外部变化被跳过，其他键可能已经处理。不要直接重试覆盖，请刷新快照。
5. 需要撤销时，在对应事务下勾选恢复未冲突项，点「回滚」并再次确认。恢复保留原始字符串和 ExpandString 类型，不展开变量。被其他程序重新设置的不同值不会被覆盖。
6. 如果写入中断，重新打开环境守护，找到 Prepared 项并执行回滚。RolledBack 表示回滚完成。保留恢复目录，跨机器或更换用户后 DPAPI 可能无法解密。

**生效范围**　修复不广播环境变化，也不会改变已运行的父进程环境。保存工作、正常重启应用，必要时注销并重新登录。只操作用户键，不修改机器级、WinINET、WinHTTP、hosts 或路由。互斥锁协调本工具实例。普通注册表读取和写入是分开的调用，不能保证阻止未使用该锁的其他程序在最后一次比对和写入间竞争。

## 6　设置、升级和卸载

「设置」支持中文与英文、深色月夜、浅色月银、跟随系统、守护语和专业模式。关闭窗口默认驻留托盘，双击可恢复，选择「彻底退出」才会停止桥。退出前检查活跃隧道。

全局快捷键默认关闭。启用后 `Ctrl+Alt+Y` 显示或隐藏窗口，`Ctrl+Alt+Shift+Y` 启停代理桥。停止会断开隧道。发生 `YL4002` 时释放占用的组合再重新启用。退出时释放注册。

配置位于 `%LOCALAPPDATA%\YueLingRelay\config\settings.json`。旧版没有规则和故障组时默认为空，快捷键关闭。保存配置采用临时文件和备份。发现损坏时查看隔离提示和备份恢复状态。升级时解压到新目录，正常退出旧版本后再运行新版本。需要卸载时，先处理仍需回滚的事务，再退出并移除便携目录和自行创建的快捷方式。删除用户数据会失去凭据与恢复能力。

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
| YL3999 | 宿主发生未归类错误。保留脱敏报告与复现步骤。 |
| YL4001 / YL4002 | 配置损坏被隔离 / 全局快捷键不可用。 |
| YL4101 / YL4102 / YL4103 | 旧版配置读取失败 / 已剔除凭据 / 已忽略无效路径。 |

<a id="walkthrough"></a>
## English walkthrough

**Install.** Download the ZIP and checksum from the same release. Use the first PowerShell block above to verify and extract. Keep all adjacent files. Start `YueLingRelay.Desktop.exe` on x64 Windows with WebView2 Runtime. To build locally, use the second block under section 1.

**Connect.** Add a profile with a bare hostname, port and matching protocol. Store authentication only in the credential fields. Test the handshake and switch profiles. Proxy bridge uses rules. Direct bridge temporarily bypasses them for all new connections on the shared listener. Clean launch removes four proxy variables from the child. Inherit defaults keeps the parent environment. Some apps reuse an existing process or ignore proxy variables. Check Connections after generating fresh traffic.

**Route.** Lower numbers win. Domain suffix includes the root and subdomains at label boundaries. Port ranges are inclusive. The preset replaces rules and defaults other traffic to Direct. For stricter routing change the default to Reject or a group. Create an ordered group, add profiles, then assign a rule to the group. Direct fallback is opt-in. Three consecutive failures trigger a 30-second cooldown. Authentication and certificate errors require attention. Existing sessions are never replayed.

**Cage Guard.** Opt in after selecting a proxy. External HTTPS IP checks cover the active proxy and vendor targets. Leak checks also disclose the direct exit to the probe service. Guarded route changes close old tunnels. A failed launch check blocks process creation (YL3021). A trip locks the bridge (YL3020) until a successful recheck. Polling cannot protect traffic between checks or clients bypassing the bridge.

**Usage & Plans.** Refresh offline Codex quota snapshots, Claude token estimates and activity metadata. Track local plans, days remaining and 7/3-day alerts. Advancing a cycle only edits the ledger.

**Diagnose.** Choose a profile or Direct to independently test four endpoints. Follow the first failed layer from network, configuration, DNS, TCP, proxy handshake and authentication through tunnel, target TLS and HTTP. A 401 confirms reachability. Check access for 403, wait on 429 and investigate service availability for 5xx. HEAD does not test model usage or WebSocket upgrades. Export locally, review the redacted JSON and copy the Markdown summary.

**Recover.** Compare the read-only snapshots. A stopped local proxy can explain a missing listener. Preview obsolete user keys, tick only those you recognize, and confirm removal. An encrypted recovery record is written first. Open Environment again to roll back a Prepared or Committed record. Select recovery and confirm. Conflict means external changes were skipped, possibly alongside successful changes. Restart applications or sign out and back in. The registry comparison and write are separate operations. Keep the recovery directory under the same Windows account.

**Shortcuts.** Enable in Settings if desired. Ctrl+Alt+Y toggles the window, Ctrl+Alt+Shift+Y toggles the bridge and may disconnect active sessions. YL4002 means the shortcut is unavailable.
