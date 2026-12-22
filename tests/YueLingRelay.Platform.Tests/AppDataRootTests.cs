using System.Diagnostics;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;
using YueLingRelay.Platform.Windows;

public sealed class AppDataRootTests : IDisposable
{
    private readonly DirectoryInfo temp = Directory.CreateTempSubdirectory("YL-P26-");
    private readonly List<string> junctions = [];

    public void Dispose()
    {
        foreach (var link in junctions.AsEnumerable().Reverse()) Directory.Delete(link);
        temp.Delete(true);
    }

    private async Task<string> Junction(string path, string target)
    {
        Directory.CreateDirectory(target);
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/d /c mklink /J \"{path}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode == 0) junctions.Add(path);
        Assert.True(process.ExitCode == 0, await output + await error);
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
        return path;
    }

    [Fact]
    public async Task MigratedUserDirectoryIsResolvedOnceAndRawAliasIsStillUnsafe()
    {
        var physical = temp.CreateSubdirectory("physicalUser");
        var local = physical.CreateSubdirectory(@"AppData\Local");
        var alias = await Junction(Path.Combine(temp.FullName, "movedUser"), physical.FullName);
        var basis = Path.Combine(alias, @"AppData\Local");
        var raw = Path.Combine(basis, "YueLingRelay");
        var store = new AtomicSettingsStore(Path.Combine(raw, "config"));
        await using var updates = new UpdateInstallerService(new(), raw);
        Assert.Equal(ErrorCode.YL4102, (await Assert.ThrowsAsync<ProxyException>(() => store.UpdateAsync(s => s))).Code);
        Assert.Equal(ErrorCode.YL4102, Assert.Throws<ProxyException>(() =>
            new ConfigBackupService(store, raw).ExportLocal(RelaySettings.Default)).Code);
        Assert.Equal(ErrorCode.YL4102, Assert.Throws<ProxyException>(() => updates.OpenDirectory(_ => Assert.Fail())).Code);

        string root = AppDataRootResolver.Resolve(basis);
        Assert.Equal(Path.Combine(local.FullName, "YueLingRelay"), root);
        Directory.Delete(alias);
        junctions.Remove(alias);
        var redirected = temp.CreateSubdirectory("redirected");
        await Junction(alias, redirected.FullName);
        await new AtomicSettingsStore(Path.Combine(root, "config")).UpdateAsync(s => s);
        Assert.True(File.Exists(Path.Combine(root, @"config\settings.json")));
        Assert.Empty(redirected.GetFileSystemInfos());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PhysicalRootRoundTrip(bool migrated, bool isolated)
    {
        var physical = temp.CreateSubdirectory("realDriveTarget").FullName;
        string basis = migrated ? await Junction(Path.Combine(temp.FullName, "fakeLocalAppData"), physical) : physical;
        var root = AppDataRootResolver.Resolve(basis, isolated);
        var expected = Path.Combine(physical, "YueLingRelay");
        Assert.Equal(isolated ? Path.Combine(expected, "Isolated") : expected, root);
        string Child(string child) => Path.Combine(root, child);
        var store = new AtomicSettingsStore(Child("config"));
        var creds = new DpapiCredentialStore(Child("secrets"));
        var credential = new ProxyCredential("fixture", "fixture-only-password");
        await creds.SaveAsync("test", credential);
        Assert.Equal(credential, await creds.GetAsync("test"));
        Assert.True(File.Exists(Child(@"secrets\credentials.dat")));

        var backups = new ConfigBackupService(store);
        await store.UpdateAsync(s => s with { UiPreferences = s.UiPreferences with { Language = "en-US" } });
        string export = Child("export.json");
        backups.WriteExportFile(export, ConfigBackupService.Export(store.Current));
        var json = backups.ReadImportFile(export);
        Assert.DoesNotContain(credential.Password, json);
        Assert.Contains("\"containsCredentials\":false", json);
        await store.UpdateAsync(_ => RelaySettings.Default);
        var preview = backups.PreviewImport(json, export);
        var imported = await backups.ApplyImportAsync(preview.Token);
        Assert.Equal("en-US", (await new AtomicSettingsStore(Child("config")).GetAsync()).Settings.UiPreferences.Language);
        Assert.StartsWith("pre-import-", imported.RollbackBackupFile);
        Assert.True(File.Exists(Path.Combine(Child("backups"), imported.RollbackBackupFile)));
        Assert.Equal("zh-CN", (await backups.RestoreBackupAsync(imported.RollbackBackupFile)).Config.Settings.UiPreferences.Language);
        Assert.Equal("zh-CN", (await new AtomicSettingsStore(Child("config")).GetAsync()).Settings.UiPreferences.Language);

        var repair = new TransactionalEnvironmentRepairer(new MemoryEnvironment(), Child("recovery"));
        var tx = await repair.ApplyAsync(await repair.PreviewAsync());
        Assert.Equal(tx.Id, Assert.Single(await repair.ListTransactionsAsync()).Id);
        Assert.Equal(RepairState.RolledBack, (await repair.RollbackAsync(tx.Id)).State);
        var logs = new RedactingLogStore(Child("logs"));
        logs.Append("canary");
        Assert.Contains("canary", Assert.Single(logs.Recent()));
        await using var bridge = new LoopbackProxyBridge();
        var report = await new DiagnosticReportExporter(Child("reports"), logs).ExportAsync(store.Current,
            bridge.Status, new([], false, false), null, new([], []), bridge.GetConnectionsSnapshot());
        Assert.True(File.Exists(Path.Combine(Child("reports"), report.FileName)));
        await using var updates = new UpdateInstallerService(new(), root);
        Assert.True(updates.OpenDirectory(path => Assert.Equal(Child("updates"), path)));
        using var pin = AppDataRootResolver.PinDirectory(Child("WebView2"));
        Assert.True(Directory.Exists(Child("WebView2")));
    }

    [Theory]
    [InlineData("config")]
    [InlineData("backups")]
    [InlineData("updates")]
    [InlineData("secrets")]
    [InlineData("recovery")]
    [InlineData("reports")]
    [InlineData("logs")]
    [InlineData("WebView2")]
    public async Task RejectChildJunction(string child)
    {
        var link = await Junction(Path.Combine(temp.FullName, "fakeLocalAppData"), Path.Combine(temp.FullName, "realDriveTarget"));
        var root = AppDataRootResolver.Resolve(link);
        Directory.CreateDirectory(root);
        var outside = Path.Combine(temp.FullName, "outside");
        var path = await Junction(Path.Combine(root, child), outside);
        var store = new AtomicSettingsStore(Path.Combine(root, "config"));
        await using var updates = new UpdateInstallerService(new(), root);
        await using var bridge = new LoopbackProxyBridge();
        var error = await Assert.ThrowsAsync<ProxyException>(async () =>
        {
            switch (child)
            {
                case "config": await store.UpdateAsync(s => s); break;
                case "backups": new ConfigBackupService(store, root).ExportLocal(RelaySettings.Default); break;
                case "updates": updates.OpenDirectory(_ => Assert.Fail()); break;
                case "secrets": await new DpapiCredentialStore(path).SaveAsync("fixture", new("user", "test")); break;
                case "recovery": await new TransactionalEnvironmentRepairer(new MemoryEnvironment(), path).ListTransactionsAsync(); break;
                case "logs": new RedactingLogStore(path).Recent(); break;
                case "reports": await new DiagnosticReportExporter(path, new(Path.Combine(root, "logs"))).ExportAsync(
                    store.Current, bridge.Status, new([], false, false), null, new([], []), bridge.GetConnectionsSnapshot()); break;
                default: AppDataRootResolver.PinDirectory(path).Dispose(); break;
            }
        });
        Assert.Equal(ErrorCode.YL4102, error.Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Theory]
    [InlineData(@"\\server\share")]
    [InlineData(@"\\?\UNC\server\share")]
    [InlineData(@"C:\..\invalid")]
    [InlineData("relative")]
    public void RejectInvalidBase(string path) =>
        Assert.Equal(ErrorCode.YL4102, Assert.Throws<ProxyException>(() => AppDataRootResolver.Resolve(path)).Code);
}
