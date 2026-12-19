using System.Runtime.CompilerServices;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Compaction;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>
/// Compaction is a context mutation: no model request may start on the pre-summary surface.
/// These tests hold the compaction model call open and prove the driver waits instead of racing.
/// </summary>
public class CompactionSynchronizationTests
{
    [Fact]
    public async Task ManualCompaction_BlocksNewActionsUntilSummaryIsDurable()
    {
        await using var harness = TestHarness.Create();
        var adapter = new GatedCompactionAdapter();
        using var registration = harness.Llm.RegisterAdapter(adapter);
        harness.Loop.DefaultSelection = new LlmCallConfig { Provider = adapter.Provider, Model = adapter.Model };
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions { ContextWindowTokens = 1_000_000 });
        var agent = harness.CreateAgent();

        for (var i = 0; i < 5; i++)
        {
            agent.Session.Append(SessionEventTypes.UserMessage, Message.CreateUserText($"seed {i}"),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        }

        var manual = compaction.CompactKeepingRecentAsync(agent);
        await adapter.CompactionStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(compaction.IsCompacting(agent));
        Assert.Null(await compaction.TryCompactKeepingRecentAsync(agent)); // a second compaction does not enter

        agent.Followup(Message.CreateUserText("queued while compaction is running"));
        var early = await Task.WhenAny(adapter.MainStarted.Task, Task.Delay(250));
        Assert.NotSame(adapter.MainStarted.Task, early);
        Assert.Equal(0, adapter.MainCalls);
        Assert.Single(agent.Inbox.NextTurn); // still visible in the queue, not claimed for a turn
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.TurnStart);
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.StepStart);
        Assert.False(manual.IsCompleted);

        adapter.Release.TrySetResult();
        var shadowed = await manual.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(shadowed > 0);
        await agent.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(adapter.MainCalls >= 1);
        Assert.Empty(agent.Inbox.NextTurn);
        var events = agent.Session.Events.ToList();
        var endIndex = events.FindIndex(e => e.Type == SessionEventTypes.CompactionEnd);
        var firstStepIndex = events.FindIndex(e => e.Type == SessionEventTypes.StepStart);
        Assert.True(endIndex >= 0, "the compaction end event was not written");
        Assert.True(firstStepIndex > endIndex, "the next step began before the compaction ended");
        var derived = string.Join("\n", agent.Session.DeriveMessages().Select(m => m.FlattenText()));
        Assert.Contains("SUMMARY: synchronized compaction.", derived);
        Assert.Contains("queued while compaction is running", derived);
    }

    [Fact]
    public async Task AutoCompaction_BlocksNextStepAndLeavesNewPromptQueuedUntilSummaryIsDurable()
    {
        await using var harness = TestHarness.Create();
        var adapter = new GatedCompactionAdapter();
        using var registration = harness.Llm.RegisterAdapter(adapter);
        harness.Loop.DefaultSelection = new LlmCallConfig { Provider = adapter.Provider, Model = adapter.Model };
        harness.UseMinimalIdentity();
        var compaction = CompactionService.Mount(harness.Ctx, new CompactionOptions
        {
            ContextWindowTokens = 8_192,
            Threshold = 0.27,
            KeepRatio = 0.05,
        });
        var agent = harness.CreateAgent();

        for (var i = 0; i < 6; i++)
        {
            agent.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(i + 1));
            agent.Session.Append(SessionEventTypes.UserMessage,
                Message.CreateUserText(new string('x', 800) + $" message {i}"),
                new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
            agent.Session.Append(SessionEventTypes.TurnEnd,
                new SessionPayloads.TurnEnd(i + 1, new TurnEndReason.Completed()));
        }
        Assert.True(compaction.ShouldCompact(agent));

        agent.Followup(Message.CreateUserText("go"));
        await adapter.CompactionStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(compaction.IsCompacting(agent));
        Assert.Equal(0, adapter.MainCalls);

        agent.Followup(Message.CreateUserText("queued while auto compaction is running"));
        await Task.Delay(100);
        Assert.Single(agent.Inbox.NextTurn);
        Assert.Equal(0, adapter.MainCalls);

        adapter.Release.TrySetResult();
        await agent.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(adapter.MainCalls >= 2);
        Assert.Empty(agent.Inbox.NextTurn);
        var events = agent.Session.Events.ToList();
        var endIndex = events.FindIndex(e => e.Type == SessionEventTypes.CompactionEnd);
        var firstStepIndex = events.FindIndex(e => e.Type == SessionEventTypes.StepStart);
        Assert.True(endIndex >= 0, "the automatic compaction did not finish");
        Assert.True(firstStepIndex > endIndex, "the model step began before the automatic summary was durable");
        var derived = string.Join("\n", agent.Session.DeriveMessages().Select(m => m.FlattenText()));
        Assert.Contains("SUMMARY: synchronized compaction.", derived);
        Assert.Contains("queued while auto compaction is running", derived);
    }

    private sealed class GatedCompactionAdapter : LlmAdapter
    {
        private int _mainCalls;

        public string Model => "gated-model";
        public TaskCompletionSource CompactionStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource MainStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int MainCalls => Volatile.Read(ref _mainCalls);

        public override string Provider => "gated-compaction";

        public override IReadOnlyList<LlmModelInfo> ListModels()
            => [new LlmModelInfo(Provider, Model, "Gated compaction test model", ContextWindowTokens: 1_000_000)];

        public override async IAsyncEnumerable<StreamChunk> Stream(
            GenerateOptions options,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            if (options.Purpose == "compaction")
            {
                CompactionStarted.TrySetResult();
                await Release.Task.WaitAsync(ct).ConfigureAwait(false);
                foreach (var chunk in Scripted.Text("SUMMARY: synchronized compaction."))
                    yield return chunk;
                yield break;
            }

            Interlocked.Increment(ref _mainCalls);
            MainStarted.TrySetResult();
            await Task.Yield();
            foreach (var chunk in Scripted.Text("done after compaction"))
                yield return chunk;
        }
    }
}
