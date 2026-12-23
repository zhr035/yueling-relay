using System.Net;

namespace YueLingRelay.Core;

public sealed record ChangelogEntry(string Version, string[] HighlightsZh, string[] HighlightsEn);
public sealed record VersionInfo(string Version, ChangelogEntry[] Changelog, string UpgradeNoteZh, string UpgradeNoteEn,
    string RollbackNoteZh, string RollbackNoteEn)
{
    public const string CurrentVersion = "2.2.1";
    public static VersionInfo Current => new(CurrentVersion, [
        ChangelogCatalog.WaveA,
        new("2.2.0", ["出口 IP 风险预估和五项 AI 服务可达性检测", "多线路更新下载与安装前 SHA-256 复核"],
            ["Exit IP risk estimates and reachability checks for five AI services",
             "Multi-route update downloads with SHA-256 revalidation before installation"]),
        new("2.1.0", ["独立客户端通道与五厂商网络诊断", "逐事件用量、订阅预测与无凭据备份"],
            ["Client channels and diagnostics for five vendors", "Event-based usage, subscription forecasts and credential-free backups"]),
        new("2.0.0", ["出口守护与本地用量统计", "订阅台账"], ["Egress protection and local usage", "Subscription ledger"]),
        new("1.0.0", ["回环代理桥与隔离启动"], ["Loopback bridge and isolated launch"])
    ], "升级前备份配置。导入备份后需重新输入代理凭据。", "Back up settings before upgrading. Re-enter proxy credentials after import.",
        "回退时使用旧版本对应的配置快照。", "Restore settings saved with the previous version when rolling back.");
}

public sealed record UpdateCheckResult(string CurrentVersion, string? LatestVersion, bool HasUpdate,
    string ReleaseUrl, DateTimeOffset? PublishedAtUtc, string? Summary, string? Error,
    string? RouteUsed = null, string? InstallerAssetName = null, string? InstallerDownloadUrl = null,
    long? InstallerSizeBytes = null, string? PortableAssetName = null, string? PortableDownloadUrl = null,
    string? ChecksumsDownloadUrl = null, bool IsInstalledMode = false, long? PortableSizeBytes = null);

public static class ChangelogCatalog
{
    public static ChangelogEntry WaveA => new(VersionInfo.CurrentVersion,
        ["修复 Google/Cursor 精确域名与独立通道规则继承、无损补齐冲突与上限保护", "Antigravity Desktop 动态 --proxy-server、退出依赖保护、正常断开 YL3001 归类与全入口按厂商排除"],
        ["Fixed Google/Cursor exact domains, isolated-channel rule inheritance, and conflict-safe rule supplement",
         "Dynamic Antigravity Desktop --proxy-server, exit dependency warnings, accurate YL3001 classification, and cross-entry vendor exclusions"]);
}

public enum UpdateRouteMode { ProxyFirst, DirectGitHub, Mirror }
public enum UpdateMirrorPreset { GhFast, GhProxy, Custom }
public enum UpdateDownloadStage { Idle, Checking, Downloading, Verifying, ReadyToInstall, Launching, Failed, Cancelled }

public sealed record UpdateDownloadStatus(UpdateDownloadStage Stage, string? TargetVersion = null,
    string? AssetName = null, string? RouteUsed = null, long DownloadedBytes = 0, long? TotalBytes = null,
    double ProgressPercent = 0, long BytesPerSecond = 0, string? VerifiedSha256 = null,
    string? ChecksumSource = null, string? Error = null, ErrorCode? ErrorCode = null,
    string? ProvenanceSource = null, bool ProvenanceVerified = false);

public sealed record UpdatePreferences(UpdateRouteMode RouteMode = UpdateRouteMode.ProxyFirst,
    UpdateMirrorPreset MirrorPreset = UpdateMirrorPreset.GhFast, string? CustomMirrorPrefix = null,
    bool AutoCheckOnStartup = false)
{
    public void Validate()
    {
        if (!Enum.IsDefined(RouteMode) || !Enum.IsDefined(MirrorPreset) ||
            MirrorPreset == UpdateMirrorPreset.Custom && CustomMirrorPrefix == null)
            throw new ArgumentException("Invalid update preference");
        if (CustomMirrorPrefix is not { } raw) return;
        if (raw.Length > 128 || raw.Any(x => char.IsWhiteSpace(x) || char.IsControl(x) || x is '@' or '?' or '#' or '\\') ||
            !Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsWellFormedOriginalString() || uri.IsLoopback || uri.Port == 0 || uri.UserInfo.Length != 0 ||
            !ValidHost(uri.IdnHost)) throw new ArgumentException("Invalid mirror prefix");
    }

    private static bool ValidHost(string host)
    {
        if (IPAddress.TryParse(host, out var address)) return IsPublic(address);
        host = host.TrimEnd('.').ToLowerInvariant();
        return Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.') &&
            !host.EndsWith(".localhost") && !host.EndsWith(".local") && !host.EndsWith(".internal");
    }

    // Treat special-use ranges conservatively. The transport checks resolved addresses too.
    private static readonly IPNetwork[] Reserved = Array.ConvertAll(new[] {
        "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
        "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16",
        "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
        "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20"
    }, IPNetwork.Parse);

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 &&
            (address.GetAddressBytes()[0] & 0xe0) != 0x20) return false;
        return !Reserved.Any(range => range.Contains(address));
    }
}
