using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Subagents;

public sealed record SubagentRequest(
    string Prompt,
    string? Description = null,
    string? Provider = null,
    string? Model = null,
    string? Persona = null,
    Action<Agent.Agent>? Setup = null,
    bool Continuable = false,
    bool Fork = false,
    JsonSchema.Schema? OutputSchema = null,
    string? Role = null);

public sealed record SubagentResult(
    string SessionId,
    string Summary,
    string FinishKind,
    JsonElement? Structured = null,
    string? Diagnostic = null);

/// <summary>
/// ctx.subagents — the delegation seam. The in-process provider spawns a child agent with its
/// own session (lineage stamped, depth-capped), drains it to idle, and returns its final
/// assistant text. Child sessions are ordinary sessions: they persist, compact, and render.
/// Continuable children additionally carry a log-only descriptor and accept later deliveries:
/// a message for a child that is no longer live cold-resumes it from the persisted session
/// (dsh packages/subagent continuation), authorized for the resuming parent only. A child can
/// also be forked from the parent's log prefix (the fork backend) and asked for schema-validated
/// structured output (safe diagnostic on failure).
/// </summary>
public sealed class SubagentService
{
    /// <summary>Optional portfolio resolver for a role with no explicit route override.</summary>
    public Func<string, (string? Provider, string? Model)>? RouteForRole { get; set; }
    public const string ServiceKey = "subagents";
    /// <summary>Delegation is one level deep: children work, they never delegate. A deeper
    /// tree is how a session fans out into reviewer-of-reviewer loops nobody can stop.</summary>
    public const int MaxDelegationDepth = 1;
    /// <summary>Hard tool-call ceiling for one delegated child instance. Past it the child
    /// must stop and hand its summary back; the lead can cold-resume it (a fresh instance
    /// with a fresh budget) if the work genuinely needs more.</summary>
    public const int DefaultMaxChildToolCalls = 100;
    /// <summary>Delegation-panel status hiding a row: the child ran, the user dismissed it.</summary>
    public const string StatusDismissed = "dismissed";
    /// <summary>Delivery outcome when the wait timed out: the message stays queued in the child.</summary>
    public const string FinishKindQueued = "queued";

    private readonly HarnessContext _ctx;
    private readonly List<(string Parent, Agent.Agent Child)> _children = new();
    private readonly List<Action<Agent.Agent>> _continuableSetups = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _deliveries = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<object, int> _childToolCalls = new();
    private readonly object _gate = new();

    public SubagentService(HarnessContext ctx)
    {
        _ctx = ctx;
        if (ctx.TryGet<ToolRuntime>(ToolRuntime.ServiceKey) is { } tools)
            tools.AddGuard(ChildToolBudgetGuard);
    }

    /// <summary>Tool-call budget for delegated children; lead sessions are never counted.</summary>
    public int MaxChildToolCalls { get; set; } = DefaultMaxChildToolCalls;

    /// <summary>Tools a delegated child never sees: every delegation surface. Children
    /// execute; coordinating, reviewing, and re-delegating stay with the lead.</summary>
    public static IReadOnlySet<string> DelegationToolNames { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "subagent", "team", "team_task",
        "spawn_teammate", "send_message", "list_agents", "wait_agent", "interrupt_agent",
        "team_task_create", "team_task_list", "team_task_update",
        "subagent_start", "subagent_send", "subagent_list", "subagent_interrupt",
        "swarm", "workflow", "ralph", "review",
    };

    /// <summary>Lead/interactive-only tools hidden from delegated children: no human UI,
    /// no session-wide continuation goals/schedules, and no redundant shell/history surfaces.</summary>
    public static IReadOnlySet<string> ChildDeniedToolNames { get; } = new HashSet<string>(
        DelegationToolNames.Concat([
            "ask_user_question", "exit_plan_mode",
            "goal", "create_goal", "get_goal", "update_goal",
            "schedule", "schedule_create", "schedule_list", "schedule_delete",
            "session_history", "session_search", "session_trace", "session_event_read", "session_event_search", "session_event_trace",
            "terminal", "terminal_open", "terminal_list", "terminal_read", "terminal_send", "terminal_signal", "terminal_close",
        ]),
        StringComparer.Ordinal);

    private string? ChildToolBudgetGuard(ToolExecutionInput exec)
    {
        if (exec.Agent is not { } agent || agent.Session.Header.ParentSession is null) return null;
        if (exec.Name == "report") return null; // always able to hand back, even over budget
        var count = _childToolCalls.AddOrUpdate(agent.ScopeKey, 1, static (_, c) => c + 1);
        return count > MaxChildToolCalls
            ? $"delegated child tool budget of {MaxChildToolCalls} calls is exhausted — stop working and return your summary to the lead"
            : null;
    }

    /// <summary>
    /// User-stop for a whole delegation tree: cancels the session's agent and every live
    /// descendant (deepest first), so stopping a chat stops its workers instead of
    /// leaving them running in the background. Returns how many agents were cancelled.
    /// </summary>
    public int CancelTree(string rootSessionId)
    {
        if (_ctx.TryGet<AgentRuntime>(AgentRuntime.ServiceKey) is not { } agents) return 0;
        var live = agents.LiveAgents();
        var tree = new List<Agent.Agent>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { rootSessionId };
        if (live.FirstOrDefault(a => a.Id == rootSessionId) is { } root) tree.Add(root);
        var frontier = new List<string> { rootSessionId };
        while (frontier.Count > 0)
        {
            var next = new List<string>();
            foreach (var agent in live)
            {
                if (agent.Session.Header.ParentSession is { } parent && frontier.Contains(parent) && seen.Add(agent.Id))
                {
                    tree.Add(agent);
                    next.Add(agent.Id);
                }
            }
            frontier = next;
        }
        foreach (var agent in tree.OrderByDescending(a => a.Session.Header.DelegationDepth))
            agent.Cancel(AgentCancelCause.User());
        return tree.Count;
    }

    public static SubagentService Mount(HarnessContext ctx)
    {
        var service = new SubagentService(ctx);
        ctx.Provide(ServiceKey, service);
        return service;
    }

    /// <summary>
    /// Process-local setups re-run when a continuable child is cold-resumed (compositions
    /// re-register at boot, so scoped tools like the team report channel survive the resume).
    /// </summary>
    public void RegisterContinuableSetup(Action<Agent.Agent> setup)
    {
        lock (_gate) _continuableSetups.Add(setup);
    }

    public IReadOnlyList<SessionHeader> ChildrenOf(string parentSessionId)
    {
        lock (_gate) return [.. _children
            .Where(c => c.Parent == parentSessionId)
            .Select(c => c.Child.Session.Header)
            .OrderBy(h => h.CreatedAt)
            .ThenBy(h => h.Id, StringComparer.Ordinal)];
    }

    /// <summary>Live children merged with persisted ones in ascending creation order, so lineage survives restarts.</summary>
    public async Task<IReadOnlyList<SessionHeader>> ChildrenOfAsync(string parentSessionId, CancellationToken ct = default)
    {
        var merged = new Dictionary<string, SessionHeader>(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var (parent, child) in _children)
                if (parent == parentSessionId)
                    merged.TryAdd(child.Session.Header.Id, child.Session.Header);
        }
        foreach (var header in await _ctx.Get<SessionStore>("sessions").ListPersistedAsync(ct).ConfigureAwait(false))
            if (string.Equals(header.ParentSession, parentSessionId, StringComparison.Ordinal))
                merged.TryAdd(header.Id, header);
        return [.. merged.Values.OrderBy(h => h.CreatedAt).ThenBy(h => h.Id, StringComparer.Ordinal)];
    }

    public Agent.Agent? GetChild(string sessionId)
    {
        lock (_gate) return _children.FirstOrDefault(c => c.Child.Id == sessionId).Child;
    }

    public async Task<SubagentResult> SpawnAsync(Agent.Agent parent, SubagentRequest request, CancellationToken ct)
    {
        var child = StartChild(parent, request, out var childSession);
        _ = _ctx.Events.EmitAsync("subagent/started", new { parentSessionId = parent.Session.Id, childSessionId = childSession.Id }, parent);
        RecordStatus(parent.Session, childSession.Id, request.Description, "running");

        var prompt = $"{SystemPromptOf(request)}\n\nTask: {request.Prompt}" + SchemaInstruction(request.OutputSchema);
        await DeliverAsync(child, Message.CreateUserText(prompt), ct).ConfigureAwait(false);
        await FlushChildAsync(childSession.Id, ct).ConfigureAwait(false);

        var (summary, finishKind) = LastAssistantOutput(childSession);
        RecordStatus(parent.Session, childSession.Id, request.Description, StatusOf(finishKind), summary);
        var (structured, diagnostic) = EvaluateStructured(request.OutputSchema, summary);
        _ = _ctx.Events.EmitAsync("subagent/finished", new { childSessionId = childSession.Id, finishKind }, parent);
        return new SubagentResult(childSession.Id, summary, finishKind, structured, diagnostic);
    }

    /// <summary>Background start: the child runs its first turn autonomously; read progress via list/status.</summary>
    public SubagentResult SpawnBackgroundAsync(Agent.Agent parent, SubagentRequest request)
    {
        var child = StartChild(parent, request, out var childSession);
        _ = _ctx.Events.EmitAsync("subagent/started", new { parentSessionId = parent.Session.Id, childSessionId = childSession.Id }, parent);
        RecordStatus(parent.Session, childSession.Id, request.Description, "running");

        var prompt = $"{SystemPromptOf(request)}\n\nTask: {request.Prompt}" + SchemaInstruction(request.OutputSchema);
        child.Followup(Message.CreateUserText(prompt));
        _ = Task.Run(async () =>
        {
            try
            {
                await child.WhenIdleAsync().ConfigureAwait(false);
                await FlushChildAsync(childSession.Id, CancellationToken.None).ConfigureAwait(false);
                var (summary, finishKind) = LastAssistantOutput(childSession);
                RecordStatus(parent.Session, childSession.Id, request.Description, StatusOf(finishKind), summary);
                _ = _ctx.Events.EmitAsync("subagent/finished", new { childSessionId = childSession.Id, finishKind }, parent);
            }
            catch (Exception ex)
            {
                // The monitor is the only writer of the finished row: an unobserved throw
                // here used to leave "running" in the parent panel forever with no signal.
                RecordStatus(parent.Session, childSession.Id, request.Description, "error",
                    $"subagent monitor failed: {ex.GetType().Name}: {ex.Message}");
                _ = _ctx.Events.EmitAsync("subagent/failed", new { childSessionId = childSession.Id, error = ex.Message }, parent);
            }
        });

        return new SubagentResult(childSession.Id, "", "running");
    }

    /// <summary>
    /// Heals stale "running" delegation rows. A child that reached a turn boundary after its
    /// running-status was recorded — but whose completion was never recorded because the
    /// monitor died with a restart, the parent turn was abandoned mid-await, or the monitor
    /// threw — gets its settled outcome recorded now, so the parent panel stops claiming
    /// work that finished hours ago and the result lands where the parent can see it.
    /// Live-running children are never touched; missing or unreadable children are left
    /// alone rather than inventing an outcome; children with no turn boundary since the
    /// status stay running. Returns the number of rows healed.
    /// </summary>
    public async Task<int> ReconcileAsync(string parentSessionId, CancellationToken ct = default)
    {
        var sessions = _ctx.Get<SessionStore>("sessions");
        var parent = sessions.Get(parentSessionId);
        if (parent is null) return 0;
        var running = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var e in parent.Events)
        {
            if (e.Type != SessionEventTypes.SubagentStatus) continue;
            SessionPayloads.SubagentStatusPayload payload;
            try
            {
                payload = SessionEventRead.SubagentStatusOf(e);
            }
            catch (JsonException)
            {
                continue;
            }
            if (payload.Status == "running") running[payload.ChildSessionId] = e.Time;
            else running.Remove(payload.ChildSessionId);
        }
        if (running.Count == 0) return 0;
        var agents = _ctx.TryGet<AgentRuntime>("agents");
        var healed = 0;
        foreach (var (childId, statusTime) in running)
        {
            // Genuinely at work: the live driver will record the outcome itself.
            if (agents?.Get(childId) is { Status: AgentStatus.Running }) continue;
            Session child;
            try
            {
                child = sessions.Get(childId) ?? await sessions.OpenAsync(childId, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                continue;
            }
            if (!SettledAfter(child, statusTime)) continue;
            var (summary, finishKind) = LastAssistantOutput(child);
            RecordStatus(parent, childId, null, StatusOf(finishKind), summary);
            _ = _ctx.Events.EmitAsync("subagent/reconciled",
                new { parentSessionId, childSessionId = childId, finishKind }, parent);
            healed++;
        }
        return healed;
    }

    /// <summary>
    /// Whether the child closed a turn at or after the running-status was recorded. The
    /// time gate matters because forked children inherit the parent's older turn/ends in
    /// their seed — only a boundary newer than the delegation counts as its outcome.
    /// </summary>
    private static bool SettledAfter(Session child, long statusTime)
    {
        foreach (var e in child.Events)
        {
            if (e.Type == SessionEventTypes.TurnEnd && e.Time >= statusTime) return true;
        }
        return false;
    }

    /// <summary>
    /// Continuation: delivers another instruction to a child as its next turn. A live child
    /// queues it; a settled continuable child is cold-resumed from its persisted session
    /// (authorized for the exact resuming parent); one-shot children refuse. Deliveries to
    /// the same child serialize on a per-child gate, so parallel callers (team sends to
    /// different teammates, swarm steering) run concurrently without interleaving one child.
    /// A wait cancelled by the tool timeout (but not by a parent abort) is data, not failure:
    /// the message stays queued in the child, so this returns a <c>queued</c> outcome naming
    /// the child's state instead of throwing — the caller polls <c>subagent_list</c> rather
    /// than re-sending into the queue. A parent abort still throws.
    /// </summary>
    public async Task<SubagentResult> ContinueAsync(
        Agent.Agent parent, string childSessionId, string prompt, CancellationToken ct, CancellationToken abortSignal = default)
    {
        var gate = _deliveries.GetOrAdd(childSessionId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var live = GetChild(childSessionId);
            if (live is not null)
            {
                var message = Message.CreateUserText(prompt);
                try
                {
                    await DeliverAsync(live, message, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!abortSignal.IsCancellationRequested)
                {
                    // The wait timed out but the delivery stands: the message is in the child's
                    // inbox and will run. Re-mark running so the panel timestamp is honest and
                    // the reconcile healer can settle the row once the child drains.
                    RecordStatus(parent.Session, childSessionId, null, "running");
                    return new SubagentResult(childSessionId, QueuedNote(live, message), FinishKindQueued);
                }
                await FlushChildAsync(childSessionId, ct).ConfigureAwait(false);
                var (summary, finishKind) = LastAssistantOutput(live.Session);
                RecordStatus(parent.Session, childSessionId, null, StatusOf(finishKind), summary);
                return new SubagentResult(childSessionId, summary, finishKind);
            }
            return await ColdResumeAsync(parent, childSessionId, prompt, ct, abortSignal).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static string QueuedNote(Agent.Agent child, Message message)
    {
        var position = child.Inbox.NextTurn.ToList().FindIndex(m => m.Id == message.Id);
        if (position < 0 && child.Status == AgentStatus.Running)
            return "the child already claimed your message and is running it now; the wait just timed out. "
                + "Do not resend — poll subagent (action: \"list\") for its reply.";
        var queued = position >= 0 ? $"queued at position {position + 1} of {child.Inbox.NextTurn.Count}" : "queued";
        var state = child.Status == AgentStatus.Running ? "still running its current turn" : "idle and will pick it up next";
        return $"the child is {state}; your message is {queued} and will run in turn order. "
            + "Do not resend — poll subagent (action: \"list\") for its reply.";
    }

    private async Task<SubagentResult> ColdResumeAsync(Agent.Agent parent, string childSessionId, string prompt, CancellationToken ct, CancellationToken abortSignal = default)
    {
        var sessions = _ctx.Get<SessionStore>("sessions");
        Session childSession;
        try
        {
            childSession = await sessions.OpenAsync(childSessionId, ct).ConfigureAwait(false);
        }
        catch (Kernel.HarnessException ex)
        {
            throw new Kernel.HarnessException("SUBAGENT_NOT_FOUND", $"no live or persisted subagent '{childSessionId}'", ex);
        }

        if (!string.Equals(childSession.Header.ParentSession, parent.Id, StringComparison.Ordinal))
            throw new Kernel.HarnessException("SUBAGENT_NOT_RESUMABLE", $"subagent '{childSessionId}' belongs to a different parent");
        if (childSession.Header.DelegationDepth > MaxDelegationDepth)
            throw new Kernel.HarnessException("SUBAGENT_NOT_RESUMABLE", $"subagent '{childSessionId}' exceeds the delegation depth cap");

        var descriptor = FoldDescriptor(childSession);
        if (descriptor is null || descriptor.Mode != SessionPayloads.SubagentModeContinuable)
            throw new Kernel.HarnessException(
                "SUBAGENT_NOT_RESUMABLE",
                $"subagent '{childSessionId}' has no continuable continuation state and cannot be resumed; do not retry this delivery");

        var child = ConstructChild(parent, childSession, descriptor, runSetups: true);
        _ctx.Get<AgentRuntime>("agents").Publish(child);
        lock (_gate) _children.Add((childSession.Header.ParentSession!, child));
        _ = _ctx.Events.EmitAsync("subagent/resumed", new { parentSessionId = parent.Id, childSessionId }, parent);
        RecordStatus(parent.Session, childSessionId, descriptor.Persona, "running");

        var message = Message.CreateUserText(prompt);
        try
        {
            await DeliverAsync(child, message, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!abortSignal.IsCancellationRequested)
        {
            // Same queued honesty as the live path: the resumed child is running the delivery.
            return new SubagentResult(childSessionId, QueuedNote(child, message), FinishKindQueued);
        }
        await FlushChildAsync(childSessionId, ct).ConfigureAwait(false);

        var (summary, finishKind) = LastAssistantOutput(childSession);
        RecordStatus(parent.Session, childSessionId, null, StatusOf(finishKind), summary);
        return new SubagentResult(childSessionId, summary, finishKind);
    }

    /// <summary>
    /// Forks the parent at its last settled turn boundary (dsh fork-in-process): the child
    /// seed is the parent's log through the newest turn/end, never a partially open turn.
    /// </summary>
    private static Session ForkParentSession(Session parentSession, SessionStore sessions)
    {
        var lastTurnEnd = parentSession.LatestTurnEndSeq();
        if (lastTurnEnd is null)
            throw new Kernel.HarnessException("INVALID_FORK", "fork requires a parent with at least one settled turn");
        return sessions.Fork(parentSession.Id, lastTurnEnd);
    }

    private Agent.Agent StartChild(Agent.Agent parent, SubagentRequest request, out Session childSession)
    {
        var parentSession = parent.Session;
        if (parentSession.Header.DelegationDepth >= MaxDelegationDepth)
        {
            throw new Kernel.HarnessException("DELEGATION_DEPTH", $"delegation depth cap of {MaxDelegationDepth} reached");
        }

        var sessions = _ctx.Get<SessionStore>("sessions");
        childSession = request.Fork
            ? ForkParentSession(parentSession, sessions)
            : sessions.Create(
                // Random suffix, never a process-local counter: the store is durable
                // across restarts, so sequential ids collide with yesterday's children.
                id: $"session-sub-{Ids.New()}",
                meta: new SessionMeta(
                    Cwd: parentSession.Header.Cwd,
                    ParentSession: parentSession.Id,
                    DelegationDepth: parentSession.Header.DelegationDepth + 1));

        var requestedProvider = NonEmpty(request.Provider);
        var requestedModel = NonEmpty(request.Model);
        if (requestedProvider is null && requestedModel is null && request.Role is { Length: > 0 } role
            && RouteForRole?.Invoke(role) is { } portfolio
            && NonEmpty(portfolio.Provider) is { } portfolioProvider
            && NonEmpty(portfolio.Model) is { } portfolioModel)
        {
            requestedProvider = portfolioProvider;
            requestedModel = portfolioModel;
        }
        var descriptor = new SessionPayloads.SubagentDescriptorPayload(
            Mode: SessionPayloads.SubagentModeContinuable,
            // Empty-string overrides are "no override": models routinely emit
            // "provider": "" for optional fields, and "" is not null — a child born
            // with it dies instantly with NO_ADAPTER on every delivery.
            Provider: requestedProvider ?? parent.Options.Provider,
            Model: requestedModel ?? parent.Options.Model,
            Persona: request.Persona);
        // The descriptor also carries the route override, so it must reach ConstructChild
        // for foreground spawns too — it is only *persisted* for continuable children.
        var child = ConstructChild(parent, childSession, descriptor, runSetups: false);

        request.Setup?.Invoke(child);
        _ctx.Get<AgentRuntime>("agents").Publish(child);
        lock (_gate) _children.Add((childSession.Header.ParentSession!, child));
        if (request.Continuable)
        {
            // Log-only continuation state: never enters model history, survives compaction.
            childSession.Append(SessionEventTypes.SubagentDescriptor, descriptor, new Session.AppendOptions(Ignorable: true));
        }
        return child;
    }

    private string SystemPromptOf(SubagentRequest request)
        => request.Persona is { Length: > 0 }
            ? $"You are a delegated subagent. {request.Persona}"
            : "You are a delegated subagent: complete the task you are given autonomously, then stop.";

    /// <summary>Maps a child's turn outcome onto the delegations-panel status vocabulary.</summary>
    public static string StatusOf(string finishKind) => finishKind switch
    {
        "completed" => "finished",
        "error" => "error",
        "aborted" => "aborted",
        _ => "finished",
    };

    /// <summary>Maps a settled turn's end reason onto the finish-kind vocabulary used above.</summary>
    public static string FinishKindOf(TurnEndReason reason) => reason switch
    {
        TurnEndReason.Aborted => "aborted",
        // An interrupt landing mid-request surfaces as a cancelled request, not a
        // model failure: the panel should read "aborted", not "error".
        TurnEndReason.Error error when error.Code == LlmErrorCodes.Aborted => "aborted",
        TurnEndReason.Error => "error",
        TurnEndReason.MaxTokens => "max-tokens",
        _ => "completed",
    };

    /// <summary>
    /// Durable progress for the parent chat's delegations panel: log-only (never model-visible),
    /// latest per child wins in the UI fold, survives restarts and compaction.
    /// Terminal rows dedup against the latest row for the child: the background monitor and
    /// the reconcile healer race after an interrupt, and the duplicate carried no signal.
    /// Running rows always append — their timestamp is the reconcile gate, and a re-delivery
    /// must move it past the turn boundary the child is about to close.
    /// </summary>
    private void RecordStatus(Session parentSession, string childSessionId, string? description, string status, string? summary = null)
    {
        if (status != "running")
        {
            var latest = parentSession.LatestSubagentStatus(childSessionId);
            if (latest is not null
                && latest.Status == status
                && latest.Summary == summary
                && (description is null || latest.Description == description))
                return;
        }
        parentSession.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload(childSessionId, description, status, summary));
    }

    /// <summary>
    /// Hides one delegation row from the parent chat's agents panel (the per-row dismiss
    /// button). The child's session is untouched — this only folds the row away.
    /// </summary>
    public void DismissDelegation(string parentSessionId, string childSessionId)
    {
        var parent = _ctx.Get<SessionStore>("sessions").Get(parentSessionId)
            ?? throw new Kernel.HarnessException("SESSION_NOT_FOUND", $"no session '{parentSessionId}'");
        RecordStatus(parent, childSessionId, null, StatusDismissed);
    }

    /// <summary>
    /// Hides every settled delegation row (finished, error, aborted) from the parent chat's
    /// agents panel — the Clear completed action. Running rows stay so live work stays visible.
    /// Returns the number of rows dismissed.
    /// </summary>
    public int DismissSettledDelegations(string parentSessionId)
        => DismissDelegations(parentSessionId, includeRunning: false);

    /// <summary>
    /// Hides every visible delegation row (both running and settled) from the parent chat's
    /// agents panel — the Clear all action. Child sessions stay untouched; a still-running
    /// child reappears if it later reports a new status. Returns the number of rows dismissed.
    /// </summary>
    public int DismissAllDelegations(string parentSessionId)
        => DismissDelegations(parentSessionId, includeRunning: true);

    private int DismissDelegations(string parentSessionId, bool includeRunning)
    {
        var parent = _ctx.Get<SessionStore>("sessions").Get(parentSessionId)
            ?? throw new Kernel.HarnessException("SESSION_NOT_FOUND", $"no session '{parentSessionId}'");
        var latest = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in parent.Events)
        {
            if (e.Type != SessionEventTypes.SubagentStatus) continue;
            SessionPayloads.SubagentStatusPayload payload;
            try
            {
                payload = SessionEventRead.SubagentStatusOf(e);
            }
            catch (JsonException)
            {
                continue;
            }
            latest[payload.ChildSessionId] = payload.Status;
        }
        var dismissed = 0;
        foreach (var (childId, status) in latest)
        {
            if (status == StatusDismissed) continue;
            if (!includeRunning && status == "running") continue;
            RecordStatus(parent, childId, null, StatusDismissed);
            dismissed++;
        }
        return dismissed;
    }

    private static string SchemaInstruction(JsonSchema.Schema? schema)
        => schema is null
            ? ""
            : "\n\nEnd your final message with a single JSON value — no prose around it — matching this JSON schema exactly:\n"
                + schema.ToJson();

    /// <summary>Safe structured-output evaluation: never throws, reports a diagnostic instead.</summary>
    private static (JsonElement? Structured, string? Diagnostic) EvaluateStructured(JsonSchema.Schema? schema, string summary)
    {
        if (schema is null) return (null, null);
        var text = summary.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBreak = text.IndexOf('\n');
            if (firstBreak > 0) text = text[(firstBreak + 1)..];
            if (text.TrimEnd().EndsWith("```", StringComparison.Ordinal)) text = text.TrimEnd()[..^3];
            text = text.Trim();
        }
        JsonElement parsed;
        try
        {
            parsed = JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException ex)
        {
            return (null, $"structured output did not parse as JSON: {ex.Message}");
        }
        var error = JsonSchema.Validate(parsed, schema);
        return error is null ? (parsed, null) : (null, $"structured output did not match the schema: {error}");
    }

    /// <summary>Folds the child's own descriptor (after the fork seed; the newest wins).</summary>
    private static SessionPayloads.SubagentDescriptorPayload? FoldDescriptor(Session childSession)
    {
        var events = childSession.Events;
        for (var i = events.Count - 1; i >= childSession.Header.SeedLength; i--)
        {
            if (events[i].Type != SessionEventTypes.SubagentDescriptor) continue;
            return SessionEventRead.SubagentDescriptorOf(events[i]);
        }
        return null;
    }

    private static string? NonEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;

    private Agent.Agent ConstructChild(Agent.Agent parent, Session childSession, SessionPayloads.SubagentDescriptorPayload? descriptor, bool runSetups)
    {
        var childProvider = NonEmpty(descriptor?.Provider) ?? parent.Options.Provider;
        var childModel = NonEmpty(descriptor?.Model) ?? parent.Options.Model;
        var inheritEffort = string.Equals(childProvider, parent.Options.Provider, StringComparison.Ordinal)
            && string.Equals(childModel, parent.Options.Model, StringComparison.Ordinal);
        var child = new Agent.Agent(
            _ctx,
            _ctx.Get<LlmRuntime>("llm"),
            _ctx.Get<ToolRuntime>("tools"),
            _ctx.Get<Core.SystemPrompt.SystemPromptService>("systemPrompt"),
            childSession,
            new AgentOptions(
                // A persisted descriptor can already carry "" (written before this
                // guard existed); inheriting the parent's route is the only sane read.
                childProvider,
                childModel,
                parent.Options.MaxTokens,
                inheritEffort ? parent.Options.ReasoningEffort : null));
        child.RetryLimit = parent.RetryLimit;
        child.Driver.MaxParallelToolCalls = parent.Driver.MaxParallelToolCalls;
        if (childSession.Header.DelegationDepth > 0)
        {
            // Hide delegation and lead/interactive-only tools from the child (its own scoped tools,
            // like the team report channel, ride on top and stay available).
            var tools = _ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
            child.Ctx.Effect(tools.Restrict(child.ScopeKey, deny: ChildDeniedToolNames).Dispose);
        }
        if (runSetups)
        {
            Action<Agent.Agent>[] setups;
            lock (_gate) setups = [.. _continuableSetups];
            foreach (var setup in setups) setup(child);
        }
        return child;
    }

    /// <summary>
    /// One FIFO next-turn delivery with durable settle gating: the child's own
    /// <c>user/message</c> claim, then the <c>turn/end</c> after it, then quiescence. Gating
    /// on the durable claim is what makes queued deliveries settle even when the child was
    /// busy with an earlier turn.
    /// </summary>
    private static async Task DeliverAsync(Agent.Agent child, Message message, CancellationToken ct)
    {
        var claimed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messageSeq = (int?)null;
        using var subscription = child.Session.Subscribe(@event =>
        {
            if (@event.Type == SessionEventTypes.UserMessage && messageSeq is null && MessageIdOf(@event) == message.Id)
            {
                messageSeq = @event.Seq;
                claimed.TrySetResult(@event.Seq);
            }
            else if (@event.Type == SessionEventTypes.TurnEnd && messageSeq is { } seq && @event.Seq > seq)
            {
                ended.TrySetResult();
            }
        });
        child.Followup(message);
        var claimSeq = await claimed.Task.WaitAsync(ct).ConfigureAwait(false);
        await ended.Task.WaitAsync(ct).ConfigureAwait(false);
        // Bounded like the gates above: further queued turns must not stretch this delivery's
        // wait past the caller's timeout — the wait cancels, the queued work still runs.
        await child.WhenIdleAsync().WaitAsync(ct).ConfigureAwait(false);
    }

    private static string? MessageIdOf(SessionEvent @event)
    {
        try
        {
            return SessionEventRead.MessageOf(@event).Id;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task FlushChildAsync(string sessionId, CancellationToken ct)
    {
        await FlushAsync(sessionId, ct).ConfigureAwait(false);
    }

    /// <summary>Persists a child session now; callers that read results after background joins use this.</summary>
    public Task FlushAsync(string sessionId, CancellationToken ct = default)
    {
        var persistence = _ctx.Get<SessionStore>("sessions").Persistence;
        return persistence is null ? Task.CompletedTask : persistence.FlushAsync(sessionId, ct);
    }

    /// <summary>The child's final assistant text and turn outcome, for callers joining background children.</summary>
    public static (string Summary, string FinishKind) LatestOutput(Session session) => LastAssistantOutput(session);

    private static (string Summary, string FinishKind) LastAssistantOutput(Session session)
    {
        string finishKind = "completed";
        string? errorMessage = null;
        foreach (var e in session.Events)
        {
            if (e.Type != SessionEventTypes.TurnEnd) continue;
            var reason = SessionEventRead.TurnEndReasonOf(e);
            if (reason is TurnEndReason.Error failure) errorMessage = failure.Message;
            finishKind = FinishKindOf(reason);
        }
        for (var i = session.Events.Count - 1; i >= 0; i--)
        {
            var e = session.Events[i];
            if (e.Type != SessionEventTypes.AssistantMessage) continue;
            var payload = SessionEventRead.AssistantMessageOf(e);
            var text = string.Join("\n", payload.Message.Content.OfType<TextBlock>().Select(b => b.Text)).Trim();
            if (text.Length > 0) return (text, finishKind);
        }
        // Surface the failure reason: "no final message" told the lead nothing, so it
        // kept re-sending work to a child that could never run.
        return (errorMessage is { Length: > 0 }
            ? $"(the subagent failed: {errorMessage})"
            : "(the subagent produced no final message)", finishKind);
    }
}
