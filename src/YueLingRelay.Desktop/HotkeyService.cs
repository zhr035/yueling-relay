using System.Runtime.InteropServices;
using System.Windows.Interop;
using YueLingRelay.Core;

namespace YueLingRelay.Desktop;

internal sealed class HotkeyService : IDisposable
{
    private readonly HwndSource source;
    private readonly Action window, bridge;
    private readonly List<int> ids = [];
    private Hotkeys current = new();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint handle, int id);

    public HotkeyService(HwndSource source, Action window, Action bridge)
    {
        this.source = source;
        this.window = window;
        this.bridge = bridge;
        source.AddHook(Receive);
    }

    private nint Receive(nint hwnd, int message, nint id, nint data, ref bool handled)
    {
        if (message == 0x0312 && ids.Contains((int)id))
        {
            handled = true;
            source.Dispatcher.InvokeAsync(id == 1 ? window : bridge);
        }
        return 0;
    }

    public void Apply(Hotkeys next)
    {
        if (current == next) return;
        var previous = current;
        Clear();
        try { Install(next); }
        catch
        {
            Clear();
            Install(previous);
            throw;
        }
    }

    private void Install(Hotkeys next)
    {
        if (next.Enabled)
        {
            Register(1, next.ToggleWindow);
            Register(2, next.ToggleBridge);
        }
        current = next;
    }

    private void Register(int id, string combo)
    {
        var parts = combo.ToUpperInvariant().Split('+', StringSplitOptions.TrimEntries);
        uint modifiers = 0x4000;
        foreach (var part in parts[..^1])
            modifiers |= part switch { "CTRL" => 2u, "ALT" => 1u, "SHIFT" => 4u, _ => throw new ArgumentException("Modifier") };
        if (parts.Length < 2 || parts[^1].Length != 1 || !char.IsAsciiLetterOrDigit(parts[^1][0]))
            throw new ArgumentException("Key combination");
        if (!RegisterHotKey(source.Handle, id, modifiers, parts[^1][0])) throw new ProxyException(ErrorCode.YL4002);
        ids.Add(id);
    }

    private void Clear()
    {
        foreach (int id in ids)
            if (!UnregisterHotKey(source.Handle, id)) System.Diagnostics.Trace.TraceWarning("Unregister hotkey {0}", id);
        ids.Clear();
        current = new();
    }

    public void Dispose()
    {
        Clear();
        source.RemoveHook(Receive);
    }
}
