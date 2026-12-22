# 月玲灵枢 0.3 · Phase 1

本阶段沿用 [ADR-001](adr/ADR-001-architecture-baseline.md) 的进程边界与 Direct 转发器。新增 CLI 启动例外，仅由宿主在独立 Windows PowerShell 中调用已发现的本机 codex.cmd 或 codex.exe。codex.ps1 仅展示。网页不能传入命令、参数列表或 PowerShell 脚本。

## 构建与验收

在仓库根目录运行 Windows PowerShell 5.1。替换原图后执行 `.\eng\prepare-assets.ps1`，再执行 `.\eng\test.ps1`。原图为像素立绘，头像裁切针对该图的头部坐标。图标包含 16、24、32、48、64、256 像素的 PNG 帧。

启动 Release 宿主后默认不监听。启动桥、关闭到托盘、再次运行可验证原窗口恢复和端口不变。完全退出使用托盘菜单。浏览器预览只模拟内存数据。测试启动环境请使用 EnvProbe，避免触发真实用户应用。

## 数据与权限

- `%LOCALAPPDATA%\YueLingRelay\config\settings.json` 使用 schemaVersion 1。首次变更时创建，写入前校验模型，同目录刷盘并原子替换。上一版保存在 settings.json.bak。无效文件隔离至 settings.corrupt-时间戳.json，返回 YL4001、隔离路径和恢复状态。无有效备份时仅在内存使用默认值。
- direct 内置只读，删除当前用户节点将重新选择 direct。上游选择只记录偏好。BridgeDirect 使用直连桥。BridgeProxy 选中非直连节点时拒绝启动并返回 YL3002。CleanLaunch 移除四项代理变量，FollowDefault 继承调用进程的环境。
- 本机扫描只连接回环地址，协议和客户端为建议值。TCP 测试的负值 -1 表示连接失败，-2 表示超时。HKCU 写入次数仅表示本应用的零写入约束，哈希对照以本次页面首次检查为准。
- 旧版仅预览两个固定路径。ProxyUrl 优先，冲突会标记 conflict。仅导入已预览的值，丢弃认证信息。缺失的自定义 EXE 会显示入口不可用。长路径使用系统提供的短路径别名，卷禁用短文件名且路径超过系统启动限制时可能无法启动。
- 桌面快捷方式指向当前运行的安装位置。移动目录后需重新创建。

## JSON-RPC 2.0

仅接收可信 WebView2 来源。UTF-8 请求上限 262144 字节。正整数 id，命名参数，拒绝重复键及未知字段。无参方法可省略 params 或传空对象。配置变更返回 settings 和 warning。前端类型见 web/src/rpc.ts。

| 方法 | 参数 | 结果 |
| --- | --- | --- |
| system.getBootstrap | 无 | app、bridge、config |
| settings.get / settings.update | 无 / theme、language、personaMode、minimizeToTrayOnClose | 配置 |
| profiles.list / profiles.save | 无 / id、name、protocol、host、port、notes | 列表 / 配置 |
| profiles.delete / profiles.activate / profiles.testTcp | id | 配置 / 配置 / latencyMs |
| profiles.scanLocal | 无 | 回环候选列表 |
| legacy.preview / legacy.import | 无 / source | 预览列表 / 配置 |
| discovery.scan / discovery.pickExecutable | 无 | 安装信息 / path，取消时为空 |
| discovery.addCustom / discovery.removeCustom | path | 配置，添加仅接受最近一次原生选择 |
| bridge.status / bridge.toggle | 无 / enabled | 桥状态 |
| launch.start / launch.startCli | mode、可选 target，CLI 可选 workingDirectory | pid、alreadyRunning |
| env.inspect | 无 | process、user、hkcuWrites |
| launch.createShortcut / shell.openConfigDir / window.hideToTray | 无 | 成功时为 true |

target 使用已发现的 AppUserModelId 或完整可执行文件路径。省略时桌面只选择就绪的注册包入口，CLI 选择第一个支持的入口。YL3003 表示无可用入口，YL3004 表示超时。
