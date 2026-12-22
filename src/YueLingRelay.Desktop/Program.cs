using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

namespace YueLingRelay.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var app = new Application();
        var window = new RelayWindow(args);
        app.Run(window);
    }
}

public sealed class RelayWindow : Window
{
    private const string Host = "app.yuelingrelay.local";
    private readonly WebView2 view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(7, 14, 25) };
    private readonly LoopbackProxyBridge proxy = new();
    private readonly CancellationTokenSource closing = new();
    private readonly HostBridge rpc;
    private readonly Uri page = new($"https://{Host}/index.html");
    private bool drained;

    public RelayWindow(string[] args)
    {
        Title = "月玲灵枢 · YueLing Relay";
        Width = 1160;
        Height = 810;
        MinWidth = 760;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(7, 14, 25));
        Content = view;
        rpc = new(proxy, new InstallationDiscovery(), new WindowsEnvironmentInspector());
#if DEBUG
        int dev = Array.IndexOf(args, "--dev-url");
        if (dev >= 0 && dev + 1 < args.Length && Uri.TryCreate(args[dev + 1], UriKind.Absolute, out var url)
            && url.Scheme is "http" or "https" && url.Host is "127.0.0.1" or "localhost" or "[::1]" && url.UserInfo.Length == 0)
            page = url;
#endif
        Loaded += Initialize;
        Closing += Shutdown;
    }

    private bool Trusted(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == page.Scheme && uri.Authority == page.Authority && uri.UserInfo.Length == 0;

    private async void Initialize(object sender, RoutedEventArgs args)
    {
        try
        {
            var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YueLingRelay", "WebView2");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            if (closing.IsCancellationRequested) return;
            await view.EnsureCoreWebView2Async(environment);
            if (closing.IsCancellationRequested) return;
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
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
                MessageBox.Show(this, $"WebView2 初始化失败 ({ex.GetType().Name})", Title);
        }
    }

    private async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Trusted(e.Source) || closing.IsCancellationRequested) return;
        try
        {
            var json = await rpc.DispatchAsync(e.WebMessageAsJson, closing.Token);
            if (!closing.IsCancellationRequested && Trusted(view.CoreWebView2.Source))
                view.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("WebView2 RPC: {0}", ex.GetType().Name); }
    }

    private async void Shutdown(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (drained) return;
        e.Cancel = true;
        if (closing.IsCancellationRequested) return;
        closing.Cancel();
        await Task.Yield();
        try { await proxy.DisposeAsync(); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceError("Bridge stop: {0}", ex.GetType().Name); }
        view.Dispose();
        drained = true;
        Close();
    }
}
