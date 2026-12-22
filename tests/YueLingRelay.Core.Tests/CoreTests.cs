using YueLingRelay.Core;

public sealed class CoreTests
{
    [Fact]
    public void ExchangeReturnsPreviousAndCannotTear()
    {
        var store = new RouteSnapshotStore();
        var original = store.Current;
        var proxy = new RouteSnapshot(new(ProxyProtocol.Http, "localhost", 3128));
        Assert.Same(original, store.Exchange(proxy));
        Assert.Same(proxy, store.Current);
        Parallel.For(0, 10000, i =>
        {
            store.Exchange(i % 2 == 0 ? original : proxy);
            var current = store.Current;
            Assert.Same(current.Mode == RouteMode.Direct ? original : proxy, current);
        });
    }

    [Theory]
    [InlineData(ProxyProtocol.Http, "user:password@host", 80)]
    [InlineData(ProxyProtocol.Https, "host", 65536)]
    [InlineData(ProxyProtocol.Direct, "host", 0)]
    [InlineData(ProxyProtocol.Socks5, null, 0)]
    public void RejectInvalidProfile(ProxyProtocol protocol, string? host, int port) =>
        Assert.Throws<ArgumentException>(() => new ProxyProfile(protocol, host, port));

    [Theory]
    [InlineData("bad..example")]
    [InlineData("*.example")]
    [InlineData("-bad.example")]
    [InlineData("https://example.com")]
    [InlineData("example.com:443")]
    public void InvalidRuleDomain(string value)
    {
        var rule = new RoutingRule("a", "A", true, 10, YueLingRelay.Core.MatchType.DomainSuffix, value, RuleAction.Direct);
        Assert.Throws<ArgumentException>(() => rule.Validate());
    }

    [Fact]
    public void GroupCannotDisguiseDirectAsMember()
    {
        var settings = RelaySettings.Default with { FailoverGroups = [new("g", "g", ["direct"])] };
        Assert.Throws<ArgumentException>(() => settings.Validate());
    }

    [Fact]
    public void StableErrorCodes()
    {
        foreach (var error in Enum.GetValues<ErrorCode>())
        {
            if (error == ErrorCode.YL4102) Assert.Equal(4102, (int)error);
            else if (error == ErrorCode.YL4104) Assert.Equal(4104, (int)error);
            else Assert.InRange((int)error, 1001, 4002);
            Assert.Equal($"YL{(int)error}", error.ToString());
        }
    }
}
