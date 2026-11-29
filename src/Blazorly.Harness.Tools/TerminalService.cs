using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record TerminalSessionInfo(string SessionId, string? Name, int Pid, bool Running);

/// <summary>
/// Persistent shell sessions over PIPED stdio — there is no PTY, so interactive TUIs
/// (vim, top, anything that needs terminal control sequences) are not supported.
/// Sessions are owned by the agent that opened them; other agents get an error.
/// </summary>
public sealed class TerminalService : IDisposable
{
    public const string ServiceKey = "terminals";
    public const string SentinelPrefix = "__BZT_DONE_";

    private const int SigInt = 2;
    private const int SigTerm = 15;
    private const int SigKill = 9;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);

    private readonly object _gate = new();
    private readonly Dictionary<string, TerminalSession> _sessions = new(StringComparer.Ordinal);
    private int _nextId;

    public string Open(Agent owner, string? name, string? cwd)
    {
        string id;
        lock (_gate) id = $"term_{Interlocked.Increment(ref _nextId)}";
        var workingDirectory = cwd ?? owner.Session.Header.Cwd ?? Directory.GetCurrentDirectory();
        // setsid puts the shell in its own session/process group so a kill can address
        // exactly the shell's group (kill(-pid)) — never the harness process itself and
        // never an unrelated pid picked up by a racy /proc tree walk.
        var setsid = FindSetsid();
        var startInfo = new ProcessStartInfo
        {
            FileName = setsid ?? "/bin/bash",
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Directory.GetCurrentDirectory(),
        };
        if (setsid is not null) startInfo.ArgumentList.Add("/bin/bash");
        startInfo.ArgumentList.Add("--noprofile");
        startInfo.ArgumentList.Add("--norc");
        startInfo.Environment["PS1"] = "$ ";
        var process = Process.Start(startInfo)
            ?? throw new ToolException("TERMINAL_START", "failed to spawn /bin/bash");

        var session = new TerminalSession(id, owner.Id, name, process, groupIsolated: setsid is not null);
        _ = Task.Run(() => PumpAsync(process.StandardOutput, session));
        _ = Task.Run(() => PumpAsync(process.StandardError, session));
        lock (_gate) _sessions[id] = session;
        return id;
    }

    private static string? FindSetsid()
    {
        if (!OperatingSystem.IsLinux()) return null;
        foreach (var candidate in new[] { "/usr/bin/setsid", "/bin/setsid" })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public IReadOnlyList<TerminalSessionInfo> List(Agent owner)
    {
        lock (_gate)
        {
            return _sessions.Values
                .Where(s => s.OwnerAgentId == owner.Id)
                .OrderBy(s => s.Id, StringComparer.Ordinal)
                .Select(s => new TerminalSessionInfo(s.Id, s.Name, s.Pid, s.Running))
                .ToList();
        }
    }

    public TerminalSessionInfo Info(Agent caller, string id)
    {
        var session = Resolve(caller, id);
        return new TerminalSessionInfo(session.Id, session.Name, session.Pid, session.Running);
    }

    /// <summary>Returns the current buffer snapshot (stdout+stderr, prompts included).</summary>
    public string Read(Agent caller, string id)
    {
        var session = Resolve(caller, id);
        lock (session.Gate) return session.Buffer.ToString();
    }

    /// <summary>
    /// Runs text, waits (up to waitMs) for the completion sentinel, and returns only the output
    /// produced since the previous send, with sentinel lines and any echoed command stripped.
    /// </summary>
    public async Task<string> SendAsync(Agent caller, string id, string text, int waitMs = 1500)
    {
        var session = Resolve(caller, id);
        int start;
        lock (session.Gate)
        {
            start = session.Buffer.Length;
            session.Mark = start;
        }
        var seq = session.NextSeq();
        var sentinel = $"{SentinelPrefix}{seq}_";
        Write(session, text + "\n");
        Write(session, $"echo \"{sentinel}$?\"\n");

        var deadline = Environment.TickCount64 + Math.Max(0, waitMs);
        while (Environment.TickCount64 < deadline)
        {
            if (ContainsSentinel(session, start, sentinel)) break;
            await Task.Delay(20).ConfigureAwait(false);
        }
        string output;
        lock (session.Gate)
        {
            output = session.Buffer.ToString(start, session.Buffer.Length - start);
            session.Mark = session.Buffer.Length;
        }
        return CleanOutput(output, sentinel, text);
    }

    /// <summary>Types text without submitting it (no newline, no sentinel wait); returns nothing.</summary>
    public void Write(Agent caller, string id, string text)
    {
        var session = Resolve(caller, id);
        Write(session, text);
    }

    /// <summary>Empties the buffer so Read (and any UI polling it) starts from blank.</summary>
    public void Clear(Agent caller, string id)
    {
        var session = Resolve(caller, id);
        lock (session.Gate)
        {
            session.Buffer.Clear();
            session.Mark = 0;
        }
    }

    /// <summary>
    /// Best-effort signal delivery. SIGINT interrupts the shell's direct children
    /// (what Ctrl+C would do in a real terminal); SIGTERM and SIGKILL take down the
    /// shell and — when it runs in its own process group — everything it spawned,
    /// without ever touching the harness process.
    /// </summary>
    public void Signal(Agent caller, string id, string signal)
    {
        var session = Resolve(caller, id);
        switch (signal)
        {
            case "SIGKILL":
                KillTree(session);
                break;
            case "SIGINT":
                if (OperatingSystem.IsLinux()) InterruptChildren(session);
                else Write(session, "\x03");
                break;
            case "SIGTERM":
                KillTree(session);
                break;
            default:
                throw new ToolException("INVALID_SIGNAL", $"unknown signal '{signal}' (expected SIGINT, SIGTERM, or SIGKILL)");
        }
    }

    public void Close(Agent caller, string id)
    {
        var session = Resolve(caller, id);
        lock (_gate) _sessions.Remove(id);
        KillTree(session);
        session.Process.Dispose();
    }

    public void Dispose()
    {
        List<TerminalSession> sessions;
        lock (_gate)
        {
            sessions = [.. _sessions.Values];
            _sessions.Clear();
        }
        foreach (var session in sessions)
        {
            KillTree(session);
            session.Process.Dispose();
        }
    }

    internal TerminalSession Resolve(Agent caller, string id)
    {
        TerminalSession? session;
        lock (_gate) _sessions.TryGetValue(id, out session);
        if (session is null)
            throw new ToolException("NO_SESSION", $"no terminal session '{id}'");
        if (!string.Equals(session.OwnerAgentId, caller.Id, StringComparison.Ordinal))
            throw new ToolException("NOT_OWNER", $"terminal session '{id}' belongs to another agent");
        return session;
    }

    private static async Task PumpAsync(StreamReader reader, TerminalSession session)
    {
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer).ConfigureAwait(false);
                if (read <= 0) break;
                lock (session.Gate) session.Buffer.Append(buffer, 0, read);
            }
        }
        catch
        {
            // the stream closed: the pump ends
        }
    }

    private static void Write(TerminalSession session, string text)
    {
        try
        {
            var writer = session.Process.StandardInput;
            writer.Write(text);
            writer.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new ToolException("SESSION_CLOSED", $"terminal session '{session.Id}' is no longer running");
        }
    }

    private static bool ContainsSentinel(TerminalSession session, int start, string sentinel)
    {
        lock (session.Gate)
        {
            if (session.Buffer.Length <= start) return false;
            return session.Buffer.ToString(start, session.Buffer.Length - start).Contains(sentinel, StringComparison.Ordinal);
        }
    }

    private static string CleanOutput(string output, string sentinel, string command)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n');
        var kept = lines.Where(line => !line.Contains(sentinel, StringComparison.Ordinal)).ToList();
        // piped shells do not echo, but strip the command line when one is present
        var echoed = command.Trim();
        if (kept.Count > 0 && echoed.Length > 0)
        {
            var first = kept[0].Trim();
            if (first.StartsWith("$ ", StringComparison.Ordinal)) first = first[2..].Trim();
            if (first == echoed) kept.RemoveAt(0);
        }
        return string.Join('\n', kept).Trim();
    }

    /// <summary>
    /// Kills the shell and what it spawned. Group-isolated shells (setsid) are taken down
    /// with one kill(-pgid) — exact and race-free. Otherwise only the shell itself is
    /// killed: Process.Kill(entireProcessTree) snapshots /proc and can catch unrelated
    /// processes via pid reuse, so it is never used here.
    /// </summary>
    private static void KillTree(TerminalSession session)
    {
        try
        {
            if (session.Process.HasExited) return;
            if (session.GroupIsolated && OperatingSystem.IsLinux())
            {
                kill(-session.Process.Id, SigKill); // the shell's whole group, nothing else
            }
            else
            {
                session.Process.Kill();
            }
        }
        catch
        {
            // best-effort teardown
        }
    }

    /// <summary>What Ctrl+C would do: interrupt the commands the shell is currently
    /// running (its direct children). SIGINT first; children that ignore it (the ignore
    /// disposition is inherited when the harness itself was started as a background job —
    /// POSIX forbids the shell from resetting it) get SIGTERM shortly after.</summary>
    private static void InterruptChildren(TerminalSession session)
    {
        var children = DirectChildren(session.Process.Id);
        foreach (var child in children) kill(child, SigInt);
        if (children.Count == 0) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(200).ConfigureAwait(false);
            foreach (var child in children)
            {
                try
                {
                    if (Directory.Exists($"/proc/{child}")) kill(child, SigTerm);
                }
                catch { /* raced with exit */ }
            }
        });
    }

    /// <summary>Direct children of a pid from /proc (Linux); empty elsewhere.</summary>
    private static IReadOnlyList<int> DirectChildren(int parentPid)
    {
        if (!OperatingSystem.IsLinux()) return [];
        try
        {
            var children = new List<int>();
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                var name = Path.GetFileName(dir.AsSpan());
                if (name.Length == 0 || !char.IsAsciiDigit(name[0])) continue;
                var statPid = int.Parse(name);
                if (statPid == parentPid) continue;
                try
                {
                    // field 4 of /proc/<pid>/stat is the parent pid; comm (field 2) may
                    // contain spaces, so parse after the closing paren.
                    var text = File.ReadAllText(Path.Combine(dir, "stat"));
                    var close = text.LastIndexOf(')');
                    if (close < 0) continue;
                    var fields = text[(close + 2)..].Split(' ');
                    if (fields.Length >= 2 && int.Parse(fields[1]) == parentPid)
                        children.Add(statPid);
                }
                catch
                {
                    // the process exited between the enumeration and the read
                }
            }
            return children;
        }
        catch
        {
            return [];
        }
    }

    internal sealed class TerminalSession(string id, string ownerAgentId, string? name, Process process, bool groupIsolated)
    {
        public string Id { get; } = id;
        public string OwnerAgentId { get; } = ownerAgentId;
        public string? Name { get; } = name;
        public Process Process { get; } = process;
        public bool GroupIsolated { get; } = groupIsolated;
        internal readonly StringBuilder Buffer = new();
        internal readonly object Gate = new();
        internal int Mark;
        private int _seq;

        public int Pid
        {
            get { try { return Process.Id; } catch { return -1; } }
        }

        public bool Running
        {
            get { try { return !Process.HasExited; } catch { return false; } }
        }

        internal int NextSeq() => Interlocked.Increment(ref _seq);
    }
}

internal static class TerminalToolCommon
{
    internal static Agent RequireAgent(ToolRunContext exec)
        => exec.Agent ?? throw new ToolException("NO_AGENT", "terminal tools require an owning agent");
}

public sealed record TerminalArgs(
    string Action,
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    string? Type = null,
    string? Name = null,
    string? Cwd = null,
    string? Text = null,
    bool? Submit = null,
    string? Signal = null,
    int? Offset = null,
    int? Count = null);

public sealed record TerminalToolOutput(
    string Action,
    string? SessionId = null,
    string? Name = null,
    int? Pid = null,
    IReadOnlyList<TerminalSessionInfo>? Sessions = null,
    string? Text = null,
    int? TotalLines = null,
    string? Output = null,
    string? Signal = null,
    bool? Closed = null);

/// <summary>terminal: open, list, read, send, signal, or close persistent piped shell sessions.</summary>
public sealed class TerminalTool(TerminalService terminals) : ToolDefinition<TerminalArgs, TerminalToolOutput>
{
    public override string Name => "terminal";

    public override string Description =>
        "Manage persistent interactive shell sessions whose cwd/variables survive across calls (piped stdio; no PTY/TUI): "
        + "'open' starts a shell, 'list' lists sessions, 'read' tails captured output, 'send' sends text/command, "
        + "'signal' delivers SIGINT/SIGTERM/SIGKILL, 'close' terminates and removes a session.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'open', 'list', 'read', 'send', 'signal', or 'close'.", values:
            [
                JsonSerializer.SerializeToElement("open"),
                JsonSerializer.SerializeToElement("list"),
                JsonSerializer.SerializeToElement("read"),
                JsonSerializer.SerializeToElement("send"),
                JsonSerializer.SerializeToElement("signal"),
                JsonSerializer.SerializeToElement("close"),
            ]),
            ["session_id"] = JsonSchema.String("Terminal session id (required for read/send/signal/close)."),
            ["type"] = JsonSchema.String("Terminal kind for 'open' (defaults to 'shell').", values: [JsonSerializer.SerializeToElement("shell")]),
            ["name"] = JsonSchema.String("Optional display name for 'open'."),
            ["cwd"] = JsonSchema.String("Working directory for 'open'."),
            ["text"] = JsonSchema.String("Command or text for 'send'."),
            ["submit"] = JsonSchema.Boolean("Press enter after text for 'send' (default true)."),
            ["signal"] = JsonSchema.String("Signal for 'signal'.", values:
            [
                JsonSerializer.SerializeToElement("SIGINT"),
                JsonSerializer.SerializeToElement("SIGTERM"),
                JsonSerializer.SerializeToElement("SIGKILL"),
            ]),
            ["offset"] = JsonSchema.Integer("Lines to skip back from end for 'read' (default 0)."),
            ["count"] = JsonSchema.Integer("Max lines for 'read' (default 500)."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["sessionId"] = JsonSchema.String(),
            ["name"] = JsonSchema.String(),
            ["pid"] = JsonSchema.Integer(),
            ["sessions"] = JsonSchema.Array(new JsonSchema.Schema
            {
                Type = "object",
                Properties = new Dictionary<string, JsonSchema.Schema>
                {
                    ["sessionId"] = JsonSchema.String(),
                    ["name"] = JsonSchema.String(),
                    ["pid"] = JsonSchema.Integer(),
                    ["running"] = JsonSchema.Boolean(),
                },
                Required = ["sessionId", "pid", "running"],
                AdditionalProperties = false,
            }),
            ["text"] = JsonSchema.String(),
            ["totalLines"] = JsonSchema.Integer(),
            ["output"] = JsonSchema.String(),
            ["signal"] = JsonSchema.String(),
            ["closed"] = JsonSchema.Boolean(),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(TerminalArgs args) => args.Action is "list" or "read";

    protected override async Task<TerminalToolOutput> ExecuteTyped(TerminalArgs args, ToolRunContext exec)
    {
        var agent = TerminalToolCommon.RequireAgent(exec);
        switch (args.Action)
        {
            case "open":
            {
                var kind = string.IsNullOrWhiteSpace(args.Type) ? "shell" : args.Type;
                if (kind != "shell")
                    throw new ToolException(ToolErrorCodes.InvalidArgs, $"unsupported terminal type '{kind}'");
                var id = terminals.Open(agent, args.Name, args.Cwd);
                var info = terminals.Info(agent, id);
                return new TerminalToolOutput("open", SessionId: info.SessionId, Name: info.Name, Pid: info.Pid);
            }
            case "list":
                return new TerminalToolOutput("list", Sessions: terminals.List(agent));
            case "read":
            {
                var id = RequireSessionId(args.SessionId);
                var buffer = terminals.Read(agent, id);
                var lines = buffer.Replace("\r\n", "\n").Split('\n');
                var count = args.Count is > 0 ? args.Count.Value : 500;
                var skip = Math.Max(0, lines.Length - count - Math.Max(0, args.Offset ?? 0));
                var window = string.Join('\n', lines.Skip(skip).Take(count));
                return new TerminalToolOutput("read", SessionId: id, Text: window, TotalLines: lines.Length);
            }
            case "send":
            {
                var id = RequireSessionId(args.SessionId);
                if (args.Text is null)
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "text is required for action 'send'");
                if (args.Submit == false)
                {
                    terminals.Write(agent, id, args.Text);
                    return new TerminalToolOutput("send", SessionId: id, Output: "");
                }
                var output = await terminals.SendAsync(agent, id, args.Text).ConfigureAwait(false);
                return new TerminalToolOutput("send", SessionId: id, Output: output);
            }
            case "signal":
            {
                var id = RequireSessionId(args.SessionId);
                if (string.IsNullOrWhiteSpace(args.Signal))
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "signal is required for action 'signal'");
                terminals.Signal(agent, id, args.Signal);
                return new TerminalToolOutput("signal", SessionId: id, Signal: args.Signal);
            }
            case "close":
            {
                var id = RequireSessionId(args.SessionId);
                terminals.Close(agent, id);
                return new TerminalToolOutput("close", SessionId: id, Closed: true);
            }
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown terminal action '{args.Action}'");
        }
    }

    private static string RequireSessionId(string? sessionId)
        => string.IsNullOrWhiteSpace(sessionId)
            ? throw new ToolException(ToolErrorCodes.InvalidArgs, "session_id is required for this action")
            : sessionId.Trim();

    protected override IReadOnlyList<ContentBlock> RenderTyped(TerminalArgs args, TerminalToolOutput output) => output.Action switch
    {
        "open" => [new TextBlock($"Opened terminal session {output.SessionId} (pid {output.Pid}).")],
        "list" => RenderList(output.Sessions),
        "read" => [new TextBlock(output.Text is { Length: > 0 } t ? t : "(no output)")],
        "send" => [new TextBlock(output.Output is { Length: > 0 } o ? o : "(no output)")],
        "signal" => [new TextBlock($"Sent {output.Signal} to terminal session {output.SessionId}.")],
        "close" => [new TextBlock($"Closed terminal session {output.SessionId}.")],
        _ => [new TextBlock("(no output)")],
    };

    private static IReadOnlyList<ContentBlock> RenderList(IReadOnlyList<TerminalSessionInfo>? sessions)
    {
        if (sessions is null || sessions.Count == 0) return [new TextBlock("No open terminal sessions.")];
        var builder = new StringBuilder();
        foreach (var session in sessions)
        {
            builder.Append(session.SessionId);
            if (session.Name is { Length: > 0 }) builder.Append(" (").Append(session.Name).Append(')');
            builder.Append(session.Running ? " running" : " exited").AppendLine();
        }
        return [new TextBlock(builder.ToString().TrimEnd())];
    }

    protected override ToolCallView? PresentCallTyped(TerminalArgs args) => args.Action switch
    {
        "open" => new() { Card = "terminal", Kind = "execute", Title = args.Name is { Length: > 0 } ? $"open {args.Name}" : "open shell" },
        "send" => new() { Card = "terminal", Kind = "execute", Title = args.Text ?? "send" },
        "signal" => new() { Card = "terminal", Kind = "execute", Title = $"{args.Signal} {args.SessionId}" },
        "read" => new() { Card = "terminal", Kind = "read", Title = args.SessionId ?? "terminal" },
        "close" => new() { Card = "terminal", Kind = "delete", Title = $"close {args.SessionId}" },
        _ => new() { Card = "generic", Kind = "other", Title = $"terminal {args.Action}" },
    };

    protected override ToolResultView? PresentResultTyped(TerminalArgs args, ToolExecutionResult result)
        => args.Action is "read" or "send"
            ? new() { Card = "terminal", Title = args.Text ?? args.SessionId ?? "terminal", Text = result.Content.OfType<TextBlock>().FirstOrDefault()?.Text }
            : null;
}

/// <summary>Mounts the consolidated persistent-terminal tool.</summary>
public sealed class TerminalPlugin : HarnessPlugin
{
    public TerminalPlugin() : this(null) { }

    public TerminalPlugin(TerminalService? service) => Service = service ?? new TerminalService();

    public override string Name => "terminals";
    public override string[] Inject { get; } = ["tools"];

    public TerminalService Service { get; }

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        ctx.Provide(TerminalService.ServiceKey, Service);
        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new TerminalTool(Service)).Dispose);
        ctx.Effect(Service.Dispose);
        return Task.CompletedTask;
    }
}
