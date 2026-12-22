using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace YueLingRelay.Platform.Windows;

public static class AppDataRootResolver
{
    private static readonly Lazy<string> DefaultRoot = new(() =>
        Resolve(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));

    public static string DataRoot(bool isolated = false) =>
        isolated ? Path.Combine(DefaultRoot.Value, "Isolated") : DefaultRoot.Value;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    private static string LocalDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] != '\\' || path[3..].Split('\\').Any(part =>
                part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
            new DriveInfo(path[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw VerifiedFilePath.Unsafe();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    // Only the OS-provided base (or an isolated test substitute) may traverse a migration junction.
    internal static string Resolve(string localAppData, bool isolated = false) => VerifiedFilePath.Guard(() =>
    {
        const uint readAttributes = 0x80, backupSemantics = 0x02000000;
        using var handle = CreateFileW(LocalDirectory(localAppData), readAttributes, FileShare.ReadWrite,
            IntPtr.Zero, FileMode.Open, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) throw VerifiedFilePath.Unsafe();
        var buffer = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity) throw VerifiedFilePath.Unsafe();
        string final = buffer.ToString();
        if (!final.StartsWith(@"\\?\", StringComparison.Ordinal)) throw VerifiedFilePath.Unsafe();
        var physical = LocalDirectory(final[4..]);
        using var verified = VerifiedFilePath.OpenDirectoryLease(physical);
        var root = Path.Combine(verified.FinalDirectory, "YueLingRelay");
        return isolated ? Path.Combine(root, "Isolated") : root;
    });

    public static IDisposable PinDirectory(string directory) =>
        VerifiedFilePath.OpenDirectoryLease(directory, create: true);
}
