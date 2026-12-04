using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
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

    [Fact]
    public void EventLabelMapsInternalTypesToUserFriendlyNames()
    {
        Assert.Equal("Message queue", RawTrajectoryPage.EventLabel(SessionEventTypes.AgentInboxSpliced));
        Assert.Equal("Turn started", RawTrajectoryPage.EventLabel(SessionEventTypes.TurnStart));
        Assert.Equal("Step started", RawTrajectoryPage.EventLabel(SessionEventTypes.StepStart));
        Assert.Equal("Model stream", RawTrajectoryPage.EventLabel(SessionEventTypes.AssistantChunk));
        Assert.Equal("Tool call", RawTrajectoryPage.EventLabel(SessionEventTypes.ToolCall));
        Assert.Equal("Tool result", RawTrajectoryPage.EventLabel(SessionEventTypes.ToolResult));
        Assert.Equal("custom/plugin", RawTrajectoryPage.EventLabel("custom/plugin"));
    }

    [Fact]
    public void DescendingReadPreservesChronologicalDeltasAndFiltersStreamChunks()
    {
        var session = new Session(new SessionHeader { Id = "raw-desc", CreatedAt = 1000, Cwd = "/tmp" });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1), new Session.AppendOptions(Time: 1000));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1), new Session.AppendOptions(Time: 1100));
        session.Append(SessionEventTypes.UserMessage,
            new Message("m1", "user", [new TextBlock("ctx")], MessageSource.FromPlugin("system-prompt", "snapshot")),
            new Session.AppendOptions(Time: 1150, SurfaceOp: new SurfaceOp.Append()));
        session.Append(SessionEventTypes.AssistantChunk,
            new SessionPayloads.AssistantChunk(1, 1, new TextDeltaChunk(0, "hi")),
            new Session.AppendOptions(Time: 4600));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1), new Session.AppendOptions(Time: 4700));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()), new Session.AppendOptions(Time: 4800));

        var page = new RawTrajectoryPage();
        var all = page.Read(session, 0, hideStreamChunks: false);
        Assert.Equal(new[] { 5, 4, 3, 2, 1, 0 }, all.Select(r => r.Seq));
        // Chronological delta: seq 3 (4600) - seq 2 (1150) = +3.45s, seq 0 has no prior event.
        Assert.Equal("+3.45s", all.Single(r => r.Seq == 3).Elapsed);
        Assert.Equal("", all.Single(r => r.Seq == 0).Elapsed);
        Assert.Equal("Runtime context", all.Single(r => r.Seq == 2).Label);
        Assert.Equal("Model stream", all.Single(r => r.Seq == 3).Label);

        // Filtering stream chunks omits seq 3 while keeping descending order and accurate TotalCount.
        Assert.Equal(5, page.TotalCount(session, hideStreamChunks: true));
        var filtered = page.Read(session, 0, hideStreamChunks: true);
        Assert.Equal(new[] { 5, 4, 2, 1, 0 }, filtered.Select(r => r.Seq));
        Assert.DoesNotContain(filtered, r => r.Type == SessionEventTypes.AssistantChunk);
    }

    [Fact]
    public void TimelineBuilderOrdersTurnsAndStepsDescending()
    {
        var session = new Session(new SessionHeader { Id = "tl-desc", CreatedAt = 1, Cwd = "/tmp" });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 2));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 2));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(2));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(2, 1));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(2, 1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(2, new TurnEndReason.Completed()));

        var model = TrajectoryBuilder.Build(session.Events);
        Assert.Equal(new[] { 2, 1 }, model.Turns.Select(t => t.Turn));
        Assert.Equal(new[] { 2, 1 }, model.Turns[1].Steps.Select(s => s.Step));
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
    public void CommonEventsProduceReadableSummaries()
    {
        Assert.Equal("Turn 1", RawTrajectoryPage.Describe("turn/start", JsonDocument.Parse("""{"turn":1}""").RootElement));
        Assert.Equal("Turn 1, step 2", RawTrajectoryPage.Describe("step/start", JsonDocument.Parse("""{"turn":1,"step":2}""").RootElement));
        Assert.Equal("qwen / qwen3.8-max (initial)", RawTrajectoryPage.Describe("request/header",
            JsonDocument.Parse("""{"header":{"provider":"qwen","model":"qwen3.8-max"},"reason":"initial"}""").RootElement));
        Assert.Equal("Thinking: The user asks", RawTrajectoryPage.Describe("assistant/chunk",
            JsonDocument.Parse("""{"turn":1,"step":1,"chunk":{"type":"reasoning-delta","index":1,"text":"The user asks"}}""").RootElement));
        Assert.Equal("Updated runtime context snapshot", RawTrajectoryPage.Describe("user/message",
            JsonDocument.Parse("""{"id":"m","role":"user","content":[{"type":"text","text":"..."}],"source":{"kind":"plugin","plugin":"system-prompt","form":"snapshot"}}""").RootElement));
    }

    [Fact]
    public void OtherEventsKeepTheRawPreview()
    {
        Assert.Null(RawTrajectoryPage.Describe("turn/start", JsonDocument.Parse("{}").RootElement));
        Assert.Null(RawTrajectoryPage.Describe("custom/unknown", JsonDocument.Parse("""{"a":1}""").RootElement));
    }
}
