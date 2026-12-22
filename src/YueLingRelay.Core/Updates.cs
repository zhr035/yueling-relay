namespace YueLingRelay.Core;

public sealed record ChangelogEntry(string Version, string[] HighlightsZh, string[] HighlightsEn);
public sealed record VersionInfo(string Version, ChangelogEntry[] Changelog, string UpgradeNoteZh, string UpgradeNoteEn,
    string RollbackNoteZh, string RollbackNoteEn)
{
    public const string CurrentVersion = "2.1.0";
    public static VersionInfo Current => new(CurrentVersion, [
        new(CurrentVersion, ["独立客户端通道与五厂商网络诊断", "逐事件用量、订阅预测与无凭据备份"],
            ["Client channels and diagnostics for five vendors", "Event-based usage, subscription forecasts and credential-free backups"]),
        new("2.0.0", ["出口守护与本地用量统计", "订阅台账"], ["Egress protection and local usage", "Subscription ledger"]),
        new("1.0.0", ["回环代理桥与隔离启动"], ["Loopback bridge and isolated launch"])
    ], "升级前备份配置。导入备份后需重新输入代理凭据。", "Back up settings before upgrading. Re-enter proxy credentials after import.",
        "回退时使用旧版本对应的配置快照。", "Restore settings saved with the previous version when rolling back.");
}

public sealed record UpdateCheckResult(string CurrentVersion, string? LatestVersion, bool HasUpdate,
    string ReleaseUrl, DateTimeOffset? PublishedAtUtc, string? Summary, string? Error);
