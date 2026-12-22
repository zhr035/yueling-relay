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

    [Fact]
    public void StableErrorCodes()
    {
        foreach (var error in Enum.GetValues<ErrorCode>())
        {
            Assert.InRange((int)error, 1001, 3999);
            Assert.Equal($"YL{(int)error}", error.ToString());
        }
    }
}
