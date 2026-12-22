using YueLingRelay.Core;

public sealed class ArchitectureTests
{
    [Fact]
    public void CoreIsPortable()
    {
        foreach (var assembly in new[] { typeof(RouteSnapshot).Assembly, typeof(YueLingRelay.ProxyEngine.LoopbackProxyBridge).Assembly })
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a =>
                new[] { "Windows", "ProtectedData", "DPAPI", "Presentation", "WebView2", "WPF", "WinForms" }.Any(n =>
                    a.Name!.Contains(n, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ProductionSourceCannotWriteGlobalEnvironment()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "YueLingRelay.slnx")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")).ToList();
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            string source = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), @"\s+", "");
            foreach (string banned in new[] { "EnvironmentVariableTarget.User", "EnvironmentVariableTarget.Machine",
                "SendMessageTimeout", "WM_SETTINGCHANGE", "SetEnvironmentVariable(", "GetProcessesByName(", ".Kill(", "setx", "RegSetValue", "CreateSubKey(", "WaitForExit()", "netsh", "route.exe", "Registry.SetValue(", ".SetValue(", "WinInet.dll", "WinHttp.dll" })
                Assert.DoesNotContain(banned, source, StringComparison.OrdinalIgnoreCase);
        }
    }
}
