using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YueLingRelay.Platform.Windows;

public sealed record UserValue(string Value, RegistryValueKind Kind)
{
    public override string ToString() => "[environment]";
}

public interface IUserEnvironmentStore
{
    UserValue? Read(string name);
    bool CompareExchange(string name, UserValue? expected, UserValue? replacement);
}

public interface IRegistryEnvironmentBackend : IUserEnvironmentStore;

internal sealed class RegistryEnvironmentBackend : IRegistryEnvironmentBackend
{
    private static UserValue? Read(RegistryKey? key, string name)
    {
        if (!ChildEnvironmentBuilder.Keys.Contains(name)) throw new ArgumentException("Unsupported key");
        var raw = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return raw switch
        {
            null => null,
            string s => new(s, key!.GetValueKind(name)),
            _ => new("", RegistryValueKind.Unknown)
        };
    }

    public UserValue? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: false);
        return Read(key, name);
    }

    public bool CompareExchange(string name, UserValue? expected, UserValue? replacement)
    {
        using var key = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
            ?? throw new IOException("Environment unavailable");
        if (Read(key, name) != expected) return false;
        if (replacement == null) key.DeleteValue(name);
        else key.SetValue(name, replacement.Value, replacement.Kind);
        key.Flush();
        return true;
    }
}

public enum RepairState { Prepared, Committed, RolledBack, Conflict }
public sealed record RepairPreview(string Name, string ExpectedHash);
public sealed record RepairSummary(Guid Id, DateTimeOffset Created, RepairState State, string[] Keys, string[] Conflicts);

public sealed class TransactionalEnvironmentRepairer(IUserEnvironmentStore store, string directory)
{
    public static TransactionalEnvironmentRepairer Create(string root) =>
        new(new RegistryEnvironmentBackend(), Path.Combine(root, "recovery"));

    private sealed record Item(string Name, bool Existed, RegistryValueKind ValueKind, string OriginalHash,
        byte[] DpapiEncryptedOriginalValue, bool Armed = false, bool Conflict = false, bool Restored = false);
    private sealed record Transaction(Guid Id, DateTimeOffset Created, RepairState State, Item[] Items)
    {
        public RepairSummary Summary() => new(Id, Created, State, [.. Items.Select(i => i.Name)],
            [.. Items.Where(i => i.Conflict).Select(i => i.Name)]);
    }

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private static bool Supported(UserValue? value) => value?.Kind is RegistryValueKind.String or RegistryValueKind.ExpandString;
    private static string Hash(UserValue value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes($"{value.Kind}:{value.Value}")));
    private static byte[] Entropy(Guid id, string key) => Encoding.UTF8.GetBytes($"YueLingRelay.Repair:{id:N}:{key}");

    private static Task<T> Locked<T>(Func<T> action, CancellationToken ct) => Task.Run(() =>
    {
        // Mutex ownership is thread-affine. Never await inside this critical section.
        using var mutex = new Mutex(false, @"Local\YueLingRelay.EnvRepair");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        }
        catch (AbandonedMutexException) { System.Diagnostics.Trace.TraceWarning("Check Prepared recovery records"); }
        try { ct.ThrowIfCancellationRequested(); return action(); }
        finally { mutex.ReleaseMutex(); }
    }, ct);

    public Task<RepairPreview[]> PreviewAsync(CancellationToken ct = default) => Locked(() =>
        ChildEnvironmentBuilder.Keys.Select(name => (name, value: store.Read(name))).Where(x => Supported(x.value))
            .Select(x => new RepairPreview(x.name, Hash(x.value!))).ToArray(), ct);

    private string FileName(Guid id) => Path.Combine(directory, $"tx-{id:N}.json");

    private void Persist(Transaction tx)
    {
        using var parent = VerifiedFilePath.OpenDirectoryLease(directory, create: true);
        AtomicSettingsStore.WriteAtomic(parent, Path.GetFileName(FileName(tx.Id)), file => JsonSerializer.Serialize(file, tx, Json));
    }

    private Transaction Load(string path)
    {
        using var parent = VerifiedFilePath.OpenDirectoryLease(directory);
        using var file = parent.OpenExisting(Path.GetFileName(path)) ?? throw new FileNotFoundException();
        return JsonSerializer.Deserialize<Transaction>(file, Json) ?? throw new InvalidDataException();
    }

    public Task<RepairSummary[]> ListTransactionsAsync(CancellationToken ct = default) => Locked(() =>
    {
        if (!Directory.Exists(directory)) return Array.Empty<RepairSummary>();
        using var parent = VerifiedFilePath.OpenDirectoryLease(directory);
        return Directory.EnumerateFiles(parent.FinalDirectory, "tx-*.json")
            .Select(p => Load(p).Summary()).OrderByDescending(s => s.Created).ToArray();
    }, ct);

    public Task<RepairSummary> ApplyAsync(RepairPreview[] selected, CancellationToken ct = default) => Locked(() =>
    {
        if (selected is not { Length: > 0 and <= 4 } || selected.Any(s => s == null || !ChildEnvironmentBuilder.Keys.Contains(s.Name))
            || selected.DistinctBy(s => s.Name).Count() != selected.Length) throw new ArgumentException("Invalid selection");
        var id = Guid.NewGuid();
        var originals = selected.Select(s => store.Read(s.Name)).ToArray();
        var items = selected.Select((s, i) =>
        {
            var value = originals[i];
            if (!Supported(value)) return new Item(s.Name, value != null, value?.Kind ?? RegistryValueKind.None,
                "", [], Conflict: true);
            var bytes = Encoding.Unicode.GetBytes(value!.Value);
            try
            {
                var hash = Hash(value);
                return new Item(s.Name, true, value.Kind, hash,
                    ProtectedData.Protect(bytes, Entropy(id, s.Name), DataProtectionScope.CurrentUser),
                    Conflict: hash != s.ExpectedHash);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }).ToArray();
        var tx = new Transaction(id, DateTimeOffset.UtcNow, RepairState.Prepared, items);
        Persist(tx);
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i].Conflict) continue;
            ct.ThrowIfCancellationRequested();
            items[i] = items[i] with { Armed = true };
            Persist(tx);
            if (!store.CompareExchange(items[i].Name, originals[i], null))
            {
                items[i] = items[i] with { Conflict = true };
                Persist(tx);
            }
        }
        return Complete(tx, RepairState.Committed);
    }, ct);

    public Task<RepairSummary> RollbackAsync(Guid txId, CancellationToken ct = default) => Locked(() =>
    {
        var tx = Load(FileName(txId));
        if (tx.Id != txId || tx.Items.Any(i => !ChildEnvironmentBuilder.Keys.Contains(i.Name))) throw new InvalidDataException();
        if (tx.State == RepairState.RolledBack) return tx.Summary();
        for (int i = 0; i < tx.Items.Length; i++)
        {
            var item = tx.Items[i];
            if (!item.Armed || item.Restored || item.Conflict) continue;
            ct.ThrowIfCancellationRequested();
            var plain = ProtectedData.Unprotect(item.DpapiEncryptedOriginalValue, Entropy(tx.Id, item.Name), DataProtectionScope.CurrentUser);
            UserValue original;
            try { original = new(Encoding.Unicode.GetString(plain), item.ValueKind); }
            finally { CryptographicOperations.ZeroMemory(plain); }
            if (!Supported(original) || Hash(original) != item.OriginalHash) throw new InvalidDataException();
            var current = store.Read(item.Name);
            bool restored = current == original || current == null && store.CompareExchange(item.Name, null, original);
            tx.Items[i] = item with { Restored = restored, Conflict = !restored };
            Persist(tx);
        }
        return Complete(tx, RepairState.RolledBack);
    }, ct);

    private RepairSummary Complete(Transaction tx, RepairState state)
    {
        var done = tx with { State = tx.Items.Any(item => item.Conflict) ? RepairState.Conflict : state };
        Persist(done);
        return done.Summary();
    }
}
