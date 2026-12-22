using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class LocalProxyScanner
{
    private static readonly Dictionary<int, (ProxyProtocol Protocol, string Hint)> Common = new()
    {
        [7897] = (ProxyProtocol.Http, "Clash Verge / Mihomo"), [7890] = (ProxyProtocol.Http, "Clash"),
        [7891] = (ProxyProtocol.Socks5, "Clash SOCKS"), [10808] = (ProxyProtocol.Socks5, "v2rayN"),
        [10809] = (ProxyProtocol.Http, "v2rayN"), [2080] = (ProxyProtocol.Socks5, "Sing-box / NekoBox"),
        [1080] = (ProxyProtocol.Socks5, "SOCKS5"), [9000] = (ProxyProtocol.Http, "HTTP")
    };

    public static IEnumerable<(string Host, int Port)> SystemEndpoints(string server)
    {
        foreach (var item in server.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string address = item.Split('=').Last().Trim();
            if (!Uri.TryCreate(address.Contains("://") ? address : "http://" + address, UriKind.Absolute, out var uri)
                || uri.Port <= 0) continue;
            if (uri.IdnHost == "localhost") yield return ("127.0.0.1", uri.Port);
            else if (IPAddress.TryParse(uri.IdnHost, out var ip) && IPAddress.IsLoopback(ip))
                yield return (ip.ToString(), uri.Port);
        }
    }

    private static (string Host, int Port)[] Endpoints()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false);
        string server = key?.GetValue("ProxyEnable") is 1 ? key.GetValue("ProxyServer") as string ?? "" : "";
        return Common.Keys.Select(port => ("127.0.0.1", port)).Concat(SystemEndpoints(server).Take(32)).Distinct().ToArray();
    }

    public async Task<Candidate[]> ScanAsync(Profile[] profiles, CancellationToken token,
        int[]? localPorts = null, int timeoutMs = 350)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(2000);
        var ct = deadline.Token;
        (string Host, int Port)[] endpoints = localPorts?.Select(p => ("127.0.0.1", p)).ToArray()
            ?? await Task.Run(Endpoints, ct).WaitAsync(ct);
        var results = await Task.WhenAll(endpoints.Select(async e =>
        {
            var (protocol, hint) = Common.GetValueOrDefault(e.Port, (ProxyProtocol.Http, "Windows"));
            var ms = await TestTcpAsync(e.Host, e.Port, ct, timeoutMs);
            return ms < 0 ? null : new Candidate(e.Host, e.Port, protocol, hint, ms,
                profiles.Any(p => p.Port == e.Port && (p.Host == e.Host ||
                    p.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))));
        })).WaitAsync(ct);
        return results.OfType<Candidate>().ToArray();
    }

    public static async Task<int> TestTcpAsync(string host, int port, CancellationToken token, int timeoutMs = 3000)
    {
        token.ThrowIfCancellationRequested();
        if (timeoutMs <= 0) return -2;
        using var client = IPAddress.TryParse(host, out var address)
            ? new TcpClient(address.AddressFamily) : new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(timeoutMs);
        var watch = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(host, port, timeout.Token).AsTask().WaitAsync(timeout.Token);
            return (int)watch.ElapsedMilliseconds;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return -2; }
        catch (SocketException) { return -1; }
    }
}
