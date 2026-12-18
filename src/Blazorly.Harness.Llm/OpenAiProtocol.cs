namespace Blazorly.Harness.Llm;

/// <summary>Protocol selection and actionable errors for OpenAI-compatible routes.</summary>
public static class OpenAiProtocol
{
    public static bool UsesResponsesForModel(string model)
    {
        // Unprefixed OpenAI ids and the openai/ namespace select Responses. Other gateway
        // prefixes (az/, azure/, cf/, …) are routing hints, not protocol guarantees: those
        // routes often expose Azure models through Chat Completions, and guessing Responses
        // makes the gateway rewrite max_output_tokens/reasoning into fields Azure rejects.
        var slash = model.LastIndexOf('/');
        var id = slash >= 0 ? model[(slash + 1)..] : model;
        if (slash >= 0 && !model[..slash].Equals("openai", StringComparison.OrdinalIgnoreCase))
            return false;
        return IsFamily(id, "gpt-5") || IsFamily(id, "gpt-6");
    }

    private static bool IsFamily(string model, string family)
        => model.Equals(family, StringComparison.OrdinalIgnoreCase)
            || model.StartsWith(family + "-", StringComparison.OrdinalIgnoreCase)
            || model.StartsWith(family + ".", StringComparison.OrdinalIgnoreCase);

    public static bool RequiresResponsesApi(string message)
    {
        var lower = message.ToLowerInvariant();
        return (lower.Contains("/responses") || lower.Contains("responses api"))
            && (lower.Contains("/chat/completions") || lower.Contains("chat completions"))
            && (lower.Contains("use ") || lower.Contains("require") || lower.Contains("not supported"));
    }

    /// <summary>
    /// True when a Chat Completions 400 indicates the upstream actually speaks the Responses API
    /// (for example, Azure rejecting flat <c>reasoning_effort</c> with "In the Responses API,
    /// this parameter has moved to 'reasoning.effort'.").
    /// </summary>
    public static bool MovedToResponsesApi(string message)
    {
        if (RequiresResponsesApi(message)) return true;
        var lower = message.ToLowerInvariant();
        return lower.Contains("responses api")
            && (lower.Contains("reasoning.effort")
                || lower.Contains("max_output_tokens")
                || lower.Contains("moved to"));
    }
}
