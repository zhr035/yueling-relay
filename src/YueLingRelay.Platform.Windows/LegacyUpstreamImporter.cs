using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class LegacyUpstreamImporter(string? root = null)
{
    public Task<LegacyPreview[]> PreviewAsync(CancellationToken token) => Task.Run(() =>
        new[] { "CodexProxySwitcher", "CodexLauncher" }.Select(name =>
        {
            token.ThrowIfCancellationRequested();
            string source = Path.Combine(root ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                name, "settings.json");
            try
            {
                using var file = File.OpenRead(source);
                if (file.Length > 1024 * 1024) throw new JsonException();
                using var doc = JsonDocument.Parse(file, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var fields = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value,
                    StringComparer.OrdinalIgnoreCase);
                string? Get(string key) => fields.TryGetValue(key, out var v) &&
                    v.ValueKind is JsonValueKind.String or JsonValueKind.Number ? v.ToString().Trim() : null;
                var host = Get("ProxyHost");
                int.TryParse(Get("ProxyPort"), out int port);
                var exe = Get("CodexExePath");
                var url = Get("ProxyUrl");
                string? warning = null;
                var protocol = ProxyProtocol.Http;
                bool conflict = false;
                if (!string.IsNullOrEmpty(url))
                {
                    if (!Uri.TryCreate(url.Contains("://") ? url : "http://" + url, UriKind.Absolute, out var uri) ||
                        uri.Scheme is not ("http" or "https" or "socks5") || uri.Port <= 0)
                        throw new JsonException();
                    protocol = uri.Scheme switch { "socks5" => ProxyProtocol.Socks5, "https" => ProxyProtocol.Https, _ => ProxyProtocol.Http };
                    conflict = (!string.IsNullOrEmpty(host) && !uri.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase))
                        || (Get("ProxyPort") != null && port != uri.Port);
                    if (uri.UserInfo.Length > 0) warning = "YL4102";
                    host = uri.IdnHost;
                    port = uri.Port;
                }
                Profile? profile = null;
                if (!string.IsNullOrEmpty(host))
                {
                    profile = new(Guid.NewGuid().ToString("N"), name, protocol, host, port, "");
                    profile.Validate();
                }
                if (!string.IsNullOrEmpty(exe) && !LocalExecutable.Valid(exe, false)) { exe = null; warning = "YL4103"; }
                return new LegacyPreview(source, true, profile, string.IsNullOrEmpty(exe) ? null : exe, conflict, warning);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { return new LegacyPreview(source, false, null, null, false, null); }
            catch (Exception ex) when (ex is JsonException or ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException or UriFormatException)
            { return new LegacyPreview(source, true, null, null, false, "YL4101"); }
        }).ToArray(), token).WaitAsync(TimeSpan.FromSeconds(3), token);

    public static RelaySettings Import(RelaySettings settings, LegacyPreview preview)
    {
        if (preview.Profile is { } p && !settings.Profiles.Any(other =>
            other.Protocol == p.Protocol && other.Host.Equals(p.Host, StringComparison.OrdinalIgnoreCase) && other.Port == p.Port))
            settings = settings with { Profiles = [.. settings.Profiles, p] };
        if (preview.CodexExePath is { } exe && !settings.CustomInstallations.Contains(exe, StringComparer.OrdinalIgnoreCase))
            settings = settings with { CustomInstallations = [.. settings.CustomInstallations, exe] };
        return settings;
    }
}
