using System.Text.Json;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Tools;

namespace Blazorly.Harness.Tests;

/// <summary>
/// glob/grep pattern semantics: <c>**/</c> spans zero or more directories (so <c>src/**/*.js</c>
/// finds <c>src/main.js</c>), a single <c>*</c> stays within one segment, and a slash-less pattern
/// matches the file name at any depth.
/// </summary>
public sealed class GlobMatcherTests
{
    [Theory]
    [InlineData("src/**/*.js", "src/main.js", true)]
    [InlineData("src/**/*.js", "src/a/b/main.js", true)]
    [InlineData("src/**/*.js", "lib/main.js", false)]
    [InlineData("src/**/*.js", "src/main.ts", false)]
    [InlineData("**/*.cs", "Program.cs", true)]
    [InlineData("**/*.cs", "a/b/Program.cs", true)]
    [InlineData("*.cs", "Program.cs", true)]
    [InlineData("*.cs", "src/deep/Program.cs", true)]
    [InlineData("src/*.js", "src/main.js", true)]
    [InlineData("src/*.js", "src/a/main.js", false)]
    [InlineData("src/**", "src/a/b.txt", true)]
    [InlineData("./src/**/*.js", "src/main.js", true)]
    [InlineData("**/*.{ts,tsx}", "app/page.tsx", true)]
    [InlineData("**/*.{ts,tsx}", "app/page.js", false)]
    [InlineData("a,b.txt", "a,b.txt", true)]
    [InlineData("file?.md", "file1.md", true)]
    [InlineData("file?.md", "file12.md", false)]
    [InlineData("src/[mw]*.js", "src/main.js", true)]
    [InlineData("src/[!mw]*.js", "src/main.js", false)]
    [InlineData("src/**/test/*.js", "src/test/a.js", true)]
    [InlineData("src/**/test/*.js", "src/x/y/test/a.js", true)]
    public void Matches(string pattern, string path, bool expected)
        => Assert.Equal(expected, new GlobMatcher(pattern).Matches(path));
}

/// <summary>
/// The bash/run_code <c>description</c> is only a UI label: smaller models routinely omit it, and
/// rejecting the call over a label wastes a step (and confuses them into pasting it into the command).
/// </summary>
public sealed class ToolLabelTests
{
    [Fact]
    public void Bash_WithoutDescription_PassesValidation_AndFallsBackToTheCommand()
    {
        using var doc = JsonDocument.Parse("{\"command\":\"ls -la\"}");
        Assert.Null(JsonSchema.Validate(doc.RootElement, new BashTool().Parameters));
        Assert.Equal("ls -la", new BashTool.Args("ls -la").Label);
        Assert.Equal("List files", new BashTool.Args("ls -la", " List files ").Label);
    }
}
