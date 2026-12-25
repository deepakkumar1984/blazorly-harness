using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Tools;

namespace Blazorly.Harness.Tests;

/// <summary>Skills are advertised in the system prompt by name + short description so the model
/// can load by exact name, with ranked keyword search as a fallback.</summary>
public sealed class SkillSearchTests
{
    private static string WriteSkill(string root, string name, string description)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {description}\n---\n\n# {name}\nbody text");
        return dir;
    }

    private static SkillsService TwoSkills(out string root)
    {
        root = Path.Combine(Path.GetTempPath(), "blz-skillsearch-" + Guid.NewGuid().ToString("N"));
        WriteSkill(root, "release", "cut release notes and tags");
        WriteSkill(root, "pdf-forms", "fill pdf paperwork and notes");
        return new SkillsService(root);
    }

    [Fact]
    public void Search_MatchesNameOrDescription_RanksByRelevance()
    {
        var service = TwoSkills(out var root);
        try
        {
            Assert.Equal("release", Assert.Single(service.Search("release")).Name);
            Assert.Equal("pdf-forms", Assert.Single(service.Search("paperwork")).Name);
            Assert.Empty(service.Search("zzzznotfound"));
            var both = service.Search("release paperwork");
            Assert.Equal(2, both.Count);
            Assert.Equal("release", both[0].Name);
            Assert.Equal(2, service.Search("notes").Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Search_NaturalLanguageQueryWithExtraWords_DoesNotRequireEveryToken()
    {
        // Regression from a real game-building session: "frontend design 3d web app" and
        // "design ui frontend web creative" both returned 0 matches under all-tokens AND search
        // because impeccable's description has no "3d" or "creative", costing 3 wasted tool calls.
        var root = Path.Combine(Path.GetTempPath(), "blz-skillsearch-" + Guid.NewGuid().ToString("N"));
        WriteSkill(root, "impeccable",
            "Use when the user wants to design, redesign, shape, critique, audit, polish, simplify, harden, animate, "
            + "or otherwise improve a frontend interface: websites, landing pages, dashboards, product UI, components.");
        WriteSkill(root, "agents-sdk", "Build AI agents on Cloudflare Workers using the Agents SDK.");
        WriteSkill(root, "pdf-forms", "fill pdf paperwork and notes");
        try
        {
            var service = new SkillsService(root);
            Assert.Contains(service.Search("frontend design 3d web app"), s => s.Name == "impeccable");
            Assert.Contains(service.Search("design ui frontend web creative", limit: 20), s => s.Name == "impeccable");
            Assert.Equal("impeccable", service.Search("impeccable")[0].Name);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Search_EmptyQuery_ListsByName_AndRespectsLimit()
    {
        var service = TwoSkills(out var root);
        try
        {
            var all = service.Search("");
            Assert.Equal(["pdf-forms", "release"], all.Select(s => s.Name).ToList());
            Assert.Single(service.Search("", limit: 1));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Catalog_ListsNamesAndDescriptions_AndBoundsLongDescriptions()
    {
        Assert.Equal("", SkillPlugin.RenderPointer(0));
        Assert.Equal("", SkillPlugin.RenderCatalog([]));
        var longDescription = string.Join(" ", Enumerable.Repeat("design interface typography color layout", 20));
        var catalog = SkillPlugin.RenderCatalog(
        [
            new SkillSummary("release", "cut release notes"),
            new SkillSummary("pdf-forms", "fill pdf paperwork"),
            new SkillSummary("verbose", longDescription),
        ]);
        Assert.Contains("3 skills available", catalog);
        Assert.Contains("- release: cut release notes", catalog);
        Assert.Contains("- pdf-forms: fill pdf paperwork", catalog);
        Assert.Contains("<available_skills>", catalog);
        var verboseLine = catalog.Split('\n').Single(l => l.StartsWith("- verbose:", StringComparison.Ordinal));
        Assert.True(verboseLine.Length <= SkillPlugin.MaxCatalogDescriptionLength + 20);
        Assert.EndsWith("…", verboseLine);
    }

    [Fact]
    public void SearchTool_IsGroupedWithSkills()
    {
        Assert.Equal(ToolGroups.Skills.Id, ToolGroups.Of("skill").Id);
        Assert.Equal(ToolGroups.Skills.Id, ToolGroups.Of("search_skills").Id);
    }
}
