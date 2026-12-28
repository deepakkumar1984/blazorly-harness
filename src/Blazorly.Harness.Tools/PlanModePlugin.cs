using System.Text.Json;
using Blazorly.Harness.Core;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

/// <summary>Durable payload of a plan/mode event, camelCase via SessionJson.</summary>
/// <remarks>Optional members keep older logs (active-only payloads) deserializable.</remarks>
public sealed record PlanModePayload(
    bool Active,
    bool? Auto = null,
    int? Score = null,
    IReadOnlyList<string>? Reasons = null);

/// <summary>ctx.planMode — the plan-mode flag folded from plan/mode events (latest wins).</summary>
public sealed class PlanModeService
{
    public const string ServiceKey = "planMode";

    /// <summary>True when the latest plan/mode event marks plan mode active.</summary>
    public bool IsActive(Session session) => Latest(session) is { Active: true };

    /// <summary>The latest plan/mode payload, or null when the session never set the mode.
    /// Scans backward without copying the log: <c>Session.Events</c> allocates a full copy per
    /// access, which callers on a UI tick cannot afford on a long session.</summary>
    public PlanModePayload? Latest(Session session)
    {
        var latest = session.LatestEvent(e => e.Type == SessionEventTypes.PlanMode);
        if (latest is null) return null;
        try
        {
            return SessionJson.FromElement<PlanModePayload>(latest.Data);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Appends the durable plan/mode event that sets the mode.</summary>
    public void SetActive(Session session, bool active) => Toggle(session, active);

    /// <summary>Orchestrator helper (e.g. a /plan command): flip plan mode without resolving the service.</summary>
    public static void Toggle(Session session, bool active, bool? auto = null, int? score = null, IReadOnlyList<string>? reasons = null)
        => session.Append(SessionEventTypes.PlanMode, new PlanModePayload(active, auto, score, reasons));
}

public sealed record ExitPlanModeArgs(string Plan);

public sealed record ExitPlanModeOutput(bool Approved, bool PlanModeActive, bool? SelfApproved = null);

/// <summary>
/// exit_plan_mode: presents the complete plan for approval while plan mode is active. Approval
/// exits plan mode; "keep planning" is user feedback, not an error.
/// </summary>
public sealed class ExitPlanModeTool(PlanModeService planMode) : ToolDefinition<ExitPlanModeArgs, ExitPlanModeOutput>
{
    public override string Name => "exit_plan_mode";

    public override string Description =>
        "Present the complete plan (markdown) for user approval while plan mode is active. Approval exits "
        + "plan mode and re-enables mutations; if the user wants to keep planning, revise and present again.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["plan"] = JsonSchema.String("The complete plan in markdown. This is exactly what the user reviews."),
        },
        required: ["plan"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["approved"] = JsonSchema.Boolean(),
            ["planModeActive"] = JsonSchema.Boolean(),
            ["selfApproved"] = JsonSchema.Boolean("True when a delegated child proceeded without a human review."),
        },
        required: ["approved", "planModeActive"]);

    protected override async Task<ExitPlanModeOutput> ExecuteTyped(ExitPlanModeArgs args, ToolRunContext exec)
    {
        if (exec.Agent is null) throw new ToolException("NO_AGENT", "this tool requires an owning agent");
        if (!planMode.IsActive(exec.Session))
            throw new ToolException("NOT_IN_PLAN_MODE", "plan mode is not active; investigate and present a plan only after plan mode is turned on");

        // Delegated children have no human in front of them (ask_user_question says as much), so a
        // blocking plan review would hang the delegation invisibly. Children proceed on their own.
        if (exec.Session.Header.ParentSession is not null)
        {
            planMode.SetActive(exec.Session, false);
            return new ExitPlanModeOutput(Approved: true, PlanModeActive: false, SelfApproved: true);
        }

        var questions = exec.Agent.Ctx.TryGet<UserQuestionsService>(UserQuestionsService.ServiceKey)
            ?? throw new ToolException("NO_USER_QUESTIONS_PROVIDER", "no user-questions service is mounted; the plan cannot be reviewed");
        var question = new AskQuestion(
            Id: "plan",
            Question: "Approve this plan?",
            Header: "Plan review",
            Options: [new AskOption("Approve and proceed (Recommended)"), new AskOption("Keep planning")]);
        // The plan itself rides along: a yes/no card with no plan on it asks the user to approve
        // something they cannot see.
        var request = new AskRequest([question], new AskOrigin(exec.Agent.Id), new AskDocument("Plan", args.Plan));
        IReadOnlyList<AskAnswer> answers;
        try
        {
            answers = await questions.AskAsync(request, exec.Signal).ConfigureAwait(false);
        }
        catch (HarnessException ex)
        {
            throw new ToolException(ex.Code, ex.Message);
        }

        var answer = answers.FirstOrDefault(a => a.Id == question.Id);
        var approved = answer is not null && answer.Text.Contains("Approve", StringComparison.OrdinalIgnoreCase);
        if (!approved) return new ExitPlanModeOutput(Approved: false, PlanModeActive: true);
        planMode.SetActive(exec.Session, false);
        return new ExitPlanModeOutput(Approved: true, PlanModeActive: false);
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(ExitPlanModeArgs args, ExitPlanModeOutput value)
        => value.SelfApproved == true
            ? [new TextBlock("Delegated child session: proceeding without human plan review; plan mode released.")]
            : value.Approved
                ? [new TextBlock("Plan approved. Proceed with the plan. Create or update the task list with todo_write first and keep each step updated as you complete it.")]
                : [new TextBlock("The user wants to keep planning; revise the plan and present again.")];

    protected override ToolCallView? PresentCallTyped(ExitPlanModeArgs args) => new()
    {
        Card = "generic",
        Kind = "other",
        Title = "Exit plan mode",
        Description = $"plan review ({args.Plan.Length} chars)",
    };
}

/// <summary>Mounts plan mode: exit_plan_mode, the mutation guard, and the plan-mode prompt section.</summary>
public sealed class PlanModePlugin : HarnessPlugin
{
    /// <summary>Tool names denied by the guard while plan mode is active.</summary>
    public static IReadOnlySet<string> MutationTools { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "bash", "write", "edit", "run_code", "terminal_send", "terminal_open",
    };

    public override string Name => "plan-mode";
    public override string[] Inject { get; } = ["tools", "userQuestions"];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var service = new PlanModeService();
        ctx.Provide(PlanModeService.ServiceKey, service);

        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new ExitPlanModeTool(service)).Dispose);
        ctx.Effect(tools.AddGuard(exec =>
        {
            if (exec.Agent is null) return null;
            if (!service.IsActive(exec.Agent.Session)) return null;
            if (exec.Name == "terminal")
            {
                var action = exec.Arguments.ValueKind == JsonValueKind.Object
                    && exec.Arguments.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
                    ? a.GetString() : null;
                return action is "list" or "read"
                    ? null
                    : "plan mode is active — present your plan with exit_plan_mode before mutating";
            }
            return MutationTools.Contains(exec.Name)
                ? "plan mode is active — present your plan with exit_plan_mode before mutating"
                : null;
        }).Dispose);

        var prompt = ctx.Get<SystemPromptService>("systemPrompt");
        var section = prompt.RegisterSection("plan-mode", 104, context =>
        {
            if (context.Agent is null || !context.HasTool("exit_plan_mode")) return "";
            return service.IsActive(context.Agent.Session)
                ? "PLAN MODE ACTIVE: do not mutate anything. The mutation guard denies bash, run_code, write and edit "
                    + "until the plan is approved — inspect with read, glob and grep (or terminal list/read), then "
                    + "present the complete plan via exit_plan_mode."
                : "exit_plan_mode is available for plan-first workflows.";
        });
        ctx.Effect(section.Dispose);
        return Task.CompletedTask;
    }
}
