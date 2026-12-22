using System.Security.Cryptography;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class DpapiCredentialStore(string? directory = null) : ICredentialStore
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly byte[] Entropy = "YueLingRelay.credentials.v1"u8.ToArray();
    private readonly string path = Path.Combine(directory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YueLingRelay", "secrets"),
        "credentials.dat");

    public Task<ProxyCredential?> GetAsync(string profileId, CancellationToken ct = default) =>
        AccessAsync(profileId, null, false, ct);

    public async Task<bool> HasAsync(string profileId, CancellationToken ct = default) =>
        await GetAsync(profileId, ct).ConfigureAwait(false) != null;

    public Task SaveAsync(string profileId, ProxyCredential value, CancellationToken ct = default) =>
        AccessAsync(profileId, value, true, ct);

    public Task DeleteAsync(string profileId, CancellationToken ct = default) =>
        AccessAsync(profileId, null, true, ct);

    private async Task<ProxyCredential?> AccessAsync(string id, ProxyCredential? value, bool update, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var items = Read();
                if (!update) return items.GetValueOrDefault(id);
                if (value != null) items[id] = value;
                else if (!items.Remove(id)) return null;
                Write(items, ct);
                return null;
            }, ct).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    private Dictionary<string, ProxyCredential> Read()
    {
        if (!File.Exists(path)) return [];
        byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<Dictionary<string, ProxyCredential>>(plain) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private void Write(Dictionary<string, ProxyCredential> items, CancellationToken ct)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(items);
        byte[] encrypted;
        try { encrypted = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted);
                file.Flush(true);
            }
            ct.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }
}
