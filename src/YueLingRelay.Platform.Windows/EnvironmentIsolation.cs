using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public static class ChildEnvironmentBuilder
{
    internal static readonly string[] Keys = ["HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY"];

    public static ProcessStartInfo Build(string path, LaunchMode mode, IPEndPoint? bridge = null,
        ILocalProxyGrant? grant = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        if (grant != null && mode is not (LaunchMode.BridgeDirect or LaunchMode.BridgeProxy))
            throw new ProxyException(ErrorCode.YL3024);
        if (mode == LaunchMode.FollowDefault) return info;
        foreach (string key in info.Environment.Keys.Where(k => Keys.Contains(k, StringComparer.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);

        if (mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy)
        {
            if (bridge == null || !bridge.Address.Equals(IPAddress.Loopback) || bridge.Port == 0)
                throw new ArgumentException("Expected an IPv4 loopback bridge");
            var url = grant?.TakeProxyUrl(bridge) ?? $"http://{bridge}";
            foreach (var key in Keys[..3]) info.Environment[key] = url;
            info.Environment["NO_PROXY"] = "localhost,127.0.0.1,::1";
        }
        return info;
    }
}

public sealed class WindowsEnvironmentInspector(IUserEnvironmentStore? backend = null) : IEnvironmentInspector
{
    public Task<EnvironmentSnapshot> InspectAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var store = backend ?? new RegistryEnvironmentBackend();
        var keys = ChildEnvironmentBuilder.Keys;
        var process = keys.Select(key => State(key, Environment.GetEnvironmentVariable(key))).ToArray();
        var user = keys.Select(key => State(key, store.Read(key)?.Value)).ToArray();
        List<EnvironmentFinding> findings = [];
        if (backend == null)
        {
            var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            using var machine = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", false);
            using var inet = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", false);
            foreach (var name in keys)
            {
                string? first = store.Read(name)?.Value;
                string? second = machine?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                bool differs = first != null && second != null && first != second;
                findings.Add(new("HKCU", name, Inspect(first, listeners, name == "NO_PROXY"), differs));
                findings.Add(new("HKLM", name, Inspect(second, listeners, name == "NO_PROXY"), differs));
            }
            string? server = inet?.GetValue("ProxyEnable") is 1 ? inet.GetValue("ProxyServer") as string : null;
            foreach (var value in server?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? [""])
            {
                var address = value.Split('=', 2)[^1];
                var userProxy = store.Read("HTTPS_PROXY")?.Value ?? store.Read("HTTP_PROXY")?.Value;
                findings.Add(new("WinINET", "ProxyServer", Inspect(address, listeners),
                    userProxy != null && address.Length > 0 && !userProxy.EndsWith(address, StringComparison.OrdinalIgnoreCase)));
            }
        }
        return new EnvironmentSnapshot(process, user, Findings: [.. findings]);
    }, cancellationToken);

    public static string Inspect(string? value, IPEndPoint[] listeners, bool exclusions = false)
    {
        if (string.IsNullOrEmpty(value)) return "Unset";
        if (exclusions) return "Present";
        if (!Uri.TryCreate(value.Contains("://") ? value : "http://" + value, UriKind.Absolute, out var uri)) return "Unknown";
        if (!uri.IsLoopback) return "Present";
        return listeners.Any(ep => ep.Port == uri.Port && (IPAddress.IsLoopback(ep.Address) ||
            ep.Address.Equals(IPAddress.Any) || ep.Address.Equals(IPAddress.IPv6Any))) ? "Listening" : "NoListener";
    }

    private static ProxyKeyState State(string key, object? value)
    {
        if (value == null) return new(key, false, null);
        var bytes = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(value));
        return new(key, true, Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
