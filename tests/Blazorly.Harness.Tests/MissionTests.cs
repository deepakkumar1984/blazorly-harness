using Blazorly.Harness.Core.Missions;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Tests;

public sealed class MissionTests
{
    [Fact]
    public async Task TokenBudget_IsEnforcedAtTheNextRequest_AndPausesOnlyOnce()
    {
        await using var harness = TestHarness.Create();
        var session = harness.Sessions.Create();
        MissionLedger.Set(session, "Budgeted fix", "Ship the fix", maxTokens: 100, maxMinutes: 60);
        AppendAssistantUsage(session, 80, 40);
        Assert.Equal(120, MissionLedger.Resolve(session)!.TokensUsed);

        var reason = MissionLedger.EnforceRequest(session);
        Assert.NotNull(reason);
        Assert.Contains("token budget", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Single(session.Events, e => e.Type == MissionEventTypes.Paused);
        Assert.True(MissionLedger.Resolve(session)!.Paused);

        var again = MissionLedger.EnforceRequest(session);
        Assert.Equal(reason, again);
        Assert.Single(session.Events, e => e.Type == MissionEventTypes.Paused);
    }

    [Fact]
    public async Task TimeBudget_UsesWallClockSinceTheMissionStarted_AndUpdateRestartsWindow()
    {
        await using var harness = TestHarness.Create();
        var session = harness.Sessions.Create();
        var old = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds();
        session.Append(MissionEventTypes.Set, new MissionSetPayload("mission_time", "Timed", "Do it", null, 1, null, old),
            new Session.AppendOptions(Ignorable: true));
        Assert.True(MissionLedger.Resolve(session)!.TimeBudgetReached);
        Assert.Contains("time budget", MissionLedger.EnforceRequest(session), StringComparison.OrdinalIgnoreCase);

        MissionLedger.Set(session, "Timed", "Do it", maxTokens: 5000, maxMinutes: 60);
        var state = MissionLedger.Resolve(session)!;
        Assert.False(state.Paused);
        Assert.False(state.TimeBudgetReached);
        Assert.Null(MissionLedger.EnforceRequest(session));
    }

    [Fact]
    public async Task CostBudget_PausesOnlyWhenTheCallerProvidesACompleteEstimate()
    {
        await using var harness = TestHarness.Create();
        var session = harness.Sessions.Create();
        MissionLedger.Set(session, "Costed", "Ship it", null, null, maxCostUsd: 1.5);
        Assert.Null(MissionLedger.EnforceRequest(session, costUsdMicros: null));
        var reason = MissionLedger.EnforceRequest(session, costUsdMicros: 2_000_000);
        Assert.NotNull(reason);
        Assert.Contains("cost budget", reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(MissionLedger.Resolve(session)!.Paused);
    }

    private static void AppendAssistantUsage(Session session, long input, long output)
    {
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1,
                Message.CreateAssistant("scripted", "test", [new TextBlock("worked")]),
                new TokenUsage(input, output)),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
    }
}
