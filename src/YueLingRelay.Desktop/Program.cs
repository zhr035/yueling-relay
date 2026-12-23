using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

namespace YueLingRelay.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var instance = @"Local\YueLingRelay.Desktop" + (args.Contains("--isolated") ? ".Isolated" : "");
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, instance + ".Activate");
        using var single = new Mutex(true, instance + ".SingleInstance", out bool first);
        if (!first) { activate.Set(); return; }
        var app = new Application();
        RelayWindow window;
        try { window = new RelayWindow(args); }
        catch (ProxyException ex) when (ex.Code == ErrorCode.YL4102)
        {
            single.ReleaseMutex();
            MessageBox.Show("YL4102 · 无法确认本机应用数据目录。请检查 LocalAppData 路径。", "YueLing Relay");
            return;
        }
        var wait = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => app.Dispatcher.InvokeAsync(window.Restore), null, Timeout.Infinite, false);
        try { app.Run(window); }
        finally { wait.Unregister(null); single.ReleaseMutex(); }
    }
}

public sealed class RelayWindow : Window, IDesktopActions
{
    private const string Host = "app.yuelingrelay.local";
    private readonly WebView2 view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(11, 9, 23) };
    private readonly LoopbackProxyBridge proxy;
    private readonly string dataRoot;
    private IDisposable? webViewDirectory;
    private readonly WindowsSystemEventSource systemEvents = new();
    private readonly AppBridgePool pool;
    private readonly CancellationTokenSource closing = new();
    private readonly HostBridge rpc;
    private readonly CageSentinel cage;
    private readonly Uri page = new($"https://{Host}/index.html");
    private bool drained;
    private bool exiting;
    private volatile bool updateLaunched;
    private TrayService? tray;
    private HotkeyService? hotkeys;

    private async void ToggleBridge()
    {
        if (closing.IsCancellationRequested) return;
        try
        {
            var json = await SendAsync(System.Text.Json.JsonSerializer.Serialize(new
                { jsonrpc = "2.0", id = 1, method = "bridge.toggle", @params = new { enabled = proxy.Status.Address == null } }));
            using var reply = System.Text.Json.JsonDocument.Parse(json);
            if (reply.RootElement.TryGetProperty("error", out var error))
                System.Diagnostics.Trace.TraceWarning("Hotkey: {0}", error.GetProperty("data"));
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { /* shutdown */ }
        catch (Exception e) { System.Diagnostics.Trace.TraceError("Hotkey: {0}", e.GetType().Name); }
    }
    private readonly HashSet<Task> pending = [];

    public void Restore()
    {
        if (closing.IsCancellationRequested) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public Task<string?> PickAsync(CancellationToken token) => Dispatcher.InvokeAsync(() =>
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Application (*.exe)|*.exe", CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }, System.Windows.Threading.DispatcherPriority.Normal, token).Task;

    public Task<string?> PickSaveJsonAsync(string suggestedFileName, CancellationToken token) => Dispatcher.InvokeAsync(() =>
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json", DefaultExt = ".json", FileName = suggestedFileName, OverwritePrompt = true
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }, System.Windows.Threading.DispatcherPriority.Normal, token).Task;

    public Task<string?> PickOpenJsonAsync(CancellationToken token) => Dispatcher.InvokeAsync(() =>
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json", CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }, System.Windows.Threading.DispatcherPriority.Normal, token).Task;

    public Task HideAsync(CancellationToken token) =>
        Dispatcher.InvokeAsync(Hide, System.Windows.Threading.DispatcherPriority.Normal, token).Task;

    public void CreateShortcut() => Shortcut.Create();
    public void OpenFolder(string path)
    {
        using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = false, ArgumentList = { path } });
    }

    private async Task<string> SendAsync(string message)
    {
        var task = rpc.DispatchAsync(message, closing.Token);
        pending.Add(task);
        try { return await task; }
        finally { pending.Remove(task); }
    }

    public RelayWindow(string[] args)
    {
        Title = "月玲灵枢 · YueLing Relay";
        Width = Math.Min(1160, SystemParameters.WorkArea.Width);
        Height = Math.Min(810, SystemParameters.WorkArea.Height);
        MinWidth = 760;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(11, 9, 23));
        Content = view;
        dataRoot = AppDataRootResolver.DataRoot(args.Contains("--isolated"));
        var credentials = new DpapiCredentialStore(Path.Combine(dataRoot, "secrets"));
        var settingsStore = new AtomicSettingsStore(Path.Combine(dataRoot, "config"));
        var connector = new CompositeUpstreamConnector(new ConfiguredCredentials(settingsStore, credentials));
        pool = new(connector, events: systemEvents);
        proxy = pool.GlobalBridge;
        cage = pool.GlobalCage;
        pool.Alert += item =>
        {
            System.Diagnostics.Trace.TraceWarning("YL3020 {0} closed={1}", item.Reason, item.ClosedConnections);
            Dispatcher.InvokeAsync(() => OnAlert(item));
        };
        rpc = new(proxy, new InstallationDiscovery(), new WindowsEnvironmentInspector(), settingsStore,
            this, credentials: credentials, tester: new UpstreamHandshakeTester(connector), root: dataRoot,
            pool: pool, purity: new(connector), onUpdateLaunched: () => updateLaunched = true,
            repairer: TransactionalEnvironmentRepairer.Create(dataRoot),
            applyHotkeys: keys => Dispatcher.InvokeAsync(() => hotkeys!.Apply(keys)).Task);
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(Shortcut.IconPath));
#if DEBUG
        int dev = Array.IndexOf(args, "--dev-url");
        if (dev >= 0 && dev + 1 < args.Length && Uri.TryCreate(args[dev + 1], UriKind.Absolute, out var url)
            && url.Scheme is "http" or "https" && url.Host is "127.0.0.1" or "localhost" or "[::1]" && url.UserInfo.Length == 0)
            page = url;
#endif
        Loaded += Initialize;
        Closing += Shutdown;
    }

    private async void OnAlert(CageEvent item)
    {
        if (closing.IsCancellationRequested) return;
        var log = Task.Run(() => new RedactingLogStore(Path.Combine(dataRoot, "logs"))
            .Append($"YL3020 {item.Reason} closed={item.ClosedConnections}"));
        pending.Add(log);
        try { tray?.Alert(item); await log; }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Cage alert: {0}", ex.GetType().Name); }
        finally { pending.Remove(log); }
    }

    private bool Trusted(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == page.Scheme && uri.Authority == page.Authority && uri.UserInfo.Length == 0;

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        try
        {
            var settings = (await rpc.Store.GetAsync(closing.Token)).Settings;
            if (closing.IsCancellationRequested) return;
            await pool.SyncSettingsAsync(settings, SwitchMode.Graceful, closing.Token);
            if (settings.UpdatePreferences.AutoCheckOnStartup) CheckForUpdate();
            hotkeys = new((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(this),
                () => { if (IsVisible && WindowState != WindowState.Minimized) Hide(); else Restore(); }, ToggleBridge);
            try { hotkeys.Apply(settings.Hotkeys); }
            catch (Exception e) when (e is ProxyException or ArgumentException)
            {
                rpc.HotkeyConflict = true;
                System.Diagnostics.Trace.TraceWarning("YL4002");
            }
            tray = new TrayService(Restore, () => { exiting = true; Close(); }, () => proxy.Status,
                () => rpc.Store.Current, SendAsync, () => cage.Status, () => rpc.Discovered,
                () => pool.AnyTripped, () => pool.GetCombinedConnectionsSnapshot().OldGenerationCount);
            var data = Path.Combine(dataRoot, "WebView2");
            var pin = await Task.Run(() => AppDataRootResolver.PinDirectory(data), closing.Token);
            if (closing.IsCancellationRequested) { pin.Dispose(); return; }
            webViewDirectory = pin;
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            if (closing.IsCancellationRequested) return;
            await view.EnsureCoreWebView2Async(environment);
            if (closing.IsCancellationRequested) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
#endif
            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                CoreWebView2HostResourceAccessKind.DenyCors);
            core.NavigationStarting += (_, e) => e.Cancel = !Trusted(e.Uri);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += Message;
            view.Source = page;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("WebView2 init: {0}", ex.GetType().Name);
            if (!closing.IsCancellationRequested)
                MessageBox.Show(this, ex is ProxyException { Code: ErrorCode.YL4102 }
                    ? "YL4102 · 应用数据路径不安全。请检查目录联接和文件链接。"
                    : $"WebView2 初始化失败 ({ex.GetType().Name})", Title);
        }
    }

    private async void CheckForUpdate()
    {
        try
        {
            var reply = await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"updates.check","params":{}}""");
            using var json = System.Text.Json.JsonDocument.Parse(reply);
            if (!json.RootElement.TryGetProperty("result", out var result) ||
                result.GetProperty("error").ValueKind != System.Text.Json.JsonValueKind.Null)
                System.Diagnostics.Trace.TraceWarning("Startup update check failed");
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { /* shutdown */ }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Startup update: {0}", ex.GetType().Name); }
    }

    private async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Trusted(e.Source) || closing.IsCancellationRequested) return;
        try
        {
            var json = await SendAsync(e.WebMessageAsJson);
            if (!closing.IsCancellationRequested && Trusted(view.CoreWebView2.Source))
                view.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { /* shutdown */ }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("WebView2 RPC: {0}", ex.GetType().Name); }
        finally
        {
            if (updateLaunched && !closing.IsCancellationRequested)
            {
                exiting = true;
                Close();
            }
        }
    }

    private async void Shutdown(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (drained) return;
        e.Cancel = true;
        if (closing.IsCancellationRequested) return;
        if (!exiting && rpc.Store.Current.UiPreferences.MinimizeToTrayOnClose) { Hide(); return; }
        int activeCount = pool.GetCombinedConnectionsSnapshot().ActiveCount;
        ManagedClientDependency[] dependentClients = [];
        if (!updateLaunched)
        {
            bool inspectFailed = false;
            try
            {
                using var inspect = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                dependentClients = await rpc.GetRunningDependentClientsAsync(inspect.Token);
            }
            catch (Exception ex)
            {
                inspectFailed = true;
                System.Diagnostics.Trace.TraceWarning("Shutdown client check: {0}", ex.GetType().Name);
            }
            var lang = rpc.Store.Current.UiPreferences.Language;
            var prompt = ManagedProcessTracker.EvaluateExitPrompt(activeCount, dependentClients, lang);
            if (!prompt.ShouldPrompt && inspectFailed && rpc.HasTrackedBridgeLaunches)
                prompt = new(true, lang == "en-US"
                    ? "Unable to verify whether managed AI clients launched from Relay are still running. Exiting will close all Relay listener ports and will not close your apps automatically.\n\nExit YueLing Relay anyway?"
                    : "无法确认由月玲启动的受管 AI 客户端是否仍在运行。退出将关闭所有月玲监听端口，且不会自动关闭你的应用。\n\n确定仍要彻底退出月玲灵枢吗？");
            if (prompt.ShouldPrompt && MessageBox.Show(this, prompt.Message, Title,
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            { exiting = false; return; }
        }
        try
        {
            await Task.Run(() => new RedactingLogStore(Path.Combine(dataRoot, "logs"))
                .Append($"host.shutdown releasingPool activeTunnels={activeCount} dependentClients={dependentClients.Length}"))
                .WaitAsync(TimeSpan.FromSeconds(1));
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Shutdown log: {0}", ex.GetType().Name); }
        tray?.Dispose();
        closing.Cancel();
        await Task.Yield();
        try { await Task.WhenAll(pending.ToArray()); }
        catch (OperationCanceledException) when (closing.IsCancellationRequested) { /* shutdown */ }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("RPC shutdown: {0}", ex.GetType().Name); }
        try { await rpc.StopUpdatesAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Update stop: {0}", ex.GetType().Name); }
        try { await pool.DisposeAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Bridge stop: {0}", ex.GetType().Name); }
        finally { systemEvents.Dispose(); }
        hotkeys?.Dispose();
        view.Dispose();
        webViewDirectory?.Dispose();
        drained = true;
        Close();
    }
}
