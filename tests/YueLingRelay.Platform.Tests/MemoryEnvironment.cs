using Microsoft.Win32;
using YueLingRelay.Platform.Windows;

internal sealed class MemoryEnvironment : IRegistryEnvironmentBackend
{
    public Dictionary<string, UserValue> Values { get; } = new()
    {
        ["HTTP_PROXY"] = new("%TEMP%/canary", RegistryValueKind.ExpandString),
        ["HTTPS_PROXY"] = new("canary", RegistryValueKind.String)
    };
    public bool Crash { get; set; }
    public UserValue? Read(string name) => Values.GetValueOrDefault(name);
    public bool CompareExchange(string name, UserValue? expected, UserValue? replacement)
    {
        if (Read(name) != expected) return false;
        if (replacement == null) Values.Remove(name);
        else Values[name] = replacement;
        if (Crash) throw new IOException("Simulated crash");
        return true;
    }
}
