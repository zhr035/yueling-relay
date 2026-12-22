using YueLingRelay.Core;

public sealed class ArchitectureTests
{
    [Fact]
    public void CoreIsPortable()
    {
        foreach (var assembly in new[] { typeof(RouteSnapshot).Assembly, typeof(YueLingRelay.ProxyEngine.LoopbackProxyBridge).Assembly })
        {
            Assert.Equal(".NETCoreApp,Version=v10.0", assembly.GetCustomAttributes(false)
                .OfType<System.Runtime.Versioning.TargetFrameworkAttribute>().Single().FrameworkName);
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a =>
                new[] { "Windows", "Microsoft.Win32.Registry", "Desktop", "ProtectedData", "DPAPI", "Presentation", "WebView2", "WPF", "WinForms" }.Any(n =>
                    a.Name!.Contains(n, StringComparison.OrdinalIgnoreCase)));
        }
    }

    [Fact]
    public void TestsUseIsolatedEnvironment()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "YueLingRelay.slnx")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root.FullName, "tests", "YueLingRelay.Platform.Tests"), "*.cs"))
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotContain("Registry.CurrentUser", text);
            Assert.DoesNotContain("new WindowsEnvironmentInspector()", text);
            Assert.DoesNotContain("TransactionalEnvironmentRepairer.Create(", text);
        }
    }

    [Fact]
    // Static guard against direct source references only. Runtime access and data flow
    // are covered separately by isolated file, canary and RPC tests.
    public void ProductionSourceCannotReferenceAiCredentialFiles()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "YueLingRelay.slnx")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        string src = Path.Combine(root.FullName, "src");
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            if (Path.GetRelativePath(src, file).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")) continue;
            var text = File.ReadAllText(file);
            if (Path.GetFileName(file) == "LocalAiUsageScanner.cs")
                Assert.DoesNotMatch(@"\.\s*GetString\s*\(", text);
            foreach (var name in new[] { "auth.json", ".credentials.json", "oauth_creds.json", "google_accounts.json" })
                Assert.DoesNotContain(name, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ProductionSourceCannotWriteGlobalEnvironment()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "YueLingRelay.slnx")))
            root = root.Parent ?? throw new DirectoryNotFoundException();
        var src = Path.Combine(root.FullName, "src");
        var repairer = Path.Combine(src, "YueLingRelay.Platform.Windows", "TransactionalEnvironmentRepairer.cs");
        var files = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(src, path).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj")).ToList();
        Assert.Contains(repairer, files);
        foreach (string file in files)
        {
            string source = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), @"\s+", "");
            if (file != repairer)
            {
                // Require explicit read-only access, including for keys other than Environment.
                Assert.DoesNotMatch(@"OpenSubKey\((?![^,()]+,(?:writable:)?false\))", source);
                foreach (var forbidden in new[] { ".SetValue(", ".DeleteValue(", ".DeleteSubKey", "writable:true", "RegistryRights.", "RegDelete" })
                    Assert.DoesNotContain(forbidden, source, StringComparison.OrdinalIgnoreCase);
            }
            foreach (string banned in new[] { "EnvironmentVariableTarget.User", "EnvironmentVariableTarget.Machine",
                "SendMessageTimeout", "WM_SETTINGCHANGE", "SetEnvironmentVariable(", "GetProcessesByName(", ".Kill(", "setx", "RegSetValue", "CreateSubKey(", "WaitForExit()", "netsh", "route.exe", "Registry.SetValue(", "WinInet.dll", "WinHttp.dll" })
                Assert.DoesNotContain(banned, source, StringComparison.OrdinalIgnoreCase);
        }
    }
}
