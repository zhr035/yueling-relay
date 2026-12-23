using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class CodexCliInstallationProvider : IInstallationProvider
{
    public static bool ConfigExists => File.Exists(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml"));

    public Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default) =>
        FindAsync(null, cancellationToken);

    public Task<IReadOnlyList<AppInstallation>> FindAsync(IReadOnlyCollection<AiVendor>? excludedVendors,
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AppInstallation>>(() =>
        {
            var excluded = excludedVendors == null ? null : new HashSet<AiVendor>(excludedVendors);
            var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Select(s => s.Trim().Trim('"'))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin"))
                .Where(s => Path.IsPathFullyQualified(s) && !s.StartsWith(@"\\", StringComparison.Ordinal))
                .Select(Path.TrimEndingDirectorySeparator)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var installs = new List<AppInstallation>();
            (string Stem, InstallationKind Kind, AiVendor Vendor, string Title)[] tools = [
                ("codex", InstallationKind.CodexCli, AiVendor.Codex, "Codex CLI"),
                ("claude", InstallationKind.ClaudeCli, AiVendor.Claude, "Claude Code"),
                ("agy", InstallationKind.AntigravityCli, AiVendor.Antigravity, "Antigravity CLI"),
                ("gemini", InstallationKind.GeminiCli, AiVendor.Gemini, "Gemini CLI")];
            var activeTools = excluded == null ? tools : tools.Where(t => !excluded.Contains(t.Vendor)).ToArray();
            if (activeTools.Length == 0) return installs;
            foreach (var dir in paths)
            foreach (var tool in activeTools)
            foreach (var extension in new[] { ".cmd", ".exe", ".ps1" })
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (tool.Stem == "agy" && extension != ".exe") continue;
                var file = Path.Combine(dir, tool.Stem + extension);
                if (File.Exists(file))
                    installs.Add(new(tool.Kind, file, new(false, extension == ".exe"),
                        Vendor: tool.Vendor, DisplayName: tool.Title));
            }
            return installs;
        }, cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
}

public sealed class DesktopAiInstallationProvider(string? root = null) : IInstallationProvider
{
    public Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default) =>
        FindAsync(null, cancellationToken);

    public Task<IReadOnlyList<AppInstallation>> FindAsync(IReadOnlyCollection<AiVendor>? excludedVendors,
        CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AppInstallation>>(() =>
        {
            var excluded = excludedVendors == null ? null : new HashSet<AiVendor>(excludedVendors);
            var local = root ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            (string File, AiVendor Vendor, string Title)[] apps = [
                (@"Programs\Antigravity\Antigravity.exe", AiVendor.Antigravity, "Antigravity Desktop"),
                (@"Programs\cursor\Cursor.exe", AiVendor.Cursor, "Cursor IDE"),
                (@"AnthropicClaude\claude.exe", AiVendor.Claude, "Claude Desktop"),
                (@"Programs\Claude\Claude.exe", AiVendor.Claude, "Claude Desktop")];
            return apps.Where(x => excluded == null || !excluded.Contains(x.Vendor))
                .Select(x => new AppInstallation(InstallationKind.StandaloneExe, Path.Combine(local, x.File),
                    new(false, true), Vendor: x.Vendor, DisplayName: x.Title))
                .Where(x => LocalExecutable.Valid(x.Executable)).ToArray();
        }, cancellationToken);
}

public static class LegacyUpstreamConfigDetector
{
    public static bool Exists => new[] { "CodexProxySwitcher", "CodexLauncher" }.Any(name => File.Exists(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name, "settings.json")));
}

public sealed class InstallationDiscovery : IInstallationDiscovery
{
    public Task<DiscoveryResult> ScanAsync(CancellationToken cancellationToken = default) =>
        ScanAsync(null, cancellationToken);

    public async Task<DiscoveryResult> ScanAsync(IReadOnlyCollection<AiVendor>? excludedVendors,
        CancellationToken cancellationToken = default)
    {
        var packages = new MsixCodexInstallationProvider().FindAsync(excludedVendors, cancellationToken);
        var cli = new CodexCliInstallationProvider().FindAsync(excludedVendors, cancellationToken);
        var desktop = new DesktopAiInstallationProvider().FindAsync(excludedVendors, cancellationToken);
        var all = await Task.WhenAll(packages, cli, desktop).ConfigureAwait(false);
        bool skipCodex = excludedVendors?.Contains(AiVendor.Codex) == true;
        return await Task.Run(() => new DiscoveryResult(all.SelectMany(group => group).ToArray(),
            !skipCodex && CodexCliInstallationProvider.ConfigExists, LegacyUpstreamConfigDetector.Exists), cancellationToken).ConfigureAwait(false);
    }
}
