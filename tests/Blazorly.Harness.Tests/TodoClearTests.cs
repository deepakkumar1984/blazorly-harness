using System.Text.Json;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Tests;

/// <summary>
/// Task-list clearing: the panel's Clear button appends a log-only reset, and the agent can
/// clear via an empty todo_write. History stays in the log; only the latest-wins fold resets.
/// </summary>
public class TodoClearTests
{
    [Fact]
    public void TodoClear_ResetsLatestTodosUntilNextSnapshot()
    {
        var session = new Session(new SessionHeader { Id = "session-todos", CreatedAt = 1, Cwd = "/tmp" });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite(
            [new TodoItem("first", TodoItem.Pending), new TodoItem("second", TodoItem.Completed)]));
        Assert.Equal(2, session.LatestTodos()!.Count);

        // The Clear button appends outside any turn/step: no validation may reject it.
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        session.Append(SessionEventTypes.TodoClear, new { cleared = true });
        Assert.Empty(session.LatestTodos()!);

        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(2));
        session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite(
            [new TodoItem("fresh", TodoItem.InProgress)]));
        Assert.Equal("fresh", Assert.Single(session.LatestTodos()!).Content);
    }

    [Fact]
    public async Task TodoWriteTool_AcceptsEmptyListToClear()
    {
        await using var harness = TestHarness.Create(_ => Scripted.Text("unused"));
        var agent = harness.CreateAgent();
        agent.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        agent.Session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        agent.Session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite(
            [new TodoItem("stale", TodoItem.Completed)]));

        var result = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "todo_write",
            Arguments = JsonSerializer.SerializeToElement(new { todos = Array.Empty<object>() }),
            CallId = "call_todo_clear",
            Signal = CancellationToken.None,
            Agent = agent,
        });

        Assert.False(result.IsError);
        Assert.Empty(agent.Session.LatestTodos()!);
        Assert.Contains("Cleared", result.Content.OfType<TextBlock>().Single().Text);

        agent.Session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        agent.Session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
    }

    [Fact]
    public void TodoGuidance_SurvivesWorkspaceIdentityOverride()
    {
        // The mandatory task-list discipline lives in its own prompt section (and the tool description),
        // so a workspace identity override must not drop it.
        var harness = TestHarness.Create();
        harness.Loop.IdentityOverride = _ => "Custom workspace identity.";
        var agent = harness.CreateAgent();
        var text = SystemPromptService.RenderPrompt(harness.Prompt.Assemble(agent, agent.Session.Header.Cwd));
        Assert.Contains("Custom workspace identity.", text);
        Assert.Contains("## Task List (Mandatory)", text);
        Assert.Contains("Never finish with a pending or in_progress task left open", text);
        Assert.Contains("Never batch task updates at the end", text);
    }

    [Fact]
    public async Task TodoWriteTool_RemindsToKeepUpdatingWhileOpenTasksRemain()
    {
        await using var harness = TestHarness.Create(_ => Scripted.Text("unused"));
        var agent = harness.CreateAgent();
        agent.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        agent.Session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));

        var openResult = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "todo_write",
            Arguments = JsonSerializer.SerializeToElement(new
            {
                todos = new object[]
                {
                    new { content = "Step 1", status = TodoItem.InProgress },
                    new { content = "Step 2", status = TodoItem.Pending },
                },
            }),
            CallId = "call_open",
            Signal = CancellationToken.None,
            Agent = agent,
        });
        var openText = openResult.Content.OfType<TextBlock>().Single().Text;
        Assert.Contains("1 pending, 1 in progress, 0 completed", openText);
        Assert.Contains("Keep updating this list with todo_write", openText);

        var doneResult = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "todo_write",
            Arguments = JsonSerializer.SerializeToElement(new
            {
                todos = new object[]
                {
                    new { content = "Step 1", status = TodoItem.Completed },
                    new { content = "Step 2", status = TodoItem.Completed },
                },
            }),
            CallId = "call_done",
            Signal = CancellationToken.None,
            Agent = agent,
        });
        var doneText = doneResult.Content.OfType<TextBlock>().Single().Text;
        Assert.Contains("0 pending, 0 in progress, 2 completed", doneText);
        Assert.DoesNotContain("Keep updating this list", doneText);

        agent.Session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        agent.Session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
    }

    [Fact]
    public async Task StaleTaskReminder_FiresAfterThresholdSteps_AndResetsOnTodoUpdate()
    {
        var step = 0;
        var seenReminders = new List<(int Step, string Text)>();
        await using var harness = TestHarness.Create(options =>
        {
            step++;
            var reminder = options.Messages
                .LastOrDefault(m => m.Source.Kind == "plugin" && m.Source.Plugin == "todo" && m.Source.Form == "reminder");
            if (reminder is not null && options.Messages[^1] == reminder)
                seenReminders.Add((step, reminder.FlattenText()));

            return step switch
            {
                1 => Scripted.ToolCalls(("todo_write", new
                {
                    todos = new object[]
                    {
                        new { content = "Read code", status = TodoItem.InProgress },
                        new { content = "Ship fix", status = TodoItem.Pending },
                    },
                })),
                2 or 3 or 4 => Scripted.ToolCalls(("probe", new { value = $"work-{step}" })),
                // Step 5 sees the stale reminder and updates todo_write to all completed.
                5 => Scripted.ToolCalls(("todo_write", new
                {
                    todos = new object[]
                    {
                        new { content = "Read code", status = TodoItem.Completed },
                        new { content = "Ship fix", status = TodoItem.Completed },
                    },
                })),
                6 or 7 or 8 => Scripted.ToolCalls(("probe", new { value = $"post-{step}" })),
                _ => Scripted.Text("All done."),
            };
        });
        harness.Tools.Register(new ProbeTool());
        var agent = harness.CreateAgent();
        agent.Followup(Message.CreateUserText("Do the multi-step work"));
        await agent.WhenIdleAsync();

        // Only step 5 (3 steps after step 1's todo_write) received a reminder; once all tasks
        // were marked completed on step 5, steps 6-9 never got reminded again.
        var single = Assert.Single(seenReminders);
        Assert.Equal(5, single.Step);
        Assert.Contains("- [in_progress] Read code", single.Text);
        Assert.Contains("- [pending] Ship fix", single.Text);

        // Plugin reminders stay hidden from user chat bubbles.
        var snapshot = new ConversationAssembler(harness.Tools).Fold(agent.Session, agent);
        Assert.DoesNotContain(snapshot.Nodes, n => n.Kind == "user" && (n.Message?.FlattenText().Contains("Current task list:") ?? false));
    }

    [Fact]
    public async Task StaleTaskReminder_FiresAfterCompaction_AndSkipsSubagents()
    {
        var leadReminders = 0;
        var childReminders = 0;
        await using var harness = TestHarness.Create(options =>
        {
            var hasReminder = options.Messages.Any(m => m.Source.Kind == "plugin" && m.Source.Plugin == "todo" && m.Source.Form == "reminder");
            if (hasReminder)
            {
                if (options.SessionId?.Contains("child") == true) childReminders++;
                else leadReminders++;
            }
            return Scripted.Text("ok");
        });

        var lead = harness.CreateAgent();
        lead.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        lead.Session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite([new TodoItem("Finish migration", TodoItem.InProgress)]));
        lead.Session.Append(SessionEventTypes.CompactionEnd, new { compactionId = "c1", turn = 1 });
        lead.Session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));

        lead.Followup(Message.CreateUserText("continue"));
        await lead.WhenIdleAsync();
        Assert.Equal(1, leadReminders);

        // Delegated child sessions never get todo reminders even after compaction.
        var child = harness.Loop.Create(
            meta: new SessionMeta(Cwd: lead.Session.Header.Cwd, ParentSession: lead.Id, DelegationDepth: 1),
            sessionId: "session-child-todo");
        child.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        child.Session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite([new TodoItem("Child work", TodoItem.InProgress)]));
        child.Session.Append(SessionEventTypes.CompactionEnd, new { compactionId = "c2", turn = 1 });
        child.Session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));

        child.Followup(Message.CreateUserText("continue"));
        await child.WhenIdleAsync();
        Assert.Equal(0, childReminders);
    }

    [Fact]
    public void ConversationFold_ClearHidesPanel()
    {
        var harness = TestHarness.Create();
        var session = new Session(new SessionHeader { Id = "session-todo-fold", CreatedAt = 1, Cwd = "/tmp" });
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite(
            [new TodoItem("work", TodoItem.InProgress)]));
        session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        session.Append(SessionEventTypes.TodoClear, new { cleared = true });

        var snapshot = new ConversationAssembler(harness.Tools).Fold(session, agent: null);
        Assert.Empty(snapshot.Todos);
    }
}
