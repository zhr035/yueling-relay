using System.Buffers.Text;
using System.Security.Cryptography;
using System.Globalization;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class LocalAiUsageScanner(string? codexHome = null, string? claudeHome = null,
    string? geminiHome = null, TimeProvider? clock = null)
{
    internal Action<bool, ReadOnlySpan<byte>, ReadOnlySpan<byte>>? AfterClear { get; init; }

    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Task<UsageReport> ScanAsync(SubscriptionPlan[]? plans = null, CancellationToken ct = default,
        string budgetCurrency = "USD", AiVendor[]? excludedVendors = null) =>
        Task.Run(() => Scan(plans ?? [], budgetCurrency, excludedVendors ?? [], ct), ct);

    private readonly record struct DedupKey(ulong A, ulong B, ulong C, ulong D)
    {
        public static DedupKey Hash(ReadOnlySpan<byte> raw)
        {
            Span<byte> hash = stackalloc byte[32];
            try
            {
                SHA256.HashData(raw, hash);
                return new(BitConverter.ToUInt64(hash), BitConverter.ToUInt64(hash[8..]),
                    BitConverter.ToUInt64(hash[16..]), BitConverter.ToUInt64(hash[24..]));
            }
            finally { CryptographicOperations.ZeroMemory(hash); }
        }
    }

    private struct ParsedRecord
    {
        public DateTimeOffset? Timestamp;
        public bool HasRateLimits, HasCredits, CreditsHas, CreditsUnlimited;
        public string? CanonicalPlanType, CanonicalModel;
        public RateWindow? Primary, Secondary;
        public decimal? CreditsBalance;
        public Tokens? TotalUsage, LastUsage, ClaudeUsage;
        public DedupKey? UuidHash, RequestHash;
    }

    private static long Number(ref Utf8JsonReader reader)
    {
        long n;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out n) ||
            reader.TokenType == JsonTokenType.String && Utf8Parser.TryParse(reader.ValueSpan, out n, out int used)
                && used == reader.ValueSpan.Length)
            return n is >= 0 and <= 1_000_000_000_000 ? n : throw new JsonException();
        throw new JsonException();
    }

    private static double? Percent(ref Utf8JsonReader reader)
    {
        double n;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out n) ||
            reader.TokenType == JsonTokenType.String && Utf8Parser.TryParse(reader.ValueSpan, out n, out int used)
                && used == reader.ValueSpan.Length)
            return double.IsFinite(n) ? n : null;
        return null;
    }

    private static decimal? Balance(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number) return reader.TryGetDecimal(out var n) ? n : null;
        if (reader.TokenType != JsonTokenType.String) return null;
        var span = reader.ValueSpan;
        if (span.StartsWith("$"u8))
        {
            span = span[1..];
            if (span.IsEmpty || span[0] is < (byte)'0' or > (byte)'9' ||
                span[^1] is < (byte)'0' or > (byte)'9' || span.ContainsAny((byte)'e', (byte)'E')) return null;
        }
        return Utf8Parser.TryParse(span, out decimal value, out int used) && used == span.Length ? value : null;
    }

    private static string? Plan(ReadOnlySpan<byte> raw)
    {
        if (raw.SequenceEqual("free"u8)) return "free";
        if (raw.SequenceEqual("plus"u8)) return "plus";
        if (raw.SequenceEqual("pro"u8)) return "pro";
        if (raw.SequenceEqual("team"u8)) return "team";
        if (raw.SequenceEqual("enterprise"u8)) return "enterprise";
        if (raw.SequenceEqual("edu"u8)) return "edu";
        if (raw.SequenceEqual("max"u8)) return "max";
        if (raw.SequenceEqual("api"u8)) return "api";
        if (raw.SequenceEqual("trial"u8)) return "trial";
        return null;
    }

    private enum Section { Root, Payload, Info, Message, Rates, Credits, Primary, Secondary, Total, Last, Claude }

    private static ParsedRecord Metrics(ReadOnlySpan<byte> line, DateTimeOffset now)
    {
        var reader = new Utf8JsonReader(line);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        ParsedRecord record = default;
        Visit(ref reader, Section.Root, ref record, now);
        if (reader.Read()) throw new JsonException();
        return record;
    }

    // Visit only allowlisted object paths. No property names or raw values become strings.
    private static void Visit(ref Utf8JsonReader reader, Section section, ref ParsedRecord record, DateTimeOffset now)
    {
        long input = 0, output = 0, read = 0, write = 0, reasoning = 0, minutes = 0, epoch = 0;
        long? total = null;
        double? percent = null;
        bool hasUsage = false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            Section? child = section switch
            {
                Section.Root when reader.ValueTextEquals("payload"u8) => Section.Payload,
                Section.Root when reader.ValueTextEquals("message"u8) => Section.Message,
                Section.Payload when reader.ValueTextEquals("info"u8) => Section.Info,
                Section.Payload when reader.ValueTextEquals("rate_limits"u8) => Section.Rates,
                Section.Info when reader.ValueTextEquals("total_token_usage"u8) => Section.Total,
                Section.Info when reader.ValueTextEquals("last_token_usage"u8) => Section.Last,
                Section.Message when reader.ValueTextEquals("usage"u8) => Section.Claude,
                Section.Rates when reader.ValueTextEquals("primary"u8) => Section.Primary,
                Section.Rates when reader.ValueTextEquals("secondary"u8) => Section.Secondary,
                Section.Rates when reader.ValueTextEquals("credits"u8) => Section.Credits,
                _ => null
            };
            if (child.HasValue)
            {
                if (!reader.Read()) throw new JsonException();
                if (reader.TokenType == JsonTokenType.StartObject) Visit(ref reader, child.Value, ref record, now);
                else reader.Skip();
                continue;
            }

            if (section == Section.Root && reader.ValueTextEquals("timestamp"u8))
            {
                if (reader.Read() && reader.TokenType == JsonTokenType.String && !reader.ValueIsEscaped)
                {
                    var span = reader.ValueSpan;
                    if (Utf8Parser.TryParse(span, out DateTimeOffset at, out int used, 'O') && used == span.Length ||
                        reader.TryGetDateTimeOffset(out at)) record.Timestamp = at;
                }
            }
            else if (section == Section.Root && (reader.ValueTextEquals("uuid"u8) ||
                reader.ValueTextEquals("requestRef"u8) || reader.ValueTextEquals("requestId"u8)))
            {
                bool uuid = reader.ValueTextEquals("uuid"u8), preferred = reader.ValueTextEquals("requestRef"u8);
                if (reader.Read() && reader.TokenType is JsonTokenType.String or JsonTokenType.Number)
                {
                    if (uuid) record.UuidHash = DedupKey.Hash(reader.ValueSpan);
                    else if (preferred || !record.RequestHash.HasValue) record.RequestHash = DedupKey.Hash(reader.ValueSpan);
                }
            }
            else if (section == Section.Message && reader.ValueTextEquals("model"u8))
            {
                if (reader.Read() && reader.TokenType == JsonTokenType.String)
                    record.CanonicalModel = PricingCatalog.ClassifyModelUtf8(reader.ValueSpan);
            }
            else if (section == Section.Rates && reader.ValueTextEquals("plan_type"u8))
            {
                if (reader.Read() && reader.TokenType == JsonTokenType.String)
                    record.CanonicalPlanType = Plan(reader.ValueSpan);
            }
            else if (section == Section.Credits)
            {
                bool has = reader.ValueTextEquals("has_credits"u8), unlimited = reader.ValueTextEquals("unlimited"u8);
                bool balance = reader.ValueTextEquals("balance"u8);
                reader.Read();
                if (has) record.CreditsHas = reader.TokenType == JsonTokenType.True;
                if (unlimited) record.CreditsUnlimited = reader.TokenType == JsonTokenType.True;
                if (balance) record.CreditsBalance = Balance(ref reader);
            }
            else if (section is Section.Primary or Section.Secondary)
            {
                bool used = reader.ValueTextEquals("used_percent"u8), window = reader.ValueTextEquals("window_minutes"u8);
                bool resets = reader.ValueTextEquals("resets_at"u8);
                reader.Read();
                if (used) percent = Percent(ref reader);
                if (window && reader.TokenType != JsonTokenType.Null) minutes = Number(ref reader);
                if (resets && reader.TokenType != JsonTokenType.Null) epoch = Number(ref reader);
            }
            else if (section is Section.Total or Section.Last or Section.Claude)
            {
                bool claude = section == Section.Claude;
                if (reader.ValueTextEquals("input_tokens"u8)) { reader.Read(); input = Number(ref reader); }
                else if (reader.ValueTextEquals("output_tokens"u8)) { reader.Read(); output = Number(ref reader); }
                else if (reader.ValueTextEquals(claude ? "cache_read_input_tokens"u8 : "cached_input_tokens"u8))
                { reader.Read(); read = Number(ref reader); }
                else if (reader.ValueTextEquals(claude ? "cache_creation_input_tokens"u8 : "cache_write_input_tokens"u8))
                { reader.Read(); write = Number(ref reader); }
                else if (!claude && reader.ValueTextEquals("reasoning_output_tokens"u8))
                { reader.Read(); reasoning = Number(ref reader); }
                else if (!claude && reader.ValueTextEquals("total_tokens"u8)) { reader.Read(); total = Number(ref reader); }
                else { reader.Skip(); continue; }
                hasUsage = true;
            }
            reader.Skip();
        }
        if (reader.TokenType != JsonTokenType.EndObject) throw new JsonException();
        switch (section)
        {
            case Section.Rates: record.HasRateLimits = true; break;
            case Section.Credits: record.HasCredits = true; break;
            case Section.Primary or Section.Secondary when percent.HasValue:
                DateTimeOffset? reset = epoch is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(epoch) : null;
                var window = new RateWindow(percent.Value, (int)Math.Min(int.MaxValue, minutes), reset,
                    reset == null ? null : Math.Max(0, (long)Math.Ceiling((reset.Value - now).TotalSeconds)));
                if (section == Section.Primary) record.Primary = window;
                else record.Secondary = window;
                break;
            case Section.Total or Section.Last:
                var tokens = new Tokens(input, read, write, output, reasoning, total ?? throw new JsonException());
                if (section == Section.Total) record.TotalUsage = tokens;
                else record.LastUsage = tokens;
                break;
            case Section.Claude:
                if (!hasUsage) throw new JsonException();
                record.ClaudeUsage = new(input, read, write, output, Total: input + output + read + write);
                break;
        }
    }

    private sealed class Totals(DateTimeOffset now)
    {
        private Tokens five = new(), today = new(), week = new(), month = new();
        public void Add(DateTimeOffset at, Tokens tokens)
        {
            if (at >= now.AddHours(-5)) five += tokens;
            if (at.LocalDateTime.Date == now.LocalDateTime.Date) today += tokens;
            if (at >= now.AddDays(-7)) week += tokens;
            month += tokens;
        }
        public UsageWindows Result => new(five, today, week, month);
    }

    private sealed class Source(string name, bool activity = false)
    {
        public bool Exists, Unreadable, Inconsistent, Excluded;
        public int Files, Events, Skipped;
        private DateTimeOffset? latest;
        public void Observe(DateTimeOffset at, bool recent)
        {
            if (latest == null || at > latest) latest = at.ToUniversalTime();
            if (recent) Events++;
        }

        public UsageSourceStatus Status()
        {
            if (Excluded)
                return new(name, MetricAvailability.Excluded, DataConfidence.Unknown, null, 0, 0, 0, "Excluded");
            var availability = Unreadable && Events == 0 ? MetricAvailability.Unavailable :
                !Exists ? MetricAvailability.DirectoryMissing :
                Unreadable || Inconsistent || Skipped > 0 ? MetricAvailability.ParsePartial :
                Events == 0 ? MetricAvailability.NoRecords : MetricAvailability.Available;
            var confidence = availability switch
            {
                MetricAvailability.DirectoryMissing or MetricAvailability.Unavailable => DataConfidence.Unknown,
                MetricAvailability.ParsePartial => DataConfidence.Estimated,
                _ => activity ? DataConfidence.ActivityOnly : DataConfidence.ExactIncremental
            };
            return new(name, availability, confidence, latest, Files, Events, Skipped,
                Unreadable ? "ReadFailed" : Inconsistent ? "InconsistentCounters" : activity ? "ModificationTimeOnly" : null);
        }
    }

    private static Tokens Difference(Tokens current, Tokens previous) => new(
        Math.Max(0, current.Input - previous.Input), Math.Max(0, current.Cached - previous.Cached),
        Math.Max(0, current.CacheWrite - previous.CacheWrite), Math.Max(0, current.Output - previous.Output),
        Math.Max(0, current.Reasoning - previous.Reasoning), current.Total - previous.Total);

    private static bool Linked(FileSystemInfo item) => (File.GetAttributes(item.FullName) & FileAttributes.ReparsePoint) != 0;

    private UsageReport Scan(SubscriptionPlan[] plans, string budgetCurrency, AiVendor[] excludedVendors, CancellationToken ct)
    {
        var excluded = excludedVendors.Distinct().ToArray();
        if (excluded.Any(v => !Enum.IsDefined(v) || v == AiVendor.Custom))
            throw new ArgumentException("Invalid excluded vendor");
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var codex = new Totals(now);
        var claude = new Totals(now);
        RateLimits? rate = null;
        Dictionary<string, Tokens> models = [];
        HashSet<DedupKey> uuids = [], requests = [];
        var codexSource = new Source("Codex");
        var claudeSource = new Source("Claude");
        var geminiSource = new Source("Gemini", true);
        var cutoff = now.AddDays(-30);
        const int maxLine = 4194304;
        byte[] chunk = new byte[65536];
        // Fixed capacity prevents growth from abandoning copies of raw lines.
        using var line = new MemoryStream(maxLine + chunk.Length);

        void ReadSession(FileInfo file, bool isCodex)
        {
            var source = isCodex ? codexSource : claudeSource;
            List<(DateTimeOffset At, Tokens? Total, Tokens? Last)> events = [];
            void Consume()
            {
                try { Parse(); }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { source.Skipped++; }
                finally
                {
                    CryptographicOperations.ZeroMemory(line.GetBuffer().AsSpan(0, (int)line.Length));
                    AfterClear?.Invoke(false, line.GetBuffer().AsSpan(0, (int)line.Length), default);
                    line.SetLength(0);
                }
            }
            void Parse()
            {
                if (line.Length is 0 or > maxLine) throw new JsonException();
                var f = Metrics(line.GetBuffer().AsSpan(0, (int)line.Length), now);
                if (isCodex ? f.TotalUsage == null && f.LastUsage == null && !f.HasRateLimits : f.ClaudeUsage == null) return;
                var at = f.Timestamp ?? throw new JsonException();
                if (at > now) return;
                if (isCodex)
                {
                    if (at >= cutoff && f.HasRateLimits && (rate == null || at >= rate.Timestamp))
                        rate = new(at, f.CanonicalPlanType, f.Primary, f.Secondary,
                            !f.HasCredits ? null : new(f.CreditsHas, f.CreditsUnlimited,
                                f.CreditsBalance?.ToString("0.##", CultureInfo.InvariantCulture)));
                    if (f.TotalUsage != null || f.LastUsage != null) events.Add((at, f.TotalUsage, f.LastUsage));
                }
                else if (f.ClaudeUsage is { } tokens)
                {
                    if (at < cutoff) { source.Observe(at, false); return; }
                    if (f.UuidHash is { } uuid && !uuids.Add(uuid) ||
                        f.RequestHash is { } request && !requests.Add(request)) return;
                    source.Observe(at, true);
                    claude.Add(at, tokens);
                    var model = f.CanonicalModel ?? PricingCatalog.UnrecognizedModel;
                    models[model] = (models.GetValueOrDefault(model) ?? new Tokens()) + tokens;
                }
            }

            try
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
                line.SetLength(0);
                long remaining = stream.Length;
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int count = stream.Read(chunk, 0, (int)Math.Min(remaining, chunk.Length));
                    if (count == 0) break;
                    remaining -= count;
                    for (int start = 0; start < count;)
                    {
                        int end = Array.IndexOf(chunk, (byte)10, start, count - start);
                        var segment = chunk.AsSpan(start, (end < 0 ? count : end) - start);
                        if (line.Length <= maxLine) line.Write(segment);
                        CryptographicOperations.ZeroMemory(segment);
                        if (end < 0) break;
                        Consume();
                        ct.ThrowIfCancellationRequested();
                        start = end + 1;
                    }
                }
                if (line.Length > 0) Consume();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(chunk);
                CryptographicOperations.ZeroMemory(line.GetBuffer());
                AfterClear?.Invoke(true, line.GetBuffer(), chunk);
                line.SetLength(0);
            }

            // Inconsistent legacy snapshots are usable only as a last resort. Never add one on
            // top of a complete cumulative series, regardless of its position in the file.
            static bool Complete(Tokens? t) => t != null && t.Total >= t.Input + t.Output;
            bool hasComplete = events.Any(e => Complete(e.Total));
            Tokens? previous = null;
            foreach (var (at, total, last) in events.OrderBy(e => e.At))
            {
                ct.ThrowIfCancellationRequested();
                if (total != null && !Complete(total))
                {
                    source.Inconsistent = true;
                    if (hasComplete) continue;
                }
                Tokens delta = total == null ? last! :
                    previous != null && total.Total >= previous.Total ? Difference(total, previous) :
                    last != null && (previous != null || last.Total <= total.Total) ? last : total;
                if (total != null) previous = total;
                else if (previous != null) previous += delta;
                source.Observe(at, at >= cutoff);
                if (at >= cutoff) codex.Add(at, delta);
            }
        }

        void Walk(string root, string folder, bool? isCodex, Action<FileSystemInfo>? count = null)
        {
            var source = isCodex == null ? geminiSource : isCodex.Value ? codexSource : claudeSource;
            try
            {
                var dir = new DirectoryInfo(root);
                if (Linked(dir)) { source.Unreadable = true; return; }
                source.Exists = true;
                foreach (var part in folder.Split('/'))
                {
                    dir = new(Path.Combine(dir.FullName, part));
                    if (Linked(dir)) { source.Unreadable = true; return; }
                }
                var options = new EnumerationOptions { RecurseSubdirectories = isCodex != null,
                    AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                foreach (var entry in dir.EnumerateFileSystemInfos(isCodex == null ? "*" : "*.jsonl", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (count != null) count(entry);
                    else if (entry is FileInfo file && file.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase)
                        && file.LastWriteTimeUtc >= cutoff)
                    {
                        source.Files++;
                        try { ReadSession(file, isCodex!.Value); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { source.Unreadable = true; }
                    }
                }
            }
            catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException)
            {
                // Optional session directories need not exist.
                if (Directory.Exists(Path.Combine(root, folder))) source.Unreadable = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { source.Unreadable = true; }
        }

        if (excluded.Contains(AiVendor.Codex)) codexSource.Excluded = true;
        else
            foreach (var folder in new[] { "sessions", "archived_sessions" })
                Walk(codexHome ?? Path.Combine(Home, ".codex"), folder, true);

        if (excluded.Contains(AiVendor.Claude)) claudeSource.Excluded = true;
        else Walk(claudeHome ?? Path.Combine(Home, ".claude"), "projects", false);

        Activity Count(string folder)
        {
            int entries = 0, day = 0, week = 0, month = 0;
            Walk(geminiHome ?? Path.Combine(Home, ".gemini"), folder, null, entry =>
            {
                entries++;
                if (entry is FileInfo) geminiSource.Files++;
                geminiSource.Observe(entry.LastWriteTimeUtc, entry.LastWriteTimeUtc >= cutoff);
                if (entry.LastWriteTimeUtc >= now.AddDays(-1)) day++;
                if (entry.LastWriteTimeUtc >= now.AddDays(-7)) week++;
                if (entry.LastWriteTimeUtc >= now.AddDays(-30)) month++;
            });
            return new(folder, entries, day, week, month);
        }

        bool excludeAntigravity = excluded.Contains(AiVendor.Antigravity);
        bool excludeGemini = excluded.Contains(AiVendor.Gemini);
        Activity[] activities;
        if (excludeAntigravity && excludeGemini)
        {
            geminiSource.Excluded = true;
            activities = [];
        }
        else
        {
            List<Activity> found = [];
            if (!excludeAntigravity)
            {
                found.Add(Count("antigravity/conversations"));
                found.Add(Count("antigravity/brain"));
            }
            if (!excludeGemini) found.Add(Count("history"));
            activities = [.. found];
        }

        var totals = claude.Result;
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var statuses = plans.Select(p => p.Evaluate(today)).OrderBy(x => x.DaysRemaining).ToArray();
        var estimates = models.Select(pair => PricingCatalog.Estimate(pair.Key, pair.Value,
            100d * pair.Value.Total / Math.Max(1, totals.ThirtyDays.Total)));
        return new(now, codex.Result, rate, totals, [.. estimates.OrderByDescending(m => m.Tokens.Total)],
            activities, statuses, codexSource.Skipped + claudeSource.Skipped, codexSource.Status(), claudeSource.Status(),
            geminiSource.Status(), PricingCatalog.Table, ReferenceFxCatalog.Forecast(statuses, today, budgetCurrency), excluded);
    }
}
