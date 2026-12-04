using System.Net;
using System.Text;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Llm.Adapters;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>OpenRouter app attribution: every LLM request names this harness as the calling app,
/// so routing through a forwarding gateway keeps the attribution intact.</summary>
public class AttributionHeaderTests
{
    private sealed class CapturingHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            return Task.FromResult(respond());
        }
    }

    private static HttpResponseMessage Sse(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
    };

    private static GenerateOptions Options(string model) => new()
    {
        Provider = "openrouter",
        Model = model,
        Messages = [Message.CreateUserText("hi")],
    };

    private static void AssertAttribution(HttpRequestMessage? request)
    {
        Assert.NotNull(request);
        Assert.Equal(AppAttribution.Referer, Assert.Single(request!.Headers.GetValues("HTTP-Referer")));
        Assert.Equal(AppAttribution.Title, Assert.Single(request.Headers.GetValues("X-Title")));
    }

    [Fact]
    public async Task OpenAiCompatibleRequest_CarriesAttribution()
    {
        var handler = new CapturingHandler(() => Sse(
            "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n"));
        var adapter = new OpenAiCompatibleAdapter("openrouter", "https://openrouter.ai/api/v1", "k", [], new HttpClient(handler));

        await foreach (var _ in adapter.Stream(Options("deepseek/deepseek-chat"))) { }

        AssertAttribution(handler.LastRequest);
    }

    [Fact]
    public async Task ResponsesRequest_CarriesAttribution()
    {
        var handler = new CapturingHandler(() => Sse(
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"hi\"}\n\n"
            + "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\"}}\n\ndata: [DONE]\n\n"));
        var adapter = new ResponsesApiAdapter("openrouter", "https://openrouter.ai/api/v1", "k", [], new HttpClient(handler));

        await foreach (var _ in adapter.Stream(Options("openai/gpt-4.1"))) { }

        AssertAttribution(handler.LastRequest);
    }

    [Fact]
    public async Task AnthropicRequest_CarriesAttribution()
    {
        var handler = new CapturingHandler(() => Sse("event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n"));
        var adapter = new AnthropicAdapter("openrouter", "https://openrouter.ai/api/v1", "k", [], new HttpClient(handler));

        try
        {
            await foreach (var _ in adapter.Stream(Options("anthropic/claude-sonnet-4.5"))) { }
        }
        catch (LlmException)
        {
            // The response shape is irrelevant here; the request was captured at send.
        }

        AssertAttribution(handler.LastRequest);
    }

    [Fact]
    public async Task ModelDiscovery_CarriesAttribution()
    {
        var handler = new CapturingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"data\":[{\"id\":\"m\"}]}", Encoding.UTF8, "application/json"),
        });

        var models = await LlmModelDiscovery.DiscoverAsync(
            "openrouter", "https://openrouter.ai/api/v1", "k", new HttpClient(handler));

        Assert.Single(models);
        AssertAttribution(handler.LastRequest);
    }
}
