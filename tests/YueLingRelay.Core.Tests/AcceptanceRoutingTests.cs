using YueLingRelay.Core;
using MatchType = YueLingRelay.Core.MatchType;

public sealed class AcceptanceRoutingTests
{
    private static readonly Profile Upstream = new("clash", "Clash", ProxyProtocol.Http, "127.0.0.1", 7897, "");
    private static readonly Profile Backup = new("backup", "Backup", ProxyProtocol.Http, "127.0.0.1", 7898, "");

    [Fact]
    public void IsolatedChannelFollowingGlobalHonorsUseGlobalRules()
    {
        var rules = RoutingRulePresets.CreateOpenAiSplitRules("clash");
        var settings = RelaySettings.Default with
        {
            ActiveProfileId = "clash",
            Profiles = [Profile.Direct, Upstream, Backup],
            FailoverGroups = [new("grp", "Pool", ["clash", "backup"])],
            Rules = rules
        };
        settings.Validate();

        var isolatedNoRules = new ClientChannelConfig("antigravity", "Antigravity", AiVendor.Antigravity,
            ProfileId: null, IsolateBridge: true, UseGlobalRules: false);
        var noRulesSnapshot = settings.SnapshotFor(isolatedNoRules);
        Assert.Equal("clash", noRulesSnapshot.ProfileId);
        Assert.Empty(noRulesSnapshot.Rules);
        Assert.Empty(noRulesSnapshot.FailoverGroups);

        var isolatedWithRules = isolatedNoRules with { UseGlobalRules = true };
        var withRulesSnapshot = settings.SnapshotFor(isolatedWithRules);
        Assert.Equal("clash", withRulesSnapshot.ProfileId);
        Assert.Equal(rules.Length, withRulesSnapshot.Rules.Length);
        Assert.Single(withRulesSnapshot.FailoverGroups);

        var shared = new ClientChannelConfig("cursor", "Cursor", AiVendor.Cursor,
            ProfileId: null, IsolateBridge: false, UseGlobalRules: false);
        var sharedSnapshot = settings.SnapshotFor(shared);
        Assert.Equal("clash", sharedSnapshot.ProfileId);
        Assert.Equal(rules.Length, sharedSnapshot.Rules.Length);
    }

    [Fact]
    public void MultiAiPresetCoversGoogleAuthCloudCodeAndCursorMarketplace()
    {
        var rules = RoutingRulePresets.CreateMultiAiPreset(
            new(AiVendor.Antigravity, RuleAction.Profile, "clash"),
            new(AiVendor.Gemini, RuleAction.Profile, "backup"),
            new(AiVendor.Cursor, RuleAction.Profile, "clash"),
            new(AiVendor.Codex, RuleAction.Profile, "clash"));

        var settings = RelaySettings.Default with
        {
            Profiles = [Profile.Direct, Upstream, Backup],
            Rules = rules
        };
        settings.Validate();

        // Exact Google auth & Cloud Code domains added for Antigravity/Gemini.
        foreach (var host in new[] { "oauth2.googleapis.com", "www.googleapis.com", "daily-cloudcode-pa.googleapis.com" })
        {
            var matched = Assert.Single(rules, r => r.Pattern == host);
            Assert.Equal(MatchType.ExactDomain, matched.MatchType);
            Assert.Equal("clash", matched.TargetId);
        }

        // Cursor marketplace added while keeping main Cursor domains intact.
        var marketplace = Assert.Single(rules, r => r.Pattern == "marketplace.cursorapi.com");
        Assert.Equal(MatchType.ExactDomain, marketplace.MatchType);
        Assert.Equal("clash", marketplace.TargetId);
        Assert.Contains(rules, r => r.Pattern == "api2.cursor.sh" && r.MatchType == MatchType.DomainSuffix);
        Assert.Contains(rules, r => r.Pattern == "cursor.sh" && r.MatchType == MatchType.DomainSuffix);
        Assert.Contains(rules, r => r.Pattern == "cursor.com" && r.MatchType == MatchType.DomainSuffix);

        // Default Direct rule preserved at priority 10000 (no silent direct bypass).
        var fallback = Assert.Single(rules, r => r.MatchType == MatchType.Default);
        Assert.Equal(RuleAction.Direct, fallback.Action);
        Assert.Equal(10000, fallback.Priority);
    }

    [Fact]
    public void NonDestructiveSupplementAddsMissingDomainsWithoutOverridingCustomRulesOrPriorities()
    {
        // Simulate an existing v2.2.0 config with older multi-AI rules + custom user rule + explicit disabled opt-out.
        RoutingRule[] existing =
        [
            new("custom-reject", "Block OAuth", true, 5, MatchType.ExactDomain, "oauth2.googleapis.com", RuleAction.Reject),
            new("old-ag", "cloudcode-pa.googleapis.com", true, 12, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.FailoverGroup, "grp"),
            new("old-cursor", "cursor.sh", true, 20, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "clash"),
            new("user-optout", "Disable www", false, 30, MatchType.ExactDomain, "www.googleapis.com", RuleAction.Profile, "clash"),
            new("old-default", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)
        ];

        var settings = RelaySettings.Default with
        {
            ActiveProfileId = "clash",
            Profiles = [Profile.Direct, Upstream, Backup],
            FailoverGroups = [new("grp", "Pool", ["clash", "backup"])],
            Rules = existing,
            CagePolicy = new CagePolicy { Enabled = true, RejectDirectLeak = true }
        };
        settings.Validate();

        var preview = RoutingRulePresets.PreviewMissingEssentialRules(settings);
        // oauth2 is covered by user custom Reject rule; www is explicitly present (disabled opt-out).
        // Only daily-cloudcode-pa.googleapis.com (inheriting FailoverGroup "grp") and marketplace.cursorapi.com (Profile "clash") are proposed.
        Assert.Equal(2, preview.Additions.Length);
        var daily = Assert.Single(preview.Additions, r => r.Pattern == "daily-cloudcode-pa.googleapis.com");
        Assert.Equal(MatchType.ExactDomain, daily.MatchType);
        Assert.Equal(RuleAction.FailoverGroup, daily.Action);
        Assert.Equal("grp", daily.TargetId);
        Assert.InRange(daily.Priority, 31, 9999);

        var market = Assert.Single(preview.Additions, r => r.Pattern == "marketplace.cursorapi.com");
        Assert.Equal(MatchType.ExactDomain, market.MatchType);
        Assert.Equal(RuleAction.Profile, market.Action);
        Assert.Equal("clash", market.TargetId);
        Assert.InRange(market.Priority, 31, 9999);

        var updated = RoutingRulePresets.ApplyMissingEssentialRules(settings);
        // Existing rules, priorities, CagePolicy and Default->Direct remain untouched.
        Assert.Equal(existing, updated.Rules[..existing.Length]);
        Assert.True(updated.CagePolicy.Enabled && updated.CagePolicy.RejectDirectLeak);
        // Re-running preview produces zero further additions.
        Assert.Empty(RoutingRulePresets.PreviewMissingEssentialRules(updated).Additions);
    }

    [Fact]
    public void ExcludedVendorsValidationRejectsInvalidValuesAndSkipsSupplement()
    {
        var valid = RelaySettings.Default with { ExcludedVendors = [AiVendor.Cursor, AiVendor.Gemini] };
        valid.Validate();
        Assert.True(valid.IsVendorExcluded(AiVendor.Cursor));
        Assert.False(valid.IsVendorExcluded(AiVendor.Antigravity));
        Assert.False(valid.IsVendorExcluded(AiVendor.Custom));

        Assert.Throws<ArgumentException>(() => (RelaySettings.Default with { ExcludedVendors = [AiVendor.Custom] }).Validate());
        Assert.Throws<ArgumentException>(() => (RelaySettings.Default with { ExcludedVendors = [AiVendor.Cursor, AiVendor.Cursor] }).Validate());
        Assert.Throws<ArgumentException>(() => (RelaySettings.Default with { ExcludedVendors = [(AiVendor)999] }).Validate());

        // When Cursor is excluded, supplement preview does not suggest Cursor rules.
        var cursorOnly = RelaySettings.Default with
        {
            Profiles = [Profile.Direct, Upstream],
            ExcludedVendors = [AiVendor.Cursor],
            Rules =
            [
                new("c1", "cursor.sh", true, 10, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "clash"),
                new("def", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)
            ]
        };
        Assert.Empty(RoutingRulePresets.PreviewMissingEssentialRules(cursorOnly).Additions);
    }

    [Fact]
    public void SupplementBlocksWhenPriorityGapWouldOverrideCustomPortRuleAndSucceedsWithSafeGap()
    {
        RoutingRule[] tight =
        [
            new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "clash"),
            new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "clash"),
            new("r-8443", "Block 8443", true, 3, MatchType.Port, "8443", RuleAction.Reject),
            new("r-def", "Direct", true, 4, MatchType.Default, "", RuleAction.Direct)
        ];
        var tightSettings = RelaySettings.Default with
        {
            ActiveProfileId = "clash",
            Profiles = [Profile.Direct, Upstream],
            Rules = tight
        };
        tightSettings.Validate();

        var blocked = RoutingRulePresets.PreviewMissingEssentialRules(tightSettings);
        Assert.Empty(blocked.Additions);
        Assert.False(blocked.CanApply);
        Assert.False(blocked.ExceedsRuleLimit);
        Assert.NotEmpty(blocked.Conflicts);
        Assert.Contains("8443", blocked.Conflicts[0]);
        Assert.Throws<ArgumentException>(() => RoutingRulePresets.ApplyMissingEssentialRules(tightSettings));

        // With room strictly after Port 8443 (prio 3) and before Default (prio 10), supplement places rules at 4..7.
        var safeSettings = tightSettings with
        {
            Rules = [.. tight[..3], new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct)]
        };
        var ok = RoutingRulePresets.PreviewMissingEssentialRules(safeSettings);
        Assert.True(ok.CanApply);
        Assert.Empty(ok.Conflicts);
        Assert.Equal(4, ok.Additions.Length);
        Assert.All(ok.Additions, r => Assert.InRange(r.Priority, 4, 9));
        var applied = RoutingRulePresets.ApplyMissingEssentialRules(safeSettings);
        Assert.Equal(8, applied.Rules.Length);
    }

    [Fact]
    public void SupplementRespectsSamePriorityRulesAheadOfDefaultAndIgnoresShadowedRulesBehindDefault()
    {
        // Case 1: Port 8443 Reject at priority 10 placed BEFORE Default @ 10 is effective and MUST block unsafe insertion.
        RoutingRule[] samePrioPortBeforeDefault =
        [
            new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "clash"),
            new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "clash"),
            new("r-8443", "Block 8443", true, 10, MatchType.Port, "8443", RuleAction.Reject),
            new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct)
        ];
        var portAhead = RelaySettings.Default with { ActiveProfileId = "clash", Profiles = [Profile.Direct, Upstream], Rules = samePrioPortBeforeDefault };
        var portPreview = RoutingRulePresets.PreviewMissingEssentialRules(portAhead);
        Assert.Empty(portPreview.Additions);
        Assert.False(portPreview.CanApply);
        Assert.NotEmpty(portPreview.Conflicts);
        Assert.Throws<ArgumentException>(() => RoutingRulePresets.ApplyMissingEssentialRules(portAhead));

        // Case 2: DomainSuffix googleapis.com Reject at priority 10 placed BEFORE Default @ 10 covers all 3 Google hosts -> only Cursor marketplace added.
        RoutingRule[] samePrioDomainBeforeDefault =
        [
            new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "clash"),
            new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "clash"),
            new("r-goog", "Block Google", true, 10, MatchType.DomainSuffix, "googleapis.com", RuleAction.Reject),
            new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct)
        ];
        var domainAhead = RelaySettings.Default with { ActiveProfileId = "clash", Profiles = [Profile.Direct, Upstream], Rules = samePrioDomainBeforeDefault };
        var domainPreview = RoutingRulePresets.PreviewMissingEssentialRules(domainAhead);
        Assert.True(domainPreview.CanApply);
        var onlyCursor = Assert.Single(domainPreview.Additions);
        Assert.Equal("marketplace.cursorapi.com", onlyCursor.Pattern);

        // Case 3 (Control): Port 8443 Reject at priority 10 placed AFTER Default @ 10 is shadowed by Default -> does not block supplement.
        RoutingRule[] shadowedPortBehindDefault =
        [
            new("r-cur", "cursor.sh", true, 1, MatchType.DomainSuffix, "cursor.sh", RuleAction.Profile, "clash"),
            new("r-ag", "cloudcode-pa.googleapis.com", true, 2, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "clash"),
            new("r-def", "Direct", true, 10, MatchType.Default, "", RuleAction.Direct),
            new("r-8443", "Shadowed 8443", true, 10, MatchType.Port, "8443", RuleAction.Reject)
        ];
        var portBehind = RelaySettings.Default with { ActiveProfileId = "clash", Profiles = [Profile.Direct, Upstream], Rules = shadowedPortBehindDefault };
        var behindPreview = RoutingRulePresets.PreviewMissingEssentialRules(portBehind);
        Assert.True(behindPreview.CanApply);
        Assert.Equal(4, behindPreview.Additions.Length);
        Assert.All(behindPreview.Additions, r => Assert.InRange(r.Priority, 3, 9));
    }

    [Fact]
    public void SupplementBlocksWhenRuleLimitWouldBeExceeded()
    {
        var rules = new List<RoutingRule>(2048)
        {
            new("anchor-ag", "cloudcode-pa.googleapis.com", true, 1, MatchType.DomainSuffix, "cloudcode-pa.googleapis.com", RuleAction.Profile, "clash")
        };
        for (int i = 0; i < 2046; i++)
            rules.Add(new($"filler-{i}", $"host{i}.example", true, 2 + i, MatchType.ExactDomain, $"host{i}.example", RuleAction.Profile, "clash"));
        rules.Add(new("r-def", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct));

        var settings = RelaySettings.Default with
        {
            ActiveProfileId = "clash",
            Profiles = [Profile.Direct, Upstream],
            Rules = [.. rules]
        };
        settings.Validate();

        var preview = RoutingRulePresets.PreviewMissingEssentialRules(settings);
        Assert.Empty(preview.Additions);
        Assert.True(preview.ExceedsRuleLimit);
        Assert.False(preview.CanApply);
        Assert.NotEmpty(preview.Conflicts);
        Assert.Throws<ArgumentException>(() => RoutingRulePresets.ApplyMissingEssentialRules(settings));
    }

    [Fact]
    public void CustomPathVendorInferenceDetectsKnownVendorsWithoutFalsePositives()
    {
        Assert.Equal(AiVendor.Cursor, RelaySettings.InferVendorFromPath(@"C:\Temp\Cursor.exe"));
        Assert.Equal(AiVendor.Cursor, RelaySettings.InferVendorFromPath(@"C:\Local\Programs\cursor\helper.exe"));
        Assert.Equal(AiVendor.Antigravity, RelaySettings.InferVendorFromPath(@"C:\Users\u\AppData\Local\agy\bin\agy.exe"));
        Assert.Equal(AiVendor.Antigravity, RelaySettings.InferVendorFromPath(@"C:\Local\Programs\Antigravity\Antigravity.exe"));
        Assert.Equal(AiVendor.Gemini, RelaySettings.InferVendorFromPath(@"C:\Users\u\AppData\Roaming\npm\gemini.cmd"));
        Assert.Equal(AiVendor.Codex, RelaySettings.InferVendorFromPath(@"C:\Users\u\AppData\Roaming\npm\codex.exe"));
        Assert.Equal(AiVendor.Custom, RelaySettings.InferVendorFromPath(@"C:\path\to\LaunchCodex.exe"));
        Assert.Equal(AiVendor.Custom, RelaySettings.InferVendorFromPath(@"C:\Fixture\CodexTools\MyTool.exe"));

        var excludedCursor = RelaySettings.Default with { ExcludedVendors = [AiVendor.Cursor] };
        Assert.True(excludedCursor.IsCustomPathExcluded(@"C:\Temp\Cursor.exe"));
        Assert.False(excludedCursor.IsCustomPathExcluded(@"C:\Temp\mytool.exe"));

        var customCursorApp = new AppInstallation(InstallationKind.Custom, @"C:\Temp\Cursor.exe", new(false, true),
            Vendor: AiVendor.Custom, DisplayName: "Cursor");
        Assert.True(excludedCursor.IsInstallationExcluded(customCursorApp));
    }
}
