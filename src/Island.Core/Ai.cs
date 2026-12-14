// SPDX-License-Identifier: GPL-3.0-or-later
// AI agents on this machine: who is running, who works, who needs you. Pure
// logic shared by the AI service, the IA tab and the island-agent CLI
// (ports of the Linux extension's services/ai.js, lib/agentrotation.js,
// lib/countdown.js, lib/promptqueue.js and lib/gitstat.js).

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Island.Core;

public enum AiState { Idle, Busy, Waiting }

/// <summary>A known agent CLI: name and brand colour.</summary>
public sealed record AiTool(string Id, string Name, string Color);

public static class AiTools
{
    static readonly AiTool[] Known =
    [
        new("claude", "Claude", "#d97757"),
        new("codex", "Codex", "#10a37f"),
        new("gemini", "Gemini", "#4f8df7"),
        new("aider", "Aider", "#3ccf5a"),
        new("opencode", "OpenCode", "#f5a742"),
        new("ollama", "Ollama", "#e5e5ea"),
        new("cursor", "Cursor", "#8c8cff"),
        new("copilot", "Copilot", "#a371f7"),
        new("goose", "Goose", "#c7c7cc"),
        new("qwen", "Qwen", "#7b6cff"),
    ];

    public static bool IsKnown(string? id) => Known.Any(t => t.Id == id);

    /// <summary>The tool, or a generic "IA" entry.</summary>
    public static AiTool Get(string? id) => Known.FirstOrDefault(t => t.Id == id) ?? new AiTool("other", L.T("IA"), "#bf5af2");
}

/// <summary>One agent session as the island shows it.</summary>
public sealed record AiSession
{
    public required string Key { get; init; }
    public string SessionId { get; init; } = "";
    public required string Tool { get; init; }
    /// <summary>Name an unknown tool reported for itself.</summary>
    public string? ToolName { get; init; }
    public string Title { get; init; } = "";
    public string Project { get; init; } = "";
    public string Cwd { get; init; } = "";
    public AiState State { get; init; }
    public string Detail { get; init; } = "";
    /// <summary>When the state last changed, Unix milliseconds.</summary>
    public long Since { get; init; }
    public int Pid { get; init; }
    /// <summary>Not an agent at work (a loaded Ollama model): never rotates, never "done".</summary>
    public bool Passive { get; init; }
}

public static class AiSessions
{
    static readonly HashSet<string> BusyWords = ["busy", "running", "working", "thinking", "active", "generating"];
    // Claude Code says "shell" while it sits at the prompt with a background
    // command running: nobody is working and nobody needs you
    static readonly HashSet<string> IdleWords = ["idle", "done", "finished", "ready", "stopped", "completed", "shell"];

    /// <summary>Any CLI's state word → busy / idle / waiting (anything else wants you).</summary>
    public static AiState Normalize(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (BusyWords.Contains(s))
            return AiState.Busy;
        if (s.Length == 0 || IdleWords.Contains(s))
            return AiState.Idle;
        return AiState.Waiting;
    }

    /// <summary>Last path component, for '/' and '\' paths alike.</summary>
    public static string Basename(string? path)
    {
        var p = (path ?? "").TrimEnd('/', '\\');
        var i = p.LastIndexOfAny(['/', '\\']);
        return i >= 0 ? p[(i + 1)..] : p;
    }

    /// <summary>Keep only characters safe in a file name ([A-Za-z0-9._-]), at most 64.</summary>
    public static string Safe(string? value, string fallback = "agent")
    {
        var cleaned = Regex.Replace(value ?? "", "[^A-Za-z0-9._-]", "");
        if (cleaned.Length > 64)
            cleaned = cleaned[..64];
        return cleaned.Length > 0 ? cleaned : fallback;
    }

    /// <summary>A Claude Code ~/.claude/sessions/&lt;pid&gt;.json file, or null when unreadable.</summary>
    public static AiSession? ParseClaude(string json, long nowMs)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var d = doc.RootElement;
            if (d.ValueKind != JsonValueKind.Object)
                return null;
            var pid = (int)Num(d, "pid");
            var sessionId = Str(d, "sessionId");
            var cwd = Str(d, "cwd");
            var status = Str(d, "status");
            var since = Num(d, "statusUpdatedAt");
            if (since <= 0)
                since = Num(d, "updatedAt");
            if (since <= 0)
                since = Num(d, "startedAt");
            var name = Str(d, "name");
            return new AiSession
            {
                Key = $"claude:{(sessionId.Length > 0 ? sessionId : pid.ToString(CultureInfo.InvariantCulture))}",
                SessionId = Regex.Replace(sessionId, "[^A-Za-z0-9._-]", ""),
                Tool = "claude",
                Title = FirstNonEmpty(name, Basename(cwd), "Claude Code"),
                Project = Basename(cwd),
                Cwd = cwd,
                State = Normalize(status),
                Since = since > 0 ? since : nowMs,
                Pid = pid,
            };
        }
        catch (JsonException)
        {
            return null; // being rewritten right now; the next poll gets it
        }
    }

    /// <summary>A state file written by island-agent, or null.</summary>
    public static AiSession? ParseReported(string json, string fileName, long fileMtimeMs)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var d = doc.RootElement;
            if (d.ValueKind != JsonValueKind.Object)
                return null;
            var rawTool = Str(d, "tool");
            var tool = AiTools.IsKnown(rawTool) ? rawTool : "other";
            var cwd = Str(d, "cwd");
            var updated = Num(d, "updated");
            var id = Str(d, "id");
            return new AiSession
            {
                Key = $"agent:{(id.Length > 0 ? id : fileName)}",
                Tool = tool,
                ToolName = rawTool.Length > 0 && !AiTools.IsKnown(rawTool) ? rawTool : null,
                Title = FirstNonEmpty(Str(d, "title"), Basename(cwd), AiTools.Get(tool).Name),
                Project = Basename(cwd),
                Cwd = cwd,
                State = Normalize(Str(d, "state")),
                Detail = Str(d, "message"),
                Since = updated > 0 ? updated : fileMtimeMs,
                Pid = (int)Num(d, "pid"),
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Claude's own session files, island-agent reports and the process scan,
    /// folded into one list: a Claude hook report adds what the session file
    /// cannot know (Claude is waiting on you) and is dropped otherwise. Sorted:
    /// waiting, busy, idle; newest first inside each group.
    /// </summary>
    public static List<AiSession> Merge(IReadOnlyList<AiSession> claude, IReadOnlyList<AiSession> reported, IReadOnlyList<AiSession> processes)
    {
        var merged = claude.ToList();
        var rest = new List<AiSession>();
        foreach (var r in reported)
        {
            if (r.Tool != "claude")
            {
                rest.Add(r);
                continue;
            }
            var i = merged.FindIndex(c => r.Key == $"agent:claude-{c.SessionId}" || (r.Pid > 0 && r.Pid == c.Pid));
            // Claude lists its live sessions itself: no twin means a stale record
            if (i < 0)
                continue;
            var twin = merged[i];
            if (r.State == AiState.Waiting && r.Since >= twin.Since)
                merged[i] = twin with { State = AiState.Waiting, Detail = r.Detail, Since = r.Since };
        }
        merged.AddRange(rest);
        merged.AddRange(processes);
        return merged
            .Select((s, i) => (s, i))
            .OrderBy(x => Rank(x.s.State))
            .ThenByDescending(x => x.s.Since)
            .ThenBy(x => x.i)
            .Select(x => x.s)
            .ToList();
    }

    static int Rank(AiState s) => s switch { AiState.Waiting => 0, AiState.Busy => 1, _ => 2 };

    internal static string Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    internal static long Num(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (long)d : 0;

    static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
}

/// <summary>Several agents at work: the pill shows one at a time; whoever waits for you comes first.</summary>
public static class AiRotation
{
    public const int RotateSec = 4;

    /// <summary>Waiting agents, then busy ones (passive ones left out), keeping the given order inside each group.</summary>
    public static List<AiSession> Order(IEnumerable<AiSession> sessions)
    {
        var list = sessions.ToList();
        return [.. list.Where(s => s.State == AiState.Waiting), .. list.Where(s => s.State == AiState.Busy && !s.Passive)];
    }

    /// <summary>Index of the agent to show, or -1 when nobody is in the rotation.</summary>
    /// <param name="advance">The rotation timer fired.</param>
    public static int Pick(IReadOnlyList<AiSession> order, string? currentKey, bool advance)
    {
        if (order.Count == 0)
            return -1;
        var i = -1;
        for (var k = 0; k < order.Count; k++)
        {
            if (order[k].Key == currentKey)
            {
                i = k;
                break;
            }
        }
        if (advance)
            return (i + 1) % order.Count; // i == -1 starts over at 0
        // someone started waiting for you: show them right away
        if (order[0].State == AiState.Waiting && (i < 0 || order[i].State != AiState.Waiting))
            return 0;
        return Math.Max(0, i);
    }
}

public static class AiFormat
{
    /// <summary>The badge next to the AI activity: time left in the 5-hour window, then the share used ("3h15 30%").</summary>
    public static string UsageBadge(int percent, long? resetsAt, long now)
    {
        var secs = resetsAt is { } r ? r - now : 0;
        if (secs <= 0)
            return $"5h {percent}%";
        var mins = Math.Max(1, secs / 60);
        var h = mins / 60;
        var m = mins % 60;
        var left = h > 0 ? $"{h}h{m:00}" : $"{m}m";
        return $"{left} {percent}%";
    }

    /// <summary>"1 de 3" for the first of three pending requests; "" when only one waits.</summary>
    public static string QueueLabel(int index, int total) =>
        total > 1 && index >= 0 && index < total ? L.F("{n} de {total}", ("n", index + 1), ("total", total)) : "";

    /// <summary>"1.2M", "34k", "950".</summary>
    public static string Tokens(double n)
    {
        if (double.IsNaN(n) || double.IsInfinity(n))
            return "—";
        static string F(double v, bool whole) => v.ToString(whole ? "0" : "0.0", CultureInfo.InvariantCulture);
        if (n >= 1e9)
            return F(n / 1e9, n >= 1e10) + "B";
        if (n >= 1e6)
            return F(n / 1e6, n >= 1e7) + "M";
        if (n >= 1e3)
            return F(n / 1e3, n >= 1e4) + "k";
        return Math.Round(n).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>"agora", "12 min", "3 h", "2 d".</summary>
    public static string Ago(long thenMs, long nowMs)
    {
        var s = Math.Max(0, (long)Math.Round((nowMs - thenMs) / 1000.0));
        if (s < 45)
            return L.T("agora");
        if (s < 3600)
            return $"{Math.Round(s / 60.0)} min";
        if (s < 86400)
            return $"{Math.Round(s / 3600.0)} h";
        return $"{Math.Round(s / 86400.0)} d";
    }

    /// <summary>"renova em 2 h 14 min" / "renova sáb 09:00" (epoch seconds).</summary>
    public static string ResetText(long? resetsAt, long now, TimeZoneInfo? tz = null)
    {
        if (resetsAt is not { } r || r <= 0)
            return "";
        var secs = r - now;
        if (secs <= 0)
            return L.T("renovado");
        if (secs < 3600)
            return L.F("renova em {m} min", ("m", Math.Max(1, (long)Math.Round(secs / 60.0))));
        if (secs < 86400)
        {
            var h = secs / 3600;
            var m = (long)Math.Round(secs % 3600 / 60.0);
            return m > 0 ? L.F("renova em {h} h {m} min", ("h", h), ("m", m)) : L.F("renova em {h} h", ("h", h));
        }
        var at = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(r), tz ?? TimeZoneInfo.Local);
        return L.F("renova {day} {time}", ("day", at.ToString("ddd", L.Culture).TrimEnd('.')), ("time", at.ToString("HH:mm", CultureInfo.InvariantCulture)));
    }

    /// <summary>Red from 90%, orange from 70%, green below.</summary>
    public static string LimitColor(double pct) => pct >= 90 ? "#ff453a" : pct >= 70 ? "#ff9f0a" : "#30d158";
}

/// <summary>What a session changed, from <c>git diff --shortstat</c>.</summary>
public sealed record DiffStat(int Files, int Insertions, int Deletions);

public static class GitStat
{
    /// <summary>
    /// Locale agnostic: the first number is the file count, the one before "(+)"
    /// the insertions, before "(-)" the deletions. Null when nothing changed.
    /// </summary>
    public static DiffStat? ParseShortstat(string? text)
    {
        var line = (text ?? "").Split('\n').FirstOrDefault(l => l.Any(char.IsAsciiDigit));
        if (line is null)
            return null;
        var parts = line.Split(',');
        var files = FirstNumber(parts[0]);
        if (files <= 0)
            return null;
        int Count(string marker) => parts.FirstOrDefault(p => p.Contains(marker)) is { } p ? Math.Max(0, FirstNumber(p)) : 0;
        return new DiffStat(files, Count("(+)"), Count("(-)"));
    }

    static int FirstNumber(string s)
    {
        var m = Regex.Match(s, @"\d+");
        return m.Success && int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
    }

    /// <summary>"4 arquivos (+120 −30)".</summary>
    public static string Summary(DiffStat s) =>
        L.F(s.Files == 1 ? "{n} arquivo (+{added} −{removed})" : "{n} arquivos (+{added} −{removed})",
            ("n", s.Files), ("added", s.Insertions), ("removed", s.Deletions));

    /// <summary>Subtitle of the finish toast: "Terminou · 4 arquivos (+120 −30) · projeto".</summary>
    public static string FinishSubtitle(DiffStat? stat, string? title, long mins)
    {
        var parts = new List<string>();
        if (stat is not null)
            parts.Add(L.F("Terminou · {diff}", ("diff", Summary(stat))));
        if (!string.IsNullOrEmpty(title))
            parts.Add(title);
        if (stat is null && mins >= 1)
            parts.Add($"{mins} min");
        return string.Join(" · ", parts);
    }
}

/// <summary>An agent CLI recognised among the running processes.</summary>
public sealed record ProcessMatch(string Tool, bool Runner);

/// <summary>
/// Which running process is an agent CLI. Windows has no /proc: the island
/// lists processes by name and asks for the command line only of script
/// hosts (node, bun, python) and Ollama, where the name alone says nothing.
/// </summary>
public static class AiProcessMatch
{
    static readonly Dictionary<string, string> NativeNames = new()
    {
        ["codex"] = "codex",
        ["gemini"] = "gemini",
        ["aider"] = "aider",
        ["opencode"] = "opencode",
        ["cursor-agent"] = "cursor",
        ["copilot"] = "copilot",
        ["goose"] = "goose",
        ["qwen"] = "qwen",
    };

    // npm installs on Windows run "node.exe ...\node_modules\<package>\dist\index.js"
    static readonly (Regex Pattern, string Tool)[] Packages =
    [
        (new(@"node_modules[\\/]@openai[\\/]codex", RegexOptions.IgnoreCase), "codex"),
        (new(@"node_modules[\\/]@google[\\/]gemini-cli", RegexOptions.IgnoreCase), "gemini"),
        (new(@"node_modules[\\/]@qwen-code[\\/]", RegexOptions.IgnoreCase), "qwen"),
        (new(@"node_modules[\\/]@github[\\/]copilot", RegexOptions.IgnoreCase), "copilot"),
        (new(@"node_modules[\\/]opencode-ai[\\/]", RegexOptions.IgnoreCase), "opencode"),
    ];

    static readonly HashSet<string> Hosts = ["node", "bun", "python", "python3", "pythonw", "ollama"];

    static string Normalize(string exe)
    {
        var n = AiSessions.Basename(exe).ToLowerInvariant();
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n[..^4] : n;
    }

    /// <summary>The process name alone may be an agent, or needs its command line to tell.</summary>
    public static bool Candidate(string exe)
    {
        var n = Normalize(exe);
        return NativeNames.ContainsKey(n) || Hosts.Contains(n) || n == "ollama_llama_server";
    }

    public static bool NeedsCommandLine(string exe) => Hosts.Contains(Normalize(exe));

    public static ProcessMatch? Match(string exe, string? commandLine)
    {
        var n = Normalize(exe);
        var cmd = commandLine ?? "";
        if (n == "ollama_llama_server")
            return new ProcessMatch("ollama", true);
        if (n == "ollama")
        {
            var args = Tokens(cmd);
            if (args.Contains("runner"))
                return new ProcessMatch("ollama", true);
            return args.Contains("serve") ? new ProcessMatch("ollama", false) : null;
        }
        if (NativeNames.TryGetValue(n, out var tool))
            return new ProcessMatch(tool, false);
        if (!Hosts.Contains(n))
            return null;
        foreach (var (pattern, t) in Packages)
        {
            if (pattern.IsMatch(cmd))
                return new ProcessMatch(t, false);
        }
        var argv = Tokens(cmd);
        var script = argv.Count > 1 ? Normalize(argv[1]) : "";
        script = Regex.Replace(script, @"\.(c|m)?js$|\.py$", "");
        return NativeNames.TryGetValue(script, out var byScript) ? new ProcessMatch(byScript, false) : null;
    }

    /// <summary>Split a Windows command line on spaces, keeping quoted parts together.</summary>
    public static List<string> Tokens(string cmd)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var ch in cmd)
        {
            if (ch == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (cur.Length > 0)
                    list.Add(cur.ToString());
                cur.Clear();
                continue;
            }
            cur.Append(ch);
        }
        if (cur.Length > 0)
            list.Add(cur.ToString());
        return list;
    }
}
