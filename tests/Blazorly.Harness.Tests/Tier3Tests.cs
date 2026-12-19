using System.Text.Json;
using Blazorly.Harness.Cli;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Compaction;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Llm.Adapters;
using Blazorly.Harness.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>Boots the real composition in an isolated BLAZORLY_HOME (env restored per test).
/// All classes deriving from this base must also carry [Collection("BlazorlyHome")]: they share
/// the process-global BLAZORLY_HOME, so they must never run concurrently with each other.</summary>
[CollectionDefinition("BlazorlyHome", DisableParallelization = true)]
public class BlazorlyHomeCollection { }

public abstract class BootstrapperTestBase : IDisposable
{
    protected readonly string Home = Path.Combine(Path.GetTempPath(), "blazorly-cli-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string? _previousHome = Environment.GetEnvironmentVariable("BLAZORLY_HOME");

    protected BootstrapperTestBase()
    {
        Directory.CreateDirectory(Home);
        Environment.SetEnvironmentVariable("BLAZORLY_HOME", Home);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("BLAZORLY_HOME", _previousHome);
        try { Directory.Delete(Home, recursive: true); } catch (IOException) { }
    }
}

[Collection("BlazorlyHome")]
public class HeadlessRunnerTests : BootstrapperTestBase
{
    private string Workspace()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-cli-ws-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir); // bash runs with this cwd; a missing dir fails tools fast and breaks timeout timing
        return dir;
    }

    /// <summary>Routes the isolated home at a local OpenAI-compatible fake (tools then summary).</summary>
    private FakeOpenAiServer FakeRoute(int chunkDelayMs = 0)
    {
        var server = new FakeOpenAiServer(chunkDelayMs);
        ScriptedSettings.WriteFakeRoute(Home, server.BaseUrl);
        return server;
    }

    [Fact]
    public async Task Run_CompletesWithExitZero_PersistsSession_StreamsJsonEnvelope()
    {
        var workspace = Workspace();
        var output = new StringWriter();
        using var server = FakeRoute();
        var result = await HeadlessRunner.RunAsync(new HeadlessOptions
        {
            Job = "run the scripted task",
            WorkspacePath = workspace,
            Json = true,
            Out = output,
        });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("completed", result.Finish);
        Assert.NotNull(result.SessionId);
        var envelope = JsonDocument.Parse(output.ToString()).RootElement;
        Assert.Equal(result.SessionId, envelope.GetProperty("sessionId").GetString());
        Assert.Contains("scripted run completed", envelope.GetProperty("response").GetString());
        Assert.True(File.Exists(Path.Combine(Home, "sessions.db"))); // sqlite default persists the session
        Assert.True(Directory.Exists(Path.Combine(Home, "spills"))); // the full composition booted
        // Headless CLI runs have no interactive human prompt: interactive-only tools must stay off the wire.
        Assert.NotNull(server.LastRequestBody);
        Assert.DoesNotContain("\"ask_user_question\"", server.LastRequestBody, StringComparison.Ordinal);
        Assert.DoesNotContain("\"exit_plan_mode\"", server.LastRequestBody, StringComparison.Ordinal);
        Assert.Contains("\"bash\"", server.LastRequestBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resume_ContinuesTheSameSession()
    {
        var workspace = Workspace();
        using var server = FakeRoute();
        var first = await HeadlessRunner.RunAsync(new HeadlessOptions
        {
            Job = "run the scripted task",
            WorkspacePath = workspace,
            Quiet = true,
        });
        Assert.Equal(0, first.ExitCode);

        var second = await HeadlessRunner.RunAsync(new HeadlessOptions
        {
            Job = "and once more",
            WorkspacePath = workspace,
            ResumeSessionId = first.SessionId,
            Quiet = true,
        });
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Contains("scripted run completed", second.Response);
    }

    [Fact]
    public async Task Timeout_AbortsTheRun_ExitThree()
    {
        using var server = FakeRoute(); // no pacing: the scripted bash sleeps 2.5s, so the 1s timeout lands mid-tool (abort); pacing the SSE stream would cancel mid-read, which HTTP adapters report as a turn error, not an abort
        var result = await HeadlessRunner.RunAsync(new HeadlessOptions
        {
            Job = "run the scripted task",
            WorkspacePath = Workspace(),
            TimeoutSeconds = 1,
            Quiet = true,
        });
        Assert.Equal(3, result.ExitCode);
        Assert.Equal("aborted", result.Finish);
    }

    [Fact]
    public async Task ProviderFailure_TurnEndsInError_ExitTwo()
    {
        var result = await HeadlessRunner.RunAsync(new HeadlessOptions
        {
            Job = "anything",
            WorkspacePath = Workspace(),
            Provider = "no-such-provider",
            Model = "no-such-model",
            Quiet = true,
        });
        Assert.Equal(2, result.ExitCode);
        Assert.Equal("error", result.Finish);
    }

    [Fact]
    public async Task SessionsCommand_ListsPersistedSessions()
    {
        var workspace = Workspace();
        using var server = FakeRoute();
        var run = await HeadlessRunner.RunAsync(new HeadlessOptions
        {
            Job = "run the scripted task",
            WorkspacePath = workspace,
            Quiet = true,
        });
        Assert.Equal(0, run.ExitCode);

        var output = new StringWriter();
        var exit = await HeadlessRunner.ListSessionsAsync(new HeadlessOptions { WorkspacePath = workspace, Out = output });
        Assert.Equal(0, exit);
        Assert.Contains(run.SessionId!, output.ToString());
    }
}

public class CompactionPrunerTests
{
    private static Agent AgentWithBigToolResult(TestHarness harness, string marker, int bulkChars)
    {
        var agent = harness.CreateAgent();
        agent.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        agent.Session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        // The assistant message that owns the call must be on the surface: providers reject a tool
        // result with no preceding tool_calls, and DeriveMessages drops the orphan (MessagePairing).
        agent.Session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1, Llm.Message.CreateAssistant("scripted", "test",
                [new ToolCallBlock("call_1", "bash", "{}")])),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        var call = agent.Session.Append(SessionEventTypes.ToolCall,
            new SessionPayloads.ToolCall(1, 1, "call_1", "bash", "{}"));
        var message = Llm.Message.CreateToolResult("call_1",
            [new TextBlock($"{marker}-" + new string('x', bulkChars))]);
        agent.Session.Append(SessionEventTypes.ToolResult,
            new SessionPayloads.ToolResult(1, 1, message),
            new Session.AppendOptions(SourceEventSeqs: [call.Seq], SurfaceOp: new SurfaceOp.Append()));
        agent.Session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        agent.Session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));
        return agent;
    }

    private static void Fill(Agent agent, int messages, int chars)
    {
        for (var i = 0; i < messages; i++)
        {
            agent.Session.Append(SessionEventTypes.UserMessage, Message.CreateUserText(new string('y', chars) + $" #{i}"),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        }
    }

    [Fact]
    public async Task Prune_ReplacesOldOversizedToolResultInPlace()
    {
        await using var harness = TestHarness.Create();
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions { PrunerChars = 500 });
        var agent = AgentWithBigToolResult(harness, "BULK-MARKER", 5_000);
        Fill(agent, 5, 100);

        var prunedTokens = await compaction.PruneAsync(agent);

        Assert.True(prunedTokens > 1_000);
        // The replacement node is a user message carrying a rewritten tool-result block.
        var replaced = agent.Session.Events.Last(e => e.Type == SessionEventTypes.UserMessage && e.SurfaceOp is SurfaceOp.Replace);
        var replacedBlock = Assert.IsType<ToolResultBlock>(SessionEventRead.MessageOf(replaced).Content.Single());
        Assert.Equal("call_1", replacedBlock.ToolCallId);
        Assert.Contains("[tool output pruned: 5012 chars from 'bash'", replacedBlock.Content.OfType<TextBlock>().Single().Text);
        Assert.Contains(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionPrune
            && e.Data.GetProperty("prunedChars").GetInt64() == 5_012);
        // the newest quarter stays verbatim
        Assert.Contains("y", string.Join("\n", agent.Session.DeriveMessages().Select(m => m.FlattenText())));
    }

    [Fact]
    public async Task PruningAlone_CanSatisfyTheTrigger_WithoutAnyModelCall()
    {
        var llmCalls = 0;
        await using var harness = TestHarness.Create(options =>
        {
            llmCalls++;
            return Scripted.Text("should not be needed");
        });
        // Pin the header, then: trigger ~2211 tokens = header (~1340) + bulk (~1250) + fill crosses
        // it; pruning the bulk clears it.
        harness.UseMinimalIdentity();
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions
        {
            ContextWindowTokens = 8_192,
            Threshold = 0.27,
            KeepRatio = 0.05,
            PrunerChars = 500,
        });
        var agent = AgentWithBigToolResult(harness, "BULK-MARKER", 5_000);
        Fill(agent, 4, 100);
        Assert.True(compaction.ShouldCompact(agent));

        await compaction.PruneAsync(agent);

        Assert.False(compaction.ShouldCompact(agent)); // pure-prune path: no summary needed
        Assert.Equal(0, llmCalls);                      // the model was never called
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionSummary);
    }

    [Fact]
    public async Task Compact_SummarizesThePrunedInput_NotTheBulk()
    {
        string? summaryInput = null;
        await using var harness = TestHarness.Create(options =>
        {
            if (options.Purpose == "compaction")
            {
                summaryInput = string.Join("\n", options.Messages.Select(m => m.FlattenText()));
                return Scripted.Text("SUMMARY: pruned and summarized.");
            }
            return Scripted.Text("ok");
        });
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions
        {
            ContextWindowTokens = 8_192,
            Threshold = 0.27,
            KeepRatio = 0.05,
            PrunerChars = 500,
        });
        var agent = AgentWithBigToolResult(harness, "BULK-MARKER", 5_000);
        Fill(agent, 8, 300); // large enough that pruning alone cannot clear the trigger

        Assert.True(compaction.ShouldCompact(agent));
        await compaction.CompactAsync(agent);

        Assert.NotNull(summaryInput);
        Assert.DoesNotContain("BULK-MARKER", summaryInput); // the summary never read the bulk
        Assert.Contains(agent.Session.Events, e => e.Type == SessionEventTypes.CompactionSummary);
        var derivedText = string.Join("\n", agent.Session.DeriveMessages().Select(m => m.FlattenText()));
        Assert.Contains("SUMMARY: pruned and summarized.", derivedText);
    }

    [Fact]
    public async Task ManualCompact_KeepsARecentTailInsteadOfOnlyTheLastNode()
    {
        await using var harness = TestHarness.Create(options => options.Purpose == "compaction"
            ? Scripted.Text("SUMMARY: older context summarized.")
            : Scripted.Text("ok"));
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions());
        var agent = harness.CreateAgent();
        for (var i = 0; i < 12; i++)
        {
            agent.Session.Append(SessionEventTypes.UserMessage,
                Message.CreateUserText($"MARKER-{i:D2} " + new string('z', 400)),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        }

        var shadowed = await compaction.CompactKeepingRecentAsync(agent);

        Assert.True(shadowed > 0);
        var derived = agent.Session.DeriveMessages();
        var text = string.Join("\n", derived.Select(m => m.FlattenText()));
        Assert.Contains("SUMMARY: older context summarized.", text);
        // Manual compaction keeps the newest quarter verbatim: several recent messages stay,
        // not just the newest node (that is the harsh keepTokens: 0 behavior).
        Assert.Contains("MARKER-11", text);
        Assert.Contains("MARKER-10", text);
        Assert.DoesNotContain("MARKER-00", text);
        Assert.True(derived.Count >= 3, $"expected a live tail, got {derived.Count} messages");
    }

    [Fact]
    public async Task Window_ResolvesFromTheModelCatalog_CappedByTheGlobalOption()
    {
        await using var harness = TestHarness.Create();
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions { ContextWindowTokens = 100_000, Threshold = 0.5 });
        harness.Llm.RegisterAdapter(new CatalogAdapter("tiny"));
        harness.Llm.RegisterAdapter(new CatalogAdapter("huge", 1_000_000));

        // Agent selection defaults override per-call options, so switch the default route.
        harness.Loop.DefaultSelection = new LlmCallConfig { Provider = "tiny", Model = "tiny-model" };
        var tinyAgent = harness.CreateAgent();
        Assert.Equal(1_000, compaction.ResolveWindow(tinyAgent)); // smaller catalog wins over the option
        Assert.Equal(500, compaction.TriggerFor(tinyAgent));

        // A model advertising a huge window (GLM-5.3 claims 1M) is capped by the operator's
        // usable-window setting — otherwise the trigger/keep targets anchor to a window the
        // service class can never deliver (500 tok/s prefill makes 1M ≈ half an hour).
        harness.Loop.DefaultSelection = new LlmCallConfig { Provider = "huge", Model = "tiny-model" };
        var cappedAgent = harness.CreateAgent();
        Assert.Equal(100_000, compaction.ResolveWindow(cappedAgent));
        Assert.Equal(50_000, compaction.TriggerFor(cappedAgent));

        harness.Loop.DefaultSelection = new LlmCallConfig { Provider = "scripted", Model = "test" };
        var defaultAgent = harness.CreateAgent(); // replay/demo has no catalog window
        Assert.Equal(100_000, compaction.ResolveWindow(defaultAgent));
    }

    private sealed class CatalogAdapter(string provider, int window = 1_000) : LlmAdapter
    {
        public override string Provider { get; } = provider;
        public override IAsyncEnumerable<StreamChunk> Stream(GenerateOptions options, CancellationToken ct = default)
            => throw new LlmException(LlmErrorCodes.NoAdapter, "catalog stub never streams");
        public override IReadOnlyList<LlmModelInfo> ListModels() =>
            [new LlmModelInfo(Provider, "tiny-model", "Tiny", ContextWindowTokens: window)];
    }
}

[Collection("BlazorlyHome")]
public class CompactCommandTests : BootstrapperTestBase
{
    [Fact]
    public async Task CompactCommand_GuardsThenCompacts()
    {
        using var llm = new FakeOpenAiServer();
        ScriptedSettings.WriteFakeRoute(Home, llm.BaseUrl);
        var bootstrapper = new HarnessBootstrapper();
        await bootstrapper.StartAsync(CancellationToken.None);
        try
        {
            bootstrapper.Workspaces.Ensure(Home);
            var facade = new SessionFacade(bootstrapper, new UiEventBroker());
            var session = facade.CreateSession();

            // Guard: an empty session has nothing to compact.
            var empty = facade.TryCommand(session.Id, "/compact");
            Assert.NotNull(empty);
            Assert.False(empty!.Ok);
            Assert.Contains("nothing to compact", empty.Text);

            await facade.PromptAsync(session.Id, "run the scripted task", "queue");
            for (var i = 0; i < 100 && session.Events.All(e => e.Type != SessionEventTypes.TurnEnd); i++)
            {
                await Task.Delay(100);
            }

            var outcome = facade.TryCommand(session.Id, "/compact");
            Assert.NotNull(outcome);
            Assert.True(outcome!.Ok, outcome.Text);
            Assert.Contains("compaction started", outcome.Text);

            for (var i = 0; i < 100 && session.Events.All(e => e.Type != SessionEventTypes.CompactionEnd); i++)
            {
                await Task.Delay(100);
            }
            Assert.Contains(session.Events, e => e.Type == SessionEventTypes.CompactionEnd);
        }
        finally
        {
            await bootstrapper.DisposeAsync();
        }
    }

    [Fact]
    public async Task CompactCommand_IsRejectedWhileRunning()
    {
        using var llm = new FakeOpenAiServer(chunkDelayMs: 50);
        ScriptedSettings.WriteFakeRoute(Home, llm.BaseUrl);
        var bootstrapper = new HarnessBootstrapper();
        await bootstrapper.StartAsync(CancellationToken.None);
        try
        {
            bootstrapper.Workspaces.Ensure(Home);
            var facade = new SessionFacade(bootstrapper, new UiEventBroker());
            var session = facade.CreateSession();
            await facade.PromptAsync(session.Id, "run the scripted task", "queue");
            for (var i = 0; i < 100 && session.Events.All(e => e.Type != SessionEventTypes.StepStart); i++)
            {
                await Task.Delay(100);
            }

            var outcome = facade.TryCommand(session.Id, "/compact");
            Assert.NotNull(outcome);
            Assert.False(outcome!.Ok);
            Assert.Contains("busy", outcome.Text);

            for (var i = 0; i < 100 && session.Events.All(e => e.Type != SessionEventTypes.TurnEnd); i++)
            {
                await Task.Delay(100);
            }
        }
        finally
        {
            await bootstrapper.DisposeAsync();
        }
    }
}

/// <summary>The multi-question ask contract: the UI drafts every answer locally and submits
/// one concatenated payload ("id=text\u0001id=text…"), which must resolve the pending interaction
/// with an answer per pair — including several pairs for one multi-select question.</summary>
[Collection("BlazorlyHome")]
public class UserQuestionsTests : BootstrapperTestBase
{
    [Fact]
    public async Task MultiAnswerPayload_DeliversEveryAnswer()
    {
        var boot = new HarnessBootstrapper();
        await boot.StartAsync(CancellationToken.None);
        try
        {
            var interactions = new UiInteractions(new UiEventBroker());
            interactions.Mount(boot);

            var ask = boot.UserQuestions.AskAsync(
            [
                new Core.AskQuestion("q1", "Color?", Options: [new Core.AskOption("red"), new Core.AskOption("blue")]),
                new Core.AskQuestion("q2", "Sizes?", MultiSelect: true),
            ], CancellationToken.None);

            var pending = Assert.Single(interactions.Pending, p => p.Kind == "question");
            Assert.Equal(2, pending.Questions!.Count);

            interactions.TryAnswer(pending.Id, "q1=red\u0001q2=large\u0001q2=compact");

            var answers = await ask;
            Assert.Equal(3, answers.Count);
            Assert.Equal(("q1", "red"), (answers[0].Id, answers[0].Text));
            Assert.Equal(("q2", "large"), (answers[1].Id, answers[1].Text));
            Assert.Equal(("q2", "compact"), (answers[2].Id, answers[2].Text));
            Assert.Empty(interactions.Pending);
        }
        finally
        {
            await boot.DisposeAsync();
        }
    }

    /// <summary>An ask carries its asking session and any attached document all the way to the
    /// parked card: session scoping keeps one chat's question out of every other open chat, and
    /// the document is what makes an approve/decline card decidable at all.</summary>
    [Fact]
    public async Task Ask_CarriesSessionAndDocument_ToTheParkedCard()
    {
        var boot = new HarnessBootstrapper();
        await boot.StartAsync(CancellationToken.None);
        try
        {
            var interactions = new UiInteractions(new UiEventBroker());
            interactions.Mount(boot);
            using var cts = new CancellationTokenSource();
            var ask = boot.UserQuestions.AskAsync(
                new Core.AskRequest([new Core.AskQuestion("q1", "Scope?")],
                    new Core.AskOrigin("session-A"),
                    new Core.AskDocument("Plan", "# The plan\n\n## Step one\n")),
                cts.Token);

            var pending = Assert.Single(interactions.Pending, p => p.Kind == "question");
            Assert.Equal("session-A", pending.SessionId);
            Assert.NotNull(pending.Document);
            Assert.Equal("Plan", pending.Document!.Title);
            Assert.Equal("# The plan\n\n## Step one\n", pending.Document.Markdown);

            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
        }
        finally
        {
            await boot.DisposeAsync();
        }
    }

    /// <summary>A wait that ends with no answer (tool timeout, stop) must drop the parked card:
    /// leaving it up keeps a dead question on screen whose click is silently discarded, which is
    /// how "I answered but it used the defaults anyway" happens.</summary>
    [Fact]
    public async Task ExpiredAsk_DropsTheCard_AndRefusesTheLateAnswer()
    {
        var boot = new HarnessBootstrapper();
        await boot.StartAsync(CancellationToken.None);
        try
        {
            var interactions = new UiInteractions(new UiEventBroker());
            interactions.Mount(boot);
            using var cts = new CancellationTokenSource();
            var ask = boot.UserQuestions.AskAsync([new Core.AskQuestion("q1", "Scope?")], cts.Token);
            var pending = Assert.Single(interactions.Pending, p => p.Kind == "question");

            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ask);
            Assert.Empty(interactions.Pending);
            Assert.False(interactions.TryAnswer(pending.Id, "q1=all three surfaces"));
        }
        finally
        {
            await boot.DisposeAsync();
        }
    }
}

[Collection("BlazorlyHome")]
public class ReviewSlashCommandTests : BootstrapperTestBase
{
    [Fact]
    public async Task ReviewAndSecurityAuditCommands_QueueReadOnlyPromptsAndHideInstructions()
    {
        using var llm = new FakeOpenAiServer();
        ScriptedSettings.WriteFakeRoute(Home, llm.BaseUrl);
        var bootstrapper = new HarnessBootstrapper();
        await bootstrapper.StartAsync(CancellationToken.None);
        try
        {
            bootstrapper.Workspaces.Ensure(Home);
            var facade = new SessionFacade(bootstrapper, new UiEventBroker());
            var session = facade.CreateSession();

            var review = facade.TryCommand(session.Id, "/review timing");
            Assert.NotNull(review);
            Assert.True(review!.Ok, review.Text);
            Assert.Contains("review started", review.Text);
            Assert.Contains("timing", review.Text);
            for (var i = 0; i < 150 && session.Events.Count(e => e.Type == SessionEventTypes.TurnEnd) < 1; i++)
                await Task.Delay(100);
            Assert.Single(session.Events, e => e.Type == SessionEventTypes.TurnEnd);

            var reviewPrompt = session.Events
                .Where(e => e.Type == SessionEventTypes.UserMessage)
                .Select(SessionEventRead.MessageOf)
                .Single(m => m.Source.Plugin == "review");
            var reviewText = reviewPrompt.FlattenText();
            Assert.Contains("Review the work done so far in this session", reviewText);
            Assert.Contains("read-only review", reviewText);
            Assert.Contains("do not modify files", reviewText);
            Assert.Contains("Focus especially on: timing", reviewText);

            // The command card is visible, but the long instruction is a hidden plugin prompt.
            var snapshot = new ConversationAssembler(bootstrapper.Tools, bootstrapper.Meter)
                .Fold(session, bootstrapper.Agents.Get(session.Id));
            Assert.Contains(snapshot.Nodes, n => n.Kind == "command" && n.CommandName == "/review");
            Assert.DoesNotContain(snapshot.Nodes,
                n => n.Kind == "user" && n.Message is not null && n.Message.FlattenText().Contains("Review the work done so far"));

            var audit = facade.TryCommand(session.Id, "/security-audit storage and auth");
            Assert.NotNull(audit);
            Assert.True(audit!.Ok, audit.Text);
            Assert.Contains("security audit started", audit.Text);
            Assert.Contains("storage and auth", audit.Text);
            for (var i = 0; i < 150 && session.Events.Count(e => e.Type == SessionEventTypes.TurnEnd) < 2; i++)
                await Task.Delay(100);
            Assert.Equal(2, session.Events.Count(e => e.Type == SessionEventTypes.TurnEnd));

            var auditPrompt = session.Events
                .Where(e => e.Type == SessionEventTypes.UserMessage)
                .Select(SessionEventRead.MessageOf)
                .Single(m => m.Source.Plugin == "security-audit");
            var auditText = auditPrompt.FlattenText();
            Assert.Contains("full security audit", auditText);
            Assert.Contains("read-only audit", auditText);
            Assert.Contains("Authentication", auditText);
            Assert.Contains("Focus this audit on: storage and auth", auditText);
        }
        finally
        {
            await bootstrapper.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReviewCommand_RejectsWhenNoModelRouteIsConfigured()
    {
        var bootstrapper = new HarnessBootstrapper();
        await bootstrapper.StartAsync(CancellationToken.None);
        try
        {
            bootstrapper.Workspaces.Ensure(Home);
            var facade = new SessionFacade(bootstrapper, new UiEventBroker());
            var session = facade.CreateSession();

            var outcome = facade.TryCommand(session.Id, "/review");
            Assert.NotNull(outcome);
            Assert.False(outcome!.Ok);
            Assert.Contains("no model route configured", outcome.Text);
            Assert.DoesNotContain(session.Events, e => e.Type == SessionEventTypes.TurnStart);
        }
        finally
        {
            await bootstrapper.DisposeAsync();
        }
    }
}
