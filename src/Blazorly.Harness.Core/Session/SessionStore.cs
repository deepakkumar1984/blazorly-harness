using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Sessions;

/// <summary>The persistence seam: backends persist the same SessionEvent vocabulary.</summary>
public interface ISessionPersistence
{
    /// <summary>Writes the header record; may materialize lazily.</summary>
    Task CreateAsync(SessionHeader header, CancellationToken ct = default);

    /// <summary>Appends events; resolves only after durability. First batch seq must equal the stored next-seq.</summary>
    Task AppendAsync(string sessionId, IReadOnlyList<SessionEvent> events, CancellationToken ct = default);

    /// <summary>Loads the raw stored log without repair.</summary>
    Task<(SessionHeader Header, IReadOnlyList<SessionEvent> Events)> LoadAsync(string sessionId, CancellationToken ct = default);

    Task<IReadOnlyList<SessionHeader>> ListAsync(CancellationToken ct = default);

    /// <summary>
    /// Lightweight rows for the session picker. Backends should answer this from metadata
    /// without materializing full Session event logs; the list is shown on cold start.
    /// </summary>
    Task<IReadOnlyList<PersistedSessionSummary>> ListSummariesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<PersistedSessionSummary>>([]);

    /// <summary>Permanently removes the persisted log (and any live copy).</summary>
    Task DeleteAsync(string sessionId, CancellationToken ct = default);

    /// <summary>Durability barrier for one session.</summary>
    Task FlushAsync(string sessionId, CancellationToken ct = default);

    Task FlushAllAsync(CancellationToken ct = default);
}

/// <summary>One session-list row that can be shown without opening the session's event log.</summary>
public sealed record PersistedSessionSummary(
    string Id,
    string Title,
    long CreatedAt,
    long UpdatedAt,
    string? Cwd,
    string? ParentSession,
    int EventCount);

public sealed record SessionMeta(string? Cwd = null, string? ParentSession = null, int DelegationDepth = 0, string? AgentPreset = null);

/// <summary>Emitted on the event bus when a session-log write does not reach the persistence seam.</summary>
public sealed record SessionPersistFailed(string SessionId, int Seq, string EventType, string ErrorKind, string Error);

/// <summary>Emitted when crash-repair restructured a log mid-stream, which the append-only
/// seam cannot make durable — later appends will fail loudly instead of rotting silently.</summary>
public sealed record SessionRepairNotDurable(string SessionId, string Reason, int StoredCount, int RepairedCount);

/// <summary>ctx.sessions — the in-memory session store and durable event feed.</summary>
public sealed class SessionStore
{
    public const string ServiceKey = "sessions";

    private readonly HarnessContext _ctx;
    private readonly Dictionary<string, Session> _live = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _persistFailures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileStream> _turnLocks = new(StringComparer.Ordinal);
    private readonly string _lockDirectory;
    private readonly object _gate = new();

    public SessionStore(HarnessContext ctx, ISessionPersistence? persistence = null, string? lockDirectory = null)
    {
        _ctx = ctx;
        Persistence = persistence;
        _lockDirectory = lockDirectory ?? Path.Combine(Path.GetTempPath(), "blazorly-session-locks");
        Directory.CreateDirectory(_lockDirectory);
        ctx.Effect(ReleaseAllTurnLocks);
    }

    public ISessionPersistence? Persistence { get; }

    public static SessionStore Mount(
        HarnessContext ctx, ISessionPersistence? persistence = null, string? lockDirectory = null)
    {
        var store = new SessionStore(ctx, persistence, lockDirectory);
        ctx.Provide(ServiceKey, store);
        return store;
    }

    public Session Create(string? id = null, SessionMeta? meta = null)
    {
        meta ??= new SessionMeta();
        var sessionId = id ?? Ids.NewSessionId();
        var header = new SessionHeader
        {
            Id = sessionId,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Cwd = meta.Cwd,
            ParentSession = meta.ParentSession,
            DelegationDepth = meta.DelegationDepth,
            AgentPreset = meta.AgentPreset,
        };
        var session = new Session(header);
        if (Persistence is not null) Persistence.CreateAsync(header).GetAwaiter().GetResult();
        Attach(session, created: true);
        return session;
    }

    /// <summary>Opens a persisted session: load, crash-repair an interrupted tail, attach live.</summary>
    public async Task<Session> OpenAsync(string sessionId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_live.TryGetValue(sessionId, out var existing)) return existing;
        }
        // A session with a turn in flight in another process is still being appended to.
        // Loading it here would run SessionRepair against a non-tail interruption and
        // inject synthetic end events in the middle of that turn. Refuse instead of
        // corrupting the log; the lock disappears automatically if that process dies.
        if (HasTurnInProgress(sessionId))
            throw new Kernel.HarnessException("SESSION_IN_USE",
                $"session '{sessionId}' has a turn in progress in another Blazorly process — close it or wait for the turn to finish");
        if (Persistence is null)
            throw new Kernel.HarnessException("NO_PERSISTENCE", "no persistence backend is mounted");
        var (header, events) = await Persistence.LoadAsync(sessionId, ct).ConfigureAwait(false);
        var repaired = SessionRepair.Repair(events);
        await PersistRepairSuffixAsync(sessionId, events, repaired, ct).ConfigureAwait(false);
        var session = new Session(header, repaired);
        Attach(session, created: false);
        return session;
    }

    private string TurnLockPath(string sessionId) => Path.Combine(_lockDirectory, sessionId + ".turn.lock");

    /// <summary>True while another process holds this session's in-flight-turn lock.</summary>
    private bool HasTurnInProgress(string sessionId)
    {
        try
        {
            using var probe = new FileStream(
                TurnLockPath(sessionId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>
    /// Marks a live turn for the lifetime of one process. Holding the file exclusively means
    /// another host cannot mistake this mid-turn log for a crashed tail and repair it.
    /// </summary>
    private void AcquireTurnLock(string sessionId)
    {
        lock (_gate)
        {
            if (_turnLocks.ContainsKey(sessionId)) return;
            try
            {
                _turnLocks[sessionId] = new FileStream(
                    TurnLockPath(sessionId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                throw new Kernel.HarnessException("SESSION_IN_USE",
                    $"session '{sessionId}' is already running a turn in another Blazorly process");
            }
        }
    }

    private void ReleaseTurnLock(string sessionId)
    {
        FileStream? stream = null;
        lock (_gate)
        {
            if (_turnLocks.Remove(sessionId, out var held)) stream = held;
        }
        stream?.Dispose();
    }

    private void ReleaseAllTurnLocks()
    {
        FileStream[] held;
        lock (_gate)
        {
            held = [.. _turnLocks.Values];
            _turnLocks.Clear();
        }
        foreach (var stream in held) stream.Dispose();
    }

    /// <summary>
    /// Crash-repair closes an interrupted tail with synthetic events that exist only in
    /// memory — but <see cref="Session.Append"/> numbers new events from the live log
    /// length while backends expect the stored next-seq, so an undurable suffix rejects
    /// EVERY later append. A pure tail suffix is itself appendable: make it durable now so
    /// the live log and the stored log agree again. Interior restructuring (a duplicate
    /// turn/start mid-log) cannot be expressed on the append-only seam; that case is
    /// announced and left to fail loudly per write rather than rotting silently.
    /// </summary>
    private async Task PersistRepairSuffixAsync(
        string sessionId,
        IReadOnlyList<SessionEvent> stored,
        IReadOnlyList<SessionEvent> repaired,
        CancellationToken ct)
    {
        if (Persistence is null || repaired.Count < stored.Count) return;
        for (var i = 0; i < stored.Count; i++)
        {
            if (!ReferenceEquals(repaired[i], stored[i]))
            {
                _ = _ctx.Events.EmitAsync("session/repair-not-durable",
                    new SessionRepairNotDurable(sessionId, "repair restructured the stored prefix", stored.Count, repaired.Count),
                    sessionId);
                return;
            }
        }
        if (repaired.Count == stored.Count) return;
        var suffix = repaired.Skip(stored.Count).ToList();
        for (var i = 0; i < suffix.Count; i++)
        {
            if (suffix[i].Seq != stored.Count + i)
            {
                _ = _ctx.Events.EmitAsync("session/repair-not-durable",
                    new SessionRepairNotDurable(sessionId, "repair suffix is not sequence-contiguous", stored.Count, repaired.Count),
                    sessionId);
                return;
            }
        }
        try
        {
            await Persistence.AppendAsync(sessionId, suffix, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Opening must not fail for this; the per-write observer reports every
            // subsequent append loudly instead of losing the session quietly.
            _ = _ctx.Events.EmitAsync("session/repair-not-durable",
                new SessionRepairNotDurable(sessionId, $"repair suffix write failed: {ex.GetType().Name}: {ex.Message}", stored.Count, repaired.Count),
                sessionId);
        }
    }

    public async Task<IReadOnlyList<SessionHeader>> ListPersistedAsync(CancellationToken ct = default)
        => Persistence is null ? [] : await Persistence.ListAsync(ct).ConfigureAwait(false);

    /// <summary>Session-list rows straight from persistence, with no Session instances opened.</summary>
    public Task<IReadOnlyList<PersistedSessionSummary>> ListPersistedSummariesAsync(CancellationToken ct = default)
        => Persistence is null
            ? Task.FromResult<IReadOnlyList<PersistedSessionSummary>>([])
            : Persistence.ListSummariesAsync(ct);

    private void Attach(Session session, bool created)
    {
        lock (_gate) _live[session.Id] = session;
        session.Subscribe(e =>
        {
            if (e.Type == SessionEventTypes.TurnStart) AcquireTurnLock(session.Id);
            else if (e.Type == SessionEventTypes.TurnEnd) ReleaseTurnLock(session.Id);
            if (Persistence is not null)
            {
                _ = PersistOneAsync(session, e);
            }
            _ = _ctx.Events.EmitAsync("session/event", new SessionEventNotification(session, e), session);
        });
        _ = _ctx.Events.EmitAsync(created ? "session/created" : "session/resumed", session);
    }

    /// <summary>
    /// Observed fire-and-forget write: appends stay off the hot path, but a failure is
    /// counted and announced instead of vanishing. This matters because backends reject
    /// off-sequence batches — one lost write used to desync the session permanently while
    /// the UI kept working, so hours of turns, todos, and delegation statuses lived only
    /// in RAM until the next restart wiped them.
    /// </summary>
    private async Task PersistOneAsync(Session session, SessionEvent e)
    {
        try
        {
            await Persistence!.AppendAsync(session.Id, [e]).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_gate) _persistFailures[session.Id] = _persistFailures.GetValueOrDefault(session.Id) + 1;
            _ = _ctx.Events.EmitAsync("session/persist-failed",
                new SessionPersistFailed(session.Id, e.Seq, e.Type, ex.GetType().Name, ex.Message), session);
        }
    }

    /// <summary>Sessions with at least one failed persistence write since this store attached them.</summary>
    public int PersistFailureCount(string sessionId)
    {
        lock (_gate) return _persistFailures.GetValueOrDefault(sessionId);
    }

    public Session? Get(string id)
    {
        lock (_gate) return _live.GetValueOrDefault(id);
    }

    public IReadOnlyList<Session> LiveSessions()
    {
        lock (_gate) return [.. _live.Values];
    }

    /// <summary>Removes the live copy and the persisted log. Stopped/idle sessions only; the caller guards.</summary>
    public async Task Delete(string sessionId)
    {
        lock (_gate) _live.Remove(sessionId);
        if (Persistence is not null) await Persistence.DeleteAsync(sessionId).ConfigureAwait(false);
    }

    /// <summary>Forks a session at a boundary (inclusive seq); the child log is the prefix [0..boundary].</summary>
    public Session Fork(string sourceId, int? boundary = null, string? childId = null)
    {
        Session source;
        lock (_gate)
        {
            if (!_live.TryGetValue(sourceId, out source!))
                throw new Kernel.HarnessException("SESSION_NOT_FOUND", $"session '{sourceId}' is not live");
        }
        var events = source.Events;
        var cut = boundary ?? events.Count - 1;
        if (cut < 0 || cut >= events.Count) throw new Kernel.HarnessException("INVALID_BOUNDARY", "fork boundary out of range");
        var prefix = events.Take(cut + 1).ToList();
        if (prefix.Any(e => e.Type == SessionEventTypes.TurnStart) && prefix.Count(e => e.Type == SessionEventTypes.TurnStart) > prefix.Count(e => e.Type == SessionEventTypes.TurnEnd))
            throw new Kernel.HarnessException("OPEN_TURN", "fork boundary lands inside an open turn");

        var child = new Session(new SessionHeader
        {
            Id = childId ?? Ids.NewSessionId(),
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Cwd = source.Header.Cwd,
            ParentSession = source.Id,
            DelegationDepth = source.Header.DelegationDepth + 1,
            AgentPreset = source.Header.AgentPreset,
            SeedLength = prefix.Count,
        }, prefix);
        if (Persistence is not null)
        {
            Persistence.CreateAsync(child.Header).GetAwaiter().GetResult();
            Persistence.AppendAsync(child.Id, prefix).GetAwaiter().GetResult();
        }
        Attach(child, created: true);
        return child;
    }
}

public sealed record SessionEventNotification(Session Session, SessionEvent Event);

/// <summary>Closes an interrupted log tail with synthetic outcomes so replay stays valid.</summary>
public static class SessionRepair
{
    public static IReadOnlyList<SessionEvent> Repair(IReadOnlyList<SessionEvent> events)
    {
        var repaired = new List<SessionEvent>(events);
        if (repaired.Count == 0) return repaired;

        int? openTurn = null, openStep = null;
        var pendingCalls = new List<SessionPayloads.ToolCall>();
        for (var i = 0; i < repaired.Count; i++)
        {
            var e = repaired[i];
            switch (e.Type)
            {
                case SessionEventTypes.TurnStart:
                    if (openTurn is not null)
                    {
                        var insertTime = e.Time;
                        var insertSeq = e.Seq;
                        var insertions = new List<SessionEvent>();
                        foreach (var call in pendingCalls)
                        {
                            var msg = Llm.Message.CreateToolResult(
                                call.CallId,
                                [new Llm.TextBlock("Error: duplicate turn start — tool outcome was not recorded.")],
                                isError: true);
                            insertions.Add(new SessionEvent
                            {
                                Type = SessionEventTypes.ToolResult,
                                Seq = insertSeq++,
                                Time = insertTime,
                                Data = SessionJson.ToElement(new SessionPayloads.ToolResult(call.Turn, call.Step, msg)),
                                SurfaceOp = new SurfaceOp.Append(),
                            });
                        }
                        if (openStep is not null)
                            insertions.Add(new SessionEvent
                            {
                                Type = SessionEventTypes.StepEnd, Seq = insertSeq++, Time = insertTime,
                                Data = SessionJson.ToElement(new SessionPayloads.StepEnd(openTurn.Value, openStep.Value)),
                            });
                        insertions.Add(new SessionEvent
                        {
                            Type = SessionEventTypes.TurnEnd, Seq = insertSeq++, Time = insertTime,
                            Data = SessionJson.ToElement(new SessionPayloads.TurnEnd(openTurn.Value, new TurnEndReason.Interrupted())),
                        });
                        repaired.InsertRange(i, insertions);
                        i += insertions.Count;
                        openTurn = null; openStep = null; pendingCalls.Clear();
                    }
                    openTurn = SessionEventRead.TurnOf(e);
                    openStep = null;
                    pendingCalls.Clear();
                    break;
                case SessionEventTypes.TurnEnd:
                    openTurn = null;
                    openStep = null;
                    pendingCalls.Clear();
                    break;
                case SessionEventTypes.StepStart:
                    openStep = SessionEventRead.StepOf(e);
                    pendingCalls.Clear();
                    break;
                case SessionEventTypes.StepEnd:
                    openStep = null;
                    pendingCalls.Clear();
                    break;
                case SessionEventTypes.ToolCall:
                    pendingCalls.Add(SessionEventRead.ToolCallOf(e));
                    break;
                case SessionEventTypes.ToolResult:
                {
                    var result = SessionEventRead.ToolResultOf(e);
                    var callId = result.Message.Content.OfType<Llm.ToolResultBlock>().FirstOrDefault()?.ToolCallId;
                    if (callId is not null) pendingCalls.RemoveAll(c => c.CallId == callId);
                    break;
                }
            }
        }

        if (openTurn is null) return repaired;
        var time = repaired[^1].Time;
        var seq = repaired.Count;

        foreach (var call in pendingCalls)
        {
            var message = Llm.Message.CreateToolResult(
                call.CallId,
                [new Llm.TextBlock("Error: the harness stopped before this tool call's outcome was recorded. Treat the outcome as unknown; retry if still needed.")],
                isError: true);
            repaired.Add(new SessionEvent
            {
                Type = SessionEventTypes.ToolResult,
                Seq = seq++,
                Time = time,
                Data = SessionJson.ToElement(new SessionPayloads.ToolResult(call.Turn, call.Step, message,
                    new SessionPayloads.ToolErrorInfo("ToolOutcomeUnknownError", "TOOL_OUTCOME_UNKNOWN"))),
                SurfaceOp = new SurfaceOp.Append(),
                SourceEventSeqs = [FindCallSeq(events, call.CallId)],
            });
        }
        if (openStep is not null)
        {
            repaired.Add(new SessionEvent
            {
                Type = SessionEventTypes.StepEnd,
                Seq = seq++,
                Time = time,
                Data = SessionJson.ToElement(new SessionPayloads.StepEnd(openTurn.Value, openStep.Value)),
            });
        }
        repaired.Add(new SessionEvent
        {
            Type = SessionEventTypes.TurnEnd,
            Seq = seq++,
            Time = time,
            Data = SessionJson.ToElement(new SessionPayloads.TurnEnd(openTurn.Value, new TurnEndReason.Interrupted())),
        });
        return repaired;
    }

    private static int FindCallSeq(IReadOnlyList<SessionEvent> events, string callId)
    {
        for (var i = 0; i < events.Count; i++)
        {
            if (events[i].Type == SessionEventTypes.ToolCall && SessionEventRead.ToolCallOf(events[i]).CallId == callId)
                return events[i].Seq;
        }
        return 0;
    }
}
