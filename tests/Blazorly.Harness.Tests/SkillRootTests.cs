using Blazorly.Harness.Tools;

namespace Blazorly.Harness.Tests;

/// <summary>Skill discovery across roots: the harness folder, the shared ~/.agents
/// convention, and the project folder — with harness-native skills winning collisions.</summary>
public sealed class SkillRootTests
{
    private static string WriteSkill(string root, string name, string description)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {description}\n---\n\n# {name}\nbody text");
        return dir;
    }

    [Fact]
    public void DefaultRoots_IncludeTheSharedAgentsConvention()
    {
        var roots = SkillsService.DefaultRoots().Select(Path.GetFileName).ToList();
        // every entry ends in "skills" — what distinguishes them is the parent folder
        var parents = SkillsService.DefaultRoots()
            .Select(r => Path.GetFileName(Path.GetDirectoryName(r)))
            .ToList();
        Assert.Equal(".blazorly", parents[0]); // harness-native first: wins collisions
        Assert.Equal(".agents", parents[1]); // shared ecosystem second
    }

    [Fact]
    public void List_MergesRoots_FirstRootWinsOnCollision()
    {
        var blazorlyRoot = Path.Combine(Path.GetTempPath(), "blz-skills-" + Guid.NewGuid().ToString("N"));
        var agentsRoot = Path.Combine(Path.GetTempPath(), "agents-skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteSkill(blazorlyRoot, "release", "native release skill");
            WriteSkill(agentsRoot, "release", "shared release skill"); // collision
            WriteSkill(agentsRoot, "only-shared", "exists only in the shared root");

            var service = new SkillsService(blazorlyRoot, agentsRoot);
            var names = service.List().Select(s => s.Name).ToList();
            Assert.Contains("release", names);
            Assert.Contains("only-shared", names);
            Assert.Equal(2, names.Count); // the collision resolves to ONE entry

            // Precedence: the first root's copy wins, and its body is what loads.
            Assert.Equal("native release skill",
                service.List().First(s => s.Name == "release").Description);
            Assert.Contains("body text", service.ReadBody("release"));
            Assert.Contains("native release skill", service.ReadBody("release"));
        }
        finally
        {
            Directory.Delete(blazorlyRoot, recursive: true);
            Directory.Delete(agentsRoot, recursive: true);
        }
    }

    [Fact]
    public void List_IgnoresExtraFrontmatterKeys()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "leveled");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "SKILL.md"),
                "---\nname: leveled\ndescription: has extra keys\nlevel: 3\nallowed-tools: bash\n---\n\nbody");
            var skill = Assert.Single(new SkillsService(root).List());
            Assert.Equal("leveled", skill.Name);
            Assert.Equal("has extra keys", skill.Description);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void List_UnquotesQuotedFrontmatterDescription()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Path.Combine(root, "quoted");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "SKILL.md"),
                "---\nname: quoted\ndescription: \"Use when: the interface needs an audit.\"\n---\n\nbody");
            var skill = Assert.Single(new SkillsService(root).List());
            Assert.Equal("Use when: the interface needs an audit.", skill.Description);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Load_StripsFrontmatter_AndReturnsActualSkillFolderDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "blz-skills-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Folder name differs from frontmatter name: dir must be the folder containing SKILL.md.
            var dir = WriteSkill(root, "folder-dir", "folder skill");
            File.WriteAllText(Path.Combine(dir, "SKILL.md"),
                "---\nname: frontmatter-name\ndescription: test skill\n---\n\n# Title\r\nRun <skill-base-dir>/scripts/run.sh and read reference/a.md");
            var loaded = new SkillsService(root).Load("frontmatter-name");
            Assert.NotNull(loaded);
            Assert.Equal(Path.GetFullPath(dir), loaded!.Dir);
            Assert.False(string.IsNullOrEmpty(loaded.Body));
            Assert.DoesNotContain("description:", loaded.Body);
            Assert.StartsWith("# Title", loaded.Body);
            Assert.Contains("<skill-base-dir>/scripts/run.sh", loaded.Body);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void WorkspaceRoots_OverrideGlobalAndAreGatedByFlag()
    {
        var globalRoot = Path.Combine(Path.GetTempPath(), "blz-global-" + Guid.NewGuid().ToString("N"));
        var ws = Path.Combine(Path.GetTempPath(), "blz-ws-" + Guid.NewGuid().ToString("N"));
        var blazorlySkill = Path.Combine(ws, ".blazorly", "skills", "shared-name");
        var agentsSkill = Path.Combine(ws, ".agents", "skills", "ws-agents-only");
        try
        {
            WriteSkill(globalRoot, "shared-name", "global version");
            Directory.CreateDirectory(blazorlySkill);
            File.WriteAllText(Path.Combine(blazorlySkill, "SKILL.md"),
                "---\nname: shared-name\ndescription: workspace blazorly version\n---\n\nWS-BODY");
            Directory.CreateDirectory(agentsSkill);
            File.WriteAllText(Path.Combine(agentsSkill, "SKILL.md"),
                "---\nname: ws-agents-only\ndescription: workspace agents version\n---\n\nAGENTS-BODY");

            var withWs = new SkillsService([globalRoot], includeWorkspaceRoots: true);
            Assert.Equal("workspace blazorly version", withWs.Load("shared-name", ws)!.Description);
            Assert.NotNull(withWs.Load("ws-agents-only", ws));
            // Without workspaceRoot (or with flag off), workspace skills are invisible.
            Assert.Equal("global version", withWs.Load("shared-name")!.Description);
            Assert.Null(withWs.Load("ws-agents-only"));
            var isolated = new SkillsService([globalRoot], includeWorkspaceRoots: false);
            Assert.Equal("global version", isolated.Load("shared-name", ws)!.Description);
            Assert.Null(isolated.Load("ws-agents-only", ws));
        }
        finally
        {
            Directory.Delete(globalRoot, recursive: true);
            Directory.Delete(ws, recursive: true);
        }
    }
}
