using System.Text;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

/// <summary>Mounts the built-in tool family: bash, read/write/edit, glob/grep, todo_write.</summary>
public sealed class BuiltInToolsPlugin(
    FsObservationTracker? tracker = null,
    SandboxPolicy? sandbox = null,
    bool registerBash = true,
    bool registerFs = true,
    bool registerSearch = true,
    bool registerTodo = true) : HarnessPlugin
{
    /// <summary>Steps without a todo_write update before reminding the model of open tasks.</summary>
    public const int TodoStaleStepThreshold = 3;

    public override string Name => "built-in-tools";
    public override string[] Inject { get; } = ["tools", "systemPrompt"];

    public FsObservationTracker Tracker { get; } = tracker ?? new FsObservationTracker();
    public SandboxPolicy Sandbox { get; } = sandbox ?? new SandboxPolicy();

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        ctx.Provide("fsObservation", Tracker);
        ctx.Provide("sandboxPolicy", Sandbox);

        var tools = ctx.Get<ToolRuntime>("tools");
        if (registerBash) ctx.Effect(tools.Register(new BashTool()).Dispose);
        if (registerFs)
        {
            ctx.Effect(tools.Register(new ReadTool(Tracker)).Dispose);
            ctx.Effect(tools.Register(new WriteTool(Tracker, Sandbox)).Dispose);
            ctx.Effect(tools.Register(new EditTool(Tracker, Sandbox)).Dispose);
        }
        if (registerSearch)
        {
            ctx.Effect(tools.Register(new GlobTool()).Dispose);
            ctx.Effect(tools.Register(new GrepTool()).Dispose);
        }
        if (registerTodo) ctx.Effect(tools.Register(new TodoWriteTool()).Dispose);

        var prompt = ctx.Get<Core.SystemPrompt.SystemPromptService>("systemPrompt");
        var bashSection = prompt.RegisterSection("tool:bash", 105, c =>
            c.HasTool("bash")
                ? "When running commands: each bash call is a fresh shell; pass workdir instead of cd. "
                    + "For servers or long-running work, set run_in_background: true (never shell &/nohup) and manage with the job tool. "
                    + "Verify changes with commands before claiming completion."
                : "");
        var fsSection = prompt.RegisterSection("tool:fs", 106, c =>
            c.HasTool("edit") || c.HasTool("write")
                ? "File editing: read a file before editing it. write replaces the whole file; edit replaces an exact literal match. Mutations are confined to the workspace root."
                : "");
        // Separate from the identity body on purpose: workspace-level custom instructions replace
        // the body below the header, but this mandatory task-list discipline must survive that override.
        var todoSection = prompt.RegisterSection("tool:todo", 107, c =>
            c.HasTool("todo_write") && c.Agent?.Session.Header.ParentSession is null
                ? """
                  ## Task List (Mandatory)
                  For any multi-step work (2+ distinct steps, or after a plan is approved), maintaining the task list with `todo_write` is mandatory:
                  - Create the list with `todo_write` BEFORE starting work, setting the first task to `in_progress` and the remaining tasks to `pending`.
                  - Keep exactly one task `in_progress` at a time.
                  - Update `todo_write` immediately as each task finishes — mark it `completed` and advance the next task to `in_progress` before starting the next step. Never batch task updates at the end.
                  - Add newly discovered tasks or revise steps via `todo_write` instead of working off-list.
                  - Never finish with a pending or in_progress task left open: before writing your final response, call `todo_write` so every finished task is marked `completed` (keep completed tasks visible; pass an empty list only when explicitly clearing old work).
                  """
                : "");
        IDisposable? todoReminder = registerTodo
            ? ctx.OnWaterfall<PreStepEvent, List<Message>, PreStepDecision>("agent/pre-step", async (payload, value, next, ct) =>
            {
                var decision = await next(value).ConfigureAwait(false);
                if (decision.Kind != PreStepDecision.EnterKind) return decision;
                if (payload.Step == 1 && decision.Messages.Count == 0) return decision;
                if (payload.Agent.Session.Header.ParentSession is not null) return decision;
                if (!tools.IsAvailable("todo_write", payload.Agent.ScopeKey)) return decision;

                var todos = payload.Agent.Session.LatestTodos();
                if (todos is null || todos.Count == 0) return decision;
                if (!todos.Any(t => t.Status is TodoItem.Pending or TodoItem.InProgress)) return decision;

                var (stepsSinceUpdate, compactedSinceUpdate) = payload.Agent.Session.TodoProgressSinceLastUpdate();
                var shouldRemind = compactedSinceUpdate || (payload.Step > 1 && stepsSinceUpdate >= TodoStaleStepThreshold);
                if (!shouldRemind) return decision;

                var reminder = BuildTodoReminder(todos, compactedSinceUpdate, stepsSinceUpdate);
                return decision with { Messages = [.. decision.Messages, reminder] };
            })
            : null;
        ctx.Effect(() =>
        {
            bashSection.Dispose();
            fsSection.Dispose();
            todoSection.Dispose();
            todoReminder?.Dispose();
        });
        return Task.CompletedTask;
    }

    internal static Message BuildTodoReminder(IReadOnlyList<TodoItem> todos, bool compacted, int stepsSinceUpdate)
    {
        var sb = new StringBuilder();
        sb.Append("(System maintenance reminder — do not acknowledge or mention this reminder. ");
        if (compacted)
        {
            sb.Append("Context was compacted while open tasks remain. ");
        }
        else
        {
            sb.Append($"Your task list still has open items and has not been updated for {stepsSinceUpdate} steps. ");
        }
        sb.AppendLine("Call `todo_write` now to keep task statuses accurate as you work, and mark every finished task `completed` before your final response.)");
        sb.AppendLine();
        sb.AppendLine("Current task list:");
        foreach (var todo in todos)
        {
            sb.Append("- [").Append(todo.Status).Append("] ").AppendLine(todo.Content);
        }
        return new Message(Ids.NewMessageId(), "user", [new TextBlock(sb.ToString().TrimEnd())], MessageSource.FromPlugin("todo", "reminder"));
    }
}
