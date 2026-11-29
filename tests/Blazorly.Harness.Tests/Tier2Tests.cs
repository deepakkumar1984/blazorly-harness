using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Guards;
using Blazorly.Harness.Core.Mcp;
using Blazorly.Harness.Core.Schedule;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Spill;
using Blazorly.Harness.Core.TokenMeter;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Llm.Adapters;
using Xunit;

namespace Blazorly.Harness.Tests;

public class SpillTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blazorly-spill-" + Guid.NewGuid().ToString("N")[..8]);

    public SpillTests() => Directory.CreateDirectory(_root);

    private sealed class BigTool : ToolDefinition<BigTool.Args, string>
    {
        public sealed record Args(string Label);

        public override string Name => "big_out";
        public override string Description => "renders a large result";
        public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
            properties: new Dictionary<string, JsonSchema.Schema> { ["label"] = JsonSchema.String() },
            required: ["label"]);
        public override JsonSchema.Schema Output { get; } = JsonSchema.String();
        protected override Task<string> ExecuteTyped(Args args, ToolRunContext exec)
            => Task.FromResult($"HEAD-{args.Label}-" + new string('x', 50_000) + $"-TAIL-{args.Label}");
        protected override IReadOnlyList<ContentBlock> RenderTyped(Args args, string value) => [new TextBlock(value)];
    }

    private static ToolExecutionInput Input(Agent agent, object args) => new()
    {
        Name = "big_out",
        Arguments = JsonSerializer.SerializeToElement(args),
        CallId = "call_" + Guid.NewGuid().ToString("N")[..6],
        Signal = CancellationToken.None,
        Agent = agent,
    };

    [Fact]
    public async Task OversizeOutput_IsSpilledWithPreviewAndRetrievable()
    {
        await using var harness = TestHarness.Create();
        var spills = SpillService.Mount(harness.Ctx, _root, new SpillOptions { ThresholdChars = 20_000, HeadChars = 200, TailChars = 50 });
        _ = harness.Tools.Register(new BigTool());
        var agent = harness.CreateAgent();

        var result = await harness.Tools.Execute(Input(agent, new { label = "A" }));
        Assert.False(result.IsError);
        var content = Assert.IsType<TextBlock>(result.Content.Single()).Text;
        var spill = spills.Describe("spill_1")!;
        Assert.Contains("spilled as 'spill_1' to", content);                 // locator note with disk path
        Assert.Contains(spill.Path, content);                                // readable via standard read/grep
        Assert.Contains("HEAD-A-", content);                                 // head preview
        Assert.EndsWith("TAIL-A", content);                                  // tail preview
        Assert.True(content.Length < 2_000);                                 // bounded preview
        Assert.Equal(50_014, spill.Chars);                                   // full text stored
        Assert.Null(harness.Tools.Get("spill_read"));                        // retired in favor of read/grep

        // Standard read retrieves the spilled file directly by path.
        var window = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "read",
            Arguments = JsonSerializer.SerializeToElement(new { file_path = spill.Path, offset = 1, limit = 20 }),
            CallId = "call_read_1",
            Signal = CancellationToken.None,
            Agent = agent,
        });
        Assert.False(window.IsError, window.Error?.Message ?? "no error");
        var text = Assert.IsType<TextBlock>(window.Content.Single()).Text;
        Assert.Contains("HEAD-A-", text);
        Assert.Contains("TAIL-A", text);
    }

    [Fact]
    public async Task UnderThresholdOutput_IsNotSpilled()
    {
        await using var harness = TestHarness.Create();
        // Threshold above the tool's 50k render: nothing spills, content stays inline.
        SpillService.Mount(harness.Ctx, _root, new SpillOptions { ThresholdChars = 100_000 });
        _ = harness.Tools.Register(new BigTool());
        var agent = harness.CreateAgent();

        var result = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "big_out",
            Arguments = JsonSerializer.SerializeToElement(new { label = "tiny" }),
            CallId = "call_small_1",
            Signal = CancellationToken.None,
            Agent = agent,
        });
        Assert.False(result.IsError);
        var text = Assert.IsType<TextBlock>(result.Content.Single()).Text;
        Assert.True(text.Length > 1_000); // untouched, still inline
        Assert.DoesNotContain("spilled as", text);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}

public class RepeatGuardTests
{
    private static ToolExecutionInput Input(Agent agent, string label) => new()
    {
        Name = "probe",
        Arguments = JsonSerializer.SerializeToElement(new { label }),
        CallId = "call_" + Guid.NewGuid().ToString("N")[..6],
        Signal = CancellationToken.None,
        Agent = agent,
    };

    [Fact]
    public async Task IdenticalCalls_BeyondThreshold_InjectReminderOncePerExtension()
    {
        await using var harness = TestHarness.Create();
        var guard = RepeatCallGuard.Mount(harness.Ctx, new RepeatGuardOptions { Threshold = 3 });
        var agent = harness.CreateAgent();

        guard.Observe(Input(agent, "same"));
        guard.Observe(Input(agent, "same"));
        Assert.Empty(agent.Inbox.NextStep);

        guard.Observe(Input(agent, "same")); // streak 3 → remind
        Assert.Single(agent.Inbox.NextStep);
        guard.Observe(Input(agent, "same")); // streak 4 → remind again
        Assert.Equal(2, agent.Inbox.NextStep.Count);

        guard.Observe(Input(agent, "different")); // streak reset, no reminder
        Assert.Equal(2, agent.Inbox.NextStep.Count);
        guard.Observe(Input(agent, "different"));
        guard.Observe(Input(agent, "different"));
        Assert.Equal(3, agent.Inbox.NextStep.Count);
        Assert.Contains("[reminder]", agent.Inbox.NextStep[^1].FlattenText());
    }
}

public class RepeatGuardStopTests
{
    private static ToolExecutionInput Call(Agent agent, string argsJson) => new()
    {
        Name = "strict",
        Arguments = JsonSerializer.Deserialize<JsonElement>(argsJson),
        CallId = "call_" + Guid.NewGuid().ToString("N")[..6],
        Signal = CancellationToken.None,
        Agent = agent,
    };

    private static ToolExecutionResult InvalidArgs() => new()
    {
        IsError = true,
        Content = [],
        Error = new ToolFailure("bad", new ToolErrorInfo("strict", ToolErrorCodes.InvalidArgs)),
    };

    private static ToolExecutionResult Ok() => new() { IsError = false, Content = [] };

    private static ToolExecutionResult TimedOut() => new()
    {
        IsError = true,
        Content = [],
        Error = new ToolFailure("slow", new ToolErrorInfo("strict", ToolErrorCodes.ToolTimeout)),
    };

    [Fact]
    public async Task ValidationFailures_ReachingThreshold_StopsTurn()
    {
        await using var harness = TestHarness.Create();
        var guard = RepeatCallGuard.Mount(harness.Ctx, new RepeatGuardOptions { Threshold = 3, StopAfterValidationFailures = 4 });
        var agent = harness.CreateAgent();

        for (var i = 0; i < 3; i++) guard.Observe(Call(agent, "{}"), InvalidArgs());
        Assert.False(guard.ShouldStop(agent, turn: 1));
        guard.Observe(Call(agent, "{}"), InvalidArgs());
        Assert.True(guard.ShouldStop(agent, turn: 1)); // 4th consecutive → stop
    }

    [Fact]
    public async Task ValidationStreak_ResetsOnNonValidationOutcome()
    {
        await using var harness = TestHarness.Create();
        var guard = RepeatCallGuard.Mount(harness.Ctx, new RepeatGuardOptions { Threshold = 3, StopAfterValidationFailures = 4 });
        var agent = harness.CreateAgent();

        for (var i = 0; i < 3; i++) guard.Observe(Call(agent, "{}"), InvalidArgs());
        guard.Observe(Call(agent, "{}"), Ok()); // a success breaks the chain
        for (var i = 0; i < 3; i++) guard.Observe(Call(agent, "{}"), InvalidArgs());
        Assert.False(guard.ShouldStop(agent, turn: 1));
        guard.Observe(Call(agent, "{\"command\":\"ls\"}"), TimedOut()); // runtime errors don't count either
        Assert.False(guard.ShouldStop(agent, turn: 1));
    }

    [Fact]
    public async Task ValidationStreak_ResetsAcrossTurns()
    {
        await using var harness = TestHarness.Create();
        var guard = RepeatCallGuard.Mount(harness.Ctx, new RepeatGuardOptions { Threshold = 3, StopAfterValidationFailures = 4 });
        var agent = harness.CreateAgent();

        for (var i = 0; i < 3; i++) guard.Observe(Call(agent, "{}"), InvalidArgs());
        Assert.False(guard.ShouldStop(agent, turn: 1));
        Assert.False(guard.ShouldStop(agent, turn: 2)); // fresh turn, fresh budget
        for (var i = 0; i < 3; i++) guard.Observe(Call(agent, "{}"), InvalidArgs());
        Assert.False(guard.ShouldStop(agent, turn: 2));
        guard.Observe(Call(agent, "{}"), InvalidArgs());
        Assert.True(guard.ShouldStop(agent, turn: 2));
    }

    private sealed class StrictTool : ToolDefinition<StrictTool.Args, string>
    {
        public sealed record Args(string Command);
        public override string Name => "strict";
        public override string Description => "needs a command";
        public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
            properties: new Dictionary<string, JsonSchema.Schema> { ["command"] = JsonSchema.String() },
            required: ["command"]);
        public override JsonSchema.Schema Output { get; } = JsonSchema.String();
        protected override Task<string> ExecuteTyped(Args args, ToolRunContext exec) => Task.FromResult($"ran:{args.Command}");
        protected override IReadOnlyList<ContentBlock> RenderTyped(Args args, string value) => [new TextBlock(value)];
    }

    [Fact]
    public async Task IdenticalValidationFailures_EndsTurnInsteadOfLooping()
    {
        // The reported wedge: every step emits the same schema-invalid call, each step costs
        // a full model request, and the advisory alone never ends it.
        await using var harness = TestHarness.Create(_ => Scripted.ToolCall("strict", new { }));
        _ = harness.Tools.Register(new StrictTool());
        RepeatCallGuard.Mount(harness.Ctx, new RepeatGuardOptions { Threshold = 3, StopAfterValidationFailures = 4 });
        var agent = harness.CreateAgent();

        agent.Followup(Message.CreateUserText("go"));
        await agent.WhenIdleAsync();

        Assert.Equal(4, agent.Session.Events.Count(e => e.Type == SessionEventTypes.StepStart));
        Assert.Equal(4, agent.Session.Events.Count(e => e.Type == SessionEventTypes.ToolCall));
        var turnEnd = agent.Session.Events.Last(e => e.Type == SessionEventTypes.TurnEnd);
        Assert.Contains("blocked", turnEnd.Data.GetRawText());
    }
}

public class ToolTimeoutPolicyTests
{
    [Fact]
    public async Task DefaultTimeout_AppliesWhenDefinitionHasNone()
    {
        await using var harness = TestHarness.Create();
        harness.Tools.DefaultToolTimeoutMs = 200;
        _ = harness.Tools.Register(new ProbeTool());
        var agent = harness.CreateAgent();

        var result = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "probe",
            Arguments = JsonSerializer.SerializeToElement(new { value = "slow", delayMs = 5_000 }),
            CallId = "call_to_1",
            Signal = CancellationToken.None,
            Agent = agent,
        });
        Assert.True(result.IsError);
        Assert.Equal(ToolErrorCodes.ToolTimeout, result.Error!.Info!.Code);
    }

    private sealed class PatientTool : ToolDefinition<PatientTool.Args, string>
    {
        public sealed record Args(string Label);
        public override string Name => "patient";
        public override string Description => "waits a bit";
        public override int? TimeoutMs => 10_000; // definition wins over the default
        public override JsonSchema.Schema Parameters { get; } = JsonSchema.Object(
            properties: new Dictionary<string, JsonSchema.Schema> { ["label"] = JsonSchema.String() },
            required: ["label"]);
        public override JsonSchema.Schema Output { get; } = JsonSchema.String();
        protected override async Task<string> ExecuteTyped(Args args, ToolRunContext exec)
        {
            await Task.Delay(300, exec.Signal);
            return $"done:{args.Label}";
        }
        protected override IReadOnlyList<ContentBlock> RenderTyped(Args args, string value) => [new TextBlock(value)];
    }

    [Fact]
    public async Task DefinitionTimeout_WinsOverDefault()
    {
        await using var harness = TestHarness.Create();
        harness.Tools.DefaultToolTimeoutMs = 100;
        _ = harness.Tools.Register(new PatientTool());
        var agent = harness.CreateAgent();

        var result = await harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "patient",
            Arguments = JsonSerializer.SerializeToElement(new { label = "ok" }),
            CallId = "call_to_2",
            Signal = CancellationToken.None,
            Agent = agent,
        });
        Assert.False(result.IsError);
        Assert.Contains("done:ok", Assert.IsType<TextBlock>(result.Content.Single()).Text);
    }
}

public class TokenMeterTests
{
    [Fact]
    public async Task Measure_ReportsPressureProviderAnchorTotalsAndBreakdown()
    {
        await using var harness = TestHarness.Create(_ => Scripted.Text("ok"));
        var meter = TokenMeterService.Mount(harness.Ctx);
        meter.ContextWindowTokens = 10_000;
        var agent = harness.CreateAgent();

        agent.Session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
        agent.Session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
        var message = Llm.Message.CreateAssistant("scripted", "demo", [new TextBlock("working…")]);
        agent.Session.Append(SessionEventTypes.AssistantMessage,
            new SessionPayloads.AssistantMessage(1, 1, message, new TokenUsage(InputTokens: 120, OutputTokens: 40, CacheReadTokens: 30, CacheWriteTokens: 10)),
            new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append()));
        agent.Session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
        agent.Session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));

        var reading = meter.Measure(agent);

        Assert.Equal(reading.SystemTokens + reading.ToolsTokens + reading.MessageTokens, reading.PressureTokens);
        Assert.Equal(160, reading.ProviderPressureTokens); // 120 + 30 + 10
        Assert.Equal(120, reading.TotalInputTokens);
        Assert.Equal(40, reading.TotalOutputTokens);
        Assert.Equal(30, reading.TotalCacheReadTokens);
        Assert.Equal(10_000, reading.ContextWindowTokens);
        Assert.Equal((int)Math.Min(100, reading.PressureTokens * 100 / 10_000), reading.OccupancyPercent);
        Assert.True(reading.OccupancyPercent is > 0 and < 100);
    }
}

public class ScheduleTests : IAsyncDisposable, IDisposable
{
    private readonly TestHarness _harness = TestHarness.Create(_ => Scripted.Text("done"));
    private readonly ScheduleService _schedules;
    private readonly Agent _agent;

    public ScheduleTests()
    {
        _schedules = ScheduleService.Mount(_harness.Ctx, new ScheduleOptions { MinEverySeconds = 1, TickMs = 50 });
        _agent = _harness.CreateAgent();
    }

    [Fact]
    public async Task AfterSeconds_DeliversAsFollowupTurnWhenIdle()
    {
        _schedules.Create(_agent.Session.Id, "check the deploy", afterSeconds: 1, at: null, everySeconds: null);
        Assert.Single(_schedules.List(_agent.Session.Id));

        // The delivery loop claims the idle agent and runs the reminder as a real turn.
        for (var i = 0; i < 100 && _agent.Session.Events.All(e => e.Type != SessionEventTypes.TurnEnd); i++)
        {
            await Task.Delay(100);
        }
        Assert.Contains(_agent.Session.Events, e => e.Type == SessionEventTypes.UserMessage
            && SessionEventRead.MessageOf(e).FlattenText().Contains("Scheduled reminder: check the deploy"));
        Assert.Contains(_agent.Session.Events, e => e.Type == SessionEventTypes.ScheduleChange
            && e.Data.GetProperty("action").GetString() == "deliver");
        Assert.True(_schedules.List(_agent.Session.Id).Single(r => r.Text == "check the deploy").Done);
    }

    [Fact]
    public async Task DeletedSchedules_AreNotDelivered()
    {
        var record = _schedules.Create(_agent.Session.Id, "never fires", afterSeconds: 1, at: null, everySeconds: null);
        _schedules.Delete(_agent.Session.Id, record.Id);
        Assert.DoesNotContain(_schedules.List(_agent.Session.Id), r => r.Id == record.Id);

        await Task.Delay(1_500);
        Assert.DoesNotContain(_agent.Session.Events, e => e.Type == SessionEventTypes.UserMessage
            && SessionEventRead.MessageOf(e).FlattenText().Contains("never fires"));
    }

    [Fact]
    public void ForkedSessions_DoNotInheritParentSchedules()
    {
        _schedules.Create(_agent.Session.Id, "parent reminder", afterSeconds: 3_600, at: null, everySeconds: null);
        var child = _harness.Sessions.Fork(_agent.Session.Id);
        Assert.Empty(_schedules.Fold(child).Records);
    }

    [Fact]
    public void EverySeconds_BelowFloor_IsRejected()
    {
        Assert.Throws<ToolException>(() =>
            _schedules.Create(_agent.Session.Id, "too fast", afterSeconds: null, at: null, everySeconds: 0));
    }

    [Fact]
    public async Task ScheduleTool_BindsSnakeCaseAfterAndEverySeconds()
    {
        var created = await _harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "schedule",
            Arguments = JsonSerializer.SerializeToElement(new { action = "create", text = "check build", after_seconds = 3600 }),
            CallId = "call_sched_1",
            Signal = CancellationToken.None,
            Agent = _agent,
        });
        Assert.False(created.IsError, created.Error?.Message ?? "no error");
        var id = created.Value!.Value.GetProperty("record").GetProperty("id").GetString()!;

        var repeated = await _harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "schedule",
            Arguments = JsonSerializer.SerializeToElement(new { action = "create", text = "poll status", every_seconds = 120 }),
            CallId = "call_sched_2",
            Signal = CancellationToken.None,
            Agent = _agent,
        });
        Assert.False(repeated.IsError, repeated.Error?.Message ?? "no error");
        Assert.Equal(120, repeated.Value!.Value.GetProperty("record").GetProperty("everySeconds").GetInt32());

        var listed = await _harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "schedule",
            Arguments = JsonSerializer.SerializeToElement(new { action = "list" }),
            CallId = "call_sched_3",
            Signal = CancellationToken.None,
            Agent = _agent,
        });
        Assert.False(listed.IsError);
        Assert.Equal(2, listed.Value!.Value.GetProperty("records").GetArrayLength());

        var deleted = await _harness.Tools.Execute(new ToolExecutionInput
        {
            Name = "schedule",
            Arguments = JsonSerializer.SerializeToElement(new { action = "delete", id }),
            CallId = "call_sched_4",
            Signal = CancellationToken.None,
            Agent = _agent,
        });
        Assert.False(deleted.IsError);
        Assert.Single(_schedules.List(_agent.Session.Id));
    }

    public async ValueTask DisposeAsync() => await _schedules.DisposeAsync();
    public void Dispose() => _harness.Ctx.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

public class McpClientTests : IAsyncDisposable
{
    private const string FakeServer = """
        import sys, json

        def send(obj):
            sys.stdout.write(json.dumps(obj) + "\n")
            sys.stdout.flush()

        for line in sys.stdin:
            line = line.strip()
            if not line:
                continue
            msg = json.loads(line)
            method = msg.get("method", "")
            if method == "initialize":
                send({"jsonrpc": "2.0", "id": msg["id"], "result": {
                    "protocolVersion": "2024-11-05", "capabilities": {"tools": {}},
                    "serverInfo": {"name": "fake", "version": "0.0.1"}}})
            elif method == "notifications/initialized":
                pass
            elif method == "tools/list":
                send({"jsonrpc": "2.0", "id": msg["id"], "result": {"tools": [{
                    "name": "echo",
                    "description": "Echo the given text.",
                    "annotations": {"readOnlyHint": True},
                    "inputSchema": {"type": "object",
                                    "properties": {"text": {"type": "string", "description": "text to echo"}},
                                    "required": ["text"]}}]}})
            elif method == "tools/call":
                args = msg["params"]["arguments"]
                send({"jsonrpc": "2.0", "id": msg["id"], "result": {
                    "content": [{"type": "text", "text": "echo: " + args.get("text", "")}],
                    "isError": False}})
        """;

    private static async Task<(string Config, string Dir)> WriteServerConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-mcp-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "fake_server.py");
        await File.WriteAllTextAsync(script, FakeServer);
        var config = Path.Combine(dir, "mcp.json");
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
        {
            servers = new[] { new { name = "testsrv", command = "python3", args = new[] { script } } },
        }));
        return (config, dir);
    }

    [Fact]
    public async Task StdioServer_RegistersToolsAndAnswersCalls()
    {
        var (config, dir) = await WriteServerConfig();

        await using var harness = TestHarness.Create();
        var mcp = McpClientService.Mount(harness.Ctx, new McpOptions { ConfigPath = config, ControlTimeoutMs = 5_000 });
        try
        {
            for (var i = 0; i < 50 && harness.Tools.Get("mcp__testsrv__echo") is null; i++)
            {
                await Task.Delay(100);
            }
            var tool = harness.Tools.Get("mcp__testsrv__echo");
            Assert.NotNull(tool);
            Assert.Contains("Echo the given text.", tool!.Description);
            Assert.True(tool.DeferLoading);
            // readOnlyHint annotation maps directly to parallel execution safety.
            Assert.Equal(ToolRuntime.Mode.Parallel, harness.Tools.ExecutionMode("mcp__testsrv__echo", JsonSerializer.SerializeToElement(new { text = "hi" }), null));

            // Deferred MCP tools stay out of the wire schema array; tool_search + tool_invoke stand in.
            var wireNames = harness.Tools.Schemas().Select(s => s.Name).ToHashSet();
            Assert.DoesNotContain("mcp__testsrv__echo", wireNames);
            Assert.Contains("tool_search", wireNames);
            Assert.Contains("tool_invoke", wireNames);

            // UI pickers and AllSchemas still expose the full schema.
            var schema = harness.Tools.AllSchemas().Single(s => s.Name == "mcp__testsrv__echo");
            Assert.Contains("\"text\"", schema.Parameters.GetRawText());

            var agent = harness.CreateAgent();
            // Cache-safe progressive discovery: tool_search finds the schema, tool_invoke runs it.
            var searched = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "tool_search",
                Arguments = JsonSerializer.SerializeToElement(new { query = "echo" }),
                CallId = "call_mcp_search",
                Signal = CancellationToken.None,
                Agent = agent,
            });
            Assert.False(searched.IsError, searched.Error?.Message ?? "no error");
            var searchText = Assert.IsType<TextBlock>(searched.Content.Single()).Text;
            Assert.Contains("mcp__testsrv__echo", searchText);
            Assert.Contains("\"text\"", searchText);

            var invoked = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "tool_invoke",
                Arguments = JsonSerializer.SerializeToElement(new { name = "mcp__testsrv__echo", arguments = new { text = "hello mcp" } }),
                CallId = "call_mcp_invoke",
                Signal = CancellationToken.None,
                Agent = agent,
            });
            Assert.False(invoked.IsError, invoked.Error?.Message ?? "no error");
            Assert.Contains("echo: hello mcp", Assert.IsType<TextBlock>(invoked.Content.Single()).Text);

            // Direct execution still works too (e.g. if deferred loading is toggled off).
            var direct = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__testsrv__echo",
                Arguments = JsonSerializer.SerializeToElement(new { text = "direct mcp" }),
                CallId = "call_mcp_1",
                Signal = CancellationToken.None,
                Agent = agent,
            });
            Assert.False(direct.IsError);
            Assert.Contains("echo: direct mcp", Assert.IsType<TextBlock>(direct.Content.Single()).Text);
        }
        finally
        {
            await mcp.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    public async ValueTask DisposeAsync() => await Task.CompletedTask;
}
