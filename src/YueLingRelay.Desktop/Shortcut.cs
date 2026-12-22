using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace YueLingRelay.Desktop;

internal static class Shortcut
{
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "yueling.ico");

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(IntPtr path, int size, IntPtr data, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(IntPtr text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory(IntPtr path, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments(IntPtr text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short value);
        void SetHotkey(short value);
        void GetShowCmd(out int value);
        void SetShowCmd(int value);
        void GetIconLocation(IntPtr path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr window, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    public static void Create()
    {
        var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), true)!;
        var link = (IShellLinkW)Activator.CreateInstance(type)!;
        try
        {
            link.SetPath(Environment.ProcessPath!);
            link.SetWorkingDirectory(AppContext.BaseDirectory);
            link.SetIconLocation(IconPath, 0);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            ((IPersistFile)link).Save(Path.Combine(desktop, "YueLing Relay.lnk"), true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }
}
