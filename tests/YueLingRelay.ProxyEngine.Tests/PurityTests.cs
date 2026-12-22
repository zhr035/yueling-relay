using System.Net;
using System.Text.Json;
using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class PurityTests
{
    private const string Key = "canary+x&y";
    private sealed class Handler : HttpMessageHandler
    {
        public string Pure = """{"ip":"198.51.100.4","countryCode":"JP","country":"Japan","region":"Tokyo","asn":123,"asOrganization":"A\nB","isResidential":true,"fraudScore":7}""";
        public string Fallback = """{"ip":"198.51.100.4","country_code":"JP","connection":{"org":"Amazon","asn":16509}}""";
        public string Location = "JP";
        public int Claude = 401, OpenAi = 401, Gemini = 404, Antigravity = 429, Cursor = 403;
        public string OpenAiLocation = "US";
        public bool Keyed;
        public bool Offline;
        public bool KeyFailure;
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Count);
            if (Offline) throw new HttpRequestException(request.RequestUri!.ToString());
            var url = request.RequestUri!;
            if (url.Host == "api.ipapi.is")
            {
                Keyed = url.Query == "?key=" + Uri.EscapeDataString(Key);
                if (KeyFailure) throw new HttpRequestException(url.AbsoluteUri);
            }
            var (code, text) = url.Host switch
            {
                "my.ippure.com" => (200, Pure),
                "ipwho.is" => (200, Fallback),
                "api.ipapi.is" => (200, """{"ip":"198.51.100.4","location":{"country_code":"US","state":"WA"},"asn":{"asn":15,"org":"canary+x&y","type":"isp"},"company":{"abuser_score":"0.01 (Low)"},"is_tor":true,"is_abuser":true}"""),
                "claude.ai" => (200, $"ip=198.51.100.5\nloc={Location}\ncolo=NRT\n"),
                "chatgpt.com" => (200, $"loc={OpenAiLocation}\ncolo=LAX\n"),
                "api.anthropic.com" => (Claude, ""),
                "api.openai.com" => (OpenAi, ""),
                "generativelanguage.googleapis.com" when request.Method == HttpMethod.Head => (Gemini, ""),
                "cloudcode-pa.googleapis.com" when request.Method == HttpMethod.Head => (Antigravity, ""),
                "api2.cursor.sh" when request.Method == HttpMethod.Head => (Cursor, ""),
                _ => (503, "")
            };
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(text) });
        }
    }

    private static Task<IpPurityReport> Run(Handler handler, string? key = null, CancellationToken ct = default) =>
        new IpPurityChecker(new CompositeUpstreamConnector(), handler).CheckAsync(Profile.Direct, apiKey: key, ct: ct);

    [Theory]
    [InlineData("JP", 401, AiAvailabilityState.Available)]
    [InlineData("HK", 401, AiAvailabilityState.RegionRestricted)]
    [InlineData("JP", 403, AiAvailabilityState.RegionRestricted)]
    [InlineData("JP", 429, AiAvailabilityState.RateLimited)]
    public async Task ResidentialAndEdgeChecks(string location, int code, AiAvailabilityState expected)
    {
        using var handler = new Handler { Location = location, Claude = code };
        var report = await Run(handler);
        Assert.Equal(8, handler.Count);
        Assert.Equal(IpPurityGrade.Clean, report.Grade);
        Assert.Equal(93, report.PurityScore);
        Assert.Equal("AB", report.Organization);
        Assert.Equal("NRT", report.CloudflareColo);
        Assert.False(report.RouteConsistent);
        Assert.Equal([AiVendor.Claude, AiVendor.Codex, AiVendor.Gemini, AiVendor.Antigravity, AiVendor.Cursor],
            report.Services.Select(x => x.Vendor));
        Assert.Equal([expected, AiAvailabilityState.Available, AiAvailabilityState.Available,
            AiAvailabilityState.RateLimited, AiAvailabilityState.Blocked], report.Services.Select(x => x.State));
        Assert.Equal("LAX", report.Services[1].EdgeColo);
    }

    [Theory]
    [InlineData(401, "HK", AiAvailabilityState.RegionRestricted, AiAvailabilityState.Available, AiAvailabilityState.Available)]
    [InlineData(403, "JP", AiAvailabilityState.RegionRestricted, AiAvailabilityState.RegionRestricted, AiAvailabilityState.Blocked)]
    [InlineData(429, "JP", AiAvailabilityState.RateLimited, AiAvailabilityState.RateLimited, AiAvailabilityState.RateLimited)]
    [InlineData(503, "JP", AiAvailabilityState.Unreachable, AiAvailabilityState.Unreachable, AiAvailabilityState.Unreachable)]
    public async Task VendorSpecificCodes(int code, string loc, AiAvailabilityState openAi,
        AiAvailabilityState google, AiAvailabilityState cursor)
    {
        using var handler = new Handler
        {
            OpenAiLocation = loc, OpenAi = code, Gemini = code, Antigravity = code, Cursor = code
        };
        var report = await Run(handler);
        Assert.Equal([openAi, google, google, cursor], report.Services.Skip(1).Select(x => x.State));
    }

    [Fact]
    public async Task OversizedSourceFallsBackWithoutInventedScores()
    {
        using var handler = new Handler();
        handler.Pure += new string(' ', 65536);
        var report = await Run(handler);
        Assert.Equal("ipwho.is (estimated)", report.ProviderSource);
        Assert.Equal(IpNetworkType.Datacenter, report.NetworkType);
        Assert.Equal(IpPurityGrade.Moderate, report.Grade);
        Assert.Null(report.RiskScore);
        Assert.Null(report.PurityScore);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KeyIsNeverReturnedEvenWhenReflectedOrThrown(bool fail)
    {
        using var handler = new Handler { KeyFailure = fail };
        var report = await Run(handler, Key);
        Assert.True(handler.Keyed);
        Assert.Equal(!fail, report.HasDeepIntel);
        Assert.Equal(fail ? IpPurityGrade.Clean : IpPurityGrade.HighRisk, report.Grade);
        Assert.DoesNotContain("canary", JsonSerializer.Serialize(report));
    }

    [Fact]
    public async Task OfflineAndUserCancellationAreDistinct()
    {
        using var handler = new Handler { Offline = true };
        var report = await Run(handler);
        Assert.Equal(IpPurityGrade.Unknown, report.Grade);
        Assert.Null(report.RouteConsistent);
        Assert.NotNull(report.Error);
        Assert.All(report.Services, service => Assert.Equal(AiAvailabilityState.Unreachable, service.State));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(handler, ct: new CancellationToken(true)));
    }
}
