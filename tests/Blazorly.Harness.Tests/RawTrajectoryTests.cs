using System.Text.Json;
using Blazorly.Harness.Web.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

public class RawTrajectoryRowTests
{
    [Fact]
    public void RowShowsLocalTimeAndSecondsSincePrevious()
    {
        const long ms = 1796244798923;
        var row = new RawTrajectoryPage.Row(1, "turn/start", ms, "{}", 1234);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff"), row.LocalTime);
        Assert.Equal("+1.23s", row.Elapsed);
        Assert.Equal("", new RawTrajectoryPage.Row(0, "x", ms, "{}").Elapsed);
    }
}

public class RawTrajectoryDescribeTests
{
    private static string? Describe(string json)
        => RawTrajectoryPage.Describe("agent/inbox/spliced", JsonDocument.Parse(json).RootElement);

    [Fact]
    public void QueuedPromptIsReadable() => Assert.Equal(
        "Queued for next turn: “hello”",
        Describe("""{"target":"next-turn","start":0,"removedCount":0,"inserted":[{"id":"m","role":"user","content":[{"type":"text","text":"hello"}],"source":{"kind":"user"}}]}"""));

    [Fact]
    public void ConsumedAndCanceledAreDistinct()
    {
        Assert.Equal("Agent picked up 1 queued message for the next turn",
            Describe("""{"target":"next-turn","start":0,"removedCount":1,"inserted":[]}"""));
        Assert.Equal("Removed 2 queued messages (next step) before they were used",
            Describe("""{"target":"next-step","start":0,"removedCount":2,"inserted":[],"outcome":"canceled"}"""));
    }

    [Fact]
    public void OtherEventsKeepTheRawPreview()
        => Assert.Null(RawTrajectoryPage.Describe("turn/start", JsonDocument.Parse("{}").RootElement));
}
