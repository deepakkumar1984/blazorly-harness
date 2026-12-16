using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>
/// The transcript fold reads durable events written by whatever build produced them, so a payload
/// shape drift is a blank session page, not a rendering nit: CompactionService writes
/// <c>shadowSeqs</c> while the reader once declared <c>ShadowedSeqs</c>, which bound null and threw
/// a NullReferenceException on every 120ms fold tick for any session that had ever compacted.
/// </summary>
public class ConversationFoldTests
{
    [Fact]
    public async Task ContextUsage_ShowsLatestProviderSample_SeparatelyFromSessionTotals()
    {
        await using var harness = TestHarness.Create();
        var meter = Blazorly.Harness.Core.TokenMeter.TokenMeterService.Mount(harness.Ctx);
        var agent = harness.CreateAgent();
        var folder = new ConversationAssembler(harness.Tools, meter).CreateFolder(agent.Session);
        Assert.Null(folder.Update(agent).Context!.ProviderPressureTokens);
        agent.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));

        void AppendUsage(int step, TokenUsage usage)
        {
            agent.Session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, step));
            agent.Session.Append(SessionEventTypes.AssistantMessage,
                new SessionPayloads.AssistantMessage(1, step,
                    Message.CreateAssistant("scripted", "test", [new TextBlock("answer")]), usage),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
            agent.Session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, step));
        }
        AppendUsage(1, new TokenUsage(InputTokens: 100, OutputTokens: 10, CacheReadTokens: 25));
        var first = folder.Update(agent).Context!;
        Assert.Equal(125, first.ProviderPressureTokens);
        AppendUsage(2, new TokenUsage(InputTokens: 200, OutputTokens: 20, CacheReadTokens: 50, CacheWriteTokens: 5));
        var second = folder.Update(agent).Context!;
        Assert.Equal(255, second.ProviderPressureTokens);
        Assert.Equal(300, second.TotalInputTokens);
        Assert.Equal(30, second.TotalOutputTokens);
        Assert.Equal(75, second.TotalCacheReadTokens);
        Assert.Equal(meter.Measure(agent), second); // the incremental UI fold agrees with a full replay
    }

    private static (TestHarness Harness, Session Session) Create()
    {
        var harness = TestHarness.Create();
        var session = new Session(new SessionHeader { Id = "session-fold", CreatedAt = 1, Cwd = "/tmp" });
        return (harness, session);
    }

    [Fact]
    public void RawTrajectoryPage_BoundsLargeLogsDescendingAndReusesPreviews()
    {
        var session = new Session(new SessionHeader { Id = "raw-large", CreatedAt = 1, Cwd = "/tmp" });
        for (var i = 0; i < 10_000; i++)
            session.Append(SessionEventTypes.SessionTitle, new { title = new string('x', 200) });
        var page = new RawTrajectoryPage();

        // Page 0 is Latest: seq 9999 down to 9950.
        var latest = page.Read(session, 0);
        var newest = latest[0];
        Assert.Equal(RawTrajectoryPage.PageSize, latest.Count);
        Assert.Equal(Enumerable.Range(9_950, 50).Reverse(), latest.Select(row => row.Seq));
        Assert.Equal(161, newest.Preview.Length);
        Assert.Same(newest, page.Read(session, 0)[0]);

        // Page 199 is Oldest: seq 49 down to 0.
        var oldest = page.Read(session, 199);
        Assert.Equal(Enumerable.Range(0, 50).Reverse(), oldest.Select(row => row.Seq));
        Assert.Empty(page.Read(session, 200));
        Assert.Equal(9_999, page.Read(session, 0)[0].Seq);
    }

    [Fact]
    public void RawTrajectoryPage_TracksLatestOnGrowthAndResetsForSession()
    {
        var session = new Session(new SessionHeader { Id = "raw-live", CreatedAt = 1, Cwd = "/tmp" });
        var page = new RawTrajectoryPage();
        Assert.Empty(page.Read(session, 0));
        session.Append(SessionEventTypes.SessionTitle, new { title = "first" });
        var first = Assert.Single(page.Read(session, 0));
        Assert.Equal("{\"title\":\"first\"}", first.Preview);

        for (var i = 0; i < 50; i++)
            session.Append(SessionEventTypes.SessionTitle, new { title = "next" });
        var latestPage = page.Read(session, 0);
        Assert.Equal(50, latestPage.Count);
        Assert.Equal(50, latestPage[0].Seq);
        Assert.Equal(1, latestPage[^1].Seq);
        Assert.Same(latestPage[0], page.Read(session, 0)[0]);
        Assert.Equal(0, Assert.Single(page.Read(session, 1)).Seq);

        var other = new Session(new SessionHeader { Id = "raw-other", CreatedAt = 1, Cwd = "/tmp" });
        Assert.Empty(page.Read(other, 1));
        other.Append(SessionEventTypes.SessionTitle, new { title = "other" });
        Assert.Contains("other", Assert.Single(page.Read(other, 0)).Preview);
        Assert.Throws<ArgumentOutOfRangeException>(() => page.Read(other, -1));
    }

    private static ConversationNode? Fold(TestHarness harness, Session session, string kind)
    {
        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        return snapshot.Nodes.FirstOrDefault(n => n.Kind == kind && n.CommandName is "compaction" or "ui");
    }

    [Fact]
    public async Task CompactionSummary_WireShape_FoldsWithoutThrowing()
    {
        var (harness, session) = Create();
        await using var _ = harness;
        await Task.CompletedTask;
        // Exactly what CompactionService appends (see the dirt1 session log that reproduced this).
        session.Append(SessionEventTypes.CompactionSummary, new
        {
            compactionId = "compact_1",
            summary = "The user asked for a form builder; the server and UI scaffolding were written.",
            shadowedRange = new { start = 0, end = 230 },
            shadowSeqs = Enumerable.Range(1, 231).ToList(),
            shadowedTokenCount = 169_226,
            provider = "deepseek",
            model = "deepseek-flash",
        });

        var node = Fold(harness, session, "command");

        Assert.NotNull(node);
        Assert.Equal("compaction", node!.CommandName);
        Assert.Equal("231 messages", node.CommandArgs);
        Assert.True(node.CommandOk);
        Assert.Contains("169226 tokens", node.CommandText);
    }

    [Fact]
    public async Task CompactionSummary_LegacySeqsName_StillFolds()
    {
        var (harness, session) = Create();
        await using var _ = harness;
        await Task.CompletedTask;
        session.Append(SessionEventTypes.CompactionSummary, new
        {
            summary = "older log",
            shadowedSeqs = new[] { 3, 4, 5 },
        });

        var node = Fold(harness, session, "command");

        Assert.Equal("3 messages", node!.CommandArgs);
    }

    [Theory]
    [InlineData("""{"compactionId":"compact_1"}""")]                       // no seq list at all
    [InlineData("""{"shadowSeqs":null,"shadowedTokenCount":0}""")]         // explicit nulls
    [InlineData("""{}""")]                                                 // empty payload
    public async Task CompactionSummary_MissingFields_DegradeInsteadOfThrowing(string payloadJson)
    {
        var (harness, session) = Create();
        await using var _ = harness;
        await Task.CompletedTask;
        AppendRaw(session, SessionEventTypes.CompactionSummary, payloadJson);

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(session);
        var snapshot = folder.Update(agent: null);

        Assert.Equal(0, folder.FoldFailures);
        var node = snapshot.Nodes.Single(n => n.CommandName == "compaction");
        Assert.Equal("~0 tokens", node.CommandArgs); // no seqs known → show the token estimate
        Assert.True(node.CommandOk);
    }

    [Fact]
    public async Task UnreadableEvent_BecomesAVisibleChip_AndTheRestOfTheSessionStillFolds()
    {
        var (harness, session) = Create();
        await using var _ = harness;
        await Task.CompletedTask;
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        AppendRaw(session, SessionEventTypes.CompactionSummary, """{"shadowedTokenCount":"not-a-number"}""");
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(session);
        var snapshot = folder.Update(agent: null);

        Assert.Equal(1, folder.FoldFailures);
        var chip = snapshot.Nodes.Single(n => n.CommandName == "ui");
        Assert.False(chip.CommandOk);
        Assert.Contains("could not be rendered", chip.CommandText);
        // The surrounding events still folded: a bad payload costs one chip, not the transcript.
        Assert.Contains(snapshot.Nodes, n => n.Kind == "turn-ok" && n.Turn == 1);
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 10_000)
    {
        for (var i = 0; i < Math.Max(1, timeoutMs / 25); i++)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.True(condition(), "condition never became true before the timeout");
    }

    [Fact]
    public async Task LiveReasoning_StreamsIntoAFoldedReasoningBlock()
    {
        // Reasoning models stream thinking before any text: mid-turn, the live node must carry
        // the reasoning block (the UI renders it auto-expanded), not the empty placeholder.
        await using var harness = TestHarness.Create(_ => new StreamChunk[]
        {
            new BlockStartChunk(1, "reasoning"),
            new ReasoningDeltaChunk(1, "pondering the request carefully"),
            new FinishChunk(FinishReason.Stop),
        });
        harness.ScriptedLlm.ChunkDelayMs = 1500;
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("hi"));
        await WaitForAsync(() => agent.Session.Events.Any(e =>
            e.Type == SessionEventTypes.AssistantChunk && SessionJson.FromElement<SessionPayloads.AssistantChunk>(e.Data).Chunk is ReasoningDeltaChunk));

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(agent.Session);
        var mid = folder.Update(agent);
        var live = mid.Nodes.SingleOrDefault(n => n.Kind == "assistant");
        Assert.NotNull(live);
        Assert.Equal("streaming", live!.StepStatus);
        var reasoning = Assert.IsType<ReasoningBlock>(live.Blocks!.Single());
        Assert.Contains("pondering", reasoning.Text);
        Assert.DoesNotContain(mid.Nodes, n => n.StepStatus == "thinking");

        await agent.WhenIdleAsync();
        var done = folder.Update(agent);
        Assert.Contains(done.Nodes, n => n.Kind == "assistant" && n.StepStatus == "settled");
    }

    [Fact]
    public async Task AbortedMidThinkingStep_IsDroppedNotRenderedAsAnOrphan()
    {
        // Stop during the reasoning phase, then continue: the half-finished thinking used to
        // survive as a live-tail node that always sorted below every later turn. An aborted
        // step that never settles is an orphan — it must not render at all.
        await using var harness = TestHarness.Create(_ => new StreamChunk[]
        {
            new BlockStartChunk(1, "reasoning"),
            new ReasoningDeltaChunk(1, "half a thought that never fini"),
        });
        harness.ScriptedLlm.ChunkDelayMs = 600;
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("go"));
        await WaitForAsync(() => agent.Session.Events.Any(e =>
            e.Type == SessionEventTypes.AssistantChunk));
        agent.Cancel(AgentCancelCause.User());
        await agent.WhenIdleAsync();

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(agent.Session);
        var snapshot = folder.Update(agent);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Kind == "assistant");
        Assert.DoesNotContain(snapshot.Nodes, n => n.Kind == "assistant" && n.StepStatus is "interrupted" or "streaming");
        // Stable across ticks: no late resurrection on later updates.
        var again = folder.Update(agent);
        Assert.Equal(again.Nodes.Count, snapshot.Nodes.Count);
    }

    [Fact]
    public async Task ThinkingPlaceholder_TimerRestartsForEachSilentPhase()
    {
        // A turn's second silence (after a tool ran and settled) must anchor to the last event —
        // anchoring to turn start made the timer accumulate the whole turn and trip the
        // "waiting for the server" note immediately on every later phase.
        var calls = 0;
        await using var harness = TestHarness.Create(_ =>
            ++calls == 1
                ? Scripted.ToolCall("bash", new { command = "echo hi", description = "quick" })
                : Scripted.Text("done"));
        harness.ScriptedLlm.ChunkDelayMs = 1200; // both generates sit silent before their first chunk
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("go"));
        await WaitForAsync(() => agent.Session.Events.Any(e => e.Type == SessionEventTypes.ToolResult), timeoutMs: 30_000);

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(agent.Session);
        long turnStartTime = agent.Session.Events.First(e => e.Type == SessionEventTypes.TurnStart).Time;
        long toolResultTime = agent.Session.Events.Last(e => e.Type == SessionEventTypes.ToolResult).Time;

        await WaitForAsync(() => agent.Status == AgentStatus.Running
            && agent.Session.Events.Count(e => e.Type == SessionEventTypes.AssistantChunk) > 0
            && agent.Session.Events.Last().Seq > agent.Session.Events.Last(e => e.Type == SessionEventTypes.ToolResult).Seq
            && folder.Update(agent).Nodes.Any(n => n.StepStatus == "thinking"), timeoutMs: 30_000);

        var second = folder.Update(agent);
        var thinking = second.Nodes.Single(n => n.StepStatus == "thinking");
        // Anchored after the tool result (the last event of the previous phase), not at turn start.
        Assert.True(thinking.StartedAt >= toolResultTime,
            $"anchor {thinking.StartedAt} should be >= tool result {toolResultTime}");
        Assert.True(thinking.StartedAt > turnStartTime, "anchor must not be the turn start");
    }

    [Fact]
    public async Task ThinkingPlaceholder_ShowsBeforeTheFirstChunk_AndClearsOnceContentStreams()
    {
        // Reasoning models can think for minutes before the first block arrives; the page
        // used to render nothing at all during that window and look hung.
        await using var harness = TestHarness.Create(_ => Scripted.Text("finally!"));
        harness.ScriptedLlm.ChunkDelayMs = 3000;
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("hi"));
        await WaitForAsync(() => agent.Status == AgentStatus.Running
            && agent.Session.Events.Any(e => e.Type == SessionEventTypes.TurnStart));

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(agent.Session);
        var mid = folder.Update(agent);
        var thinking = mid.Nodes.SingleOrDefault(n => n.StepStatus == "thinking");
        Assert.NotNull(thinking);
        Assert.Empty(thinking!.Blocks ?? []);
        Assert.NotNull(thinking.StartedAt);

        await agent.WhenIdleAsync();
        var done = folder.Update(agent);
        Assert.DoesNotContain(done.Nodes, n => n.StepStatus == "thinking");
        Assert.Contains(done.Nodes, n => n.Kind == "assistant" && n.StepStatus == "settled");
    }

    [Fact]
    public async Task ThinkingPlaceholder_HidesWhileAToolRuns_TheToolRowCarriesTheProgress()
    {
        var calls = 0;
        await using var harness = TestHarness.Create(_ =>
            ++calls == 1
                ? Scripted.ToolCall("bash", new { command = "sleep 2", description = "Hold the tool open" })
                : Scripted.Text("done"));
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("run it"));
        await WaitForAsync(() => agent.Session.Events.Any(e => e.Type == SessionEventTypes.ToolCall));

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(agent.Session);
        var mid = folder.Update(agent);
        Assert.DoesNotContain(mid.Nodes, n => n.StepStatus == "thinking");
        var tool = mid.Nodes.Single(n => n.Kind == "tool");
        Assert.Equal("running", tool.ToolStatus);
        Assert.NotNull(tool.StartedAt);

        await agent.WhenIdleAsync();
        var done = folder.Update(agent);
        Assert.Equal("done", done.Nodes.Single(n => n.Kind == "tool").ToolStatus);
        Assert.DoesNotContain(done.Nodes, n => n.StepStatus == "thinking");
    }

    [Fact]
    public async Task RepeatedUpdates_DoNotRefoldOrDuplicateTheErrorChip()
    {
        var (harness, session) = Create();
        await using var _ = harness;
        await Task.CompletedTask;
        AppendRaw(session, SessionEventTypes.CompactionSummary, """{"shadowedTokenCount":"not-a-number"}""");

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(session);
        folder.Update(agent: null);
        folder.Update(agent: null); // the page timer ticks whether or not new events arrived
        var snapshot = folder.Update(agent: null);

        Assert.Equal(1, folder.FoldFailures);
        Assert.Equal(1, snapshot.Nodes.Count(n => n.CommandName == "ui"));
    }

    /// <summary>Regression: the compaction pruner re-splices each oversized tool result as a
    /// user/message carrying a ToolResultBlock (Source kind "tool"). Those used to render as
    /// blank "You" bubbles — one per pruned result — right where compaction ran.</summary>
    [Fact]
    public void PrunerSurfaceReplacement_DoesNotRenderAsBlankUserBubble()
    {
        var (harness, session) = Create();
        session.Append(SessionEventTypes.UserMessage, Blazorly.Harness.Llm.Message.CreateUserText("real user text"),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));

        // Exactly what CompactionService.PruneAsync appends per pruned result.
        var replacement = Blazorly.Harness.Llm.Message.CreateToolResult("call-1",
            [new Blazorly.Harness.Llm.TextBlock("[tool output pruned: 9001 chars from 'read' to reduce context; re-run the tool if you need it]")]);
        session.Append(SessionEventTypes.UserMessage, replacement, new Session.AppendOptions(
            SourceEventSeqs: [0],
            SurfaceOp: new SurfaceOp.Replace(0, 0)));

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);

        var users = snapshot.Nodes.Where(n => n.Kind == "user").ToList();
        var node = Assert.Single(users);
        Assert.Equal("real user text", node.Message?.FlattenText());
    }

    /// <summary>Appends an event with a raw JSON payload, including shapes no writer would produce.</summary>
    private static void AppendRaw(Session session, string type, string payloadJson)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
        session.Append(type, doc.RootElement.Clone());
    }

    [Fact]
    public void LatestFailedTurn_NoneFailed_ReturnsNull()
    {
        var session = new Session(new SessionHeader { Id = "s", CreatedAt = 1, Cwd = "/tmp" });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        Assert.Null(ConversationAssembler.LatestFailedTurn(session));
    }

    [Fact]
    public void LatestFailedTurn_ReturnsNewestErrorTurn()
    {
        var session = new Session(new SessionHeader { Id = "s", CreatedAt = 1, Cwd = "/tmp" });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Error("boom", "INVALID_REQUEST")));
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(2));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(2, new TurnEndReason.Completed()));
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(3));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(3, new TurnEndReason.Error("again", "INVALID_REQUEST")));
        Assert.Equal(3, ConversationAssembler.LatestFailedTurn(session));
    }

    [Fact]
    public void AssistantBlocks_OrderReasoningBeforeText_AndDropWhitespaceOnlyBlocks()
    {
        var (harness, session) = Create();
        var append = new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append());
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));

        void AppendStep(int step, ContentBlock[] blocks)
        {
            session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, step));
            session.Append(SessionEventTypes.AssistantMessage,
                new SessionPayloads.AssistantMessage(1, step, Message.CreateAssistant("openai", "gpt-5", blocks)),
                append);
            session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, step));
        }

        // Legacy persisted order had TextBlock before ReasoningBlock; folding must normalize it
        // so thinking always appears above the AI response.
        AppendStep(1, [new TextBlock("Final answer"), new ReasoningBlock("Step-by-step thought")]);
        // A thinking-only step accompanied by a stray whitespace text block must drop the blank
        // text so the UI doesn't render empty spacing or a Copy button beneath thinking.
        AppendStep(2, [new TextBlock("\n\n"), new ReasoningBlock("Inspecting files"), new ToolCallBlock("c1", "read", "{}")]);
        // A step with only whitespace text + tool calls should not emit an empty assistant node.
        AppendStep(3, [new TextBlock("   "), new ToolCallBlock("c2", "read", "{}")]);

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        var assistantNodes = snapshot.Nodes.Where(n => n.Kind == "assistant").ToList();

        Assert.Equal(2, assistantNodes.Count);
        Assert.Equal(2, assistantNodes[0].Blocks!.Count);
        Assert.Equal("Step-by-step thought", Assert.IsType<ReasoningBlock>(assistantNodes[0].Blocks![0]).Text);
        Assert.Equal("Final answer", Assert.IsType<TextBlock>(assistantNodes[0].Blocks![1]).Text);

        var thinkingOnly = Assert.Single(assistantNodes[1].Blocks!);
        Assert.Equal("Inspecting files", Assert.IsType<ReasoningBlock>(thinkingOnly).Text);
    }

    [Fact]
    public void TokenSpeed_ComputesDecodeSpeed_WeightedSessionAverage_AndResetsOnRetry()
    {
        var (harness, session) = Create();
        var t = 1_700_000_000_000L;
        Session.AppendOptions At(long time, bool surface = false)
            => new(SurfaceOp: surface ? new SurfaceOp.Append() : null, Time: time);

        // Turn 1, Step 1: 2s TTFT, then 100 tokens streamed over 2.0s decode window => 50.0 tok/s
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1), At(t));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1), At(t));
        session.Append(SessionEventTypes.AssistantChunk, new SessionPayloads.AssistantChunk(1, 1, new TextDeltaChunk(0, "hello ")), At(t + 2_000));
        session.Append(SessionEventTypes.AssistantChunk, new SessionPayloads.AssistantChunk(1, 1, new TextDeltaChunk(0, "world")), At(t + 4_000));
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1, Message.CreateAssistant("openai", "gpt-5", [new TextBlock("hello world")]),
                new TokenUsage(InputTokens: 500, OutputTokens: 100)),
            At(t + 4_010, surface: true));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1), At(t + 4_020));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()), At(t + 4_030));

        // Turn 2, Step 1: failed attempt + retry reset, then 600 tokens streamed over 4.0s => 150.0 tok/s
        // Weighted session avg = (100 + 600) / (2.0 + 4.0) = 700 / 6.0 = 116.7 tok/s
        var t2 = t + 10_000;
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(2), At(t2));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(2, 1), At(t2));
        session.Append(SessionEventTypes.AssistantChunk, new SessionPayloads.AssistantChunk(2, 1, new TextDeltaChunk(0, "bad attempt")), At(t2 + 500));
        session.Append(SessionEventTypes.LlmRetryStarted, new { retryId = "r1", turn = 2, step = 1, attempt = 1 }, At(t2 + 5_000));
        session.Append(SessionEventTypes.AssistantChunk, new SessionPayloads.AssistantChunk(2, 1, new TextDeltaChunk(0, "part1")), At(t2 + 6_000));
        session.Append(SessionEventTypes.AssistantChunk, new SessionPayloads.AssistantChunk(2, 1, new TextDeltaChunk(0, "part2")), At(t2 + 10_000));
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(2, 1, Message.CreateAssistant("openai", "gpt-5", [new TextBlock("part1part2")]),
                new TokenUsage(InputTokens: 600, OutputTokens: 600)),
            At(t2 + 10_010, surface: true));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(2, 1), At(t2 + 10_020));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(2, new TurnEndReason.Completed()), At(t2 + 10_030));

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        Assert.NotNull(snapshot.Speed);
        Assert.False(snapshot.Speed!.IsStreaming);
        Assert.Equal(150.0, snapshot.Speed.CurrentTokensPerSecond);
        Assert.Equal(116.7, snapshot.Speed.AverageTokensPerSecond);
        Assert.Equal(600, snapshot.Speed.LastStepOutputTokens);
        Assert.Equal(4_000, snapshot.Speed.LastStepDurationMs);
        Assert.Equal(1_000, snapshot.Speed.LastStepTimeToFirstTokenMs);
        Assert.Equal(700, snapshot.Speed.TotalOutputTokens);
        Assert.Equal(6_000, snapshot.Speed.TotalGenerationMs);
        Assert.Equal(2, snapshot.Speed.MeasuredSteps);

        var turnOks = snapshot.Nodes.Where(n => n.Kind == "turn-ok").ToList();
        Assert.Equal(2, turnOks.Count);
        Assert.Equal(50.0, turnOks[0].TokensPerSecond);
        Assert.Equal(150.0, turnOks[1].TokensPerSecond);
    }

    [Fact]
    public async Task TokenSpeed_ComputesLiveRollingSpeed_WhileStreaming()
    {
        await using var harness = TestHarness.Create(_ => new StreamChunk[]
        {
            new BlockStartChunk(0, "text"),
            new TextDeltaChunk(0, new string('a', 80)),
            new TextDeltaChunk(0, new string('b', 80)),
            new TextDeltaChunk(0, new string('c', 80)),
            new UsageChunk(new TokenUsage(InputTokens: 100, OutputTokens: 60)),
            new FinishChunk(FinishReason.Stop),
        });
        harness.ScriptedLlm.ChunkDelayMs = 200;
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("stream please"));

        await WaitForAsync(() => agent.Session.Events.Count(e =>
            e.Type == SessionEventTypes.AssistantChunk
            && SessionJson.FromElement<SessionPayloads.AssistantChunk>(e.Data).Chunk is TextDeltaChunk) >= 3);

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(agent.Session);
        var mid = folder.Update(agent);
        Assert.NotNull(mid.Speed);
        Assert.True(mid.Speed!.IsStreaming);
        Assert.NotNull(mid.Speed.CurrentTokensPerSecond);
        Assert.True(mid.Speed.CurrentTokensPerSecond > 0);
        Assert.NotNull(mid.Speed.AverageTokensPerSecond);
        Assert.True(mid.Speed.AverageTokensPerSecond > 0);

        await agent.WhenIdleAsync();
        var done = folder.Update(agent);
        Assert.NotNull(done.Speed);
        Assert.False(done.Speed!.IsStreaming);
        Assert.Equal(1, done.Speed.MeasuredSteps);
        Assert.Equal(60, done.Speed.TotalOutputTokens);
        Assert.NotNull(done.Speed.CurrentTokensPerSecond);
        Assert.Equal(done.Speed.CurrentTokensPerSecond, done.Speed.AverageTokensPerSecond);
    }
}
