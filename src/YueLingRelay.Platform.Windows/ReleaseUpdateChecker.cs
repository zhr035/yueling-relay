using System.Text.Json;
using System.Text.RegularExpressions;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class ReleaseUpdateChecker(HttpMessageHandler? handler = null)
{
    private const string Current = VersionInfo.CurrentVersion;
    private const string Latest = "https://api.github.com/repos/zhr035/yueling-relay/releases/latest";
    private const string Releases = "https://github.com/zhr035/yueling-relay/releases";

    public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
    {
        static UpdateCheckResult Failure(string error) => new(Current, null, false, Releases, null, null, error);
        using var client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false },
            disposeHandler: handler == null) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        client.DefaultRequestHeaders.UserAgent.ParseAdd("YueLingRelay/" + Current);
        try
        {
            using var response = await client.GetAsync(Latest, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Failure($"HTTP {(int)response.StatusCode}");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            var root = doc.RootElement;
            string? Field(string key) => root.TryGetProperty(key, out var value) ? value.GetString() : null;
            var tag = Field("tag_name");
            if (tag == null || !Regex.IsMatch(tag, @"\Av?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z",
                    RegexOptions.NonBacktracking) || !Version.TryParse(tag.TrimStart('v'), out var latest))
                return Failure("InvalidVersion");
            DateTimeOffset? published = root.TryGetProperty("published_at", out var stamp) &&
                stamp.ValueKind == JsonValueKind.String && stamp.TryGetDateTimeOffset(out var at) ? at.ToUniversalTime() : null;
            var summary = Field("body") ?? Field("name");
            return new(Current, latest.ToString(), latest > Version.Parse(Current), Releases + "/tag/" + tag,
                published, summary is { Length: > 2048 } ? summary[..2048] : summary, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Failure("Timeout"); }
        catch (TimeoutException) { return Failure("Timeout"); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return Failure("NetworkError"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return Failure("InvalidResponse"); }
    }
}
