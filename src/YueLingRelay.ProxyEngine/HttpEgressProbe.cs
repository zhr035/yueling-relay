using System.Diagnostics;
using System.Net;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.ProxyEngine;

public sealed class HttpEgressProbe(IUpstreamConnector connector) : IEgressProbe
{
    private static readonly string[] Sources = ["https://ipinfo.io/json", "https://api.ip.sb/geoip", "https://ipwho.is/"];

    public async Task<EgressIdentity> ProbeAsync(RouteSnapshot route, bool direct, IPEndPoint? listener, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        foreach (var url in Sources)
        {
            UpstreamConnection? tunnel = null;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
            attempt.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var client = new HttpClient(new SocketsHttpHandler
                {
                    UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
                    ConnectCallback = async (context, token) =>
                    {
                        tunnel = await connector.ConnectAsync(direct ? Profile.Direct.ToRoute() : route,
                            new(context.DnsEndPoint.Host, 443), listener ?? new(IPAddress.Loopback, 0), token);
                        return tunnel.Stream;
                    }
                }) { MaxResponseContentBufferSize = 32768 };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("YueLingRelay/2.1");
                using var doc = JsonDocument.Parse(await client.GetByteArrayAsync(url, attempt.Token));
                var root = doc.RootElement;
                string? Field(string key) => root.TryGetProperty(key, out var v) && v.ValueKind is
                    JsonValueKind.Number or JsonValueKind.String && v.ToString().Length <= 160 ? v.ToString() : null;
                var country = Field("country_code") ?? Field("country");
                if (!IPAddress.TryParse(Field("ip"), out var ip) || country is not { Length: 2 } ||
                    !country.All(char.IsAsciiLetter)) throw new InvalidDataException();
                var region = Field("region");
                string? org = Field("org") ?? Field("organization");
                string? asn = Field("asn") ?? (org?.StartsWith("AS", StringComparison.Ordinal) == true ? org.Split(' ')[0] : null);
                if (root.TryGetProperty("connection", out var connection) && connection.ValueKind == JsonValueKind.Object)
                {
                    root = connection;
                    org ??= Field("org");
                    asn ??= Field("asn");
                }
                return new(ip.ToString(), country.ToUpperInvariant(), region, asn, org, DateTimeOffset.UtcNow);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                for (Exception? cause = e; cause != null; cause = cause.InnerException)
                    if (cause is ProxyException { Code: ErrorCode.YL3010 or ErrorCode.YL3011 or ErrorCode.YL3013 } auth)
                        throw new ProxyException(auth.Code, HandshakeStage.Auth);
                Trace.TraceWarning("Egress source unavailable: {0}", e.GetType().Name);
                if (limit.IsCancellationRequested) break;
            }
            finally { tunnel?.Dispose(); }
        }
        throw new ProxyException(ErrorCode.YL3012);
    }
}
