using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

/// <summary>The current goal: active|paused|blocked|complete, plus continuation bookkeeping.</summary>
public sealed record GoalSnapshot(string Objective, string Status /*active|paused|blocked|complete*/, int RoundsStarted, int MaxRounds, string? BlockedReason, long UpdatedAt);

public static class GoalStatus
{
    public const string Active = "active";
    public const string Paused = "paused";
    public const string Blocked = "blocked";
    public const string Complete = "complete";
}

/// <summary>Durable payload of a goal/change event, camelCase via SessionJson; "clear" carries no goal.</summary>
public sealed record GoalChangePayload(int Version, string Operation, GoalSnapshot? Goal, long At);

/// <summary>
/// ctx.goals — the long-running objective, folded from goal/change events. Every event carries
/// the full post-change snapshot, so edit is partial-update semantics computed server-side.
/// </summary>
public sealed class GoalService
{
    public const string ServiceKey = "goals";
    public const int PayloadVersion = 1;
    public const int DefaultMaxRounds = 5;

    /// <summary>Folds the goal from goal/change events in order; "clear" empties, latest wins.</summary>
    public static GoalSnapshot? Fold(Session session)
    {
        // Called on every snapshot tick (active-goal banner); avoid copying the whole log.
        return session.WithEvents(events =>
        {
            GoalSnapshot? goal = null;
            foreach (var e in events)
            {
                if (e.Type != SessionEventTypes.GoalChange) continue;
                GoalChangePayload change;
                try
                {
                    change = SessionJson.FromElement<GoalChangePayload>(e.Data);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
                {
                    continue; // tolerate malformed or foreign payloads
                }
                if (change.Version != PayloadVersion) continue;
                goal = change.Goal;
            }
            return goal;
        });
    }

    /// <summary>The goal when its status is active, else null.</summary>
    public static GoalSnapshot? Active(Session session)
        => Fold(session) is { Status: GoalStatus.Active } active ? active : null;

    /// <summary>Registers the objective; the creating turn consumes the first round.</summary>
    public static GoalSnapshot Create(Session session, string objective, int maxRounds)
    {
        var current = Fold(session);
        if (current is { Status: not GoalStatus.Complete })
            throw new HarnessException("GOAL_EXISTS",
                $"a goal already exists (status: {current.Status}); update it instead of creating another");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var goal = new GoalSnapshot(objective, GoalStatus.Active, RoundsStarted: 1, maxRounds, BlockedReason: null, UpdatedAt: now);
        session.Append(SessionEventTypes.GoalChange, new GoalChangePayload(PayloadVersion, "create", goal, now));
        return goal;
    }

    /// <summary>Applies an operation (edit|pause|resume|complete|block) and appends the merged snapshot.</summary>
    public static GoalSnapshot Update(
        Session session,
        string operation,
        string? objective = null,
        string? reason = null,
        int? maxRounds = null)
    {
        var current = Fold(session) ?? throw new HarnessException("NO_GOAL", "no goal to update; create one with goal (action: \"create\") first");
        if (maxRounds is < 1)
            throw new HarnessException("INVALID_ROUNDS", "max_goal_rounds must be at least 1");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // Optional fields are partial updates: blank values mean "leave this field alone".
        // Reason is only state for a blocked goal; callers previously echoed it on every action
        // and an edit turned that note into a bogus "blocked" banner.
        var merged = current with
        {
            Objective = string.IsNullOrWhiteSpace(objective) ? current.Objective : objective.Trim(),
            MaxRounds = maxRounds ?? current.MaxRounds,
            BlockedReason = current.Status == GoalStatus.Blocked ? current.BlockedReason : null,
            UpdatedAt = now,
        };
        var next = operation switch
        {
            "edit" => merged,
            "pause" => merged with { Status = GoalStatus.Paused, BlockedReason = null },
            "resume" => merged with { Status = GoalStatus.Active, BlockedReason = null },
            "complete" => merged with { Status = GoalStatus.Complete, BlockedReason = null },
            "block" => merged with
            {
                Status = GoalStatus.Blocked,
                BlockedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            },
            _ => throw new HarnessException("INVALID_OPERATION", $"unknown goal operation '{operation}'"),
        };
        session.Append(SessionEventTypes.GoalChange, new GoalChangePayload(PayloadVersion, operation, next, now));
        return next;
    }

    /// <summary>Consumes one continuation round (a goal/change edit); used by the turn-stopping driver.</summary>
    internal static GoalSnapshot AdvanceRound(Session session, GoalSnapshot goal)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var next = goal with { RoundsStarted = goal.RoundsStarted + 1, UpdatedAt = now };
        session.Append(SessionEventTypes.GoalChange, new GoalChangePayload(PayloadVersion, "edit", next, now));
        return next;
    }
}

internal static class GoalSchemas
{
    internal static JsonSchema.Schema Snapshot() => JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["objective"] = JsonSchema.String(),
            ["status"] = JsonSchema.String(values:
            [
                JsonSerializer.SerializeToElement(GoalStatus.Active),
                JsonSerializer.SerializeToElement(GoalStatus.Paused),
                JsonSerializer.SerializeToElement(GoalStatus.Blocked),
                JsonSerializer.SerializeToElement(GoalStatus.Complete),
            ]),
            ["roundsStarted"] = JsonSchema.Integer(),
            ["maxRounds"] = JsonSchema.Integer(),
            ["blockedReason"] = JsonSchema.String(),
            ["updatedAt"] = JsonSchema.Integer(),
        },
        required: ["objective", "status", "roundsStarted", "maxRounds", "updatedAt"]);
}

public sealed record GoalArgs(
    string Action,
    string? Objective = null,
    [property: JsonPropertyName("max_goal_rounds")] int? MaxGoalRounds = null,
    string? Reason = null);

public sealed record GoalToolOutput(string Action, GoalSnapshot? Goal);

/// <summary>goal: create, read, or update a long-running session objective.</summary>
public sealed class GoalTool : ToolDefinition<GoalArgs, GoalToolOutput>
{
    public override string Name => "goal";

    public override string Description =>
        "Manage a long-running session objective that drives autonomous continuation rounds (bounded by max_goal_rounds): "
        + "'create' registers a new objective (allowed once the previous goal is complete), 'get' reads the current goal, "
        + "and 'edit'|'pause'|'resume'|'complete'|'block' updates it. On updates, a non-blank objective or max_goal_rounds replaces that field; blank values leave it unchanged.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'create', 'get', 'edit', 'pause', 'resume', 'complete', or 'block'.", values:
            [
                JsonSerializer.SerializeToElement("create"),
                JsonSerializer.SerializeToElement("get"),
                JsonSerializer.SerializeToElement("edit"),
                JsonSerializer.SerializeToElement("pause"),
                JsonSerializer.SerializeToElement("resume"),
                JsonSerializer.SerializeToElement("complete"),
                JsonSerializer.SerializeToElement("block"),
            ]),
            ["objective"] = JsonSchema.String("Objective text (required for 'create'; optional replacement on any update)."),
            ["max_goal_rounds"] = JsonSchema.Integer("Max continuation rounds including the current turn (default 5 on create; optional replacement on any update)."),
            ["reason"] = JsonSchema.String("Why the goal cannot proceed (required for 'block')."),
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["goal"] = GoalSchemas.Snapshot(),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(GoalArgs args) => args.Action == "get";

    protected override Task<GoalToolOutput> ExecuteTyped(GoalArgs args, ToolRunContext exec)
    {
        if (exec.Agent is null) throw new ToolException("NO_AGENT", "goal tool requires an owning agent");
        if (args.Action != "get" && args.MaxGoalRounds is < 1)
            throw new ToolException(ToolErrorCodes.InvalidArgs, "max_goal_rounds must be at least 1");

        switch (args.Action)
        {
            case "create":
            {
                var objective = args.Objective?.Trim() ?? "";
                if (objective.Length == 0) throw new ToolException(ToolErrorCodes.InvalidArgs, "objective must be non-empty");
                var maxRounds = args.MaxGoalRounds ?? GoalService.DefaultMaxRounds;
                return Task.FromResult(new GoalToolOutput("create", GoalService.Create(exec.Session, objective, maxRounds)));
            }
            case "get":
                return Task.FromResult(new GoalToolOutput("get", GoalService.Fold(exec.Session)));

            case "edit":
            case "pause":
            case "resume":
            case "complete":
            case "block":
            {
                if (args.Action == "block" && string.IsNullOrWhiteSpace(args.Reason))
                    throw new ToolException(ToolErrorCodes.InvalidArgs, "block requires a reason");
                if (GoalService.Fold(exec.Session) is null)
                    throw new ToolException("NO_GOAL", "no goal exists; create one with goal (action: \"create\") first");
                // Blank optional fields are common in function-call arguments (the model echoes
                // every schema property). Only an explicit non-blank value is an update.
                var objective = string.IsNullOrWhiteSpace(args.Objective) ? null : args.Objective.Trim();
                return Task.FromResult(new GoalToolOutput(
                    args.Action,
                    GoalService.Update(exec.Session, args.Action, objective, args.Reason, args.MaxGoalRounds)));
            }
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown goal action '{args.Action}'");
        }
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(GoalArgs args, GoalToolOutput output)
    {
        if (output.Action == "get")
        {
            if (output.Goal is not { } current) return [new TextBlock("No goal is set; create one with goal (action: \"create\").")];
            var blocked = current.Status == GoalStatus.Blocked && current.BlockedReason is { Length: > 0 } reason
                ? $" — blocked: {TrimSentence(reason)}"
                : "";
            return [new TextBlock($"Goal: \"{current.Objective}\" — {current.Status} ({current.RoundsStarted}/{current.MaxRounds} rounds){blocked}.")];
        }
        var value = output.Goal!;
        var state = $"{value.Status} ({value.RoundsStarted}/{value.MaxRounds} rounds)";
        return [new TextBlock(output.Action switch
        {
            "create" => $"Goal created: \"{value.Objective}\" — active (round {value.RoundsStarted} of up to {value.MaxRounds}). Call goal with action \"complete\" when done, or \"block\" with a reason if you cannot proceed.",
            "pause" => $"Goal paused: \"{value.Objective}\" — {state}. Continuation stops until goal action \"resume\".",
            "resume" => $"Goal resumed: \"{value.Objective}\" — {state}.",
            "complete" => $"Goal complete: \"{value.Objective}\" — {state}. Continuation stops.",
            "block" => $"Goal blocked: {TrimSentence(value.BlockedReason ?? "")}. It stays blocked until goal action \"resume\". Objective: \"{value.Objective}\".",
            _ => $"Goal updated: \"{value.Objective}\" — {state}."
                + (value.Status == GoalStatus.Active ? "" : " Continuation is not running; call goal action \"resume\" when ready."),
        })];
    }

    private static string TrimSentence(string value) => value.Trim().TrimEnd('.');

    protected override ToolCallView? PresentCallTyped(GoalArgs args) => new()
    {
        Card = "generic",
        Kind = "other",
        Title = args.Action == "create" ? "Create goal" : args.Action == "get" ? "Get goal" : "Update goal",
        Description = string.IsNullOrWhiteSpace(args.Objective) ? args.Action : args.Objective.Trim(),
    };
}

/// <summary>Mounts the consolidated goal tool, its prompt section, and the continuation driver.</summary>
public sealed class GoalPlugin : HarnessPlugin
{
    public override string Name => "goals";
    public override string[] Inject { get; } = ["tools"];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        ctx.Provide(GoalService.ServiceKey, new GoalService());

        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new GoalTool()).Dispose);

        var prompt = ctx.Get<SystemPromptService>("systemPrompt");
        var section = prompt.RegisterSection("goal", 103, c =>
            c.HasTool("goal")
                ? "Long-running objectives: manage with the goal tool (create/get/edit/pause/resume/complete/block). "
                    + "While active, the harness starts continuation rounds up to max_goal_rounds; mark it complete as soon as the objective is met."
                : "");
        ctx.Effect(section.Dispose);

        ctx.Effect(ctx.Events.On<TurnStoppingEvent>("agent/turn-stopping", ContinueGoalAsync).Dispose);
        return Task.CompletedTask;
    }

    /// <summary>At each turn boundary an active goal with rounds left steers one more round.</summary>
    private static Task ContinueGoalAsync(TurnStoppingEvent e, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.CompletedTask;
        var goal = GoalService.Fold(e.Agent.Session);
        if (goal is not { Status: GoalStatus.Active } || goal.RoundsStarted >= goal.MaxRounds)
            return Task.CompletedTask;
        var round = GoalService.AdvanceRound(e.Agent.Session, goal);
        e.Agent.Steer(Message.CreateUserText(
            $"Goal round {round.RoundsStarted}/{round.MaxRounds}: continue working toward: {round.Objective}. "
            + "Call goal with action \"complete\" when done, or \"block\" with a reason if you cannot proceed."));
        return Task.CompletedTask;
    }
}
