using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record SessionHistoryArgs(
    string Action,
    string? Query = null,
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    [property: JsonPropertyName("from_seq")] int? FromSeq = null,
    [property: JsonPropertyName("to_seq")] int? ToSeq = null,
    int? Seq = null);

public sealed record SessionSearchMatch(string SessionId, string? Title, string Kind, string Snippet);
public sealed record SessionEventHit(int Seq, string Type, string Snippet);
public sealed record SessionEventView(int Seq, string Type);
public sealed record SessionTraceEntry(string SessionId, string Relation, string? Title);
public sealed record SessionEventLink(int Seq, string Type, string Relation);

public sealed record SessionHistoryOutput(
    string Action,
    string? SessionId = null,
    IReadOnlyList<SessionSearchMatch>? Matches = null,
    IReadOnlyList<SessionEventHit>? Hits = null,
    IReadOnlyList<SessionEventView>? Events = null,
    IReadOnlyList<SessionTraceEntry>? Lineage = null,
    int? Seq = null,
    IReadOnlyList<SessionEventLink>? Related = null,
    bool? Capped = null,
    int? Total = null);

/// <summary>session_history: search past sessions or events, read event logs, and trace session/event lineage.</summary>
public sealed class SessionHistoryTool(SessionStore store) : ToolDefinition<SessionHistoryArgs, SessionHistoryOutput>
{
    public const int MaxHits = 20;
    public const int MaxPersistedSessions = 50;
    public const int MaxEvents = 200;
    private const int SnippetWidth = 40;

    public override string Name => "session_history";

    public override string Description =>
        "Inspect past and live sessions: 'search' finds phrase matches across workspace sessions (or inside one session_id), "
        + "'events' lists seq/type log entries (bounded by from_seq/to_seq), 'trace' shows fork lineage, "
        + "'event_trace' shows derivation links for a single event seq.";

    public override int? TimeoutMs => 30_000;

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'search', 'events', 'trace', or 'event_trace'.", values:
            [
                JsonSerializer.SerializeToElement("search"),
                JsonSerializer.SerializeToElement("events"),
                JsonSerializer.SerializeToElement("trace"),
                JsonSerializer.SerializeToElement("event_trace"),
            ]),
            ["query"] = JsonSchema.String("Case-insensitive phrase for 'search'."),
            ["session_id"] = JsonSchema.String("Target session id (optional for 'search'; required for events/trace/event_trace)."),
            ["from_seq"] = JsonSchema.Integer("First seq inclusive for 'events'."),
            ["to_seq"] = JsonSchema.Integer("Last seq inclusive for 'events'."),
            ["seq"] = JsonSchema.Integer("Event seq for 'event_trace'."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["sessionId"] = JsonSchema.String(),
            ["matches"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["hits"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["events"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["lineage"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["seq"] = JsonSchema.Integer(),
            ["related"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["capped"] = JsonSchema.Boolean(),
            ["total"] = JsonSchema.Integer(),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(SessionHistoryArgs args) => true;

    protected override async Task<SessionHistoryOutput> ExecuteTyped(SessionHistoryArgs args, ToolRunContext exec)
    {
        switch (args.Action)
        {
            case "search":
                return string.IsNullOrWhiteSpace(args.SessionId)
                    ? await SearchWorkspaceAsync(args.Query, exec).ConfigureAwait(false)
                    : await SearchSessionEventsAsync(args.SessionId.Trim(), args.Query, exec.Signal).ConfigureAwait(false);
            case "events":
                return await ReadEventsAsync(RequireSessionId(args.SessionId), args.FromSeq, args.ToSeq, exec.Signal).ConfigureAwait(false);
            case "trace":
                return await TraceSessionAsync(RequireSessionId(args.SessionId), exec.Signal).ConfigureAwait(false);
            case "event_trace":
                if (args.Seq is null) throw new ToolException(ToolErrorCodes.InvalidArgs, "seq is required for action 'event_trace'");
                return await TraceEventAsync(RequireSessionId(args.SessionId), args.Seq.Value, exec.Signal).ConfigureAwait(false);
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown session_history action '{args.Action}'");
        }
    }

    private static string RequireSessionId(string? sessionId)
        => string.IsNullOrWhiteSpace(sessionId)
            ? throw new ToolException(ToolErrorCodes.InvalidArgs, "session_id is required for this action")
            : sessionId.Trim();

    private async Task<SessionHistoryOutput> SearchWorkspaceAsync(string? rawQuery, ToolRunContext exec)
    {
        if (exec.Agent is null)
            throw new ToolException("NO_AGENT", "session search requires an owning agent for workspace authority");
        var query = rawQuery?.Trim() ?? "";
        if (query.Length == 0) throw new ToolException(ToolErrorCodes.InvalidArgs, "query must be non-empty");
        var root = Path.GetFullPath(exec.Agent.Session.Header.Cwd ?? Directory.GetCurrentDirectory());
        var index = exec.Agent.Ctx.TryGet<SessionSearchIndex>(SessionSearchIndex.ServiceKey);

        var matches = new List<SessionSearchMatch>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in store.LiveSessions())
        {
            seen.Add(session.Id);
            if (!WithinWorkspace(session.Header.Cwd, root)) continue;
            if (index is not null)
            {
                var title = await index.SyncSessionAsync(session.Id, session.Events, exec.Signal).ConfigureAwait(false);
                if (!await AddIndexHits(index, session.Id, title, query, matches, MaxHits - matches.Count, exec.Signal).ConfigureAwait(false))
                    return new SessionHistoryOutput("search", Matches: matches, Capped: matches.Count >= MaxHits);
            }
            else
            {
                ScanEvents(session.Id, session.Events, query, matches);
            }
            if (matches.Count >= MaxHits)
                return new SessionHistoryOutput("search", Matches: matches, Capped: true);
        }

        if (store.Persistence is { } persistence)
        {
            var headers = await persistence.ListAsync(exec.Signal).ConfigureAwait(false);
            foreach (var header in headers.OrderByDescending(h => h.CreatedAt).Take(MaxPersistedSessions))
            {
                if (matches.Count >= MaxHits) break;
                if (seen.Contains(header.Id) || !WithinWorkspace(header.Cwd, root)) continue;
                IReadOnlyList<SessionEvent> events;
                try { (_, events) = await persistence.LoadAsync(header.Id, exec.Signal).ConfigureAwait(false); }
                catch { continue; }
                if (index is not null)
                {
                    var title = await index.SyncSessionAsync(header.Id, events, exec.Signal).ConfigureAwait(false);
                    if (!await AddIndexHits(index, header.Id, title, query, matches, MaxHits - matches.Count, exec.Signal).ConfigureAwait(false))
                        return new SessionHistoryOutput("search", Matches: matches, Capped: matches.Count >= MaxHits);
                }
                else
                {
                    ScanEvents(header.Id, events, query, matches);
                }
            }
        }
        return new SessionHistoryOutput("search", Matches: matches, Capped: matches.Count >= MaxHits);
    }

    private async Task<SessionHistoryOutput> SearchSessionEventsAsync(string sessionId, string? rawQuery, CancellationToken ct)
    {
        var query = rawQuery?.Trim() ?? "";
        if (query.Length == 0) throw new ToolException(ToolErrorCodes.InvalidArgs, "query must be non-empty");
        var events = await LoadEventsAsync(store, sessionId, ct).ConfigureAwait(false);
        var hits = new List<SessionEventHit>();
        foreach (var e in events)
        {
            var text = EventText(e);
            if (text is null || !text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            hits.Add(new SessionEventHit(e.Seq, e.Type, SnippetOf(text, query)));
            if (hits.Count >= MaxHits) break;
        }
        return new SessionHistoryOutput("search", SessionId: sessionId, Hits: hits, Capped: hits.Count >= MaxHits);
    }

    private async Task<SessionHistoryOutput> ReadEventsAsync(string sessionId, int? fromSeq, int? toSeq, CancellationToken ct)
    {
        var events = await LoadEventsAsync(store, sessionId, ct).ConfigureAwait(false);
        var from = Math.Max(0, fromSeq ?? 0);
        var to = Math.Min(toSeq ?? int.MaxValue, events.Count - 1);
        var range = to < from
            ? []
            : events.SkipWhile(e => e.Seq < from).TakeWhile(e => e.Seq <= to).ToList();
        var total = range.Count;
        var capped = total > MaxEvents;
        return new SessionHistoryOutput("events",
            SessionId: sessionId,
            Events: [.. range.Take(MaxEvents).Select(e => new SessionEventView(e.Seq, e.Type))],
            Capped: capped,
            Total: total);
    }

    private async Task<SessionHistoryOutput> TraceSessionAsync(string sessionId, CancellationToken ct)
    {
        var live = store.LiveSessions().ToDictionary(s => s.Id, StringComparer.Ordinal);
        var persisted = new Dictionary<string, SessionHeader>(StringComparer.Ordinal);
        if (store.Persistence is { } persistence)
        {
            foreach (var header in await persistence.ListAsync(ct).ConfigureAwait(false))
                persisted.TryAdd(header.Id, header);
        }
        if (!live.ContainsKey(sessionId) && !persisted.ContainsKey(sessionId))
            throw new ToolException("SESSION_NOT_FOUND", $"session '{sessionId}' is neither live nor persisted");

        string? ParentOf(string id)
            => live.TryGetValue(id, out var s) ? s.Header.ParentSession
                : persisted.TryGetValue(id, out var h) ? h.ParentSession : null;

        string? TitleOfId(string id)
            => live.TryGetValue(id, out var s) ? TitleOf(s.Events) : null;

        var lineage = new List<SessionTraceEntry>();
        var ancestors = new Stack<string>();
        for (var parent = ParentOf(sessionId); parent is not null; parent = ParentOf(parent))
        {
            if (parent == sessionId || ancestors.Contains(parent)) break;
            ancestors.Push(parent);
        }
        foreach (var ancestor in ancestors)
            lineage.Add(new SessionTraceEntry(ancestor, "ancestor", TitleOfId(ancestor)));
        lineage.Add(new SessionTraceEntry(sessionId, "self", TitleOfId(sessionId)));

        var seen = new HashSet<string>(lineage.Select(e => e.SessionId), StringComparer.Ordinal);
        var frontier = new Queue<string>();
        frontier.Enqueue(sessionId);
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var candidate in live.Keys.Concat(persisted.Keys))
            {
                if (!seen.Add(candidate)) continue;
                if (!string.Equals(ParentOf(candidate), current, StringComparison.Ordinal)) { seen.Remove(candidate); continue; }
                lineage.Add(new SessionTraceEntry(candidate, "descendant", TitleOfId(candidate)));
                frontier.Enqueue(candidate);
            }
        }
        return new SessionHistoryOutput("trace", SessionId: sessionId, Lineage: lineage);
    }

    private async Task<SessionHistoryOutput> TraceEventAsync(string sessionId, int seq, CancellationToken ct)
    {
        var events = await LoadEventsAsync(store, sessionId, ct).ConfigureAwait(false);
        var target = events.FirstOrDefault(e => e.Seq == seq)
            ?? throw new ToolException("SESSION_EVENT_NOT_FOUND", $"session '{sessionId}' has no event seq {seq}");
        var related = new List<SessionEventLink>();
        if (target.SourceEventSeqs is { } sources)
        {
            foreach (var srcSeq in sources)
            {
                var source = events.FirstOrDefault(e => e.Seq == srcSeq);
                related.Add(new SessionEventLink(srcSeq, source?.Type ?? "unknown", "source"));
            }
        }
        foreach (var e in events)
        {
            if (e.Seq != seq && e.SourceEventSeqs?.Contains(seq) == true)
                related.Add(new SessionEventLink(e.Seq, e.Type, "derived"));
        }
        if (TryTurnOf(target, out var turn))
        {
            foreach (var e in events)
            {
                if (e.Seq != seq && TryTurnOf(e, out var other) && other == turn)
                    related.Add(new SessionEventLink(e.Seq, e.Type, "same-turn"));
            }
        }
        return new SessionHistoryOutput("event_trace", SessionId: sessionId, Seq: seq, Related: related);
    }

    private static async Task<bool> AddIndexHits(
        SessionSearchIndex index, string sessionId, string? title, string query,
        List<SessionSearchMatch> matches, int budget, CancellationToken ct)
    {
        foreach (var hit in await index.SearchAsync(query, sessionId, Math.Max(1, budget), ct).ConfigureAwait(false))
        {
            matches.Add(new SessionSearchMatch(sessionId, title, KindOf(hit.Type), SnippetOf(hit.Text, query)));
            if (matches.Count >= MaxHits) return false;
        }
        return true;
    }

    private static string KindOf(string type) => type switch
    {
        SessionEventTypes.UserMessage => "user",
        SessionEventTypes.AssistantMessage => "assistant",
        SessionEventTypes.ToolCall => "tool",
        _ => type,
    };

    private static void ScanEvents(string sessionId, IReadOnlyList<SessionEvent> events, string query, List<SessionSearchMatch> matches)
    {
        foreach (var e in events)
        {
            if (e.Type != SessionEventTypes.UserMessage && e.Type != SessionEventTypes.AssistantMessage) continue;
            var message = e.Type == SessionEventTypes.UserMessage
                ? SessionEventRead.MessageOf(e)
                : SessionEventRead.AssistantMessageOf(e).Message;
            var text = message.FlattenText();
            if (!text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            matches.Add(new SessionSearchMatch(sessionId, TitleOf(events), e.Type == SessionEventTypes.UserMessage ? "user" : "assistant", SnippetOf(text, query)));
            if (matches.Count >= MaxHits) return;
        }
    }

    internal static string? TitleOf(IReadOnlyList<SessionEvent> events)
    {
        for (var i = events.Count - 1; i >= 0; i--)
        {
            if (events[i].Type == SessionEventTypes.SessionTitle) return SessionEventRead.TitleOf(events[i]);
        }
        foreach (var e in events)
        {
            if (e.Type != SessionEventTypes.UserMessage) continue;
            var text = SessionEventRead.MessageOf(e).FlattenText();
            if (text.Length > 0) return text.Length > 80 ? text[..80] : text;
        }
        return null;
    }

    internal static string SnippetOf(string text, string query)
    {
        if (text.Length <= SnippetWidth) return text;
        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        var center = index < 0 ? SnippetWidth / 2 : Math.Clamp(index + query.Length / 2, 0, text.Length - 1);
        var start = Math.Clamp(center - SnippetWidth / 2, 0, text.Length - SnippetWidth);
        var snippet = text.Substring(start, SnippetWidth).Trim();
        return (start > 0 ? "…" : "") + snippet + (start + SnippetWidth < text.Length ? "…" : "");
    }

    private static bool WithinWorkspace(string? cwd, string root)
    {
        if (cwd is null) return true;
        var full = Path.GetFullPath(cwd);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return string.Equals(full, root, StringComparison.Ordinal) || full.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string? EventText(SessionEvent e)
    {
        if (e.Type == SessionEventTypes.UserMessage) return SessionEventRead.MessageOf(e).FlattenText();
        if (e.Type == SessionEventTypes.AssistantMessage) return SessionEventRead.AssistantMessageOf(e).Message.FlattenText();
        if (e.Type == SessionEventTypes.ToolCall)
        {
            try { return SessionEventRead.ToolCallOf(e).Name; }
            catch { return null; }
        }
        return null;
    }

    private static bool TryTurnOf(SessionEvent e, out int turn)
    {
        turn = 0;
        if (e.Data.ValueKind != JsonValueKind.Object) return false;
        return e.Data.TryGetProperty("turn", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out turn);
    }

    internal static async Task<IReadOnlyList<SessionEvent>> LoadEventsAsync(SessionStore store, string sessionId, CancellationToken ct)
    {
        var live = store.Get(sessionId)?.Events;
        if (live is not null) return live;
        if (store.Persistence is not { } persistence)
            throw new ToolException("SESSION_NOT_FOUND", $"session '{sessionId}' is not live and no persistence backend is mounted");
        try
        {
            (_, var events) = await persistence.LoadAsync(sessionId, ct).ConfigureAwait(false);
            return events;
        }
        catch (HarnessException) { throw; }
        catch { throw new ToolException("SESSION_NOT_FOUND", $"session '{sessionId}' could not be loaded"); }
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(SessionHistoryArgs args, SessionHistoryOutput output)
    {
        switch (output.Action)
        {
            case "search" when output.Hits is not null:
            {
                if (output.Hits.Count == 0) return [new TextBlock($"No matches for '{args.Query}' in session '{output.SessionId}'.")];
                var sb = new StringBuilder();
                foreach (var hit in output.Hits) sb.Append(hit.Seq).Append(' ').Append(hit.Type).Append(' ').AppendLine(hit.Snippet);
                if (output.Capped == true) sb.AppendLine($"(capped at {MaxHits} hits)");
                return [new TextBlock(sb.ToString().TrimEnd())];
            }
            case "search":
            {
                if (output.Matches is null || output.Matches.Count == 0) return [new TextBlock("No matching sessions found.")];
                var sb = new StringBuilder();
                foreach (var m in output.Matches) sb.Append(m.SessionId).Append(" | ").Append(m.Kind).Append(" | ").AppendLine(m.Snippet);
                if (output.Capped == true) sb.AppendLine($"(capped at {MaxHits} hits)");
                return [new TextBlock(sb.ToString().TrimEnd())];
            }
            case "events":
            {
                if (output.Events is null || output.Events.Count == 0)
                    return [new TextBlock($"No events in the requested range for session '{output.SessionId}'.")];
                var sb = new StringBuilder();
                foreach (var e in output.Events) sb.Append(e.Seq).Append(' ').AppendLine(e.Type);
                if (output.Capped == true) sb.AppendLine($"(capped at {MaxEvents} of {output.Total} events in range)");
                return [new TextBlock(sb.ToString().TrimEnd())];
            }
            case "trace":
            {
                var sb = new StringBuilder();
                foreach (var entry in output.Lineage ?? [])
                {
                    sb.Append(entry.Relation).Append(' ').Append(entry.SessionId);
                    if (entry.Title is { Length: > 0 }) sb.Append(" — ").Append(entry.Title);
                    sb.AppendLine();
                }
                return [new TextBlock(sb.ToString().TrimEnd())];
            }
            case "event_trace":
            {
                if (output.Related is null || output.Related.Count == 0)
                    return [new TextBlock($"Event {output.Seq} has no recorded relationships.")];
                var sb = new StringBuilder();
                foreach (var link in output.Related) sb.Append(link.Relation).Append(' ').Append(link.Seq).Append(' ').AppendLine(link.Type);
                return [new TextBlock(sb.ToString().TrimEnd())];
            }
            default:
                return [new TextBlock("(no output)")];
        }
    }

    protected override ToolCallView? PresentCallTyped(SessionHistoryArgs args) => new()
    {
        Card = "generic",
        Kind = args.Action == "search" ? "search" : "read",
        Title = args.Query ?? args.SessionId ?? args.Action,
        Description = $"session {args.Action}",
    };
}

/// <summary>Mounts the consolidated session_history tool over the session store.</summary>
public sealed class SessionQueryPlugin : HarnessPlugin
{
    public override string Name => "session-query";
    public override string[] Inject { get; } = ["tools", "sessions"];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var store = ctx.Get<SessionStore>(SessionStore.ServiceKey);
        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new SessionHistoryTool(store)).Dispose);
        return Task.CompletedTask;
    }
}
