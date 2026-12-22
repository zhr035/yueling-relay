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

public static class RoutingRulePresets
{
    public static RoutingRule[] CreateOpenAiSplitRules(string proxyTargetId)
    {
        string[] hosts = ["auth.openai.com", "ws.chatgpt.com", "chatgpt.com", "openai.com", "oaistatic.com", "oaiusercontent.com"];
        return [.. hosts.Select((host, i) => new RoutingRule($"openai-{i}", host, true, 10 + i,
            i < 2 ? MatchType.ExactDomain : MatchType.DomainSuffix, host, RuleAction.Profile, proxyTargetId)),
            new("openai-default", "Direct", true, 10000, MatchType.Default, "", RuleAction.Direct)];
    }
}
