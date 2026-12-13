using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.SystemPrompt;

namespace Blazorly.Harness.Tests;

/// <summary>
/// The "# Environment" prompt section: the model must be told its working directory and what
/// is in it, or small models invent project paths and waste steps on FILE_NOT_FOUND.
/// </summary>
public sealed class EnvironmentPromptTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blz-env-" + Guid.NewGuid().ToString("N"));

    public EnvironmentPromptTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, "package.json"), "{}");
        File.WriteAllText(Path.Combine(_root, ".DS_Store"), "");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void Render_ListsCwdGitStatusAndTopLevelEntries()
    {
        var text = EnvironmentPrompt.Render(_root);

        Assert.StartsWith("# Environment", text);
        Assert.Contains($"Primary working directory: {Path.GetFullPath(_root)}", text);
        Assert.Contains("Is a git repository: yes", text);
        Assert.Contains("Platform: ", text);
        Assert.Contains("package.json", text);
        Assert.Contains("src/", text);
        // Noise entries are hidden.
        Assert.DoesNotContain(".DS_Store", text);
        Assert.DoesNotContain(".git/", text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/definitely/not/a/real/dir/blz")]
    public void Render_IsEmptyWithoutAUsableDirectory(string? cwd)
        => Assert.Equal("", EnvironmentPrompt.Render(cwd));

    [Fact]
    public void Render_CapsLongListings()
    {
        var many = Path.Combine(_root, "many");
        Directory.CreateDirectory(many);
        for (var i = 0; i < EnvironmentPrompt.MaxTopLevelEntries + 7; i++)
            File.WriteAllText(Path.Combine(many, $"f{i:D3}.txt"), "");

        var text = EnvironmentPrompt.Render(many);
        Assert.Contains("… and 7 more", text);
        Assert.Contains("Is a git repository: yes", text); // .git found in an ancestor
    }

    [Fact]
    public void For_IsStablePerOwner_SoThePromptPrefixStaysCacheable()
    {
        var owner = new object();
        var first = EnvironmentPrompt.For(owner, _root);
        File.WriteAllText(Path.Combine(_root, "added-later.md"), "");
        var second = EnvironmentPrompt.For(owner, _root);

        Assert.Same(first, second);
        Assert.DoesNotContain("added-later.md", second);
        // A fresh session sees the new file.
        Assert.Contains("added-later.md", EnvironmentPrompt.For(new object(), _root));
    }

    [Fact]
    public async Task PromptAssembly_PlacesEnvironmentAfterIdentity_AndSurvivesCustomInstructions()
    {
        await using var harness = TestHarness.Create();
        harness.Loop.IdentityOverride = _ => "Custom workspace identity.";
        var agent = harness.CreateAgent(_root);
        var assembly = harness.Prompt.Assemble(agent, agent.Session.Header.Cwd);

        var identity = Assert.Single(assembly.Sections, s => s.Name == "harness:identity");
        var env = Assert.Single(assembly.Sections, s => s.Name == "harness:environment");
        Assert.True(env.Order > identity.Order);
        Assert.Contains($"Primary working directory: {Path.GetFullPath(_root)}", env.Text);

        var text = SystemPromptService.RenderPrompt(assembly);
        Assert.True(text.IndexOf("Custom workspace identity.", StringComparison.Ordinal)
            < text.IndexOf("# Environment", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PromptAssembly_CanBeSwitchedOff()
    {
        await using var harness = TestHarness.Create();
        harness.Loop.IncludeEnvironment = false;
        var agent = harness.CreateAgent(_root);
        Assert.DoesNotContain(
            harness.Prompt.Assemble(agent, agent.Session.Header.Cwd).Sections,
            s => s.Name == "harness:environment");
    }
}
