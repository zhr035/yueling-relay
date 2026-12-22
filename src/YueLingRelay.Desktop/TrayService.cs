using System.Text.Json;
using System.Windows.Forms;
using YueLingRelay.Core;

namespace YueLingRelay.Desktop;

internal sealed class TrayService : IDisposable
{
    private readonly System.Drawing.Icon icon = new(Shortcut.IconPath, 32, 32);
    private readonly NotifyIcon notify = new();
    private readonly ContextMenuStrip menu = new();

    public TrayService(Action restore, Action exit, Func<BridgeStatus> status, Func<bool> english,
        Func<string, Task<string>> send)
    {
        string T(string zh, string en) => english() ? en : zh;
        async void Run(string method, object parameters)
        {
            try
            {
                var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
                using var response = JsonDocument.Parse(await send(request));
                var root = response.RootElement;
                if (root.TryGetProperty("error", out var error))
                    notify.ShowBalloonTip(5000, "YueLing Relay", T("操作失败 ", "Operation failed ") + error.GetProperty("data"), ToolTipIcon.Error);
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
        var open = menu.Items.Add("", null, (_, _) => restore());
        var toggle = menu.Items.Add("", null, (_, _) => Run("bridge.toggle", new { enabled = status().Address == null }));
        menu.Items.Add(new ToolStripSeparator());
        var app = menu.Items.Add("", null, (_, _) => Run("launch.start", new { mode = "BridgeDirect" }));
        var cli = menu.Items.Add("", null, (_, _) => Run("launch.startCli", new { mode = "BridgeDirect" }));
        menu.Items.Add(new ToolStripSeparator());
        var quit = menu.Items.Add("", null, (_, _) => exit());
        menu.Opening += (_, _) =>
        {
            var current = status();
            state.Text = current.Address == null ? T("代理桥已停止", "Bridge stopped") : $"{current.Address} · {current.ActiveTunnels}";
            open.Text = T("打开月玲灵枢", "Open YueLing Relay");
            toggle.Text = current.Address == null ? T("启动本地代理桥", "Start bridge") : T("停止本地代理桥", "Stop bridge");
            app.Text = T("启动 Codex Desktop · 桥接直连", "Start Codex Desktop · Direct bridge");
            cli.Text = T("启动 Codex CLI · 桥接直连", "Start Codex CLI · Direct bridge");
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
