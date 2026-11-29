using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Subagents;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Llm.Adapters;
using Blazorly.Harness.Tools;

namespace Blazorly.Harness.Tests;

public class TeamTests
{
    private static ToolExecutionInput Input(Agent agent, string name, object args) => new()
    {
        Name = name,
        Arguments = JsonSerializer.SerializeToElement(args),
        CallId = $"call_{name}",
        Signal = CancellationToken.None,
        Agent = agent,
    };

    private static string Rendered(ToolExecutionResult result)
        => string.Join("\n", result.Content.OfType<TextBlock>().Select(b => b.Text));

    private static bool IsChildSession(GenerateOptions options, string? leadId)
        => options.SessionId is { Length: > 0 } id && id != leadId;

    [Fact]
    public async Task SpawnTeammate_AppendsRosterMemberAndStampsChildLineage()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChildSession(options, leadId)
                ? Scripted.Text("Teammate ready for assignments.")
                : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var result = await harness.Tools.Execute(Input(lead, "team", new { action = "spawn", label = "researcher" }));
        Assert.False(result.IsError);

        var member = Assert.Single(TeamService.Roster(lead.Session));
        Assert.Equal("researcher", member.Label);
        Assert.Equal(TeamMemberStatus.Idle, member.Status);
        Assert.Equal(member.SessionId, result.Value.GetValueOrDefault().GetProperty("sessionId").GetString());

        var childSession = harness.Sessions.Get(member.SessionId);
        Assert.NotNull(childSession);
        Assert.Equal(lead.Id, childSession!.Header.ParentSession);
        Assert.Equal(1, childSession.Header.DelegationDepth);
        Assert.Same(childSession, subagents.GetChild(member.SessionId)!.Session);
    }

    [Fact]
    public async Task ReportTool_QueuesDeliversAndInjectsIntoLeadInbox()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChildSession(options, leadId)
                ? Scripted.Text("Teammate standing by.")
                : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var service = TeamService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var spawn = await service.SpawnTeammateAsync(lead, "writer");
        var child = subagents.GetChild(spawn.SessionId);
        Assert.NotNull(child);

        var report = harness.Tools.Get("report", child!.ScopeKey);
        Assert.NotNull(report);
        var result = await harness.Tools.Execute(Input(child, "report", new { summary = "chapter one drafted", final = true }));
        Assert.False(result.IsError);

        Assert.Contains(lead.Session.Events, e => e.Type == SessionEventTypes.TeamMessageQueued);
        Assert.Contains(lead.Session.Events, e => e.Type == SessionEventTypes.TeamMessageDelivered);
        var message = Assert.Single(TeamService.Mailbox(lead.Session));
        Assert.Equal("chapter one drafted", message.Body);
        Assert.Equal(spawn.SessionId, message.From);
        Assert.Equal(lead.Id, message.To);

        Assert.Contains(lead.Session.Events, e => e.Type == SessionEventTypes.AgentInboxSpliced);
        var pending = Assert.Single(lead.Inbox.NextStep);
        Assert.StartsWith("[teammate writer] report team-msg-", pending.FlattenText());
        Assert.EndsWith("\nchapter one drafted", pending.FlattenText());
    }

    [Fact]
    public async Task ReportTool_NonFinalReportStaysInMailboxAndNeverInterruptsLead()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChildSession(options, leadId) ? Scripted.Text("standing by") : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var service = TeamService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var spawn = await service.SpawnTeammateAsync(lead, "writer");
        var child = subagents.GetChild(spawn.SessionId)!;

        var progress = await harness.Tools.Execute(Input(child, "report", new { summary = "halfway there" }));
        Assert.False(progress.IsError);
        Assert.Equal("recorded", progress.Value.GetValueOrDefault().GetProperty("status").GetString());
        Assert.Empty(lead.Inbox.NextStep); // progress must not steer the lead
        Assert.Equal("halfway there", Assert.Single(TeamService.Mailbox(lead.Session)).Body);

        var done = await harness.Tools.Execute(Input(child, "report", new { summary = "slice complete", final = true }));
        Assert.Equal("delivered", done.Value.GetValueOrDefault().GetProperty("status").GetString());
        var pending = Assert.Single(lead.Inbox.NextStep);
        Assert.EndsWith("\nslice complete", pending.FlattenText());
    }

    [Fact]
    public async Task ReportTool_FoldsRepeatedReportsIntoOnePendingRow()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChildSession(options, leadId) ? Scripted.Text("standing by") : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var service = TeamService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var spawn = await service.SpawnTeammateAsync(lead, "attention");
        var child = subagents.GetChild(spawn.SessionId)!;

        await harness.Tools.Execute(Input(child, "report", new { summary = "early contract proposal", final = true }));
        await harness.Tools.Execute(Input(child, "report", new { summary = "implementation present", task_id = "task-2", final = true }));
        await harness.Tools.Execute(Input(child, "report", new { summary = "slice complete", final = true }));

        // One teammate narrating three times must not queue three steering rows.
        var pending = Assert.Single(lead.Inbox.NextStep);
        var text = pending.FlattenText();
        Assert.Contains("supersedes 2 earlier report(s)", text);
        Assert.EndsWith("\nslice complete", text);
        Assert.DoesNotContain("early contract proposal", text);
        Assert.Equal(3, pending.Source.FoldCount);
    }

    [Fact]
    public async Task ReportTool_DedupesIdenticalRepeatButKeepsTheMailboxLedger()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChildSession(options, leadId) ? Scripted.Text("standing by") : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var service = TeamService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var spawn = await service.SpawnTeammateAsync(lead, "writer");
        var child = subagents.GetChild(spawn.SessionId)!;

        var first = await harness.Tools.Execute(Input(child, "report", new { summary = "chapter one drafted", final = true }));
        var second = await harness.Tools.Execute(Input(child, "report", new { summary = "chapter one drafted", final = true }));
        Assert.False(second.IsError);
        Assert.Equal("duplicate", second.Value.GetValueOrDefault().GetProperty("status").GetString());
        Assert.Equal("delivered", first.Value.GetValueOrDefault().GetProperty("status").GetString());

        Assert.Single(lead.Inbox.NextStep);
        Assert.Equal(1, Assert.Single(lead.Inbox.NextStep).Source.FoldCount);
        Assert.Equal(2, TeamService.Mailbox(lead.Session).Count);
    }

    [Fact]
    public async Task ReportTool_FoldsPerTeammateSoRowsStayAttributable()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChildSession(options, leadId) ? Scripted.Text("standing by") : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var service = TeamService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var attention = await service.SpawnTeammateAsync(lead, "attention");
        var model = await service.SpawnTeammateAsync(lead, "agent-model");
        var attentionChild = subagents.GetChild(attention.SessionId)!;
        var modelChild = subagents.GetChild(model.SessionId)!;

        await harness.Tools.Execute(Input(attentionChild, "report", new { summary = "attention one", final = true }));
        await harness.Tools.Execute(Input(modelChild, "report", new { summary = "model one", final = true }));
        await harness.Tools.Execute(Input(attentionChild, "report", new { summary = "attention two", final = true }));

        Assert.Equal(2, lead.Inbox.NextStep.Count);
        Assert.Contains(lead.Inbox.NextStep, m => m.FlattenText().EndsWith("\nattention two"));
        Assert.Contains(lead.Inbox.NextStep, m => m.FlattenText().EndsWith("\nmodel one"));
        Assert.All(lead.Inbox.NextStep, m => Assert.NotNull(m.Source.Fold));
        Assert.DoesNotContain(lead.Inbox.NextStep, m => m.FlattenText().Contains("attention one"));
    }

    [Fact]
    public async Task Inbox_FoldedNoticesAreCappedAndUserSteeringIsNeverEvicted()
    {
        await using var harness = TestHarness.Create();
        var agent = harness.CreateAgent();

        agent.Inject(Message.CreateUserText("human steering"));
        for (var i = 0; i < Inbox.MaxFoldedNotices + 4; i++)
        {
            var n = i;
            agent.Inbox.Fold(InboxTarget.NextStep, $"notice:{n}", _ => Message.CreateUserText($"notice {n}"));
        }

        Assert.Equal(Inbox.MaxFoldedNotices, agent.Inbox.NextStep.Count(m => m.Source.Fold is not null));
        Assert.Contains(agent.Inbox.NextStep, m => m.FlattenText() == "human steering");
        Assert.DoesNotContain(agent.Inbox.NextStep, m => m.FlattenText() == "notice 0");
        Assert.Contains(agent.Inbox.NextStep, m => m.FlattenText() == $"notice {Inbox.MaxFoldedNotices + 3}");
        Assert.Contains(agent.Session.Events, e => e.Type == SessionEventTypes.AgentInboxSpliced);
    }

    [Fact]
    public async Task Inbox_FoldReplaysFromTheSplicedEvents()
    {
        await using var harness = TestHarness.Create();
        var agent = harness.CreateAgent();

        var published = new List<SessionEvent>();
        var inbox = new Inbox(agent.Session, published.Add);
        inbox.Fold(InboxTarget.NextStep, "teammate:x", _ => Message.CreateUserText("note 1"));
        inbox.Fold(InboxTarget.NextStep, "teammate:x", _ => Message.CreateUserText("note 2"));
        inbox.Fold(InboxTarget.NextStep, "teammate:x", _ => Message.CreateUserText("note 3"));

        var replayed = new Inbox(agent.Session, _ => { }, agent.Session.Events);
        var row = Assert.Single(replayed.NextStep);
        Assert.Equal("note 3", row.FlattenText());
        Assert.Equal(3, row.Source.FoldCount);
        Assert.Equal("teammate:x", row.Source.Fold);
    }

    [Fact]
    public async Task SendMessage_ContinuesChildAndRecordsMailboxDelivery()
    {
        await using var harness = TestHarness.Create(options =>
            options.Messages.LastOrDefault()?.FlattenText().Contains("FIND-THE-ANSWER") == true
                ? Scripted.Text("pong: answer found")
                : Scripted.Text("teammate standing by."));
        SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var service = TeamService.Mount(harness.Ctx);
        var lead = harness.CreateAgent();

        var spawn = await service.SpawnTeammateAsync(lead, "scout");
        var result = await harness.Tools.Execute(Input(lead, "team",
            new { action = "send", session_id = spawn.SessionId, body = "FIND-THE-ANSWER and report back" }));
        Assert.False(result.IsError);
        Assert.Equal("pong: answer found", result.Value.GetValueOrDefault().GetProperty("reply").GetString());

        var mailbox = Assert.Single(TeamService.Mailbox(lead.Session));
        Assert.Equal("FIND-THE-ANSWER and report back", mailbox.Body);
        Assert.Equal(spawn.SessionId, mailbox.To);
        Assert.Contains(lead.Session.Events, e => e.Type == SessionEventTypes.TeamMessageDelivered);
        Assert.Equal(TeamMemberStatus.Idle, Assert.Single(TeamService.Roster(lead.Session)).Status);
    }

    [Fact]
    public async Task TeamTasks_CreateUpdateList_FoldLatestWins()
    {
        await using var harness = TestHarness.Create(_ => Scripted.Text("unused"));
        SubagentService.Mount(harness.Ctx);
        new TeamPlugin().Apply(harness.Ctx);
        var lead = harness.CreateAgent();

        var create = await harness.Tools.Execute(Input(lead, "team_task", new { action = "create", title = "write tests" }));
        Assert.False(create.IsError);
        var createdTask = create.Value.GetValueOrDefault().GetProperty("task");
        var taskId = createdTask.GetProperty("id").GetString();
        Assert.Equal("open", createdTask.GetProperty("status").GetString());

        var update = await harness.Tools.Execute(Input(lead, "team_task",
            new { action = "update", task_id = taskId, status = "in_progress", assignee = "session-sub-1" }));
        Assert.False(update.IsError);
        Assert.Equal("in_progress", update.Value.GetValueOrDefault().GetProperty("task").GetProperty("status").GetString());

        var list = await harness.Tools.Execute(Input(lead, "team_task", new { action = "list" }));
        Assert.False(list.IsError);
        Assert.Equal(1, list.Value.GetValueOrDefault().GetProperty("tasks").GetArrayLength());

        var task = Assert.Single(TeamService.Tasks(lead.Session));
        Assert.Equal(taskId, task.Id);
        Assert.Equal("write tests", task.Title);
        Assert.Equal("in_progress", task.Status);
        Assert.Equal("session-sub-1", task.Assignee);

        var missing = await harness.Tools.Execute(Input(lead, "team_task",
            new { action = "update", task_id = "task-999", status = "done" }));
        Assert.True(missing.IsError);
        Assert.Equal("TASK_NOT_FOUND", missing.Error!.Info!.Code);

        var done = await harness.Tools.Execute(Input(lead, "team_task", new { action = "update", task_id = taskId, status = "done" }));
        Assert.False(done.IsError);
        Assert.Equal("done", Assert.Single(TeamService.Tasks(lead.Session)).Status);
        Assert.Equal("session-sub-1", Assert.Single(TeamService.Tasks(lead.Session)).Assignee); // omitted fields keep values
        Assert.Contains("(done)", Rendered(done));
    }
}

public class WorkflowTests
{
    private static ToolExecutionInput Input(Agent agent, string name, object args) => new()
    {
        Name = name,
        Arguments = JsonSerializer.SerializeToElement(args),
        CallId = $"call_{name}",
        Signal = CancellationToken.None,
        Agent = agent,
    };

    private static string Rendered(ToolExecutionResult result)
        => string.Join("\n", result.Content.OfType<TextBlock>().Select(b => b.Text));

    private static string Flatten(GenerateOptions options)
        => string.Concat(options.Messages.Select(m => m.FlattenText()));

    [Fact]
    public async Task Workflow_ChainsStepSummariesIntoTheNextPrompt()
    {
        var calls = new List<GenerateOptions>();
        await using var harness = TestHarness.Create(options =>
        {
            calls.Add(options);
            var last = options.Messages.LastOrDefault()?.FlattenText() ?? "";
            if (last.Contains("STEP-ONE")) return Scripted.Text("did step A");
            if (last.Contains("STEP-TWO")) return Scripted.Text("did step B");
            return Scripted.Text("lead fallback");
        });
        var subagents = SubagentService.Mount(harness.Ctx);
        new WorkflowPlugin().Apply(harness.Ctx);
        var lead = harness.CreateAgent();

        var result = await harness.Tools.Execute(Input(lead, "workflow", new
        {
            name = "pipeline",
            steps = new object[]
            {
                new { prompt = "STEP-ONE: survey the code" },
                new { prompt = "STEP-TWO: write the patch", description = "second stage" },
            },
        }));
        Assert.False(result.IsError);

        var text = Rendered(result);
        Assert.Contains("did step A", text);
        Assert.Contains("did step B", text);
        Assert.Equal("completed", result.Value.GetValueOrDefault().GetProperty("status").GetString());
        var steps = result.Value.GetValueOrDefault().GetProperty("steps");
        Assert.Equal(2, steps.GetArrayLength());
        Assert.Equal("did step A", steps[0].GetProperty("summary").GetString());

        var children = subagents.ChildrenOf(lead.Id);
        Assert.Equal(2, children.Count);
        Assert.All(children, h => Assert.Equal(lead.Id, h.ParentSession));
        Assert.All(children, h => Assert.Equal(1, h.DelegationDepth));
        Assert.Contains(steps[0].GetProperty("session_id").GetString(), children.Select(c => c.Id));

        // the second child's prompt carried the first step's summary as context
        var second = calls.Single(o => Flatten(o).Contains("STEP-TWO"));
        Assert.Contains("did step A", Flatten(second));
    }

    [Fact]
    public async Task Ralph_CompleteMarker_StopsAfterOneRound()
    {
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
            IsChild(options, leadId)
                ? Scripted.Text("working\nOBJECTIVE_COMPLETE")
                : Scripted.Text("lead reply"));
        var subagents = SubagentService.Mount(harness.Ctx);
        new WorkflowPlugin().Apply(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var result = await harness.Tools.Execute(Input(lead, "ralph", new { objective = "clean the repo", max_rounds = 3 }));
        Assert.False(result.IsError);
        Assert.Single(subagents.ChildrenOf(lead.Id));

        Assert.Equal("complete", result.Value.GetValueOrDefault().GetProperty("status").GetString());
        var rounds = result.Value.GetValueOrDefault().GetProperty("rounds");
        Assert.Equal(1, rounds.GetArrayLength());
        Assert.Equal("complete", rounds[0].GetProperty("outcome").GetString());
        Assert.Equal("working", rounds[0].GetProperty("summary").GetString());
        Assert.Contains("Final status: complete", Rendered(result));
    }

    [Fact]
    public async Task Ralph_BlockedThenComplete_RunsTwoRoundsWithBlockerHandoff()
    {
        var childCalls = new List<GenerateOptions>();
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
        {
            if (IsChild(options, leadId))
            {
                childCalls.Add(options);
                return childCalls.Count == 1
                    ? Scripted.Text("stuck\nOBJECTIVE_BLOCKED: missing file")
                    : Scripted.Text("done\nOBJECTIVE_COMPLETE");
            }
            return Scripted.Text("lead reply");
        });
        var subagents = SubagentService.Mount(harness.Ctx);
        new WorkflowPlugin().Apply(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var result = await harness.Tools.Execute(Input(lead, "ralph", new { objective = "restore the build" }));
        Assert.False(result.IsError);
        Assert.Equal(2, subagents.ChildrenOf(lead.Id).Count);
        Assert.Equal(2, childCalls.Count);

        Assert.Equal("complete", result.Value.GetValueOrDefault().GetProperty("status").GetString());
        var rounds = result.Value.GetValueOrDefault().GetProperty("rounds");
        Assert.Equal(2, rounds.GetArrayLength());
        Assert.Equal("blocked", rounds[0].GetProperty("outcome").GetString());
        Assert.Equal("stuck", rounds[0].GetProperty("summary").GetString());
        Assert.Equal("complete", rounds[1].GetProperty("outcome").GetString());

        // round 2 was handed the blocker to clear
        Assert.Contains("missing file", Flatten(childCalls[1]));
        Assert.Contains("Previous round handoff", Flatten(childCalls[1]));
    }

    [Fact]
    public async Task Ralph_ExhaustedRounds_ReturnsPartialReport()
    {
        var childCalls = new List<GenerateOptions>();
        string? leadId = null;
        await using var harness = TestHarness.Create(options =>
        {
            if (IsChild(options, leadId))
            {
                childCalls.Add(options);
                return Scripted.Text($"round {childCalls.Count}: still working");
            }
            return Scripted.Text("lead reply");
        });
        var subagents = SubagentService.Mount(harness.Ctx);
        new WorkflowPlugin().Apply(harness.Ctx);
        var lead = harness.CreateAgent();
        leadId = lead.Id;

        var result = await harness.Tools.Execute(Input(lead, "ralph", new { objective = "make every test pass", max_rounds = 3 }));
        Assert.False(result.IsError);
        Assert.Equal(3, subagents.ChildrenOf(lead.Id).Count);
        Assert.Equal(3, childCalls.Count);

        Assert.Equal("partial", result.Value.GetValueOrDefault().GetProperty("status").GetString());
        var rounds = result.Value.GetValueOrDefault().GetProperty("rounds");
        Assert.Equal(3, rounds.GetArrayLength());
        Assert.All(rounds.EnumerateArray(), r => Assert.Equal("progress", r.GetProperty("outcome").GetString()));

        // each unfinished round's summary became the next round's handoff
        Assert.Contains("round 1: still working", Flatten(childCalls[1]));
        Assert.Contains("round 2: still working", Flatten(childCalls[2]));
        Assert.Contains("Final status: partial", Rendered(result));
    }

    private static bool IsChild(GenerateOptions options, string? leadId)
        => options.SessionId is { Length: > 0 } id && id != leadId;
}
