# ADR-001　月玲灵枢架构基线

2026-12-22 · 已采纳 · Phase 0

## 目标

让 Codex 的代理选择限定在目标子进程，同时提供可验证的 Windows 发现、环境检查和本地直连能力。旧版设置、Codex 配置和已有代理环境都属于用户。

## 决策

1. 采用方案 B。Core 和 ProxyEngine 运行在 net10.0。Platform.Windows 使用 WinRT PackageManager 做当前用户注册包查询，Desktop 在同一进程组合 WPF、WebView2 和代理桥。两个 Windows 项目最低目标版本为 Windows 10 19041。
2. React 19、TypeScript、Tailwind CSS 和 Vite 构建到 web/dist。MSBuild 将其复制到 wwwroot。生产入口是 `https://app.yuelingrelay.local/index.html`，通过 DenyCors 虚拟映射提供。只允许同源导航和消息，禁用弹窗及原生对象。Debug 可选择回环 Vite 开发地址。WebView2 用户数据存放在 `%LOCALAPPDATA%\YueLingRelay\WebView2`。
3. JSON-RPC 2.0 使用正整数请求 ID 和命名参数。通过 WebMessageReceived / PostWebMessageAsJson 通信，无管理监听器。错误对象保留 JSON-RPC 数值码，data 携带 YL 错误码。浏览器模式只在内存模拟。
4. 启动默认不监听。用户开启后在 127.0.0.1 独占动态端口。每条连接读取一次不可变路由快照，已经建立的隧道沿用原选择。Direct 解析一次 DNS 并检查全部返回地址。Phase 0 只实现 Direct，其他路由失败关闭。Phase 2 可以通过 IUpstreamConnector 增加认证及上游协商，仍须校验实际连接目标和凭据边界。
5. 每个 HTTP/1.1 请求头最多 16 KiB。握手超时 15 秒，最多并发处理 256 条连接。CONNECT 处理括号 IPv6、预读数据、双向转发及发送半关闭。普通 HTTP 只支持单次绝对 URI 请求和固定长度正文，重写 Host、移除代理授权、要求上游关闭连接。拒绝 Transfer-Encoding、重复 Content-Length 和协议升级。停桥取消存量连接。
6. FollowDefault 继承调用进程。CleanLaunch 清除四个代理变量。BridgeDirect 和 BridgeProxy 仅对子进程设置三个代理为 HTTP 回环桥，NO_PROXY 为 localhost、127.0.0.1、::1。启动模式选择环境，路由选择出站策略。新进程的环境不能证明已运行的单实例应用切换了路由。
7. HKCU 与进程代理键分开读取，仅展示存在性及快照变化。零写入约束适用于常规链路，写入次数不统计其他程序的写入。Phase 3 独立显式修复的唯一例外见 [ADR-002](ADR-002-explicit-environment-repair-boundary.md)。每次重新加载页面后以首次检查为基线。MSIX 别名就绪只表示清单和实际路径均存在。CLI 脚本只列出，不用 Shell 执行。

## RPC 契约

| 方法 | 参数 | 结果 |
| --- | --- | --- |
| system.getBootstrap | 无 | 应用名称和桥状态 |
| discovery.scan | 无 | 安装项、CLI 与旧版配置存在性 |
| bridge.status | 无 | 地址、活跃数、累计数和最近连接摘要 |
| bridge.toggle | enabled 布尔值 | 幂等设置后的状态 |
| env.inspect | 无 | 两组代理键存在性、哈希及应用写入次数 |

## 验收与限制

运行 `eng/test.ps1`。TLS 测试仅在本机生成短期自签名证书，在测试客户端固定匹配证书，绝不导入根信任。探针读取隔离环境，前后核对父进程和用户注册表。发布前手工确认扫描、桥启停、双风格与预览标签。强制终止进程、自动迁移、系统代理设置、上游认证、自动接管现有桌面实例均不在此阶段。
