using System.Text.Json;
using System.Windows.Forms;
using YueLingRelay.Core;

namespace YueLingRelay.Desktop;

internal sealed class TrayService : IDisposable
{
    private readonly System.Drawing.Icon icon = new(Shortcut.IconPath, 32, 32);
    private readonly NotifyIcon notify = new();
    private readonly ContextMenuStrip menu = new();

    public void Alert(CageEvent item) => notify.ShowBalloonTip(10000, "YL3020 · Cage Guard",
        $"{item.Reason} · {item.ClosedConnections} tunnels closed / 已切断", ToolTipIcon.Error);

    public TrayService(Action restore, Action exit, Func<BridgeStatus> status, Func<RelaySettings> settings,
        Func<string, Task<string>> send, Func<CageStatus> cage, Func<AppInstallation[]> apps)
    {
        string T(string zh, string en) => settings().UiPreferences.Language == "en-US" ? en : zh;
        async void Run(string method, object parameters)
        {
            try
            {
                var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
                using var response = JsonDocument.Parse(await send(request));
                var root = response.RootElement;
                if (root.TryGetProperty("error", out var error))
                    notify.ShowBalloonTip(5000, "YueLing Relay", T("操作失败 ", "Operation failed ") + error.GetProperty("data"), ToolTipIcon.Error);
                else if (method == "profiles.activate")
                {
                    var result = root.GetProperty("result");
                    var name = result.GetProperty("bridge").GetProperty("activeProfileName");
                    var count = result.GetProperty("switchResult").GetProperty("remainingOldConnections");
                    notify.ShowBalloonTip(3000, "YueLing Relay", $"{name} · {T("旧连接", "Old tunnels")} {count}", ToolTipIcon.Info);
                }
                else if (root.GetProperty("result").TryGetProperty("alreadyRunning", out var running) && running.GetBoolean())
                    notify.ShowBalloonTip(5000, "YueLing Relay", T("应用已运行，可能复用原环境。请保存工作后手动关闭旧窗口。",
                        "Already running. Save work and close the previous window to apply a new environment."), ToolTipIcon.Info);
            }
            catch (OperationCanceledException) { System.Diagnostics.Trace.TraceInformation("Tray action cancelled"); }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("Tray action: {0}", ex.GetType().Name); }
        }
        notify.Icon = icon;
        notify.Text = "月玲灵枢 · YueLing Relay";
        notify.DoubleClick += (_, _) => restore();
        var state = menu.Items.Add("");
        state.Enabled = false;
        var guard = menu.Items.Add("");
        guard.Enabled = false;
        var panic = menu.Items.Add("", null, (_, _) => Run("cage.panicTrip", new { }));
        var reset = menu.Items.Add("", null, (_, _) => Run("cage.resetBreaker", new { acceptNewIp = false }));
        var open = menu.Items.Add("", null, (_, _) => restore());
        var toggle = menu.Items.Add("", null, (_, _) => Run("bridge.toggle", new { enabled = status().Address == null }));
        menu.Items.Add(new ToolStripSeparator());
        var nodes = new ToolStripMenuItem();
        menu.Items.Add(nodes);
        var reconnect = menu.Items.Add("", null, (_, _) => Run("bridge.reconnectOld", new { }));
        string Mode() => !settings().CagePolicy.Enabled && settings().ActiveProfileId == "direct" && settings().Rules.Length == 0 ? "BridgeDirect" : "BridgeProxy";
        var launch = new ToolStripMenuItem();
        menu.Items.Add(launch);
        menu.Items.Add(new ToolStripSeparator());
        var quit = menu.Items.Add("", null, (_, _) => exit());
        menu.Opening += (_, _) =>
        {
            var current = status();
            state.Text = $"{current.Address ?? T("代理桥已停止", "Bridge stopped")} · {current.ActiveProfileName} · {current.ActiveTunnels}";
            nodes.Text = T("切换代理节点", "Switch profile");
            while (nodes.DropDownItems.Count > 0) nodes.DropDownItems[0].Dispose();
            var config = settings();
            foreach (var profile in config.Profiles)
            {
                var item = new ToolStripMenuItem(profile.Name.Replace("&", "&&")) { Checked = config.ActiveProfileId == profile.Id };
                item.Click += (_, _) => Run("profiles.activate", new { id = profile.Id });
                nodes.DropDownItems.Add(item);
            }
            reconnect.Text = T("重连旧连接", "Reconnect old tunnels");
            reconnect.Enabled = current.OldGenerationTunnels > 0;
            open.Text = T("打开月玲灵枢", "Open YueLing Relay");
            toggle.Text = current.Address == null ? T("启动本地代理桥", "Start bridge") : T("停止本地代理桥", "Stop bridge");
            var locked = cage().State == CageState.Tripped;
            guard.Text = T("结界守卫", "Cage Guard") + " · " + (locked ? T("熔断中", "Locked") :
                cage().State == CageState.Clear ? T("正常", "Clear") : cage().State.ToString());
            panic.Text = T("紧急熔断 AI 连接", "Lock AI connections");
            panic.Enabled = !locked;
            reset.Text = T("复检出口并解锁", "Verify and unlock");
            reset.Enabled = locked;
            launch.Text = T("启动 AI 应用", "Launch AI");
            launch.Enabled = !locked;
            while (launch.DropDownItems.Count > 0) launch.DropDownItems[0].Dispose();
            foreach (var app in apps().Where(i => i.IsCli || i.Capabilities.SupportsAliasLaunch || i.Capabilities.SupportsExeLaunch))
            {
                var target = app.AppUserModelId ?? app.Executable;
                var label = (app.DisplayName ?? app.Vendor.ToString()) + " · " + System.IO.Path.GetFileName(app.Executable);
                launch.DropDownItems.Add(label.Replace("&", "&&"), null, (_, _) =>
                    Run(app.IsCli ? "launch.startCli" : "launch.start", new { mode = Mode(), target }));
            }
            launch.DropDownItems.Add(T("重新扫描", "Rescan"), null, (_, _) => Run("discovery.scan", new { }));
            quit.Text = T("彻底退出", "Exit");
        };
        notify.ContextMenuStrip = menu;
        notify.Visible = true;
    }

    public void Dispose()
    {
        notify.Visible = false;
        notify.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}
