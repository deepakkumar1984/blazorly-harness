using System.Text.Json;
using Blazorly.Harness.Core.Tools;

namespace Blazorly.Harness.Tests;

/// <summary>
/// Extra, undeclared tool arguments are ignored instead of failing the call
/// ("Error: $: unexpected property 'description'"); required properties and the
/// types of declared properties are still enforced.
/// </summary>
public sealed class ExtraToolArgumentsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blz-extra-" + Guid.NewGuid().ToString("N"));

    public ExtraToolArgumentsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static readonly JsonSchema.Schema Schema = JsonSchema.Object(
        new()
        {
            ["path"] = JsonSchema.String(),
            ["items"] = JsonSchema.Array(JsonSchema.Object(new() { ["id"] = JsonSchema.String() }, ["id"])),
        },
        ["path"]);

    [Fact]
    public void StripUndeclared_RemovesUnknownPropertiesAtEveryStrictLevel()
    {
        var args = JsonSerializer.SerializeToElement(new
        {
            path = "a.txt",
            description = "extra",
            items = new object[] { new { id = "1", note = "extra too" } },
        });
        var dropped = new List<string>();

        var stripped = JsonSchema.StripUndeclared(args, Schema, dropped);

        Assert.Null(JsonSchema.Validate(stripped, Schema));
        Assert.False(stripped.TryGetProperty("description", out _));
        Assert.False(stripped.GetProperty("items")[0].TryGetProperty("note", out _));
        Assert.Equal(["$.description", "$.items[0].note"], dropped);
    }

    [Fact]
    public void StripUndeclared_LeavesCleanArgumentsUntouched()
    {
        var args = JsonSerializer.SerializeToElement(new { path = "a.txt" });
        var dropped = new List<string>();
        var stripped = JsonSchema.StripUndeclared(args, Schema, dropped);
        Assert.Empty(dropped);
        Assert.Equal(args.GetRawText(), stripped.GetRawText());
    }

    [Fact]
    public void StripUndeclared_StillReportsMissingRequiredAndWrongTypes()
    {
        var missing = JsonSchema.StripUndeclared(JsonSerializer.SerializeToElement(new { description = "x" }), Schema);
        Assert.Equal("$: missing required property 'path'", JsonSchema.Validate(missing, Schema));

        var wrongType = JsonSchema.StripUndeclared(JsonSerializer.SerializeToElement(new { path = 42, description = "x" }), Schema);
        Assert.Equal("$.path: expected string, found Number", JsonSchema.Validate(wrongType, Schema));
    }

    [Fact]
    public async Task WriteTool_WithExtraDescription_Succeeds()
    {
        await using var harness = TestHarness.Create();
        var agent = harness.CreateAgent(_root);
        var target = Path.Combine(_root, "smoke.js");

        var result = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "write",
            Arguments = JsonSerializer.SerializeToElement(new
            {
                file_path = target,
                content = "console.log('ok');\n",
                description = "Write a headless smoke test",
            }),
            CallId = "call_write_extra",
            Signal = CancellationToken.None,
            Agent = agent,
        });

        Assert.False(result.IsError, string.Join("\n", result.Content.OfType<Blazorly.Harness.Llm.TextBlock>().Select(t => t.Text)));
        Assert.Equal("console.log('ok');\n", File.ReadAllText(target));
    }

    [Fact]
    public async Task WriteTool_MissingRequiredContent_StillFails()
    {
        await using var harness = TestHarness.Create();
        var agent = harness.CreateAgent(_root);

        var result = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "write",
            Arguments = JsonSerializer.SerializeToElement(new { file_path = Path.Combine(_root, "x.js"), description = "no content" }),
            CallId = "call_write_missing",
            Signal = CancellationToken.None,
            Agent = agent,
        });

        Assert.True(result.IsError);
        Assert.Contains("missing required property 'content'",
            string.Join("\n", result.Content.OfType<Blazorly.Harness.Llm.TextBlock>().Select(t => t.Text)));
    }
}
