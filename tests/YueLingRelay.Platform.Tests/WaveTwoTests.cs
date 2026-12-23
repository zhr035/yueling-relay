using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using YueLingRelay.Core;
using YueLingRelay.Desktop;
using YueLingRelay.Platform.Windows;
using YueLingRelay.ProxyEngine;

public sealed class WaveTwoTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose()
    {
        // Detach test junctions before recursive cleanup, including dangling targets.
        foreach (var entry in root.EnumerateDirectories())
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) entry.Delete(false);
        root.Delete(true);
    }
    private static readonly DateTimeOffset Now = new(DateTime.Today.AddHours(16));
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }
    private LocalAiUsageScanner Scanner => new(root.FullName, root.FullName, root.FullName, new Clock());

    [Fact]
    public void NetworkCallbacksAreSynchronousUntilDisposed()
    {
        using var source = new WindowsSystemEventSource(subscribe: false);
        int count = 0;
        source.NetworkChanged += () => count++;
        for (int i = 1; i <= 12; i++)
        {
            source.NotifyNetwork();
            Assert.Equal(i, count);
        }
        source.Dispose();
        source.NotifyNetwork();
        Assert.Equal(12, count);
    }

    private static string Row(int hours, int? total, int? last = null) => JsonSerializer.Serialize(new
    {
        timestamp = Now.AddHours(hours),
        payload = new { info = new
        {
            total_token_usage = total == null ? null : new { total_tokens = total, input_tokens = total },
            last_token_usage = last == null ? null : new { total_tokens = last, input_tokens = last }
        }}
    });

    private void Session(params string[] lines) =>
        File.WriteAllLines(Path.Combine(root.CreateSubdirectory("sessions").FullName, "test.jsonl"), lines);

    [Fact]
    public async Task CrossMidnightAndUnsorted()
    {
        Session(Row(-24, 10000), Row(-1, 10250), Row(-8, 10150));
        var report = await Scanner.ScanAsync();
        Assert.Equal(250, report.Codex.Today.Total);
        Assert.Equal(100, report.Codex.FiveHours.Total);
        Assert.Equal(10250, report.Codex.SevenDays.Total);
        Assert.Equal(100, report.Codex.FiveHours.Input);
        Assert.Equal(3, report.CodexStatus!.EventsParsed);
        Assert.Equal(Now.AddHours(-1), report.CodexStatus.LastEventAtUtc);
        Assert.Equal(DataConfidence.ExactIncremental, report.CodexStatus.Confidence);
    }

    [Fact]
    public async Task PriorBaselineAndResets()
    {
        Session(Row(-800, 20000), Row(-5, 20100), Row(-4, 40, 30), Row(-3, null, 10), Row(-2, 60), Row(-1, 4));
        var report = await Scanner.ScanAsync();
        Assert.Equal(154, report.Codex.ThirtyDays.Total);
        Assert.Equal(154, report.Codex.Today.Total);
    }

    [Fact]
    public async Task FirstPartialAndMalformed()
    {
        Session(Row(-2, 1000, 15), "{", Row(-1, null, 5));
        var report = await Scanner.ScanAsync();
        Assert.Equal(20, report.Codex.Today.Total);
        Assert.Equal(MetricAvailability.ParsePartial, report.CodexStatus!.Availability);
        Assert.Equal(DataConfidence.Estimated, report.CodexStatus.Confidence);
        Assert.Equal(1, report.CodexStatus.SkippedLines);
        Assert.Equal(MetricAvailability.NoRecords, report.ClaudeStatus!.Availability);
    }

    [Fact]
    public async Task MissingIsUnknown()
    {
        var missing = Path.Combine(root.FullName, "missing");
        var r = await new LocalAiUsageScanner(missing, missing, missing).ScanAsync();
        foreach (var status in new[] { r.CodexStatus!, r.ClaudeStatus!, r.GeminiStatus! })
        {
            Assert.Equal(MetricAvailability.DirectoryMissing, status.Availability);
            Assert.Equal(DataConfidence.Unknown, status.Confidence);
        }
    }

    [Fact]
    public async Task LockedSessionIsUnavailableAndActivityReadsOnlyMetadata()
    {
        Session(Row(-1, 12));
        using var locked = File.Open(Path.Combine(root.FullName, "sessions", "test.jsonl"), FileMode.Open, FileAccess.Read, FileShare.None);
        root.CreateSubdirectory("antigravity/brain/session");
        var result = await Scanner.ScanAsync();
        Assert.Equal(MetricAvailability.Unavailable, result.CodexStatus!.Availability);
        Assert.Equal(DataConfidence.Unknown, result.CodexStatus.Confidence);
        Assert.Equal(DataConfidence.ActivityOnly, result.GeminiStatus!.Confidence);
        Assert.Equal(MetricAvailability.Available, result.GeminiStatus.Availability);
    }

    [Fact]
    public async Task ClaudeReportsAnUnpricedModelAndSkipsCorruptRows()
    {
        string row = JsonSerializer.Serialize(new { timestamp = Now, message = new
        {
            model = "unlisted", usage = new { input_tokens = 10, output_tokens = 20 }
        }});
        File.WriteAllLines(Path.Combine(root.CreateSubdirectory("projects").FullName, "events.jsonl"), [row, "{"]);
        var result = await Scanner.ScanAsync();
        var model = Assert.Single(result.Models);
        Assert.Equal("unrecognized-model", model.Model);
        Assert.DoesNotContain("unlisted", JsonSerializer.Serialize(result));
        Assert.False(model.PricingMatched);
        Assert.Null(model.EstimatedUsdNullable);
        Assert.Equal(MetricAvailability.ParsePartial, result.ClaudeStatus!.Availability);
        Assert.Equal(1, result.ClaudeStatus.EventsParsed);
        Assert.Equal(1, result.ClaudeStatus.FilesScanned);
        Assert.Equal(1, result.ClaudeStatus.SkippedLines);
    }

    [Fact]
    public async Task CanaryNeverReachesReportRpcOrLogs()
    {
        const string marker = "CANARY_SECRET_BODY_991";
        var row = JsonSerializer.Serialize(new
        {
            timestamp = Now, prompt = marker, uuid = marker + "_uuid", requestId = marker + "_request",
            message = new { content = marker, model = "claude-opus-" + marker, usage = new { input_tokens = "12" } },
            payload = new { rate_limits = new { plan_type = marker, credits = new { balance = "$1" + marker } } },
            extra = new Dictionary<string, string> { [marker] = marker }
        });
        Session(row);
        File.WriteAllLines(Path.Combine(root.CreateSubdirectory("projects").FullName, "events.jsonl"),
            [row, row.Replace("_uuid", "_other"), row.Replace("_request", "_other"), "{"]);
        var report = await Scanner.ScanAsync();
        Assert.Equal(12, report.Claude.Today.Total);
        Assert.Equal("unrecognized-model", Assert.Single(report.Models).Model);
        Assert.Null(report.RateLimits!.PlanType);
        Assert.Null(report.RateLimits.Credits!.Balance);
        Assert.DoesNotContain(marker, JsonSerializer.Serialize(report));
        Assert.DoesNotContain(marker, report.ToString());

        await using var pool = new AppBridgePool();
        var host = new HostBridge(pool.GlobalBridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            new AtomicSettingsStore(root.FullName), pool: pool, scanner: Scanner);
        async Task<string> Call(string method)
        {
            var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method });
            string response = await host.DispatchAsync(request, default);
            Assert.DoesNotContain(marker, response);
            Assert.Contains("\"result\"", response);
            return response;
        }
        Assert.Contains("unrecognized-model", await Call("usage.scan"));
        await Call("logs.recent");
    }

    [Theory]
    [InlineData("$123.40", "123.4")]
    [InlineData("0", "0")]
    [InlineData("1abc", null)]
    [InlineData("$1e3", null)]
    [InlineData("NaN", null)]
    public async Task OnlyTypedRatesAndBalancesSurvive(string raw, string? expected)
    {
        Session(JsonSerializer.Serialize(new
        {
            timestamp = Now.UtcDateTime.ToString("O"),
            payload = new
            {
                info = new { total_token_usage = new { input_tokens = "10", cached_input_tokens = "3",
                    cache_write_input_tokens = "4", output_tokens = "7", reasoning_output_tokens = "2", total_tokens = "17" } },
                rate_limits = new { plan_type = "edu", primary = new { used_percent = "12.5", window_minutes = "300",
                    resets_at = Now.AddSeconds(60).ToUnixTimeSeconds().ToString() },
                    credits = new { balance = raw, unlimited = true, has_credits = false } }
            }
        }));
        var report = await Scanner.ScanAsync();
        Assert.Equal(new Tokens(10, 3, 4, 7, 2, 17), report.Codex.Today);
        var rates = report.RateLimits!;
        Assert.Equal("edu", rates.PlanType);
        Assert.Equal(new Credits(false, true, expected), rates.Credits);
        Assert.Equal(12.5, rates.Primary!.UsedPercent);
        Assert.Equal(60, rates.Primary.RemainingSeconds);
        Assert.Equal(300, rates.Primary.WindowMinutes);
    }

    [Theory]
    [InlineData("claude-3-5-sonnet-20241022", "claude-sonnet")]
    [InlineData("claude-opus-4-1", "claude-opus")]
    [InlineData("haiku", "claude-haiku")]
    [InlineData("gpt-5.1-codex", "gpt-5.1")]
    [InlineData("gpt-4o-mini", "gpt-4o-mini")]
    [InlineData("gpt-5-injected", "unrecognized-model")]
    public void ModelClassificationReturnsOnlyFixedLabels(string input, string expected) =>
        Assert.Equal(expected, PricingCatalog.ClassifyModelUtf8(System.Text.Encoding.UTF8.GetBytes(input)));

    [Theory]
    [InlineData("malformed")]
    [InlineData("cancel")]
    [InlineData("locked")]
    public async Task ClearsRawBuffersOnEveryExit(string scenario)
    {
        Session("{", new string('x', 4 * 1024 * 1024 + 1), Row(-1, 9));
        using var locked = scenario == "locked" ? File.Open(Path.Combine(root.FullName, "sessions", "test.jsonl"),
            FileMode.Open, FileAccess.Read, FileShare.None) : null;
        using var cancel = new CancellationTokenSource();
        int lines = 0, files = 0;
        var scanner = new LocalAiUsageScanner(root.FullName, root.FullName, root.FullName, new Clock())
        {
            AfterClear = (finished, line, chunk) =>
            {
                Assert.False(line.ContainsAnyExcept((byte)0));
                Assert.False(chunk.ContainsAnyExcept((byte)0));
                if (finished)
                {
                    Assert.True(line.Length >= 4 * 1024 * 1024);
                    Assert.False(chunk.IsEmpty);
                    files++;
                }
                else
                {
                    lines++;
                    if (scenario == "cancel") cancel.Cancel();
                }
            }
        };
        if (scenario == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(ct: cancel.Token));
        else
        {
            var result = await scanner.ScanAsync();
            if (scenario == "locked") Assert.Equal(MetricAvailability.Unavailable, result.CodexStatus!.Availability);
            else
            {
                Assert.Equal(2, result.Skipped);
                Assert.Equal(9, result.Codex.Today.Total);
            }
        }
        Assert.Equal(scenario == "cancel" ? 1 : scenario == "locked" ? 0 : 3, lines);
        Assert.Equal(1, files);
    }

    [Fact]
    public async Task OldSettingsLoadWithDefaults()
    {
        File.WriteAllText(Path.Combine(root.FullName, "settings.json"), """
            {"schemaVersion":1,"activeProfileId":"direct","customInstallations":[],
             "profiles":[{"id":"direct","name":"Direct","protocol":"Direct","host":"","port":0,"notes":""}],
             "uiPreferences":{"theme":"Light","language":"en-US","personaMode":"Guardian","minimizeToTrayOnClose":true},
             "subscriptions":[{"id":"old","vendor":"Claude","name":"Example","planTier":"EDU","price":21,
             "billingCycle":"Monthly","renewalDate":"2027-01-01"}]}
            """);
        var loaded = await new AtomicSettingsStore(root.FullName).GetAsync();
        Assert.Null(loaded.Warning);
        Assert.Equal("USD", loaded.Settings.UiPreferences.BudgetCurrency);
        Assert.False(loaded.Settings.UiPreferences.OnboardingCompleted);
        Assert.Equal(Theme.Light, loaded.Settings.UiPreferences.Theme);
        var plan = Assert.Single(loaded.Settings.Subscriptions);
        Assert.Equal(SubscriptionLifecycleState.Active, plan.LifecycleState);
        Assert.Equal(21, plan.Price);
    }

    private static RelaySettings Fixture => RelaySettings.Default with
    {
        Profiles = [Profile.Direct, new("node", "Node", ProxyProtocol.Socks5, "127.0.0.1", 1234, "",
            ProxyAuthType.UsernamePassword, HasCredential: true, UsernameHint: "hidden-user")],
        ActiveProfileId = "node", ClientChannels = [new("test", "Test", AiVendor.Cursor, "node")]
    };

    [Fact]
    public void ExportAndPreviewAreCredentialFree()
    {
        var json = ConfigBackupService.Export(Fixture);
        Assert.DoesNotContain("hidden-user", json);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        var node = JsonNode.Parse(json)!;
        Assert.False(node["containsCredentials"]!.GetValue<bool>());
        Assert.False(node["settings"]!["profiles"]![1]!["hasCredential"]!.GetValue<bool>());
        var service = new ConfigBackupService(new(root.FullName));
        Assert.True(service.PreviewImport(json, "import.json").NeedsCredentialReentry);
        node["settings"]!["profiles"]![1]!["password"] = "bad";
        foreach (var bad in new[] { node.ToJsonString(), new string('a', 524289), "{}", json.Replace("formatVersion", "secret") })
            Assert.Equal(ErrorCode.YL4102, Assert.Throws<ProxyException>(() => service.PreviewImport(bad, "file")).Code);
    }

    [Fact]
    public async Task PreviewStripsInjectedHintsAndCannotBeReplayed()
    {
        var store = new AtomicSettingsStore(root.FullName);
        var service = new ConfigBackupService(store);
        var doc = JsonNode.Parse(ConfigBackupService.Export(Fixture))!;
        var profile = doc["settings"]!["profiles"]![1]!;
        profile["hasCredential"] = true;
        profile["usernameHint"] = "must-disappear";
        var first = service.PreviewImport(doc.ToJsonString(), "one");
        var second = service.PreviewImport(doc.ToJsonString(), "two");
        await Assert.ThrowsAsync<ProxyException>(() => service.ApplyImportAsync(first.Token));
        await service.ApplyImportAsync(second.Token);
        Assert.False(store.Current.Profiles[1].HasCredential);
        Assert.Null(store.Current.Profiles[1].UsernameHint);
    }

    private static void Rejected(Action operation) =>
        Assert.Equal(ErrorCode.YL4102, Assert.Throws<ProxyException>(operation).Code);

    private async Task MakeLink(string arguments)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            WorkingDirectory = root.FullName, Arguments = "/d /c mklink " + arguments,
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.True(process.ExitCode == 0, await stdout + await stderr);
    }

    private sealed class JsonPicker(string path) : IDesktopActions
    {
        public Task<string?> PickSaveJsonAsync(string suggestedFileName, CancellationToken token) => Task.FromResult<string?>(path);
        public Task<string?> PickOpenJsonAsync(CancellationToken token) => Task.FromResult<string?>(path);
        public Task<string?> PickAsync(CancellationToken token) => throw new NotSupportedException();
        public Task HideAsync(CancellationToken token) => throw new NotSupportedException();
        public void CreateShortcut() => throw new NotSupportedException();
        public void OpenFolder(string path) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AncestorJunctionBlocksAllBackupOperationsAndRpc()
    {
        const string name = "backup-20261201-123456.json";
        var dir = root.CreateSubdirectory(@"target\nested\backups");
        var real = Path.Combine(dir.FullName, name);
        string json = ConfigBackupService.Export(Fixture);
        File.WriteAllText(real, json);
        await MakeLink("/J alias target");
        var nested = Path.Combine(root.FullName, "alias", "nested");
        var path = Path.Combine(nested, "backups", name);
        var store = new AtomicSettingsStore(root.FullName);
        var service = new ConfigBackupService(store, nested);
        Rejected(() => service.ReadImportFile(path));
        Rejected(() => service.WriteExportFile(path, ConfigBackupService.Export(RelaySettings.Default)));
        Rejected(() => service.ExportLocal(Fixture));
        Rejected(() => service.ListBackups());
        Assert.Equal(ErrorCode.YL4102, (await Assert.ThrowsAsync<ProxyException>(() => service.RestoreBackupAsync(name))).Code);
        var token = service.PreviewImport(json, name).Token;
        Assert.Equal(ErrorCode.YL4102, (await Assert.ThrowsAsync<ProxyException>(() => service.ApplyImportAsync(token))).Code);
        Assert.Equal("direct", store.Current.ActiveProfileId);

        await using var bridge = new LoopbackProxyBridge();
        var host = new HostBridge(bridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, new JsonPicker(path));
        foreach (var method in new[] { "config.importPreview", "config.exportBackup" })
        {
            string response = await host.DispatchAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method }), default);
            Assert.Contains("YL4102", response);
            Assert.DoesNotContain("alias", response);
        }
        Assert.Equal(json, File.ReadAllText(real));
        Assert.Single(dir.GetFiles());
    }

    private static async Task RejectedAsync(Func<Task> operation) =>
        Assert.Equal(ErrorCode.YL4102, (await Assert.ThrowsAsync<ProxyException>(operation)).Code);

    [Fact]
    public Task IndependentConfigJunctionBlocksPersistenceAndRpc() => CheckUnsafeConfig(null);

    [Theory]
    [InlineData("settings.json")]
    [InlineData("settings.json.bak")]
    public Task LinkedSettingsBlockPersistenceAndRpc(string name) => CheckUnsafeConfig(name);

    private async Task CheckUnsafeConfig(string? linkedName)
    {
        string config = Path.Combine(root.FullName, "config");
        var store = new AtomicSettingsStore(config);
        var service = new ConfigBackupService(store);
        string fileName = Path.GetFileName(service.ExportLocal(Fixture));
        string json = ConfigBackupService.Export(Fixture);
        string token = service.PreviewImport(json, fileName).Token;
        await using var bridge = new LoopbackProxyBridge();
        var host = new HostBridge(bridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, root: root.FullName, scanner: Scanner);
        async Task<JsonElement> Call(string method, object args)
        {
            string request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args });
            string response = await host.DispatchAsync(request, default);
            Assert.DoesNotContain(root.Name, response);
            return JsonSerializer.Deserialize<JsonElement>(response);
        }

        // Obtain a real preview token and warm the cache before changing the filesystem.
        var preview = await Call("config.importPreview", new { json });
        string rpcToken = preview.GetProperty("result").GetProperty("token").GetString()!;
        var external = root.CreateSubdirectory("external");
        string origin = Path.Combine(external.FullName, "settings.json");
        File.WriteAllText(origin, "{outside");
        var written = File.GetLastWriteTimeUtc(origin);
        if (linkedName == null)
            await MakeLink("/J config external");
        else
        {
            root.CreateSubdirectory("config");
            if (linkedName == "settings.json.bak") await store.UpdateAsync(s => s);
            await MakeLink($@"/H config\{linkedName} external\settings.json");
        }

        await RejectedAsync(() => new AtomicSettingsStore(config).GetAsync());
        await RejectedAsync(() => store.GetAsync());
        await RejectedAsync(() => store.UpdateAsync(_ => Fixture));
        await RejectedAsync(() => service.ApplyImportAsync(token));
        await RejectedAsync(() => service.RestoreBackupAsync(fileName));
        var apply = await Call("config.importApply", new { token = rpcToken });
        var restore = await Call("config.restoreBackup", new { fileName });
        foreach (var reply in new[] { apply, restore })
        {
            Assert.Equal("YL4102", reply.GetProperty("error").GetProperty("data").GetString());
            Assert.False(reply.TryGetProperty("result", out _));
        }
        Assert.Equal("direct", store.Current.ActiveProfileId);
        Assert.Equal(fileName, Assert.Single(service.ListBackups()).FileName);
        Assert.Equal(origin, Assert.Single(external.GetFileSystemInfos()).FullName);
        Assert.Equal("{outside", File.ReadAllText(origin));
        Assert.Equal(written, File.GetLastWriteTimeUtc(origin));
        if (linkedName != null) Assert.Equal("{outside", File.ReadAllText(Path.Combine(config, linkedName)));
    }

    [Fact]
    public async Task ConfigLeaseSurvivesUpdateAndCancellationCleansTemp()
    {
        string config = Path.Combine(root.FullName, "config");
        var store = new AtomicSettingsStore(config);
        await store.UpdateAsync(_ => Fixture);
        string path = Path.Combine(config, "settings.json");
        byte[] original = File.ReadAllBytes(path);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.UpdateAsync(_ =>
        {
            Assert.Throws<IOException>(() => Directory.Move(config, Path.Combine(root.FullName, "moved")));
            cancel.Cancel();
            return RelaySettings.Default;
        }, cancel.Token));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(config)));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Equal("node", store.Current.ActiveProfileId);
    }

    [Fact]
    public async Task ActiveSettingsAndBackupRoundTripThroughImportRestoreAndQuarantine()
    {
        string config = Path.Combine(root.FullName, "config");
        string active = Path.Combine(config, "settings.json");
        var store = new AtomicSettingsStore(config);
        var service = new ConfigBackupService(store);
        await store.UpdateAsync(s => s);
        byte[] original = File.ReadAllBytes(active);
        var preview = service.PreviewImport(ConfigBackupService.Export(Fixture), "fixture.json");
        var import = await service.ApplyImportAsync(preview.Token);
        Assert.Equal(original, File.ReadAllBytes(active + ".bak"));
        byte[] imported = File.ReadAllBytes(active);
        await service.RestoreBackupAsync(import.RollbackBackupFile);
        Assert.Equal(original, File.ReadAllBytes(active));
        Assert.Equal(imported, File.ReadAllBytes(active + ".bak"));

        File.WriteAllText(active, "{corrupt");
        var recovered = await new AtomicSettingsStore(config).GetAsync();
        Assert.Equal("YL4001", recovered.Warning?.Code);
        Assert.True(recovered.Warning!.RestoredBackup);
        Assert.Equal(config, Path.GetDirectoryName(recovered.Warning.QuarantinePath));
        Assert.Equal("{corrupt", File.ReadAllText(recovered.Warning.QuarantinePath));
        Assert.Equal("node", recovered.Settings.ActiveProfileId);
        Assert.Equal(imported, File.ReadAllBytes(active));
        Assert.Equal(imported, File.ReadAllBytes(active + ".bak"));
        Assert.Empty(Directory.GetFiles(config, "*.tmp"));
    }

    [Fact]
    public async Task LinkedFilesAreNeverReadOrTruncated()
    {
        var target = Path.Combine(root.FullName, "origin.json");
        File.WriteAllText(target, "untouched");
        var service = new ConfigBackupService(new(root.FullName));
        string json = ConfigBackupService.Export(Fixture);
        void Check(string path)
        {
            Rejected(() => service.ReadImportFile(path));
            Rejected(() => service.WriteExportFile(path, json));
            Assert.Equal("untouched", File.ReadAllText(target));
        }
        await MakeLink("/H hard.json origin.json");
        Check(Path.Combine(root.FullName, "hard.json"));
        File.Delete(Path.Combine(root.FullName, "hard.json"));
        var link = Path.Combine(root.FullName, "link.json");
        try { File.CreateSymbolicLink(link, target); }
        catch (Exception ex) when (ex is UnauthorizedAccessException || (ex.HResult & 0xffff) == 1314)
        {
            // File symlinks may need Developer Mode. Exercise a reparse target and a child below it.
            root.CreateSubdirectory("folder");
            await MakeLink("/J link.json folder");
            Check(Path.Combine(link, "nested.json"));
        }
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        Check(link);
    }

    [Theory]
    [InlineData(@"..\settings.json")]
    [InlineData(@"sub\a.json")]
    [InlineData(@"sub\backup-20261201-123456.json")]
    [InlineData(@"backup-20261201-123456.json:stream.json")]
    public async Task RestoreOnlyAcceptsSnapshotBasenames(string name)
    {
        var service = new ConfigBackupService(new(root.FullName));
        Assert.Equal(ErrorCode.YL4102, (await Assert.ThrowsAsync<ProxyException>(() => service.RestoreBackupAsync(name))).Code);
        Rejected(() => service.ReadImportFile(name));
        Rejected(() => service.WriteExportFile(name, ConfigBackupService.Export(Fixture)));
    }

    [Fact]
    public void SensitiveAndOversizeFilesAreRejected()
    {
        var service = new ConfigBackupService(new(root.CreateSubdirectory("config").FullName));
        var json = ConfigBackupService.Export(Fixture);
        foreach (var folder in new[] { "config", "secrets", "recovery", ".CoDeX", ".claude", ".gemini", "backups" })
        {
            var path = Path.Combine(root.CreateSubdirectory(folder).FullName, "settings.json");
            File.WriteAllText(path, "untouched");
            Rejected(() => service.ReadImportFile(path));
            Rejected(() => service.WriteExportFile(path, json));
            Assert.Equal("untouched", File.ReadAllText(path));
        }
        var file = Path.Combine(root.FullName, "large.json");
        File.WriteAllBytes(file, new byte[512 * 1024 + 1]);
        Rejected(() => service.ReadImportFile(file));
        File.WriteAllBytes(file, [0xff]);
        Rejected(() => service.ReadImportFile(file));
        Rejected(() => service.WriteExportFile(file + ".txt", json));
        Rejected(() => service.WriteExportFile(file + ":data.json", json));
    }

    [Fact]
    public async Task VerifiedExternalFileRoundTripsAndRestoresOriginal()
    {
        var store = new AtomicSettingsStore(root.CreateSubdirectory("config").FullName);
        var service = new ConfigBackupService(store);
        string path = Path.Combine(root.FullName, "export.JSON");
        var json = ConfigBackupService.Export(Fixture);
        service.WriteExportFile(path, json);
        Assert.Equal(json, service.ReadImportFile(path));
        File.AppendAllText(path, "stale tail");
        service.WriteExportFile(path, json);
        var preview = service.PreviewImport(service.ReadImportFile(path), path);
        var applied = await service.ApplyImportAsync(preview.Token);
        Assert.Equal("node", store.Current.ActiveProfileId);
        Assert.Equal(applied.RollbackBackupFile, Assert.Single(service.ListBackups()).FileName);
        var restored = await service.RestoreBackupAsync(applied.RollbackBackupFile);
        Assert.Equal("direct", restored.Config.Settings.ActiveProfileId);
        Assert.Equal(2, service.ListBackups().Length);
    }

    [Fact]
    public async Task RetainsTwentySnapshotsAndConsumesTokens()
    {
        var service = new ConfigBackupService(new(root.FullName));
        for (int i = 0; i < 22; i++)
        {
            var preview = service.PreviewImport(ConfigBackupService.Export(RelaySettings.Default), "fixture");
            await service.ApplyImportAsync(preview.Token);
            await Assert.ThrowsAsync<ProxyException>(() => service.ApplyImportAsync(preview.Token));
        }
        Assert.Equal(20, service.ListBackups().Length);
        await Assert.ThrowsAsync<ProxyException>(() => service.RestoreBackupAsync(@"..\settings.json"));
    }

    [Fact]
    public async Task RpcRoundTripSynchronizesLanesAndForecast()
    {
        var store = new AtomicSettingsStore(root.FullName);
        await using var pool = new AppBridgePool();
        var host = new HostBridge(pool.GlobalBridge, new InstallationDiscovery(), new WindowsEnvironmentInspector(new MemoryEnvironment()),
            store, pool: pool, scanner: Scanner, updates: new(new Handler("v2.2.2")));
        async Task<JsonElement> Call(string method, object? args = null)
        {
            var request = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = args ?? new { } });
            var reply = JsonSerializer.Deserialize<JsonElement>(await host.DispatchAsync(request, default));
            Assert.False(reply.TryGetProperty("error", out _), reply.ToString());
            return reply.GetProperty("result");
        }
        Assert.Equal(VersionInfo.CurrentVersion, (await Call("system.getBootstrap")).GetProperty("version").GetString());
        Assert.Equal(5, (await Call("system.getVersionInfo")).GetProperty("changelog").GetArrayLength());
        Assert.True((await Call("system.checkUpdate")).GetProperty("hasUpdate").GetBoolean());
        await Call("settings.update", new { budgetCurrency = "CNY", onboardingCompleted = true });
        await Call("subscriptions.save", new { id = "one", vendor = "Claude", name = "One", planTier = "Pro",
            billingCycle = "Monthly", renewalDate = "2030-01-01", autoRenew = true, nextRenewalPrice = 30,
            discountLabel = "EDU", isStudentOrPromo = true, exchangeRateToBase = 7 });
        await Call("subscriptions.setLifecycle", new { id = "one", lifecycleState = "Paused" });
        Assert.NotNull(store.Current.Subscriptions[0].PausedAt);
        await Call("subscriptions.save", new { id = "one", vendor = "Claude", name = "Renamed", planTier = "Pro",
            billingCycle = "Monthly", renewalDate = "2030-01-01", autoRenew = true });
        Assert.Equal(SubscriptionLifecycleState.Paused, store.Current.Subscriptions[0].LifecycleState);
        Assert.Equal(30, store.Current.Subscriptions[0].NextRenewalPrice);
        await Call("subscriptions.setLifecycle", new { id = "one", lifecycleState = "Active" });
        Assert.Null(store.Current.Subscriptions[0].PausedAt);
        await Call("subscriptions.setLifecycle", new { id = "one", lifecycleState = "CanceledUntilExpiry" });
        Assert.False(store.Current.Subscriptions[0].AutoRenew);
        Assert.Equal("CNY", (await Call("usage.scan")).GetProperty("forecast").GetProperty("baseCurrency").GetString());
        var before = JsonSerializer.Serialize(store.Current);
        Assert.True((await Call("config.exportBackup", new { toBackupDir = true })).GetProperty("savedToDisk").GetBoolean());
        var preview = await Call("config.importPreview", new { json = ConfigBackupService.Export(Fixture) });
        var applied = await Call("config.importApply", new { token = preview.GetProperty("token").GetString() });
        var fileName = applied.GetProperty("rollbackBackupFile").GetString();
        Assert.StartsWith("pre-import-", fileName);
        Assert.Equal("node", pool.GlobalBridge.Status.ActiveProfileId);
        Assert.False(store.Current.Profiles[1].HasCredential);
        Assert.Equal(ProxyAuthType.UsernamePassword, store.Current.Profiles[1].AuthType);
        var report = await Call("diagnostics.run", new { id = "direct", vendor = "Cursor", appKey = "test" });
        Assert.Equal("node", report.GetProperty("profileId").GetString());
        Assert.Equal("Cursor", report.GetProperty("scopeVendor").GetString());
        Assert.Equal(2, (await Call("config.listBackups")).GetArrayLength());
        await Call("config.restoreBackup", new { fileName });
        Assert.Equal("direct", pool.GlobalBridge.Status.ActiveProfileId);
        Assert.Equal(before, JsonSerializer.Serialize((await new AtomicSettingsStore(root.FullName).GetAsync()).Settings));
    }

    private sealed class Handler(string version) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.github.com/repos/zhr035/yueling-relay/releases/latest", request.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"YueLingRelay/{VersionInfo.CurrentVersion}", request.Headers.UserAgent.ToString());
            Assert.Equal("application/vnd.github+json", request.Headers.Accept.ToString());
            if (version == "timeout") throw new TaskCanceledException();
            if (version == "offline") throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { tag_name = version,
                    html_url = "https://invalid.example", body = "notes", published_at = "2026-12-22T01:00:00Z" }))
            });
        }
    }

    [Theory]
    [InlineData("v2.10.0", true, null)]
    [InlineData("2.1.0", false, null)]
    [InlineData("2.0.99", false, null)]
    [InlineData("2.2.0-beta", false, "InvalidVersion")]
    [InlineData("timeout", false, "Timeout")]
    [InlineData("offline", false, "NetworkError")]
    public async Task ManualUpdate(string tag, bool newer, string? error)
    {
        var result = await new ReleaseUpdateChecker(new Handler(tag)).CheckAsync();
        Assert.Equal(newer, result.HasUpdate);
        Assert.Equal(error, result.Error);
        Assert.StartsWith("https://github.com/zhr035/yueling-relay/releases", result.ReleaseUrl);
        if (error == null) Assert.Equal(tag.TrimStart('v'), result.LatestVersion);
    }
}
