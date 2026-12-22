using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

internal static class VerifiedFilePath
{
    internal static ProxyException Unsafe() => new(ErrorCode.YL4102);

    private const uint ReadAttributes = 0x80, GenericRead = 0x80000000, GenericWrite = 0x40000000, Delete = 0x10000;
    // An attributes-only handle does not participate in Windows delete sharing.
    private const uint DirectoryAccess = ReadAttributes | 0x20; // FILE_TRAVERSE
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private const int FileRenameInfo = 3, FileDispositionInfo = 4;
    private const int FileNotFound = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, [In] byte[] value, uint size);

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        uint count = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (count >= buffer.Capacity && count <= 32768)
        {
            buffer.EnsureCapacity((int)count);
            count = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (count == 0 || count >= buffer.Capacity) throw Unsafe();
        string path = buffer.ToString();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path[4..];
        throw Unsafe();
    }

    internal static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static T Guard<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (ProxyException) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { throw Unsafe(); }
    }

    private static IEnumerable<string> Components(string fullPath)
    {
        string current = Path.GetPathRoot(fullPath) ?? throw Unsafe();
        yield return current;
        foreach (var part in fullPath[current.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            yield return current;
        }
    }

    private static void EnsureNoAncestorReparsePoints(string fullPath)
    {
        foreach (var path in Components(fullPath))
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Unsafe();
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                // A new export or backup directory may not exist yet. Open without following links below.
                break;
            }
        }
    }

    private static string VerifyHandle(SafeFileHandle handle, string expected, bool folder)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            (info.Attributes & FileAttributes.ReparsePoint) != 0 ||
            info.Attributes.HasFlag(FileAttributes.Directory) != folder || !folder && info.Links != 1) throw Unsafe();
        string actual = FinalPath(handle);
        if (!SamePath(actual, expected)) throw Unsafe();
        return actual;
    }

    // Keep every parent open without delete sharing while the file is in use.
    internal sealed class DirectoryLease : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        public string FinalDirectory { get; }

        public DirectoryLease(string directory, bool create)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            EnsureNoAncestorReparsePoints(full);
            try
            {
                foreach (var path in Components(full))
                {
                    var handle = CreateFileW(path, DirectoryAccess, FileShare.ReadWrite, IntPtr.Zero,
                        FileMode.Open, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
                    if (handle.IsInvalid && Marshal.GetLastPInvokeError() == FileNotFound)
                    {
                        handle.Dispose();
                        if (!create) throw new DirectoryNotFoundException();
                        Directory.CreateDirectory(path);
                        handle = CreateFileW(path, DirectoryAccess, FileShare.ReadWrite, IntPtr.Zero,
                            FileMode.Open, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
                    }
                    handles.Add(handle);
                    VerifyHandle(handle, path, true);
                }
                FinalDirectory = FinalPath(handles[^1]);
                if (!SamePath(FinalDirectory, full)) throw Unsafe();
            }
            catch { Dispose(); throw; }
        }

        private string Child(string name)
        {
            if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name) || name.Contains(':') ||
                name.EndsWith('.') || name.EndsWith(' ')) throw Unsafe();
            return Path.Combine(FinalDirectory, name);
        }

        public FileStream? OpenExisting(string name, bool deleteAccess = false) =>
            Open(name, FileMode.Open, false, deleteAccess, null);

        public FileStream OpenFile(string name, FileMode mode, bool write, bool deleteAccess,
            Action<string>? check = null) => Open(name, mode, write, deleteAccess, check) ?? throw Unsafe();

        private FileStream? Open(string name, FileMode mode, bool write, bool deleteAccess, Action<string>? check)
        {
            string path = Child(name);
            EnsureNoAncestorReparsePoints(path);
            uint access = write ? GenericWrite | ReadAttributes : GenericRead;
            if (deleteAccess) access |= Delete;
            var handle = CreateFileW(path, access, write || deleteAccess ? FileShare.None : FileShare.Read,
                IntPtr.Zero, mode, OpenReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid && mode == FileMode.Open && Marshal.GetLastPInvokeError() == FileNotFound)
            {
                handle.Dispose();
                return null;
            }
            try
            {
                string actual = VerifyHandle(handle, path, false);
                if (!SamePath(Path.GetDirectoryName(actual)!, FinalDirectory)) throw Unsafe();
                check?.Invoke(actual);
                EnsureNoAncestorReparsePoints(actual);
                return new FileStream(handle, write ? FileAccess.Write : FileAccess.Read);
            }
            catch { handle.Dispose(); throw; }
        }

        public string VerifyFile(FileStream file, string name) =>
            VerifyHandle(file.SafeFileHandle, Child(name), false);

        public void Rename(FileStream source, string sourceName, string targetName, bool replace)
        {
            string target = Child(targetName);
            // FILE_RENAME_INFO has a pointer-aligned, null RootDirectory followed by
            // a DWORD byte count and inline UTF-16 name (offset 12 on x86, 20 on x64).
            int lengthOffset = 2 * IntPtr.Size;
            int nameOffset = lengthOffset + sizeof(uint);
            byte[] info = new byte[nameOffset + (target.Length + 1) * sizeof(char)];
            info[0] = replace ? (byte)1 : (byte)0;
            int length = Encoding.Unicode.GetBytes(target, info.AsSpan(nameOffset));
            BitConverter.TryWriteBytes(info.AsSpan(lengthOffset), length);
            VerifyFile(source, sourceName);
            // FileRenameInfo needs the old destination closed. Keep the parent lease and source.
            if (replace) OpenExisting(targetName)?.Dispose();
            if (!SetFileInformationByHandle(source.SafeFileHandle, FileRenameInfo, info, (uint)info.Length))
                throw Unsafe();
        }

        public void Dispose()
        {
            foreach (var handle in handles) handle.Dispose();
        }
    }

    internal static DirectoryLease OpenDirectoryLease(string directory, bool create = false) =>
        Guard(() => new DirectoryLease(directory, create));

    internal static void DeleteHandle(FileStream file) => DeleteOnClose(file, true);

    internal static void DeleteOnClose(FileStream stream, bool delete)
    {
        byte value = delete ? (byte)1 : (byte)0;
        if (!SetFileInformationByHandle(stream.SafeFileHandle, FileDispositionInfo, [value], 1)) throw Unsafe();
    }
}
