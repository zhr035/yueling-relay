using YueLingRelay.Core;

public sealed class ChannelTests
{
    private static readonly ClientChannelConfig Client = new("Claude", "Claude", AiVendor.Claude, "a");
    private static readonly RelaySettings Settings = RelaySettings.Default with
    {
        Profiles = [Profile.Direct, new("a", "A", ProxyProtocol.Http, "localhost", 1234, "")],
        FailoverGroups = [new("g", "Group", ["a"])],
        Rules = [new("r", "All", true, 1, YueLingRelay.Core.MatchType.Default, "", RuleAction.FailoverGroup, "g")],
        ClientChannels = [Client]
    };

    [Fact]
    public void DedicatedRouteOverridesRulesUnlessOptedIn()
    {
        Settings.Validate();
        Assert.Equal("a", Settings.SnapshotFor(Client).ProfileId);
        Assert.Empty(Settings.SnapshotFor(Client).Rules);
        Assert.Empty(Settings.SnapshotFor(Client).FailoverGroups);
        // Isolated channel following global still respects UseGlobalRules == false.
        var followGlobal = Settings.SnapshotFor(Client with { ProfileId = null });
        Assert.Equal("direct", followGlobal.ProfileId);
        Assert.Empty(followGlobal.Rules);
        Assert.Empty(followGlobal.FailoverGroups);
        foreach (var config in new[] { null, Client with { IsolateBridge = false, ProfileId = null },
            Client with { ProfileId = null, UseGlobalRules = true }, Client with { UseGlobalRules = true } })
        {
            var snapshot = Settings.SnapshotFor(config);
            Assert.Equal(config?.ProfileId ?? "direct", snapshot.ProfileId);
            Assert.Single(snapshot.Rules);
            Assert.Equal("a", Assert.Single(Assert.Single(snapshot.FailoverGroups).ProfileIds));
        }
    }

    [Fact]
    public void ChannelBoundariesAndForeignKeys()
    {
        void Bad(params ClientChannelConfig[] channels) =>
            Assert.Throws<ArgumentException>(() => (Settings with { ClientChannels = channels }).Validate());
        Bad(null!);
        Bad([null!]);
        Bad(Client, Client with { AppKey = "CLAUDE" });
        Bad(Client with { AppKey = "global" });
        Bad(Client with { AppKey = " " });
        Bad(Client with { AppKey = new string('x', 257) });
        Bad(Client with { DisplayName = "" });
        Bad(Client with { DisplayName = new string('x', 97) });
        Bad(Client with { Vendor = (AiVendor)100 });
        Bad(Client with { ProfileId = "gone" });
        Bad(Enumerable.Range(1, 129).Select(i => Client with { AppKey = i.ToString() }).ToArray());
        var defaults = new ClientChannelConfig("x", "X", AiVendor.Custom);
        Assert.True(defaults.IsolateBridge && defaults.CageGuardEnabled);
        Assert.False(defaults.UseGlobalRules);
        Assert.Null(defaults.ProfileId);
    }
}
