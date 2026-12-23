using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class IpPurityChecker(IUpstreamConnector connector, HttpMessageHandler? handler = null)
{
    internal sealed record VendorProbeSpec(AiVendor Vendor, string DisplayName, string Url, string? EdgeTraceHost = null);

    internal static readonly VendorProbeSpec[] DefaultVendorProbes =
    [
        new(AiVendor.Claude, "Claude", "https://api.anthropic.com/v1/models", "claude.ai"),
        new(AiVendor.Codex, "Codex (OpenAI)", "https://api.openai.com/v1/models", "chatgpt.com"),
        new(AiVendor.Gemini, "Gemini", "https://generativelanguage.googleapis.com/"),
        new(AiVendor.Antigravity, "Antigravity", "https://cloudcode-pa.googleapis.com/"),
        new(AiVendor.Cursor, "Cursor", "https://api2.cursor.sh/")
    ];

    internal VendorProbeSpec[]? VendorProbes { get; init; }
    private const string Disclaimer = "第三方风险预估仅供参考，非厂商官方封禁裁决。匿名探测仅反映当前网络可达性，不保证账号或模型可用。";
    private sealed record Probe(int? Code, string Body, long Ms);
    private sealed record Edge(string? Ip = null, string? Loc = null, string? Colo = null);
    private sealed record Intel(string Ip, string? Country, string? Name, string? Region, string? City,
        string? Asn, string? Org, IpNetworkType Type, bool? Residential, bool? Hosting, bool? Proxy,
        bool? Tor, bool? Abuser, int? Risk, string Source, bool Deep);

    private static bool Restricted(string? loc) => loc is "CN" or "HK" or "MO" or "RU" or "KP" or "IR" or "BY";
    private static string? Clean(string? value, int max = 160)
    {
        if (value == null) return null;
        var text = new string([.. value.Where(c => !char.IsControl(c) && !char.IsSurrogate(c) &&
            char.GetUnicodeCategory(c) != UnicodeCategory.Format).Take(max)]).Trim();
        return text.Length == 0 ? null : text;
    }

    private static string? Ip(string? value) => IPAddress.TryParse(value, out var ip) && !value.Contains('%')
        ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;
    private static string? Code(string? value, int size = 2) =>
        value?.Length == size && value.All(char.IsAsciiLetter) ? value.ToUpperInvariant() : null;

    public async Task<IpPurityReport> CheckAsync(Profile profile, IPEndPoint? listener = null,
        string? appKey = null, string? apiKey = null, CancellationToken ct = default,
        AiVendor[]? excludedVendors = null)
    {
        profile.Validate();
        var excluded = (excludedVendors ?? []).Distinct().ToArray();
        if (excluded.Any(v => !Enum.IsDefined(v) || v == AiVendor.Custom))
            throw new ArgumentException("Invalid excluded vendor");
        var route = profile.ToRoute();
        async Task<Probe> Fetch(string url, bool head = false, bool body = false)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            var clock = Stopwatch.StartNew();
            UpstreamConnection? tunnel = null;
            try
            {
                using var client = new HttpClient(handler ?? new SocketsHttpHandler
                {
                    UseCookies = false, UseProxy = false, AllowAutoRedirect = false, MaxResponseDrainSize = 0,
                    ConnectCallback = async (context, token) =>
                    {
                        tunnel = await connector.ConnectAsync(route, new(context.DnsEndPoint.Host, 443),
                            listener ?? new(IPAddress.Loopback, 0), token);
                        return tunnel.Stream;
                    }
                }, handler == null);
                using var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("YueLingRelay/" + VersionInfo.CurrentVersion);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                var text = "";
                if (body && response.StatusCode == HttpStatusCode.OK)
                {
                    if (response.Content.Headers.ContentLength > 65536) throw new InvalidDataException();
                    await response.Content.LoadIntoBufferAsync(65536, limit.Token);
                    text = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(limit.Token));
                }
                return new((int)response.StatusCode, text, clock.ElapsedMilliseconds);
            }
            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            catch (Exception e)
            {
                // Never propagate a request URI or a provider's error text.
                Trace.TraceWarning("Purity endpoint failed: {0}", e.GetType().Name);
                return new(null, "", clock.ElapsedMilliseconds);
            }
            finally { tunnel?.Dispose(); }
        }

        async Task<Intel?> Lookup()
        {
            var sources = new List<(string Source, string Url)>();
            if (!string.IsNullOrWhiteSpace(apiKey))
                sources.Add(("ipapi.is", "https://api.ipapi.is/?key=" + Uri.EscapeDataString(apiKey)));
            sources.Add(("ippure.com", "https://my.ippure.com/v1/info"));
            sources.Add(("ipwho.is", "https://ipwho.is/"));
            sources.Add(("ipinfo.io", "https://ipinfo.io/json"));
            foreach (var (source, url) in sources)
            {
                var probe = await Fetch(url, body: true);
                if (probe.Body.Length == 0) continue;
                try
                {
                    using var json = JsonDocument.Parse(probe.Body);
                    if (Parse(json.RootElement, source, apiKey) is { } intel) return intel;
                }
                catch (JsonException) { Trace.TraceWarning("Invalid purity JSON from {0}", source); }
            }
            return null;
        }

        async Task<Edge> TraceEdge(string host)
        {
            var trace = await Fetch("https://" + host + "/cdn-cgi/trace", body: true);
            var lines = trace.Body.Split('\n');
            string? Field(string prefix) => lines.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.Ordinal))
                ?[prefix.Length..].Trim();
            return new(Ip(Field("ip=")), Code(Field("loc=")), Code(Field("colo="), 3));
        }

        async Task<AiAvailabilityCheck> Service(AiVendor vendor, string name, string url, Task<Edge>? trace = null)
        {
            var probe = await Fetch(url, head: trace == null);
            var edge = trace == null ? new Edge() : await trace;
            var state = probe.Code switch
            {
                _ when Restricted(edge.Loc) => AiAvailabilityState.RegionRestricted,
                403 => vendor == AiVendor.Cursor ? AiAvailabilityState.Blocked : AiAvailabilityState.RegionRestricted,
                429 => AiAvailabilityState.RateLimited,
                401 or 200 => AiAvailabilityState.Available,
                >= 200 and <= 404 when trace == null => AiAvailabilityState.Available,
                null or >= 500 => AiAvailabilityState.Unreachable,
                _ => AiAvailabilityState.Unknown
            };
            return new(vendor, name, state, probe.Code, edge.Loc, edge.Colo, probe.Ms,
                probe.Code is int n ? $"{state} (HTTP {n})" : state.ToString());
        }

        var activeProbes = (VendorProbes ?? DefaultVendorProbes)
            .Where(p => !excluded.Contains(p.Vendor)).ToArray();
        var intelTask = Lookup();
        var edges = new List<Task<Edge>>();
        var serviceTasks = new List<Task<AiAvailabilityCheck>>();
        foreach (var item in activeProbes)
        {
            Task<Edge>? trace = null;
            if (item.EdgeTraceHost != null)
            {
                trace = TraceEdge(item.EdgeTraceHost);
                edges.Add(trace);
            }
            serviceTasks.Add(Service(item.Vendor, item.DisplayName, item.Url, trace));
        }
        var services = Task.WhenAll(serviceTasks);
        await Task.WhenAll([intelTask, .. edges, services]);
        ct.ThrowIfCancellationRequested();
        var data = await intelTask;
        var edge = edges.Count > 0 ? await edges[0] : new Edge();
        int? score = 100 - data?.Risk;
        var grade = data switch
        {
            null => IpPurityGrade.Unknown,
            _ when data.Tor == true || data.Abuser == true || score < 35 || Restricted(data.Country) => IpPurityGrade.HighRisk,
            _ when data.Hosting == true || score < 60 || data.Proxy == true => IpPurityGrade.Moderate,
            _ when score >= 80 && data.Residential == true => IpPurityGrade.Clean,
            _ when score >= 60 => IpPurityGrade.Good,
            _ => IpPurityGrade.Unknown
        };
        return new(profile.Id, Clean(profile.Name, 96) ?? profile.Id, Clean(appKey, 256), data?.Ip, data?.Country,
            data?.Name, data?.Region, data?.City, data?.Asn, data?.Org, data?.Type ?? IpNetworkType.Unknown,
            data?.Residential, data?.Hosting, data?.Proxy, data?.Tor, data?.Abuser, data?.Risk, score, grade,
            data?.Source ?? "Unknown", data?.Deep ?? false, edge.Ip, edge.Loc, edge.Colo,
            edge.Ip == null || data == null ? null : data.Ip == edge.Ip, await services, DateTimeOffset.UtcNow,
            data == null ? "ExitIntelUnavailable" : null, Disclaimer, excluded);
    }

    private static Intel? Parse(JsonElement root, string source, string? key)
    {
        static JsonElement Get(JsonElement obj, string field) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(field, out var v) ? v : default;
        string? Text(JsonElement obj, string field)
        {
            var value = Get(obj, field);
            if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return null;
            var raw = value.ToString();
            if (!string.IsNullOrEmpty(key) && (raw.Contains(key, StringComparison.Ordinal) ||
                raw.Contains(Uri.EscapeDataString(key), StringComparison.OrdinalIgnoreCase))) return null;
            return Clean(raw);
        }
        bool? Flag(string name) => Get(root, name).ValueKind switch
        {
            JsonValueKind.True => true, JsonValueKind.False => false, _ => null
        };
        if (Flag("success") == false || Get(root, "error").ValueKind is JsonValueKind.True or JsonValueKind.String ||
            Ip(Text(root, "ip")) is not { } ip) return null;
        bool deep = source == "ipapi.is", pure = source == "ippure.com";
        var location = deep ? Get(root, "location") : root;
        var network = Get(root, deep ? "asn" : "connection");
        var company = Get(root, "company");
        var country = Code(Text(location, pure ? "countryCode" : source == "ipinfo.io" ? "country" : "country_code"));
        var org = Text(network, "org") ?? Text(root, "asOrganization") ?? Text(root, "org") ?? Text(company, "name");
        var asn = Text(network, "asn") ?? Text(root, "asn");
        if (asn == null && org?.StartsWith("AS", StringComparison.OrdinalIgnoreCase) == true) asn = org.Split(' ')[0];
        var types = new[] { Text(network, "type")?.ToLowerInvariant(), Text(company, "type")?.ToLowerInvariant() };
        bool? residential = pure && Flag("isBroadcast") == true ? false : Flag("isResidential");
        bool? hosting = Flag("is_datacenter");
        if (types.Contains("hosting") || types.Contains("datacenter") ||
            residential != true && Cloud(asn, org)) hosting = true;
        var type = hosting == true ? IpNetworkType.Datacenter : Flag("is_mobile") == true || types.Contains("mobile")
            ? IpNetworkType.Mobile : residential == true ? IpNetworkType.Residential : types.Contains("isp")
            ? IpNetworkType.Isp : types.Contains("business") ? IpNetworkType.Business : IpNetworkType.Unknown;
        bool? proxy = Flag("is_vpn") | Flag("is_proxy");
        bool? tor = Flag("is_tor"), abuser = Flag("is_abuser");
        int? risk = null;
        if (pure && int.TryParse(Text(root, "fraudScore"), out int n) && n is >= 0 and <= 100) risk = n;
        if (deep && country == null && asn == null && org == null && tor == null &&
            abuser == null && hosting == null && proxy == null) return null;
        if (deep)
        {
            // Local heuristic, not a vendor-supplied fraud score.
            var abuse = Text(company, "abuser_score")?.Split(' ')[0];
            var baseline = type switch
            {
                IpNetworkType.Datacenter => 50, IpNetworkType.Isp or IpNetworkType.Mobile => 10, _ => 25
            };
            if (double.TryParse(abuse, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && ratio is >= 0 and <= 1)
                baseline += (int)Math.Round(ratio * 30);
            risk = tor == true ? 100 : abuser == true ? 90 : Math.Min(100, baseline + (proxy == true ? 45 : 0));
        }
        return new(ip, country, source == "ipinfo.io" ? null : Text(location, "country"),
            Text(location, deep ? "state" : "region"), Text(location, "city"), asn, org, type, residential,
            hosting, proxy, tor, abuser, risk, pure || deep ? source : source + " (estimated)", deep);
    }

    private static bool Cloud(string? asn, string? org)
    {
        string[] names = ["Amazon", "AWS", "Google Cloud", "Google LLC", "Microsoft", "Azure", "DigitalOcean",
            "Vultr", "Linode", "Akamai", "Hetzner", "OVH", "Oracle", "Alibaba", "Tencent", "Cloudflare", "M247", "Datacamp"];
        return asn?.ToUpperInvariant().Replace("AS", "") is "16509" or "14618" or "15169" or "8075" or "14061"
            or "20473" or "63949" or "20940" or "24940" or "16276" or "31898" or "45102" or "132203" or "13335"
            or "9009" or "60068" || names.Any(x => org?.Contains(x, StringComparison.OrdinalIgnoreCase) == true);
    }
}
