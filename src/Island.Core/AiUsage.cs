// SPDX-License-Identifier: GPL-3.0-or-later
// Token usage and plan limits of Claude Code and Codex, read only from what
// the CLIs already write on disk (no token, no request). A C# port of the
// Linux extension's helpers/ai_usage.py plus lib/aicost.js and
// lib/usagealerts.js. Incremental: per file it remembers the byte offset it
// reached and hourly aggregates, so a refresh reads only what was appended.
//
// Sources:
//   Claude Code  %USERPROFILE%\.claude\projects\**\*.jsonl  (assistant messages with usage)
//   Codex CLI    %USERPROFILE%\.codex\sessions\**\*.jsonl   (token_usage_record events)
// Limits: ~/.claude.json cachedUsageUtilization, what Claude Code hands its
// status line (saved by island-agent --statusline), "usage limit reached"
// answers in recent transcripts, and Codex's rate_limits records.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Island.Core;

public sealed class TokenTotals
{
    public long Input { get; set; }
    public long Output { get; set; }
    public long CacheWrite { get; set; }
    public long CacheRead { get; set; }
    public long Messages { get; set; }
    public long Total { get; set; }

    internal void Add(long[] row)
    {
        Input += row[0];
        Output += row[1];
        CacheWrite += row[2];
        CacheRead += row[3];
        Messages += row[4];
        Total += row[0] + row[1] + row[2] + row[3];
    }
}

public sealed record DayTotal(string Date, long Total);
public sealed record NamedTotal(string Name, long Total);
public sealed record ModelTokens(string Name, TokenTotals Tokens);

public sealed class ToolUsage
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public TokenTotals Today { get; } = new();
    public TokenTotals Window5h { get; } = new();
    public TokenTotals Week { get; } = new();
    public IReadOnlyList<DayTotal> Days { get; set; } = [];
    public IReadOnlyList<NamedTotal> Models { get; set; } = [];
    public IReadOnlyList<NamedTotal> Projects { get; set; } = [];
    /// <summary>Today's tokens per model, for the cost estimate.</summary>
    public IReadOnlyList<ModelTokens> TodayModels { get; set; } = [];
    public int SessionsToday { get; set; }
}

/// <summary>One plan-limit window (5 hours, weekly…).</summary>
public sealed record LimitWindow
{
    public required string Id { get; init; }
    /// <summary>Share used, 0..100; null when unknown or renewed.</summary>
    public double? Percent { get; init; }
    /// <summary>When it renews, epoch seconds.</summary>
    public long? ResetsAt { get; init; }
    /// <summary>The reset time passed since the reading: the window started over.</summary>
    public bool Renewed { get; init; }
    public int? Minutes { get; init; }
    /// <summary>A "usage limit reached" answer says this window is full.</summary>
    public bool Blocked { get; init; }
}

public sealed class PlanLimits
{
    public required string Name { get; init; }
    /// <summary>When the numbers were read by the CLI, epoch seconds.</summary>
    public long? Fetched { get; init; }
    public string Source { get; init; } = "";
    /// <summary>How to refresh stale numbers.</summary>
    public string Hint { get; init; } = "";
    public IReadOnlyList<LimitWindow> Windows { get; init; } = [];
}

public sealed class UsageReport
{
    public long Generated { get; init; }
    public long ElapsedMs { get; init; }
    public IReadOnlyList<ToolUsage> Tools { get; init; } = [];
    /// <summary>tool id ("claude", "codex") → limits.</summary>
    public IReadOnlyDictionary<string, PlanLimits> Limits { get; init; } = new Dictionary<string, PlanLimits>();

    LimitWindow? FiveHour(string tool) =>
        Limits.TryGetValue(tool, out var l) ? l.Windows.FirstOrDefault(w => w.Id == "five_hour") : null;

    /// <summary>Used share of the 5-hour window of a tool, rounded, or null.</summary>
    public int? FiveHourPercent(string tool) => FiveHour(tool)?.Percent is { } p ? (int)Math.Round(p) : null;

    /// <summary>When the 5-hour window renews (epoch seconds), or null.</summary>
    public long? FiveHourReset(string tool) => FiveHour(tool)?.ResetsAt;
}

// ---------------------------------------------------------------- cost ---

public sealed record CostEstimate(double? Usd, IReadOnlyList<string> Unknown);

/// <summary>
/// What today's tokens would cost at API list prices. Subscriptions bill
/// differently: an estimate, shown as such. US$ per million tokens:
/// input, output, cache write (5-minute rate), cache read.
/// </summary>
public static class AiCost
{
    public static readonly IReadOnlyDictionary<string, double[]> Prices = new Dictionary<string, double[]>
    {
        ["claude-fable-5-2"] = [8, 40, 10, 0.20],
        ["claude-mythos-5-2"] = [8, 40, 10, 0.20],
        ["claude-fable-5-1"] = [10, 50, 12.5, 0.25],
        ["claude-mythos-5-1"] = [10, 50, 12.5, 0.25],
        ["claude-fable-5"] = [10, 50, 12.5, 1],
        ["claude-mythos-5"] = [10, 50, 12.5, 1],
        ["claude-opus-5-5"] = [4, 20, 5, 0.20],
        ["claude-opus-5"] = [5, 25, 6.25, 0.50],
        ["claude-opus-4-8"] = [5, 25, 6.25, 0.50],
        ["claude-opus-4-7"] = [5, 25, 6.25, 0.50],
        ["claude-opus-4-6"] = [5, 25, 6.25, 0.50],
        ["claude-opus-4-5"] = [5, 25, 6.25, 0.50],
        ["claude-opus-4-1"] = [15, 75, 18.75, 1.50],
        ["claude-opus-4"] = [15, 75, 18.75, 1.50],
        ["claude-sonnet-5-5"] = [2, 10, 2.5, 0.10],
        ["claude-sonnet-5"] = [2, 10, 2.5, 0.20],
        ["claude-sonnet-4-6"] = [3, 15, 3.75, 0.30],
        ["claude-sonnet-4-5"] = [3, 15, 3.75, 0.30],
        ["claude-sonnet-4"] = [3, 15, 3.75, 0.30],
        ["claude-haiku-5-5"] = [0.10, 0.50, 0.125, 0.01],
        ["claude-haiku-4-5"] = [1, 5, 1.25, 0.10],
        ["gpt-5"] = [1.25, 10, 1.25, 0.125],
        ["gpt-5-codex"] = [1.25, 10, 1.25, 0.125],
        ["gpt-5.1"] = [1.25, 10, 1.25, 0.125],
        ["gpt-5.1-codex"] = [1.25, 10, 1.25, 0.125],
        ["gpt-5-mini"] = [0.25, 2, 0.25, 0.025],
    };

    /// <summary>
    /// Model id as written in transcripts → key of <see cref="Prices"/>, or null.
    /// Drops provider prefixes (us.anthropic.), date snapshots, Bedrock versions and [1m] tags.
    /// </summary>
    public static string? PriceKey(string? model)
    {
        var id = (model ?? "").Trim().ToLowerInvariant();
        id = Regex.Replace(id, @"\[[^\]]*\]$", "");
        id = Regex.Replace(id, @"^(?:[a-z]{2,6}\.)?anthropic\.", "");
        id = Regex.Replace(id, @"-v\d+(?::\d+)?$", "");
        id = Regex.Replace(id, @"[-@]\d{8}$", "");
        return Prices.ContainsKey(id) ? id : null;
    }

    /// <summary>Usd is null when no model with tokens has a price.</summary>
    public static CostEstimate Estimate(IEnumerable<ModelTokens> rows)
    {
        double usd = 0;
        var priced = false;
        var unknown = new List<string>();
        foreach (var r in rows)
        {
            long[] tokens = [r.Tokens.Input, r.Tokens.Output, r.Tokens.CacheWrite, r.Tokens.CacheRead];
            if (!tokens.Any(n => n > 0))
                continue;
            var key = PriceKey(r.Name);
            if (key is null)
            {
                unknown.Add(r.Name);
                continue;
            }
            priced = true;
            var price = Prices[key];
            for (var i = 0; i < 4; i++)
                usd += tokens[i] * price[i] / 1e6;
        }
        return new CostEstimate(priced ? usd : null, unknown);
    }

    /// <summary>"≈ US$ 12,34 hoje (preço de API)"; "—" without an estimate.</summary>
    public static string Line(CostEstimate e)
    {
        if (e.Usd is not { } v)
            return "—";
        var amount = v > 0 && v < 0.01 ? "< US$ " + 0.01.ToString("0.00", L.Culture) : "US$ " + v.ToString("0.00", L.Culture);
        return L.F("≈ {amount} hoje (preço de API)", ("amount", amount));
    }
}

// -------------------------------------------------------------- alerts ---

public sealed record UsageAlert(string Tool, string Name, string WindowId, int Threshold, double Percent, long? ResetsAt);

/// <summary>What was already announced for one window.</summary>
public sealed record AlertMark(long? ResetsAt, int Fired);

/// <summary>Tell once when a plan window crosses 80% and once more at 95%, again only after it renews.</summary>
public static class UsageAlerts
{
    public static readonly int[] Thresholds = [80, 95];

    // Codex reports "resets in N seconds", so resets_at jitters between
    // readings: only a jump larger than this means a new window
    const long NewPeriodSec = 600;

    /// <returns>At most one alert per window (the highest new threshold) and the state for the next call.</returns>
    public static (List<UsageAlert> Alerts, Dictionary<string, AlertMark> State) Check(
        IReadOnlyDictionary<string, PlanLimits> limits, IReadOnlyDictionary<string, AlertMark>? state, int[]? thresholds = null)
    {
        var th = thresholds ?? Thresholds;
        var lowest = th.Min();
        var next = new Dictionary<string, AlertMark>();
        var alerts = new List<UsageAlert>();
        foreach (var (tool, l) in limits)
        {
            foreach (var w in l.Windows)
            {
                var key = $"{tool}:{w.Id}";
                AlertMark? prev = null;
                state?.TryGetValue(key, out prev);
                var fired = prev?.Fired ?? 0;
                var newPeriod = prev?.ResetsAt is { } before && w.ResetsAt is { } now && now - before > NewPeriodSec;
                // renewed (no percent) or far below the first threshold: the window started over
                if (newPeriod || w.Renewed || (w.Percent is { } low && low < lowest / 2.0))
                    fired = 0;
                if (w.Percent is { } pct)
                {
                    var hit = th.Where(t => pct >= t && t > fired).ToList();
                    if (hit.Count > 0)
                    {
                        fired = hit.Max();
                        alerts.Add(new UsageAlert(tool, l.Name, w.Id, fired, pct, w.ResetsAt));
                    }
                }
                next[key] = new AlertMark(w.ResetsAt ?? prev?.ResetsAt, fired);
            }
        }
        return (alerts, next);
    }

    /// <summary>"renova em 2 h 10 min" / "renova em 3 d", or "" (epoch seconds).</summary>
    public static string RenewsIn(long? resetsAt, long now)
    {
        if (resetsAt is not { } r || r <= now)
            return "";
        var mins = Math.Max(1, (long)Math.Round((r - now) / 60.0));
        if (mins < 60)
            return L.F("renova em {m} min", ("m", mins));
        if (mins < 24 * 60)
        {
            var h = mins / 60;
            var m = mins % 60;
            return m > 0 ? L.F("renova em {h} h {m} min", ("h", h), ("m", m)) : L.F("renova em {h} h", ("h", h));
        }
        return L.F("renova em {d} d", ("d", (long)Math.Round(mins / 1440.0)));
    }

    /// <summary>A window's readable name.</summary>
    public static string WindowLabel(string id) => id switch
    {
        "five_hour" => L.T("5 horas"),
        "seven_day" => L.T("Semanal"),
        "seven_day_opus" => L.T("Semanal (Opus)"),
        "seven_day_sonnet" => L.T("Semanal (Sonnet)"),
        _ => id,
    };

    /// <summary>Toast text for one alert.</summary>
    public static (string Title, string Subtitle) Text(UsageAlert a, long now)
    {
        string window;
        if (a.WindowId == "five_hour")
        {
            window = L.T("da janela de 5 horas");
        }
        else
        {
            var label = WindowLabel(a.WindowId);
            window = L.F("do limite {window}", ("window", label.Length > 0 ? char.ToLower(label[0], L.Culture) + label[1..] : label));
        }
        var renews = RenewsIn(a.ResetsAt, now);
        return ($"{a.Name}: {Math.Round(a.Percent)}% {window}", renews.Length > 0 ? renews : L.F("Passou de {pct}%", ("pct", a.Threshold)));
    }
}

// ------------------------------------------------------------- scanner ---

/// <summary>Reads the CLIs' files and builds a <see cref="UsageReport"/>. Run it off the UI thread.</summary>
public sealed class AiUsageScanner
{
    const int CacheVersion = 1;
    const int WindowDays = 8;
    const int TailBytes = 512 * 1024;
    static readonly Regex Rejected = new("\"rate_limit_info\":\\{\"status\":\"rejected\",\"resetsAt\":(\\d+),\"rateLimitType\":\"(\\w+)\"", RegexOptions.Compiled);
    static readonly string[] WindowOrder = ["five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet"];

    readonly string _home;
    readonly string _cachePath;
    readonly string _statuslineLimits;

    /// <param name="home">The user's profile folder (holds .claude and .codex).</param>
    /// <param name="cachePath">Where to keep offsets and hourly totals between runs.</param>
    /// <param name="statuslineLimits">File written by island-agent --statusline.</param>
    public AiUsageScanner(string home, string cachePath, string statuslineLimits)
    {
        _home = home;
        _cachePath = cachePath;
        _statuslineLimits = statuslineLimits;
    }

    string ClaudeRoot => Path.Combine(_home, ".claude", "projects");
    string CodexRoot => Path.Combine(_home, ".codex", "sessions");

    sealed class FileEntry
    {
        public long Id { get; set; }
        public long Offset { get; set; }
        public Dictionary<string, Dictionary<string, long[]>> Hours { get; set; } = new();
        public List<string> Ids { get; set; } = new();
        public string? Project { get; set; }
        public string Tool { get; set; } = "";
    }

    sealed class Cache
    {
        public int Version { get; set; } = CacheVersion;
        public Dictionary<string, FileEntry> Files { get; set; } = new();
    }

    static readonly JsonSerializerOptions CacheJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public UsageReport Run(DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        var started = Environment.TickCount64;
        var cache = LoadCache();
        var cutoff = now.AddDays(-WindowDays).UtcDateTime;
        var oldestHour = HourKey(now.AddDays(-WindowDays), tz);
        var tools = new List<ToolUsage>();
        var alive = new HashSet<string>();
        foreach (var (tool, name, root) in new[] { ("claude", "Claude Code", ClaudeRoot), ("codex", "Codex", CodexRoot) })
        {
            if (!Directory.Exists(root))
                continue;
            var entries = new List<FileEntry>();
            foreach (var file in Jsonl(root))
            {
                if (file.LastWriteTimeUtc < cutoff)
                    continue;
                try
                {
                    var entry = Update(tool, file, cache.Files, tz);
                    entry.Hours = entry.Hours.Where(h => string.CompareOrdinal(h.Key, oldestHour) >= 0).ToDictionary();
                    alive.Add(file.FullName);
                    entries.Add(entry);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // locked or vanished mid-scan: the next refresh gets it
                }
            }
            tools.Add(Summarize(tool, name, entries, now, tz));
        }
        cache.Files = cache.Files.Where(f => alive.Contains(f.Key)).ToDictionary();
        SaveCache(cache);
        var nowSec = now.ToUnixTimeSeconds();
        var limits = new Dictionary<string, PlanLimits>();
        foreach (var (tool, read) in new (string, Func<long, PlanLimits?>)[] { ("claude", ClaudeLimits), ("codex", CodexLimits) })
        {
            try
            {
                if (read(nowSec) is { } got)
                    limits[tool] = got;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
            {
                // never let limits break the usage report
            }
        }
        return new UsageReport { Generated = nowSec, ElapsedMs = Environment.TickCount64 - started, Tools = tools, Limits = limits };
    }

    static IEnumerable<FileInfo> Jsonl(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        try
        {
            return new DirectoryInfo(root).EnumerateFiles("*.jsonl", options).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static string? LocalHour(string? ts, TimeZoneInfo tz)
    {
        if (string.IsNullOrEmpty(ts) || !DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
            return null;
        return HourKey(t, tz);
    }

    static string HourKey(DateTimeOffset t, TimeZoneInfo tz) =>
        TimeZoneInfo.ConvertTime(t, tz).ToString("yyyy-MM-dd'T'HH", CultureInfo.InvariantCulture);

    static FileEntry Update(string tool, FileInfo file, Dictionary<string, FileEntry> files, TimeZoneInfo tz)
    {
        // no inodes here: the creation time tells a rotated file from the old one
        var id = file.CreationTimeUtc.Ticks;
        files.TryGetValue(file.FullName, out var entry);
        if (entry is not null && (entry.Id != id || file.Length < entry.Offset))
            entry = null; // rotated or truncated
        entry ??= new FileEntry { Id = id, Tool = tool };
        files[file.FullName] = entry;
        if (entry.Offset == file.Length)
            return entry;

        byte[] data;
        using (var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            fs.Seek(entry.Offset, SeekOrigin.Begin);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            data = ms.ToArray();
        }
        // only consume complete lines; a writer may be mid-line
        var lastNl = Array.LastIndexOf(data, (byte)'\n');
        if (lastNl < 0)
            return entry;
        var seen = new HashSet<string>(entry.Ids);
        var chunk = Encoding.UTF8.GetString(data, 0, lastNl + 1);
        foreach (var line in chunk.Split('\n'))
        {
            var l = line.TrimEnd('\r');
            if (l.Length == 0)
                continue;
            if (tool == "claude")
                ParseClaudeLine(l, entry, seen, tz);
            else
                ParseCodexLine(l, entry, seen, tz);
        }
        entry.Offset += lastNl + 1;
        entry.Ids = seen.TakeLast(5000).ToList();
        return entry;
    }

    static void Add(FileEntry e, string hour, string? model, long inp, long outp, long cw, long cr)
    {
        if (!e.Hours.TryGetValue(hour, out var perModel))
            e.Hours[hour] = perModel = new();
        var key = string.IsNullOrEmpty(model) ? "?" : model;
        if (!perModel.TryGetValue(key, out var row))
            perModel[key] = row = new long[5];
        row[0] += inp;
        row[1] += outp;
        row[2] += cw;
        row[3] += cr;
        row[4] += 1;
    }

    static string? ProjectOf(string cwd)
    {
        var b = AiSessions.Basename(cwd);
        return b.Length > 0 ? b : null;
    }

    static void ParseClaudeLine(string line, FileEntry entry, HashSet<string> seen, TimeZoneInfo tz)
    {
        if (!line.Contains("\"usage\"") || !line.Contains("\"assistant\""))
        {
            if (entry.Project is null && line.Contains("\"cwd\""))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    entry.Project = ProjectOf(AiSessions.Str(doc.RootElement, "cwd"));
                }
                catch (JsonException) { }
            }
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(line);
            var d = doc.RootElement;
            if (d.ValueKind != JsonValueKind.Object || AiSessions.Str(d, "type") != "assistant")
                return;
            if (!d.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
                return;
            if (!msg.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
                return;
            var key = $"{AiSessions.Str(msg, "id")}:{AiSessions.Str(d, "requestId")}";
            if (!seen.Add(key))
                return;
            var cwd = AiSessions.Str(d, "cwd");
            if (entry.Project is null && cwd.Length > 0)
                entry.Project = ProjectOf(cwd);
            if (LocalHour(AiSessions.Str(d, "timestamp"), tz) is not { } hour)
                return;
            Add(entry, hour, AiSessions.Str(msg, "model"),
                AiSessions.Num(usage, "input_tokens"), AiSessions.Num(usage, "output_tokens"),
                AiSessions.Num(usage, "cache_creation_input_tokens"), AiSessions.Num(usage, "cache_read_input_tokens"));
        }
        catch (JsonException) { }
    }

    static void ParseCodexLine(string line, FileEntry entry, HashSet<string> seen, TimeZoneInfo tz)
    {
        if (!line.Contains("\"token_usage_record\""))
        {
            if (entry.Project is null && line.Contains("\"session_meta\""))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object)
                        entry.Project = ProjectOf(AiSessions.Str(p, "cwd"));
                }
                catch (JsonException) { }
            }
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(line);
            var d = doc.RootElement;
            if (d.ValueKind != JsonValueKind.Object || !d.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object)
                return;
            var usage = p.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object ? u : default;
            var rid = AiSessions.Str(p, "response_id");
            var key = rid.Length > 0 ? rid : $"{AiSessions.Str(p, "turn_id")}:{AiSessions.Num(d, "ordinal")}";
            if (!seen.Add(key))
                return;
            if (LocalHour(AiSessions.Str(d, "timestamp"), tz) is not { } hour)
                return;
            long N(string name) => usage.ValueKind == JsonValueKind.Object ? AiSessions.Num(usage, name) : 0;
            var inp = N("input_tokens");
            var cached = N("cached_input_tokens");
            Add(entry, hour, AiSessions.Str(p, "model"), Math.Max(0, inp - cached), N("output_tokens"), N("cache_write_input_tokens"), cached);
        }
        catch (JsonException) { }
    }

    static ToolUsage Summarize(string tool, string name, List<FileEntry> files, DateTimeOffset now, TimeZoneInfo tz)
    {
        var local = TimeZoneInfo.ConvertTime(now, tz);
        var today = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var hours5 = Enumerable.Range(0, 5).Select(h => local.AddHours(-h).ToString("yyyy-MM-dd'T'HH", CultureInfo.InvariantCulture)).ToHashSet();
        var days = Enumerable.Range(0, 7).Reverse().Select(d => local.AddDays(-d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
        var dayTotals = days.ToDictionary(d => d, _ => 0L);
        var models = new Dictionary<string, long>();
        var projects = new Dictionary<string, long>();
        var todayModels = new Dictionary<string, TokenTotals>();
        var res = new ToolUsage { Id = tool, Name = name };
        var sessionsToday = 0;
        foreach (var entry in files)
        {
            var activeToday = false;
            foreach (var (hour, perModel) in entry.Hours)
            {
                var day = hour.Length >= 10 ? hour[..10] : hour;
                foreach (var (model, row) in perModel)
                {
                    var sum = row[0] + row[1] + row[2] + row[3];
                    if (dayTotals.ContainsKey(day))
                    {
                        res.Week.Add(row);
                        dayTotals[day] += sum;
                        models[model] = models.GetValueOrDefault(model) + sum;
                    }
                    if (day == today)
                    {
                        res.Today.Add(row);
                        if (!todayModels.TryGetValue(model, out var tm))
                            todayModels[model] = tm = new TokenTotals();
                        tm.Add(row);
                        activeToday = true;
                        var proj = entry.Project ?? "?";
                        projects[proj] = projects.GetValueOrDefault(proj) + sum;
                    }
                    if (hours5.Contains(hour))
                        res.Window5h.Add(row);
                }
            }
            if (activeToday)
                sessionsToday++;
        }
        res.Days = days.Select(d => new DayTotal(d, dayTotals[d])).ToList();
        res.Models = models.OrderByDescending(m => m.Value).Take(4).Select(m => new NamedTotal(m.Key, m.Value)).ToList();
        res.Projects = projects.OrderByDescending(p => p.Value).Take(4).Select(p => new NamedTotal(p.Key, p.Value)).ToList();
        res.TodayModels = todayModels.OrderByDescending(m => m.Value.Total).Select(m => new ModelTokens(m.Key, m.Value)).ToList();
        res.SessionsToday = sessionsToday;
        return res;
    }

    Cache LoadCache()
    {
        try
        {
            if (File.Exists(_cachePath) && JsonSerializer.Deserialize<Cache>(File.ReadAllText(_cachePath), CacheJson) is { Version: CacheVersion } c)
                return c;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new Cache();
    }

    void SaveCache(Cache cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            var tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(cache, CacheJson));
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------ limits ---

    static LimitWindow Window(string id, double? percent, long? resetsAt, long now, int? minutes = null)
    {
        var renewed = resetsAt is { } r && r <= now;
        return new LimitWindow
        {
            Id = id,
            Percent = renewed || percent is null ? null : Math.Round(percent.Value, 1),
            ResetsAt = resetsAt,
            Renewed = renewed,
            Minutes = minutes,
        };
    }

    static long? IsoEpoch(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeSeconds() : null;

    static double? Dbl(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    /// <summary>A number of seconds, or an ISO date.</summary>
    static long? Epoch(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v))
            return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => (long)v.GetDouble(),
            JsonValueKind.String => IsoEpoch(v.GetString()),
            _ => null,
        };
    }

    static string ReadTail(string path, int size)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, fs.Length - size);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[fs.Length - start];
            fs.ReadExactly(buf);
            return Encoding.UTF8.GetString(buf);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    static List<FileInfo> Recent(string root, long maxAgeSec, long now) =>
        !Directory.Exists(root) ? [] : Jsonl(root)
            .Where(f => now - new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds() <= maxAgeSec)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

    PlanLimits? ClaudeLimits(long now)
    {
        var windows = new Dictionary<string, LimitWindow>();
        long? fetched = null;
        var claudeJson = Path.Combine(_home, ".claude.json");
        if (File.Exists(claudeJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(claudeJson));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("cachedUsageUtilization", out var cached) && cached.ValueKind == JsonValueKind.Object)
                {
                    if (Dbl(cached, "fetchedAtMs") is { } ms && ms > 0)
                        fetched = (long)(ms / 1000);
                    if (cached.TryGetProperty("utilization", out var util) && util.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var id in WindowOrder)
                        {
                            if (!util.TryGetProperty(id, out var w) || w.ValueKind != JsonValueKind.Object)
                                continue;
                            windows[id] = Window(id, Dbl(w, "utilization_precise") ?? Dbl(w, "utilization"), Epoch(w, "resets_at"), now);
                        }
                    }
                }
            }
            catch (JsonException) { }
        }
        // island-agent --statusline saves what Claude Code passes its status
        // line after every answer: fresher than the /usage cache when newer
        if (File.Exists(_statuslineLimits))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_statuslineLimits));
                var live = doc.RootElement;
                var liveAt = live.ValueKind == JsonValueKind.Object ? AiSessions.Num(live, "fetched") : 0;
                if (liveAt > 0 && liveAt >= (fetched ?? 0) && live.TryGetProperty("windows", out var lw) && lw.ValueKind == JsonValueKind.Object)
                {
                    fetched = liveAt;
                    foreach (var p in lw.EnumerateObject())
                    {
                        if (WindowOrder.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.Object)
                            windows[p.Name] = Window(p.Name, Dbl(p.Value, "used_percentage"), Epoch(p.Value, "resets_at"), now);
                    }
                }
            }
            catch (JsonException) { }
        }
        // a "usage limit reached" answer is fresher than any cache: that window is full
        var blocked = new Dictionary<string, long>();
        foreach (var f in Recent(ClaudeRoot, 7 * 86400, now).Take(40))
        {
            foreach (Match m in Rejected.Matches(ReadTail(f.FullName, 256 * 1024)))
            {
                var reset = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var kind = m.Groups[2].Value;
                if (reset > now && reset > blocked.GetValueOrDefault(kind))
                    blocked[kind] = reset;
            }
        }
        foreach (var (kind, reset) in blocked)
        {
            if (WindowOrder.Contains(kind))
                windows[kind] = Window(kind, 100, reset, now) with { Blocked = true };
        }
        if (windows.Count == 0)
            return null;
        return new PlanLimits
        {
            Name = "Claude",
            Fetched = fetched,
            Source = "Claude Code",
            Hint = L.T("ligue a integração em Personalizar Ilha → IA (ou rode /usage)"),
            Windows = WindowOrder.Where(windows.ContainsKey).Select(id => windows[id]).ToList(),
        };
    }

    PlanLimits? CodexLimits(long now)
    {
        foreach (var f in Recent(CodexRoot, 8 * 86400, now).Take(20))
        {
            var lines = ReadTail(f.FullName, TailBytes).Split('\n');
            for (var i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i];
                if (!line.Contains("\"rate_limits\""))
                    continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var rec = doc.RootElement;
                    if (rec.ValueKind != JsonValueKind.Object)
                        continue;
                    JsonElement rl = default;
                    if (rec.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object)
                    {
                        if (payload.TryGetProperty("rate_limits", out var a) && a.ValueKind == JsonValueKind.Object)
                            rl = a;
                        else if (payload.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object
                            && info.TryGetProperty("rate_limits", out var b) && b.ValueKind == JsonValueKind.Object)
                            rl = b;
                    }
                    if (rl.ValueKind != JsonValueKind.Object && rec.TryGetProperty("rate_limits", out var c) && c.ValueKind == JsonValueKind.Object)
                        rl = c;
                    if (rl.ValueKind != JsonValueKind.Object)
                        continue;
                    var outList = new List<LimitWindow>();
                    foreach (var key in new[] { "primary", "secondary" })
                    {
                        if (!rl.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object)
                            continue;
                        var minutes = Dbl(w, "window_minutes") is { } mm ? (int?)mm : null;
                        var id = minutes is > 0 and <= 600 ? "five_hour" : "seven_day";
                        var reset = Epoch(w, "resets_at");
                        if (reset is null && Dbl(w, "resets_in_seconds") is { } inSec)
                            reset = now + (long)inSec;
                        outList.Add(Window(id, Dbl(w, "used_percent"), reset is > 0 ? reset : null, now, minutes));
                    }
                    if (outList.Count > 0)
                    {
                        return new PlanLimits
                        {
                            Name = "Codex",
                            Fetched = IsoEpoch(AiSessions.Str(rec, "timestamp")) ?? new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeSeconds(),
                            Source = "Codex",
                            Hint = L.T("atualiza a cada resposta do Codex"),
                            Windows = outList,
                        };
                    }
                }
                catch (JsonException) { }
            }
        }
        return null;
    }
}
