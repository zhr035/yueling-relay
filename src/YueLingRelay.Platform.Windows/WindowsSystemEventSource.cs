using System.Net.NetworkInformation;
using Microsoft.Win32;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class WindowsSystemEventSource : ISystemEventSource
{
    private readonly Lock sync = new();
    private readonly bool subscribed;
    private bool disposed;
    public event Action? SystemResumed;
    public event Action? NetworkChanged;

    public WindowsSystemEventSource() : this(true) { }

    internal WindowsSystemEventSource(bool subscribe)
    {
        if (!subscribe) return;
        subscribed = true;
        try
        {
            SystemEvents.PowerModeChanged += PowerChanged;
            NetworkChange.NetworkAvailabilityChanged += AvailabilityChanged;
            NetworkChange.NetworkAddressChanged += AddressChanged;
        }
        catch { Dispose(); throw; }
    }

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        lock (sync) if (!disposed && e.Mode == PowerModes.Resume) SystemResumed?.Invoke();
    }

    private void AvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => NotifyNetwork();
    private void AddressChanged(object? sender, EventArgs e) => NotifyNetwork();

    internal void NotifyNetwork()
    {
        lock (sync) if (!disposed) NetworkChanged?.Invoke();
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            if (!subscribed) return;
        }
        SystemEvents.PowerModeChanged -= PowerChanged;
        NetworkChange.NetworkAvailabilityChanged -= AvailabilityChanged;
        NetworkChange.NetworkAddressChanged -= AddressChanged;
    }
}
