using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YueLingRelay.Core;
using static YueLingRelay.Platform.Windows.ReleaseUpdateChecker;
using static YueLingRelay.Platform.Windows.VerifiedFilePath;

namespace YueLingRelay.Platform.Windows;

public sealed record UpdateLaunchResult(bool Launched, string Path);

public sealed class UpdateInstallerService(ReleaseUpdateChecker checker, string? root = null,
    Action<ProcessStartInfo>? launch = null, Action? onLaunched = null,
    Func<CancellationToken, Task<IProxyBridge?>>? temporaryBridge = null) : IAsyncDisposable
{
    private const int MaxBytes = 200 * 1024 * 1024;
    private readonly string directory = Path.Combine(root ?? AppDataRootResolver.DataRoot(), "updates");
    private readonly Lock gate = new();
    private volatile UpdateDownloadStatus status = new(UpdateDownloadStage.Idle);
    private volatile UpdateCheckResult? latest;
    private CancellationTokenSource? cancellation;
    private Task<UpdateDownloadStatus>? worker;
    private bool disposed;
    private string? verifiedPath;
    public UpdateDownloadStatus Status
    {
        get
        {
            lock (gate)
            {
                var snapshot = status;
                // Do not advertise readiness until the worker has released its leases.
                return snapshot.Stage == UpdateDownloadStage.ReadyToInstall && worker is { IsCompleted: false }
                    ? snapshot with { Stage = UpdateDownloadStage.Verifying } : snapshot;
            }
        }
    }
    public UpdateCheckResult? Latest => latest;

    private async Task<IProxyBridge?> AcquireAsync(UpdatePreferences preferences, IPEndPoint? bridge, CancellationToken ct)
    {
        if (preferences.RouteMode != UpdateRouteMode.ProxyFirst || bridge != null || temporaryBridge == null) return null;
        try { return await temporaryBridge(ct); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or System.Net.Sockets.SocketException)
        {
            Trace.TraceWarning("Update bridge unavailable: {0}", e.GetType().Name);
            return null;
        }
    }

    private static IPEndPoint? Endpoint(IPEndPoint? bridge, IProxyBridge? owned) =>
        bridge ?? (IPEndPoint.TryParse(owned?.Status.Address ?? "", out var local) ? local : null);

    public async Task<UpdateCheckResult> CheckAsync(UpdatePreferences preferences, IPEndPoint? bridge, CancellationToken ct)
    {
        await using var owned = await AcquireAsync(preferences, bridge, ct);
        return latest = await checker.CheckAsync(preferences, Endpoint(bridge, owned), ct);
    }

    public Task<UpdateDownloadStatus> DownloadAsync(UpdatePreferences preferences, IPEndPoint? bridge = null,
        string? assetKind = null, CancellationToken ct = default)
    {
        preferences.Validate();
        if (assetKind is not (null or "Installer" or "Portable")) throw new ArgumentException(nameof(assetKind));
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (worker is { IsCompleted: false }) return worker;
            if (status.Stage == UpdateDownloadStage.Launching) throw UnsafeUpdate();
            cancellation?.Dispose();
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = cancellation.Token;
            verifiedPath = null;
            status = new(UpdateDownloadStage.Checking);
            var release = latest;
            return worker = Task.Run(() => RunAsync(preferences, bridge, assetKind, release, token));
        }
    }

    public UpdateDownloadStatus Cancel()
    {
        lock (gate)
        {
            if (worker is { IsCompleted: false }) cancellation?.Cancel();
            return status;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? pending;
        lock (gate)
        {
            disposed = true;
            cancellation?.Cancel();
            pending = worker;
        }
        if (pending != null) await pending;
        lock (gate) { cancellation?.Dispose(); cancellation = null; }
    }

    private UpdateDownloadStatus Failed(ErrorCode code) => status = status with
    {
        Stage = UpdateDownloadStage.Failed, Error = code.ToString(), ErrorCode = code, VerifiedSha256 = null
    };

    private async Task<UpdateDownloadStatus> RunAsync(UpdatePreferences preferences, IPEndPoint? bridge,
        string? assetKind, UpdateCheckResult? release, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            using var parent = OpenDirectoryLease(directory, create: true);
            await using var owned = await AcquireAsync(preferences, bridge, ct);
            bridge = Endpoint(bridge, owned);
            if (release == null || release.Error != null)
                release = latest = await checker.CheckAsync(preferences, bridge, ct);
            if (release.Error == "Timeout") return Failed(ErrorCode.YL3004);
            if (release.Error == "NetworkError" || release.Error?.StartsWith("HTTP ", StringComparison.Ordinal) == true)
                return Failed(ErrorCode.YL3012);
            bool installer = assetKind == "Installer" || assetKind == null && release.InstallerAssetName != null;
            var url = installer ? release.InstallerDownloadUrl : release.PortableDownloadUrl;
            var name = installer ? release.InstallerAssetName : release.PortableAssetName;
            status = status with { TargetVersion = release.LatestVersion, AssetName = name };
            var declared = installer ? release.InstallerSizeBytes : release.PortableSizeBytes;
            if (release.LatestVersion == null || !release.HasUpdate || name == null || url == null || release.ChecksumsDownloadUrl == null ||
                declared is <= 0 or > MaxBytes) throw UnsafeUpdate();
            var (expected, manifestHash) = await checker.FetchAsync(release.ChecksumsDownloadUrl, preferences, bridge,
                (content, route, token) => ChecksumAsync(content, route, name, token), ct);
            await checker.FetchAsync(Attestations + expected, preferences, bridge, async (content, route, token) =>
            {
                status = status with { ProvenanceSource = route };
                var response = await ReadBoundedAsync(content, 1024 * 1024, token);
                checker.Verifier.Verify(response, release.LatestVersion, name, expected, manifestHash);
                token.ThrowIfCancellationRequested();
                return status = status with { ProvenanceVerified = true };
            }, ct);
            var completed = await checker.FetchAsync(url, preferences, bridge, (content, route, token) =>
                SaveAsync(parent, content, name, route, declared, expected, token), ct);
            return status = completed;
        }
        catch (ProxyException e) { return Failed(e.Code); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        { return Failed(ErrorCode.YL4104); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        { return status = status with { Stage = UpdateDownloadStage.Cancelled }; }
        catch (Exception e)
        {
            Trace.TraceWarning("Update failed: {0}", e.GetType().Name);
            return Failed(e is OperationCanceledException or TimeoutException ? ErrorCode.YL3004 :
                e is HttpRequestException or IOException ? ErrorCode.YL3012 : ErrorCode.YL4104);
        }
    }

    private static async Task<ReadOnlyMemory<byte>> ReadBoundedAsync(HttpContent content, int limit, CancellationToken ct)
    {
        var length = content.Headers.ContentLength;
        if (length > limit || length <= 0) throw UnsafeUpdate();
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[(int)(length ?? limit) + 1];
        int count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
        if (count == 0 || count == buffer.Length || length != null && count != length) throw UnsafeUpdate();
        return buffer.AsMemory(0, count);
    }

    private async Task<(string Asset, string Manifest)> ChecksumAsync(HttpContent content, string route, string name, CancellationToken ct)
    {
        status = status with { ChecksumSource = route };
        var bytes = await ReadBoundedAsync(content, 65536, ct);
        var lines = Encoding.ASCII.GetString(bytes.Span).Split('\n');
        string? expected = null;
        foreach (var line in lines)
        {
            if (!line.TrimEnd('\r').EndsWith(name, StringComparison.Ordinal)) continue;
            var match = Regex.Match(line, @"\A([a-f0-9]{64})[ \t]+\*?" + Regex.Escape(name) + @"\r?\z",
                RegexOptions.NonBacktracking);
            if (!match.Success || expected != null) throw UnsafeUpdate();
            expected = match.Groups[1].Value;
        }
        return (expected ?? throw UnsafeUpdate(), Convert.ToHexStringLower(SHA256.HashData(bytes.Span)));
    }

    private async Task<UpdateDownloadStatus> SaveAsync(DirectoryLease parent, HttpContent content, string name,
        string route, long? declared, string expected, CancellationToken ct)
    {
        var size = content.Headers.ContentLength;
        if (size is <= 0 or > MaxBytes || declared != null && size != null && size != declared) throw UnsafeUpdate();
        size ??= declared;
        status = status with { Stage = UpdateDownloadStage.Downloading, RouteUsed = route, TotalBytes = size,
            DownloadedBytes = 0, BytesPerSecond = 0, ProgressPercent = 0 };
        var temp = Guid.NewGuid().ToString("N") + ".tmp";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = await content.ReadAsStreamAsync(ct);
        using var file = Guard(() => parent.OpenFile(temp, FileMode.CreateNew, write: true, deleteAccess: true));
        try
        {
            var buffer = new byte[65536];
            var clock = Stopwatch.StartNew();
            long total = 0;
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(TimeSpan.FromSeconds(20));
                int read;
                try { read = await source.ReadAsync(buffer, idle.Token); }
                catch (HttpIOException e) when (e.HttpRequestError == HttpRequestError.ResponseEnded && !ct.IsCancellationRequested)
                {
                    // A framed HTTP response may signal truncation by exception instead of EOF.
                    throw UnsafeUpdate();
                }
                if (read == 0) break;
                total += read;
                if (total > MaxBytes || total > size) throw UnsafeUpdate();
                file.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
                status = status with { DownloadedBytes = total, ProgressPercent = size > 0 ? total * 100d / size.Value : 0,
                    BytesPerSecond = total * 1000 / Math.Max(1, clock.ElapsedMilliseconds) };
            }
            status = status with { Stage = UpdateDownloadStage.Verifying };
            file.Flush(flushToDisk: true);
            var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (total == 0 || size != null && total != size || actual != expected) throw UnsafeUpdate();
            ct.ThrowIfCancellationRequested();
            parent.Rename(file, temp, name, replace: true);
            verifiedPath = parent.VerifyFile(file, name);
            return status with { Stage = UpdateDownloadStage.ReadyToInstall, TotalBytes = total,
                ProgressPercent = 100, VerifiedSha256 = actual };
        }
        catch
        {
            DeleteHandle(file);
            throw;
        }
    }

    public bool OpenDirectory(Action<string> open)
    {
        using var parent = OpenDirectoryLease(directory, create: true);
        open(parent.FinalDirectory);
        return true;
    }

    private DirectoryLease LeaseForApply()
    {
        try { return OpenDirectoryLease(directory, create: true); }
        catch (ProxyException e)
        {
            lock (gate)
            {
                if (status.Stage == UpdateDownloadStage.ReadyToInstall) Failed(e.Code);
            }
            throw;
        }
    }

    public async Task<UpdateLaunchResult> ApplyUpdateAsync(bool silent = false, CancellationToken ct = default)
    {
        using var parent = LeaseForApply();
        UpdateDownloadStatus ready;
        lock (gate)
        {
            ready = status;
            if (disposed || worker is { IsCompleted: false } || ready.Stage != UpdateDownloadStage.ReadyToInstall ||
                !ready.ProvenanceVerified || ready.AssetName == null || ready.VerifiedSha256 == null) throw UnsafeUpdate();
            if (ready.AssetName.EndsWith("-portable.zip", StringComparison.Ordinal))
                return new(false, parent.FinalDirectory);
            if (verifiedPath == null || !ready.AssetName.EndsWith("-Setup.exe", StringComparison.Ordinal)) throw UnsafeUpdate();
            status = ready with { Stage = UpdateDownloadStage.Launching };
        }
        try
        {
            string? path = null;
            using var file = Guard(() => parent.OpenFile(ready.AssetName, FileMode.Open, false, false, actual => path = actual));
            if (path == null || !SamePath(path, verifiedPath) || file.Length is <= 0 or > MaxBytes || file.Length != ready.DownloadedBytes ||
                Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)) != ready.VerifiedSha256) throw UnsafeUpdate();
            // Pin the verified name without write/delete sharing across CreateProcess.
            using var pin = Guard(() => parent.OpenFile(ready.AssetName, FileMode.Open, false, false));
            file.Dispose();
            ct.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo(path) { UseShellExecute = false };
            if (silent)
            {
                info.ArgumentList.Add("/SILENT");
                info.ArgumentList.Add("/CLOSEAPPLICATIONS");
                info.ArgumentList.Add("/RESTARTAPPLICATIONS");
            }
            if (launch != null) launch(info);
            else
            {
                using var process = Process.Start(info) ?? throw UnsafeUpdate();
            }
            onLaunched?.Invoke();
            return new(true, path);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { status = ready; throw; }
        catch (ProxyException e) { Failed(e.Code); throw; }
        catch (Exception e)
        {
            Trace.TraceWarning("Update launch failed: {0}", e.GetType().Name);
            Failed(ErrorCode.YL4104);
            throw UnsafeUpdate();
        }
    }
}
