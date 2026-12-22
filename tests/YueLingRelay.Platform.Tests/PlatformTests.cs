using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Xunit.Abstractions;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;

public sealed class PlatformTests(ITestOutputHelper output)
{
    private static byte[] RegistrySnapshot()
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", false);
        return JsonSerializer.SerializeToUtf8Bytes(key?.GetValueNames().Order().Select(name => new
        {
            name, kind = key.GetValueKind(name), value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
        }));
    }

    [Theory]
    [InlineData(LaunchMode.CleanLaunch)]
    [InlineData(LaunchMode.BridgeProxy)]
    [InlineData(LaunchMode.BridgeDirect)]
    public async Task EnvironmentProbe(LaunchMode mode)
    {
        var inspector = new WindowsEnvironmentInspector();
        var registry = RegistrySnapshot();
        var before = await inspector.InspectAsync();
        var parent = Environment.GetEnvironmentVariables();
        var bin = new DirectoryInfo(AppContext.BaseDirectory);
        string exe = Path.GetFullPath(Path.Combine(bin.FullName, "../../../../../tools/YueLingRelay.EnvProbe/bin",
            bin.Parent!.Name, "net10.0", "YueLingRelay.EnvProbe.exe"));
        var result = await new ChildProcessLauncher().LaunchAsync(new(exe, mode,
            new IPEndPoint(IPAddress.Loopback, 54321), TimeSpan.FromSeconds(10), true));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        using var json = JsonDocument.Parse(result.Stdout);
        var data = json.RootElement;
        Assert.Equal(result.Pid, data.GetProperty("PID").GetInt32());
        Assert.NotEqual(Environment.ProcessId, result.Pid);
        foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" })
            Assert.Equal(mode == LaunchMode.CleanLaunch ? null :
                key == "NO_PROXY" ? "localhost,127.0.0.1,::1" : "http://127.0.0.1:54321", data.GetProperty(key).GetString());

        var after = await inspector.InspectAsync();
        Assert.Equal(before.Process, after.Process);
        Assert.Equal(before.User, after.User);
        Assert.True(registry.SequenceEqual(RegistrySnapshot()), "Registry changed");
        var current = Environment.GetEnvironmentVariables();
        Assert.True(parent.Count == current.Count && parent.Keys.Cast<string>().All(k => Equals(parent[k], current[k])),
            "Parent environment changed");
    }

    [Fact]
    public void SelectMainEntryAndFamilyAlias()
    {
        const string xml = """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                xmlns:uap="urn:uap" xmlns:uap3="urn:uap3" xmlns:desktop="urn:desktop">
              <Applications>
                <Application Id="CodexChromeNativeHost" Executable="extension-host.exe">
                  <uap:VisualElements AppListEntry="none"/><desktop:ExecutionAlias Alias="host.exe"/>
                </Application>
                <Application Id="CodexCoreCommandRunner" Executable="runner.exe"><uap:VisualElements AppListEntry="none"/></Application>
                <Application Id="Skydive" Executable="app/ChatGPT.exe"><desktop:ExecutionAlias Alias="skydive.exe"/></Application>
                <Application Id="App" Executable="app/ChatGPT.exe" EntryPoint="Windows.FullTrustApplication">
                  <Extensions><uap3:Extension Category="windows.appExecutionAlias"><uap3:AppExecutionAlias>
                    <desktop:ExecutionAlias Alias="chatgpt-desktop.exe"/>
                  </uap3:AppExecutionAlias></uap3:Extension></Extensions>
                </Application>
              </Applications>
            </Package>
            """;
        const string family = "OpenAI.Codex_2p2nqsd0c76g0";
        var tmp = Directory.CreateTempSubdirectory();
        try
        {
            var alias = Path.Combine(tmp.CreateSubdirectory(family).FullName, "chatgpt-desktop.exe");
            File.WriteAllText(alias, "");
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            var app = MsixCodexInstallationProvider.Parse(stream, family, "26.1215.9514.0", tmp.FullName, InstallationKind.MsixStore);
            Assert.Equal(family + "!App", app.AppUserModelId);
            Assert.Equal("app/ChatGPT.exe", app.Executable);
            Assert.Equal("chatgpt-desktop.exe", app.ExecutionAlias);
            Assert.Equal(alias, app.AliasPath);
            Assert.True(app.Capabilities.SupportsAliasLaunch);
        }
        finally { tmp.Delete(true); }
    }

    [Fact]
    public void RejectHiddenApplicationsEvenIfNamedApp()
    {
        const string xml = """
            <Package><Applications>
              <Application Id="App" Executable="hidden.exe"><VisualElements AppListEntry="none"/></Application>
            </Applications></Package>
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        Assert.Throws<InvalidDataException>(() => MsixCodexInstallationProvider.Parse(stream, "Family",
            "1.0", Path.GetTempPath(), InstallationKind.MsixOffline));
    }

    [Fact]
    public async Task ReadOnlyLocalDiscovery()
    {
        var scan = await new InstallationDiscovery().ScanAsync();
        output.WriteLine(JsonSerializer.Serialize(scan, new JsonSerializerOptions
            { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        Assert.All(scan.Installations, app => Assert.NotEmpty(app.Executable));
    }
}
