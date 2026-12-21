using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Services;

public sealed record TrajectoryRow(
    string Kind,
    string Glyph,
    string Label,
    string? Detail,
    string? Status = null,
    double? DurationMs = null,
    string? ArgsJson = null,
    string? ResultText = null,
    string? Meta = null);

public sealed record TrajectoryStepRow(int Turn, int Step, IReadOnlyList<TrajectoryRow> Rows);

public sealed record TrajectoryTurnRow(int Turn, string Status, double DurationMs, IReadOnlyList<TrajectoryStepRow> Steps);

public sealed record TrajectoryModel(IReadOnlyList<TrajectoryRow> Preamble, IReadOnlyList<TrajectoryTurnRow> Turns);

public sealed class RawTrajectoryPage
{
    public const int PageSize = 50;
    private const int ScanBatchSize = 512;

    private Session? _session;
    private int _cachedTotal = -1;
    private int _cachedStart = -1;
    private int _cachedCount = -1;
    private int _cachedPageIndex = -1;
    private bool _cachedHideChunks;
    private readonly List<Row> _rows = [];
    private readonly List<int> _nonChunkSeqs = [];
    private int _nonChunkScanned;

    /// <summary><paramref name="Time"/> is Unix epoch ms; <paramref name="DeltaMs"/> is the gap since the
    /// chronologically previous event in the log (null for the very first event).</summary>
    public sealed record Row(
        int Seq,
        string Type,
        long Time,
        string Preview,
        long? DeltaMs = null,
        string? Summary = null,
        string? DisplayType = null)
    {
        public string Label => DisplayType ?? EventLabel(Type);
        public string LocalTime => DateTimeOffset.FromUnixTimeMilliseconds(Time).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        public string Elapsed => DeltaMs is { } ms ? $"+{ms / 1000.0:F2}s" : "";
    }

    /// <summary>Total events available under the current filter (used for pagination bounds).</summary>
    public int TotalCount(Session session, bool hideStreamChunks = false)
    {
        if (!hideStreamChunks) return session.Seq;
        EnsureSession(session);
        ScanNonChunks(session);
        return _nonChunkSeqs.Count;
    }

    /// <summary>
    /// Reads one page in descending (newest-first) order: page 0 is always the latest events so
    /// 10K-event sessions open directly on current activity.
    /// </summary>
    public IReadOnlyList<Row> Read(Session session, int pageIndex, bool hideStreamChunks = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        EnsureSession(session);
        return hideStreamChunks
            ? ReadFilteredDescending(session, pageIndex)
            : ReadAllDescending(session, pageIndex);
    }

    private void EnsureSession(Session session)
    {
        if (ReferenceEquals(_session, session)) return;
        _session = session;
        _cachedTotal = -1;
        _cachedStart = -1;
        _cachedCount = -1;
        _cachedPageIndex = -1;
        _rows.Clear();
        _nonChunkSeqs.Clear();
        _nonChunkScanned = 0;
    }

    private IReadOnlyList<Row> ReadAllDescending(Session session, int pageIndex)
    {
        var total = session.Seq;
        var endExclusive = total - checked(pageIndex * PageSize);
        if (endExclusive <= 0)
        {
            _rows.Clear();
            _cachedHideChunks = false;
            _cachedStart = -1;
            _cachedCount = 0;
            _cachedPageIndex = pageIndex;
            _cachedTotal = total;
            return _rows;
        }

        var start = Math.Max(0, endExclusive - PageSize);
        var count = endExclusive - start;
        if (!_cachedHideChunks && _cachedStart == start && _cachedCount == count)
            return _rows;

        var prior = new Dictionary<int, Row>(_rows.Count);
        foreach (var row in _rows) prior[row.Seq] = row;

        long? previousTime = start > 0 ? session.ReadEvents(start - 1, 1).FirstOrDefault()?.Time : null;
        var built = new List<Row>(count);
        foreach (var e in session.ReadEvents(start, count))
        {
            if (prior.TryGetValue(e.Seq, out var existing))
            {
                built.Add(existing);
            }
            else
            {
                built.Add(BuildRow(e, previousTime is { } prev ? Math.Max(0, e.Time - prev) : null));
            }
            previousTime = e.Time;
        }
        built.Reverse();

        _rows.Clear();
        _rows.AddRange(built);
        _cachedHideChunks = false;
        _cachedStart = start;
        _cachedCount = count;
        _cachedPageIndex = pageIndex;
        _cachedTotal = total;
        return _rows;
    }

    private IReadOnlyList<Row> ReadFilteredDescending(Session session, int pageIndex)
    {
        ScanNonChunks(session);
        var total = session.Seq;
        var matchTotal = _nonChunkSeqs.Count;
        var endExclusive = matchTotal - checked(pageIndex * PageSize);
        if (endExclusive <= 0)
        {
            _rows.Clear();
            _cachedHideChunks = true;
            _cachedStart = -1;
            _cachedCount = 0;
            _cachedPageIndex = pageIndex;
            _cachedTotal = total;
            return _rows;
        }

        var startIdx = Math.Max(0, endExclusive - PageSize);
        var count = endExclusive - startIdx;
        if (_cachedHideChunks && _cachedStart == startIdx && _cachedCount == count && _cachedTotal == total)
            return _rows;

        var prior = new Dictionary<int, Row>(_rows.Count);
        foreach (var row in _rows) prior[row.Seq] = row;

        long? previousTime = startIdx > 0
            ? session.ReadEvents(_nonChunkSeqs[startIdx - 1], 1).FirstOrDefault()?.Time
            : null;
        var built = new List<Row>(count);
        for (var i = startIdx; i < endExclusive; i++)
        {
            var seq = _nonChunkSeqs[i];
            var e = session.ReadEvents(seq, 1)[0];
            var delta = previousTime is { } prev ? Math.Max(0, e.Time - prev) : (long?)null;
            if (prior.TryGetValue(e.Seq, out var existing) && existing.DeltaMs == delta)
            {
                built.Add(existing);
            }
            else
            {
                built.Add(BuildRow(e, delta));
            }
            previousTime = e.Time;
        }
        built.Reverse();

        _rows.Clear();
        _rows.AddRange(built);
        _cachedHideChunks = true;
        _cachedStart = startIdx;
        _cachedCount = count;
        _cachedPageIndex = pageIndex;
        _cachedTotal = total;
        return _rows;
    }

    private void ScanNonChunks(Session session)
    {
        var total = session.Seq;
        while (_nonChunkScanned < total)
        {
            var batch = session.ReadEvents(_nonChunkScanned, Math.Min(ScanBatchSize, total - _nonChunkScanned));
            foreach (var e in batch)
            {
                if (e.Type != SessionEventTypes.AssistantChunk)
                    _nonChunkSeqs.Add(e.Seq);
            }
            _nonChunkScanned += batch.Count;
        }
    }

    private static Row BuildRow(SessionEvent e, long? deltaMs)
    {
        var raw = e.Data.GetRawText();
        var preview = raw.Length > 160 ? raw[..160] + "…" : raw;
        return new Row(
            e.Seq,
            e.Type,
            e.Time,
            preview,
            deltaMs,
            Describe(e.Type, e.Data),
            ContextualLabel(e.Type, e.Data));
    }

    /// <summary>Human-friendly label for an internal event type; unknown types pass through verbatim.</summary>
    public static string EventLabel(string type) => type switch
    {
        SessionEventTypes.TurnStart => "Turn started",
        SessionEventTypes.TurnEnd => "Turn ended",
        SessionEventTypes.StepStart => "Step started",
        SessionEventTypes.StepEnd => "Step ended",
        SessionEventTypes.UserMessage => "User message",
        SessionEventTypes.AssistantChunk => "Model stream",
        SessionEventTypes.AssistantMessage => "Assistant reply",
        SessionEventTypes.ToolCall => "Tool call",
        SessionEventTypes.ToolResult => "Tool result",
        SessionEventTypes.TodoWrite => "Tasks updated",
        SessionEventTypes.TodoClear => "Tasks cleared",
        SessionEventTypes.RequestHeader => "Model settings",
        SessionEventTypes.RequestContext => "Model selected",
        SessionEventTypes.AgentInboxSpliced => "Message queue",
        SessionEventTypes.SessionTitle => "Chat titled",
        SessionEventTypes.SessionRoute => "Model & effort",
        SessionEventTypes.SandboxMode => "Permission mode",
        SessionEventTypes.CommandRun => "Command started",
        SessionEventTypes.CommandDone => "Command finished",
        SessionEventTypes.CompactionStart => "Compacting context",
        SessionEventTypes.CompactionSummary => "Context summarized",
        SessionEventTypes.CompactionEnd => "Context compacted",
        SessionEventTypes.CompactionPrune => "Tool output trimmed",
        SessionEventTypes.CompactionImagePrune => "Old images omitted",
        SessionEventTypes.GoalChange => "Goal updated",
        SessionEventTypes.PlanMode => "Plan mode",
        SessionEventTypes.HookInvoked => "Hook started",
        SessionEventTypes.HookResult => "Hook finished",
        SessionEventTypes.LlmRetry => "Retry scheduled",
        SessionEventTypes.LlmRetryStarted => "Retrying request",
        SessionEventTypes.ScheduleChange => "Schedule updated",
        SessionEventTypes.TeamMember => "Teammate status",
        SessionEventTypes.TeamTask => "Team task",
        SessionEventTypes.TeamMessageQueued => "Team message queued",
        SessionEventTypes.TeamMessageDelivered => "Team message delivered",
        SessionEventTypes.SubagentDescriptor => "Subagent setup",
        SessionEventTypes.SubagentStatus => "Subagent status",
        _ => type,
    };

    private static string? ContextualLabel(string type, JsonElement data)
    {
        if (type != SessionEventTypes.UserMessage) return null;
        if (!data.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object) return null;
        var kind = StringProp(source, "kind");
        if (kind == "tool") return "Trimmed tool result";
        if (kind != "plugin") return null;
        return StringProp(source, "plugin") switch
        {
            "system-prompt" => "Runtime context",
            "compaction" => "Context summary",
            "todo" => "Task reminder",
            _ => "System message",
        };
    }

    /// <summary>Plain-English one-liner for event payloads whose raw JSON is hard to read; null keeps the raw preview.</summary>
    public static string? Describe(string type, JsonElement data)
    {
        try
        {
            return type switch
            {
                SessionEventTypes.AgentInboxSpliced => DescribeInboxSplice(data),
                SessionEventTypes.TurnStart => IntProp(data, "turn") is { } turn ? $"Turn {turn}" : null,
                SessionEventTypes.TurnEnd => DescribeTurnEnd(data),
                SessionEventTypes.StepStart or SessionEventTypes.StepEnd =>
                    IntProp(data, "turn") is { } t && IntProp(data, "step") is { } s ? $"Turn {t}, step {s}" : null,
                SessionEventTypes.UserMessage => DescribeUserMessage(data),
                SessionEventTypes.AssistantChunk => DescribeAssistantChunk(data),
                SessionEventTypes.AssistantMessage => DescribeAssistantMessage(data),
                SessionEventTypes.ToolCall => DescribeToolCall(data),
                SessionEventTypes.ToolResult => DescribeToolResult(data),
                SessionEventTypes.RequestHeader => DescribeRequestHeader(data),
                SessionEventTypes.RequestContext => DescribeModelRoute(StringProp(data, "provider"), StringProp(data, "model")),
                SessionEventTypes.TodoWrite => DescribeTodoWrite(data),
                SessionEventTypes.TodoClear => DescribeTodoClear(data),
                SessionEventTypes.SessionTitle => StringProp(data, "title") is { Length: > 0 } title ? $"“{Truncate(title, 120)}”" : null,
                SessionEventTypes.SessionRoute => DescribeSessionRoute(data),
                SessionEventTypes.SandboxMode => StringProp(data, "mode") is { Length: > 0 } mode ? mode : null,
                SessionEventTypes.PlanMode => data.TryGetProperty("active", out var active) && active.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? (active.GetBoolean() ? "Plan mode enabled" : "Plan mode exited")
                    : null,
                SessionEventTypes.SubagentStatus => DescribeSubagentStatus(data),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private static string? DescribeTurnEnd(JsonElement data)
    {
        if (IntProp(data, "turn") is not { } turn) return null;
        if (!data.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.Object)
            return $"Turn {turn}";
        var kind = StringProp(reason, "kind") ?? "ended";
        if (kind == "error" && StringProp(reason, "message") is { Length: > 0 } msg)
            return $"Turn {turn} — error: {Truncate(msg, 110)}";
        if (kind == "aborted" && StringProp(reason, "cause") is { Length: > 0 } cause)
            return $"Turn {turn} — stopped ({cause})";
        return $"Turn {turn} — {kind}";
    }

    private static string? DescribeUserMessage(JsonElement data)
    {
        if (data.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object)
        {
            var kind = StringProp(source, "kind");
            if (kind == "plugin")
            {
                return StringProp(source, "plugin") switch
                {
                    "system-prompt" => "Updated runtime context snapshot",
                    "compaction" => "Injected compacted conversation summary",
                    "todo" => "Reminded agent to keep open tasks up to date",
                    var name when name is { Length: > 0 } => $"System message from {name}",
                    _ => "System message",
                };
            }
            if (kind == "tool") return "Pruned oversized tool output to save context";
        }
        var text = ExtractContentText(data);
        return text.Length > 0 ? $"“{Truncate(text, 120)}”" : null;
    }

    private static string? DescribeAssistantChunk(JsonElement data)
    {
        if (!data.TryGetProperty("chunk", out var chunk) || chunk.ValueKind != JsonValueKind.Object) return null;
        var kind = StringProp(chunk, "type");
        return kind switch
        {
            "reasoning-delta" => StringProp(chunk, "text") is { Length: > 0 } r ? $"Thinking: {Truncate(r, 110)}" : "Thinking",
            "text-delta" => StringProp(chunk, "text") is { Length: > 0 } t ? $"Text: {Truncate(t, 110)}" : "Text",
            "tool-call-delta" => StringProp(chunk, "argumentsDelta") is { Length: > 0 } a ? $"Tool args: {Truncate(a, 100)}" : "Tool args",
            "block-start" => StringProp(chunk, "blockType") is { Length: > 0 } bt ? $"Started {bt}" : "Started block",
            "block-end" => "Finished block",
            "finish" => StringProp(chunk, "reason") is { Length: > 0 } reason ? $"Finished ({reason})" : "Finished",
            _ => null,
        };
    }

    private static string? DescribeAssistantMessage(JsonElement data)
    {
        if (!data.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) return null;
        var text = ExtractContentText(msg);
        if (text.Length > 0) return $"“{Truncate(text, 120)}”";
        if (msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            var calls = content.EnumerateArray().Count(b => StringProp(b, "type") == "tool-call");
            if (calls > 0) return calls == 1 ? "Requested 1 tool call" : $"Requested {calls} tool calls";
            var reasoning = content.EnumerateArray().Count(b => StringProp(b, "type") == "reasoning");
            if (reasoning > 0) return "Reasoning only";
        }
        return null;
    }

    private static string? DescribeToolCall(JsonElement data)
    {
        var name = StringProp(data, "name");
        if (string.IsNullOrWhiteSpace(name)) return null;
        var args = StringProp(data, "arguments");
        return args is { Length: > 0 } && args != "{}"
            ? $"{name}: {Truncate(args, 110)}"
            : name;
    }

    private static string? DescribeToolResult(JsonElement data)
    {
        var failed = data.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object;
        if (!data.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            return failed ? "Tool error" : null;
        if (msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("content", out var inner) && inner.ValueKind == JsonValueKind.Array)
                {
                    var text = string.Concat(inner.EnumerateArray()
                        .Where(b => b.TryGetProperty("text", out _))
                        .Select(b => b.GetProperty("text").GetString())).ReplaceLineEndings(" ").Trim();
                    if (text.Length > 0)
                        return failed ? $"Error: {Truncate(text, 110)}" : Truncate(text, 120);
                }
            }
        }
        return failed ? "Tool error" : "(no output)";
    }

    private static string? DescribeRequestHeader(JsonElement data)
    {
        if (!data.TryGetProperty("header", out var header) || header.ValueKind != JsonValueKind.Object) return null;
        var route = DescribeModelRoute(StringProp(header, "provider"), StringProp(header, "model"));
        if (route is null) return null;
        var effort = StringProp(header, "reasoningEffort");
        var withEffort = effort is { Length: > 0 } ? $"{route} · {effort}" : route;
        var reason = StringProp(data, "reason");
        return reason is { Length: > 0 } ? $"{withEffort} ({reason})" : withEffort;
    }

    private static string? DescribeSessionRoute(JsonElement data)
    {
        if (!data.TryGetProperty("route", out var routeObj) || routeObj.ValueKind != JsonValueKind.Object) return null;
        var route = DescribeModelRoute(StringProp(routeObj, "provider"), StringProp(routeObj, "model"));
        if (route is null) return null;
        var effort = StringProp(routeObj, "reasoningEffort");
        return effort is { Length: > 0 } ? $"{route} · {effort}" : $"{route} · default";
    }

    private static string? DescribeModelRoute(string? provider, string? model)
        => provider is { Length: > 0 } && model is { Length: > 0 }
            ? $"{provider} / {model}"
            : model ?? provider;

    private static string? DescribeTodoWrite(JsonElement data)
    {
        if (!data.TryGetProperty("todos", out var todos) || todos.ValueKind != JsonValueKind.Array) return null;
        var total = 0;
        var inProgress = 0;
        var completed = 0;
        foreach (var item in todos.EnumerateArray())
        {
            total++;
            var status = StringProp(item, "status");
            if (status == TodoItem.InProgress) inProgress++;
            else if (status == TodoItem.Completed) completed++;
        }
        if (total == 0) return "Cleared task list";
        return $"{total} {(total == 1 ? "task" : "tasks")} ({completed} completed, {inProgress} in progress)";
    }

    private static string DescribeTodoClear(JsonElement data)
    {
        if (string.Equals(StringProp(data, "mode"), SessionPayloads.TodoClearModeCompleted, StringComparison.OrdinalIgnoreCase))
        {
            var count = data.TryGetProperty("clearedContents", out var cc) && cc.ValueKind == JsonValueKind.Array
                ? cc.GetArrayLength()
                : 0;
            return count > 0
                ? $"Cleared {count} completed {(count == 1 ? "task" : "tasks")}"
                : "Cleared completed tasks";
        }
        return "Cleared task list";
    }

    private static string? DescribeSubagentStatus(JsonElement data)
    {
        var label = StringProp(data, "description") ?? StringProp(data, "childSessionId");
        var status = StringProp(data, "status");
        if (label is null && status is null) return null;
        var summary = StringProp(data, "summary");
        var head = label is not null && status is not null ? $"{label}: {status}" : label ?? status!;
        return summary is { Length: > 0 } ? $"{head} — {Truncate(summary, 90)}" : head;
    }

    private static string ExtractContentText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            return "";
        return string.Concat(content.EnumerateArray()
            .Where(b => StringProp(b, "type") == "text" && b.TryGetProperty("text", out _))
            .Select(b => b.GetProperty("text").GetString())).ReplaceLineEndings(" ").Trim();
    }

    private static string? StringProp(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static int? IntProp(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
            ? n
            : null;

    private static string Truncate(string text, int max)
    {
        var collapsed = text.ReplaceLineEndings(" ").Trim();
        return collapsed.Length > max ? collapsed[..max] + "…" : collapsed;
    }

    private static string DescribeInboxSplice(JsonElement data)
    {
        var target = data.GetProperty("target").GetString() == "next-turn" ? "next turn" : "next step";
        var removed = data.TryGetProperty("removedCount", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;
        var inserted = data.TryGetProperty("inserted", out var ins) && ins.ValueKind == JsonValueKind.Array
            ? ins.EnumerateArray().ToList() : [];
        var outcome = data.TryGetProperty("outcome", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
        var noun = removed == 1 ? "message" : "messages";

        if (inserted.Count > 0 && removed == 0)
            return $"Queued for {target}: {Quote(inserted)}{SourceNote(inserted)}";
        if (inserted.Count > 0)
            return $"Edited a queued {target} message: {Quote(inserted)}";
        if (removed > 0 && outcome == "canceled")
            return $"Removed {removed} queued {noun} ({target}) before they were used";
        if (removed > 0)
            return $"Agent picked up {removed} queued {noun} for the {target}";
        return $"Queue for {target} unchanged";
    }

    private static string Quote(List<JsonElement> messages)
    {
        var text = string.Join(" ", messages.Select(m => m.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array
            ? string.Concat(c.EnumerateArray().Where(b => b.TryGetProperty("text", out _)).Select(b => b.GetProperty("text").GetString()))
            : ""));
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > 120 ? $"“{text[..120]}…”" : $"“{text}”";
    }

    private static string SourceNote(List<JsonElement> messages)
    {
        var kind = messages[0].TryGetProperty("source", out var s) && s.TryGetProperty("kind", out var k) ? k.GetString() : null;
        return kind is null or "user" ? "" : $" (from {kind})";
    }
}

/// <summary>
/// Folds the durable event log into a trajectory timeline: pre-turn preamble, then
/// turns → steps → rows, with tool call/result pairs joined into one row. Pure fold —
/// no agent or service access — so it is safe to rebuild on every coalesced refresh.
/// </summary>
public static class TrajectoryBuilder
{
    private const int PreviewLimit = 140;

    public static TrajectoryModel Build(IReadOnlyList<SessionEvent> events)
    {
        var preamble = new List<TrajectoryRow>();
        var turns = new List<TurnBuild>();
        TurnBuild? turn = null;
        StepBuild? step = null;
        var pendingCalls = new Dictionary<string, (SessionEvent Call, StepBuild Step)>(StringComparer.Ordinal);

        foreach (var e in events)
        {
            switch (e.Type)
            {
                case SessionEventTypes.TurnStart:
                    turn = new TurnBuild(e.Data.GetProperty("turn").GetInt32(), e.Time);
                    turns.Add(turn);
                    step = null;
                    continue;
                case SessionEventTypes.StepStart:
                    if (turn is null) continue;
                    step = new StepBuild(e.Data.GetProperty("step").GetInt32());
                    turn.Steps.Add(step);
                    continue;
                case SessionEventTypes.StepEnd:
                    continue;
                case SessionEventTypes.AssistantChunk:
                    {
                        if (step is not null)
                        {
                            var chunk = SessionJson.FromElement<SessionPayloads.AssistantChunk>(e.Data).Chunk;
                            step.ObserveChunk(chunk, e.Time);
                        }
                        continue;
                    }
                case SessionEventTypes.TurnEnd:
                    if (turn is not null)
                    {
                        turn.Status = DescribeReason(SessionEventRead.TurnEndReasonOf(e));
                        turn.DurationMs = Math.Max(0, e.Time - turn.StartTime);
                    }
                    turn = null;
                    step = null;
                    continue;
                case SessionEventTypes.ToolCall:
                    {
                        var call = SessionEventRead.ToolCallOf(e);
                        if (step is not null && call.CallId is { Length: > 0 })
                            pendingCalls[call.CallId] = (e, step);
                        continue;
                    }
                case SessionEventTypes.ToolResult:
                    {
                        var target = step ?? turn?.OpenTail();
                        if (target is null) continue;
                        var payload = SessionEventRead.ToolResultOf(e);
                        var resultBlock = payload.Message.Content.OfType<ToolResultBlock>().FirstOrDefault();
                        var callId = resultBlock?.ToolCallId ?? "";
                        var failed = resultBlock?.IsError == true || payload.Error is not null;
                        var text = string.Join("\n", resultBlock?.Content.OfType<TextBlock>().Select(b => b.Text) ?? []);
                        var name = callId;
                        string? argsJson = null;
                        double? duration = null;
                        if (pendingCalls.Remove(callId, out var pending))
                        {
                            var call = SessionEventRead.ToolCallOf(pending.Call);
                            name = call.Name;
                            argsJson = call.Arguments;
                            duration = Math.Max(0, e.Time - pending.Call.Time);
                        }
                        target.Rows.Add(new TrajectoryRow(
                            "tool",
                            failed ? "close" : "check",
                            name,
                            OneLine(text),
                            failed ? "error" : "completed",
                            duration,
                            argsJson,
                            text.Length > 0 ? text : null));
                        continue;
                    }
                case SessionEventTypes.UserMessage:
                    {
                        var target = step ?? turn?.OpenTail();
                        if (target is null) continue;
                        var message = SessionEventRead.MessageOf(e);
                        target.Rows.Add(new TrajectoryRow("user", "user", "you", OneLine(message.FlattenText())));
                        continue;
                    }
                case SessionEventTypes.AssistantMessage:
                    {
                        var target = step ?? turn?.OpenTail();
                        if (target is null) continue;
                        var payload = SessionEventRead.AssistantMessageOf(e);
                        var reasoningBlocks = payload.Message.Content.OfType<ReasoningBlock>().ToList();
                        var reasoning = string.Join(" ", reasoningBlocks.Select(b => b.Text)).Trim();
                        var reasoningDurationMs = step?.ReasoningDurationMs(e.Time);
                        if (reasoning.Length > 0)
                            target.Rows.Add(new TrajectoryRow("thought", "sparkle", "thought", OneLine(reasoning),
                                DurationMs: reasoningDurationMs is > 0 ? reasoningDurationMs : null));
                        else if (reasoningBlocks.Any(b => !string.IsNullOrEmpty(b.EncryptedContent))
                                 || payload.Usage?.ReasoningTokens is > 0)
                        {
                            var tokens = payload.Usage?.ReasoningTokens;
                            target.Rows.Add(new TrajectoryRow("thought", "sparkle", "thought (hidden)",
                                tokens is > 0
                                    ? $"{tokens.Value:N0} reasoning tokens — provider returned no readable thinking text"
                                    : "provider returned no readable thinking text",
                                DurationMs: reasoningDurationMs is > 0 ? reasoningDurationMs : null));
                        }
                        var text = string.Join("\n", payload.Message.Content.OfType<TextBlock>().Select(b => b.Text)).Trim();
                        if (text.Length > 0 || payload.Interrupted == true)
                        {
                            var meta = payload.Usage is { } usage ? $"{usage.InputTokens} in · {usage.OutputTokens} out" : null;
                            target.Rows.Add(new TrajectoryRow(
                                "assistant",
                                "chat",
                                "assistant",
                                OneLine(text) is { Length: > 0 } line ? line : "(interrupted)",
                                payload.Interrupted == true ? "interrupted" : null,
                                Meta: meta));
                        }
                        continue;
                    }
                default:
                    {
                        if (e.Ignorable == true && !SessionEventTypes.KnownTypes.Contains(e.Type)) continue;
                        var chip = ChipOf(e);
                        if (chip is null) continue;
                        var target = step ?? turn?.OpenTail();
                        if (target is null) preamble.Add(chip);
                        else target.Rows.Add(chip);
                        continue;
                    }
            }
        }

        // Tool calls still unanswered (running or lost): surface them where they were made.
        foreach (var pending in pendingCalls.Values)
        {
            var call = SessionEventRead.ToolCallOf(pending.Call);
            pending.Step.Rows.Add(new TrajectoryRow(
                "tool", "progress", call.Name, OneLine(call.Arguments), "running", ArgsJson: call.Arguments));
        }

        return new TrajectoryModel(
            preamble.AsEnumerable().Reverse().ToList(),
            turns.AsEnumerable().Reverse().Select(t => new TrajectoryTurnRow(
                t.Turn,
                t.Status,
                t.DurationMs,
                t.Steps.AsEnumerable().Reverse().Select(s => new TrajectoryStepRow(t.Turn, s.Step, s.Rows)).ToList())).ToList());
    }

    private static TrajectoryRow? ChipOf(SessionEvent e) => e.Type switch
    {
        SessionEventTypes.CompactionStart => new TrajectoryRow("chip", "layers", "compaction started", null),
        SessionEventTypes.CompactionSummary => new TrajectoryRow("chip", "layers", "compaction summary", null),
        SessionEventTypes.CompactionEnd => new TrajectoryRow("chip", "layers", "compaction done", null),
        SessionEventTypes.CompactionPrune => new TrajectoryRow("chip", "layers", "tool outputs pruned", NumberDetail(e, "prunedChars", "chars")),
        SessionEventTypes.CompactionImagePrune => new TrajectoryRow("chip", "layers", "old images omitted", NumberDetail(e, "prunedImages", "images")),
        SessionEventTypes.LlmRetry => new TrajectoryRow("chip", "refresh", "retry scheduled", RetryDetail(e)),
        SessionEventTypes.LlmRetryStarted => new TrajectoryRow("chip", "refresh", "retrying request", null),
        SessionEventTypes.SessionTitle => new TrajectoryRow("chip", "pencil", "titled", SafeTitle(e)),
        SessionEventTypes.SandboxMode => new TrajectoryRow("chip", "shield", "sandbox", SafeDetail(e, "mode")),
        SessionEventTypes.TodoWrite => new TrajectoryRow("chip", "tasks", "todos updated", $"{SessionEventRead.TodosOf(e).Count} entries"),
        SessionEventTypes.TodoClear => TodoClearChip(e),
        SessionEventTypes.GoalChange => new TrajectoryRow("chip", "flag", "goal changed", null),
        SessionEventTypes.PlanMode => new TrajectoryRow("chip", "plan", "plan mode",
            SafeDetail(e, "active") is { } a ? (a == "true" ? "on" : "off") : SafeDetail(e, "enabled")),
        SessionEventTypes.ScheduleChange => new TrajectoryRow("chip", "clock", "schedule changed", null),
        _ => null,
    };

    private static TrajectoryRow TodoClearChip(SessionEvent e)
    {
        var clear = SessionEventRead.TodoClearOf(e);
        if (string.Equals(clear.Mode, SessionPayloads.TodoClearModeCompleted, StringComparison.OrdinalIgnoreCase))
        {
            var count = clear.ClearedContents?.Count ?? 0;
            return new TrajectoryRow("chip", "tasks", "completed tasks cleared", count > 0 ? $"{count} done" : null);
        }
        return new TrajectoryRow("chip", "tasks", "todos cleared", null);
    }

    private static string? NumberDetail(SessionEvent e, string property, string suffix)
        => e.Data.TryGetProperty(property, out var value) ? $"{value.GetInt64():N0} {suffix}" : null;

    /// <summary>
    /// Rate-limit backoffs now run to tens of seconds, so the chip reports the attempt and the wait
    /// in seconds and flags a delay the provider asked for rather than one we computed.
    /// </summary>
    private static string? RetryDetail(SessionEvent e)
    {
        if (!e.Data.TryGetProperty("delayMs", out var delay)) return null;
        var ms = delay.GetInt64();
        var wait = ms >= 1000 ? $"{ms / 1000.0:0.#}s" : $"{ms} ms";
        var attempt = e.Data.TryGetProperty("attempt", out var n)
            ? e.Data.TryGetProperty("maxRetries", out var max) && max.ValueKind == JsonValueKind.Number
                ? $"attempt {n.GetInt32()}/{max.GetInt32()}, "
                : $"attempt {n.GetInt32()}, "
            : "";
        var source = e.Data.TryGetProperty("retryAfterMs", out _) ? " (provider retry-after)" : "";
        var effort = e.Data.TryGetProperty("reasoningEffortFrom", out var fromEffort) && fromEffort.ValueKind == JsonValueKind.String
            ? e.Data.TryGetProperty("reasoningEffortTo", out var toEffort) && toEffort.ValueKind == JsonValueKind.String && toEffort.GetString() is { Length: > 0 } toStr
                ? $"reasoning effort {fromEffort.GetString()} → {toStr}{(e.Data.TryGetProperty("temporary", out var temp1) && temp1.ValueKind == JsonValueKind.True ? " (this step only)" : "")}, "
                : $"reasoning effort {fromEffort.GetString()} → provider default{(e.Data.TryGetProperty("temporary", out var temp2) && temp2.ValueKind == JsonValueKind.True ? " (this step only)" : "")}, "
            : "";
        var adapt = e.Data.TryGetProperty("maxTokensFrom", out var from) && e.Data.TryGetProperty("maxTokensTo", out var to)
            ? $"max_tokens {from.GetInt64():N0} → {to.GetInt64():N0}, "
            : "";
        return $"{effort}{adapt}{attempt}waiting {wait}{source}";
    }

    private static string? SafeDetail(SessionEvent e, string property)
        => e.Data.TryGetProperty(property, out var value) ? value.GetRawText().Trim('"') : null;

    private static string SafeTitle(SessionEvent e)
    {
        try { return SessionEventRead.TitleOf(e); }
        catch { return ""; }
    }

    private static string? OneLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries)).Trim();
        return line.Length > PreviewLimit ? line[..PreviewLimit] + "…" : line;
    }

    private static string DescribeReason(TurnEndReason reason) => reason switch
    {
        TurnEndReason.Completed => "completed",
        TurnEndReason.Aborted aborted => $"aborted ({aborted.Cause})",
        TurnEndReason.Blocked => "blocked",
        TurnEndReason.Error error => $"error: {error.Message}",
        TurnEndReason.MaxTokens => "max tokens",
        TurnEndReason.Interrupted => "cancelled",
        _ => "ended",
    };

    private sealed class TurnBuild(int turn, long startTime)
    {
        public int Turn { get; } = turn;
        public long StartTime { get; } = startTime;
        public string Status { get; set; } = "running";
        public double DurationMs { get; set; }
        public List<StepBuild> Steps { get; } = [];

        public StepBuild OpenTail()
        {
            if (Steps.Count == 0) Steps.Add(new StepBuild(1));
            return Steps[^1];
        }
    }

    private sealed class StepBuild(int step)
    {
        public int Step { get; } = step;
        public List<TrajectoryRow> Rows { get; } = [];
        private long? ReasoningStartedAt { get; set; }
        private long? ReasoningEndedAt { get; set; }

        public void ObserveChunk(StreamChunk chunk, long time)
        {
            switch (chunk)
            {
                case BlockStartChunk { BlockType: "reasoning" }:
                case ReasoningDeltaChunk:
                    ReasoningStartedAt ??= time;
                    break;
                case BlockEndChunk { Block: ReasoningBlock }:
                    if (ReasoningStartedAt is not null) ReasoningEndedAt ??= time;
                    break;
                case BlockStartChunk { BlockType: not "reasoning" }:
                case TextDeltaChunk:
                case ToolCallDeltaChunk:
                    if (ReasoningStartedAt is not null) ReasoningEndedAt ??= time;
                    break;
            }
        }

        public long? ReasoningDurationMs(long settledAt)
            => ReasoningStartedAt is { } start ? Math.Max(0, (ReasoningEndedAt ?? settledAt) - start) : null;
    }
}
