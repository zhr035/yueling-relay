using System.Text.Json;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed class RpcTests
{
    [Theory]
    [InlineData("bridge.toggle", "{}", "YL1001")]
    [InlineData("bridge.toggle", "{\"enabled\":\"true\"}", "YL1001")]
    [InlineData("bridge.toggle", "{\"enabled\":true,\"port\":8000}", "YL1001")]
    [InlineData("other.command", "{}", "YL1002")]
    public async Task InvalidMethodsAndParametersNeverStartListener(string method, string parameter, string error)
    {
        await using var bridge = new LoopbackProxyBridge();
        var host = new HostBridge(bridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            new AtomicSettingsStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
        string request = $$$"""{"jsonrpc":"2.0","id":42,"method":"{{{method}}}","params":{{{parameter}}}}""";
        using var response = JsonDocument.Parse(await host.DispatchAsync(request, default));
        var root = response.RootElement;
        Assert.Equal(42, root.GetProperty("id").GetInt32());
        Assert.Equal(error, root.GetProperty("error").GetProperty("data").GetString());
        Assert.False(root.TryGetProperty("result", out _));
        Assert.Null(bridge.Status.Address);
    }
}
