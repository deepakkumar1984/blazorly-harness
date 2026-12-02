using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Web.Services;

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
    private Session? _session;
    private int _start = -1;
    private readonly List<Row> _rows = [];

    /// <summary><paramref name="Time"/> is Unix epoch ms; <paramref name="DeltaMs"/> is the gap since the
    /// previous event in the log (null for the very first event).</summary>
    public sealed record Row(int Seq, string Type, long Time, string Preview, long? DeltaMs = null, string? Summary = null)
    {
        public string LocalTime => DateTimeOffset.FromUnixTimeMilliseconds(Time).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff");
        public string Elapsed => DeltaMs is { } ms ? $"+{ms / 1000.0:F2}s" : "";
    }

    public IReadOnlyList<Row> Read(Session session, int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        var start = checked(pageIndex * PageSize);
        if (!ReferenceEquals(_session, session) || _start != start)
        {
            _session = session;
            _start = start;
            _rows.Clear();
        }

        var count = Math.Min(PageSize - _rows.Count, Math.Max(0, session.Seq - start - _rows.Count));
        if (count > 0)
        {
            var first = start + _rows.Count;
            long? previousTime = _rows.Count > 0
                ? _rows[^1].Time
                : first > 0 ? session.ReadEvents(first - 1, 1).FirstOrDefault()?.Time : null;
            foreach (var e in session.ReadEvents(first, count))
            {
                var raw = e.Data.GetRawText();
                var preview = raw.Length > 160 ? raw[..160] + "…" : raw;
                _rows.Add(new Row(e.Seq, e.Type, e.Time, preview, previousTime is { } prev ? Math.Max(0, e.Time - prev) : null, Describe(e.Type, e.Data)));
                previousTime = e.Time;
            }
        }
        return _rows;
    }

    /// <summary>Plain-English one-liner for event types whose raw JSON is hard to read; null keeps the raw preview.</summary>
    public static string? Describe(string type, JsonElement data)
    {
        try
        {
            return type switch
            {
                "agent/inbox/spliced" => DescribeInboxSplice(data),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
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
                        var reasoning = string.Join(" ", payload.Message.Content.OfType<ReasoningBlock>().Select(b => b.Text)).Trim();
                        if (reasoning.Length > 0)
                            target.Rows.Add(new TrajectoryRow("thought", "sparkle", "thought", OneLine(reasoning)));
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
            preamble,
            turns.Select(t => new TrajectoryTurnRow(
                t.Turn,
                t.Status,
                t.DurationMs,
                t.Steps.Select(s => new TrajectoryStepRow(t.Turn, s.Step, s.Rows)).ToList())).ToList());
    }

    private static TrajectoryRow? ChipOf(SessionEvent e) => e.Type switch
    {
        SessionEventTypes.CompactionStart => new TrajectoryRow("chip", "layers", "compaction started", null),
        SessionEventTypes.CompactionSummary => new TrajectoryRow("chip", "layers", "compaction summary", null),
        SessionEventTypes.CompactionEnd => new TrajectoryRow("chip", "layers", "compaction done", null),
        SessionEventTypes.CompactionPrune => new TrajectoryRow("chip", "layers", "tool outputs pruned", NumberDetail(e, "prunedChars", "chars")),
        SessionEventTypes.LlmRetry => new TrajectoryRow("chip", "refresh", "retry scheduled", RetryDetail(e)),
        SessionEventTypes.LlmRetryStarted => new TrajectoryRow("chip", "refresh", "retrying request", null),
        SessionEventTypes.SessionTitle => new TrajectoryRow("chip", "pencil", "titled", SafeTitle(e)),
        SessionEventTypes.SandboxMode => new TrajectoryRow("chip", "shield", "sandbox", SafeDetail(e, "mode")),
        SessionEventTypes.TodoWrite => new TrajectoryRow("chip", "tasks", "todos updated", $"{SessionEventRead.TodosOf(e).Count} entries"),
        SessionEventTypes.TodoClear => new TrajectoryRow("chip", "tasks", "todos cleared", null),
        SessionEventTypes.GoalChange => new TrajectoryRow("chip", "flag", "goal changed", null),
        SessionEventTypes.PlanMode => new TrajectoryRow("chip", "plan", "plan mode", SafeDetail(e, "enabled")),
        SessionEventTypes.ScheduleChange => new TrajectoryRow("chip", "clock", "schedule changed", null),
        _ => null,
    };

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
            ? $"reasoning effort {fromEffort.GetString()} → provider default, "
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
    }
}
