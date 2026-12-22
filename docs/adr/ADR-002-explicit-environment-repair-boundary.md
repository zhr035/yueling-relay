# ADR-002　显式环境修复的写入边界

2026-12-22 · 已采纳 · Phase 3 · 补充 [ADR-001](ADR-001-architecture-baseline.md)

## 决策

正常启动、切换、扫描、测活、九层诊断和测试不得写入 `HKCU\Environment` 或广播变更。环境覆盖仅作用于子进程。只有用户单独发起的修复事务可清理或恢复当前用户的 `HTTP_PROXY`、`HTTPS_PROXY`、`ALL_PROXY`、`NO_PROXY`，仅支持字符串和可展开字符串。

1. **预览与授权**　预览只读。用户主动勾选并二次确认后，宿主核对所选键和最近一次预览的哈希，消费该预览。回滚须选定原事务并另行确认。启动时不得自动修复或恢复。
2. **先记后写**　用当前用户 DPAPI 加密未展开的原值，连同类型和哈希写入恢复快照（WAL）。先刷盘并替换快照文件，再逐键持久化待写标记。落盘失败时不得继续写注册表。
3. **逐键防覆盖**　清理先比对包含类型的预览哈希，再按 CAS 语义重读并比对原值和类型，匹配才删除。回滚仅处理已标记、无冲突且尚未恢复的项。解密后核对类型与原始哈希，仅在键仍缺失时恢复。已等于原值视作完成，其他值保留并报告冲突。互斥量串行化本应用的操作，无法阻止其他程序在比对与写入之间修改注册表。

## 约束与验证

`ArchitectureTests` 将 `src/` 中的注册表可写访问限制在 `YueLingRelay.Platform.Windows/TransactionalEnvironmentRepairer.cs`。测试用隔离存储模拟事务。修复也不得调用 `Environment.SetEnvironmentVariable(..., User/Machine)`、`setx`、`SendMessageTimeout` 或广播 `WM_SETTINGCHANGE`。用户的 Codex 配置、旧版设置、机器环境与系统网络设置始终只读。
