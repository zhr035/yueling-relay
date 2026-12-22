using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.Platform.Windows;

public sealed partial class UpdateInstallerTests
{
    private const string Api = "https://api.github.com/repos/zhr035/yueling-relay/attestations/sha256:";

    private sealed class BrokenStream(string fault) : MemoryStream(Payload)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position == 0) return base.ReadAsync(buffer[..4], ct);
            if (fault == "earlyEof") throw new HttpIOException(HttpRequestError.ResponseEnded);
            if (fault == "interrupted") throw new IOException("Simulated disconnect");
            return ValueTask.FromResult(0);
        }
    }

    [Fact]
    public async Task SwappedPackageAndMatchingForgedManifestNeverReachDisk()
    {
        handler.Package = Enumerable.Repeat((byte)42, Payload.Length).ToArray();
        string forged = Convert.ToHexStringLower(SHA256.HashData(handler.Package));
        handler.Manifest = $"{forged}  {Setup}\r\n";
        handler.Fault = "empty";
        await using var service = Service();
        var result = await service.DownloadAsync(new(UpdateRouteMode.Mirror));
        Assert.Equal(UpdateDownloadStage.Failed, result.Stage);
        Assert.Equal(ErrorCode.YL4104, result.ErrorCode);
        Assert.Null(result.VerifiedSha256);
        Assert.Equal(Api + forged, handler.Requests.Last());
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync());
    }

    [Theory]
    [InlineData("merkle")]
    [InlineData("missingProof")]
    [InlineData("missingCheckpoint")]
    [InlineData("missingEnvelope")]
    [InlineData("missingHashes")]
    [InlineData("origin")]
    [InlineData("checkpoint")]
    [InlineData("missingSet")]
    [InlineData("media")]
    [InlineData("oversize")]
    [InlineData("malformed")]
    [InlineData("version")]
    [InlineData("ref")]
    [InlineData("repository")]
    [InlineData("path")]
    [InlineData("404")]
    [InlineData("empty")]
    [InlineData("redirect")]
    [InlineData("signature")]
    [InlineData("certificate")]
    [InlineData("untrusted")]
    [InlineData("missingManifest")]
    [InlineData("manifest")]
    [InlineData("asset")]
    [InlineData("duplicate")]
    [InlineData("predicate")]
    [InlineData("san")]
    [InlineData("signer")]
    [InlineData("issuer")]
    [InlineData("source")]
    [InlineData("logId")]
    [InlineData("expired")]
    [InlineData("set")]
    [InlineData("payloadHash")]
    [InlineData("verifier")]
    public async Task RejectInvalidProofBeforeBinaryRequest(string fault)
    {
        handler.Fault = fault;
        await using var service = Service();
        var result = await service.DownloadAsync(new(UpdateRouteMode.Mirror));
        Assert.Equal(UpdateDownloadStage.Failed, result.Stage);
        Assert.Equal(ErrorCode.YL4104, result.ErrorCode);
        Assert.False(result.ProvenanceVerified);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(Api + Digest, handler.Requests.Last());
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync());
    }

    [Fact]
    public async Task ProofFallsBackOnlyToDirectGitHub()
    {
        handler.Fault = "fallback";
        await using var service = Service();
        var result = await service.DownloadAsync(new(), new(System.Net.IPAddress.Loopback, 33333));
        Assert.Equal(UpdateDownloadStage.ReadyToInstall, result.Stage);
        Assert.Equal("ProxyBridge", result.ChecksumSource);
        Assert.Equal("DirectGitHub", result.ProvenanceSource);
        Assert.True(result.ProvenanceVerified);
        Assert.Equal([Api + Digest, Api + Digest, Base + Setup], handler.Requests.TakeLast(3));
    }

    [Fact]
    public async Task ValidProofDoesNotExcuseTamperedMirrorBytes()
    {
        handler.Package = new byte[Payload.Length];
        await using var service = Service();
        var result = await service.DownloadAsync(new(UpdateRouteMode.Mirror));
        Assert.True(result.ProvenanceVerified);
        Assert.Equal(ErrorCode.YL4104, result.ErrorCode);
        Assert.Empty(Directory.GetFiles(Updates));
        await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync());
    }

    [Theory]
    [InlineData("earlyEof", ErrorCode.YL4104)]
    [InlineData("truncated", ErrorCode.YL4104)]
    [InlineData("interrupted", ErrorCode.YL3012)]
    public async Task PartialDownloadCleansUpAndKeepsRunning(string fault, ErrorCode code)
    {
        handler.Fault = fault;
        bool exited = false;
        await using var service = Service(exit: () => exited = true);
        var result = await service.DownloadAsync(new(UpdateRouteMode.DirectGitHub));
        Assert.Equal(4, result.DownloadedBytes);
        Assert.Equal(code, result.ErrorCode);
        Assert.Equal(UpdateDownloadStage.Failed, result.Stage);
        Assert.Empty(Directory.GetFileSystemEntries(Updates));
        await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync());
        Assert.False(exited);
    }

    [Fact]
    public async Task FailedLaunchNeverExits()
    {
        bool called = false, exited = false;
        await using var service = Service(_ => { called = true; throw new InvalidOperationException(); }, () => exited = true);
        Assert.Equal(UpdateDownloadStage.ReadyToInstall, (await service.DownloadAsync(new())).Stage);
        Assert.False(called);
        Assert.Equal(ErrorCode.YL4104, (await Assert.ThrowsAsync<ProxyException>(() => service.ApplyUpdateAsync())).Code);
        Assert.True(called);
        Assert.False(exited);
        Assert.Equal(UpdateDownloadStage.Failed, service.Status.Stage);
        Assert.Equal(ErrorCode.YL4104, service.Status.ErrorCode);
    }

    private static Profile Node => new("node", "Local", ProxyProtocol.Http, "127.0.0.1", 7890, "",
        ProxyAuthType.Basic, HasCredential: true, UsernameHint: "fixture-user");

    [Fact]
    public async Task UpgradePreservesSharedSettingsAndDpapi()
    {
        var config = Path.Combine(root.FullName, "config");
        var secrets = Path.Combine(root.FullName, "secrets");
        var store = new AtomicSettingsStore(config);
        var old = new DpapiCredentialStore(secrets);
        ProxyCredential proxy = new("fixture-user", "fixture-pass"), key = new("", "fixture-key");
        await old.SaveAsync(Node.Id, proxy);
        await old.SaveAsync(Profile.PurityCredentialId, key);
        await store.UpdateAsync(s => s with { Profiles = [Profile.Direct, Node], HasIpPurityApiKey = true });
        var settingsPath = Path.Combine(config, "settings.json");
        var credentialsPath = Path.Combine(secrets, "credentials.dat");
        var settings = File.ReadAllBytes(settingsPath);
        var encrypted = File.ReadAllBytes(credentialsPath);
        foreach (var bytes in new[] { settings, encrypted })
        {
            Assert.DoesNotContain(proxy.Password, Encoding.UTF8.GetString(bytes));
            Assert.DoesNotContain(key.Password, Encoding.UTF8.GetString(bytes));
        }
        handler.Fault = "p384";
        await using (var updater = Service(_ => { }))
        {
            Assert.Equal(UpdateDownloadStage.ReadyToInstall, (await updater.DownloadAsync(new())).Stage);
            Assert.True((await updater.ApplyUpdateAsync()).Launched);
        }
        var next = await new AtomicSettingsStore(config).GetAsync();
        Assert.Null(next.Warning);
        Assert.True(next.Settings.HasIpPurityApiKey);
        Assert.Equal(Node, next.Settings.Profiles[1]);
        var reopened = new DpapiCredentialStore(secrets);
        Assert.Equal(proxy, await reopened.GetAsync(Node.Id));
        Assert.Equal(key, await reopened.GetAsync(Profile.PurityCredentialId));
        Assert.Equal(settings, File.ReadAllBytes(settingsPath));
        Assert.Equal(encrypted, File.ReadAllBytes(credentialsPath));
    }

    [Fact]
    public async Task CredentialFreeImportRestoresFullPreImportSnapshot()
    {
        var store = new AtomicSettingsStore(root.FullName);
        var backups = new ConfigBackupService(store);
        var original = await store.UpdateAsync(s => s with
        {
            UpdatePreferences = new(UpdateRouteMode.DirectGitHub, AutoCheckOnStartup: true),
            Profiles = [Profile.Direct, Node with { HasCredential = false, UsernameHint = null }]
        });
        var before = JsonSerializer.Serialize(original.Settings);
        var export = ConfigBackupService.Export(RelaySettings.Default with
            { Profiles = [Profile.Direct, Node], HasIpPurityApiKey = true });
        Assert.Contains("\"containsCredentials\":false", export);
        Assert.Contains("\"hasIpPurityApiKey\":false", export);
        Assert.DoesNotContain("fixture-user", export);
        var preview = backups.PreviewImport(export, "new.json");
        Assert.True(preview.NeedsCredentialReentry);
        var imported = await backups.ApplyImportAsync(preview.Token);
        Assert.False(imported.Config.Settings.Profiles[1].HasCredential);
        Assert.False(imported.Config.Settings.UpdatePreferences.AutoCheckOnStartup);
        Assert.StartsWith("pre-import-", imported.RollbackBackupFile);
        await backups.RestoreBackupAsync(imported.RollbackBackupFile);
        Assert.Equal(before, JsonSerializer.Serialize((await new AtomicSettingsStore(root.FullName).GetAsync()).Settings));
    }
}
