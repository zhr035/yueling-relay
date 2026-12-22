using System.Xml;
using System.Xml.Linq;
using Windows.ApplicationModel;
using Windows.Management.Deployment;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class MsixCodexInstallationProvider : IInstallationProvider
{
    public static bool IsTarget(string name, bool resource, bool bundle) =>
        !resource && !bundle && name == "OpenAI.Codex";

    public static AppInstallation[] Latest(IEnumerable<AppInstallation> installations) =>
        installations.OrderByDescending(i => Version.Parse(i.Version!))
            .DistinctBy(i => i.PackageFamilyName, StringComparer.OrdinalIgnoreCase).ToArray();

    public Task<IReadOnlyList<AppInstallation>> FindAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<AppInstallation>>(() =>
        {
            var manager = new PackageManager();
            var results = new List<AppInstallation>();
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps");
            foreach (var package in manager.FindPackagesForUser(string.Empty))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsTarget(package.Id.Name, package.IsResourcePackage, package.IsBundle)) continue;
                var id = package.Id;
                var v = id.Version;
                try
                {
                    using var input = File.OpenRead(Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml"));
                    results.Add(Parse(input, id.FamilyName, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}", apps,
                        package.SignatureKind == PackageSignatureKind.Store ? InstallationKind.MsixStore : InstallationKind.MsixOffline));
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or XmlException)
                {
                    System.Diagnostics.Trace.TraceWarning("Skipping unusable package: {0}", ex.GetType().Name);
                }
            }
            return Latest(results);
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
