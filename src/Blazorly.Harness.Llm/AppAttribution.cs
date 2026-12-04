namespace Blazorly.Harness.Llm;

/// <summary>
/// OpenRouter's optional app-attribution headers: OpenRouter shows this harness as the
/// calling app (dashboard, rankings) when a request carries them. Other providers ignore
/// unknown headers, and gateways that forward request headers (custom routers, compression
/// proxies) preserve the attribution, so every LLM request carries them.
/// </summary>
public static class AppAttribution
{
    public const string Referer = "https://harness.blazorly.com";
    public const string Title = "Blazorly Harness";

    public static void Apply(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("HTTP-Referer", Referer);
        request.Headers.TryAddWithoutValidation("X-Title", Title);
    }
}
