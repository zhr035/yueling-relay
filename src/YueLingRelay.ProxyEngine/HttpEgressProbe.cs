using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class HttpEgressProbe : IEgressProbe
{
    private static readonly string[] Sources = ["https://ipinfo.io/json", "https://api.ip.sb/geoip", "https://ipwho.is/"];
    private readonly TimeProvider clock;
    private readonly IUpstreamConnector connector;
    private readonly Func<HttpMessageHandler>? handlerFactory;
    internal SharedEgressProbe Shared { get; }

    public HttpEgressProbe(IUpstreamConnector connector, TimeProvider? clock = null)
    {
        this.connector = connector;
        this.clock = clock ?? TimeProvider.System;
        Shared = new(MeasureAsync, this.clock);
    }

    internal HttpEgressProbe(TimeProvider clock, Func<HttpMessageHandler> handlerFactory)
        : this(new CompositeUpstreamConnector(), clock) => this.handlerFactory = handlerFactory;

    private sealed record Cooldown(int Failures, DateTimeOffset Until);
    private readonly Lock sync = new();
    private readonly Dictionary<string, Cooldown> cooldowns = [];

    private void BackOff(string url, TimeSpan? retry)
    {
        lock (sync)
        {
            var prior = cooldowns.GetValueOrDefault(url);
            int failures = Math.Min(7, (prior?.Failures ?? 0) + 1);
            double seconds = retry?.TotalSeconds ?? (5 << (failures - 1));
            var until = clock.GetUtcNow().AddSeconds(Math.Clamp(seconds, 1, 300));
            cooldowns[url] = new(failures, prior?.Until > until ? prior.Until : until);
        }
    }

    public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
        => Shared.ProbeAsync(route, direct, listener, ct);

    public Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener,
        AddressFamily? family, bool bypassCache, CancellationToken ct)
        => Shared.ProbeAsync(route, direct, listener, family, bypassCache, ct);

    private async Task<EgressIdentity> MeasureAsync(RouteSnapshot route, bool direct, IPEndPoint? listener,
        AddressFamily? family, bool bypassCache, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        int linkFailures = 0;
        foreach (var url in Sources)
        {
            ct.ThrowIfCancellationRequested();
            if (limit.IsCancellationRequested) break;
            lock (sync)
                if (cooldowns.GetValueOrDefault(url)?.Until > clock.GetUtcNow()) continue;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
            attempt.CancelAfter(TimeSpan.FromSeconds(3));
            UpstreamConnection? tunnel = null;
            bool connecting = false, connected = false;
            TimeSpan? retry = null;
            try
            {
                using var client = new HttpClient(handlerFactory?.Invoke() ?? new SocketsHttpHandler
                {
                    UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                    ConnectCallback = async (context, token) =>
                    {
                        var target = new Destination(context.DnsEndPoint.Host, 443) { Family = direct ? family : null };
                        connecting = true;
                        tunnel = await connector.ConnectAsync(route, target, listener ?? new(IPAddress.Loopback, 0), token);
                        return tunnel.Stream;
                    },
                    PlaintextStreamFilter = (context, _) =>
                    {
                        connected = true;
                        return ValueTask.FromResult(context.PlaintextStream);
                    }
                }) { MaxResponseContentBufferSize = 32768 };
                client.DefaultRequestHeaders.UserAgent.ParseAdd($"YueLingRelay/{VersionInfo.CurrentVersion}");
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                connected = true;
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var header = response.Headers.RetryAfter;
                    retry = header?.Delta ?? (header?.Date - clock.GetUtcNow());
                }
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(32768, attempt.Token);
                var identity = Parse(await response.Content.ReadAsByteArrayAsync(attempt.Token), family);
                lock (sync)
                    if (cooldowns.GetValueOrDefault(url)?.Until <= clock.GetUtcNow()) cooldowns.Remove(url);
                return identity;
            }
            catch (Exception e)
            {
                ct.ThrowIfCancellationRequested();
                bool linkError = !connected && (connecting || e is HttpRequestException
                    { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError
                        or HttpRequestError.NameResolutionError });
                for (Exception? cause = e; cause != null; cause = cause.InnerException)
                {
                    if (cause is ProxyException { Code: ErrorCode.YL3010 or ErrorCode.YL3011 or ErrorCode.YL3013 } auth)
                        throw new ProxyException(auth.Code, HandshakeStage.Auth);
                    if (cause is ProxyException { Code: ErrorCode.YL3012 or ErrorCode.YL3014 or ErrorCode.YL3015 }
                        or SocketException or System.Security.Authentication.AuthenticationException) linkError = !connected;
                    if (cause is ProxyException { Code: ErrorCode.YL3023 } or TimeoutException or OperationCanceledException)
                        linkError = false;
                }
                if (linkError && !attempt.IsCancellationRequested) linkFailures++;
                else BackOff(url, retry);
                Trace.TraceWarning("Egress source unavailable: {0}", e.GetType().Name);
            }
            finally { tunnel?.Dispose(); }
        }
        throw new ProxyException(linkFailures == Sources.Length && !(direct && family != null)
            ? ErrorCode.YL3012 : ErrorCode.YL3023);
    }

    private EgressIdentity Parse(byte[] body, AddressFamily? family)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string? Field(string key) => root.TryGetProperty(key, out var v) && v.ValueKind is
            JsonValueKind.Number or JsonValueKind.String && v.ToString().Length <= 160 ? v.ToString() : null;
        var country = root.TryGetProperty("country_code", out _) ? Field("country_code") : Field("country");
        if (!root.TryGetProperty("ip", out var raw) || raw.ValueKind != JsonValueKind.String ||
            !EgressValidation.TryAddress(raw.GetString(), out var ip) ||
            family != null && ip.AddressFamily != family || !EgressValidation.ValidCountry(country))
            throw new InvalidDataException();
        var region = Field("region");
        string? org = Field("org") ?? Field("organization");
        string? asn = Field("asn") ?? (org?.StartsWith("AS", StringComparison.Ordinal) == true ? org.Split(' ')[0] : null);
        if (root.TryGetProperty("connection", out var connection) && connection.ValueKind == JsonValueKind.Object)
        {
            root = connection;
            org ??= Field("org");
            asn ??= Field("asn");
        }
        return new(ip.ToString(), country!.ToUpperInvariant(), region, asn, org, clock.GetUtcNow());
    }
}

internal static class EgressValidation
{
    // ISO 3166-1 alpha-2. Reject service placeholders such as ZZ and XX.
    private static readonly HashSet<string> Countries = new(("""
        AD AE AF AG AI AL AM AO AQ AR AS AT AU AW AX AZ BA BB BD BE BF BG BH BI BJ BL BM BN BO BQ BR BS BT BV BW BY BZ
        CA CC CD CF CG CH CI CK CL CM CN CO CR CU CV CW CX CY CZ DE DJ DK DM DO DZ EC EE EG EH ER ES ET FI FJ FK FM FO FR
        GA GB GD GE GF GG GH GI GL GM GN GP GQ GR GS GT GU GW GY HK HM HN HR HT HU ID IE IL IM IN IO IQ IR IS IT JE JM JO JP
        KE KG KH KI KM KN KP KR KW KY KZ LA LB LC LI LK LR LS LT LU LV LY MA MC MD ME MF MG MH MK ML MM MN MO MP MQ MR MS MT MU MV MW MX MY MZ
        NA NC NE NF NG NI NL NO NP NR NU NZ OM PA PE PF PG PH PK PL PM PN PR PS PT PW PY QA RE RO RS RU RW
        SA SB SC SD SE SG SH SI SJ SK SL SM SN SO SR SS ST SV SX SY SZ TC TD TF TG TH TJ TK TL TM TN TO TR TT TV TW TZ
        UA UG UM US UY UZ VA VC VE VG VI VN VU WF WS YE YT ZA ZM ZW
        """).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    internal static bool ValidCountry(string? country) => country is { Length: 2 } &&
        country.All(char.IsAsciiLetter) && Countries.Contains(country);

    internal static bool TryAddress(string? value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IPAddress? ip)
    {
        if (!IPAddress.TryParse(value, out ip) || value.Contains('%') ||
            ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != value) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any);
    }
}
