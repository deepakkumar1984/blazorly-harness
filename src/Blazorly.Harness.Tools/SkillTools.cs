using System.Text;
using System.Text.RegularExpressions;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tools;

public sealed record SkillSummary(string Name, string Description);

public sealed record SkillEntry(string Name, string Description, string Dir, string FilePath);

public sealed record LoadedSkill(string Name, string Description, string Dir, string Body);

/// <summary>
/// Scans skill roots for &lt;dir&gt;/SKILL.md files: frontmatter between leading --- lines supplies
/// name and description; the body is the instruction markdown after frontmatter. Entries are
/// cached by root/file timestamps so per-step prompt assembly does not re-read every SKILL.md.
/// </summary>
public sealed class SkillsService
{
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, (string Fingerprint, IReadOnlyList<SkillEntry> Entries)> _cache = new(StringComparer.Ordinal);
    private readonly string[] _roots;
    private readonly bool _includeWorkspaceRoots;

    public SkillsService(params string[] roots) : this(roots, includeWorkspaceRoots: false) { }

    public SkillsService(IEnumerable<string> roots, bool includeWorkspaceRoots)
    {
        _roots = roots.ToArray();
        _includeWorkspaceRoots = includeWorkspaceRoots;
    }

    public IReadOnlyList<string> Roots => _roots;

    /// <summary>Global skill roots, in precedence order: the harness-native folder and the
    /// shared ~/.agents convention (the same SKILL.md format other agent tools read). Project
    /// roots are per session workspace, not process cwd, and are layered ahead of these in
    /// <see cref="EffectiveRoots"/> when workspace roots are enabled.</summary>
    public static string[] DefaultRoots(string? home = null) =>
    [
        Path.Combine(home ?? Environment.GetEnvironmentVariable("BLAZORLY_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blazorly"), "skills"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agents", "skills"),
    ];

    /// <summary>Roots for one workspace: project-local .blazorly/skills and .agents/skills
    /// (project wins name collisions) ahead of global roots. Workspace roots are skipped when
    /// disabled so isolated eval runs (--isolated-skills) never leak ambient skills.</summary>
    public IReadOnlyList<string> EffectiveRoots(string? workspaceRoot)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? root)
        {
            if (string.IsNullOrWhiteSpace(root)) return;
            var full = Path.GetFullPath(root);
            if (seen.Add(full)) result.Add(full);
        }
        if (_includeWorkspaceRoots && !string.IsNullOrWhiteSpace(workspaceRoot))
        {
            Add(Path.Combine(workspaceRoot, ".blazorly", "skills"));
            Add(Path.Combine(workspaceRoot, ".agents", "skills"));
        }
        foreach (var root in _roots) Add(root);
        return result;
    }

    public bool HasAny() => Entries().Count > 0;

    public IReadOnlyList<SkillSummary> List(string? workspaceRoot = null)
        => [.. Entries(workspaceRoot).Select(e => new SkillSummary(e.Name, e.Description))];

    public IReadOnlyList<SkillEntry> Entries(string? workspaceRoot = null)
    {
        var roots = EffectiveRoots(workspaceRoot);
        var key = string.Join("\n", roots);
        var fingerprint = ComputeFingerprint(roots);
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(key, out var cached)
                && string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal))
                return cached.Entries;
        }

        var byName = new Dictionary<string, SkillEntry>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
            {
                var file = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(file)) continue;
                var (name, description) = ParseFrontmatter(File.ReadAllLines(file));
                if (name is null || name.Length == 0) continue;
                byName.TryAdd(name, new SkillEntry(name, description ?? "", Path.GetFullPath(dir), Path.GetFullPath(file)));
            }
        }
        IReadOnlyList<SkillEntry> result = [.. byName.Values.OrderBy(s => s.Name, StringComparer.Ordinal)];
        lock (_cacheGate)
        {
            if (_cache.Count >= 64) _cache.Clear();
            _cache[key] = (fingerprint, result);
        }
        return result;
    }

    public SkillEntry? Find(string name, string? workspaceRoot = null)
        => Entries(workspaceRoot).FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string ComputeFingerprint(IReadOnlyList<string> roots)
    {
        var sb = new StringBuilder();
        foreach (var root in roots)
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

    /// <summary>Ranked lexical search over name + description. Empty query returns everything
    /// by name; otherwise skills matching any query token rank by weighted token hits (name
    /// hits outweigh description hits, exact name hits rank first) so natural-language queries
    /// with extra words still surface relevant skills.</summary>
    public IReadOnlyList<SkillSummary> Search(string query, int limit = 10, string? workspaceRoot = null)
    {
        var all = List(workspaceRoot);
        query = (query ?? "").Trim();
        if (query.Length == 0) return all.Take(Math.Max(1, limit)).ToList();
        var tokens = Regex.Split(query.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+")
            .Where(t => t.Length > 0)
            .Distinct()
            .ToArray();
        if (tokens.Length == 0) return all.Take(Math.Max(1, limit)).ToList();

        var ranked = new List<(SkillSummary Skill, int Score)>();
        foreach (var skill in all)
        {
            var score = 0;
            foreach (var token in tokens)
            {
                var inName = skill.Name.Contains(token, StringComparison.OrdinalIgnoreCase);
                var inDesc = skill.Description.Contains(token, StringComparison.OrdinalIgnoreCase);
                if (!inName && !inDesc) continue;
                score += inName ? 12 : 3;
                if (string.Equals(skill.Name, token, StringComparison.Ordinal)) score += 20;
            }
            if (string.Equals(skill.Name, query, StringComparison.OrdinalIgnoreCase)) score += 100;
            if (score > 0) ranked.Add((skill, score));
        }
        return [.. ranked
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Skill.Name, StringComparer.Ordinal)
            .Take(Math.Max(1, limit))
            .Select(r => r.Skill)];
    }

    /// <summary>Raw SKILL.md file text including frontmatter (used for content hashing).</summary>
    public string? ReadBody(string name, string? workspaceRoot = null)
    {
        var entry = Find(name, workspaceRoot);
        return entry is null ? null : File.ReadAllText(entry.FilePath);
    }

    public LoadedSkill? Load(string name, string? workspaceRoot = null)
    {
        var entry = Find(name, workspaceRoot);
        if (entry is null) return null;
        var body = StripFrontmatter(File.ReadAllText(entry.FilePath));
        return new LoadedSkill(entry.Name, entry.Description, entry.Dir, body);
    }

    public static string StripFrontmatter(string raw)
    {
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lines = normalized.Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---") return raw.Trim();
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].Trim() == "---")
                return string.Join("\n", lines[(i + 1)..]).Trim();
        }
        return raw.Trim();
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

    public static string FormatLoadedBlock(LoadedSkill skill, string trailingNote) =>
        $"<skill_content name=\"{skill.Name}\" dir=\"{skill.Dir}\">\n{skill.Body}\n</skill_content>\n\n"
        + $"Skill base directory (<skill-base-dir> in these instructions): {skill.Dir}\n"
        + "Resolve relative reference paths (such as reference/*.md) and scripts against this directory using absolute paths. "
        + "Do not search the filesystem to locate this skill's folder. " + trailingNote;
}

public sealed record SkillArgs(string? Name = null, string? Query = null, int? Limit = null);

public sealed record SkillOutput(
    string Mode, // "load" | "search"
    string? Name = null,
    string? Description = null,
    string? Body = null,
    IReadOnlyList<SkillSummary>? Matches = null,
    int? TotalInstalled = null,
    string? Dir = null);

/// <summary>skill: load an installed skill's instructions by exact name, or filter skills by keyword.</summary>
public sealed class SkillTool(SkillsService skills) : ToolDefinition<SkillArgs, SkillOutput>
{
    public const int MaxLimit = 20;

    public override string Name => "skill";

    public override string Description =>
        "Load an installed skill's full instructions by exact 'name' from the available skills list (preferred), "
        + "or filter skills with 'query' keywords. A loaded skill includes its base directory 'dir' for resolving "
        + "reference files and scripts; do not search the filesystem for the skill folder.";

    public override bool IsAvailable => skills.HasAny();

    public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["name"] = JsonSchema.String("Exact skill name to load full instructions."),
            ["query"] = JsonSchema.String("Keywords to filter skills by name/description (ranked, not all-required). Empty or omitted lists skills."),
            ["limit"] = JsonSchema.Integer("Max matches when searching (default 10, max 20)."),
        });

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema>
        {
            ["mode"] = JsonSchema.String(),
            ["name"] = JsonSchema.String(),
            ["description"] = JsonSchema.String(),
            ["body"] = JsonSchema.String(),
            ["dir"] = JsonSchema.String(),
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
        var workspaceRoot = exec.Agent?.Session.Header.Cwd;
        if (!string.IsNullOrWhiteSpace(args.Name))
        {
            var requested = args.Name.Trim();
            var loaded = skills.Load(requested, workspaceRoot)
                ?? throw new ToolException("UNKNOWN_SKILL", $"no skill named '{requested}' is installed");
            return Task.FromResult(new SkillOutput("load", Name: loaded.Name, Description: loaded.Description,
                Body: loaded.Body, Dir: loaded.Dir));
        }

        var limit = Math.Clamp(args.Limit ?? 10, 1, MaxLimit);
        var matches = skills.Search(args.Query ?? "", limit, workspaceRoot);
        return Task.FromResult(new SkillOutput("search", Matches: matches, TotalInstalled: skills.List(workspaceRoot).Count));
    }

    protected override IReadOnlyList<ContentBlock> RenderTyped(SkillArgs args, SkillOutput output)
    {
        if (output.Mode == "load")
        {
            return [new TextBlock(SkillsService.FormatLoadedBlock(
                new LoadedSkill(output.Name ?? "", output.Description ?? "", output.Dir ?? "", output.Body ?? ""),
                "Do not call the skill tool to reload it."))];
        }
        if (output.Matches is null || output.Matches.Count == 0)
            return [new TextBlock($"No skills match '{args.Query ?? ""}' ({output.TotalInstalled ?? 0} installed). Pass 'name' from the available skills list, or omit 'query' to list skills.")];
        var builder = new StringBuilder();
        foreach (var match in output.Matches)
            builder.Append("- ").Append(match.Name).Append(": ").AppendLine(match.Description);
        return [new TextBlock(builder.ToString().TrimEnd())];
    }

    protected override ToolCallView? PresentCallTyped(SkillArgs args) => !string.IsNullOrWhiteSpace(args.Name)
        ? new() { Card = "generic", Kind = "read", Title = args.Name, Description = "load skill instructions" }
        : new() { Card = "generic", Kind = "search", Title = args.Query ?? "*", Description = "search skills" };
}

/// <summary>Mounts the unified skill tool plus a system-prompt catalog of installed skills
/// (names + short descriptions, cached by skill files) so the model can pick by exact name
/// without blind keyword searches. Both stay hidden when zero skills are installed.</summary>
public sealed class SkillPlugin : HarnessPlugin
{
    // The same whitespace-bounded `/name` shape the DSH skill gesture uses. A slash plus
    // non-boundary text (`/usr/bin`, `5/8`) is never a skill invocation.
    private static readonly Regex SkillGesture = new(
        @"(^|\s)/([a-z0-9]+(?:-[a-z0-9]+)*)(?=\s|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public const int MaxCatalogDescriptionLength = 280;

    public override string Name => "skills";
    public override string[] Inject { get; } = ["tools", "systemPrompt"];

    public SkillsService Skills { get; }

    public SkillPlugin() : this(new SkillsService(SkillsService.DefaultRoots(), includeWorkspaceRoots: true)) { }

    public SkillPlugin(SkillsService skills) => Skills = skills;

    protected override Task ApplyAsync(HarnessContext ctx)
    {
        ctx.Provide("skills", Skills);
        var tools = ctx.Get<ToolRuntime>("tools");
        ctx.Effect(tools.Register(new SkillTool(Skills)).Dispose);
        var prompt = ctx.Get<Core.SystemPrompt.SystemPromptService>("systemPrompt");
        // Lenient: skill descriptions are user-authored text and may contain literal {{...}}.
        var section = prompt.RegisterSection("skills", 108,
            c => c.HasTool("skill") ? RenderCatalog(Skills.List(c.Cwd ?? c.Agent?.Session.Header.Cwd)) : "",
            lenient: true);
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
                var workspaceRoot = payload.Agent.Session.Header.Cwd;
                var injections = new List<Message>(names.Count);
                foreach (var name in names)
                {
                    var loaded = Skills.Load(name, workspaceRoot);
                    if (loaded is null || string.IsNullOrWhiteSpace(loaded.Body)) continue;
                    injections.Add(new Message(
                        Ids.NewMessageId(), "user",
                        [new TextBlock(SkillsService.FormatLoadedBlock(loaded,
                            "The user invoked this skill directly. Follow its instructions for their request; do not call the skill tool to reload it."))],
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
        return $"{installed} skills available. When the task matches a skill below, call skill with its exact 'name' to load full instructions before starting. "
            + "A loaded skill includes its base directory 'dir' for scripts and relative reference files. "
            + "Do not reload a skill already loaded in this conversation. Use skill with 'query' only to filter this list.";
    }

    public static string RenderCatalog(IReadOnlyList<SkillSummary> skills)
    {
        if (skills.Count == 0) return "";
        var sb = new StringBuilder(RenderPointer(skills.Count));
        sb.Append("\n\n<available_skills>\n");
        foreach (var skill in skills)
        {
            sb.Append("- ").Append(skill.Name).Append(": ").AppendLine(ShortenDescription(skill.Description));
        }
        sb.Append("</available_skills>");
        return sb.ToString();
    }

    private static string ShortenDescription(string description)
    {
        description = string.Join(" ", description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (description.Length <= MaxCatalogDescriptionLength) return description;
        var cut = description.LastIndexOf(' ', MaxCatalogDescriptionLength);
        if (cut < MaxCatalogDescriptionLength / 2) cut = MaxCatalogDescriptionLength;
        return description[..cut].TrimEnd() + "…";
    }
}
