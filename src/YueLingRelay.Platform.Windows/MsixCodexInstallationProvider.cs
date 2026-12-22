using System.Xml;
using System.Xml.Linq;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class MsixCodexInstallationProvider : IInstallationProvider
{
    public Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AppInstallation>>(() =>
        {
            var manager = new PackageManager();
            var results = new List<AppInstallation>();
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps");
            foreach (var package in manager.FindPackagesForUser(string.Empty, "OpenAI.Codex_2p2nqsd0c76g0"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (package.IsResourcePackage || package.IsBundle || package.Id.Name != "OpenAI.Codex") continue;
                var id = package.Id;
                var v = id.Version;
                using var input = File.OpenRead(Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml"));
                results.Add(Parse(input, id.FamilyName, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", apps,
                    package.SignatureKind == PackageSignatureKind.Store ? InstallationKind.MsixStore : InstallationKind.MsixOffline));
            }
            return results;
        }, cancellationToken).WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

    public static AppInstallation Parse(Stream manifest, string family, string version, string apps, InstallationKind kind)
    {
        using var reader = XmlReader.Create(manifest, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 4 * 1024 * 1024
        });
        var app = XDocument.Load(reader).Descendants()
            .Where(e => e.Name.LocalName == "Application" && e.Attribute("Executable") != null && e.Attribute("Id") != null)
            .Where(e => !e.DescendantsAndSelf().Attributes().Any(a => a.Name.LocalName == "AppListEntry" &&
                a.Value.Equals("none", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e => (string?)e.Attribute("Id") == "App")
            .FirstOrDefault() ?? throw new InvalidDataException("No visible application");
        string? alias = app.Descendants().Where(e => e.Name.LocalName == "ExecutionAlias")
            .Select(e => (string?)e.Attribute("Alias"))
            .FirstOrDefault(a => a != null && a == Path.GetFileName(a) && a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        string? path = alias == null ? null :
            new[] { Path.Combine(apps, family, alias), Path.Combine(apps, alias) }.FirstOrDefault(File.Exists);
        return new(kind, app.Attribute("Executable")!.Value, new(path != null, false), version,
            family, $"{family}!{app.Attribute("Id")!.Value}", alias, path);
    }
}
