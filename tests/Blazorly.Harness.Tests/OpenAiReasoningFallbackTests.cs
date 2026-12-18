using System.Net;
using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Retry;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Llm.Adapters;

namespace Blazorly.Harness.Tests;

public class OpenAiReasoningFallbackTests
{
    // Helpers below build minimal wire responses for both protocols.
    private const string UnsupportedEffort = "Unsupported parameter: 'reasoning_effort'. In the Responses API, this parameter has moved to 'reasoning.effort'.";

    private static GenerateOptions Options(string model) => new()
    {
        Provider = "custom",
        Model = model,
        Messages = [Message.CreateUserText("hello")],
        MaxTokens = 2048,
        ReasoningEffort = "max",
    };

    [Theory]
    [InlineData("Unsupported parameter: 'reasoning_effort'. In the Responses API, this parameter has moved to 'reasoning.effort'.", true)]
    [InlineData("reasoning effort 'max' is not supported by this model", true)]
    [InlineData("Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.", false)]
    [InlineData("max_tokens 128000 exceeds the per-request limit for reasoning models", false)]
    public void TryDropReasoningEffort_OnlyBlamesEffort(string message, bool expected)
    {
        var failure = new LlmFailure(message, LlmErrorCodes.InvalidRequest);
        Assert.Equal(expected, RetryService.TryDropReasoningEffort(failure, "max"));
    }

    [Theory]
    [InlineData("az/gpt-6.1-sol", false)]
    [InlineData("gpt-6.1-sol", true)]
    public async Task Agent_DropsRejectedEffortAndRetriesWithoutIt(string model, bool responses)
    {
        // A broken gateway that rejects effort on every endpoint/spelling still recovers once
        // via RetryService after protocol negotiation is exhausted.
        using var handler = new RecordingHandler((body, _) => HasEffort(body) ? Error() : Success(body));
        using var http = new HttpClient(handler);
        await using var harness = TestHarness.Create();
        harness.Llm.RegisterAdapter(new OpenAiCompatibleAdapter("custom", "https://gateway.test/v1", "key", [], http));
        harness.Loop.DefaultSelection = Options(model).ToCallConfig();
        RetryService.Mount(harness.Ctx);
        var agent = harness.CreateAgent(options: new AgentOptions("custom", model, 2048, "max"));

        agent.Followup(Message.CreateUserText("hello"));
        await agent.WhenIdleAsync();

        if (responses)
        {
            Assert.Equal(2, handler.Bodies.Count);
            Assert.All(handler.Urls, url => Assert.Equal("https://gateway.test/v1/responses", url));
        }
        else
        {
            // Tries /chat/completions (flat), /responses (nested), /chat/completions (nested),
            // then RetryService retries /chat/completions without effort.
            Assert.Equal(4, handler.Bodies.Count);
            Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[0]);
            Assert.Equal("https://gateway.test/v1/responses", handler.Urls[1]);
            Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[2]);
            Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[3]);
        }
        Assert.True(HasEffort(handler.Bodies[0]));
        Assert.False(HasEffort(handler.Bodies[^1]));
        Assert.Null(agent.Options.ReasoningEffort);
        var retry = Assert.Single(agent.Session.Events, e => e.Type == SessionEventTypes.LlmRetry);
        Assert.Equal("max", retry.Data.GetProperty("reasoningEffortFrom").GetString());
        var end = agent.Session.Events.Last(e => e.Type == SessionEventTypes.TurnEnd);
        Assert.Equal("completed", end.Data.GetProperty("reason").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Agent_UpgradesPrefixedAzureModelToResponses_AndKeepsEffort()
    {
        // Gateway routes az1/gpt-6.3 to Azure's Responses API: /chat/completions leaks flat
        // reasoning_effort and Azure rejects it, while /responses sends nested reasoning.effort
        // and succeeds. Effort stays "max" and subsequent turns go straight to /responses.
        using var handler = new RecordingHandler((body, call) =>
            body.TryGetProperty("reasoning_effort", out _) ? Error() : Success(body));
        using var http = new HttpClient(handler);
        await using var harness = TestHarness.Create();
        harness.Llm.RegisterAdapter(new OpenAiCompatibleAdapter("custom", "https://gateway.test/v1", "key", [], http));
        harness.Loop.DefaultSelection = Options("az1/gpt-6.3").ToCallConfig();
        RetryService.Mount(harness.Ctx);
        var agent = harness.CreateAgent(options: new AgentOptions("custom", "az1/gpt-6.3", 2048, "max"));

        agent.Followup(Message.CreateUserText("turn 1"));
        await agent.WhenIdleAsync();
        agent.Followup(Message.CreateUserText("turn 2"));
        await agent.WhenIdleAsync();

        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[0]);
        Assert.Equal("https://gateway.test/v1/responses", handler.Urls[1]);
        Assert.Equal("https://gateway.test/v1/responses", handler.Urls[2]);
        Assert.Equal("max", handler.Bodies[1].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("max", handler.Bodies[2].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("max", agent.Options.ReasoningEffort);
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.LlmRetry);
    }

    [Fact]
    public async Task Agent_UpgradesToResponsesAndStepsDown_WhenMaxRejectedOnResponses()
    {
        using var handler = new RecordingHandler((body, call) =>
        {
            if (body.TryGetProperty("reasoning_effort", out _)) return Error();
            if (body.TryGetProperty("reasoning", out var r)
                && r.TryGetProperty("effort", out var e)
                && e.GetString() == "max")
            {
                var json = JsonSerializer.Serialize(new
                {
                    error = new
                    {
                        message = "Invalid value: 'max'. Supported values are: 'low', 'medium', 'high', and 'xhigh'.",
                        type = "invalid_request_error",
                        param = "reasoning.effort",
                        code = "invalid_value",
                    },
                });
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(json) };
            }
            return Success(body);
        });
        using var http = new HttpClient(handler);
        await using var harness = TestHarness.Create();
        harness.Llm.RegisterAdapter(new OpenAiCompatibleAdapter("custom", "https://gateway.test/v1", "key", [], http));
        harness.Loop.DefaultSelection = Options("az1/gpt-6.3").ToCallConfig();
        RetryService.Mount(harness.Ctx);
        var agent = harness.CreateAgent(options: new AgentOptions("custom", "az1/gpt-6.3", 2048, "max"));

        agent.Followup(Message.CreateUserText("hello"));
        await agent.WhenIdleAsync();

        Assert.Equal(3, handler.Bodies.Count);
        Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[0]);
        Assert.Equal("https://gateway.test/v1/responses", handler.Urls[1]);
        Assert.Equal("https://gateway.test/v1/responses", handler.Urls[2]);
        Assert.Equal("xhigh", handler.Bodies[2].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("xhigh", agent.Options.ReasoningEffort);
    }

    [Fact]
    public async Task Agent_UsesNestedReasoningOnChatCompletions_WhenResponsesEndpointMissing()
    {
        using var handler = new RecordingHandler((body, call) =>
        {
            if (body.TryGetProperty("input", out _))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"message":"Not found"}}""") };
            if (body.TryGetProperty("reasoning_effort", out _)) return Error();
            return Success(body);
        });
        using var http = new HttpClient(handler);
        await using var harness = TestHarness.Create();
        harness.Llm.RegisterAdapter(new OpenAiCompatibleAdapter("custom", "https://gateway.test/v1", "key", [], http));
        harness.Loop.DefaultSelection = Options("az1/gpt-6.3").ToCallConfig();
        RetryService.Mount(harness.Ctx);
        var agent = harness.CreateAgent(options: new AgentOptions("custom", "az1/gpt-6.3", 2048, "high"));

        agent.Followup(Message.CreateUserText("turn 1"));
        await agent.WhenIdleAsync();
        agent.Followup(Message.CreateUserText("turn 2"));
        await agent.WhenIdleAsync();

        Assert.Equal(4, handler.Bodies.Count);
        Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[0]);
        Assert.Equal("https://gateway.test/v1/responses", handler.Urls[1]);
        Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[2]);
        Assert.Equal("https://gateway.test/v1/chat/completions", handler.Urls[3]);
        Assert.Equal("high", handler.Bodies[2].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("high", handler.Bodies[3].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("high", agent.Options.ReasoningEffort);
        Assert.DoesNotContain(agent.Session.Events, e => e.Type == SessionEventTypes.LlmRetry);
    }

    [Theory]
    [InlineData("provider rejected request (400: {\"error\":{\"code\":\"BadRequestForDependentService\",\"message\":\"reasoning_effort failed in dependent service\"}})", false)]
    [InlineData("provider rejected request (400): {\"model\":\"m\",\"reasoning_effort\":\"max\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}", false)]
    [InlineData("Invalid value: 'max'. Supported values are: 'minimal', 'low', 'medium', 'high', and 'xhigh'. (param: reasoning.effort)", true)]
    public void TryDropReasoningEffort_GuardsAgainstFalsePositives(string message, bool expected)
    {
        var failure = new LlmFailure(message, LlmErrorCodes.InvalidRequest);
        Assert.Equal(expected, RetryService.TryDropReasoningEffort(failure, "max"));
    }

    [Theory]
    [InlineData("Invalid value: 'max'. Supported values are: 'minimal', 'low', 'medium', 'high', and 'xhigh'. (param: reasoning.effort)", "max", "xhigh")]
    [InlineData("Invalid reasoning_effort 'max'. Supported values: low, medium, high", "max", "high")]
    [InlineData("reasoning.effort only supports 'low' and 'high'", "max", "high")]
    [InlineData("reasoning effort 'max' is not supported by this model", "max", null)]
    [InlineData("Unsupported parameter: 'reasoning_effort'. In the Responses API, this parameter has moved to 'reasoning.effort'.", "max", null)]
    public void TryAdaptReasoningEffort_StepsDownWhenSupportedValuesAreListed(string message, string current, string? expectedNext)
    {
        var failure = new LlmFailure(message, LlmErrorCodes.InvalidRequest);
        Assert.True(RetryService.TryAdaptReasoningEffort(failure, current, out var next));
        Assert.Equal(expectedNext, next);
    }

    [Fact]
    public async Task Agent_StepsDownMaxToXhigh_WhenProviderListsSupportedValues()
    {
        using var handler = new RecordingHandler((body, _) =>
        {
            var effort = body.TryGetProperty("reasoning", out var r) && r.TryGetProperty("effort", out var e)
                ? e.GetString()
                : null;
            if (effort == "max")
            {
                var json = JsonSerializer.Serialize(new
                {
                    error = new
                    {
                        message = "Invalid value: 'max'. Supported values are: 'minimal', 'low', 'medium', 'high', and 'xhigh'.",
                        type = "invalid_request_error",
                        param = "reasoning.effort",
                        code = "invalid_value",
                    },
                });
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(json) };
            }
            return Success(body);
        });
        using var http = new HttpClient(handler);
        await using var harness = TestHarness.Create();
        harness.Llm.RegisterAdapter(new OpenAiCompatibleAdapter("custom", "https://gateway.test/v1", "key", [], http));
        harness.Loop.DefaultSelection = Options("gpt-6.1-sol").ToCallConfig();
        RetryService.Mount(harness.Ctx);
        var agent = harness.CreateAgent(options: new AgentOptions("custom", "gpt-6.1-sol", 2048, "max"));

        agent.Followup(Message.CreateUserText("hello"));
        await agent.WhenIdleAsync();

        Assert.Equal(2, handler.Bodies.Count);
        Assert.Equal("max", handler.Bodies[0].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("xhigh", handler.Bodies[1].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("xhigh", agent.Options.ReasoningEffort);
        var retry = Assert.Single(agent.Session.Events, e => e.Type == SessionEventTypes.LlmRetry);
        Assert.Equal("max", retry.Data.GetProperty("reasoningEffortFrom").GetString());
        Assert.Equal("xhigh", retry.Data.GetProperty("reasoningEffortTo").GetString());
    }

    [Fact]
    public async Task Agent_ProvenEffort_UsesOneStepOverrideAndKeepsEffortForLaterTurns()
    {
        // Turn 1 succeeds at "max"; Turn 2 hits a transient gateway rejection mentioning
        // reasoning_effort on its first attempt; Turn 3 must still send "max" and the
        // session's durable LatestRoute must remain "max".
        using var handler = new RecordingHandler((body, call) => call == 1 ? Error() : Success(body));
        using var http = new HttpClient(handler);
        await using var harness = TestHarness.Create();
        harness.Llm.RegisterAdapter(new OpenAiCompatibleAdapter("custom", "https://gateway.test/v1", "key", [], http));
        harness.Loop.DefaultSelection = Options("gpt-6.1-sol").ToCallConfig();
        RetryService.Mount(harness.Ctx);
        var agent = harness.CreateAgent(options: new AgentOptions("custom", "gpt-6.1-sol", 2048, "max"));

        agent.Followup(Message.CreateUserText("turn 1"));
        await agent.WhenIdleAsync();
        Assert.Equal("max", agent.Options.ReasoningEffort);

        agent.Followup(Message.CreateUserText("turn 2"));
        await agent.WhenIdleAsync();
        Assert.Equal("max", agent.Options.ReasoningEffort);
        Assert.Equal("max", agent.Session.LatestRoute()?.ReasoningEffort);

        agent.Followup(Message.CreateUserText("turn 3"));
        await agent.WhenIdleAsync();

        Assert.Equal(4, handler.Bodies.Count);
        Assert.Equal("max", handler.Bodies[0].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("max", handler.Bodies[1].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.False(HasEffort(handler.Bodies[2]));
        Assert.Equal("max", handler.Bodies[3].GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal("max", agent.Options.ReasoningEffort);
        var retry = Assert.Single(agent.Session.Events, e => e.Type == SessionEventTypes.LlmRetry);
        Assert.True(retry.Data.GetProperty("temporary").GetBoolean());
    }

    private static bool HasEffort(JsonElement body)
        => body.TryGetProperty("reasoning", out _)
            || body.TryGetProperty("reasoning_effort", out _)
            || body.TryGetProperty("thinking", out _);

    private static HttpResponseMessage Error()
    {
        var json = JsonSerializer.Serialize(new
        {
            error = new { message = UnsupportedEffort, type = "invalid_request_error", code = "unsupported_parameter" },
        });
        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(json) };
    }

    private static HttpResponseMessage Success(JsonElement body) => body.TryGetProperty("input", out _)
        ? Sse("""
            data: {"type":"response.output_text.delta","delta":"hello"}

            data: {"type":"response.completed","response":{"status":"completed"}}
            """)
        : Sse("""data: {"choices":[{"delta":{"content":"hello"},"finish_reason":"stop"}]}""");

    private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    private sealed class RecordingHandler(Func<JsonElement, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<JsonElement> Bodies { get; } = [];
        public List<string?> Urls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var body = doc.RootElement.Clone();
            Bodies.Add(body);
            Urls.Add(request.RequestUri?.ToString());
            return respond(body, Bodies.Count - 1);
        }
    }
}
