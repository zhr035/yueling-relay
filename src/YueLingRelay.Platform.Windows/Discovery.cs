using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class CodexCliInstallationProvider : IInstallationProvider
{
    public static bool ConfigExists => File.Exists(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml"));

    public Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AppInstallation>>(() =>
        {
            var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Select(s => s.Trim().Trim('"'))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"))
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"))
                .Where(Path.IsPathFullyQualified)
                .Select(Path.TrimEndingDirectorySeparator)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var installs = new List<AppInstallation>();
            foreach (var dir in paths)
            foreach (var name in new[] { "codex.cmd", "codex.ps1", "codex.exe" })
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = Path.Combine(dir, name);
                if (File.Exists(file))
                    installs.Add(new(InstallationKind.CodexCli, file, new(false, name.EndsWith(".exe", StringComparison.Ordinal))));
            }
            return installs;
        }, cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
}

public static class LegacyUpstreamConfigDetector
{
    public static bool Exists => new[] { "CodexProxySwitcher", "CodexLauncher" }.Any(name => File.Exists(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name, "settings.json")));
}

public sealed class InstallationDiscovery : IInstallationDiscovery
{
    public async Task<DiscoveryResult> ScanAsync(CancellationToken cancellationToken = default)
    {
        var packages = new MsixCodexInstallationProvider().FindAsync(cancellationToken);
        var cli = new CodexCliInstallationProvider().FindAsync(cancellationToken);
        var all = await Task.WhenAll(packages, cli).ConfigureAwait(false);
        return await Task.Run(() => new DiscoveryResult(all.SelectMany(group => group).ToArray(),
            CodexCliInstallationProvider.ConfigExists, LegacyUpstreamConfigDetector.Exists), cancellationToken).ConfigureAwait(false);
    }
}
