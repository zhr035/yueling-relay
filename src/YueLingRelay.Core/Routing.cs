using System.Globalization;

namespace YueLingRelay.Core;

public sealed record Hotkeys(bool Enabled = false, string ToggleWindow = "Ctrl+Alt+Y",
    string ToggleBridge = "Ctrl+Alt+Shift+Y");
public sealed record FailoverGroup(string Id, string Name, string[] ProfileIds, bool AllowDirectFallback = false);
public enum MatchType { ExactDomain, DomainSuffix, Port, Default }
public enum RuleAction { Direct, Profile, FailoverGroup, Reject }

public sealed record RoutingRule(string Id, string Name, bool Enabled, int Priority, MatchType MatchType,
    string Pattern, RuleAction Action, string? TargetId = null)
{
    public static (int Low, int High) Ports(string pattern)
    {
        var parts = pattern.Split('-');
        if (parts.Length > 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int low)
            || !int.TryParse(parts[^1], NumberStyles.None, CultureInfo.InvariantCulture, out int high)
            || low < 1 || high > 65535 || low > high) throw new ArgumentException("Invalid port range");
        return (low, high);
    }

    private static bool Valid(string id, string name) =>
        id is { Length: > 0 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && !string.IsNullOrWhiteSpace(name) && name.Length <= 96 && !name.Contains('@');

    public void Validate()
    {
        if (!Valid(Id, Name) || !Enum.IsDefined(MatchType) || !Enum.IsDefined(Action) || Pattern == null ||
            (Action is RuleAction.Profile or RuleAction.FailoverGroup ? string.IsNullOrEmpty(TargetId) : TargetId != null))
            throw new ArgumentException("Invalid rule");
        if (MatchType == MatchType.Port) _ = Ports(Pattern);
        else if (MatchType == MatchType.Default ? Pattern.Length != 0 :
            Pattern.Length > 253 || Uri.CheckHostName(Pattern) != UriHostNameType.Dns ||
            Pattern.Split('.').Any(s => s.Length is 0 or > 63 || s[0] == '-' || s[^1] == '-' ||
                !s.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
            throw new ArgumentException("Invalid domain");
    }

    internal static void ValidateAll(RelaySettings settings)
    {
        var profiles = settings.Profiles.Skip(1).Select(p => p.Id).ToHashSet();
        HashSet<string> groups = [], rules = [];
        if (settings.Hotkeys is not { ToggleWindow.Length: <= 64, ToggleBridge.Length: <= 64 } ||
            settings.FailoverGroups is not { Length: <= 256 } || settings.Rules is not { Length: <= 2048 })
            throw new ArgumentException("Invalid routing settings");
        foreach (var group in settings.FailoverGroups)
            if (group == null || !Valid(group.Id, group.Name) || !groups.Add(group.Id) ||
                group.ProfileIds is not { Length: > 0 and <= 255 } || group.ProfileIds.Any(id => !profiles.Contains(id)) ||
                group.ProfileIds.Distinct().Count() != group.ProfileIds.Length)
                throw new ArgumentException("Invalid group");
        foreach (var rule in settings.Rules)
        {
            if (rule == null || !rules.Add(rule.Id) ||
                rule.Action == RuleAction.Profile && !profiles.Contains(rule.TargetId!) ||
                rule.Action == RuleAction.FailoverGroup && !groups.Contains(rule.TargetId!))
                throw new ArgumentException("Invalid rule reference");
            rule.Validate();
        }
    }
}

public sealed record VendorRoute(AiVendor Vendor, RuleAction Action, string TargetId);
public sealed record RuleSupplementPreview(RoutingRule[] Additions, string[] CoveredVendors)
{
    public const int DefaultMaxRules = 2048;
    public string[] Conflicts { get; init; } = [];
    public bool ExceedsRuleLimit { get; init; }
    public int MaxRules { get; init; } = DefaultMaxRules;
    public bool CanApply => Additions.Length > 0 && Conflicts.Length == 0 && !ExceedsRuleLimit;
}

public static class RoutingRulePresets
{
    private static readonly (MatchType Match, string Pattern)[] GoogleRules =
    [
        (MatchType.ExactDomain, "oauth2.googleapis.com"),
        (MatchType.ExactDomain, "www.googleapis.com"),
        (MatchType.ExactDomain, "daily-cloudcode-pa.googleapis.com"),
        (MatchType.DomainSuffix, "generativelanguage.googleapis.com"),
        (MatchType.DomainSuffix, "ai.google.dev"),
        (MatchType.DomainSuffix, "cloudcode-pa.googleapis.com"),
        (MatchType.DomainSuffix, "antigravity.google")
    ];

    private static readonly (MatchType Match, string Pattern)[] CursorRules =
    [
        (MatchType.ExactDomain, "marketplace.cursorapi.com"),
        (MatchType.DomainSuffix, "api2.cursor.sh"),
        (MatchType.DomainSuffix, "cursor.sh"),
        (MatchType.DomainSuffix, "cursor.com")
    ];

    private static readonly (string Label, string IdPrefix, AiVendor[] Vendors, string[] Anchors, (string IdSlug, string Host)[] RequiredExact)[] EssentialSupplements =
    [
        ("Google / Antigravity / Gemini", "supplement-google",
            [AiVendor.Antigravity, AiVendor.Gemini],
            ["cloudcode-pa.googleapis.com", "generativelanguage.googleapis.com", "ai.google.dev", "antigravity.google"],
            [
                ("oauth2", "oauth2.googleapis.com"),
                ("www", "www.googleapis.com"),
                ("daily-cloudcode", "daily-cloudcode-pa.googleapis.com")
            ]),
        ("Cursor", "supplement-cursor",
            [AiVendor.Cursor],
            ["api2.cursor.sh", "cursor.sh", "cursor.com"],
            [("marketplace", "marketplace.cursorapi.com")])
    ];

    public static RoutingRule[] CreateMultiAiPreset(params VendorRoute[] targets)
    {
        if (targets.Length == 0 || targets.DistinctBy(t => t.Vendor).Count() != targets.Length)
            throw new ArgumentException("Invalid vendors");
        List<RoutingRule> rules = [];
        HashSet<(MatchType, string)> seen = [];
        foreach (var target in targets)
        {
            if (target.Action is not (RuleAction.Profile or RuleAction.FailoverGroup))
                throw new ArgumentException("Invalid target");
            (MatchType Match, string Pattern)[] entries = target.Vendor switch
            {
                AiVendor.Codex => [
                    (MatchType.DomainSuffix, "auth.openai.com"),
                    (MatchType.DomainSuffix, "ws.chatgpt.com"),
                    (MatchType.DomainSuffix, "chatgpt.com"),
                    (MatchType.DomainSuffix, "openai.com"),
                    (MatchType.DomainSuffix, "oaistatic.com"),
                    (MatchType.DomainSuffix, "oaiusercontent.com")
                ],
                AiVendor.Claude => [
                    (MatchType.DomainSuffix, "api.anthropic.com"),
                    (MatchType.DomainSuffix, "claude.ai"),
                    (MatchType.DomainSuffix, "anthropic.com"),
                    (MatchType.DomainSuffix, "claude.com"),
                    (MatchType.DomainSuffix, "statsig.anthropic.com")
                ],
                AiVendor.Antigravity or AiVendor.Gemini => GoogleRules,
                AiVendor.Cursor => CursorRules,
                _ => throw new ArgumentException("Unsupported vendor")
            };
            foreach (var (match, host) in entries)
            {
                if (!seen.Add((match, host.ToLowerInvariant()))) continue;
                rules.Add(new($"ai-{rules.Count}", host, true, 10 + rules.Count, match,
                    host, target.Action, target.TargetId));
            }
        }
        return [.. rules, new("ai-default", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)];
    }

    public static RoutingRule[] CreateOpenAiSplitRules(string proxyTargetId)
    {
        string[] hosts = ["auth.openai.com", "ws.chatgpt.com", "chatgpt.com", "openai.com", "oaistatic.com", "oaiusercontent.com"];
        return [.. hosts.Select((host, i) => new RoutingRule($"openai-{i}", host, true, 10 + i,
            i < 2 ? MatchType.ExactDomain : MatchType.DomainSuffix, host, RuleAction.Profile, proxyTargetId)),
            new("openai-default", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)];
    }

    // Suggest only missing exact-domain companion rules for vendors the user already routes via
    // proxy/group rules. Never override existing custom rules, explicit opt-outs or priorities.
    public static RuleSupplementPreview PreviewMissingEssentialRules(RelaySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var existing = settings.Rules;
        if (existing.Length == 0) return new([], []);

        var ordered = existing.OrderBy(r => r.Priority).ToArray();
        var usedIds = existing.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var usedPriorities = existing.Select(r => r.Priority).ToHashSet();
        int defaultIndex = Array.FindIndex(ordered, r => r.Enabled && r.MatchType == MatchType.Default);
        var firstDefault = defaultIndex >= 0 ? ordered[defaultIndex] : null;
        int ceiling = firstDefault?.Priority ?? int.MaxValue;
        // Stable-sort prefix that takes precedence over firstDefault (includes same-priority rules placed earlier).
        var effectiveBeforeDefault = defaultIndex >= 0 ? ordered[..defaultIndex] : ordered;

        static bool MatchesHost(RoutingRule rule, string host) => rule.MatchType switch
        {
            MatchType.ExactDomain => host.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase),
            MatchType.DomainSuffix => host.Equals(rule.Pattern, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + rule.Pattern, StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        List<(string IdBase, string Host, RuleAction Action, string TargetId, string Label)> pending = [];
        foreach (var group in EssentialSupplements)
        {
            if (group.Vendors.All(settings.IsVendorExcluded)) continue;
            var anchor = effectiveBeforeDefault.FirstOrDefault(r => r.Enabled &&
                r.Action is RuleAction.Profile or RuleAction.FailoverGroup &&
                r.TargetId != null &&
                r.MatchType is MatchType.ExactDomain or MatchType.DomainSuffix &&
                group.Anchors.Any(host => MatchesHost(r, host)));
            if (anchor == null) continue;

            foreach (var (slug, host) in group.RequiredExact)
            {
                // Preserve any enabled non-default rule effective before Default (including same-priority rules
                // placed ahead of Default), and respect an explicit disabled rule for this exact host.
                bool alreadyCovered = effectiveBeforeDefault.Any(r => r.Enabled && r.MatchType != MatchType.Default &&
                    (r.MatchType == MatchType.Port
                        ? RoutingRule.Ports(r.Pattern) is var range && 443 >= range.Low && 443 <= range.High
                        : MatchesHost(r, host)));
                bool explicitlyConfigured = existing.Any(r =>
                    r.MatchType is MatchType.ExactDomain or MatchType.DomainSuffix &&
                    r.Pattern.Equals(host, StringComparison.OrdinalIgnoreCase));
                if (alreadyCovered || explicitlyConfigured) continue;
                pending.Add(($"{group.IdPrefix}-{slug}", host, anchor.Action, anchor.TargetId!, group.Label));
            }
        }

        if (pending.Count == 0) return new([], []);
        var coveredVendors = pending.Select(x => x.Label).Distinct().ToArray();

        if (existing.Length + pending.Count > RuleSupplementPreview.DefaultMaxRules)
        {
            return new([], coveredVendors)
            {
                ExceedsRuleLimit = true,
                MaxRules = RuleSupplementPreview.DefaultMaxRules,
                Conflicts =
                [
                    $"Rule limit exceeded: adding {pending.Count} rule(s) would exceed the {RuleSupplementPreview.DefaultMaxRules}-rule maximum ({existing.Length}/{RuleSupplementPreview.DefaultMaxRules} used)."
                ]
            };
        }

        var blockingPortRules = effectiveBeforeDefault
            .Where(r => r.Enabled && r.MatchType == MatchType.Port)
            .ToArray();
        long safeFloor = blockingPortRules.Length > 0
            ? (long)blockingPortRules.Max(r => r.Priority) + 1
            : int.MinValue;
        long upperExclusive = firstDefault != null ? ceiling : (long)int.MaxValue + 1;

        var priorities = TryAllocatePriorities(effectiveBeforeDefault, usedPriorities, safeFloor, upperExclusive, pending.Count);
        if (priorities == null)
        {
            var hostList = string.Join(", ", pending.Select(x => x.Host));
            var blocker = blockingPortRules.Length > 0
                ? string.Join(", ", blockingPortRules.Select(r => $"{r.Name} (port {r.Pattern} @ {r.Priority})"))
                : $"priority floor ({safeFloor})";
            string targetCeiling = firstDefault != null ? $"Default ({ceiling})" : $"max priority ({int.MaxValue})";
            return new([], coveredVendors)
            {
                Conflicts =
                [
                    $"No safe priority slot between {blocker} and {targetCeiling} for {pending.Count} domain rule(s) ({hostList}). Adjust priorities before adding so existing port rules are not overridden."
                ]
            };
        }

        List<RoutingRule> additions = [];
        for (int i = 0; i < pending.Count; i++)
        {
            var item = pending[i];
            string id = item.IdBase;
            for (int n = 2; !usedIds.Add(id); n++) id = $"{item.IdBase}-{n}";
            additions.Add(new(id, item.Host, true, priorities[i], MatchType.ExactDomain,
                item.Host, item.Action, item.TargetId));
        }
        return new([.. additions], coveredVendors);
    }

    public static RelaySettings ApplyMissingEssentialRules(RelaySettings settings)
    {
        var preview = PreviewMissingEssentialRules(settings);
        if (preview.ExceedsRuleLimit || preview.Conflicts.Length > 0)
            throw new ArgumentException(string.Join("; ", preview.Conflicts));
        if (preview.Additions.Length == 0) return settings;
        var next = settings with { Rules = [.. settings.Rules, .. preview.Additions] };
        next.Validate();
        return next;
    }

    private static int[]? TryAllocatePriorities(RoutingRule[] effectiveBeforeDefault, HashSet<int> usedPriorities,
        long safeFloor, long upperExclusive, int count)
    {
        if (safeFloor > int.MaxValue || upperExclusive - safeFloor < count) return null;
        var nonDefaultBelow = effectiveBeforeDefault
            .Where(r => r.MatchType != MatchType.Default)
            .Select(r => (long)r.Priority).ToArray();
        long start = nonDefaultBelow.Length > 0
            ? Math.Max(safeFloor, nonDefaultBelow.Max() + 1)
            : Math.Max(safeFloor, Math.Min(100L, upperExclusive - count));
        if (start + count <= upperExclusive)
        {
            var sequential = Enumerable.Range(0, count).Select(i => (int)(start + i)).ToArray();
            if (sequential.All(p => !usedPriorities.Contains(p))) return sequential;
        }
        List<int> picked = new(count);
        for (long candidate = upperExclusive - 1; candidate >= safeFloor && picked.Count < count; candidate--)
        {
            int p = (int)candidate;
            if (!usedPriorities.Contains(p)) picked.Add(p);
        }
        if (picked.Count < count) return null;
        picked.Reverse();
        return [.. picked];
    }
}
