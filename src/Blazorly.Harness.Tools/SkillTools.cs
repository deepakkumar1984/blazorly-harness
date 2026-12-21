using System.Text;
using System.Text.RegularExpressions;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record SkillSummary(string Name, string Description);

/// <summary>
/// Scans skill roots for &lt;dir&gt;/SKILL.md files: frontmatter between leading --- lines supplies
/// name and description; the body is the full instruction markdown. Cached by root/file timestamps
/// so per-step prompt assembly does not re-read every SKILL.md from disk.
/// </summary>
public sealed class SkillsService(params string[] roots)
{
    private readonly object _cacheGate = new();
    private string? _cacheFingerprint;
    private IReadOnlyList<SkillSummary>? _cachedList;

    public IReadOnlyList<string> Roots { get; } = roots;

    /// <summary>Skill discovery roots, in precedence order (first hit wins on name
    /// collisions): the harness-native folder, the shared ~/.agents convention (the
    /// same SKILL.md format other agent tools read, so one collection serves them all),
    /// and a project-local folder.</summary>
    public static string[] DefaultRoots(string? home = null) =>
    [
        Path.Combine(home ?? Environment.GetEnvironmentVariable("BLAZORLY_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blazorly"), "skills"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agents", "skills"),
        Path.Combine(Environment.CurrentDirectory, ".blazorly", "skills"),
    ];

    public bool HasAny() => List().Count > 0;

    public IReadOnlyList<SkillSummary> List()
    {
        var fingerprint = ComputeFingerprint();
        lock (_cacheGate)
        {
            if (_cachedList is not null && string.Equals(_cacheFingerprint, fingerprint, StringComparison.Ordinal))
                return _cachedList;
        }

        var byName = new Dictionary<string, SkillSummary>(StringComparer.Ordinal);
        foreach (var root in Roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                var file = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(file)) continue;
                var (name, description) = ParseFrontmatter(File.ReadAllLines(file));
                if (name is null || name.Length == 0) continue;
                byName.TryAdd(name, new SkillSummary(name, description ?? ""));
            }
        }
        IReadOnlyList<SkillSummary> result = [.. byName.Values.OrderBy(s => s.Name, StringComparer.Ordinal)];
        lock (_cacheGate)
        {
            _cacheFingerprint = fingerprint;
            _cachedList = result;
        }
        return result;
    }

    private string ComputeFingerprint()
    {
        var sb = new StringBuilder();
        foreach (var root in Roots)
        {
            if (!Directory.Exists(root))
            {
                sb.Append(root).Append(":0;");
                continue;
            }
            sb.Append(root).Append(':').Append(Directory.GetLastWriteTimeUtc(root).Ticks).Append(':');
            foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                var file = Path.Combine(dir, "SKILL.md");
                if (File.Exists(file))
                    sb.Append(Path.GetFileName(dir)).Append('=').Append(File.GetLastWriteTimeUtc(file).Ticks).Append(',');
            }
            sb.Append(';');
        }
        return sb.ToString();
    }

    /// <summary>Ranked lexical search over name + description. Empty query returns
    /// everything by name; otherwise every query token must appear in the name or
    /// description (case-insensitive), name hits ranking first.</summary>
    public IReadOnlyList<SkillSummary> Search(string query, int limit = 10)
    {
        var all = List();
        query = (query ?? "").Trim();
        if (query.Length == 0) return all.Take(Math.Max(1, limit)).ToList();
        var tokens = query.Split([' ', '\t', ',', ';', '/', '-'], StringSplitOptions.RemoveEmptyEntries);
        var ranked = new List<(SkillSummary Skill, int Score)>();
        foreach (var skill in all)
        {
            var score = 0;
            var matchedAll = true;
            foreach (var rawToken in tokens)
            {
                var token = rawToken.Trim();
                if (token.Length == 0) continue;
                var inName = skill.Name.Contains(token, StringComparison.OrdinalIgnoreCase);
                var inDesc = skill.Description.Contains(token, StringComparison.OrdinalIgnoreCase);
                if (!inName && !inDesc) { matchedAll = false; break; }
                score += inName ? 3 : 0;
                score += inDesc ? 1 : 0;
                if (string.Equals(skill.Name, token, StringComparison.OrdinalIgnoreCase)) score += 5;
            }
            if (matchedAll) ranked.Add((skill, score));
        }
        return [.. ranked
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Skill.Name, StringComparer.Ordinal)
            .Take(Math.Max(1, limit))
            .Select(r => r.Skill)];
    }

    public string? ReadBody(string name)
    {
        foreach (var root in Roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var file = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(file)) continue;
                var (found, _) = ParseFrontmatter(File.ReadAllLines(file));
                if (string.Equals(found, name, StringComparison.OrdinalIgnoreCase))
                    return File.ReadAllText(file);
            }
        }
        return null;
    }

    private static (string? Name, string? Description) ParseFrontmatter(string[] lines)
    {
        if (lines.Length == 0 || lines[0].Trim() != "---") return (null, null);
        string? name = null;
        string? description = null;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim() == "---") break;
            if (name is null && line.StartsWith("name:", StringComparison.Ordinal))
                name = CleanScalar(line["name:".Length..]);
            else if (description is null && line.StartsWith("description:", StringComparison.Ordinal))
                description = CleanScalar(line["description:".Length..]);
        }
        return (name, description);
    }

    /// <summary>Frontmatter is a tiny YAML subset here, but skill authors commonly wrap a
    /// quoted description (especially when it contains a colon). Do not leak those quotes into
    /// the slash menu or the model's skill search results.</summary>
    private static string CleanScalar(string value)
    {
        value = value.Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal)
                .Replace("\\\\", "\\", StringComparison.Ordinal);
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return value;
    }
}

public sealed record SkillArgs(string? Name = null, string? Query = null, int? Limit = null);

public sealed record SkillOutput(
    string Mode, // "load" | "search"
    string? Name = null,
    string? Description = null,
    string? Body = null,
    IReadOnlyList<SkillSummary>? Matches = null,
    int? TotalInstalled = null);

/// <summary>skill: search installed skills by keyword or load one skill's full instruction markdown by name.</summary>
public sealed class SkillTool(SkillsService skills) : ToolDefinition<SkillArgs, SkillOutput>
{
    public const int MaxLimit = 20;

    public override string Name => "skill";

    public override string Description =>
        "Search or load installed skills. Pass 'query' (or omit args to list all) to find matching skill names/descriptions, "
        + "or pass 'name' to load a skill's full instructions before starting the task it covers.";

    public override bool IsAvailable => skills.HasAny();

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["name"] = JsonSchema.String("Exact skill name to load full instructions."),
            ["query"] = JsonSchema.String("Keywords to search skill names and descriptions. Empty or omitted lists skills."),
            ["limit"] = JsonSchema.Integer("Max matches when searching (default 10, max 20)."),
        });

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["mode"] = JsonSchema.String(),
            ["name"] = JsonSchema.String(),
            ["description"] = JsonSchema.String(),
            ["body"] = JsonSchema.String(),
            ["matches"] = JsonSchema.Array(new JsonSchema.Schema
            {
                Type = "object",
                Properties = new Dictionary<string, JsonSchema.Schema>
                {
                    ["name"] = JsonSchema.String(),
                    ["description"] = JsonSchema.String(),
                },
                Required = ["name", "description"],
                AdditionalProperties = false,
            }),
            ["totalInstalled"] = JsonSchema.Integer(),
        },
        required: ["mode"]);

    protected override bool IsConcurrencySafeTyped(SkillArgs args) => true;

    protected override Task<SkillOutput> ExecuteTyped(SkillArgs args, ToolRunContext exec)
    {
        if (!string.IsNullOrWhiteSpace(args.Name))
        {
            var requested = args.Name.Trim();
            var summary = skills.List().FirstOrDefault(s => string.Equals(s.Name, requested, StringComparison.OrdinalIgnoreCase));
            if (summary is null)
                throw new ToolException("UNKNOWN_SKILL", $"no skill named '{requested}' is installed");
            var body = skills.ReadBody(summary.Name)
                ?? throw new ToolException("UNKNOWN_SKILL", $"skill '{summary.Name}' could not be read");
            return Task.FromResult(new SkillOutput("load", Name: summary.Name, Description: summary.Description, Body: body));
        }

        var limit = Math.Clamp(args.Limit ?? 10, 1, MaxLimit);
        var matches = skills.Search(args.Query ?? "", limit);
        return Task.FromResult(new SkillOutput("search", Matches: matches, TotalInstalled: skills.List().Count));
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(SkillArgs args, SkillOutput output)
    {
        if (output.Mode == "load") return [new TextBlock(output.Body ?? "")];
        if (output.Matches is null || output.Matches.Count == 0)
            return [new TextBlock($"No skills match '{args.Query ?? ""}' ({output.TotalInstalled ?? 0} installed).")];
        var builder = new StringBuilder();
        foreach (var match in output.Matches)
            builder.Append("- ").Append(match.Name).Append(": ").AppendLine(match.Description);
        return [new TextBlock(builder.ToString().TrimEnd())];
    }

    protected override ToolCallView? PresentCallTyped(SkillArgs args) => !string.IsNullOrWhiteSpace(args.Name)
        ? new() { Card = "generic", Kind = "read", Title = args.Name, Description = "load skill instructions" }
        : new() { Card = "generic", Kind = "search", Title = args.Query ?? "*", Description = "search skills" };
}

/// <summary>Mounts the unified skill tool plus a fixed-size system-prompt pointer.
/// Both the tool and pointer stay hidden when zero skills are installed.</summary>
public sealed class SkillPlugin : HarnessPlugin
{
    // The same whitespace-bounded `/name` shape the DSH skill gesture uses. A slash plus
    // non-boundary text (`/usr/bin`, `5/8`) is never a skill invocation.
    private static readonly Regex SkillGesture = new(
        @"(^|\s)/([a-z0-9]+(?:-[a-z0-9]+)*)(?=\s|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public override string Name => "skills";
    public override string[] Inject { get; } = ["tools", "systemPrompt"];

    public SkillsService Skills { get; }

    public SkillPlugin() : this(new SkillsService(SkillsService.DefaultRoots())) { }

    public SkillPlugin(SkillsService skills) => Skills = skills;

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        ctx.Provide("skills", Skills);
        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new SkillTool(Skills)).Dispose);
        var prompt = ctx.Get<Core.SystemPrompt.SystemPromptService>("systemPrompt");
        var section = prompt.RegisterSection("skills", 108, c => c.HasTool("skill") ? RenderPointer(Skills.List().Count) : "");
        ctx.Effect(section.Dispose);
        // A user's `/skill-name request` is a deterministic load gesture, not a request that
        // depends on the model deciding to call the skill tool. This belongs in pre-step (the
        // same boundary as DSH): the instruction body is appended to the claimed batch for this
        // step, closest to the answer, so the model receives it exactly once and can act on it.
        ctx.OnWaterfall<PreStepEvent, List<Message>, PreStepDecision>("agent/pre-step",
            async (payload, value, next, ct) =>
            {
                var decision = await next(value).ConfigureAwait(false);
                if (decision.Kind != PreStepDecision.EnterKind) return decision;
                var names = InvokedSkillNames(payload.Messages);
                if (names.Count == 0) return decision;
                var injections = new List<Message>(names.Count);
                foreach (var name in names)
                {
                    var summary = Skills.List().FirstOrDefault(s =>
                        string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (summary is null) continue; // an unknown gesture stays ordinary prose
                    var body = Skills.ReadBody(summary.Name);
                    if (string.IsNullOrWhiteSpace(body)) continue;
                    injections.Add(new Message(
                        Ids.NewMessageId(), "user",
                        [new TextBlock($"<skill_content name=\"{summary.Name}\">\n{body}\n</skill_content>\n\n"
                            + "The user invoked this skill directly. Follow its instructions for their request; do not call the skill tool to reload it.")],
                        MessageSource.FromPlugin("skill-invocation", "instructions")));
                }
                return injections.Count == 0
                    ? decision
                    : decision with { Messages = [.. decision.Messages, .. injections] };
            });
        return Task.CompletedTask;
    }

    /// <summary>Direct-user text only, in first-seen order. Plugin/tool messages cannot forge a
    /// skill gesture. One slash name per whitespace-bounded token, deduplicated by name.</summary>
    internal static IReadOnlyList<string> InvokedSkillNames(IEnumerable<Message> messages)
    {
        var names = new List<string>();
        foreach (var message in messages)
        {
            if (message.Source.Kind != "user") continue;
            foreach (var block in message.Content.OfType<TextBlock>())
            {
                foreach (Match match in SkillGesture.Matches(block.Text))
                {
                    var name = match.Groups[2].Value;
                    if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
                }
            }
        }
        return names;
    }

    public static string RenderPointer(int installed)
    {
        if (installed == 0) return "";
        return $"{installed} skills installed. Call skill with query keywords to find one, "
            + "then skill with its name to load full instructions before starting the task it covers.";
    }

    public static string RenderCatalog(IReadOnlyList<SkillSummary> skills) => RenderPointer(skills.Count);
}
