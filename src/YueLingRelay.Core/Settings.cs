namespace YueLingRelay.Core;

public enum Theme { Dark, Light, System }
public enum PersonaMode { Guardian, Professional }
public sealed record UiPreferences(Theme Theme, string Language, PersonaMode PersonaMode, bool MinimizeToTrayOnClose,
    string BudgetCurrency = "USD", bool OnboardingCompleted = false)
{
    public static UiPreferences Default => new(Theme.Dark, "zh-CN", PersonaMode.Guardian, true);
}

public sealed record Profile(string Id, string Name, ProxyProtocol Protocol, string Host, int Port, string Notes,
    ProxyAuthType AuthType = ProxyAuthType.None, DnsMode DnsMode = DnsMode.Remote,
    bool HasCredential = false, string? UsernameHint = null)
{
    public const string PurityCredentialId = "__yueling_ipapi_key__";

    public RouteSnapshot ToRoute() => new(Protocol == ProxyProtocol.Direct ? new(Protocol) : new(Protocol, Host, Port),
        ProfileId: Id, ProfileName: Name, AuthType: AuthType, DnsMode: DnsMode, HasCredential: HasCredential);

    public static Profile Direct => new("direct", "Direct", ProxyProtocol.Direct, "", 0, "");

    public void Validate()
    {
        if (this == Direct) return;
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 64 || Id == "direct" || Id.Equals(PurityCredentialId, StringComparison.OrdinalIgnoreCase) ||
            !Id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 96 || Notes is not { Length: <= 512 } ||
            Host is not { Length: > 0 and <= 253 } || Host.Contains('@') || Protocol == ProxyProtocol.Direct ||
            !Enum.IsDefined(DnsMode) || !Enum.IsDefined(AuthType) ||
            AuthType != ProxyAuthType.None && AuthType != (Protocol == ProxyProtocol.Socks5 ?
                ProxyAuthType.UsernamePassword : ProxyAuthType.Basic) ||
            Name.Contains('@') || Notes.Contains('@'))
            throw new ArgumentException("Invalid profile");
        _ = new ProxyProfile(Protocol, Host, Port);
    }
}

public sealed record ClientChannelConfig(string AppKey, string DisplayName, AiVendor Vendor,
    string? ProfileId = null, bool IsolateBridge = true, bool UseGlobalRules = false, bool CageGuardEnabled = true)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(AppKey) || AppKey.Length > 256 || AppKey != AppKey.Trim() ||
            AppKey.Any(char.IsControl) || AppKey.Equals("global", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Length > 96 || DisplayName.Any(char.IsControl) ||
            !Enum.IsDefined(Vendor) || ProfileId != null && (ProfileId.Length is 0 or > 64 ||
            !ProfileId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException("Invalid client channel");
    }
}

public sealed record RelaySettings(int SchemaVersion, UiPreferences UiPreferences, string ActiveProfileId,
    Profile[] Profiles, string[] CustomInstallations)
{
    public ClientChannelConfig[] ClientChannels { get; init; } = [];
    public RoutingRule[] Rules { get; init; } = [];
    public FailoverGroup[] FailoverGroups { get; init; } = [];
    public CagePolicy CagePolicy { get; init; } = new();
    public SubscriptionPlan[] Subscriptions { get; init; } = [];
    public bool HasIpPurityApiKey { get; init; }
    public UpdatePreferences UpdatePreferences { get; init; } = new();
    public Hotkeys Hotkeys { get; init; } = new();
    public AiVendor[] ExcludedVendors { get; init; } = [];

    public bool IsVendorExcluded(AiVendor vendor) =>
        vendor != AiVendor.Custom && ExcludedVendors.Contains(vendor);

    // Pure string inspection (no disk I/O) to classify known vendor executables/install dirs even when registered as Custom.
    public static AiVendor InferVendorFromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return AiVendor.Custom;
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.Equals("claude", StringComparison.OrdinalIgnoreCase)) return AiVendor.Claude;
        if (stem.Equals("codex", StringComparison.OrdinalIgnoreCase)) return AiVendor.Codex;
        if (stem.Equals("antigravity", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("agy", StringComparison.OrdinalIgnoreCase)) return AiVendor.Antigravity;
        if (stem.Equals("gemini", StringComparison.OrdinalIgnoreCase)) return AiVendor.Gemini;
        if (stem.Equals("cursor", StringComparison.OrdinalIgnoreCase)) return AiVendor.Cursor;

        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length - 1; i++)
        {
            var seg = segments[i];
            if (seg.Equals("AnthropicClaude", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("Claude", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("claude-code", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("@anthropic-ai", StringComparison.OrdinalIgnoreCase) ||
                seg.StartsWith("Anthropic.Claude_", StringComparison.OrdinalIgnoreCase) ||
                seg.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase))
                return AiVendor.Claude;
            if (seg.Equals("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) ||
                seg.Equals("Codex", StringComparison.OrdinalIgnoreCase) ||
                seg.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase))
                return AiVendor.Codex;
            if (seg.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
                return AiVendor.Antigravity;
            if (seg.Equals("gemini-cli", StringComparison.OrdinalIgnoreCase))
                return AiVendor.Gemini;
            if (seg.Equals("cursor", StringComparison.OrdinalIgnoreCase))
                return AiVendor.Cursor;
        }
        return AiVendor.Custom;
    }

    public bool IsCustomPathExcluded(string? path) => IsVendorExcluded(InferVendorFromPath(path));

    public bool IsInstallationExcluded(AppInstallation app) =>
        IsVendorExcluded(app.Vendor) ||
        (app.Vendor == AiVendor.Custom &&
         (IsCustomPathExcluded(app.Executable) || IsCustomPathExcluded(app.AliasPath)));

    public bool IsChannelExcluded(ClientChannelConfig channel) =>
        IsVendorExcluded(channel.Vendor) ||
        (channel.Vendor == AiVendor.Custom && IsCustomPathExcluded(channel.AppKey));

    public RouteSnapshot Snapshot() => Profiles.Single(x => x.Id == ActiveProfileId).ToRoute() with
    {
        Profiles = [.. Profiles],
        Rules = [.. Rules.OrderBy(r => r.Priority)],
        FailoverGroups = [.. FailoverGroups.Select(g => g with { ProfileIds = [.. g.ProfileIds] })]
    };

    public RouteSnapshot SnapshotFor(ClientChannelConfig? channel)
    {
        if (channel is not { IsolateBridge: true }) return Snapshot();
        var profileId = channel.ProfileId ?? ActiveProfileId;
        return channel.UseGlobalRules
            ? (this with { ActiveProfileId = profileId }).Snapshot()
            : Profiles.Single(p => p.Id == profileId).ToRoute();
    }

    public static RelaySettings Default => new(1, UiPreferences.Default, "direct", [Profile.Direct], []);

    public void Validate()
    {
        if (SchemaVersion != 1 || UiPreferences == null || UiPreferences.Language is not ("zh-CN" or "en-US") ||
            !ReferenceFxCatalog.ValidCurrency(UiPreferences.BudgetCurrency) ||
            !Enum.IsDefined(UiPreferences.Theme) || !Enum.IsDefined(UiPreferences.PersonaMode) ||
            Profiles is not { Length: > 0 and <= 256 } || Profiles[0] != Profile.Direct ||
            Profiles.Any(p => p == null) || Profiles.Select(p => p.Id).Distinct().Count() != Profiles.Length ||
            !Profiles.Any(p => p.Id == ActiveProfileId) || CustomInstallations is not { Length: <= 128 } ||
            CustomInstallations.Distinct(StringComparer.OrdinalIgnoreCase).Count() != CustomInstallations.Length)
            throw new ArgumentException("Invalid settings");
        if (ExcludedVendors is not { Length: <= 16 } ||
            ExcludedVendors.Any(v => !Enum.IsDefined(v) || v == AiVendor.Custom) ||
            ExcludedVendors.Distinct().Count() != ExcludedVendors.Length)
            throw new ArgumentException("Invalid excluded vendors");
        foreach (var p in Profiles) p.Validate();
        if (CagePolicy == null || Subscriptions is not { Length: <= 512 } ||
            Subscriptions.Any(x => x == null) || Subscriptions.DistinctBy(x => x.Id).Count() != Subscriptions.Length)
            throw new ArgumentException("Invalid workspace");
        if (ClientChannels is not { Length: <= 128 }) throw new ArgumentException("Invalid channels");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var channel in ClientChannels)
        {
            if (channel == null || !keys.Add(channel.AppKey) ||
                channel.ProfileId != null && !Profiles.Any(p => p.Id == channel.ProfileId))
                throw new ArgumentException("Invalid channel reference");
            channel.Validate();
        }
        ArgumentNullException.ThrowIfNull(UpdatePreferences);
        UpdatePreferences.Validate();
        CagePolicy.Validate();
        foreach (var plan in Subscriptions) plan.Validate();
        RoutingRule.ValidateAll(this);
    }
}

public sealed record SettingsWarning(string Code, string QuarantinePath, bool RestoredBackup);
public sealed record SettingsResult(RelaySettings Settings, SettingsWarning? Warning);
public sealed record Candidate(string Host, int Port, ProxyProtocol SuggestedProtocol, string ClientHint,
    int LatencyMs, bool AlreadyImported);
public sealed record LegacyPreview(string Source, bool Exists, Profile? Profile, string? CodexExePath,
    bool Conflict, string? Warning);
