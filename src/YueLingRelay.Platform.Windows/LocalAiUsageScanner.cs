using System.Globalization;
using System.Text.Json;
using YueLingRelay.Core;

namespace YueLingRelay.Platform.Windows;

public sealed class LocalAiUsageScanner(string? codexHome = null, string? claudeHome = null,
    string? geminiHome = null, TimeProvider? clock = null)
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public Task<UsageReport> ScanAsync(SubscriptionPlan[]? plans = null, CancellationToken ct = default) =>
        Task.Run(() => Scan(plans ?? [], ct), ct);

    // Only descend through metric paths. Never materialize content, prompts, tool calls or responses.
    private static Dictionary<string, string> Metrics(ReadOnlySpan<byte> line)
    {
        var fields = new Dictionary<string, string>();
        var reader = new Utf8JsonReader(line);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new JsonException();
        Visit(ref reader, "", fields);
        if (reader.Read()) throw new JsonException();
        return fields;
    }

    private static void Visit(ref Utf8JsonReader reader, string parent, Dictionary<string, string> fields)
    {
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.ValueSpan.Length <= 48 ? reader.GetString() : null;
            if (!reader.Read()) throw new JsonException();
            if (reader.TokenType == JsonTokenType.StartObject && (parent, name) is
                ("", "payload" or "message") or ("payload", "info" or "rate_limits") or
                ("info", "total_token_usage") or ("rate_limits", "primary" or "secondary" or "credits") or ("message", "usage"))
            {
                fields[name] = "";
                Visit(ref reader, name, fields);
            }
            else if (reader.ValueSpan.Length <= 160 && (parent, name) is
                ("", "timestamp" or "uuid" or "requestRef" or "requestId") or ("message", "model") or
                ("rate_limits", "plan_type") or ("primary" or "secondary", "used_percent" or "window_minutes" or "resets_at") or
                ("credits", "has_credits" or "unlimited" or "balance") or
                ("total_token_usage" or "usage", "input_tokens" or "output_tokens" or "cached_input_tokens" or
                    "cache_write_input_tokens" or "reasoning_output_tokens" or "total_tokens" or
                    "cache_creation_input_tokens" or "cache_read_input_tokens") &&
                reader.TokenType is JsonTokenType.String or JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False)
                fields[parent + "." + name] = reader.TokenType == JsonTokenType.String
                    ? reader.GetString()! : System.Text.Encoding.UTF8.GetString(reader.ValueSpan);
            else reader.Skip();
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

    private static bool Linked(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0;

    private UsageReport Scan(SubscriptionPlan[] plans, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var codex = new Totals(now);
        var claude = new Totals(now);
        RateLimits? rate = null;
        Dictionary<string, Tokens> models = [];
        HashSet<string> seen = [];
        int skipped = 0;
        byte[] chunk = new byte[65536];
        using var line = new MemoryStream();

        void ReadSession(FileInfo file, bool isCodex)
        {
            DateTimeOffset latest = default;
            Tokens? last = null;
            void Parse()
            {
                if (line.Length is 0 or > 4194304) { skipped++; return; }
                Dictionary<string, string> f;
                try { f = Metrics(line.GetBuffer().AsSpan(0, (int)line.Length)); }
                catch (Exception e) when (e is JsonException or InvalidOperationException) { skipped++; return; }
                string? Get(string key) => f.GetValueOrDefault(key);
                long Number(string key) => long.TryParse(Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out long n)
                    && n <= 1_000_000_000_000 ? n : 0;
                if (!DateTimeOffset.TryParse(Get(".timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                    out var at)) at = file.LastWriteTimeUtc;
                if (at < now.AddDays(-30) || at > now) return;
                RateWindow? Window(string key)
                {
                    if (!double.TryParse(Get(key + ".used_percent"), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double percent) || !double.IsFinite(percent)) return null;
                    var epoch = Number(key + ".resets_at");
                    DateTimeOffset? reset = epoch is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(epoch) : null;
                    return new(percent, (int)Math.Min(int.MaxValue, Number(key + ".window_minutes")), reset,
                        reset == null ? null : Math.Max(0, (long)Math.Ceiling((reset.Value - now).TotalSeconds)));
                }
                if (isCodex)
                {
                    if (f.ContainsKey("rate_limits") && (rate == null || at >= rate.Timestamp))
                        rate = new(at, Get("rate_limits.plan_type"), Window("primary"), Window("secondary"),
                            !f.ContainsKey("credits") ? null : new(Get("credits.has_credits") == "true",
                                Get("credits.unlimited") == "true", Get("credits.balance")));
                    if (at < latest || !f.ContainsKey("total_token_usage")) return;
                    latest = at;
                    long N(string field) => Number("total_token_usage." + field);
                    last = new(N("input_tokens"), N("cached_input_tokens"), N("cache_write_input_tokens"),
                        N("output_tokens"), N("reasoning_output_tokens"), N("total_tokens"));
                }
                else if (f.ContainsKey("usage"))
                {
                    var uuid = Get(".uuid");
                    var request = Get(".requestRef") ?? Get(".requestId");
                    if (uuid != null && !seen.Add("u:" + uuid) || request != null && !seen.Add("r:" + request)) return;
                    long input = Number("usage.input_tokens"), output = Number("usage.output_tokens"),
                        read = Number("usage.cache_read_input_tokens"), write = Number("usage.cache_creation_input_tokens");
                    var tokens = new Tokens(input, read, write, output, Total: input + output + read + write);
                    claude.Add(at, tokens);
                    var model = Get("message.model") ?? "unknown";
                    models[model] = (models.GetValueOrDefault(model) ?? new Tokens()) + tokens;
                }
            }

            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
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
                    if (line.Length <= 4194304) line.Write(chunk, start, (end < 0 ? count : end) - start);
                    if (end < 0) break;
                    Parse();
                    line.SetLength(0);
                    start = end + 1;
                }
            }
            if (line.Length > 0) Parse();
            if (last != null) codex.Add(latest, last);
        }

        void Walk(string root, string folder, bool? isCodex, Action<FileSystemInfo>? count = null)
        {
            try
            {
                var dir = new DirectoryInfo(root);
                if (!dir.Exists || Linked(dir)) return;
                foreach (var part in folder.Split('/'))
                {
                    dir = new(Path.Combine(dir.FullName, part));
                    if (!dir.Exists || Linked(dir)) return;
                }
                var options = new EnumerationOptions { RecurseSubdirectories = isCodex != null,
                    AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
                foreach (var entry in dir.EnumerateFileSystemInfos(isCodex == null ? "*" : "*.jsonl", options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (count != null) count(entry);
                    else if (entry is FileInfo file && file.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase)
                        && file.LastWriteTimeUtc >= now.AddDays(-30))
                    {
                        try { ReadSession(file, isCodex!.Value); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }

        foreach (var folder in new[] { "sessions", "archived_sessions" })
            Walk(codexHome ?? Path.Combine(Home, ".codex"), folder, true);
        Walk(claudeHome ?? Path.Combine(Home, ".claude"), "projects", false);
        Activity Count(string folder)
        {
            int entries = 0, day = 0, week = 0, month = 0;
            Walk(geminiHome ?? Path.Combine(Home, ".gemini"), folder, null, entry =>
            {
                entries++;
                if (entry.LastWriteTimeUtc >= now.AddDays(-1)) day++;
                if (entry.LastWriteTimeUtc >= now.AddDays(-7)) week++;
                if (entry.LastWriteTimeUtc >= now.AddDays(-30)) month++;
            });
            return new(folder, entries, day, week, month);
        }
        var totals = claude.Result;
        ModelUsage Estimate(KeyValuePair<string, Tokens> pair)
        {
            var t = pair.Value;
            // Fixed illustrative USD per million, independent of account and billing APIs.
            decimal unit = pair.Key.Contains("opus", StringComparison.OrdinalIgnoreCase) ? 5 :
                pair.Key.Contains("haiku", StringComparison.OrdinalIgnoreCase) ? 1 : 3;
            return new(pair.Key, t, 100d * t.Total / Math.Max(1, totals.ThirtyDays.Total),
                unit * (t.Input + t.Output * 5m + t.Cached * .1m + t.CacheWrite * 1.25m) / 1000000);
        }
        return new(now, codex.Result, rate, totals, [.. models.Select(Estimate).OrderByDescending(m => m.Tokens.Total)],
            [Count("antigravity/conversations"), Count("antigravity/brain"), Count("history")],
            [.. plans.Select(p => p.Evaluate(DateOnly.FromDateTime(now.LocalDateTime))).OrderBy(x => x.DaysRemaining)], skipped);
    }
}
