// SPDX-License-Identifier: GPL-3.0-or-later
// island-agent: how AI CLIs talk to the island (a C# port of the Linux
// tools/island-agent, which is Python). The tiny Island.Agent console app
// only forwards its arguments here, so all of it is tested.
//
// Files, under %LOCALAPPDATA%\IlhaDinamica\agent\:
//   agents\<id>.json      state reported by hooks or by hand (busy, idle, waiting)
//   prompts\<id>.json     a permission request or a question; the hook waits
//   responses\<id>.json   the island's answer, written when you click
//   island.pid            present while the island runs; without it --ask steps
//                         aside at once and the agent asks in its terminal
//   claude-limits.json    rate limits Claude Code hands its status line
// Hooks must never break a session: every error is swallowed.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Island.Core;

public sealed class AgentPaths(string baseDir)
{
    public static AgentPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IlhaDinamica", "agent"));

    public string Base { get; } = baseDir;
    public string Agents => Path.Combine(Base, "agents");
    public string Prompts => Path.Combine(Base, "prompts");
    public string Responses => Path.Combine(Base, "responses");
    public string PidFile => Path.Combine(Base, "island.pid");
    public string LimitsFile => Path.Combine(Base, "claude-limits.json");

    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}

public static class AiProcess
{
    /// <summary>The process exists (false for pid ≤ 0).</summary>
    public static bool Alive(int pid)
    {
        if (pid <= 0)
            return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return true; // exists, but belongs to someone we may not query
        }
    }
}

// ------------------------------------------------------------- prompts ---

public sealed record PromptOption(string Label, string Description);
public sealed record PromptQuestion(string Question, IReadOnlyList<PromptOption> Options, bool MultiSelect);

/// <summary>A request waiting in prompts\: a permission (allow / always / deny) or questions.</summary>
public sealed class AgentPrompt
{
    public required string Id { get; init; }
    public string Kind { get; init; } = "permission";
    public string Tool { get; init; } = "other";
    public string SessionId { get; init; } = "";
    public string Cwd { get; init; } = "";
    public string ToolName { get; init; } = "";
    public JsonElement ToolInput { get; init; }
    public IReadOnlyList<PromptQuestion> Questions { get; init; } = [];
    public bool CanAlways { get; init; }
    public int Pid { get; init; }

    public static AgentPrompt? Parse(string id, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var d = doc.RootElement;
            if (d.ValueKind != JsonValueKind.Object)
                return null;
            var questions = new List<PromptQuestion>();
            if (d.TryGetProperty("questions", out var qs) && qs.ValueKind == JsonValueKind.Array)
            {
                foreach (var q in qs.EnumerateArray())
                {
                    if (q.ValueKind != JsonValueKind.Object)
                        continue;
                    var options = new List<PromptOption>();
                    if (q.TryGetProperty("options", out var os) && os.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var o in os.EnumerateArray())
                        {
                            if (o.ValueKind == JsonValueKind.Object)
                                options.Add(new PromptOption(AiSessions.Str(o, "label"), AiSessions.Str(o, "description")));
                        }
                    }
                    var multi = q.TryGetProperty("multiSelect", out var m) && m.ValueKind == JsonValueKind.True;
                    questions.Add(new PromptQuestion(AiSessions.Str(q, "question"), options, multi));
                }
            }
            return new AgentPrompt
            {
                Id = id,
                Kind = AiSessions.Str(d, "kind") is { Length: > 0 } k ? k : "permission",
                Tool = AiSessions.Str(d, "tool") is { Length: > 0 } t ? t : "other",
                SessionId = AiSessions.Str(d, "session_id"),
                Cwd = AiSessions.Str(d, "cwd"),
                ToolName = AiSessions.Str(d, "tool_name"),
                ToolInput = d.TryGetProperty("tool_input", out var ti) ? ti.Clone() : default,
                Questions = questions,
                CanAlways = d.TryGetProperty("can_always", out var ca) && ca.ValueKind == JsonValueKind.True,
                Pid = (int)AiSessions.Num(d, "pid"),
            };
        }
        catch (JsonException)
        {
            return null; // half written; the next scan gets it
        }
    }

    /// <summary>"executar um comando", "editar um arquivo"… or "usar {tool}".</summary>
    public static string Verb(string toolName) => toolName switch
    {
        "Bash" or "PowerShell" => L.T("executar um comando"),
        "Edit" or "MultiEdit" => L.T("editar um arquivo"),
        "Write" => L.T("criar um arquivo"),
        "NotebookEdit" => L.T("editar um notebook"),
        "Read" => L.T("ler um arquivo"),
        "WebFetch" => L.T("acessar uma página"),
        "WebSearch" => L.T("pesquisar na web"),
        "Task" or "Agent" => L.T("iniciar um subagente"),
        _ => L.F("usar {tool}", ("tool", toolName.Length > 0 ? toolName : L.T("uma ferramenta"))),
    };

    /// <summary>A short, readable summary of what the tool wants to do.</summary>
    public static string Describe(string toolName, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return "";
        string S(string name) => AiSessions.Str(input, name);
        if (S("command") is { Length: > 0 } cmd)
            return "$ " + cmd;
        if (S("file_path") is { Length: > 0 } file)
        {
            var old = S("old_string");
            return old.Length > 0 ? $"{file}\n− {old.Split('\n')[0]}\n+ {S("new_string").Split('\n')[0]}" : file;
        }
        foreach (var key in new[] { "url", "query", "description", "prompt" })
        {
            if (S(key) is { Length: > 0 } v)
                return v;
        }
        var json = input.GetRawText();
        return json.Length > 2 ? json : toolName;
    }
}

// ----------------------------------------------------------------- CLI ---

/// <summary>The island-agent command line. Returns the exit code; never throws.</summary>
public static class AgentCli
{
    static readonly Dictionary<string, string?> HookState = new()
    {
        ["UserPromptSubmit"] = "busy",
        ["PreToolUse"] = "busy",
        ["PostToolUse"] = "busy",
        ["SubagentStart"] = "busy",
        ["Notification"] = "waiting",
        ["PermissionRequest"] = "waiting",
        ["Stop"] = "idle",
        ["SubagentStop"] = null, // a subagent finishing does not idle the session
        ["SessionStart"] = "idle",
    };

    public const string Usage = """
        island-agent: report an AI agent's state to the Dynamic Island.
          island-agent --tool gemini --state busy|idle|waiting [--title T] [--message M] [--id X] [--pid N]
          island-agent --tool gemini --end
          island-agent --tool aider --wrap -- aider --model x
          island-agent --hook --tool claude          (Claude Code hook: JSON on stdin)
          island-agent --ask --tool claude [--timeout 100]   (answer from the island)
          island-agent --statusline                  (Claude Code statusLine: saves rate limits)
        """;

    sealed class Args
    {
        public string Tool = "other";
        public string? Id, State, Title, Message;
        public int? Pid;
        public bool End, Hook, Ask, Statusline, Help;
        public double Timeout = 100;
        public List<string>? Wrap;
    }

    static Args Parse(string[] argv)
    {
        var a = new Args();
        for (var i = 0; i < argv.Length; i++)
        {
            string Next() => i + 1 < argv.Length ? argv[++i] : "";
            switch (argv[i])
            {
                case "--tool": a.Tool = Next(); break;
                case "--id": a.Id = Next(); break;
                case "--state": a.State = Next(); break;
                case "--title": a.Title = Next(); break;
                case "--message": a.Message = Next(); break;
                case "--pid": a.Pid = int.TryParse(Next(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : null; break;
                case "--timeout": a.Timeout = double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t : 100; break;
                case "--end": a.End = true; break;
                case "--hook": a.Hook = true; break;
                case "--ask": a.Ask = true; break;
                case "--statusline": a.Statusline = true; break;
                case "-h" or "--help": a.Help = true; break;
                case "--wrap":
                    var rest = argv.Skip(i + 1).ToList();
                    if (rest.Count > 0 && rest[0] == "--")
                        rest.RemoveAt(0);
                    a.Wrap = rest;
                    i = argv.Length;
                    break;
            }
        }
        return a;
    }

    public static int Run(string[] argv, TextReader stdin, TextWriter stdout, AgentPaths paths)
    {
        try
        {
            var a = Parse(argv);
            if (a.Help)
            {
                stdout.WriteLine(Usage);
                return 0;
            }
            if (a.Statusline)
                return Statusline(stdin, stdout, paths);
            if (a.Ask)
                return Ask(a, stdin, stdout, paths);
            if (a.Hook)
                return Hook(a, stdin, paths);
            var id = a.Id ?? $"{a.Tool}-{Environment.ProcessId}";
            if (a.Wrap is { Count: > 0 } cmd)
                return Wrap(a, id, cmd, paths);
            if (a.End)
            {
                Remove(paths, id);
                return 0;
            }
            Write(paths, id, new()
            {
                ["tool"] = a.Tool,
                ["state"] = a.State ?? "busy",
                ["title"] = a.Title,
                ["message"] = a.Message,
                ["cwd"] = Environment.CurrentDirectory,
                ["pid"] = a.Pid,
            });
            return 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return 0; // a hook must never break the agent's session
        }
    }

    static string StatePath(AgentPaths paths, string id) => Path.Combine(paths.Agents, AiSessions.Safe(id) + ".json");

    /// <summary>Merge non-null fields into the agent's state file.</summary>
    internal static void Write(AgentPaths paths, string id, Dictionary<string, JsonNode?> record)
    {
        var path = StatePath(paths, id);
        JsonObject old;
        try
        {
            old = File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o ? o : new JsonObject();
        }
        catch (JsonException)
        {
            old = new JsonObject();
        }
        foreach (var (k, v) in record)
        {
            if (v is not null)
                old[k] = v;
        }
        old["id"] = id;
        old["updated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AgentPaths.WriteAtomic(path, old.ToJsonString());
    }

    static void Remove(AgentPaths paths, string id)
    {
        try
        {
            File.Delete(StatePath(paths, id));
        }
        catch (IOException) { }
    }

    static JsonObject? ReadPayload(TextReader stdin)
    {
        try
        {
            return JsonNode.Parse(stdin.ReadToEnd()) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static string S(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>The agent moved on (answered in the terminal): drop its pending prompts.</summary>
    static void ClearPrompts(AgentPaths paths, string tool, string session, string ev, JsonObject payload)
    {
        if (!Directory.Exists(paths.Prompts))
            return;
        var prefix = $"{AiSessions.Safe(tool)}-{AiSessions.Safe(session)}-";
        foreach (var path in Directory.EnumerateFiles(paths.Prompts, prefix + "*.json"))
        {
            if (ev == "PostToolUse")
            {
                // only the request for this very call (others may still be pending)
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject prompt
                        || S(prompt, "tool_name") != S(payload, "tool_name")
                        || !JsonNode.DeepEquals(prompt["tool_input"], payload["tool_input"]))
                        continue;
                }
                catch (Exception e) when (e is JsonException or IOException)
                {
                    continue;
                }
            }
            try
            {
                File.Delete(path);
            }
            catch (IOException) { }
        }
    }

    static int Hook(Args a, TextReader stdin, AgentPaths paths)
    {
        if (ReadPayload(stdin) is not { } payload)
            return 0;
        var ev = S(payload, "hook_event_name") is { Length: > 0 } e ? e : S(payload, "event");
        var session = S(payload, "session_id") is { Length: > 0 } sid ? sid : S(payload, "sessionId");
        if (session.Length == 0)
            session = Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
        var id = $"{a.Tool}-{AiSessions.Safe(session)}";
        if (ev is "PostToolUse" or "UserPromptSubmit" or "Stop" or "SessionEnd")
            ClearPrompts(paths, a.Tool, session, ev, payload);
        if (ev == "SessionEnd")
        {
            Remove(paths, id);
            return 0;
        }
        var state = HookState.TryGetValue(ev, out var mapped) ? mapped : "busy";
        if (state is null)
            return 0;
        // "Claude is waiting for your input" after a minute at the prompt is not
        // a request: the session is simply idle (only permissions and questions want you)
        if (ev == "Notification" && S(payload, "notification_type") is "idle_prompt" or "auth_success")
            state = "idle";
        var cwd = S(payload, "cwd") is { Length: > 0 } c ? c : Environment.CurrentDirectory;
        Write(paths, id, new()
        {
            ["tool"] = a.Tool,
            ["state"] = state,
            ["cwd"] = cwd,
            ["title"] = a.Title ?? AiSessions.Basename(cwd),
            ["message"] = ev == "Notification" ? S(payload, "message") : null,
            ["pid"] = a.Pid, // hooks run through a short-lived shell: its pid is meaningless
        });
        return 0;
    }

    /// <summary>The island's process is alive (its pid file names a running process).</summary>
    public static bool IslandRunning(AgentPaths paths)
    {
        try
        {
            return int.TryParse(File.ReadAllText(paths.PidFile).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) && AiProcess.Alive(pid);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static int Ask(Args a, TextReader stdin, TextWriter stdout, AgentPaths paths)
    {
        if (ReadPayload(stdin) is not { } payload || !IslandRunning(paths))
            return 0;
        var ev = S(payload, "hook_event_name");
        var toolName = S(payload, "tool_name");
        var toolInput = payload["tool_input"] as JsonObject ?? new JsonObject();
        string kind;
        JsonNode? questions = null;
        if (ev == "PreToolUse" && toolName == "AskUserQuestion")
        {
            kind = "question";
            if (toolInput["questions"] is not JsonArray { Count: > 0 } qs)
                return 0;
            questions = qs.DeepClone();
        }
        else if (ev == "PermissionRequest")
        {
            if (toolName is "AskUserQuestion" or "ExitPlanMode")
                return 0; // these need their own answer: leave them to the terminal
            kind = "permission";
        }
        else
        {
            return 0;
        }

        var session = AiSessions.Safe(S(payload, "session_id") is { Length: > 0 } sid ? sid : Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        var promptId = $"{AiSessions.Safe(a.Tool)}-{session}-{Environment.ProcessId}";
        var suggestions = payload["permission_suggestions"];
        var hasSuggestions = suggestions is JsonArray { Count: > 0 } || suggestions is JsonObject;
        var cwd = S(payload, "cwd") is { Length: > 0 } c ? c : Environment.CurrentDirectory;
        var promptPath = Path.Combine(paths.Prompts, promptId + ".json");
        var responsePath = Path.Combine(paths.Responses, promptId + ".json");
        Directory.CreateDirectory(paths.Responses);
        AgentPaths.WriteAtomic(promptPath, new JsonObject
        {
            ["kind"] = kind,
            ["tool"] = a.Tool,
            ["session_id"] = S(payload, "session_id"),
            ["cwd"] = cwd,
            ["tool_name"] = toolName,
            ["tool_input"] = toolInput.DeepClone(),
            ["questions"] = questions,
            ["can_always"] = hasSuggestions,
            ["pid"] = Environment.ProcessId,
            ["created"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        }.ToJsonString());
        var agentId = $"{a.Tool}-{session}";
        Write(paths, agentId, new()
        {
            ["tool"] = a.Tool,
            ["state"] = "waiting",
            ["cwd"] = cwd,
            ["title"] = AiSessions.Basename(cwd),
            ["message"] = kind == "question" ? L.T("pergunta") : L.F("permissão para {tool}", ("tool", toolName)),
        });

        JsonObject? response = null;
        var deadline = Stopwatch.StartNew();
        try
        {
            while (deadline.Elapsed.TotalSeconds < a.Timeout)
            {
                try
                {
                    if (File.Exists(responsePath) && JsonNode.Parse(File.ReadAllText(responsePath)) is JsonObject r)
                    {
                        response = r;
                        break;
                    }
                }
                catch (Exception e) when (e is JsonException or IOException) { }
                if (!File.Exists(promptPath) || !IslandRunning(paths))
                    break;
                Thread.Sleep(150);
            }
        }
        finally
        {
            foreach (var p in new[] { promptPath, responsePath })
            {
                try
                {
                    File.Delete(p);
                }
                catch (IOException) { }
            }
        }

        var decision = response is null ? "" : S(response, "decision");
        if (decision is "allow" or "always" or "deny" or "answer")
            Write(paths, agentId, new() { ["state"] = "busy", ["message"] = "" });
        if (HookOutput(kind, decision, response?["answers"] as JsonObject, hasSuggestions ? suggestions : null, toolInput) is { } output)
            stdout.Write(output);
        return 0;
    }

    /// <summary>What the hook prints for Claude Code, or null to let it ask in the terminal.</summary>
    public static string? HookOutput(string kind, string decision, JsonObject? answers, JsonNode? suggestions, JsonObject toolInput)
    {
        JsonObject? output = null;
        if (kind == "permission" && decision is "allow" or "always")
        {
            var result = new JsonObject { ["behavior"] = "allow" };
            if (decision == "always" && suggestions is not null)
                result["updatedPermissions"] = suggestions.DeepClone();
            output = new JsonObject { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = result } };
        }
        else if (kind == "permission" && decision == "deny")
        {
            output = new JsonObject
            {
                ["hookSpecificOutput"] = new JsonObject
                {
                    ["hookEventName"] = "PermissionRequest",
                    ["decision"] = new JsonObject { ["behavior"] = "deny", ["message"] = L.T("Negado pelo usuário na Ilha Dinâmica.") },
                },
            };
        }
        else if (kind == "question" && decision == "answer" && answers is not null)
        {
            var updated = (JsonObject)toolInput.DeepClone();
            updated["answers"] = answers.DeepClone();
            output = new JsonObject
            {
                ["hookSpecificOutput"] = new JsonObject
                {
                    ["hookEventName"] = "PreToolUse",
                    ["permissionDecision"] = "allow",
                    ["updatedInput"] = updated,
                },
            };
        }
        return output?.ToJsonString();
    }

    static int Statusline(TextReader stdin, TextWriter stdout, AgentPaths paths)
    {
        var payload = ReadPayload(stdin) ?? new JsonObject();
        var windows = new JsonObject();
        var parts = new List<string>();
        if (payload["model"] is JsonObject model && S(model, "display_name") is { Length: > 0 } name)
            parts.Add(name);
        foreach (var (wid, label) in new[] { ("five_hour", "5h"), ("seven_day", "7d") })
        {
            if (payload["rate_limits"]?[wid] is not JsonObject w || w["used_percentage"] is not JsonValue pv || !pv.TryGetValue<double>(out var pct))
                continue;
            windows[wid] = new JsonObject { ["used_percentage"] = pct, ["resets_at"] = w["resets_at"]?.DeepClone() };
            parts.Add($"{label} {Math.Round(pct).ToString(CultureInfo.InvariantCulture)}%");
        }
        if (windows.Count > 0)
            AgentPaths.WriteAtomic(paths.LimitsFile, new JsonObject { ["fetched"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ["windows"] = windows }.ToJsonString());
        stdout.WriteLine(string.Join(" · ", parts));
        return 0;
    }

    static int Wrap(Args a, string id, List<string> cmd, AgentPaths paths)
    {
        var joined = string.Join(' ', cmd);
        Write(paths, id, new()
        {
            ["tool"] = a.Tool,
            ["state"] = "busy",
            ["title"] = a.Title ?? (joined.Length > 60 ? joined[..60] : joined),
            ["cwd"] = Environment.CurrentDirectory,
            ["pid"] = Environment.ProcessId,
        });
        try
        {
            var psi = new ProcessStartInfo(cmd[0]) { UseShellExecute = false };
            foreach (var arg in cmd.Skip(1))
                psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            if (p is null)
                return 1;
            p.WaitForExit();
            return p.ExitCode;
        }
        finally
        {
            Remove(paths, id);
        }
    }
}

// --------------------------------------------------------------- hooks ---

/// <summary>
/// The island's hooks and status line in Claude Code's settings.json
/// (%USERPROFILE%\.claude\settings.json). Recognised by "island-agent" in the
/// command, so installing twice changes nothing and removing leaves the rest.
/// </summary>
public static class ClaudeHooks
{
    const string Marker = "island-agent";

    static string Quote(string exe) => "\"" + exe.Replace('\\', '/') + "\"";

    static JsonObject Entry(string? matcher, string command, int? timeout = null, bool async = false)
    {
        var hook = new JsonObject { ["type"] = "command", ["command"] = command };
        if (timeout is { } t)
            hook["timeout"] = t;
        if (async)
            hook["async"] = true;
        var e = new JsonObject();
        if (matcher is not null)
            e["matcher"] = matcher;
        e["hooks"] = new JsonArray(hook);
        return e;
    }

    static IEnumerable<(string Event, JsonObject Entry)> Template(string exe, bool prompts)
    {
        var q = Quote(exe);
        if (prompts)
        {
            yield return ("PermissionRequest", Entry("*", $"{q} --ask --tool claude --timeout 110", 120));
            yield return ("PreToolUse", Entry("AskUserQuestion", $"{q} --ask --tool claude --timeout 290", 300));
        }
        foreach (var ev in new[] { "PostToolUse", "Notification", "UserPromptSubmit", "Stop", "SessionEnd" })
            yield return (ev, Entry(null, $"{q} --hook --tool claude", async: true));
    }

    static JsonObject Load(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new JsonObject();
        return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
            ?? throw new JsonException("settings.json is not an object");
    }

    static bool Ours(JsonNode? entry) =>
        entry?["hooks"] is JsonArray hooks && hooks.Any(h => h?["command"] is JsonValue v && v.TryGetValue<string>(out var c) && c.Contains(Marker, StringComparison.OrdinalIgnoreCase));

    static bool OurStatusLine(JsonNode? s) =>
        s?["command"] is JsonValue v && v.TryGetValue<string>(out var c) && c.Contains(Marker, StringComparison.OrdinalIgnoreCase);

    static void Strip(JsonObject root)
    {
        if (root["hooks"] is JsonObject hooks)
        {
            foreach (var ev in hooks.Select(p => p.Key).ToList())
            {
                if (hooks[ev] is not JsonArray list)
                    continue;
                for (var i = list.Count - 1; i >= 0; i--)
                {
                    if (Ours(list[i]))
                        list.RemoveAt(i);
                }
                if (list.Count == 0)
                    hooks.Remove(ev);
            }
            if (hooks.Count == 0)
                root.Remove("hooks");
        }
        if (OurStatusLine(root["statusLine"]))
            root.Remove("statusLine");
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>settings.json with the island's hooks (replacing older ones) and, if none is set, its status line.</summary>
    /// <param name="prompts">Also answer permissions and questions from the island.</param>
    public static string Install(string? json, string agentExe, bool prompts)
    {
        var root = Load(json);
        Strip(root);
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach (var (ev, entry) in Template(agentExe, prompts))
        {
            if (hooks[ev] is not JsonArray list)
                hooks[ev] = list = new JsonArray();
            list.Add(entry);
        }
        // never take over a status line you set up yourself
        if (root["statusLine"] is null)
            root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = $"{Quote(agentExe)} --statusline" };
        return root.ToJsonString(Indented);
    }

    /// <summary>settings.json without anything the island added.</summary>
    public static string Uninstall(string? json)
    {
        var root = Load(json);
        Strip(root);
        return root.ToJsonString(Indented);
    }

    public static bool IsInstalled(string? json)
    {
        try
        {
            return Load(json)["hooks"] is JsonObject hooks && hooks.Any(p => p.Value is JsonArray list && list.Any(Ours));
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
