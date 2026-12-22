using System.Text.Json;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Sessions;

/// <summary>
/// The append-only session log. Appends validate relational and surface invariants, commit,
/// then notify synchronous observers. Model history derives from the ordered surface only.
/// </summary>
public sealed class Session
{
    private readonly object _gate = new();
    private readonly List<SessionEvent> _log = new();
    private readonly SurfaceManager _surface = new();
    private readonly List<Action<SessionEvent>> _observers = new();

    // Relational state tracked for validation.
    private int _nextTurn = 1;
    private int? _openTurn;
    private int? _openStep;
    private readonly HashSet<string> _pendingCalls = new(StringComparer.Ordinal);

    public Session(SessionHeader header, IEnumerable<SessionEvent>? seed = null)
    {
        Header = header;
        if (seed is not null)
        {
            foreach (var e in seed) Accept(e, publish: false, out _);
        }
    }

    public SessionHeader Header { get; }
    public string Id => Header.Id;

    public int Seq { get { lock (_gate) return _log.Count; } }

    public long LastTime { get { lock (_gate) return _log.Count > 0 ? _log[^1].Time : Header.CreatedAt; } }

    public IReadOnlyList<SessionEvent> Events
    {
        get { lock (_gate) return [.. _log]; }
    }

    /// <summary>
    /// Reads the live log under the session lock without copying it. Use for quick folds on
    /// hot paths (stats, title derivation); the list is only valid inside the callback.
    /// </summary>
    public T WithEvents<T>(Func<IReadOnlyList<SessionEvent>, T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (_gate) return read(_log);
    }

    public IReadOnlyList<SessionEvent> ReadEvents(int startIndex, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        lock (_gate)
        {
            if (startIndex >= _log.Count || count == 0) return [];
            return _log.GetRange(startIndex, Math.Min(count, _log.Count - startIndex));
        }
    }

    /// <summary>Newest event matching <paramref name="match"/>, or null when none does. Scans
    /// backward under the session lock without copying the log: <see cref="Events"/> allocates a
    /// full copy per access, which a 20K-event session cannot afford on a 120ms UI tick.</summary>
    public SessionEvent? LatestEvent(Func<SessionEvent, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                if (match(_log[i])) return _log[i];
            }
            return null;
        }
    }

    /// <summary>Observers must not block; async work belongs behind a queue.</summary>
    public IDisposable Subscribe(Action<SessionEvent> observer)
    {
        lock (_gate) _observers.Add(observer);
        return Kernel.Disposable.Of(() => { lock (_gate) _observers.Remove(observer); });
    }

    public sealed record AppendOptions(int[]? SourceEventSeqs = null, SurfaceOp? SurfaceOp = null, bool? Ignorable = null, long? Time = null);

    public SessionEvent Append(string type, object payload, AppendOptions? options = null)
    {
        Action<SessionEvent>[] observers;
        SessionEvent appended;
        lock (_gate)
        {
            appended = Accept(BuildEvent(type, payload, options), publish: true, observers: out observers);
        }
        foreach (var observer in observers) observer(appended);
        return appended;
    }

    private SessionEvent BuildEvent(string type, object payload, AppendOptions? options)
    {
        return new SessionEvent
        {
            Type = type,
            Seq = _log.Count,
            Time = options?.Time ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Data = SessionJson.ToElement(payload),
            Ignorable = options?.Ignorable,
            SourceEventSeqs = options?.SourceEventSeqs,
            SurfaceOp = options?.SurfaceOp,
        };
    }

    private SessionEvent Accept(SessionEvent e, bool publish, out Action<SessionEvent>[] observers)
    {
        ValidateNext(e);
        _log.Add(e);
        _surface.Apply(e);
        UpdateRelationalState(e);
        observers = publish ? [.. _observers] : [];
        return e;
    }

    private void UpdateRelationalState(SessionEvent e)
    {
        switch (e.Type)
        {
            case SessionEventTypes.TurnStart:
                _openTurn = SessionEventRead.TurnOf(e);
                _nextTurn = _openTurn.Value + 1;
                _openStep = null;
                break;
            case SessionEventTypes.TurnEnd:
                _openTurn = null;
                _openStep = null;
                break;
            case SessionEventTypes.StepStart:
                _openStep = SessionEventRead.StepOf(e);
                break;
            case SessionEventTypes.StepEnd:
                _openStep = null;
                _pendingCalls.Clear();
                break;
        }
    }

    private void ValidateNext(SessionEvent e)
    {
        if (SessionEventTypes.KnownTypes.Contains(e.Type) && e.Ignorable == true)
            throw new SessionValidationException("IGNORABLE_KNOWN", $"known event type '{e.Type}' cannot be ignorable");
        _surface.ValidateNext(e, i => _log[i]);

        switch (e.Type)
        {
            case SessionEventTypes.TurnStart:
                {
                    var turn = SessionEventRead.TurnOf(e);
                    if (_openTurn is not null) throw new SessionValidationException("TURN_OPEN", "a turn is already open");
                    if (turn != _nextTurn) throw new SessionValidationException("TURN_NUMBER", $"turn numbering must be {_nextTurn}");
                    break;
                }
            case SessionEventTypes.TurnEnd:
                {
                    var turn = SessionEventRead.TurnOf(e);
                    if (_openTurn != turn) throw new SessionValidationException("TURN_NOT_OPEN", "turn/end must close the open turn");
                    if (_openStep is not null) throw new SessionValidationException("STEP_OPEN", "cannot end a turn with an open step");
                    break;
                }
            case SessionEventTypes.StepStart:
                {
                    var turn = SessionEventRead.TurnOf(e);
                    var step = SessionEventRead.StepOf(e);
                    if (_openTurn != turn) throw new SessionValidationException("TURN_NOT_OPEN", "step/start must name the open turn");
                    if (_openStep is not null) throw new SessionValidationException("STEP_OPEN", "a step is already open");
                    if (step < 1) throw new SessionValidationException("STEP_NUMBER", "step numbering starts at 1");
                    break;
                }
            case SessionEventTypes.StepEnd:
                {
                    var turn = SessionEventRead.TurnOf(e);
                    var step = SessionEventRead.StepOf(e);
                    if (_openTurn != turn || _openStep != step) throw new SessionValidationException("STEP_NOT_OPEN", "step/end must close the open step");
                    // Pending calls are cleared, not required empty: failure paths may leave
                    // dangling calls that resume-time repair closes synthetically.
                    break;
                }
            case SessionEventTypes.AssistantChunk:
            case SessionEventTypes.AssistantMessage:
                RequireOpenStep(e);
                break;
            case SessionEventTypes.ToolCall:
                {
                    RequireOpenStep(e);
                    var call = SessionEventRead.ToolCallOf(e);
                    if (!_pendingCalls.Add(call.CallId)) throw new SessionValidationException("CALL_DUP", $"tool call '{call.CallId}' is already pending in this step");
                    break;
                }
            case SessionEventTypes.ToolResult:
                {
                    RequireOpenStep(e);
                    var result = SessionEventRead.ToolResultOf(e);
                    var callId = result.Message.Content.OfType<ToolResultBlock>().FirstOrDefault()?.ToolCallId
                        ?? throw new SessionValidationException("TOOL_RESULT_SHAPE", "tool/result must carry exactly one tool-result block");
                    if (!_pendingCalls.Remove(callId))
                        throw new SessionValidationException("CALL_NOT_PENDING", "tool/result must answer a pending call of the open step");
                    break;
                }
            case SessionEventTypes.TodoWrite:
            case SessionEventTypes.RequestHeader:
            case SessionEventTypes.RequestContext:
                if (_openTurn is null) throw new SessionValidationException("TURN_ENCLOSED", $"'{e.Type}' must be appended inside a turn");
                break;
            case SessionEventTypes.UserMessage:
            case SessionEventTypes.AgentInboxSpliced:
                break;
            default:
                // Unknown (plugin) event types are tolerated; readers skip ignorable ones.
                break;
        }

        void RequireOpenStep(SessionEvent evt)
        {
            var turn = SessionEventRead.TurnOf(evt);
            var step = SessionEventRead.StepOf(evt);
            if (_openTurn != turn || _openStep != step)
                throw new SessionValidationException("STEP_NOT_OPEN", $"'{evt.Type}' must name the open step");
        }
    }

    /// <summary>Model history projected from the surface; the only path into a model request.</summary>
    public IReadOnlyList<Message> DeriveMessages()
    {
        // Repair after the surface fold: a compaction boundary (or a tail repaired after a kill)
        // can leave a tool result whose assistant call was shadowed away. Providers answer that
        // with a hard 400 ("role 'tool' must respond to a preceding message with 'tool_calls'"),
        // so the derivation drops what cannot be sent instead of shipping a guaranteed rejection.
        lock (_gate) return DropSupersededSnapshots(MessagePairing.Repair(_surface.DeriveMessages(seq => _log[seq])));
    }

    /// <summary>
    /// Each runtime-context snapshot is a full replacement ("this snapshot supersedes earlier
    /// runtime-context snapshots"), but every one stayed on the surface and was re-sent on each
    /// later request. Only the newest carries information, so earlier ones leave the derived
    /// history. The durable log is untouched: transcripts keep every snapshot.
    /// </summary>
    internal static IReadOnlyList<Message> DropSupersededSnapshots(IReadOnlyList<Message> messages)
    {
        var last = -1;
        for (var i = 0; i < messages.Count; i++)
            if (IsContextSnapshot(messages[i])) last = i;
        if (last < 0) return messages;
        var kept = new List<Message>(messages.Count);
        for (var i = 0; i < messages.Count; i++)
            if (i == last || !IsContextSnapshot(messages[i])) kept.Add(messages[i]);
        return kept;
    }

    private static bool IsContextSnapshot(Message message)
        => message.Role == "user"
            && message.Source.Kind == "plugin"
            && message.Source.Plugin == "system-prompt"
            && message.Source.Form == "snapshot";


    /// <summary>Seqs of the current surface, in model-visible order (compaction plans ranges over these).</summary>
    public IReadOnlyList<int> SurfaceSeqs
    {
        get { lock (_gate) return _surface.Surface; }
    }

    /// <summary>Cheap change-detection digest of the surface: size + compaction generation.
    /// Lets UI-side consumers (token meter cache) notice surface changes without copying the seq list.</summary>
    public (int Count, int Generation) SurfaceDigest
    {
        get { lock (_gate) return (_surface.Count, _surface.ReplaceGeneration); }
    }

    /// <summary>Latest request header payload, or null.</summary>
    public SessionPayloads.RequestHeaderPayload? LatestRequestHeader()
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                if (_log[i].Type == SessionEventTypes.RequestHeader)
                    return SessionJson.FromElement<SessionPayloads.RequestHeaderPayload>(_log[i].Data);
            }
            return null;
        }
    }

    /// <summary>
    /// Latest durable model/effort route for this session: prefers explicit <c>session/route</c>
    /// updates (which may happen outside a turn) and falls back to the latest non-temporary
    /// <c>request/header</c> so existing sessions keep reattaching identically.
    /// </summary>
    public LlmCallConfig? LatestRoute()
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                var type = _log[i].Type;
                if (type == SessionEventTypes.SessionRoute)
                    return SessionEventRead.SessionRouteOf(_log[i]).Route;
                if (type == SessionEventTypes.RequestHeader)
                {
                    var header = SessionJson.FromElement<SessionPayloads.RequestHeaderPayload>(_log[i].Data);
                    if (!string.Equals(header.Reason, "retry-override", StringComparison.Ordinal))
                        return header.Header;
                }
            }
            return null;
        }
    }

    /// <summary>Latest todo list (whole-snapshot, latest wins). A full <c>todo/clear</c> resets the
    /// list until the next snapshot arrives; a completed-only <c>todo/clear</c> drops completed
    /// entries while preserving pending and in-progress tasks (and keeps those cleared completed
    /// items hidden if a later <c>todo/write</c> echoes them back still completed).</summary>
    public IReadOnlyList<TodoItem>? LatestTodos()
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                var e = _log[i];
                if (e.Type == SessionEventTypes.TodoWrite)
                    return ApplyCompletedClears(SessionEventRead.TodosOf(e), i - 1);
                if (e.Type == SessionEventTypes.TodoClear)
                {
                    var clear = SessionEventRead.TodoClearOf(e);
                    if (!IsCompletedOnlyClear(clear))
                        return [];
                    if (clear.Todos is not null)
                        return clear.Todos;
                    return LatestTodosStrippingCompleted(i - 1);
                }
            }
            return null;
        }
    }

    private IReadOnlyList<TodoItem> ApplyCompletedClears(IReadOnlyList<TodoItem> latestTodos, int scanFrom)
    {
        if (latestTodos.Count == 0) return latestTodos;

        HashSet<string>? candidates = null;
        foreach (var item in latestTodos)
        {
            if (item.Status == TodoItem.Completed)
                (candidates ??= new HashSet<string>(StringComparer.Ordinal)).Add(item.Content);
        }
        if (candidates is null) return latestTodos;

        HashSet<string>? suppressed = null;
        for (var i = scanFrom; i >= 0 && candidates.Count > 0; i--)
        {
            var prev = _log[i];
            if (prev.Type == SessionEventTypes.TodoWrite)
            {
                var prevTodos = SessionEventRead.TodosOf(prev);
                if (prevTodos.Count == 0) break;
                foreach (var item in prevTodos)
                {
                    // If the task was open (pending or in_progress) after an earlier clear, it is
                    // newer work rather than an echo of an already-cleared completed task.
                    if (item.Status != TodoItem.Completed)
                        candidates.Remove(item.Content);
                }
            }
            else if (prev.Type == SessionEventTypes.TodoClear)
            {
                var clear = SessionEventRead.TodoClearOf(prev);
                if (!IsCompletedOnlyClear(clear)) break;
                if (clear.ClearedContents is { Count: > 0 })
                {
                    foreach (var content in clear.ClearedContents)
                    {
                        if (candidates.Remove(content))
                            (suppressed ??= new HashSet<string>(StringComparer.Ordinal)).Add(content);
                    }
                }
            }
        }

        if (suppressed is null) return latestTodos;
        return latestTodos
            .Where(t => !(t.Status == TodoItem.Completed && suppressed.Contains(t.Content)))
            .ToList();
    }

    private IReadOnlyList<TodoItem> LatestTodosStrippingCompleted(int scanFrom)
    {
        for (var i = scanFrom; i >= 0; i--)
        {
            var prev = _log[i];
            if (prev.Type == SessionEventTypes.TodoWrite)
                return SessionEventRead.TodosOf(prev).Where(t => t.Status != TodoItem.Completed).ToList();
            if (prev.Type == SessionEventTypes.TodoClear)
            {
                var clear = SessionEventRead.TodoClearOf(prev);
                if (!IsCompletedOnlyClear(clear)) return [];
                if (clear.Todos is not null)
                    return clear.Todos.Where(t => t.Status != TodoItem.Completed).ToList();
            }
        }
        return [];
    }

    private static bool IsCompletedOnlyClear(SessionPayloads.TodoClearPayload clear)
        => string.Equals(clear.Mode, SessionPayloads.TodoClearModeCompleted, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Steps and compaction activity since the newest todo update or todo reminder, scanned
    /// backward under the session lock without copying the log. Drives stale-task reminders.
    /// </summary>
    public (int StepsSinceUpdate, bool CompactedSinceUpdate) TodoProgressSinceLastUpdate()
    {
        lock (_gate)
        {
            var steps = 0;
            var compacted = false;
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                var e = _log[i];
                if (e.Type == SessionEventTypes.TodoWrite)
                    break;
                if (e.Type == SessionEventTypes.TodoClear && !IsCompletedOnlyClear(SessionEventRead.TodoClearOf(e)))
                    break;
                if (e.Type == SessionEventTypes.UserMessage && IsTodoReminderEvent(e))
                    break;
                if (e.Type == SessionEventTypes.StepStart)
                    steps++;
                else if (e.Type == SessionEventTypes.CompactionEnd)
                    compacted = true;
            }
            return (steps, compacted);
        }
    }

    private static bool IsTodoReminderEvent(SessionEvent e)
        => e.Data.TryGetProperty("source", out var source)
            && source.ValueKind == System.Text.Json.JsonValueKind.Object
            && source.TryGetProperty("kind", out var kind)
            && kind.ValueKind == System.Text.Json.JsonValueKind.String
            && kind.GetString() == "plugin"
            && source.TryGetProperty("plugin", out var plugin)
            && plugin.ValueKind == System.Text.Json.JsonValueKind.String
            && plugin.GetString() == "todo"
            && source.TryGetProperty("form", out var form)
            && form.ValueKind == System.Text.Json.JsonValueKind.String
            && form.GetString() == "reminder";

    /// <summary>Latest delegation-status payload for one child, or null when never recorded.
    /// Scans under the session lock (no log copy): status writers dedup against this.</summary>
    public SessionPayloads.SubagentStatusPayload? LatestSubagentStatus(string childSessionId)
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                if (_log[i].Type != SessionEventTypes.SubagentStatus) continue;
                SessionPayloads.SubagentStatusPayload payload;
                try
                {
                    payload = SessionEventRead.SubagentStatusOf(_log[i]);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue;
                }
                if (string.Equals(payload.ChildSessionId, childSessionId, StringComparison.Ordinal))
                    return payload;
            }
            return null;
        }
    }

    /// <summary>Seq of the newest turn/end (any outcome), or null before the first settled turn.
    /// Fork boundaries use this: the child seed runs through a closed turn, never a live one.</summary>
    public int? LatestTurnEndSeq()
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                if (_log[i].Type == SessionEventTypes.TurnEnd) return _log[i].Seq;
            }
            return null;
        }
    }

    /// <summary>
    /// Compact state of the newest turn for a delegation row (current activity or last activity,
    /// outcome, and latest assistant text). Scans backward under the session lock without copying
    /// the log, so a parent page can refresh its agents rail while a child is streaming.
    /// </summary>
    public SessionDelegationProbe ProbeDelegation()
    {
        lock (_gate)
        {
            var count = _log.Count;
            var latestBoundary = -1;
            var openTurn = false;
            SessionEvent? latestTurnEnd = null;
            for (var i = count - 1; i >= 0; i--)
            {
                if (_log[i].Type == SessionEventTypes.TurnStart)
                {
                    latestBoundary = i;
                    openTurn = true;
                    break;
                }
                if (_log[i].Type == SessionEventTypes.TurnEnd)
                {
                    latestBoundary = i;
                    latestTurnEnd = _log[i];
                    break;
                }
            }
            if (latestBoundary < 0)
                return new SessionDelegationProbe(false, false, null, null, null, null, null, 0, null, null, null, false, null);

            var turnStart = openTurn ? latestBoundary : -1;
            if (!openTurn)
            {
                for (var i = latestBoundary - 1; i >= 0; i--)
                {
                    if (_log[i].Type != SessionEventTypes.TurnStart) continue;
                    turnStart = i;
                    break;
                }
            }

            // Events belonging to the newest turn: after its turn/start and before the latest
            // turn/end when settled. A chunk older than a settled assistant/message is stale.
            var rangeStart = turnStart >= 0 ? turnStart + 1 : 0;
            var rangeEnd = openTurn ? count : latestBoundary;
            string? pendingName = null, pendingArgs = null;
            var pendingCount = 0;
            string? lastToolName = null, lastToolArgs = null;
            string? latestChunkType = null;
            var hasAssistantInTurn = false;
            var passedSettledAssistant = false;
            HashSet<string>? respondedCalls = openTurn ? new HashSet<string>(StringComparer.Ordinal) : null;
            for (var i = rangeEnd - 1; i >= rangeStart; i--)
            {
                var e = _log[i];
                switch (e.Type)
                {
                    case SessionEventTypes.ToolResult:
                        if (ToolResultCallIdOf(e) is { Length: > 0 } callId) respondedCalls?.Add(callId);
                        break;
                    case SessionEventTypes.ToolCall:
                        if (!TryReadToolCall(e, out var call)) break;
                        lastToolName ??= call.Name;
                        lastToolArgs ??= call.Arguments;
                        if (!openTurn) break;
                        if (call.CallId is { Length: > 0 } pendingId && respondedCalls!.Remove(pendingId)) break;
                        pendingCount++;
                        if (pendingName is null)
                        {
                            pendingName = call.Name;
                            pendingArgs = call.Arguments;
                        }
                        break;
                    case SessionEventTypes.AssistantChunk:
                        if (!passedSettledAssistant && latestChunkType is null)
                            latestChunkType = ChunkTypeOf(e);
                        break;
                    case SessionEventTypes.AssistantMessage:
                        hasAssistantInTurn = true;
                        passedSettledAssistant = true;
                        break;
                }
            }

            TurnEndReason? endReason = null;
            string? errorMessage = null;
            if (latestTurnEnd is not null)
            {
                try { endReason = SessionEventRead.TurnEndReasonOf(latestTurnEnd); }
                catch (Exception ex) when (IsMalformedPayload(ex)) { }
                if (endReason is TurnEndReason.Error error) errorMessage = error.Message;
            }

            string? lastAssistantText = null;
            for (var i = count - 1; i >= 0; i--)
            {
                if (_log[i].Type != SessionEventTypes.AssistantMessage) continue;
                lastAssistantText = AssistantTextOf(_log[i]);
                if (lastAssistantText is not null) break;
            }

            return new SessionDelegationProbe(
                HasTurn: true,
                IsOpen: openTurn,
                EndReason: endReason,
                ErrorMessage: errorMessage,
                LastAssistantText: lastAssistantText,
                PendingToolName: pendingName,
                PendingToolArguments: pendingArgs,
                PendingToolCount: pendingCount,
                LastToolName: lastToolName,
                LastToolArguments: lastToolArgs,
                LatestChunkType: latestChunkType,
                HasAssistantMessageInTurn: hasAssistantInTurn,
                TurnStartedAt: turnStart >= 0 ? _log[turnStart].Time : null);
        }
    }

    private static bool IsMalformedPayload(Exception ex)
        => ex is JsonException or InvalidOperationException or KeyNotFoundException or NotSupportedException or ArgumentException;

    private static bool TryReadToolCall(SessionEvent e, out SessionPayloads.ToolCall call)
    {
        try
        {
            call = SessionEventRead.ToolCallOf(e);
            return true;
        }
        catch (Exception ex) when (IsMalformedPayload(ex))
        {
            call = null!;
            return false;
        }
    }

    private static string? ToolResultCallIdOf(SessionEvent e)
    {
        try
        {
            return SessionEventRead.ToolResultOf(e).Message.Content.OfType<ToolResultBlock>().FirstOrDefault()?.ToolCallId;
        }
        catch (Exception ex) when (IsMalformedPayload(ex))
        {
            return null;
        }
    }

    private static string? AssistantTextOf(SessionEvent e)
    {
        try
        {
            var payload = SessionEventRead.AssistantMessageOf(e);
            var text = string.Join("\n", payload.Message.Content.OfType<TextBlock>().Select(b => b.Text)).Trim();
            return text.Length > 0 ? text : null;
        }
        catch (Exception ex) when (IsMalformedPayload(ex))
        {
            return null;
        }
    }

    private static string? ChunkTypeOf(SessionEvent e)
        => e.Data.TryGetProperty("chunk", out var chunk)
            && chunk.TryGetProperty("type", out var type)
            && type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;

    /// <summary>Latest user/provider title (latest wins), or null when untitled.</summary>
    public string? LatestTitle()
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                if (_log[i].Type == SessionEventTypes.SessionTitle)
                    return SessionEventRead.TitleOf(_log[i]);
            }
            return null;
        }
    }

    /// <summary>Latest session sandbox-mode override, or null when the deployment default applies.</summary>
    public string? LatestSandboxMode()
    {
        lock (_gate)
        {
            for (var i = _log.Count - 1; i >= 0; i--)
            {
                if (_log[i].Type == SessionEventTypes.SandboxMode)
                    return SessionEventRead.SandboxModeOf(_log[i]).Mode;
            }
            return null;
        }
    }

    /// <summary>Boundary seqs where a fork may cut: the last event of each closed turn.</summary>
    public List<int> ForkBoundaries()
    {
        lock (_gate)
        {
            var boundaries = new List<int>();
            for (var i = 0; i < _log.Count; i++)
            {
                if (_log[i].Type == SessionEventTypes.TurnEnd) boundaries.Add(i);
            }
            if (boundaries.Count == 0 || boundaries[^1] != _log.Count - 1) boundaries.Add(_log.Count - 1);
            return boundaries;
        }
    }
}
