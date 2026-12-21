using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>SuqQ Savant returns an encrypted reasoning item with an empty summary. There is no
/// readable thought text to put on screen, but the provider's reported reasoning tokens still
/// belong in the transcript and trajectory as an explicit, honest "hidden" thought row.</summary>
public class ReasoningVisibilityTests
{
    private static Session SessionWithEmptyReasoning(bool encrypted, long reasoningTokens)
    {
        var session = new Session(new SessionHeader
        {
            Id = "session-hidden-reasoning",
            CreatedAt = 1,
            Cwd = "/tmp",
        });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        var reasoning = encrypted
            ? new ReasoningBlock("", EncryptedContent: "rt1.OPAQUE", ProviderItemId: "rs_1")
            : new ReasoningBlock("");
        var message = Message.CreateAssistant("SuqQ", "subq-savant-1.5", [reasoning]);
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1, message,
                new TokenUsage(InputTokens: 20, OutputTokens: 10, ReasoningTokens: reasoningTokens)),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        return session;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptyReasoning_ProducesVisibleChatBlockAndTrajectoryRow(bool encrypted)
    {
        await using var harness = TestHarness.Create();
        var session = SessionWithEmptyReasoning(encrypted, reasoningTokens: 30);

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        var assistant = Assert.Single(snapshot.Nodes, n => n.Kind == "assistant");
        var text = Assert.IsType<ReasoningBlock>(Assert.Single(assistant.Blocks!)).Text;
        Assert.Contains("30 reasoning tokens", text);
        Assert.Contains("no thought transcript", text);
        if (encrypted) Assert.Contains("encrypted", text);

        var trajectory = TrajectoryBuilder.Build(session.Events);
        var row = Assert.Single(trajectory.Turns.SelectMany(t => t.Steps).SelectMany(s => s.Rows),
            r => r.Kind == "thought");
        Assert.Equal("thought (hidden)", row.Label);
        Assert.Contains("30 reasoning tokens", row.Detail);
        Assert.Contains("no readable thinking text", row.Detail);
    }

    [Fact]
    public void ReadableReasoning_StillWinsOverTheFallback()
    {
        var session = SessionWithEmptyReasoning(encrypted: false, reasoningTokens: 30);
        // Add a normal readable-reasoning step; it must keep showing the provider's text.
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(2));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(2, 1));
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(2, 1,
                Message.CreateAssistant("SuqQ", "subq-savant-1.5", [new ReasoningBlock("I checked the corners.")]),
                new TokenUsage(InputTokens: 20, OutputTokens: 10, ReasoningTokens: 8)),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(2, 1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(2, new TurnEndReason.Completed()));

        var trajectory = TrajectoryBuilder.Build(session.Events);
        var readable = Assert.Single(trajectory.Turns.SelectMany(t => t.Steps).SelectMany(s => s.Rows),
            r => r.Label == "thought");
        Assert.Equal("I checked the corners.", readable.Detail);
    }

    [Fact]
    public async Task ReasoningDuration_IsMeasuredFromChunks_AndShownInChatAndTrajectory()
    {
        await using var harness = TestHarness.Create();
        var session = new Session(new SessionHeader { Id = "session-think-time", CreatedAt = 1, Cwd = "/tmp" });
        const long start = 1_700_000_000_000;
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1),
            new Session.AppendOptions(Time: start));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1),
            new Session.AppendOptions(Time: start));
        session.Append(SessionEventTypes.AssistantChunk,
            new SessionPayloads.AssistantChunk(1, 1, new BlockStartChunk(0, "reasoning")),
            new Session.AppendOptions(Time: start + 100));
        session.Append(SessionEventTypes.AssistantChunk,
            new SessionPayloads.AssistantChunk(1, 1, new BlockStartChunk(1, "text")),
            new Session.AppendOptions(Time: start + 1_120));
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1,
                Message.CreateAssistant("SuqQ", "subq-savant-1.5",
                    [new ReasoningBlock("", EncryptedContent: "rt1.OPAQUE", ProviderItemId: "rs_1")]),
                new TokenUsage(InputTokens: 20, OutputTokens: 10, ReasoningTokens: 30)),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append(), Time: start + 1_200));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1),
            new Session.AppendOptions(Time: start + 1_200));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()),
            new Session.AppendOptions(Time: start + 1_200));

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        var assistant = Assert.Single(snapshot.Nodes, n => n.Kind == "assistant");
        Assert.Equal(1_020, assistant.ReasoningDurationMs);

        var trajectory = TrajectoryBuilder.Build(session.Events);
        var row = Assert.Single(trajectory.Turns.SelectMany(t => t.Steps).SelectMany(s => s.Rows),
            r => r.Label == "thought (hidden)");
        Assert.Equal(1_020, row.DurationMs);
    }
}
