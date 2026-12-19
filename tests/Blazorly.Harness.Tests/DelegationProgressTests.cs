using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Subagents;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Tools;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Tests;

/// <summary>
/// Delegation UX: children live in the parent chat. Progress is durable
/// (<c>subagent/status</c> events in the parent log, folded into the delegations panel),
/// children never block on the human, and the sidebar stays clean of child sessions.
/// </summary>
public class DelegationProgressTests
{
    private static ToolExecutionInput Input(Blazorly.Harness.Core.Agent.Agent agent, string name, object args) => new()
    {
        Name = name,
        Arguments = JsonSerializer.SerializeToElement(args),
        CallId = $"call_{name}",
        Signal = CancellationToken.None,
        Agent = agent,
    };

    private static IReadOnlyList<SessionPayloads.SubagentStatusPayload> StatusEventsOf(Session session)
        => session.Events
            .Where(e => e.Type == SessionEventTypes.SubagentStatus)
            .Select(SessionEventRead.SubagentStatusOf)
            .ToList();

    [Fact]
    public async Task ForegroundSpawn_RecordsRunningThenFinishedWithSummary()
    {
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text("child finished the thing")
                : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var result = await subagents.SpawnAsync(lead, new SubagentRequest(
            Prompt: "do the thing", Description: "the thing"), CancellationToken.None);

        var events = StatusEventsOf(lead.Session);
        Assert.Equal(2, events.Count);
        Assert.Equal(result.SessionId, events[0].ChildSessionId);
        Assert.Equal("running", events[0].Status);
        Assert.Equal("the thing", events[0].Description);
        Assert.Equal("finished", events[1].Status);
        Assert.Equal("child finished the thing", events[1].Summary);

        // log-only: delegation progress never enters model history
        var derived = lead.Session.DeriveMessages();
        Assert.DoesNotContain(derived, m => m.FlattenText().Contains("subagent/status"));
    }

    [Fact]
    public async Task BackgroundSpawn_RecordsFinishAfterIdle()
    {
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text("background work done")
                : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var started = subagents.SpawnBackgroundAsync(lead, new SubagentRequest(
            Prompt: "work in the background", Description: "bg worker"));
        Assert.Equal("running", Assert.Single(StatusEventsOf(lead.Session)).Status);

        var child = subagents.GetChild(started.SessionId)!;
        await child.WhenIdleAsync();

        // the finished status is appended by the spawn's own completion continuation — poll for it
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (StatusEventsOf(lead.Session).Count < 2 && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(20);

        var events = StatusEventsOf(lead.Session);
        Assert.Equal(2, events.Count);
        Assert.Equal("finished", events[1].Status);
        Assert.Equal("background work done", events[1].Summary);
        Assert.Equal("bg worker", events[1].Description);
    }

    [Fact]
    public async Task Continue_RecordsSettledOutcomeForTeamAndSubagentSends()
    {
        var calls = 0;
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text(Interlocked.Increment(ref calls) == 1 ? "round one reply" : "round two reply")
                : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var first = await subagents.SpawnAsync(lead, new SubagentRequest(
            Prompt: "first task", Description: "worker", Continuable: true), CancellationToken.None);
        await subagents.ContinueAsync(lead, first.SessionId, "second task", CancellationToken.None);

        var events = StatusEventsOf(lead.Session);
        Assert.Equal(3, events.Count); // running, finished, finished (continuation)
        Assert.All(events, e => Assert.Equal(first.SessionId, e.ChildSessionId));
        Assert.Equal("finished", events[1].Status);
        Assert.Equal("round one reply", events[1].Summary);
        Assert.Equal("finished", events[2].Status);
        Assert.Equal("round two reply", events[2].Summary);
    }

    [Fact]
    public void ConversationFold_DelegationsLatestPerChildWinsAndKeepsDescription()
    {
        var harness = TestHarness.Create();
        var session = new Session(new SessionHeader { Id = "session-delegations", CreatedAt = 1, Cwd = "/tmp" });

        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", "swarm worker: alpha", "running"));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-2", "swarm worker: beta", "running"));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", null, "finished", "alpha done"));

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        Assert.Equal(2, snapshot.Delegations.Count);

        var alpha = snapshot.Delegations.Single(d => d.ChildSessionId == "child-1");
        Assert.Equal("finished", alpha.Status);
        Assert.Equal("swarm worker: alpha", alpha.Description); // later events dropped it; the fold keeps the first
        Assert.Equal("alpha done", alpha.Summary);

        var beta = snapshot.Delegations.Single(d => d.ChildSessionId == "child-2");
        Assert.Equal("running", beta.Status);
    }

    [Fact]
    public void DismissDelegation_HidesRowAndIsIdempotent()
    {
        var harness = TestHarness.Create();
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", "worker", "finished", "done"));

        subagents.DismissDelegation(lead.Id, "child-1");
        subagents.DismissDelegation(lead.Id, "child-1");

        var events = StatusEventsOf(lead.Session);
        Assert.Equal(2, events.Count); // finished + a single dismissed (the second dismiss dedups)
        Assert.Equal(SubagentService.StatusDismissed, events[1].Status);

        var snapshot = new ConversationAssembler(harness.Tools).Fold(lead.Session, agent: null);
        Assert.Empty(snapshot.Delegations);
    }

    [Fact]
    public void DismissSettledDelegations_KeepsRunningRows()
    {
        var harness = TestHarness.Create();
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", "settled worker", "finished", "done"));
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-2", "live worker", "running"));

        var dismissed = subagents.DismissSettledDelegations(lead.Id);

        Assert.Equal(1, dismissed);
        var snapshot = new ConversationAssembler(harness.Tools).Fold(lead.Session, agent: null);
        var remaining = Assert.Single(snapshot.Delegations);
        Assert.Equal("child-2", remaining.ChildSessionId);
        Assert.Equal("running", remaining.Status);
    }

    [Fact]
    public void ConversationFold_DismissedRowReappearsOnNewActivity()
    {
        var harness = TestHarness.Create();
        var session = new Session(new SessionHeader { Id = "session-redeliver", CreatedAt = 1, Cwd = "/tmp" });
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", "worker", "finished", "done"));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", null, SubagentService.StatusDismissed));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", null, "running"));

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        var row = Assert.Single(snapshot.Delegations);
        Assert.Equal("running", row.Status);
    }

    [Fact]
    public async Task ContinueAsync_TimeoutReturnsQueuedAndKeepsMessage()
    {
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text("slow reply")
                : Scripted.Text("lead reply"));
        harness.ScriptedLlm.ChunkDelayMs = 30_000; // the child's first turn cannot settle during the test
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var started = subagents.SpawnBackgroundAsync(lead, new SubagentRequest(
            Prompt: "slow work", Description: "slow worker", Continuable: true));
        var child = subagents.GetChild(started.SessionId)!;
        await PollAsync(() => child.Status == Blazorly.Harness.Core.Agent.AgentStatus.Running, "child to start running");

        using var cts = new CancellationTokenSource();
        cts.CancelAfter(300);
        var result = await subagents.ContinueAsync(lead, started.SessionId, "poke", cts.Token);

        Assert.Equal(SubagentService.FinishKindQueued, result.FinishKind);
        Assert.Contains("queued", result.Summary);
        Assert.Single(child.Inbox.NextTurn); // the delivery stands: the poke runs in turn order
        var runningRows = StatusEventsOf(lead.Session).Count(e => e.Status == "running");
        Assert.Equal(2, runningRows); // spawn + the timeout re-mark that keeps reconcile honest

        child.Cancel(Blazorly.Harness.Core.Agent.AgentCancelCause.User());
        await child.WhenIdleAsync();
    }

    [Fact]
    public async Task ContinueAsync_AbortStillThrows()
    {
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text("slow reply")
                : Scripted.Text("lead reply"));
        harness.ScriptedLlm.ChunkDelayMs = 30_000;
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var started = subagents.SpawnBackgroundAsync(lead, new SubagentRequest(
            Prompt: "slow work", Description: "slow worker", Continuable: true));
        var child = subagents.GetChild(started.SessionId)!;
        await PollAsync(() => child.Status == Blazorly.Harness.Core.Agent.AgentStatus.Running, "child to start running");

        using var abort = new CancellationTokenSource();
        abort.CancelAfter(300);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            subagents.ContinueAsync(lead, started.SessionId, "poke", abort.Token, abort.Token));

        child.Cancel(Blazorly.Harness.Core.Agent.AgentCancelCause.User());
        await child.WhenIdleAsync();
    }

    [Fact]
    public async Task SubagentList_ReportsRunningIdleAndPending()
    {
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text("child work")
                : Scripted.Text("lead reply"));
        harness.ScriptedLlm.ChunkDelayMs = 30_000;
        var subagents = SubagentService.Mount(harness.Ctx);
        harness.Tools.Register(new SubagentTool(subagents));
        var lead = harness.CreateAgent();

        var started = subagents.SpawnBackgroundAsync(lead, new SubagentRequest(
            Prompt: "slow work", Description: "slow worker", Continuable: true));
        var child = subagents.GetChild(started.SessionId)!;
        await PollAsync(() => child.Status == Blazorly.Harness.Core.Agent.AgentStatus.Running, "child to start running");

        var running = await harness.Tools.Execute(Input(lead, "subagent", new { action = "list" }));
        Assert.False(running.IsError);
        var entry = running.Value.GetValueOrDefault().GetProperty("children")[0];
        Assert.True(entry.GetProperty("running").GetBoolean());
        Assert.Equal(0, entry.GetProperty("pending").GetInt32());
        Assert.Contains("running", running.Content.OfType<TextBlock>().Single().Text);

        child.Followup(Message.CreateUserText("poke"));
        var queued = await harness.Tools.Execute(Input(lead, "subagent", new { action = "list" }));
        Assert.Equal(1, queued.Value.GetValueOrDefault().GetProperty("children")[0].GetProperty("pending").GetInt32());
        Assert.Contains("1 pending", queued.Content.OfType<TextBlock>().Single().Text);

        child.Cancel(Blazorly.Harness.Core.Agent.AgentCancelCause.User());
        await child.WhenIdleAsync();
        var idle = await harness.Tools.Execute(Input(lead, "subagent", new { action = "list" }));
        Assert.False(idle.Value.GetValueOrDefault().GetProperty("children")[0].GetProperty("running").GetBoolean());
        Assert.Contains("idle", idle.Content.OfType<TextBlock>().Single().Text);
    }

    [Fact]
    public async Task InterruptedChild_MapsAbortedDelegationStatus()
    {
        await using var harness = TestHarness.Create(_ => Scripted.Text("unused"));
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        var parent = lead.Session;
        var child = harness.Sessions.Create("session-sub-interrupted",
            new SessionMeta(Cwd: parent.Header.Cwd, ParentSession: parent.Id, DelegationDepth: 1));
        parent.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload(child.Id, "worker", "running"));
        // An interrupt landing mid-request surfaces as a cancelled request, not Aborted.
        child.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        child.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        child.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        child.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1,
            new TurnEndReason.Error("request cancelled", LlmErrorCodes.Aborted)));

        var healed = await subagents.ReconcileAsync(parent.Id);

        Assert.Equal(1, healed);
        var rows = StatusEventsOf(parent);
        Assert.Equal(2, rows.Count);
        Assert.Equal("aborted", rows[1].Status);

        // The healer never double-records: a second pass finds nothing running.
        Assert.Equal(0, await subagents.ReconcileAsync(parent.Id));
        Assert.Equal(2, StatusEventsOf(parent).Count);
    }

    private static async Task PollAsync(Func<bool> ready, string what, int timeoutMs = 5000)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (!ready() && DateTimeOffset.UtcNow < deadline) await Task.Delay(20);
        Assert.True(ready(), $"timed out waiting for {what}");
    }

    [Fact]
    public void ConversationFold_DelegationsOrderAscendingByStartTime_AndPreserveStartedAtAcrossCompletion()
    {
        var harness = TestHarness.Create();
        var session = new Session(new SessionHeader { Id = "session-delegations-order", CreatedAt = 1, Cwd = "/tmp" });

        // Three subagents start at T=1000, T=2000, T=3000; child-2 finishes first, then child-1.
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", "first worker", "running"),
            new Session.AppendOptions(Time: 1000));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-2", "second worker", "running"),
            new Session.AppendOptions(Time: 2000));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-3", "third worker", "running"),
            new Session.AppendOptions(Time: 3000));
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-2", null, "finished", "second done"),
            new Session.AppendOptions(Time: 4000));

        var folder = new ConversationAssembler(harness.Tools).CreateFolder(session);
        var mid = folder.Update(agent: null);
        // Overall order is ascending by StartedAt.
        Assert.Equal(new[] { "child-1", "child-2", "child-3" }, mid.Delegations.Select(d => d.ChildSessionId));
        // In-progress group has child-1 then child-3; completed group has child-2 with original StartedAt.
        var inProgress = mid.Delegations.Where(d => d.IsInProgress).ToList();
        var completed = mid.Delegations.Where(d => !d.IsInProgress).ToList();
        Assert.Equal(new[] { "child-1", "child-3" }, inProgress.Select(d => d.ChildSessionId));
        var completedRow = Assert.Single(completed);
        Assert.Equal("child-2", completedRow.ChildSessionId);
        Assert.Equal(2000, completedRow.StartedAt);

        // When child-1 completes later (at T=5000), it moves to completed and sorts BEFORE child-2 (T=1000 < T=2000).
        session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", null, "finished", "first done"),
            new Session.AppendOptions(Time: 5000));

        var after = folder.Update(agent: null);
        Assert.Equal(new[] { "child-3" }, after.Delegations.Where(d => d.IsInProgress).Select(d => d.ChildSessionId));
        var completedAfter = after.Delegations.Where(d => !d.IsInProgress).ToList();
        Assert.Equal(new[] { "child-1", "child-2" }, completedAfter.Select(d => d.ChildSessionId));
        Assert.Equal(1000, completedAfter[0].StartedAt);
        Assert.Equal(2000, completedAfter[1].StartedAt);
    }

    [Fact]
    public void DelegationView_FormatStartedAt_UsesTimeTodayAndDateEarlier()
    {
        var now = new DateTimeOffset(2026, 12, 4, 16, 30, 0, TimeSpan.FromHours(10));
        var sameDay = new DateTimeOffset(2026, 12, 4, 9, 5, 12, TimeSpan.FromHours(10));
        var earlierDay = new DateTimeOffset(2026, 12, 3, 21, 15, 0, TimeSpan.FromHours(10));

        var sameDayLocal = sameDay.ToLocalTime();
        var earlierDayLocal = earlierDay.ToLocalTime();
        var expectedSameDay = sameDayLocal.Date == now.ToLocalTime().Date
            ? sameDayLocal.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
            : sameDayLocal.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        var expectedEarlier = earlierDayLocal.ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expectedSameDay, DelegationView.FormatStartedAt(sameDay.ToUnixTimeMilliseconds(), now));
        Assert.Equal(expectedEarlier, DelegationView.FormatStartedAt(earlierDay.ToUnixTimeMilliseconds(), now));
        Assert.Equal("", DelegationView.FormatStartedAt(0, now));
    }

    [Fact]
    public void DismissAllDelegations_ClearsRunningAndSettledRows_AndIsIdempotent()
    {
        var harness = TestHarness.Create();
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-1", "settled worker", "finished", "done"));
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-2", "live worker", "running"));
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-3", "failed worker", "error", "boom"));

        var dismissed = subagents.DismissAllDelegations(lead.Id);
        Assert.Equal(3, dismissed);
        Assert.Equal(0, subagents.DismissAllDelegations(lead.Id));

        var snapshot = new ConversationAssembler(harness.Tools).Fold(lead.Session, agent: null);
        Assert.Empty(snapshot.Delegations);

        // If a cleared running child later finishes, it reappears in Completed with its description preserved.
        lead.Session.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload("child-2", null, "finished", "finished later"));
        var after = new ConversationAssembler(harness.Tools).Fold(lead.Session, agent: null);
        var row = Assert.Single(after.Delegations);
        Assert.Equal("child-2", row.ChildSessionId);
        Assert.Equal("live worker", row.Description);
        Assert.False(row.IsInProgress);
    }

    [Fact]
    public async Task ChildrenOfAsync_ReturnsChildrenInAscendingCreatedOrder()
    {
        await using var harness = TestHarness.Create(_ => Scripted.Text("done"));
        var subagents = SubagentService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var first = await subagents.SpawnAsync(lead, new SubagentRequest("a", "first"), CancellationToken.None);
        await Task.Delay(5);
        var second = await subagents.SpawnAsync(lead, new SubagentRequest("b", "second"), CancellationToken.None);

        var children = await subagents.ChildrenOfAsync(lead.Id);
        Assert.Equal(new[] { first.SessionId, second.SessionId }, children.Select(c => c.Id));
    }

    [Fact]
    public async Task SessionPanel_GroupsInProgressAndCompleted_AscendingWithStartTimes_AndClearAll()
    {
        var home = Path.Combine(Path.GetTempPath(), $"blazorly-delegation-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(home);
        try
        {
            await using var boot = new HarnessBootstrapper(new HarnessBootOptions(HomeDirectory: home));
            await boot.StartAsync(CancellationToken.None);

            var wsDir = Path.Combine(home, "workspace");
            Directory.CreateDirectory(wsDir);
            var ws = boot.Workspaces.Add("workspace", wsDir);
            var broker = new UiEventBroker();
            var facade = new SessionFacade(boot, broker);
            var session = facade.CreateSession(ws.Id);

            var t1 = new DateTimeOffset(2026, 12, 4, 10, 1, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var t2 = new DateTimeOffset(2026, 12, 4, 10, 2, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var t3 = new DateTimeOffset(2026, 12, 4, 10, 3, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var t4 = new DateTimeOffset(2026, 12, 4, 10, 4, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

            // child-1 and child-3 finish out of order; child-2 and child-4 remain in progress.
            session.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload("child-1", "alpha worker", "running"), new Session.AppendOptions(Time: t1));
            session.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload("child-2", "beta worker", "running"), new Session.AppendOptions(Time: t2));
            session.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload("child-3", "gamma worker", "running"), new Session.AppendOptions(Time: t3));
            session.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload("child-4", "delta worker", "running"), new Session.AppendOptions(Time: t4));
            session.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload("child-3", null, "finished", "gamma done"), new Session.AppendOptions(Time: t4 + 1000));
            session.Append(SessionEventTypes.SubagentStatus, new SessionPayloads.SubagentStatusPayload("child-1", null, "finished", "alpha done"), new Session.AppendOptions(Time: t4 + 2000));

            var assembler = new ConversationAssembler(boot.Tools, boot.Meter);
            var initial = assembler.Fold(session, agent: null).Delegations;
            var inProgress = initial.Where(d => d.IsInProgress).ToList();
            var completed = initial.Where(d => !d.IsInProgress).ToList();
            Assert.Equal(["child-2", "child-4"], inProgress.Select(d => d.ChildSessionId));
            Assert.Equal(["beta worker", "delta worker"], inProgress.Select(d => d.Description));
            Assert.Equal(["child-1", "child-3"], completed.Select(d => d.ChildSessionId));
            Assert.Equal(["alpha worker", "gamma worker"], completed.Select(d => d.Description));
            Assert.Equal(t1, completed[0].StartedAt);
            Assert.Equal(t2, inProgress[0].StartedAt);

            // Clear completed removes only completed rows; Clear all removes everything.
            Assert.Equal(2, facade.ClearSettledDelegations(session.Id));
            var afterSettled = assembler.Fold(session, agent: null).Delegations;
            Assert.Equal(["child-2", "child-4"], afterSettled.Select(d => d.ChildSessionId));
            Assert.All(afterSettled, d => Assert.True(d.IsInProgress));

            Assert.Equal(2, facade.ClearAllDelegations(session.Id));
            var afterAll = assembler.Fold(session, agent: null).Delegations;
            Assert.Empty(afterAll);
        }
        finally
        {
            try { Directory.Delete(home, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ConversationFold_ChildActivityFollowsLiveChild_AndRestartClearsStaleFailure()
    {
        var harness = TestHarness.Create();
        var parent = new Session(new SessionHeader { Id = "session-parent-child-state", CreatedAt = 1, Cwd = "/tmp" });
        var child = harness.Sessions.Create("session-sub-child-state",
            new SessionMeta(Cwd: "/tmp", ParentSession: parent.Id, DelegationDepth: 1));

        // The parent recorded a failed delegation.
        parent.Append(SessionEventTypes.SubagentStatus,
            new SessionPayloads.SubagentStatusPayload(child.Id, "worker", "error", "old failure"));
        child.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        child.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        child.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        child.Append(SessionEventTypes.TurnEnd,
            new SessionPayloads.TurnEnd(1, new TurnEndReason.Error("provider down", "QUOTA")));

        var assembler = new ConversationAssembler(harness.Tools, meter: null, harness.Sessions, harness.Agents);
        var failed = Assert.Single(assembler.Fold(parent, agent: null).Delegations);
        Assert.Equal("error", failed.Status);
        Assert.Equal("(the subagent failed: provider down)", failed.Summary);
        Assert.Equal("Thinking", failed.Activity);

        // The human opens the child and restarts it: its new turn is open and thinking.
        child.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(2));
        child.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(2, 1));
        child.Append(SessionEventTypes.AssistantChunk,
            new SessionPayloads.AssistantChunk(2, 1, new ReasoningDeltaChunk(0, "re-planning")));

        var thinking = Assert.Single(assembler.Fold(parent, agent: null).Delegations);
        Assert.Equal("running", thinking.Status);
        Assert.True(thinking.IsInProgress);
        Assert.Null(thinking.Summary); // stale failure reason is cleared while restarting
        Assert.Equal("Thinking", thinking.Activity);

        // A tool call in flight becomes the current activity.
        child.Append(SessionEventTypes.ToolCall,
            new SessionPayloads.ToolCall(2, 1, "call-1", "bash", "{\"command\":\"dotnet test\"}"));
        var runningTool = Assert.Single(assembler.Fold(parent, agent: null).Delegations);
        Assert.Equal("running", runningTool.Status);
        Assert.Contains("bash", runningTool.Activity);
        Assert.Contains("dotnet test", runningTool.Activity);

        // The restarted turn completes: status and summary flip to the fresh outcome.
        var surfaceAppend = new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append());
        child.Append(SessionEventTypes.ToolResult,
            new SessionPayloads.ToolResult(2, 1, Message.CreateToolResult("call-1", [new TextBlock("ok")])), surfaceAppend);
        child.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(2, 1, Message.CreateAssistant("scripted", "test", [new TextBlock("fixed on restart")])), surfaceAppend);
        child.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(2, 1));
        child.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(2, new TurnEndReason.Completed()));

        var finished = Assert.Single(assembler.Fold(parent, agent: null).Delegations);
        Assert.Equal("finished", finished.Status);
        Assert.False(finished.IsInProgress);
        Assert.Equal("fixed on restart", finished.Summary);
        Assert.Contains("bash", finished.Activity);
        Assert.Contains("dotnet test", finished.Activity);
    }

    [Fact]
    public void ProbeDelegation_TracksStreamingChunkAndSettledAssistantActivity()
    {
        var harness = TestHarness.Create();
        var child = harness.Sessions.Create("session-sub-probe",
            new SessionMeta(Cwd: "/tmp", ParentSession: "parent", DelegationDepth: 1));

        child.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        child.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        child.Append(SessionEventTypes.AssistantChunk,
            new SessionPayloads.AssistantChunk(1, 1, new TextDeltaChunk(0, "hello")));

        var streaming = child.ProbeDelegation();
        Assert.True(streaming.IsOpen);
        Assert.Equal("text-delta", streaming.LatestChunkType);
        Assert.True(streaming.PendingToolCount == 0);

        // Once the step's assistant message settles, stale chunks must not read as streaming.
        child.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1, Message.CreateAssistant("scripted", "test", [new TextBlock("hello there")])),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        var betweenSteps = child.ProbeDelegation();
        Assert.True(betweenSteps.IsOpen);
        Assert.Null(betweenSteps.LatestChunkType);
        Assert.True(betweenSteps.HasAssistantMessageInTurn);
        Assert.Equal("hello there", betweenSteps.LastAssistantText);

        child.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        child.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        var settled = child.ProbeDelegation();
        Assert.False(settled.IsOpen);
        Assert.Equal("completed", SubagentService.FinishKindOf(settled.EndReason!));
        Assert.Equal("finished", SubagentService.StatusOf(SubagentService.FinishKindOf(settled.EndReason!)));
    }

    [Fact]
    public async Task AskUserQuestion_FromDelegatedChild_NeverBlocksAndAnswersAutonomously()
    {
        await using var harness = TestHarness.Create(options =>
            options.SessionId is { Length: > 0 } id && id.Contains("sub")
                ? Scripted.Text("child reply")
                : Scripted.Text("lead reply"));
        SubagentService.Mount(harness.Ctx);
        harness.Tools.Register(new AskUserTool(harness.Ctx));
        var lead = harness.CreateAgent();

        var child = harness.Loop.Create(new SessionMeta(
            Cwd: lead.Session.Header.Cwd, ParentSession: lead.Id, DelegationDepth: 1));
        child.Followup(Message.CreateUserText("idle yourself"));
        await child.WhenIdleAsync();

        // no UserQuestionsService exists in this harness — without the guard this hangs/fails;
        // the delegated-child guard must answer instantly with standing guidance instead
        var result = await harness.Tools.Execute(Input(child, "ask_user_question", new
        {
            questions = new object[] { new { id = "q1", question = "Which database should I target?" } },
        }));
        Assert.False(result.IsError);
        var answer = result.Value.GetValueOrDefault().GetProperty("answers")[0].GetProperty("text").GetString();
        Assert.Contains("not available to delegated subagents", answer);
    }
}
