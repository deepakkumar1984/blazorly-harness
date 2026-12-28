using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Tools;

public sealed record ToolSearchArgs(string? Query = null, int? Limit = null);

public sealed record ToolSearchEntry(string Name, string Description, JsonElement Parameters);

public sealed record ToolSearchOutput(IReadOnlyList<ToolSearchEntry> Matches, int TotalDeferred);

/// <summary>
/// tool_search: cache-safe discovery over deferred tools (MCP servers and deferred extensions).
/// Keeps the wire tools array immutable across turns while scaling to hundreds of tools.
/// </summary>
public sealed class ToolSearchTool(ToolRuntime runtime) : ToolDefinition<ToolSearchArgs, ToolSearchOutput>
{
    public const string ToolName = "tool_search";
    public const int MaxLimit = 25;

    public override string Name => ToolName;

    public override string Description =>
        "Search deferred on-demand tools (such as MCP server tools) by keyword to inspect their exact names, "
        + "descriptions, and parameter schemas. Omit query to list available deferred tools. Run matches via tool_invoke.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["query"] = JsonSchema.String("Keywords to match tool names, servers, or descriptions. Empty lists deferred tools."),
            ["limit"] = JsonSchema.Integer("Maximum matches to return (default 10, max 25)."),
        });

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["matches"] = JsonSchema.Array(new JsonSchema.Schema
            {
                Type = "object",
                Properties = new Dictionary<string, JsonSchema.Schema>
                {
                    ["name"] = JsonSchema.String(),
                    ["description"] = JsonSchema.String(),
                    ["parameters"] = new JsonSchema.Schema(),
                },
                Required = ["name", "description", "parameters"],
                AdditionalProperties = false,
            }),
            ["totalDeferred"] = JsonSchema.Integer(),
        },
        required: ["matches", "totalDeferred"]);

    protected override bool IsConcurrencySafeTyped(ToolSearchArgs args) => true;

    protected override Task<ToolSearchOutput> ExecuteTyped(ToolSearchArgs args, ToolRunContext exec)
    {
        var deferred = runtime.DeferredDefinitions(exec.Agent?.ScopeKey);
        var limit = Math.Clamp(args.Limit ?? 10, 1, MaxLimit);
        var query = (args.Query ?? "").Trim();

        IReadOnlyList<ToolDefinition> matched;
        if (query.Length == 0)
        {
            matched = deferred.Take(limit).ToList();
        }
        else
        {
            var tokens = query.Split([' ', '\t', ',', ';', '/', '-', '_'], StringSplitOptions.RemoveEmptyEntries);
            var ranked = new List<(ToolDefinition Tool, int Score)>();
            foreach (var tool in deferred)
            {
                var score = 0;
                var allMatched = true;
                var groupLabel = ToolGroups.Of(tool.Name).Label;
                foreach (var token in tokens)
                {
                    var inName = tool.Name.Contains(token, StringComparison.OrdinalIgnoreCase);
                    var inDesc = tool.Description.Contains(token, StringComparison.OrdinalIgnoreCase);
                    var inGroup = groupLabel.Contains(token, StringComparison.OrdinalIgnoreCase);
                    if (!inName && !inDesc && !inGroup) { allMatched = false; break; }
                    if (inName) score += 3;
                    if (inGroup) score += 2;
                    if (inDesc) score += 1;
                }
                if (allMatched) ranked.Add((tool, score));
            }
            matched = ranked
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.Tool.Name, StringComparer.Ordinal)
                .Take(limit)
                .Select(r => r.Tool)
                .ToList();
        }

        var entries = matched
            .Select(t => new ToolSearchEntry(t.Name, t.Description, t.Parameters.ToJson()))
            .ToList();
        return Task.FromResult(new ToolSearchOutput(entries, deferred.Count));
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(ToolSearchArgs args, ToolSearchOutput output)
    {
        if (output.Matches.Count == 0)
            return [new TextBlock($"No deferred tools match '{args.Query ?? ""}' ({output.TotalDeferred} available).")];
        var sb = new StringBuilder();
        foreach (var entry in output.Matches)
        {
            sb.Append("## ").AppendLine(entry.Name);
            if (!string.IsNullOrWhiteSpace(entry.Description)) sb.AppendLine(entry.Description);
            sb.Append("parameters: ").AppendLine(entry.Parameters.GetRawText());
            sb.AppendLine();
        }
        return [new TextBlock(sb.ToString().TrimEnd())];
    }

    protected override ToolCallView? PresentCallTyped(ToolSearchArgs args) => new()
    {
        Card = "generic",
        Kind = "search",
        Title = args.Query ?? "*",
        Description = "search deferred tools",
    };
}

public sealed record ToolInvokeArgs(string Name, JsonElement? Arguments = null);

public sealed record ToolInvokeOutput(string Name, string Rendered);

/// <summary>
/// tool_invoke: executes a deferred tool through the full guarded ToolRuntime pipeline
/// (pre-execute, approval, monotonic guards, timeout, post-execute, spill, compression).
/// </summary>
public sealed class ToolInvokeTool(ToolRuntime runtime) : ToolDefinition<ToolInvokeArgs, ToolInvokeOutput>
{
    public const string ToolName = "tool_invoke";

    private static readonly JsonElement EmptyArgs = JsonDocument.Parse("{}").RootElement.Clone();

    public override string Name => ToolName;

    public override string Description =>
        "Invoke an on-demand/deferred tool discovered via tool_search. Executes through the normal permission and guard pipeline.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["name"] = JsonSchema.String("Exact tool name returned by tool_search."),
            ["arguments"] = new JsonSchema.Schema { Type = "object", Description = "Arguments matching the target tool's parameters schema." },
        },
        required: ["name"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["name"] = JsonSchema.String(),
            ["rendered"] = JsonSchema.String(),
        },
        required: ["name", "rendered"]);

    protected override bool IsConcurrencySafeTyped(ToolInvokeArgs args)
    {
        if (string.IsNullOrWhiteSpace(args.Name) || args.Name is ToolName or ToolSearchTool.ToolName)
            return false;
        var target = runtime.Get(args.Name, null);
        return target is not null && target.IsConcurrencySafe(args.Arguments ?? EmptyArgs);
    }

    public override bool IsConcurrencySafe(JsonElement args)
    {
        // The caller's workspace decides which project-scoped target runs; without scope info,
        // execute exclusively so a parallel batch never races a stateful MCP server.
        return false;
    }

    protected override async Task<ToolInvokeOutput> ExecuteTyped(ToolInvokeArgs args, ToolRunContext exec)
    {
        var name = args.Name?.Trim() ?? "";
        if (name.Length == 0 || name is ToolName or ToolSearchTool.ToolName)
            throw new ToolException(ToolErrorCodes.InvalidArgs, "provide a valid target tool name");

        var target = runtime.Get(name, exec.Agent?.ScopeKey);
        if (target is null)
            throw new ToolException(ToolErrorCodes.UnknownTool, $"tool '{name}' is not available");

        var targetArgs = args.Arguments is { ValueKind: JsonValueKind.Object } obj ? obj : EmptyArgs;
        var result = await runtime.Execute(new ToolExecutionInput
        {
            Name = name,
            Arguments = targetArgs,
            CallId = Ids.NewCallId(),
            Signal = exec.Signal,
            Agent = exec.Agent,
            DeferContextAsync = exec.DeferContextAsync,
            ConcludeTurn = exec.ConcludeTurn,
        }).ConfigureAwait(false);

        var text = string.Join("\n", result.Content.OfType<TextBlock>().Select(b => b.Text));
        if (result.IsError)
            throw new ToolException(result.Error?.Info?.Code ?? "TOOL_FAILED", text.Length > 0 ? text : result.Error?.Message ?? "tool failed");

        return new ToolInvokeOutput(name, text);
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(ToolInvokeArgs args, ToolInvokeOutput output)
        => [new TextBlock(output.Rendered.Length > 0 ? output.Rendered : "(no output)")];

    protected override ToolCallView? PresentCallTyped(ToolInvokeArgs args) => new()
    {
        Card = "generic",
        Kind = "other",
        Title = args.Name,
        Description = "invoke deferred tool",
    };
}
