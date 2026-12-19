using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Subagents;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record SubagentArgs(
    string Action,
    string? Prompt = null,
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    string? Role = null,
    string? Description = null,
    string? Mode = null,
    bool Fork = false,
    string? Provider = null,
    string? Model = null,
    string? Persona = null,
    [property: JsonPropertyName("output_schema")] JsonElement? OutputSchema = null);

public sealed record SubagentListEntry(
    [property: JsonPropertyName("session_id")] string SessionId,
    string Status,
    [property: JsonPropertyName("last_summary")] string? LastSummary,
    int Depth,
    [property: JsonPropertyName("running")] bool Running = false,
    [property: JsonPropertyName("pending")] int Pending = 0,
    [property: JsonPropertyName("last_active")] long? LastActive = null);

public sealed record SubagentToolOutput(
    string Action,
    [property: JsonPropertyName("session_id")] string? SessionId = null,
    string? Status = null,
    string? Summary = null,
    [property: JsonPropertyName("finish_kind")] string? FinishKind = null,
    JsonElement? Structured = null,
    string? Diagnostic = null,
    IReadOnlyList<SubagentListEntry>? Children = null,
    bool? Interrupted = null);

/// <summary>
/// Consolidated delegation surface: start child agents (worker or read-only explorer), send
/// follow-ups (cold-resuming settled continuable children), list child activity, and interrupt
/// a live child. Concurrency-safe so parallel fan-outs overlap automatically.
/// </summary>
public sealed class SubagentTool(SubagentService subagents) : ToolDefinition<SubagentArgs, SubagentToolOutput>
{
    private static readonly IReadOnlySet<string> ReadOnlyToolNames = new HashSet<string>(StringComparer.Ordinal)
    {
        "read", "grep", "glob", "bash",
    };

    public override string Name => "subagent";

    public override string Description =>
        "Delegate and manage child agents: 'start' spawns a child (mode 'foreground' waits, 'background' runs autonomously; "
        + "role 'worker' full access or 'explorer' read-only; "
        + "fork=true copies this log prefix), 'send' delivers a follow-up to session_id (resuming settled continuable children), "
        + "'list' shows child status/running/pending, 'interrupt' cancels a live child's turn. Concurrency-safe for parallel fan-out.";

    public override int? TimeoutMs => 600_000;

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String("Operation: 'start', 'send', 'list', or 'interrupt'.", values:
            [
                JsonSerializer.SerializeToElement("start"),
                JsonSerializer.SerializeToElement("send"),
                JsonSerializer.SerializeToElement("list"),
                JsonSerializer.SerializeToElement("interrupt"),
            ]),
            ["prompt"] = JsonSchema.String("Task or follow-up instruction ('start' and 'send'). Self-contained unless fork=true."),
            ["session_id"] = JsonSchema.String("Child session id ('send' and 'interrupt')."),
            ["role"] = JsonSchema.String("For 'start': 'worker' (default) or 'explorer' (read-only).", values:
            [
                JsonSerializer.SerializeToElement("worker"),
                JsonSerializer.SerializeToElement("explorer"),
            ]),
            ["description"] = JsonSchema.String("Optional one-line label for the UI ('start')."),
            ["mode"] = JsonSchema.String("For 'start': 'foreground' (default) or 'background'.", values:
            [
                JsonSerializer.SerializeToElement("foreground"),
                JsonSerializer.SerializeToElement("background"),
            ]),
            ["fork"] = JsonSchema.Boolean("For 'start': seed the child with this conversation's log prefix."),
            ["provider"] = JsonSchema.String("Optional provider override ('start')."),
            ["model"] = JsonSchema.String("Optional model override ('start')."),
            ["persona"] = JsonSchema.String("Optional persona framing ('start')."),
            ["output_schema"] = new JsonSchema.Schema { Type = "object", Description = "Optional JSON schema for validating the child's final answer ('start')." },
        },
        required: ["action"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["action"] = JsonSchema.String(),
            ["session_id"] = JsonSchema.String(),
            ["status"] = JsonSchema.String(),
            ["summary"] = JsonSchema.String(),
            ["finish_kind"] = JsonSchema.String(),
            ["structured"] = new JsonSchema.Schema(),
            ["diagnostic"] = JsonSchema.String(),
            ["children"] = JsonSchema.Array(new JsonSchema.Schema
            {
                Type = "object",
                Properties = new Dictionary<string, JsonSchema.Schema>
                {
                    ["session_id"] = JsonSchema.String(),
                    ["status"] = JsonSchema.String(),
                    ["last_summary"] = JsonSchema.String(),
                    ["depth"] = JsonSchema.Integer(),
                    ["running"] = JsonSchema.Boolean(),
                    ["pending"] = JsonSchema.Integer(),
                    ["last_active"] = JsonSchema.Integer(),
                },
                Required = ["session_id", "status", "depth"],
                AdditionalProperties = false,
            }),
            ["interrupted"] = JsonSchema.Boolean(),
            ["verdict"] = JsonSchema.String(),
            ["issues"] = JsonSchema.Array(new JsonSchema.Schema
            {
                Type = "object",
                Properties = new Dictionary<string, JsonSchema.Schema>
                {
                    ["severity"] = JsonSchema.String(),
                    ["location"] = JsonSchema.String(),
                    ["description"] = JsonSchema.String(),
                },
                Required = ["severity", "description"],
                AdditionalProperties = false,
            }),
        },
        required: ["action"]);

    protected override bool IsConcurrencySafeTyped(SubagentArgs args) => true;

    protected override async Task<SubagentToolOutput> ExecuteTyped(SubagentArgs args, ToolRunContext exec)
    {
        var parent = exec.Agent ?? throw new ToolException("NO_AGENT", "this tool requires an owning agent");
        switch (args.Action)
        {
            case "start":
                return await StartAsync(parent, args, exec).ConfigureAwait(false);
            case "send":
                return await SendAsync(parent, args, exec).ConfigureAwait(false);
            case "list":
                return await ListAsync(parent, exec.Signal).ConfigureAwait(false);
            case "interrupt":
                return Interrupt(args);
            default:
                throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown subagent action '{args.Action}'");
        }
    }

    private async Task<SubagentToolOutput> StartAsync(Agent parent, SubagentArgs args, ToolRunContext exec)
    {
        if (string.IsNullOrWhiteSpace(args.Prompt))
            throw new ToolException(ToolErrorCodes.InvalidArgs, "prompt must be non-empty for action 'start'");

        var role = string.IsNullOrWhiteSpace(args.Role) ? "worker" : args.Role.Trim().ToLowerInvariant();
        if (role is not ("worker" or "explorer"))
            throw new ToolException(ToolErrorCodes.InvalidArgs, $"unknown subagent role '{role}' — use 'worker' or 'explorer'");

        var schema = args.OutputSchema is { ValueKind: JsonValueKind.Object } raw ? JsonSchema.Raw(raw.Clone()) : null;
        Action<Agent>? setup = role == "explorer"
            ? child =>
            {
                var tools = child.Ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
                child.Ctx.Effect(tools.Restrict(child.ScopeKey, allow: ReadOnlyToolNames).Dispose);
            }
            : null;
        var persona = !string.IsNullOrWhiteSpace(args.Persona)
            ? args.Persona
            : role == "explorer"
                ? "You are a read-only exploration subagent: inspect files and run read-only commands without modifying the workspace."
                : null;

        var request = new SubagentRequest(
            Prompt: args.Prompt.Trim(),
            Description: args.Description,
            Provider: string.IsNullOrWhiteSpace(args.Provider) ? null : args.Provider,
            Model: string.IsNullOrWhiteSpace(args.Model) ? null : args.Model,
            Persona: persona,
            Setup: setup,
            Continuable: string.Equals(args.Mode, "background", StringComparison.OrdinalIgnoreCase),
            Fork: args.Fork,
            OutputSchema: schema,
            Role: role);

        if (string.Equals(args.Mode, "background", StringComparison.OrdinalIgnoreCase))
        {
            var started = subagents.SpawnBackgroundAsync(parent, request);
            return new SubagentToolOutput("start", SessionId: started.SessionId, Status: started.FinishKind);
        }

        var result = await subagents.SpawnAsync(parent, request, exec.Signal).ConfigureAwait(false);
        return new SubagentToolOutput("start",
            SessionId: result.SessionId,
            Status: result.FinishKind,
            Summary: result.Summary,
            FinishKind: result.FinishKind,
            Structured: result.Structured,
            Diagnostic: result.Diagnostic);
    }

    private async Task<SubagentToolOutput> SendAsync(Agent parent, SubagentArgs args, ToolRunContext exec)
    {
        if (string.IsNullOrWhiteSpace(args.SessionId))
            throw new ToolException(ToolErrorCodes.InvalidArgs, "session_id is required for action 'send'");
        if (string.IsNullOrWhiteSpace(args.Prompt))
            throw new ToolException(ToolErrorCodes.InvalidArgs, "prompt must be non-empty for action 'send'");
        var result = await subagents.ContinueAsync(parent, args.SessionId.Trim(), args.Prompt.Trim(), exec.Signal, exec.AbortSignal).ConfigureAwait(false);
        return new SubagentToolOutput("send",
            SessionId: result.SessionId,
            Status: result.FinishKind,
            Summary: result.Summary,
            FinishKind: result.FinishKind);
    }

    private async Task<SubagentToolOutput> ListAsync(Agent parent, CancellationToken ct)
    {
        var headers = await subagents.ChildrenOfAsync(parent.Id, ct).ConfigureAwait(false);
        var entries = new List<SubagentListEntry>(headers.Count);
        foreach (var header in headers)
        {
            var live = subagents.GetChild(header.Id);
            string status = "settled";
            string? lastSummary = null;
            var running = false;
            var pending = 0;
            long? lastActive = null;
            if (live is not null)
            {
                status = "live";
                lastSummary = LastSummaryOf(live);
                running = live.Status == AgentStatus.Running;
                pending = live.Inbox.NextTurn.Count + live.Inbox.NextStep.Count;
                lastActive = live.Session.LastTime;
            }
            entries.Add(new SubagentListEntry(header.Id, status, lastSummary, header.DelegationDepth, running, pending, lastActive));
        }
        return new SubagentToolOutput("list", Children: entries);
    }

    private SubagentToolOutput Interrupt(SubagentArgs args)
    {
        if (string.IsNullOrWhiteSpace(args.SessionId))
            throw new ToolException(ToolErrorCodes.InvalidArgs, "session_id is required for action 'interrupt'");
        var id = args.SessionId.Trim();
        var child = subagents.GetChild(id)
            ?? throw new ToolException("SUBAGENT_NOT_FOUND", $"no live subagent '{id}'");
        child.Cancel(AgentCancelCause.User());
        return new SubagentToolOutput("interrupt", SessionId: id, Interrupted: true);
    }

    private static string? LastSummaryOf(Agent child)
    {
        for (var i = child.Session.Events.Count - 1; i >= 0; i--)
        {
            var e = child.Session.Events[i];
            if (e.Type != SessionEventTypes.AssistantMessage) continue;
            var payload = SessionEventRead.AssistantMessageOf(e);
            var text = string.Join("\n", payload.Message.Content.OfType<TextBlock>().Select(b => b.Text)).Trim();
            if (text.Length > 0) return text;
        }
        return null;
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(SubagentArgs args, SubagentToolOutput value)
    {
        switch (value.Action)
        {
            case "start":
            {
                var text = value.Diagnostic is { Length: > 0 }
                    ? $"[structured output rejected: {value.Diagnostic}]\n{value.Summary}"
                    : value.Summary is { Length: > 0 } ? value.Summary : $"subagent {value.SessionId} is {value.Status}";
                return [new TextBlock(text)];
            }
            case "send":
                return [new TextBlock(value.Summary ?? "")];
            case "list":
                return [new TextBlock(value.Children is null || value.Children.Count == 0
                    ? "no child agents"
                    : string.Join("\n", value.Children.Select(RenderChild)))];
            case "interrupt":
                return [new TextBlock($"interrupted {value.SessionId}")];
            default:
                return [new TextBlock("(no output)")];
        }
    }

    private static string RenderChild(SubagentListEntry child)
    {
        if (child.Status != "live") return $"{child.SessionId} [settled] depth {child.Depth}";
        var state = child.Running ? "running" : "idle";
        var pending = child.Pending > 0 ? $", {child.Pending} pending" : "";
        return $"{child.SessionId} [live, {state}{pending}] depth {child.Depth}";
    }

    protected override ToolCallView? PresentCallTyped(SubagentArgs args) => args.Action switch
    {
        "start" => new()
        {
            Card = "generic",
            Kind = "other",
            Title = args.Role is "explorer" ? "Explore subagent" : "Subagent",
            Description = args.Description ?? (args.Prompt is { Length: > 80 } p ? p[..80] : args.Prompt),
        },
        "send" => new() { Card = "generic", Kind = "other", Title = $"Subagent → {args.SessionId}", Description = args.Prompt is { Length: > 80 } p ? p[..80] : args.Prompt },
        "list" => new() { Card = "generic", Kind = "other", Title = "List subagents" },
        "interrupt" => new() { Card = "generic", Kind = "other", Title = $"Interrupt {args.SessionId}" },
        _ => new() { Card = "generic", Kind = "other", Title = $"subagent {args.Action}" },
    };
}

/// <summary>Mounts the consolidated subagent delegation tool.</summary>
public sealed class SubagentToolsPlugin : HarnessPlugin
{
    public override string Name => "subagent-tools";
    public override string[] Inject { get; } = [ToolRuntime.ServiceKey, SubagentService.ServiceKey];

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        var subagents = ctx.TryGet<SubagentService>(SubagentService.ServiceKey) ?? SubagentService.Mount(ctx);
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
        ctx.Effect(tools.Register(new SubagentTool(subagents)).Dispose);
        return Task.CompletedTask;
    }
}
