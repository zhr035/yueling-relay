using YueLingRelay.Core;
using YueLingRelay.ProxyEngine;

public sealed class VendorTests : ICredentialProvider
{
    private int calls;
    public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct = default)
    {
        Interlocked.Increment(ref calls);
        return Task.FromResult<ProxyCredential?>(null);
    }

    [Theory]
    [InlineData(AiVendor.Codex, "api.openai.com,chatgpt.com,auth.openai.com,ws.chatgpt.com")]
    [InlineData(AiVendor.Claude, "api.anthropic.com,claude.ai")]
    [InlineData(AiVendor.Gemini, "generativelanguage.googleapis.com,oauth2.googleapis.com")]
    [InlineData(AiVendor.Antigravity, "cloudcode-pa.googleapis.com,oauth2.googleapis.com,generativelanguage.googleapis.com")]
    [InlineData(AiVendor.Cursor, "api2.cursor.sh,cursor.com")]
    public void Targets(AiVendor vendor, string hosts)
    {
        var targets = NetworkDoctor.VendorTargets[vendor];
        Assert.Equal(hosts.Split(','), targets.Select(t => t.Host));
        Assert.All(targets, t => Assert.Equal(443, t.Port));
    }

    [Theory]
    [InlineData(true, 5, 11)]
    [InlineData(false, 1, 2)]
    public async Task SharedTargetsAreProbedOnce(bool all, int cards, int probes)
    {
        await using var bridge = new LoopbackProxyBridge();
        var profile = new Profile("id", "Test", ProxyProtocol.Http, "localhost", 1, "", ProxyAuthType.Basic);
        var result = await new NetworkDoctor(this).RunForVendorsAsync(profile, bridge.Status,
            all ? null : [AiVendor.Gemini]);
        Assert.Equal(probes, calls);
        Assert.Equal(cards, result.VendorSummaries.Length);
        Assert.Equal(all ? "All" : "Gemini", result.ScopeVendor);
        Assert.All(result.VendorSummaries, card =>
        {
            Assert.Equal(DiagnosticState.Failed, card.OverallState);
            Assert.Equal(DiagnosticLayer.ProxyConfig, card.FirstFailedLayer);
            Assert.All(card.Endpoints, e =>
            {
                Assert.Equal(card.Vendor, e.Vendor);
                Assert.Equal(ErrorCode.YL3013, e.PrimaryError);
                Assert.Equal("YL3013", e.FailedReason);
            });
        });
    }
}
