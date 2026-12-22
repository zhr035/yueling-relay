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

    public static ProcessStartInfo Build(string path, LaunchMode mode, IPEndPoint? bridge = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var info = new ProcessStartInfo(path) { UseShellExecute = false };
        if (mode == LaunchMode.FollowDefault) return info;
        foreach (string key in info.Environment.Keys.Where(k => Keys.Contains(k, StringComparer.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);

        if (mode is LaunchMode.BridgeDirect or LaunchMode.BridgeProxy)
        {
            if (bridge == null || !bridge.Address.Equals(IPAddress.Loopback) || bridge.Port == 0)
                throw new ArgumentException("Expected an IPv4 loopback bridge");
            foreach (var key in Keys[..3]) info.Environment[key] = $"http://{bridge}";
            info.Environment["NO_PROXY"] = "localhost,127.0.0.1,::1";
        }
        return info;
    }
}

public sealed class WindowsEnvironmentInspector : IEnvironmentInspector
{
    public Task<EnvironmentSnapshot> InspectAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var user = Registry.CurrentUser.OpenSubKey("Environment", writable: false);
        var keys = ChildEnvironmentBuilder.Keys;
        return new EnvironmentSnapshot(
            keys.Select(key => State(key, Environment.GetEnvironmentVariable(key))).ToArray(),
            keys.Select(key => State(key, user?.GetValue(key, null, RegistryValueOptions.DoNotExpandEnvironmentNames))).ToArray());
    }, cancellationToken);

    private static ProxyKeyState State(string key, object? value)
    {
        if (value == null) return new(key, false, null);
        var bytes = Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(value));
        return new(key, true, Convert.ToHexString(SHA256.HashData(bytes)));
    }
}
