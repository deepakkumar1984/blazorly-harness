using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Subagents;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

// ---- durable team state: records folded from the lead session's log ----

public sealed record TeamMember(string SessionId, string Label, string Status /*active|idle*/);

public sealed record TeamTask(string Id, string Title, string Status /*open|in_progress|done*/, string? Assignee);

public sealed record TeamMessage(string Id, string From, string To, string Body);

public static class TeamMemberStatus
{
    public const string Active = "active";
    public const string Idle = "idle";
}

public static class TeamTaskStatus
{
    public const string Open = "open";
    public const string InProgress = "in_progress";
    public const string Done = "done";

    public static readonly IReadOnlyList<string> All = [Open, InProgress, Done];
}

/// <summary>Shared schema fragments for team records as they serialize into tool outputs.</summary>
internal static class TeamSchemas
{
    public static JsonSchema.Schema Task { get; } = new()
    {
        Type = "object",
        Properties = new Dictionary<string, JsonSchema.Schema>
        {
            ["id"] = JsonSchema.String(),
            ["title"] = JsonSchema.String(),
            ["status"] = JsonSchema.String(values: [.. TeamTaskStatus.All.Select(s => JsonSerializer.SerializeToElement(s))]),
            ["assignee"] = JsonSchema.String(),
        },
        Required = ["id", "title", "status"],
        AdditionalProperties = false,
    };

    public static JsonSchema.Schema TaskArray { get; } = JsonSchema.Array(Task);
}

internal static class DelegationGuards
{
    public static Agent RequireAgent(ToolRunContext exec)
        => exec.Agent ?? throw new ToolException("NO_AGENT", "this tool requires an owning agent");
}

/// <summary>
/// ctx.agentTeams — durable team state lives in the LEAD session's log. Spawns teammates through
/// the subagent seam, each with a scoped report tool routing summaries back into the lead's inbox.
/// Concurrency: sends to different teammates run in parallel (issue several send_message calls in
/// one batch); deliveries to the same teammate serialize on the subagent seam's per-child gate.
/// </summary>
public sealed class TeamService
{
    public const string ServiceKey = "agentTeams";

    /// <summary>Serialized camelCase into team events: the team id plus exactly one state record.</summary>
    private sealed record TeamEventPayload(string TeamId, TeamMember? Member = null, TeamTask? Task = null, TeamMessage? Message = null);

    private readonly HarnessContext _ctx;
    private readonly SubagentService _subagents;
    private int _taskCounter;
    private int _messageCounter;

    public TeamService(HarnessContext ctx, SubagentService subagents)
    {
        _ctx = ctx;
        _subagents = subagents;
        // Re-installs the scoped report channel when a teammate is cold-resumed (the
        // resumed agent has a fresh scope). Roster-guarded: only rostered children of
        // live lead sessions get the tool; the one-time roster append stays in Setup.
        _subagents.RegisterContinuableSetup(child =>
        {
            var leadId = child.Session.Header.ParentSession;
            if (leadId is null) return;
            var lead = _ctx.Get<SessionStore>(SessionStore.ServiceKey).Get(leadId);
            if (lead is null || !Roster(lead).Any(m => m.SessionId == child.Id)) return;
            var tools = child.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
            child.Ctx.Effect(tools.RegisterScoped(child.ScopeKey, new ReportTool(this, leadId, child.Id)).Dispose);
        });
    }

    public static TeamService Mount(HarnessContext ctx)
    {
        var existing = ctx.TryGet<TeamService>(ServiceKey);
        if (existing is not null) return existing;
        var service = new TeamService(ctx, ctx.TryGet<SubagentService>(SubagentService.ServiceKey) ?? SubagentService.Mount(ctx));
        ctx.Provide(ServiceKey, service);
        return service;
    }

    // ---- durable appends (the lead session log is the source of truth) ----

    public SessionEvent AppendMember(Session session, string teamId, TeamMember member)
        => session.Append(SessionEventTypes.TeamMember, new TeamEventPayload(teamId, Member: member));

    public SessionEvent AppendTask(Session session, string teamId, TeamTask task)
        => session.Append(SessionEventTypes.TeamTask, new TeamEventPayload(teamId, Task: task));

    public SessionEvent AppendQueued(Session session, string teamId, TeamMessage message)
        => session.Append(SessionEventTypes.TeamMessageQueued, new TeamEventPayload(teamId, Message: message));

    public SessionEvent AppendDelivered(Session session, string teamId, TeamMessage message)
        => session.Append(SessionEventTypes.TeamMessageDelivered, new TeamEventPayload(teamId, Message: message));

    // ---- folds (latest per id wins; custom event types, never model-visible) ----

    public static IReadOnlyList<TeamMember> Roster(Session session)
    {
        var byId = new Dictionary<string, TeamMember>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var e in session.Events)
        {
            if (e.Type != SessionEventTypes.TeamMember) continue;
            var member = SessionJson.FromElement<TeamEventPayload>(e.Data).Member;
            if (member is null) continue;
            if (byId.TryAdd(member.SessionId, member)) order.Add(member.SessionId);
            else byId[member.SessionId] = member;
        }
        return [.. order.Select(id => byId[id])];
    }

    public static IReadOnlyList<TeamTask> Tasks(Session session)
    {
        var byId = new Dictionary<string, TeamTask>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var e in session.Events)
        {
            if (e.Type != SessionEventTypes.TeamTask) continue;
            var task = SessionJson.FromElement<TeamEventPayload>(e.Data).Task;
            if (task is null) continue;
            if (byId.TryAdd(task.Id, task)) order.Add(task.Id);
            else byId[task.Id] = task;
        }
        return [.. order.Select(id => byId[id])];
    }

    public static IReadOnlyList<TeamMessage> Mailbox(Session session)
    {
        var byId = new Dictionary<string, TeamMessage>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var e in session.Events)
        {
            if (e.Type is not (SessionEventTypes.TeamMessageQueued or SessionEventTypes.TeamMessageDelivered)) continue;
            var message = SessionJson.FromElement<TeamEventPayload>(e.Data).Message;
            if (message is null) continue;
            if (byId.TryAdd(message.Id, message)) order.Add(message.Id);
            else byId[message.Id] = message;
        }
        return [.. order.Select(id => byId[id])];
    }

    public static string? LabelOf(Session session, string memberSessionId)
        => Roster(session).FirstOrDefault(m => m.SessionId == memberSessionId)?.Label;

    // ---- live team operations ----

    public Agent? LiveAgent(string sessionId)
        => _ctx.Get<AgentRuntime>(AgentRuntime.ServiceKey).Get(sessionId);

    public string NewMessageId() => $"team-msg-{Interlocked.Increment(ref _messageCounter)}";

    public sealed record TeammateSpawnResult(string SessionId, string Label, string Status, string Summary);

    /// <summary>Spawns a teammate: roster entry in the lead's log, own session, and a scoped report tool.</summary>
    public async Task<TeammateSpawnResult> SpawnTeammateAsync(Agent lead, string label, CancellationToken ct = default)
    {
        label = label.Trim();
        if (label.Length == 0) throw new ToolException("INVALID_ARGS", "teammate label must be non-empty");
        var teamId = lead.Session.Id;
        var result = await _subagents.SpawnAsync(lead, new SubagentRequest(
            Prompt: $"Join the team as teammate '{label}'. No work is assigned yet — the lead will send instructions "
                + "with send_message. Reply with one short line confirming you are ready.",
            Description: $"teammate '{label}'",
            Persona: $"You are teammate '{label}' on a team coordinated by a lead. Do your assigned work; "
                + "when your assigned work is finished or blocked, call the report tool with final=true and "
                + "your summary (progress reports without final are recorded but do not reach the lead). "
                + "Never ask the user questions — proceed on your best judgment and note assumptions in your reports.",
            Continuable: true,
            Setup: child =>
            {
                AppendMember(lead.Session, teamId, new TeamMember(child.Id, label, TeamMemberStatus.Active));
                var tools = child.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
                child.Ctx.Effect(tools.RegisterScoped(child.ScopeKey, new ReportTool(this, teamId, child.Id)).Dispose);
            }), ct).ConfigureAwait(false);

        AppendMember(lead.Session, teamId, new TeamMember(result.SessionId, label, TeamMemberStatus.Idle));
        return new TeammateSpawnResult(result.SessionId, label, TeamMemberStatus.Idle, result.Summary);
    }

    public sealed record TeamSendResult(TeamMessage Message, string Reply);

    /// <summary>Delivers an instruction to a teammate: queued event, child continuation (cold-resuming a settled teammate from its persisted session), delivered event.
    /// A wait that times out still delivers: the reply names the queued state and the member stays active.</summary>
    public async Task<TeamSendResult> SendAsync(Agent lead, string toSessionId, string body, CancellationToken ct = default, CancellationToken abortSignal = default)
    {
        var teamId = lead.Session.Id;
        var message = new TeamMessage(NewMessageId(), teamId, toSessionId, body);
        AppendQueued(lead.Session, teamId, message);
        MarkMember(lead.Session, toSessionId, TeamMemberStatus.Active);
        var result = await _subagents.ContinueAsync(lead, toSessionId, body, ct, abortSignal).ConfigureAwait(false);
        AppendDelivered(lead.Session, teamId, message);
        if (result.FinishKind != SubagentService.FinishKindQueued)
            MarkMember(lead.Session, toSessionId, TeamMemberStatus.Idle);
        return new TeamSendResult(message, result.Summary);
    }

    /// <summary>Waits for a live teammate to drain to idle.</summary>
    public async Task AwaitIdleAsync(string sessionId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var child = _subagents.GetChild(sessionId)
            ?? throw new HarnessException("SUBAGENT_NOT_FOUND", $"no live subagent '{sessionId}'");
        await child.WhenIdleAsync().ConfigureAwait(false);
    }

    public TeamTask CreateTask(Session leadSession, string title, string? assignee)
    {
        title = title.Trim();
        if (title.Length == 0) throw new ToolException("INVALID_ARGS", "task title must be non-empty");
        var task = new TeamTask($"task-{Interlocked.Increment(ref _taskCounter)}", title, TeamTaskStatus.Open, assignee);
        AppendTask(leadSession, leadSession.Id, task);
        return task;
    }

    public TeamTask UpdateTask(Session leadSession, string taskId, string? status, string? assignee)
    {
        if (status is not null && !TeamTaskStatus.All.Contains(status))
            throw new ToolException("INVALID_ARGS", $"task status must be one of: {string.Join(", ", TeamTaskStatus.All)}");
        var current = Tasks(leadSession).FirstOrDefault(t => t.Id == taskId)
            ?? throw new ToolException("TASK_NOT_FOUND", $"no team task '{taskId}'");
        var updated = current with { Status = status ?? current.Status, Assignee = assignee ?? current.Assignee };
        AppendTask(leadSession, leadSession.Id, updated);
        return updated;
    }

    private void MarkMember(Session leadSession, string memberSessionId, string status)
    {
        var label = LabelOf(leadSession, memberSessionId) ?? memberSessionId;
        AppendMember(leadSession, leadSession.Id, new TeamMember(memberSessionId, label, status));
    }
}

public sealed record TeamArgs(
    string Action,
    string? Label = null,
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    string? Body = null);

public sealed record TeamAgentView(string SessionId, string Label, string Status, bool Live);

public sealed record TeamToolOutput(
    string Action,
    string? SessionId = null,
    string? Label = null,
    string? Status = null,
    string? Summary = null,
    IReadOnlyList<TeamAgentView>? Agents = null,
    string? MessageId = null,
    string? To = null,
    string? Reply = null);

/// <summary>team: spawn teammates, list the roster, send instructions, interrupt, or wait for idle.</summary>
public sealed class TeamTool(TeamService service, SubagentService subagents) : ToolDefinition<TeamArgs, TeamToolOutput>
{
    public override string Name => "team";

    public override string Description =>
        "Coordinate teammates: 'spawn' adds a teammate with label, 'list' shows roster & status, "
        + "'send' delivers body to session_id and returns its reply, 'interrupt' cancels in-flight work, "
        + "'wait' blocks until session_id is idle. Concurrency-safe for parallel sends across teammates.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'spawn', 'list', 'send', 'interrupt', or 'wait'.", values:
            [
                JsonSerializer.SerializeToElement("spawn"),
                JsonSerializer.SerializeToElement("list"),
                JsonSerializer.SerializeToElement("send"),
                JsonSerializer.SerializeToElement("interrupt"),
                JsonSerializer.SerializeToElement("wait"),
            ]),
            ["label"] = JsonSchema.String("Short teammate name ('spawn')."),
            ["session_id"] = JsonSchema.String("Teammate session id ('send', 'interrupt', 'wait')."),
            ["body"] = JsonSchema.String("Instruction to deliver ('send')."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["sessionId"] = JsonSchema.String(),
            ["label"] = JsonSchema.String(),
            ["status"] = JsonSchema.String(),
            ["summary"] = JsonSchema.String(),
            ["agents"] = JsonSchema.Array(JsonSchema.Object(additionalProperties: true)),
            ["messageId"] = JsonSchema.String(),
            ["to"] = JsonSchema.String(),
            ["reply"] = JsonSchema.String(),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(TeamArgs args) => true;

    protected override async Task<TeamToolOutput> ExecuteTyped(TeamArgs args, ToolRunContext exec)
    {
        var lead = DelegationGuards.RequireAgent(exec);
        switch (args.Action)
        {
            case "spawn":
            {
                var spawn = await service.SpawnTeammateAsync(lead, args.Label ?? "", exec.Signal).ConfigureAwait(false);
                return new TeamToolOutput("spawn", SessionId: spawn.SessionId, Label: spawn.Label, Status: spawn.Status, Summary: spawn.Summary);
            }
            case "list":
            {
                var agents = TeamService.Roster(lead.Session).Select(member =>
                {
                    var child = subagents.GetChild(member.SessionId);
                    return new TeamAgentView(member.SessionId, member.Label, child?.Status ?? member.Status, child is not null);
                }).ToList();
                return new TeamToolOutput("list", Agents: agents);
            }
            case "send":
            {
                var id = RequireSessionId(args.SessionId);
                if (string.IsNullOrWhiteSpace(args.Body))
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "body is required for action 'send'");
                var send = await service.SendAsync(lead, id, args.Body, exec.Signal, exec.AbortSignal).ConfigureAwait(false);
                return new TeamToolOutput("send", MessageId: send.Message.Id, To: send.Message.To, Reply: send.Reply);
            }
            case "interrupt":
            {
                var id = RequireSessionId(args.SessionId);
                var child = subagents.GetChild(id)
                    ?? throw new ToolException("SUBAGENT_NOT_FOUND", $"no live subagent '{id}'");
                child.Cancel(AgentCancelCause.User());
                return new TeamToolOutput("interrupt", SessionId: id, Status: child.Status);
            }
            case "wait":
            {
                var id = RequireSessionId(args.SessionId);
                await service.AwaitIdleAsync(id, exec.Signal).ConfigureAwait(false);
                return new TeamToolOutput("wait", SessionId: id, Status: TeamMemberStatus.Idle);
            }
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown team action '{args.Action}'");
        }
    }

    private static string RequireSessionId(string? id)
        => string.IsNullOrWhiteSpace(id)
            ? throw new ToolException(ToolErrorCodes.InvalidArgs, "session_id is required for this action")
            : id.Trim();

    protected override IReadOnlyList<ContentBlock> RenderTyped(TeamArgs args, TeamToolOutput output) => output.Action switch
    {
        "spawn" => [new TextBlock($"Teammate '{output.Label}' joined as {output.SessionId} (status: {output.Status}). Opening reply: {output.Summary}")],
        "list" => output.Agents is null || output.Agents.Count == 0
            ? [new TextBlock("The team roster is empty.")]
            : [new TextBlock("Team roster:\n" + string.Join("\n", output.Agents.Select(a => $"- {a.Label} ({a.SessionId}): {a.Status}{(a.Live ? "" : " [not live]")}")))],
        "send" => [new TextBlock($"Message {output.MessageId} delivered to {output.To}. Teammate reply: {output.Reply}")],
        "interrupt" => [new TextBlock($"Teammate {output.SessionId} interrupted; status: {output.Status}.")],
        "wait" => [new TextBlock($"Teammate {output.SessionId} is {output.Status}.")],
        _ => [new TextBlock("(no output)")],
    };

    protected override ToolCallView? PresentCallTyped(TeamArgs args) => args.Action switch
    {
        "spawn" => new() { Card = "generic", Kind = "other", Title = $"Spawn teammate '{args.Label}'" },
        "send" => new() { Card = "generic", Kind = "other", Title = $"Message → {args.SessionId}", Description = args.Body is { Length: > 80 } b ? b[..80] : args.Body },
        _ => new() { Card = "generic", Kind = "other", Title = $"Team {args.Action}" },
    };
}

public sealed record TeamTaskArgs(
    string Action,
    string? Title = null,
    [property: JsonPropertyName("task_id")] string? TaskId = null,
    string? Status = null,
    string? Assignee = null);

public sealed record TeamTaskToolOutput(
    string Action,
    TeamTask? Task = null,
    IReadOnlyList<TeamTask>? Tasks = null);

/// <summary>team_task: create, list, or update shared team tasks.</summary>
public sealed class TeamTaskTool(TeamService service) : ToolDefinition<TeamTaskArgs, TeamTaskToolOutput>
{
    public override string Name => "team_task";

    public override string Description =>
        "Manage shared team tasks: 'create' adds an open task with title and optional assignee, "
        + "'list' lists all tasks, 'update' changes status (open|in_progress|done) and/or assignee for task_id.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'create', 'list', or 'update'.", values:
            [
                JsonSerializer.SerializeToElement("create"),
                JsonSerializer.SerializeToElement("list"),
                JsonSerializer.SerializeToElement("update"),
            ]),
            ["title"] = JsonSchema.String("One-line task title ('create')."),
            ["task_id"] = JsonSchema.String("Task id ('update')."),
            ["status"] = JsonSchema.String("New status ('update').", values: [.. TeamTaskStatus.All.Select(s => JsonSerializer.SerializeToElement(s))]),
            ["assignee"] = JsonSchema.String("Teammate session id ('create' or 'update')."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["task"] = TeamSchemas.Task,
            ["tasks"] = TeamSchemas.TaskArray,
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(TeamTaskArgs args) => args.Action is "create" or "list";

    protected override Task<TeamTaskToolOutput> ExecuteTyped(TeamTaskArgs args, ToolRunContext exec)
    {
        var lead = DelegationGuards.RequireAgent(exec);
        switch (args.Action)
        {
            case "create":
            {
                var assignee = string.IsNullOrWhiteSpace(args.Assignee) ? null : args.Assignee.Trim();
                return Task.FromResult(new TeamTaskToolOutput("create", Task: service.CreateTask(lead.Session, args.Title ?? "", assignee)));
            }
            case "list":
                return Task.FromResult(new TeamTaskToolOutput("list", Tasks: TeamService.Tasks(lead.Session)));
            case "update":
            {
                if (string.IsNullOrWhiteSpace(args.TaskId))
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "task_id is required for action 'update'");
                var assignee = args.Assignee is null ? null : (string.IsNullOrWhiteSpace(args.Assignee) ? null : args.Assignee.Trim());
                return Task.FromResult(new TeamTaskToolOutput("update", Task: service.UpdateTask(lead.Session, args.TaskId.Trim(), args.Status, assignee)));
            }
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown team_task action '{args.Action}'");
        }
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(TeamTaskArgs args, TeamTaskToolOutput output) => output.Action switch
    {
        "create" when output.Task is { } t => [new TextBlock($"Task {t.Id} created: {t.Title} (open).")],
        "list" => output.Tasks is null || output.Tasks.Count == 0
            ? [new TextBlock("No team tasks.")]
            : [new TextBlock("Team tasks:\n" + string.Join("\n", output.Tasks.Select(t => $"- {t.Id} [{t.Status}]{(t.Assignee is null ? "" : $" → {t.Assignee}")}: {t.Title}")))],
        "update" when output.Task is { } u => [new TextBlock($"Task {u.Id} updated: {u.Title} ({u.Status}).")],
        _ => [new TextBlock("(no output)")],
    };

    protected override ToolCallView? PresentCallTyped(TeamTaskArgs args) => new()
    {
        Card = "generic",
        Kind = "other",
        Title = args.Action == "create" ? $"Team task: {args.Title}" : $"Team task {args.Action}",
    };
}

public sealed record ReportArgs(string Summary, [property: JsonPropertyName("task_id")] string? TaskId = null, bool Final = false);

public sealed record ReportOutput(string MessageId, string To, string Status);

/// <summary>
/// Scoped per-teammate tool: appends queued/delivered team events to the LEAD session.
/// Final reports fold into the lead's inbox as "[teammate label]" — one pending row per
/// teammate, newest note wins, with the superseded count carried in the header. Non-final
/// reports are mailbox-only and never enter the lead's conversation.
/// </summary>
public sealed class ReportTool(TeamService service, string leadSessionId, string childSessionId)
    : ToolDefinition<ReportArgs, ReportOutput>
{
    /// <summary>A report longer than this is truncated: notices must not grow without bound.</summary>
    private const int MaxReportChars = 4000;

    public override string Name => "report";

    public override string Description =>
        "Deliver a report to the team lead. Set final=true when your assigned work is finished "
        + "or blocked — only final reports are delivered into the lead's conversation. Reports "
        + "without final are recorded in the team mailbox for the record but never interrupt "
        + "the lead, so save them for real outcomes, not running commentary.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["summary"] = JsonSchema.String("Your report to the lead: outcomes, findings, and next steps."),
            ["task_id"] = JsonSchema.String("Optional team task id this report is about, so the lead can attribute it."),
            ["final"] = JsonSchema.Boolean("True when the assigned work is finished or blocked; only final reports reach the lead's conversation."),
        },
        required: ["summary"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["messageId"] = JsonSchema.String(),
            ["to"] = JsonSchema.String(),
            ["status"] = JsonSchema.String(),
        },
        required: ["messageId", "to", "status"]);

    protected override Task<ReportOutput> ExecuteTyped(ReportArgs args, ToolRunContext exec)
    {
        var summary = args.Summary.Trim();
        if (summary.Length == 0) throw new ToolException("INVALID_ARGS", "report summary must be non-empty");
        if (exec.Agent is not { } reporter || reporter.Id != childSessionId)
            throw new ToolException("NO_AGENT", "report may only be called by the teammate it belongs to");
        var lead = service.LiveAgent(leadSessionId)
            ?? throw new ToolException("LEAD_NOT_LIVE", $"the lead session '{leadSessionId}' is not live");

        var label = TeamService.LabelOf(lead.Session, childSessionId) ?? childSessionId;
        var body = summary.Length > MaxReportChars ? summary[..MaxReportChars] + "…" : summary;
        var message = new TeamMessage(service.NewMessageId(), childSessionId, leadSessionId, body);
        service.AppendQueued(lead.Session, leadSessionId, message);

        // Progress is not a steering message: non-final reports stay in the mailbox ledger
        // (durable, attributable) and never enter the lead's inbox. Only a finished/blocked
        // report earns an interruption.
        if (!args.Final)
        {
            service.AppendDelivered(lead.Session, leadSessionId, message);
            return Task.FromResult(new ReportOutput(message.Id, leadSessionId, "recorded"));
        }

        // The lead folds reports per teammate: one pending row carrying the newest note plus how
        // many earlier ones it supersedes. Reporting progress used to append one "steering"
        // message per note, so three teammates mid-flight buried the conversation; the queue now
        // stays proportional to the team, not to the chatter.
        //
        // An identical repeat carries no new signal, so it is recorded in the mailbox and not
        // re-injected — the ledger keeps the delivery, the inbox stays quiet. The check expires
        // with the pending row, so the same summary after new work still lands.
        var taskId = string.IsNullOrWhiteSpace(args.TaskId) ? null : args.TaskId.Trim();
        var foldKey = $"teammate:{childSessionId}";
        if (lead.Inbox.PendingFolded(InboxTarget.NextStep, foldKey) is { } pending
            && pending.FlattenText().EndsWith("\n" + body, StringComparison.Ordinal))
        {
            service.AppendDelivered(lead.Session, leadSessionId, message);
            return Task.FromResult(new ReportOutput(message.Id, leadSessionId, "duplicate"));
        }

        lead.Inbox.Fold(
            InboxTarget.NextStep,
            foldKey,
            count => Message.CreateUserText(Notice(label, message.Id, taskId, body, count)));

        service.AppendDelivered(lead.Session, leadSessionId, message);
        return Task.FromResult(new ReportOutput(message.Id, leadSessionId, "delivered"));
    }

    /// <summary>Attributed notice header: who, which report, which task, and what it supersedes.</summary>
    private static string Notice(string label, string messageId, string? taskId, string body, int count)
    {
        var header = $"[teammate {label}] report {messageId}"
            + (taskId is null ? "" : $" · task {taskId}")
            + (count > 1 ? $" · supersedes {count - 1} earlier report(s) from this teammate" : "");
        return header + "\n" + body;
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(ReportArgs args, ReportOutput output)
        => [new TextBlock($"Report delivered to the lead (message {output.MessageId}).")];

    protected override ToolCallView? PresentCallTyped(ReportArgs args) => new()
    {
        Card = "generic",
        Kind = "other",
        Title = "Report to lead",
        Description = args.Summary.Length > 80 ? args.Summary[..80] : args.Summary,
    };
}

/// <summary>Mounts agent teams: durable roster/tasks/mailbox in the lead's log plus the team tools.</summary>
public sealed class TeamPlugin : HarnessPlugin
{
    public override string Name => "agent-teams";
    public override string[] Inject { get; } = [ToolRuntime.ServiceKey, SubagentService.ServiceKey];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var subagents = ctx.TryGet<SubagentService>(SubagentService.ServiceKey) ?? SubagentService.Mount(ctx);
        var service = TeamService.Mount(ctx);
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);

        ctx.Effect(tools.Register(new TeamTool(service, subagents)).Dispose);
        ctx.Effect(tools.Register(new TeamTaskTool(service)).Dispose);

        var prompt = ctx.Get<SystemPromptService>(SystemPromptService.ServiceKey);
        var section = prompt.RegisterSection("agent-teams", 109, c =>
            c.HasTool("team")
                ? "Agent teams: coordinate teammates with team (spawn/list/send/interrupt/wait) and team_task (create/list/update). "
                    + "Final teammate reports fold into your inbox as \"[teammate <label>] report <id>\". "
                    + "Teammates cannot delegate or review further. Batch parallel team calls for large independent work; handle small tasks inline."
                : "");
        ctx.Effect(section.Dispose);
        return Task.CompletedTask;
    }
}
