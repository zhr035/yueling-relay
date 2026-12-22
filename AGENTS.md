# 月玲灵枢 · YueLing Relay

根命名空间为 `YueLingRelay`。应用数据只放在 `%LOCALAPPDATA%\YueLingRelay\`。设计基线见 [ADR-001](docs/adr/ADR-001-architecture-baseline.md)。

## 不可突破的红线

- **R01 零污染**　正常启动、切换、扫描、测活、九层诊断与测试全链路一律禁止写入 `HKCU\Environment` 或广播环境变更。环境覆盖仅限子进程的 `ProcessStartInfo.Environment`。包括 R05 显式修复在内，始终禁止 `Environment.SetEnvironmentVariable(..., User/Machine)`、`setx`、`SendMessageTimeout` 和广播 `WM_SETTINGCHANGE`。不得改动 WinINET、WinHTTP、hosts 或路由表。
- **R02 进程所有权**　禁止按名称批量 Kill Codex、ChatGPT 或其他进程。超时不得清理不属于当前任务的进程。
- **R03 UI 不阻塞**　禁止在 UI 线程同步跑 PowerShell、网络 I/O 和无界 `WaitForExit()`。外部进程并发读取 stdout/stderr，设定可控超时。探测和启动移到后台，退出时取消并等待释放。
- **R04 回环安全**　只绑定 `127.0.0.1:0` 且 `ExclusiveAddressUse = true`。解析地址后防自递归，禁止二次解析绕过校验。CONNECT 只转发字节，禁止解密 HTTPS 或安装根证书。代理密码严禁出现在明文配置、日志、命令行或 UI。管理操作只用经过来源验证的 WebView2 JSON-RPC，禁止开 HTTP 控制端口。
- **R05 只读与可观测性**　禁止静默吞异常。区分预期取消和实际故障，向调用者返回错误或记录脱敏诊断。绝不改动用户 `~/.codex` 或旧版设置。Phase 0 只检查配置文件是否存在。`HKCU\Environment` 默认只读，唯一写入例外是 [ADR-002](docs/adr/ADR-002-explicit-environment-repair-boundary.md) 定义的 Phase 3 独立模块 `TransactionalEnvironmentRepairer`。
  - 仅允许用户主动勾选 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY`、`NO_PROXY` 中的键并二次确认。先将原值用当前用户 DPAPI 加密并落盘 WAL 恢复快照，逐键核验预览哈希、原值和类型，通过 CAS 比对后才能清理。回滚须单独确认，校验原事务快照，只恢复仍缺失的键，冲突跳过并报告。
  - `ArchitectureTests` 强制检查整个 `src/`，仅 `src/YueLingRelay.Platform.Windows/TransactionalEnvironmentRepairer.cs` 可访问可写注册表，其余文件必须零可写访问。测试只用隔离存储模拟写入。
- **R06 构建质量**　保留 `Directory.Build.props` 中的 TreatWarningsAsErrors、Nullable、ImplicitUsings。依赖版本放在 `Directory.Packages.props`，前端提交 pnpm 锁文件。不得提交构建输出、日志、用户数据或二进制发行物。

## 依赖方向

- Core 使用 net10.0，只定义领域、契约和原子路由存储。禁止引用 Windows、WPF 或 WebView2。
- ProxyEngine 使用 net10.0，只依赖 Core。Windows 平台库只依赖 Core。两者互不引用。
- Platform.Windows 与 Desktop 使用 net10.0-windows10.0.19041.0。Desktop 是组合根，装配平台库、代理桥和 WPF 宿主。web 只访问已定义的 RPC，禁止访问文件系统和任意进程。
- EnvProbe 独立编译，仅供测试。测试可以引用被测层，生产代码不得依赖测试。
- MSIX 主入口以注册包清单为准。过滤隐藏节点，优先 App，按主节点查别名，禁止根据进程名或固定文件名推断。

## 验证

在仓库根目录使用 Windows PowerShell 5.1。前置工具为 .NET 10 SDK、Node.js、pnpm、WebView2 Runtime。

```powershell
.\eng\build.ps1
.\eng\test.ps1
```

第二条命令包含第一条的完整构建。调试 UI 可在 web 目录执行 `pnpm dev`，Debug 宿主接受 `--dev-url http://127.0.0.1:5173`。发布前用 Release 复核虚拟主机和实际安装信息。测试须在本地运行，禁止依赖外部代理、真实凭据或关闭用户应用。

## 月玲文案

月玲是俏皮可靠的小龙娘。守护语用短句、第一人称和明确动作，如“月玲只读检查，不改动你的设置。”专业模式直接陈述状态与范围。两种模式保留相同事实、错误码和风险提示。模拟值始终标注为预览，区分未设置、未检测、检测失败。视觉沿用月夜玄紫（#0B0917 / #131024）、紫藤月光（#B896FF / #D9C7FF）与月银（#F3F0FF），健康连接用翡翠青 #4EE2C4，警示用琥珀 #F7B955，浅色用月白紫 #F8F6FC 和深紫字色。
