using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Services;
/// <summary>View nodes the transcript renders, folded from durable session events.</summary>
public sealed record ConversationNode
{
    public required string Key { get; init; }
    public required string Kind { get; init; }

    // user
    public Message? Message { get; init; }
    public string Source { get; init; } = "user";

    // assistant step
    public int Turn { get; init; }
    public int Step { get; init; }
    public IReadOnlyList<ContentBlock>? Blocks { get; init; }
    public string StepStatus { get; init; } = "streaming"; // streaming | settled | interrupted
    public TokenUsage? Usage { get; init; }

    // tool activity
    public string? ToolName { get; init; }
    public string? CallId { get; init; }
    public string? ArgsJson { get; init; }
    public string ToolStatus { get; init; } = "running"; // running | done | error
    public string? ResultText { get; init; }
    public ToolCallView? CallView { get; init; }
    public bool IsError { get; init; }
    public long? StartedAt { get; init; }

    // turn end
    public TurnEndReason? Reason { get; init; }
    public long? DurationMs { get; init; }
    public double? TokensPerSecond { get; init; }
    /// <summary>How long the provider spent in its reasoning block for this step: first reasoning
    /// chunk to the first non-reasoning output (or reasoning block end). Null when there was none.</summary>
    public long? ReasoningDurationMs { get; init; }

    /// <summary>Live elapsed label for in-flight activity (running tool rows, the thinking
    /// placeholder): <c>12s</c>, <c>4m 05s</c>. Recomputed on render; the page ticks while running.</summary>
    public static string ElapsedLabel(long startedAtUnixMs)
    {
        var ms = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - startedAtUnixMs);
        return ms >= 60_000 ? $"{ms / 60_000}m {ms / 1_000 % 60:D2}s" : $"{ms / 1_000}s";
    }

    // command row
    public string? CommandName { get; init; }
    public string? CommandArgs { get; init; }
    public string? CommandText { get; init; }
    public bool CommandOk { get; init; }
}

public sealed class ConversationSnapshot
{
    public required ICollection<ConversationNode> Nodes { get; init; }
    /// <summary>Retained nodes plus the ones trimmed to bound memory. The window is carved from
    /// <see cref="Nodes"/>; this is what the "show earlier messages" count reports, so scrolling up
    /// past the retained window can ask for a re-fold.</summary>
    public int TotalNodes { get; init; }
    public required IReadOnlyList<TodoItem> Todos { get; init; }
    /// <summary>Live delegation progress folded from subagent/status events: latest per child.</summary>
    public IReadOnlyList<DelegationView> Delegations { get; init; } = [];
    public required string Status { get; init; }
    public int LastSeq { get; init; }
    public string? Title { get; init; }
    public string? SandboxMode { get; init; }
    /// <summary>Plan-mode state chip: null (off), "on" (manual), or "auto" (auto-engaged).</summary>
    public string? PlanMode { get; init; }
    public Blazorly.Harness.Core.TokenMeter.ContextMeterReading? Context { get; init; }
    public TokenSpeedReading? Speed { get; init; }
}

/// <summary>Live and session-average output token generation speed (tokens/second).</summary>
public sealed record TokenSpeedReading(
    double? CurrentTokensPerSecond,
    double? AverageTokensPerSecond,
    bool IsStreaming,
    long? LastStepOutputTokens,
    long? LastStepDurationMs,
    long? LastStepTimeToFirstTokenMs,
    long TotalOutputTokens,
    long TotalGenerationMs,
    int MeasuredSteps);

/// <summary>One delegation row for the parent chat's progress panel: a child agent at work.</summary>
public sealed record DelegationView(
    string ChildSessionId,
    string? Description,
    string Status, // running | finished | error | aborted
    string? Summary,
    long StartedAt = 0,
    int StartedSeq = 0,
    string? Activity = null)
{
    public bool IsInProgress => Status == "running";

    /// <summary>Local start time for the agents panel: HH:mm:ss when started today, else "MMM d, HH:mm".</summary>
    public static string FormatStartedAt(long startedAtUnixMs, DateTimeOffset? now = null)
    {
        if (startedAtUnixMs <= 0) return "";
        var local = DateTimeOffset.FromUnixTimeMilliseconds(startedAtUnixMs).ToLocalTime();
        var reference = (now ?? DateTimeOffset.Now).ToLocalTime();
        return local.Date == reference.Date
            ? local.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
            : local.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Full local date and time for tooltips.</summary>
    public static string FormatStartedTitle(long startedAtUnixMs)
        => startedAtUnixMs <= 0
            ? ""
            : $"Started {DateTimeOffset.FromUnixTimeMilliseconds(startedAtUnixMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)}";
}

/// <summary>
/// Folds the durable event stream into transcript nodes: user messages, streaming
/// assistant steps (chunks folded live), tool call cards, and turn-end notices.
/// </summary>

/// <summary>
/// The <c>compaction/summary</c> wire shape written by CompactionService. Every member is optional
/// and every accessor is null-tolerant: this payload is read back from logs written by older builds
/// (which used <c>shadowedSeqs</c>), and a fold that throws blanks the whole session view instead of
/// degrading one chip.
/// </summary>
public sealed record CompactionSummaryPayload(
    string? CompactionId = null,
    string? Summary = null,
    CompactionShadowedRange? ShadowedRange = null,
    IReadOnlyList<int>? ShadowSeqs = null,
    long ShadowedTokenCount = 0,
    string? Provider = null,
    string? Model = null)
{
    /// <summary>The pre-rename spelling, still present in older session logs.</summary>
    [JsonPropertyName("shadowedSeqs")]
    public IReadOnlyList<int>? LegacyShadowedSeqs { get; init; }

    /// <summary>Shadowed seqs under either spelling; never null.</summary>
    public IReadOnlyList<int> Shadowed => ShadowSeqs ?? LegacyShadowedSeqs ?? [];

    /// <summary>Chip label: message count when known, otherwise the token estimate.</summary>
    public string CountLabel => Shadowed.Count > 0
        ? $"{Shadowed.Count} messages"
        : $"~{ShadowedTokenCount} tokens";
}

/// <summary>Inclusive surface range the summary replaced.</summary>
public sealed record CompactionShadowedRange(int Start = 0, int End = 0);

public sealed class ConversationAssembler(
    ToolRuntime tools,
    Blazorly.Harness.Core.TokenMeter.TokenMeterService? meter = null,
    SessionStore? sessions = null,
    AgentRuntime? agents = null)
{
    /// <summary>One-shot fold: fresh folder, all events processed.</summary>
    public ConversationSnapshot Fold(Core.Sessions.Session session, Agent? agent)
        => CreateFolder(session).Update(agent);

    /// <summary>Stateful folder for live pages: each Update processes only new events,
    /// so a 100K-event session costs the same per tick as a fresh one. <paramref name="retention"/>
    /// caps how many transcript nodes the folder holds; the page passes a larger one when the reader
    /// scrolls up past the cap, which re-folds once with the trimmed nodes back.</summary>
    public ConversationFolder CreateFolder(Core.Sessions.Session session, int retention = ConversationFolder.DefaultRetention)
        => new(this, session, tools, meter, retention, sessions, agents);

    /// <summary>Newest turn that ended in error, if any: failures land out of view when the
    /// reader scrolled up, so the page force-scrolls to newly failed turns like approvals.
    /// Scans backward and stops at the first hit — the newest error by seq is also the max turn —
    /// so this neither copies the log (<c>Session.Events</c> allocates a full copy) nor walks it.</summary>
    public static int? LatestFailedTurn(Core.Sessions.Session session)
    {
        var failed = session.LatestEvent(IsErrorTurnEnd);
        return failed is { } e
            && e.Data.TryGetProperty("turn", out var turnValue)
            && turnValue.ValueKind == System.Text.Json.JsonValueKind.Number
            ? turnValue.GetInt32()
            : null;
    }

    private static bool IsErrorTurnEnd(SessionEvent e)
        => e.Type == SessionEventTypes.TurnEnd
            && e.Data.TryGetProperty("turn", out var turnValue)
            && turnValue.ValueKind == System.Text.Json.JsonValueKind.Number
            && e.Data.TryGetProperty("reason", out var reason)
            && reason.ValueKind == System.Text.Json.JsonValueKind.Object
            && reason.TryGetProperty("kind", out var kindValue)
            && kindValue.ValueKind == System.Text.Json.JsonValueKind.String
            && kindValue.GetString() == "error";

    private static int SortKey(ConversationNode node)
    {
        // Nodes carry their originating seq in the key: u-{seq}, a-{seq}, t-{seq}, te-{seq}, live-*
        var parts = node.Key.Split('-');
        if (node.Kind == "assistant" && node.Key.StartsWith("live-")) return int.MaxValue - 1;
        return parts.Length == 2 && int.TryParse(parts[1], out var seq) ? seq : int.MaxValue;
    }
}

/// <summary>Incremental fold state for one live session page.</summary>
public sealed class ConversationFolder
{
    private readonly ConversationAssembler _owner;
    private readonly ToolRuntime _tools;
    private readonly Blazorly.Harness.Core.TokenMeter.TokenMeterService? _meter;
    private readonly SessionStore? _sessions;
    private readonly AgentRuntime? _agents;
    private readonly Core.Sessions.Session _session;

    private readonly List<ConversationNode> _nodes = [];
    private readonly Dictionary<(int Turn, int Step), BlockAssembler> _assemblers = [];
    private readonly Dictionary<(int Turn, int Step), (string Status, TokenUsage? Usage)> _steps = [];
    private readonly Dictionary<int, (long Time, int Seq)> _turnStart = [];
    private readonly HashSet<int> _endedTurns = [];
    private readonly List<(int Turn, int Step)> _liveKeys = [];
    /// <summary>Index where the regenerated live tail begins. Everything before it is settled and in
    /// seq order, so retiring the tail is a <c>RemoveRange</c> splice, not an O(nodes) predicate scan.</summary>
    private int _liveStart;
    /// <summary>In-flight tool cards by call id → node index, so a tool result replaces its card in
    /// O(1) instead of scanning the whole transcript. Holds only unsettled calls.</summary>
    private readonly Dictionary<string, int> _toolNodeIndex = new(StringComparer.Ordinal);
    private int _runningTools;
    /// <summary>Time of the newest event folded so far — the anchor for the thinking
    /// placeholder, so each silent phase measures from the last thing that happened, not
    /// from turn start (a turn's later silences would otherwise inherit a stale timer).</summary>
    private long _lastEventTime;

    private int _processed;
    private int _lastSeq = -1;

    /// <summary>Transcript nodes held in memory; older ones are dropped and re-folded on demand.</summary>
    public const int DefaultRetention = 2000;
    private readonly int _retention;
    private int _droppedNodes;

    // Latest-wins state folded as its events pass, so a tick costs O(new events) instead of
    // re-scanning the log — and for plan mode, re-copying it — eight times a second.
    private int? _latestFailedTurn;
    private Blazorly.Harness.Tools.PlanModePayload? _planMode;
    private string? _title;
    private string? _sandboxMode;

    /// <summary>Newest turn that ended in error, folded from turn/end events as they pass.</summary>
    public int? LatestFailedTurn => _latestFailedTurn;

    // Context-chip cache: Measure() is O(surface) and ran on every UI tick before this.
    private (long In, long Out, long CacheRead, long CacheWrite) _contextTotals;
    private (int Count, int Generation) _contextDigest;
    private long _contextComputedAt;
    private Blazorly.Harness.Core.TokenMeter.ContextMeterReading? _contextReading;

    /// <summary>Events that could not be folded; each one is rendered as a visible error chip.</summary>
    public int FoldFailures { get; private set; }

    private IReadOnlyList<TodoItem> _todos = [];
    private readonly Dictionary<string, DelegationView> _delegations = new(StringComparer.Ordinal); // child id → latest status
    private readonly Dictionary<string, string> _delegationDescriptions = new(StringComparer.Ordinal); // child id → first non-null label
    private readonly Dictionary<string, CachedDelegationProbe> _delegationProbes = new(StringComparer.Ordinal);
    private IReadOnlyList<DelegationView> _orderedDelegations = [];

    private readonly record struct CachedDelegationProbe(
        Core.Sessions.Session Session,
        int Seq,
        bool AgentRunning,
        SessionDelegationProbe Probe);
    private long _usageIn, _usageOut, _usageCacheRead, _usageCacheWrite;
    private TokenUsage? _latestUsage;
    private long? _declaredWindow;
    private ConversationSnapshot? _last;

    // Incremental token-speed tracking (live rolling window + token-weighted session average).
    private const long SpeedRollingWindowMs = 3_000;
    private const long SpeedStallGraceMs = 1_500;
    private const long MinLiveWindowMs = 250;
    private const long MinDecodeWindowMs = 150;
    private const long MinStepDurationMs = 50;

    private sealed class StepSpeedTracker(long requestStartedAt)
    {
        public long RequestStartedAt = requestStartedAt;
        public long? FirstChunkAt;
        public long? LastChunkAt;
        public int ContentChunkCount;
        public long EstimatedChars;
        public long? ReportedOutputTokens;
        public readonly HashSet<int> DeltaBlockIndices = [];
        public readonly Queue<(long Time, long Chars)> WindowSamples = [];
        public long WindowChars;
        public long? ReasoningStartedAt;
        public long? ReasoningEndedAt;

        /// <summary>Marks the thinking window without changing token accounting. Providers like
        /// SubQ omit reasoning text, so the start is a bare block-start event; the first later
        /// text/tool chunk (or a reasoning block-end) closes the window.</summary>
        public void ObserveReasoning(StreamChunk chunk, long time)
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

        public void RecordDelta(long time, long chars, int? deltaBlockIndex = null)
        {
            if (chars <= 0) return;
            if (deltaBlockIndex is { } idx) DeltaBlockIndices.Add(idx);
            FirstChunkAt ??= time;
            LastChunkAt = time;
            ContentChunkCount++;
            EstimatedChars += chars;
            WindowSamples.Enqueue((time, chars));
            WindowChars += chars;
            PruneWindow(time);
        }

        public void PruneWindow(long referenceTime)
        {
            var cutoff = referenceTime - SpeedRollingWindowMs;
            while (WindowSamples.Count > 2 && WindowSamples.Peek().Time < cutoff)
            {
                WindowChars -= WindowSamples.Dequeue().Chars;
            }
        }
    }

    private readonly Dictionary<(int Turn, int Step), StepSpeedTracker> _stepSpeeds = [];
    private readonly Dictionary<int, (long Tokens, long GenMs)> _turnSpeeds = [];
    private long _speedTotalOutputTokens;
    private long _speedTotalGenerationMs;
    private int _speedMeasuredSteps;
    private double? _lastStepSpeedTps;
    private long? _lastStepOutputTokens;
    private long? _lastStepDurationMs;
    private long? _lastStepTtftMs;

    internal ConversationFolder(ConversationAssembler owner, Core.Sessions.Session session, ToolRuntime tools,
        Blazorly.Harness.Core.TokenMeter.TokenMeterService? meter, int retention,
        SessionStore? sessions = null, AgentRuntime? agents = null)
    {
        _owner = owner;
        _session = session;
        _tools = tools;
        _meter = meter;
        _sessions = sessions;
        _agents = agents;
        _retention = retention > 0 ? retention : DefaultRetention;
    }

    /// <summary>Forces the next Update to re-measure context occupancy immediately (e.g. after a
    /// model switch or context-window setting change) without re-folding the event log.</summary>
    public void InvalidateContext()
    {
        _contextReading = null;
        _contextComputedAt = 0;
    }

    public ConversationSnapshot Update(Agent? agent)
    {
        // Read only the new events: Session.Events copies the whole log on every access,
        // which a 20K-event session pays on every 120ms tick.
        var fresh = false;
        var total = _session.Seq;

        // Retire the previous live tail first: settled nodes then append in seq order and the list
        // stays sorted by construction, which is what lets the per-tick re-sort go away.
        if (_liveStart < _nodes.Count) _nodes.RemoveRange(_liveStart, _nodes.Count - _liveStart);
        _liveKeys.Clear();

        if (_processed < total)
        {
            var batch = _session.ReadEvents(_processed, total - _processed);
            foreach (var e in batch)
            {
                try
                {
                    ProcessEvent(e, agent);
                }
                catch (Exception exception)
                {
                    // One unreadable event must not blank the session: degrade it to a visible chip and
                    // keep folding. The page re-renders on a timer, so a throw here would repeat forever.
                    FoldFailures++;
                    _nodes.Add(new ConversationNode
                    {
                        Key = $"fold-error-{e.Seq}",
                        Kind = "command",
                        CommandName = "ui",
                        CommandArgs = e.Type,
                        CommandText = $"[ui] this {e.Type} event could not be rendered "
                            + $"({exception.GetType().Name}: {exception.Message})",
                        CommandOk = false,
                    });
                }
                _processed++;
                _lastSeq = e.Seq;
                fresh = true;
            }
        }
        if (fresh) _todos = _session.LatestTodos() ?? [];

        TrimToRetention();

        // The live tail is regenerated from the retained assemblers each update and appended after
        // every settled node, so the transcript stays in seq order with the streaming tail last.
        var agentRunning = agent?.Status == Core.Agent.AgentStatus.Running;
        _liveStart = _nodes.Count;
        foreach (var ((turn, step), assembler) in _assemblers.ToList())
        {
            if (_steps.ContainsKey((turn, step))) continue;
            var dead = _endedTurns.Contains(turn) || (!agentRunning && _turnStart.ContainsKey(turn));
            var blocks = assembler.Blocks();
            var interruptedBlocks = assembler.InterruptedBlocks();
            if (blocks.Count == 0 && interruptedBlocks.Count == 0) continue;
            var visible = VisibleAssistantBlocks(blocks.Count > 0 ? blocks : interruptedBlocks);
            if (visible.Count == 0) continue;
            var key = (turn, step);
            if (dead)
            {
                // Aborted mid-stream: no settled message will ever arrive, so whatever streamed
                // (typically a half-finished reasoning block) is an orphan. Rendering it kept a
                // fragment floating at the tail of the transcript below every later turn — drop
                // it and stop tracking the step.
                _assemblers.Remove(key);
                continue;
            }
            _liveKeys.Add(key);
            _nodes.Add(new ConversationNode
            {
                Key = $"live-{turn}-{step}",
                Kind = "assistant",
                Turn = turn,
                Step = step,
                Blocks = visible,
                StepStatus = "streaming",
            });
        }

        // Pre-first-token silence: reasoning models can think for minutes before any block
        // arrives, and the turn otherwise renders nothing at all. While the agent runs with
        // nothing streaming and no tool in flight, keep a live "thinking" placeholder on the
        // tail — the page shows it ticking instead of looking frozen or hung. The timer anchors
        // to the last folded event so each silent phase (between steps, after a tool, after a
        // message) restarts at zero instead of accumulating the whole turn.
        // The previous thinking placeholder went with the live-tail splice above.
        if (agentRunning && _liveKeys.Count == 0 && _runningTools == 0 && _turnStart.Count > 0)
        {
            var activeTurn = _turnStart.Keys.Max();
            if (!_endedTurns.Contains(activeTurn) && _turnStart.TryGetValue(activeTurn, out var start))
            {
                var anchor = _lastEventTime > 0 ? _lastEventTime : start.Time;
                _nodes.Add(new ConversationNode
                {
                    Key = $"live-think-{activeTurn}",
                    Kind = "assistant",
                    Turn = activeTurn,
                    Step = 0,
                    Blocks = [],
                    StepStatus = "thinking",
                    StartedAt = anchor,
                });
            }
        }

        // The context reading is expensive (system-prompt assembly + full surface derivation +
        // token estimation). Recompute only when something it depends on changed: a new surface
        // message, a compaction replace, or new usage totals — with a staleness bound for prompt
        // drift (title/todo changes alter the system prompt without touching the surface).
        var totals = (_usageIn, _usageOut, _usageCacheRead, _usageCacheWrite);
        var digest = _session.SurfaceDigest;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (_meter is not null && agent is not null
            && (_contextReading is null || digest != _contextDigest || totals != _contextTotals || now - _contextComputedAt > 2000))
        {
            _contextReading = _meter.Measure(agent, totals, _declaredWindow, _latestUsage);
            _contextDigest = digest;
            _contextTotals = totals;
            _contextComputedAt = now;
        }
        var context = _meter is not null && agent is not null ? _contextReading : null;

        // Overlay each child's real turn state (open/running, latest outcome, current/last
        // activity) so a manually restarted or background child updates the parent's row
        // without needing a new subagent/status event. Probe results are cached by child seq
        // and live agent status, so ticks with no child change only copy a small list.
        _orderedDelegations = [.. _delegations.Values
            .Select(EnrichDelegation)
            .OrderBy(d => d.StartedAt)
            .ThenBy(d => d.StartedSeq)];

        var speed = BuildSpeedReading(agentRunning, now);

        _last = new ConversationSnapshot
        {
            // Already ordered — settled nodes were appended in seq order and the live tail last —
            // so this is a copy, not the O(n log n) re-sort that also paid a string Split per node.
            Nodes = [.. _nodes],
            TotalNodes = _droppedNodes + _nodes.Count,
            Todos = _todos,
            Delegations = _orderedDelegations,
            Status = agent?.Status ?? "idle",
            LastSeq = _lastSeq,
            Title = _title,
            SandboxMode = _sandboxMode,
            PlanMode = _planMode is { Active: true } ? (_planMode.Auto == true ? "auto" : "on") : null,
            Context = context,
            Speed = speed,
        };
        return _last;
    }

    private TokenSpeedReading BuildSpeedReading(bool agentRunning, long now)
    {
        StepSpeedTracker? live = null;
        if (agentRunning && _stepSpeeds.Count > 0)
        {
            (int Turn, int Step) bestKey = default;
            foreach (var (key, tracker) in _stepSpeeds)
            {
                if (_steps.ContainsKey(key) || _endedTurns.Contains(key.Turn)) continue;
                if (tracker.FirstChunkAt is null || tracker.EstimatedChars <= 0) continue;
                if (live is null || key.Turn > bestKey.Turn || (key.Turn == bestKey.Turn && key.Step > bestKey.Step))
                {
                    live = tracker;
                    bestKey = key;
                }
            }
        }

        double? currentTps = _lastStepSpeedTps;
        double? avgTps = _speedTotalGenerationMs >= MinStepDurationMs && _speedTotalOutputTokens > 0
            ? _speedTotalOutputTokens / (_speedTotalGenerationMs / 1000.0)
            : null;
        var isStreaming = false;

        if (live is { FirstChunkAt: { } firstAt, LastChunkAt: { } lastAt })
        {
            isStreaming = true;
            var stalled = now - lastAt > SpeedStallGraceMs;
            var endAt = stalled ? now : lastAt;
            live.PruneWindow(endAt);

            if (live.WindowSamples.Count >= 2)
            {
                var firstSample = live.WindowSamples.Peek();
                var spanMs = endAt - firstSample.Time;
                var charsAfterFirst = live.WindowChars - firstSample.Chars;
                if (spanMs >= MinLiveWindowMs && charsAfterFirst > 0)
                {
                    currentTps = (charsAfterFirst / 4.0) / (spanMs / 1000.0);
                }
            }

            var liveElapsedMs = endAt - firstAt;
            var liveTokens = live.ReportedOutputTokens is { } reported and > 0
                ? reported
                : live.EstimatedChars / 4.0;
            if (liveElapsedMs >= MinLiveWindowMs && liveTokens > 0)
            {
                if (currentTps is null || live.WindowSamples.Count < 2)
                    currentTps = liveTokens / (liveElapsedMs / 1000.0);
                var combinedTokens = _speedTotalOutputTokens + liveTokens;
                var combinedMs = _speedTotalGenerationMs + liveElapsedMs;
                if (combinedMs >= MinStepDurationMs)
                    avgTps = combinedTokens / (combinedMs / 1000.0);
            }
        }

        return new TokenSpeedReading(
            CurrentTokensPerSecond: currentTps is { } c ? Math.Round(c, 1) : null,
            AverageTokensPerSecond: avgTps is { } a ? Math.Round(a, 1) : null,
            IsStreaming: isStreaming,
            LastStepOutputTokens: _lastStepOutputTokens,
            LastStepDurationMs: _lastStepDurationMs,
            LastStepTimeToFirstTokenMs: _lastStepTtftMs,
            TotalOutputTokens: _speedTotalOutputTokens,
            TotalGenerationMs: _speedTotalGenerationMs,
            MeasuredSteps: _speedMeasuredSteps);
    }

    private static long EstimateContentChars(ContentBlock block) => block switch
    {
        TextBlock t => t.Text.Length,
        ReasoningBlock r => r.Text.Length,
        ToolCallBlock tc => tc.Name.Length + tc.Arguments.Length,
        _ => 0,
    };

    private static long EstimateOutputTokens(IReadOnlyList<ContentBlock> blocks)
    {
        long chars = 0;
        foreach (var b in blocks) chars += EstimateContentChars(b);
        return chars > 0 ? Math.Max(1, (chars + 3) / 4) : 0;
    }

    /// <summary>Drops the oldest nodes past the retention cap so a huge session does not hold its
    /// whole transcript in memory. Dropped nodes are counted, not lost: <c>TotalNodes</c> keeps the
    /// "show earlier messages" count honest and the page re-folds with a larger cap on demand.</summary>
    private void TrimToRetention()
    {
        if (_nodes.Count <= _retention) return;
        var drop = _nodes.Count - _retention;
        _nodes.RemoveRange(0, drop);
        _droppedNodes += drop;
        if (_toolNodeIndex.Count == 0) return;
        // Shift surviving indices and forget the ones that pointed into the dropped head.
        var shifted = new List<KeyValuePair<string, int>>(_toolNodeIndex.Count);
        foreach (var entry in _toolNodeIndex)
        {
            if (entry.Value >= drop) shifted.Add(new KeyValuePair<string, int>(entry.Key, entry.Value - drop));
        }
        _toolNodeIndex.Clear();
        foreach (var entry in shifted) _toolNodeIndex[entry.Key] = entry.Value;
    }

    /// <summary>Filters out tool-call and whitespace-only blocks and orders reasoning before
    /// visible response text (preserving relative order within each group).</summary>
    private static List<ContentBlock> VisibleAssistantBlocks(IEnumerable<ContentBlock> blocks, long? reasoningTokens = null)
    {
        List<ContentBlock>? reasoning = null;
        List<ContentBlock>? other = null;
        var hasEncryptedReasoning = false;
        foreach (var block in blocks)
        {
            switch (block)
            {
                case ToolCallBlock:
                    continue;
                case ReasoningBlock r when string.IsNullOrWhiteSpace(r.Text):
                    hasEncryptedReasoning |= !string.IsNullOrEmpty(r.EncryptedContent);
                    continue;
                case TextBlock t when string.IsNullOrWhiteSpace(t.Text):
                    continue;
                case ReasoningBlock:
                    (reasoning ??= []).Add(block);
                    break;
                default:
                    (other ??= []).Add(block);
                    break;
            }
        }
        // SubQ returns only an encrypted reasoning item, and other Responses routes can turn
        // off readable summaries. Show the fact that thinking happened instead of an empty
        // bubble. This is display-only (the persisted message has no synthetic text) and is
        // also what makes already-recorded sessions visible from their usage.reasoningTokens.
        if (reasoning is null && (hasEncryptedReasoning || reasoningTokens is > 0))
        {
            var note = hasEncryptedReasoning
                ? "This provider returned its thinking encrypted"
                : "This provider used reasoning tokens but returned no readable thinking text";
            if (reasoningTokens is > 0) note += $" ({reasoningTokens.Value:N0} reasoning tokens)";
            reasoning = [new ReasoningBlock(note + " — there is no thought transcript to display.")];
        }
        if (reasoning is null) return other ?? [];
        if (other is null) return reasoning;
        reasoning.AddRange(other);
        return reasoning;
    }

    /// <summary>
    /// Overlays the child session's live state onto a parent delegation row. A child that was
    /// restarted from its own chat gets a fresh turn in its own log (no parent status event), so
    /// folding only parent events left the row stuck on its old "error" state and hid activity.
    /// Rows whose child is missing fall back to the durable parent-status fold unchanged.
    /// </summary>
    private DelegationView EnrichDelegation(DelegationView view)
    {
        if (_sessions is null) return view;
        var child = _sessions.Get(view.ChildSessionId);
        if (child is null) return view;
        var childAgent = _agents?.Get(child.Id);
        var agentRunning = childAgent?.Status == AgentStatus.Running;
        var seq = child.Seq;
        if (!_delegationProbes.TryGetValue(child.Id, out var cached)
            || !ReferenceEquals(cached.Session, child)
            || cached.Seq != seq
            || cached.AgentRunning != agentRunning)
        {
            cached = new CachedDelegationProbe(child, seq, agentRunning, child.ProbeDelegation());
            _delegationProbes[child.Id] = cached;
        }

        var probe = cached.Probe;
        var scopeKey = childAgent?.ScopeKey;
        if (agentRunning || probe.IsOpen)
        {
            return view with
            {
                Status = "running",
                Summary = null,
                Activity = DescribeRunningActivity(probe, scopeKey),
            };
        }
        if (!probe.HasTurn)
            return view.IsInProgress ? view with { Activity = "Starting" } : view;

        var finishKind = probe.EndReason is null
            ? "completed"
            : Blazorly.Harness.Core.Subagents.SubagentService.FinishKindOf(probe.EndReason);
        var summary = probe.LastAssistantText
            ?? (probe.ErrorMessage is { Length: > 0 } error
                ? $"(the subagent failed: {error})"
                : "(the subagent produced no final message)");
        return view with
        {
            Status = Blazorly.Harness.Core.Subagents.SubagentService.StatusOf(finishKind),
            Summary = summary,
            Activity = DescribeSettledActivity(probe, scopeKey),
        };
    }

    private string DescribeRunningActivity(SessionDelegationProbe probe, object? scopeKey)
    {
        if (probe.PendingToolName is { Length: > 0 } tool)
        {
            var label = DescribeToolCall(tool, probe.PendingToolArguments, scopeKey);
            return probe.PendingToolCount > 1 ? $"{label} (+{probe.PendingToolCount - 1} more)" : label;
        }
        if (!probe.IsOpen) return "Starting";
        return probe.LatestChunkType switch
        {
            "text-delta" => "Writing response",
            "reasoning-delta" => "Thinking",
            "tool-call-delta" => "Preparing tool call",
            _ => "Thinking",
        };
    }

    private string DescribeSettledActivity(SessionDelegationProbe probe, object? scopeKey)
    {
        if (probe.LastToolName is { Length: > 0 } tool)
            return DescribeToolCall(tool, probe.LastToolArguments, scopeKey);
        return probe.HasAssistantMessageInTurn ? "Replied" : "Thinking";
    }

    private string DescribeToolCall(string name, string? argsJson, object? scopeKey)
    {
        string? title = null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
            var root = doc.RootElement;
            var definition = _tools.Get(name, scopeKey);
            title = definition?.PresentCall(root.Clone())?.Title ?? FirstStringArg(root);
        }
        catch (System.Text.Json.JsonException) { }
        catch (InvalidOperationException) { }
        catch (NotSupportedException) { }
        catch (ArgumentException) { }

        var clean = CollapseWhitespace(title);
        if (clean.Length > 90) clean = clean[..89].TrimEnd() + "…";
        return clean.Length == 0 ? name : $"{name} · {clean}";
    }

    private static string? FirstStringArg(System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        foreach (var key in new[] { "command", "file_path", "path", "pattern", "query", "url", "description", "prompt", "session_id" })
        {
            if (root.TryGetProperty(key, out var prop)
                && prop.ValueKind == System.Text.Json.JsonValueKind.String
                && prop.GetString() is { Length: > 0 } value)
                return value;
        }
        return null;
    }

    private static string CollapseWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    private void ProcessEvent(SessionEvent e, Agent? agent)
    {
        if (e.Time > _lastEventTime) _lastEventTime = e.Time;

        switch (e.Type)
        {
            case SessionEventTypes.SubagentStatus:
            {
                // Log-only delegation progress (children are hidden from the sidebar): the panel
                // in this chat shows the latest state per child in ascending start order. Later
                // events may drop the description — keep the first non-null one even across
                // dismiss/reappear. A dismissed row folds away until the child reports again.
                var payload = SessionEventRead.SubagentStatusOf(e);
                if (payload.Description is { Length: > 0 })
                    _delegationDescriptions.TryAdd(payload.ChildSessionId, payload.Description);
                if (payload.Status == Blazorly.Harness.Core.Subagents.SubagentService.StatusDismissed)
                {
                    if (_delegations.Remove(payload.ChildSessionId)) _delegationProbes.Remove(payload.ChildSessionId);
                    break;
                }
                var hasPrior = _delegations.TryGetValue(payload.ChildSessionId, out var prior);
                var description = hasPrior && prior!.Description is not null
                    ? prior.Description
                    : payload.Description ?? _delegationDescriptions.GetValueOrDefault(payload.ChildSessionId);
                _delegations[payload.ChildSessionId] = new DelegationView(
                    payload.ChildSessionId,
                    description,
                    payload.Status,
                    payload.Summary,
                    hasPrior ? prior!.StartedAt : e.Time,
                    hasPrior ? prior!.StartedSeq : e.Seq);
                break;
            }
            case SessionEventTypes.UserMessage:
            {
                var message = SessionEventRead.MessageOf(e);
                // plugin = runtime-context snapshots; tool = compaction-pruner surface replacements
                // (ToolResultBlock-only content — FlattenText is "", which used to render as a
                // blank "You" bubble per pruned result). Both are mechanical, never human input:
                // the UI already shows the original tool cards and the real conversation.
                if (message.Source.Kind is "plugin" or "tool") break;
                _nodes.Add(new ConversationNode
                {
                    Key = $"u-{e.Seq}",
                    Kind = "user",
                    Message = message,
                    Source = message.Source.Kind,
                });
                break;
            }
            case SessionEventTypes.StepStart:
            {
                var turn = SessionEventRead.TurnOf(e);
                var step = SessionEventRead.StepOf(e);
                _stepSpeeds[(turn, step)] = new StepSpeedTracker(e.Time);
                break;
            }
            case SessionEventTypes.LlmRetryStarted:
            {
                if (e.Data.ValueKind == System.Text.Json.JsonValueKind.Object
                    && e.Data.TryGetProperty("turn", out var tv) && tv.TryGetInt32(out var turn)
                    && e.Data.TryGetProperty("step", out var sv) && sv.TryGetInt32(out var step))
                {
                    _stepSpeeds[(turn, step)] = new StepSpeedTracker(e.Time);
                }
                break;
            }
            case SessionEventTypes.AssistantChunk:
            {
                var payload = SessionJson.FromElement<SessionPayloads.AssistantChunk>(e.Data);
                var key = (payload.Turn, payload.Step);
                if (!_assemblers.TryGetValue(key, out var assembler)) _assemblers[key] = assembler = new BlockAssembler();
                assembler.Push(payload.Chunk);
                if (!_stepSpeeds.TryGetValue(key, out var speedTracker))
                    _stepSpeeds[key] = speedTracker = new StepSpeedTracker(e.Time);
                speedTracker.ObserveReasoning(payload.Chunk, e.Time);
                switch (payload.Chunk)
                {
                    case TextDeltaChunk td:
                        speedTracker.RecordDelta(e.Time, td.Text.Length, td.Index);
                        break;
                    case ReasoningDeltaChunk rd:
                        speedTracker.RecordDelta(e.Time, rd.Text.Length, rd.Index);
                        break;
                    case ToolCallDeltaChunk tcd:
                        speedTracker.RecordDelta(e.Time, (tcd.Name?.Length ?? 0) + tcd.ArgumentsDelta.Length, tcd.Index);
                        break;
                    case BlockEndChunk be when !speedTracker.DeltaBlockIndices.Contains(be.Index):
                        speedTracker.RecordDelta(e.Time, EstimateContentChars(be.Block));
                        break;
                    case UsageChunk uc when uc.Usage.OutputTokens > 0:
                        speedTracker.ReportedOutputTokens = uc.Usage.OutputTokens;
                        break;
                }
                break;
            }
            case SessionEventTypes.AssistantMessage:
            {
                var payload = SessionEventRead.AssistantMessageOf(e);
                var key = (payload.Turn, payload.Step);
                _steps[key] = (payload.Interrupted == true ? "interrupted" : "settled", payload.Usage);
                // Settled, so the live loop skips this step from now on: drop the assembler instead
                // of retaining its streamed blocks for the life of the page.
                _assemblers.Remove(key);
                double? stepTokensPerSecond = null;
                long? reasoningDurationMs = null;
                if (_stepSpeeds.Remove(key, out var speedTracker) || payload.Usage is { OutputTokens: > 0 })
                {
                    reasoningDurationMs = speedTracker?.ReasoningDurationMs(e.Time);
                    var outputTokens = payload.Usage is { OutputTokens: > 0 } u
                        ? u.OutputTokens
                        : (speedTracker?.ReportedOutputTokens is { } r and > 0 ? r : EstimateOutputTokens(payload.Message.Content));
                    long? ttftMs = speedTracker?.FirstChunkAt is { } fc && speedTracker.RequestStartedAt > 0 && fc >= speedTracker.RequestStartedAt
                        ? fc - speedTracker.RequestStartedAt
                        : null;
                    var decodeMs = speedTracker is { FirstChunkAt: { } f, LastChunkAt: { } l, ContentChunkCount: >= 2 }
                        ? Math.Max(0, l - f)
                        : 0;
                    var durationMs = decodeMs >= MinDecodeWindowMs
                        ? decodeMs
                        : (speedTracker is { RequestStartedAt: > 0 } && e.Time > speedTracker.RequestStartedAt
                            ? e.Time - speedTracker.RequestStartedAt
                            : (speedTracker?.FirstChunkAt is { } f2 && e.Time > f2 ? e.Time - f2 : 0));
                    if (outputTokens > 0 && durationMs >= MinStepDurationMs)
                    {
                        var tps = outputTokens / (durationMs / 1000.0);
                        stepTokensPerSecond = Math.Round(tps, 1);
                        _speedTotalOutputTokens += outputTokens;
                        _speedTotalGenerationMs += durationMs;
                        _speedMeasuredSteps++;
                        _lastStepSpeedTps = tps;
                        _lastStepOutputTokens = outputTokens;
                        _lastStepDurationMs = durationMs;
                        _lastStepTtftMs = ttftMs;
                        var prevTurn = _turnSpeeds.GetValueOrDefault(payload.Turn);
                        _turnSpeeds[payload.Turn] = (prevTurn.Tokens + outputTokens, prevTurn.GenMs + durationMs);
                    }
                }
                // Tool calls render as their own tool cards; repeating them here is noise.
                // Also drop whitespace-only blocks and keep reasoning before response text (older
                // persisted sessions stored TextBlock before ReasoningBlock).
                var content = VisibleAssistantBlocks(payload.Message.Content, payload.Usage?.ReasoningTokens);
                if (payload.Usage is { } usage)
                {
                    _latestUsage = usage;
                    _usageIn += usage.InputTokens;
                    _usageOut += usage.OutputTokens;
                    _usageCacheRead += usage.CacheReadTokens ?? 0;
                    _usageCacheWrite += usage.CacheWriteTokens ?? 0;
                }
                if (content.Count > 0)
                {
                    _nodes.Add(new ConversationNode
                    {
                        Key = $"a-{e.Seq}",
                        Kind = "assistant",
                        Turn = payload.Turn,
                        Step = payload.Step,
                        Blocks = content,
                        StepStatus = payload.Interrupted == true ? "interrupted" : "settled",
                        Usage = payload.Usage,
                        TokensPerSecond = stepTokensPerSecond,
                        ReasoningDurationMs = reasoningDurationMs,
                    });
                }
                break;
            }
            case SessionEventTypes.ToolCall:
            {
                var call = SessionEventRead.ToolCallOf(e);
                var definition = _tools.Get(call.Name, agent?.ScopeKey);
                ToolCallView? view = null;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(call.Arguments.Length == 0 ? "{}" : call.Arguments);
                    view = definition?.PresentCall(doc.RootElement.Clone());
                }
                catch
                {
                    view = null;
                }
                var toolIndex = _nodes.Count;
                _nodes.Add(new ConversationNode
                {
                    Key = $"t-{e.Seq}",
                    Kind = "tool",
                    Turn = call.Turn,
                    Step = call.Step,
                    ToolName = call.Name,
                    CallId = call.CallId,
                    ArgsJson = call.Arguments,
                    ToolStatus = "running",
                    CallView = view,
                    StartedAt = e.Time,
                });
                if (call.CallId is { Length: > 0 }) _toolNodeIndex[call.CallId] = toolIndex;
                _runningTools++;
                break;
            }
            case SessionEventTypes.ToolResult:
            {
                var result = SessionEventRead.ToolResultOf(e);
                var callId = result.Message.Content.OfType<ToolResultBlock>().First().ToolCallId;
                // Index lookup, not a scan: FirstOrDefault+IndexOf walked the whole transcript for
                // every tool result, so a 2000-message session paid O(nodes) per tool call.
                if (callId is { Length: > 0 } && _toolNodeIndex.Remove(callId, out var index)
                    && index < _nodes.Count
                    && _nodes[index] is { Kind: "tool", ToolStatus: "running" } target
                    && target.CallId == callId)
                {
                    var text = string.Join("\n", result.Message.Content.OfType<ToolResultBlock>().First().Content
                        .OfType<TextBlock>().Select(b => b.Text));
                    _nodes[index] = target with
                    {
                        ToolStatus = result.Error is not null ? "error" : "done",
                        ResultText = text,
                        IsError = result.Error is not null,
                        DurationMs = target.StartedAt is { } started ? e.Time - started : null,
                    };
                    _runningTools--;
                }
                break;
            }
            case SessionEventTypes.TurnStart:
                _turnStart[SessionEventRead.TurnOf(e)] = (e.Time, e.Seq);
                break;
            case SessionEventTypes.TurnEnd:
            {
                var turn = SessionEventRead.TurnOf(e);
                _endedTurns.Add(turn);
                foreach (var k in _stepSpeeds.Keys.Where(k => k.Turn == turn).ToList())
                    _stepSpeeds.Remove(k);
                double? turnTokensPerSecond = null;
                if (_turnSpeeds.Remove(turn, out var turnSpeed) && turnSpeed.Tokens > 0 && turnSpeed.GenMs >= MinStepDurationMs)
                    turnTokensPerSecond = Math.Round(turnSpeed.Tokens / (turnSpeed.GenMs / 1000.0), 1);
                var reason = SessionEventRead.TurnEndReasonOf(e);
                // Folded here so the page reads the newest failure in O(1) per tick instead of
                // re-scanning the log while the reader sits pinned to a running turn.
                if (reason is TurnEndReason.Error)
                    _latestFailedTurn = _latestFailedTurn is null ? turn : Math.Max(_latestFailedTurn.Value, turn);
                long? duration = _turnStart.TryGetValue(turn, out var started) ? e.Time - started.Time : null;
                if (reason is TurnEndReason.Completed)
                {
                    var usage = _steps.Values.Select(s => s.Usage).LastOrDefault(u => u is not null);
                    _nodes.Add(new ConversationNode
                    {
                        Key = $"te-{e.Seq}",
                        Kind = "turn-ok",
                        Turn = turn,
                        Usage = usage,
                        DurationMs = duration,
                        TokensPerSecond = turnTokensPerSecond,
                    });
                }
                else
                {
                    _nodes.Add(new ConversationNode { Key = $"te-{e.Seq}", Kind = "turn-end", Turn = turn, Reason = reason, DurationMs = duration });
                }
                break;
            }
            case SessionEventTypes.CommandRun:
            {
                var run = SessionEventRead.CommandRunOf(e);
                _nodes.Add(new ConversationNode
                {
                    Key = $"cr-{e.Seq}",
                    Kind = "command",
                    CommandName = run.Name,
                    CommandArgs = run.Args,
                });
                break;
            }
            case SessionEventTypes.CommandDone:
            {
                var done = SessionEventRead.CommandDoneOf(e);
                var last = _nodes.LastOrDefault(n => n.Kind == "command" && n.CommandText is null);
                if (last is not null)
                {
                    _nodes[_nodes.IndexOf(last)] = last with { CommandText = done.Text, CommandOk = done.Kind == "success" };
                }
                break;
            }
            case SessionEventTypes.RequestContext:
            {
                var payload = SessionJson.FromElement<SessionPayloads.RequestContextPayload>(e.Data);
                _declaredWindow = payload.ContextWindow; // latest declaration wins
                break;
            }
            case SessionEventTypes.CompactionSummary:
            {
                var summary = SessionJson.FromElement<CompactionSummaryPayload>(e.Data);
                _nodes.Add(new ConversationNode
                {
                    Key = $"cp-{e.Seq}",
                    Kind = "command",
                    CommandName = "compaction",
                    CommandArgs = summary.CountLabel,
                    CommandText = $"Context compacted: {summary.CountLabel} were summarized to stay within the window"
                        + (summary.ShadowedTokenCount > 0 ? $" (~{summary.ShadowedTokenCount} tokens)." : "."),
                    CommandOk = true,
                });
                break;
            }
            case SessionEventTypes.SandboxMode:
            {
                var mode = SessionEventRead.SandboxModeOf(e);
                _sandboxMode = mode.Mode; // latest wins; Session.LatestSandboxMode() re-scanned per tick
                _nodes.Add(new ConversationNode
                {
                    Key = $"sm-{e.Seq}",
                    Kind = "command",
                    CommandName = "permission",
                    CommandArgs = mode.Mode,
                    CommandText = $"permission preset switched to {mode.Mode}",
                    CommandOk = true,
                });
                break;
            }
            case SessionEventTypes.SessionTitle:
                // Latest wins. Folded here because a title is set once near the start of the log, so
                // Session.LatestTitle() walked nearly the whole session on every tick.
                _title = SessionEventRead.TitleOf(e);
                break;
            case SessionEventTypes.PlanMode:
                // Latest wins, and an unreadable payload clears the chip exactly the way
                // PlanModeService.Latest() degrades — it never falls back to an older event.
                try
                {
                    _planMode = SessionJson.FromElement<Blazorly.Harness.Tools.PlanModePayload>(e.Data);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
                {
                    _planMode = null;
                }
                break;
        }
    }
}
