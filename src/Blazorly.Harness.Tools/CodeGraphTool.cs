using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record CodeGraphArgs
{
    [JsonPropertyName("operation")]
    public string Operation { get; init; } = "explore";

    [JsonPropertyName("query")]
    public string? Query { get; init; }

    [JsonPropertyName("symbol")]
    public string? Symbol { get; init; }

    [JsonPropertyName("file")]
    public string? File { get; init; }

    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    [JsonPropertyName("path")]
    public string? Path { get; init; }

    [JsonPropertyName("pattern")]
    public string? Pattern { get; init; }

    [JsonPropertyName("format")]
    public string? Format { get; init; }

    [JsonPropertyName("limit")]
    public int? Limit { get; init; }

    [JsonPropertyName("offset")]
    public int? Offset { get; init; }

    [JsonPropertyName("maxFiles")]
    public int? MaxFiles { get; init; }

    [JsonPropertyName("depth")]
    public int? Depth { get; init; }

    [JsonPropertyName("line")]
    public int? Line { get; init; }

    [JsonPropertyName("maxDepth")]
    public int? MaxDepth { get; init; }

    [JsonPropertyName("includeCode")]
    public bool? IncludeCode { get; init; }

    [JsonPropertyName("symbolsOnly")]
    public bool? SymbolsOnly { get; init; }

    [JsonPropertyName("includeMetadata")]
    public bool? IncludeMetadata { get; init; }

    [JsonPropertyName("reindex")]
    public bool? Reindex { get; init; }
}

public sealed record CodeGraphOutput(
    [property: JsonPropertyName("operation")] string Operation,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("isError")] bool IsError);

/// <summary>code_graph: multi-language code knowledge graph backed by a local CodeGraph sidecar.</summary>
public sealed class CodeGraphTool(CodeGraphSidecarService service) : ToolDefinition<CodeGraphArgs, CodeGraphOutput>
{
    private static readonly HashSet<string> Operations =
        ["explore", "search", "node", "callers", "callees", "impact", "files", "status"];

    public override string Name => "code_graph";

    public override string Description =>
        "Multi-language code graph (TypeScript/JavaScript, Python, PHP, C#, Go, Rust, Java, Ruby, C/C++, Swift, etc.) from a local "
        + "tree-sitter index — calls, inheritance, imports, instantiation, HTTP routes. "
        + "operation='explore' is the primary call for 'how does X work', architecture, or before editing: pass symbol/file names or a short "
        + "question in query and get verbatim on-disk source of the relevant symbols grouped by file plus call paths and blast radius in ONE call "
        + "(treat returned source as already Read — do not re-open those files with read). "
        + "Other operations: 'callers'/'callees' (pass symbol, optional file/limit), 'impact' (symbol, optional depth), "
        + "'search' (query, optional kind/limit — locations only), 'node' (symbol with includeCode=true, OR file to read a file with blast radius), "
        + "'files' (indexed file tree; optional path/pattern/format), 'status' (index health). "
        + "Builds the index automatically on first use and keeps it synced as files change. Set reindex=true to force a sync first.";

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["operation"] = JsonSchema.String("Graph query to run. Use 'explore' first for most questions.",
                values: EnumValues("explore", "search", "node", "callers", "callees", "impact", "files", "status")),
            ["query"] = JsonSchema.String("For explore/search: symbol names, file names, or a short natural-language question."),
            ["symbol"] = JsonSchema.String("For callers/callees/impact/node: function, method, class, or symbol name."),
            ["file"] = JsonSchema.String("Narrow symbol lookup to this file (path or suffix), or for operation='node' the file to read."),
            ["kind"] = JsonSchema.String("For search: filter node kind (function, method, class, interface, variable, route, component)."),
            ["limit"] = JsonSchema.Integer("Maximum results (callers/callees/search/node lines)."),
            ["offset"] = JsonSchema.Integer("Skip N results (pagination) or 1-based start line for node file reads."),
            ["maxFiles"] = JsonSchema.Integer("For explore: maximum files of source to include (1-20)."),
            ["depth"] = JsonSchema.Integer("For impact: dependency traversal depth (default 2)."),
            ["line"] = JsonSchema.Integer("For node symbol mode: disambiguate to definition at/near this 1-based line."),
            ["path"] = JsonSchema.String("For files: only files under this relative directory."),
            ["pattern"] = JsonSchema.String("For files: glob pattern filter, e.g. '*.ts' or '*.py'."),
            ["format"] = JsonSchema.String("For files: output format.", values:
                EnumValues("tree", "flat", "grouped", "package")),
            ["maxDepth"] = JsonSchema.Integer("For files: maximum directory depth to display."),
            ["includeCode"] = JsonSchema.Boolean("For node symbol mode: include full verbatim body (default false)."),
            ["symbolsOnly"] = JsonSchema.Boolean("For node file mode: symbol outline + dependents instead of full source."),
            ["includeMetadata"] = JsonSchema.Boolean("For files: include language and symbol counts."),
            ["reindex"] = JsonSchema.Boolean("Run an incremental index sync before answering (default false; file watcher keeps it fresh)."),
        },
        required: ["operation"]);

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["operation"] = JsonSchema.String(),
            ["text"] = JsonSchema.String(),
            ["isError"] = JsonSchema.Boolean(),
        },
        required: ["operation", "text", "isError"]);

    public override int? TimeoutMs => null;

    protected override async Task<CodeGraphOutput> ExecuteTyped(CodeGraphArgs args, ToolRunContext exec)
    {
        if (!Operations.Contains(args.Operation))
            throw new ToolException("INVALID_ARGS", $"unknown code_graph operation '{args.Operation}'");

        var root = exec.Agent?.Session.Header.Cwd ?? Directory.GetCurrentDirectory();
        root = Path.GetFullPath(root);
        if (!CodeGraphSidecarService.IsSafeIndexRoot(root))
            throw new ToolException("INVALID_ARGS", $"code_graph needs a project workspace folder, not '{root}' (filesystem root or home directory).");

        if (args.Reindex == true && CodeGraphSidecarService.HasIndexFiles(root))
            await service.RunIndexAsync(root, "incremental", null, exec.Signal).ConfigureAwait(false);

        if (args.Operation == "status" && !CodeGraphSidecarService.HasIndexFiles(root) && args.Reindex != true)
        {
            return new CodeGraphOutput("status",
                "No code graph index has been built for this workspace yet. Call code_graph with operation='explore' or 'search' to build it automatically, "
                + "or open /graph and click Build index.", false);
        }

        var mcpTool = "codegraph_" + args.Operation;
        var mcpArgs = BuildMcpArguments(args);
        var result = await service.GetMcpClient()
            .CallToolAsync(mcpTool, mcpArgs, root, ensureIndexed: true, exec.Signal, service.Options.CallTimeoutMs)
            .ConfigureAwait(false);

        var text = result.Text.Length > 0 ? result.Text : "No results.";
        if (result.IsError)
            throw new ToolException("CODEGRAPH_QUERY_FAILED", text);

        return new CodeGraphOutput(args.Operation, text, false);
    }

    private static Dictionary<string, object?> BuildMcpArguments(CodeGraphArgs args)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal);
        void PutString(string key, string? v) { if (!string.IsNullOrWhiteSpace(v)) d[key] = v; }
        void PutInt(string key, int? v, int min = 0, int max = int.MaxValue)
        {
            if (v is { } n) d[key] = Math.Clamp(n, min, max);
        }

        switch (args.Operation)
        {
            case "explore":
                RequireNonEmpty(args.Query, "query", "explore");
                d["query"] = args.Query;
                PutInt("maxFiles", args.MaxFiles, 1, 20);
                break;
            case "search":
                RequireNonEmpty(args.Query, "query", "search");
                d["query"] = args.Query;
                PutString("kind", args.Kind);
                PutInt("limit", args.Limit, 1, 200);
                break;
            case "callers":
            case "callees":
                RequireNonEmpty(args.Symbol, "symbol", args.Operation);
                d["symbol"] = args.Symbol;
                PutString("file", args.File);
                PutInt("limit", args.Limit, 1, 200);
                PutInt("offset", args.Offset, 0);
                break;
            case "impact":
                RequireNonEmpty(args.Symbol, "symbol", "impact");
                d["symbol"] = args.Symbol;
                PutString("file", args.File);
                PutInt("depth", args.Depth, 1, 10);
                break;
            case "node":
                if (string.IsNullOrWhiteSpace(args.Symbol) && string.IsNullOrWhiteSpace(args.File))
                    throw new ToolException("INVALID_ARGS", "code_graph operation='node' requires 'symbol' or 'file'.");
                PutString("symbol", args.Symbol);
                PutString("file", args.File);
                if (args.IncludeCode is { } ic) d["includeCode"] = ic;
                if (args.SymbolsOnly is { } so) d["symbolsOnly"] = so;
                PutInt("offset", args.Offset, 1);
                PutInt("limit", args.Limit, 1, 2000);
                PutInt("line", args.Line, 1);
                break;
            case "files":
                PutString("path", args.Path);
                PutString("pattern", args.Pattern);
                PutString("format", args.Format);
                PutInt("maxDepth", args.MaxDepth, 1);
                if (args.IncludeMetadata is { } im) d["includeMetadata"] = im;
                break;
            case "status":
                break;
        }
        return d;
    }

    private static List<JsonElement> EnumValues(params string[] values)
        => values.Select(v => JsonSerializer.SerializeToElement(v)).ToList();

    private static void RequireNonEmpty(string? value, string name, string op)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ToolException("INVALID_ARGS", $"code_graph operation='{op}' requires '{name}'.");
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(CodeGraphArgs args, CodeGraphOutput output)
        => [new TextBlock(output.Text)];

    protected override ToolCallView? PresentCallTyped(CodeGraphArgs args) => new()
    {
        Card = "generic",
        Kind = "search",
        Title = args.Operation switch
        {
            "explore" => $"graph explore: {TruncateLabel(args.Query ?? "", 50)}",
            "search" => $"graph search: {TruncateLabel(args.Query ?? "", 50)}",
            "callers" => $"callers of {args.Symbol}",
            "callees" => $"callees of {args.Symbol}",
            "impact" => $"impact of {args.Symbol}",
            "node" => $"graph node: {args.Symbol ?? args.File}",
            _ => $"graph {args.Operation}",
        },
    };

    private static string TruncateLabel(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

public sealed class CodeGraphPlugin(CodeGraphSidecarService service) : HarnessPlugin
{
    public override string Name => "code-graph";
    public override string[] Inject { get; } = ["tools", SystemPromptService.ServiceKey];

    public CodeGraphSidecarService Service { get; } = service;

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        ctx.Provide(CodeGraphSidecarService.ServiceKey, Service);
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey);
        var registration = tools.Register(new CodeGraphTool(Service));
        ctx.Effect(registration.Dispose);

        var prompt = ctx.Get<SystemPromptService>(SystemPromptService.ServiceKey);
        var section = prompt.RegisterContext("code-graph", 26, context =>
            context.HasTool("code_graph")
                ? "Code graph tool available: `code_graph` (multi-language pre-indexed symbol/call graph). "
                  + "Prefer `code_graph` operation='explore' over grep/read loops when asking how code works or locating where to edit — "
                  + "it returns verbatim current source of relevant symbols with callers/callees and blast radius in one call. "
                  + "Use callers/callees/impact to trace dependencies before changing a symbol."
                : "");
        ctx.Effect(section.Dispose);
        ctx.Effect(Service.DisposeAsync);
        return Task.CompletedTask;
    }
}
