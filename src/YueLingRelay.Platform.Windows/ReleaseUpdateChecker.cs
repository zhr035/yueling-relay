using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class ReleaseUpdateChecker(HttpMessageHandler? handler = null)
{
    internal SigstoreProvenanceVerifier Verifier { get; init; } = SigstoreProvenanceVerifier.PublicGood;
    internal const string Attestations = "https://api.github.com/repos/zhr035/yueling-relay/attestations/sha256:";
    private const string Current = VersionInfo.CurrentVersion;
    private const string Latest = "https://api.github.com/repos/zhr035/yueling-relay/releases/latest";
    private const string Releases = "https://github.com/zhr035/yueling-relay/releases";
    private const string Download = Releases + "/download/";
    private const string VersionPattern = @"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)";
    private static readonly Regex Tag = new(@"\Av?" + VersionPattern + @"\z", RegexOptions.NonBacktracking);

    private static bool Installed()
    {
        var directory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "YueLingRelay");
        return File.Exists(Path.Combine(directory, "unins000.exe")) || VerifiedFilePath.SamePath(directory, programs) ||
            directory.StartsWith(programs + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static ProxyException UnsafeUpdate() => new(ErrorCode.YL4104);

    public Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default) => CheckAsync(new(), null, ct);

    public async Task<UpdateCheckResult> CheckAsync(UpdatePreferences preferences, IPEndPoint? bridge,
        CancellationToken ct = default)
    {
        UpdateCheckResult Failure(string error) => new(Current, null, false, Releases, null, null, error,
            IsInstalledMode: Installed());
        try
        {
            return await FetchAsync(Latest, preferences, bridge, async (content, route, token) =>
            {
                await content.LoadIntoBufferAsync(1024 * 1024, token);
                using var json = JsonDocument.Parse(await content.ReadAsByteArrayAsync(token));
                var root = json.RootElement;
                string? Field(string key) => root.TryGetProperty(key, out var value) ? value.GetString() : null;
                var tag = Field("tag_name");
                if (tag == null || !Tag.IsMatch(tag) || !Version.TryParse(tag.TrimStart('v'), out var latest))
                    return Failure("InvalidVersion");
                DateTimeOffset? published = root.TryGetProperty("published_at", out var stamp) &&
                    stamp.ValueKind == JsonValueKind.String && stamp.TryGetDateTimeOffset(out var at) ? at.ToUniversalTime() : null;
                var summary = Field("body") ?? Field("name");
                var prefix = $"YueLingRelay-v{latest}-win-x64-";
                string? setup = null, zip = null, sums = null;
                long? size = null, portableSize = null;
                if (root.TryGetProperty("assets", out var assets))
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var asset in assets.EnumerateArray())
                    {
                        var name = asset.GetProperty("name").GetString();
                        if (name != prefix + "Setup.exe" && name != prefix + "portable.zip" && name != "SHA256SUMS.txt") continue;
                        if (!seen.Add(name)) throw UnsafeUpdate();
                        var url = Download + tag + "/" + name;
                        if (!asset.TryGetProperty("browser_download_url", out var link) || link.GetString() != url)
                            throw UnsafeUpdate();
                        long? length = asset.TryGetProperty("size", out var bytes) && bytes.TryGetInt64(out var n) ? n : null;
                        if (name == "SHA256SUMS.txt") sums = url;
                        else if (name.EndsWith(".zip", StringComparison.Ordinal)) (zip, portableSize) = (url, length);
                        else (setup, size) = (url, length);
                    }
                }
                return new UpdateCheckResult(Current, latest.ToString(), latest > Version.Parse(Current), Releases + "/tag/" + tag,
                    published, summary is { Length: > 2048 } ? summary[..2048] : summary, null, route,
                    setup == null ? null : prefix + "Setup.exe", setup, size,
                    zip == null ? null : prefix + "portable.zip", zip, sums, Installed(), portableSize);
            }, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Failure("Timeout"); }
        catch (TimeoutException) { return Failure("Timeout"); }
        catch (ProxyException e) { return Failure(e.Code.ToString()); }
        catch (HttpRequestException e) when (e.StatusCode != null) { return Failure($"HTTP {(int)e.StatusCode}"); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return Failure("NetworkError"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        { return Failure("InvalidResponse"); }
    }

    private sealed record Route(string Name, Uri Target, IPEndPoint? Proxy = null, Uri? Mirror = null);

    private static IEnumerable<Route> Routes(string url, UpdatePreferences preferences, IPEndPoint? bridge)
    {
        preferences.Validate();
        bool attestation = url.StartsWith(Attestations, StringComparison.Ordinal);
        bool officialOnly = attestation || url == Latest || url.EndsWith("/SHA256SUMS.txt", StringComparison.Ordinal);
        if (attestation)
        {
            if (url.Length != Attestations.Length + 64 || !url[Attestations.Length..].All(char.IsAsciiHexDigitLower))
                throw UnsafeUpdate();
        }
        else if (url != Latest)
        {
            if (!url.StartsWith(Download, StringComparison.Ordinal)) throw UnsafeUpdate();
            var parts = url[Download.Length..].Split('/');
            if (parts.Length != 2 || !Tag.IsMatch(parts[0])) throw UnsafeUpdate();
            var prefix = "YueLingRelay-v" + parts[0].TrimStart('v') + "-win-x64-";
            if (parts[1] != prefix + "Setup.exe" && parts[1] != prefix + "portable.zip" && parts[1] != "SHA256SUMS.txt")
                throw UnsafeUpdate();
        }
        var target = new Uri(url);
        if (preferences.RouteMode == UpdateRouteMode.ProxyFirst && bridge != null)
        {
            if (!bridge.Address.Equals(IPAddress.Loopback) || bridge.Port == 0) throw UnsafeUpdate();
            yield return new("ProxyBridge", target, bridge);
        }
        // Never let an asset mirror supply its own trust anchor or release metadata.
        if (officialOnly || preferences.RouteMode != UpdateRouteMode.Mirror)
            yield return new("DirectGitHub", target);
        if (!officialOnly && preferences.RouteMode != UpdateRouteMode.DirectGitHub)
        {
            string prefix = preferences.MirrorPreset switch
            {
                UpdateMirrorPreset.GhFast => "https://ghfast.top/",
                UpdateMirrorPreset.GhProxy => "https://gh-proxy.com/",
                _ => preferences.CustomMirrorPrefix!.TrimEnd('/') + "/"
            };
            var mirror = new Uri(prefix);
            yield return new("Mirror:" + mirror.IdnHost, new Uri(prefix + url), Mirror: mirror);
        }
    }

    private static SocketsHttpHandler Transport(Route route)
    {
        var transport = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, MaxResponseDrainSize = 0,
            UseProxy = route.Proxy != null, Proxy = route.Proxy == null ? null : new WebProxy("http://" + route.Proxy),
            ConnectTimeout = TimeSpan.FromSeconds(10)
        };
        if (route.Proxy == null)
            transport.ConnectCallback = async (context, token) =>
            {
                var endpoint = context.DnsEndPoint;
                var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, token);
                if (addresses.Length == 0 || addresses.Any(a => !UpdatePreferences.IsPublic(a))) throw UnsafeUpdate();
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(addresses, endpoint.Port, token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            };
        return transport;
    }

    internal async Task<T> FetchAsync<T>(string url, UpdatePreferences preferences, IPEndPoint? bridge,
        Func<HttpContent, string, CancellationToken, Task<T>> consume, CancellationToken ct)
    {
        var routes = Routes(url, preferences, bridge).ToArray();
        foreach (var route in routes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var client = new HttpClient(handler ?? Transport(route), handler == null)
                    { Timeout = Timeout.InfiniteTimeSpan };
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(url == Latest && routes.Length > 1 ? 7 : 10));
                client.DefaultRequestHeaders.UserAgent.ParseAdd("YueLingRelay/" + Current);
                bool api = url == Latest || url.StartsWith(Attestations, StringComparison.Ordinal);
                if (api) client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                var target = route.Target;
                for (int hop = 0; ; hop++)
                {
                    using var response = await client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                    if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                    {
                        if (api || hop >= 5 || response.Headers.Location is not { } location ||
                            !Uri.TryCreate(target, location, out var next) || next == target || next.Scheme != "https" ||
                            next.UserInfo.Length != 0 || next.Fragment.Length != 0 ||
                            !(next.IsDefaultPort && (next.IdnHost == "github.com" ||
                                next.IdnHost.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)) ||
                                route.Mirror != null && next.Authority == route.Mirror.Authority)) throw UnsafeUpdate();
                        target = next;
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK)
                        throw new HttpRequestException("Update request failed", null, response.StatusCode);
                    if (!api && !url.EndsWith(".txt", StringComparison.Ordinal))
                        limit.CancelAfter(TimeSpan.FromMinutes(10));
                    return await consume(response.Content, route.Name, limit.Token);
                }
            }
            catch (HttpRequestException e) when (e.GetBaseException() is ProxyException policy)
            { throw new ProxyException(policy.Code); }
            catch (Exception e) when (!ct.IsCancellationRequested && route != routes[^1] &&
                e is not ProxyException && e is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
            { Trace.TraceWarning("Update route {0} failed: {1}", route.Name, e.GetType().Name); }
        }
        throw UnsafeUpdate();
    }
}
