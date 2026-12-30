using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blazorly.Harness.Llm.Adapters;

/// <summary>
/// Streams from OpenAI-compatible endpoints via server-sent events. GPT-5 and GPT-6 models
/// use <see cref="ResponsesApiAdapter"/>, including on custom gateways. Other models retain
/// the Chat Completions wire used by DeepSeek, Groq, vLLM and Ollama.
/// </summary>
public sealed class OpenAiCompatibleAdapter : LlmAdapter
{
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly HttpClient _http;
    private readonly string _provider;
    private readonly string _baseUrl;
    private readonly string _apiKey;
    private readonly bool _requireApiKey;
    private readonly IReadOnlyList<LlmModelInfo> _models;
    private readonly string _userAgent;
    private readonly Func<string, (byte[] Data, string MimeType)?>? _attachmentResolver;
    private readonly ConcurrentDictionary<string, string> _tokenLimitParameters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _responsesModels = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _nestedReasoningModels = new(StringComparer.Ordinal);
    private readonly ResponsesApiAdapter _responses;
    private readonly bool _responsesEndpoint;
    private readonly string? _upstreamBaseUrl;

    /// <param name="attachmentResolver">Resolves attachment ids into bytes for image input (inline base64).</param>
    /// <param name="requireApiKey">Keyless routes (local servers, open gateways) stream without an
    /// Authorization header and let the server reject them if it actually wants auth.</param>
    /// <param name="upstreamBaseUrl">When set, requests go to <paramref name="baseUrl"/> (a
    /// Headroom compression proxy) and carry this real provider URL in the
    /// <c>x-headroom-base-url</c> header for the proxy to forward to. The proxy appends the
    /// original request path (/v1/chat/completions) to the header value, so a trailing /v1
    /// is trimmed here to avoid doubling it.</param>
    public OpenAiCompatibleAdapter(string provider, string baseUrl, string apiKey, IReadOnlyList<LlmModelInfo> models, HttpClient http, string? userAgent = null, Func<string, (byte[] Data, string MimeType)?>? attachmentResolver = null, bool requireApiKey = true, string? upstreamBaseUrl = null)
    {
        _attachmentResolver = attachmentResolver;
        _provider = provider;
        _baseUrl = TransportErrors.TrimApiSuffixes(baseUrl, "/chat/completions", "/responses");
        _upstreamBaseUrl = upstreamBaseUrl is null ? null : TransportErrors.TrimApiSuffixes(upstreamBaseUrl, "/chat/completions", "/responses", "/v1");
        _apiKey = apiKey;
        _requireApiKey = requireApiKey;
        _models = models;
        _http = http;
        _userAgent = userAgent ?? "blazorly-harness";
        _responsesEndpoint = baseUrl.TrimEnd('/').EndsWith("/responses", StringComparison.Ordinal);
        _responses = new ResponsesApiAdapter(provider, _baseUrl, apiKey, models, http, userAgent, attachmentResolver, requireApiKey, upstreamBaseUrl);
    }

    public override string Provider => _provider;

    public override IReadOnlyList<LlmModelInfo> ListModels() => _models;

    public override async IAsyncEnumerable<StreamChunk> Stream(GenerateOptions options, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (UseResponses(options))
        {
            await foreach (var chunk in _responses.Stream(options, ct).ConfigureAwait(false)) yield return chunk;
            yield break;
        }
        if (string.IsNullOrWhiteSpace(_apiKey) && _requireApiKey)
            throw new LlmException(LlmErrorCodes.MissingCredential, $"api key for provider '{_provider}' is not configured");

        HttpResponseMessage? response = null;
        IAsyncEnumerator<StreamChunk>? responsesEnumerator = null;
        var hasFirstResponsesChunk = false;
        try
        {
            response = await SendWithTokenLimitFallback(options, ct).ConfigureAwait(false);
        }
        catch (LlmException ex) when (ex.Failure.Code == LlmErrorCodes.InvalidRequest
            && OpenAiProtocol.MovedToResponsesApi(ex.Failure.Message))
        {
            // Chat Completions hit a Responses-backed upstream (e.g. a gateway routing az1/gpt-6.3
            // to Azure /openai/v1/responses and leaking flat reasoning_effort). Try /responses first
            // so nested reasoning.effort works natively; if /responses is unavailable or still leaks
            // reasoning_effort, also try nested reasoning.effort on /chat/completions once before
            // letting RetryService fall back.
            var candidate = _responses.Stream(options, ct).GetAsyncEnumerator(ct);
            LlmException? responsesFailure = null;
            try
            {
                hasFirstResponsesChunk = await candidate.MoveNextAsync().ConfigureAwait(false);
                responsesEnumerator = candidate;
                _responsesModels[options.Model] = 0;
            }
            catch (LlmException rEx)
            {
                await candidate.DisposeAsync().ConfigureAwait(false);
                responsesFailure = rEx;
            }
            catch
            {
                await candidate.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            if (responsesEnumerator is null && responsesFailure is not null)
            {
                if (AcceptedResponsesEndpoint(responsesFailure))
                {
                    _responsesModels[options.Model] = 0;
                    throw responsesFailure;
                }

                if (options.ReasoningEffort is not null
                    && !OpenAiProtocol.RequiresResponsesApi(ex.Failure.Message)
                    && ex.Failure.Message.Contains("reasoning.effort", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        response = await SendWithTokenLimitFallback(options, ct, nestedReasoningOverride: true).ConfigureAwait(false);
                    }
                    catch (LlmException)
                    {
                        throw ex;
                    }
                }
                else
                {
                    throw responsesFailure.Failure.Status is 404 or 405 ? ex : responsesFailure;
                }
            }
        }

        if (responsesEnumerator is not null)
        {
            await using (responsesEnumerator)
            {
                if (hasFirstResponsesChunk)
                {
                    yield return responsesEnumerator.Current;
                    while (await responsesEnumerator.MoveNextAsync().ConfigureAwait(false))
                        yield return responsesEnumerator.Current;
                }
            }
            yield break;
        }

        using var ownedResponse = response!;
        var stream = await ownedResponse.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var fold = new AdapterFold();
        await foreach (var payload in TransportErrors.GuardSse(SsePayloads(reader, ct, () => fold.Done = true), $"{_baseUrl}/chat/completions", ct).ConfigureAwait(false))
        {
            if (payload is null) continue;
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;

            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                fold.Usage = ParseUsage(usage);
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                continue;

            var choice = choices[0];
            string? finish = null;
            if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String) finish = fr.GetString();
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                if (delta.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String)
                {
                    foreach (var chunk in fold.ReasoningDelta(rc.GetString() ?? "")) yield return chunk;
                }
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    foreach (var chunk in fold.TextDelta(content.GetString() ?? "")) yield return chunk;
                }
                if (delta.TryGetProperty("tool_calls", out var toolCalls) && toolCalls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var tc in toolCalls.EnumerateArray())
                    {
                        var wireIndex = tc.TryGetProperty("index", out var wi) && wi.ValueKind == JsonValueKind.Number ? wi.GetInt32() : 0;
                        string? id = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                        JsonElement? fn = tc.TryGetProperty("function", out var fnEl) && fnEl.ValueKind == JsonValueKind.Object ? fnEl : null;
                        string? name = fn?.TryGetProperty("name", out var n) == true && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                        string args = fn?.TryGetProperty("arguments", out var a) == true && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
                        foreach (var chunk in fold.ToolCallDelta(wireIndex, id, name, args)) yield return chunk;
                    }
                }
            }
            if (finish is not null)
            {
                fold.FinishReasonWire = finish;
                // With include_usage, the usage-only chunk follows the finished choice.
                // Keep reading through [DONE]/EOF so reported token counts are retained.
            }
        }

        foreach (var chunk in fold.ToChunks()) yield return chunk;
    }

    private static bool AcceptedResponsesEndpoint(LlmException ex)
    {
        if (ex.Failure.Code != LlmErrorCodes.InvalidRequest) return false;
        if (ex.Failure.Status is 404 or 405) return false;
        var lower = ex.Failure.Message.ToLowerInvariant();
        return !lower.Contains("reasoning_effort")
            && !lower.Contains("not found")
            && !lower.Contains("no route")
            && !lower.Contains("unknown path")
            && !lower.Contains("not implemented")
            && !lower.Contains("unavailable")
            && !lower.Contains("not supported on this")
            && !lower.Contains("does not support /responses");
    }

    private async Task<HttpResponseMessage> SendWithTokenLimitFallback(GenerateOptions options, CancellationToken ct, bool? nestedReasoningOverride = null)
    {
        var parameter = TokenLimitParameter(options.Model);
        var nestedReasoning = nestedReasoningOverride ?? _nestedReasoningModels.ContainsKey(options.Model);
        for (var attempt = 0; ; attempt++)
        {
            var body = JsonSerializer.Serialize(BuildWireBody(options, parameter, nestedReasoning), WireOptions);
            var response = await Send(body, ct).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                if (options.MaxTokens is not null) _tokenLimitParameters[options.Model] = parameter;
                if (nestedReasoning) _nestedReasoningModels[options.Model] = 0;
                return response;
            }

            using (response)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var alternative = parameter == "max_tokens" ? "max_completion_tokens" : "max_tokens";
                // Negotiate only an explicit validation rejection, before any stream starts.
                // Keep the cap and all other options; general retries belong to RetryService.
                var (_, message) = ProviderError(errorBody);
                if (string.IsNullOrWhiteSpace(message)) message = errorBody;
                if (attempt == 0 && (int)response.StatusCode == 400 && options.MaxTokens is not null
                    && TokenLimitErrors.UnsupportedParameter(message) == parameter
                    && message.Contains(alternative, StringComparison.OrdinalIgnoreCase))
                {
                    parameter = alternative;
                    continue;
                }
                throw ClassifyHttp((int)response.StatusCode, errorBody, response.Headers);
            }
        }
    }

    private async Task<HttpResponseMessage> Send(string body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat/completions")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_apiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        AppAttribution.Apply(request);
        if (_upstreamBaseUrl is not null)
            request.Headers.TryAddWithoutValidation("x-headroom-base-url", _upstreamBaseUrl);

        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new LlmException(LlmErrorCodes.Aborted, "request cancelled");
        }
        catch (TaskCanceledException ex)
        {
            // Reached only when the caller did not cancel: the HTTP client's own timeout fired.
            throw new LlmException(LlmErrorCodes.Timeout, TransportErrors.DescribeTimeout($"{_baseUrl}/chat/completions", ex));
        }
        catch (HttpRequestException ex)
        {
            throw new LlmException(LlmErrorCodes.Transport, TransportErrors.DescribeSendFailure(ex, $"{_baseUrl}/chat/completions", body.Length));
        }
        catch (IOException ex)
        {
            // The peer closed the connection during the request-body upload: no HTTP status ever arrived.
            throw new LlmException(LlmErrorCodes.Transport, TransportErrors.DescribeSendFailure(ex, $"{_baseUrl}/chat/completions", body.Length));
        }
    }

    private static TokenUsage? ParseUsage(JsonElement usage)
    {
        var prompt = usage.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number ? pt.GetInt64() : 0;
        var cached = 0L;
        if (usage.TryGetProperty("prompt_tokens_details", out var ptd) && ptd.ValueKind == JsonValueKind.Object
            && ptd.TryGetProperty("cached_tokens", out var c) && c.ValueKind == JsonValueKind.Number)
        {
            cached = c.GetInt64();
        }
        else if (usage.TryGetProperty("prompt_cache_hit_tokens", out var pch) && pch.ValueKind == JsonValueKind.Number)
        {
            cached = pch.GetInt64();
        }
        var completion = usage.TryGetProperty("completion_tokens", out var cpt) && cpt.ValueKind == JsonValueKind.Number ? cpt.GetInt64() : 0;
        long? reasoning = usage.TryGetProperty("completion_tokens_details", out var cd) && cd.ValueKind == JsonValueKind.Object
            && cd.TryGetProperty("reasoning_tokens", out var rt) && rt.ValueKind == JsonValueKind.Number ? rt.GetInt64() : null;
        var uncached = Math.Max(0, prompt - cached);
        return new TokenUsage(uncached, completion, cached > 0 ? (long?)cached : null, null, reasoning);
    }

    /// <summary>
    /// Wire body for the model's selected protocol. Tool parameters are normalized because
    /// some OpenAI-compatible servers reject argument-less tools whose schema omits <c>properties</c>.
    /// </summary>
    public object BuildWireBody(GenerateOptions options)
        => UseResponses(options)
            ? _responses.BuildWireBody(options)
            : BuildWireBody(options, TokenLimitParameter(options.Model), _nestedReasoningModels.ContainsKey(options.Model));

    private bool UseResponses(GenerateOptions options)
        => _responsesEndpoint
            || OpenAiProtocol.UsesResponsesForModel(options.Model)
            || _responsesModels.ContainsKey(options.Model);

    private string TokenLimitParameter(string model) => _tokenLimitParameters.GetValueOrDefault(model, "max_tokens");

    private object BuildWireBody(GenerateOptions options, string tokenLimitParameter, bool nestedReasoning = false)
    {
        // Absent fields are omitted, never null: System.Text.Json writes null dictionary
        // values through, and strict gateways 400 on them.
        var body = new Dictionary<string, object?>
        {
            ["model"] = options.Model,
            ["messages"] = BuildWireMessages(options),
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true },
        };
        if (options.Tools is { Count: > 0 })
        {
            body["tools"] = options.Tools.Select(t => (object)new
            {
                type = "function",
                function = new { name = t.Name, description = t.Description, parameters = ToolParameterSchemas.Normalize(t.Parameters) },
            }).ToList();
            body["tool_choice"] = "auto";
        }
        if (options.Temperature is not null) body["temperature"] = options.Temperature;
        if (options.MaxTokens is not null) body[tokenLimitParameter] = options.MaxTokens;
        if (options.Stop is { Count: > 0 }) body["stop"] = options.Stop.ToList();
        foreach (var (key, value) in BuildThinkingFields(options, nestedReasoning)) body[key] = value;
        return body;
    }

    /// <summary>
    /// Per-provider thinking controls. The z.ai and Xiaomi MiMo routes speak an Anthropic-style
    /// <c>thinking</c> object — verified live: plain <c>reasoning_effort</c> is tolerated by GLM
    /// but its <c>"off"</c> value is silently ignored there (thinking stays on), while MiMo
    /// rejects <c>"off"</c> outright with a 400; the object form disables cleanly on both and
    /// its <c>budget_tokens</c> caps reasoning (a 16-token budget was honored by each). DeepSeek
    /// keeps its documented extension (thinking object plus <c>reasoning_effort</c>). Everything
    /// else passes the effort through OpenAI-style. Title requests always run thinking-disabled.
    /// </summary>
    public IReadOnlyDictionary<string, object?> BuildThinkingFields(GenerateOptions options)
        => BuildThinkingFields(options, _nestedReasoningModels.ContainsKey(options.Model));

    private static IReadOnlyDictionary<string, object?> BuildThinkingFields(GenerateOptions options, bool nestedReasoning)
    {
        var effort = options.ReasoningEffort;
        if (options.Provider is "zai" or "zai-coding" or "zai-coding-cn" or "mimo")
        {
            if (options.Purpose == "session-title" || effort == "off") return ThinkingFields("disabled");
            if (effort is null) return NoThinkingFields;
            return ThinkingFields("enabled", ThinkingBudgetTokens(effort));
        }
        if (options.Provider == "deepseek")
        {
            return options.Purpose == "session-title" || effort == "off"
                ? ThinkingFields("disabled")
                : effort is null
                    ? NoThinkingFields
                    : new Dictionary<string, object?>
                    {
                        ["thinking"] = new Dictionary<string, object?> { ["type"] = "enabled" },
                        ["reasoning_effort"] = effort,
                    };
        }
        if (effort is null) return NoThinkingFields;
        if (nestedReasoning)
        {
            return new Dictionary<string, object?>
            {
                ["reasoning"] = new Dictionary<string, object?> { ["effort"] = effort },
            };
        }
        return new Dictionary<string, object?> { ["reasoning_effort"] = effort };
    }

    private static readonly IReadOnlyDictionary<string, object?> NoThinkingFields = new Dictionary<string, object?>();

    private static Dictionary<string, object?> ThinkingFields(string type, int? budgetTokens = null) => new()
    {
        ["thinking"] = budgetTokens is { } tokens
            ? new Dictionary<string, object?> { ["type"] = type, ["budget_tokens"] = tokens }
            : new Dictionary<string, object?> { ["type"] = type },
    };

    /// <summary>Effort → reasoning cap on routes that take <c>budget_tokens</c> (harness-chosen
    /// tiers; the provider default applies when no effort is set).</summary>
    internal static int ThinkingBudgetTokens(string effort) => effort switch
    {
        "minimal" => 2_048,
        "low" => 4_096,
        "medium" => 8_192,
        "high" => 16_384,
        "xhigh" => 24_576,
        _ => 32_768, // "max"
    };

    public static LlmException ClassifyHttp(int status, string body, System.Net.Http.Headers.HttpHeaders? headers = null)
    {
        var exception = ClassifyHttp(status, body);
        if (headers is not null && TryRetryAfterMs(headers, out var retryAfterMs) && retryAfterMs is not null)
            return new LlmException(exception.Failure with { ProviderRetryAfterMs = retryAfterMs });
        return exception;
    }

    /// <summary>Reads Retry-After as delta-seconds or an HTTP-date into milliseconds.</summary>
    internal static bool TryRetryAfterMs(System.Net.Http.Headers.HttpHeaders headers, out long? retryAfterMs)
    {
        retryAfterMs = null;
        if (!headers.TryGetValues("Retry-After", out var values)) return false;
        var raw = values.FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(raw)) return false;
        if (long.TryParse(raw, out var seconds))
        {
            retryAfterMs = Math.Max(0, seconds * 1000);
            return true;
        }
        if (DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
        {
            retryAfterMs = Math.Max(0, (long)(when - DateTimeOffset.UtcNow).TotalMilliseconds);
            return true;
        }
        return false;
    }

    public static LlmException ClassifyHttp(int status, string body)
    {
        var text = $"{body}".ToLowerInvariant();
        // The provider's own words travel with the failure: "rate limited (429)" is a dead end when
        // the body says the account has no balance, and every status below is only a category.
        var (errorCode, errorMessage) = ProviderError(body);
        var detail = string.IsNullOrWhiteSpace(errorMessage) ? $"{status}" : $"{status}: {Truncate(errorMessage, 300)}";
        if (status == 401 || status == 403) return Failure(LlmErrorCodes.Auth, $"provider rejected credentials ({detail})", status);
        if (status == 429) return ClassifyTooManyRequests(status, errorCode, errorMessage, detail);
        if (status is 400 or 413 && (text.Contains("context length") || text.Contains("maximum context") || text.Contains("too long")))
            return Failure(LlmErrorCodes.ContextWindowExceeded, $"request exceeds context window ({detail})", status);
        if (status == 413 || (status is 400 or 413
                && (text.Contains("request body exceeds") || text.Contains("payload too large") || text.Contains("body too large"))))
            return Failure(LlmErrorCodes.PayloadTooLarge, $"request body exceeds the provider's byte limit ({detail})", status);
        if (status >= 500) return Failure(LlmErrorCodes.Server, $"provider server error ({detail})", status);
        if (string.IsNullOrWhiteSpace(errorMessage))
            return Failure(LlmErrorCodes.InvalidRequest, $"provider rejected request ({status}): {Truncate(body.Trim(), 400)}", status);
        return Failure(LlmErrorCodes.InvalidRequest, $"provider rejected request ({detail})", status);
    }

    /// <summary>
    /// 429 covers two unrelated failures: a transient request window, which retrying outlasts, and an
    /// exhausted balance or resource package, which retrying cannot fix and only delays by minutes.
    /// Providers signal the latter in the body rather than the status — OpenAI as
    /// <c>insufficient_quota</c>, Z.ai as code <c>1113</c> "Insufficient balance or no resource
    /// package" on a plain 429 — so the body decides the code. QUOTA is not retryable.
    /// </summary>
    internal static LlmException ClassifyTooManyRequests(int status, string errorCode, string errorMessage, string detail)
    {
        var haystack = $"{errorCode} {errorMessage}".ToLowerInvariant();
        var exhausted = errorCode is "1113"
            || haystack.Contains("insufficient balance") || haystack.Contains("insufficient_balance")
            || haystack.Contains("insufficient quota") || haystack.Contains("insufficient_quota")
            || haystack.Contains("exceeded your current quota") || haystack.Contains("resource package")
            || haystack.Contains("recharge") || haystack.Contains("top up") || haystack.Contains("top-up")
            || haystack.Contains("out of credit") || haystack.Contains("no remaining quota")
            || haystack.Contains("billing") || haystack.Contains("arrears") || haystack.Contains("subscription expired");
        return exhausted
            ? Failure(LlmErrorCodes.Quota, $"provider balance or quota exhausted ({detail})", status)
            : Failure(LlmErrorCodes.RateLimit, $"rate limited ({detail})", status);
    }

    /// <summary>Best-effort {code, message} from a provider error body; empty strings when absent, HTML, or unparseable.</summary>
    internal static (string Code, string Message) ProviderError(string body)
    {
        var text = body.TrimStart();
        // Streaming endpoints frame errors as SSE ("data: {...}"): unwrap before parsing.
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) text = text["data:".Length..].TrimStart();
        if (string.IsNullOrWhiteSpace(text) || text[0] is not ('{' or '[')) return ("", "");
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return ("", "");
            // Providers nest under "error" (OpenAI, Z.ai, Anthropic) or put code/message at the root.
            var error = doc.RootElement.TryGetProperty("error", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : doc.RootElement;
            var code = ReadText(error, "code");
            var message = ReadText(error, "message");
            var param = ReadText(error, "param");
            if (message.Length > 0 && param.Length > 0 && !message.Contains(param, StringComparison.OrdinalIgnoreCase))
                message = $"{message} (param: {param})";
            return (code, message);
        }
        catch (JsonException)
        {
            return ("", ""); // an HTML error page from a proxy: the raw body still reaches the message
        }
    }

    /// <summary>Reads a string or numeric field as text; codes arrive as either depending on the provider.</summary>
    private static string ReadText(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.GetRawText(),
            _ => "",
        } : "";

    private static LlmException Failure(string code, string message, int status) => new(new LlmFailure(message, code, status));

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    internal List<object> BuildWireMessages(GenerateOptions options)
    {
        var messages = new List<object>();
        if (!string.IsNullOrEmpty(options.System))
        {
            messages.Add(new Dictionary<string, object?> { ["role"] = "system", ["content"] = options.System });
        }
        foreach (var message in options.Messages)
        {
            switch (message.Role)
            {
                case "user" when message.Content.OfType<ToolResultBlock>().FirstOrDefault() is { } toolResult:
                    var toolText = Flatten(toolResult.Content);
                    messages.Add(new Dictionary<string, object?>
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = toolResult.ToolCallId,
                        ["content"] = toolText.Length > 0 ? toolText : "(no output)",
                    });
                    break;
                case "user" when message.Content.OfType<ImageBlock>().Any() && AttachmentResolverAvailable:
                {
                    // Image-bearing user content becomes multimodal parts: text + inline base64 images.
                    var parts = new List<object>();
                    var text = Flatten(message.Content);
                    if (text.Length > 0) parts.Add(new Dictionary<string, object?> { ["type"] = "text", ["text"] = text });
                    foreach (var image in message.Content.OfType<ImageBlock>())
                    {
                        var resolved = ResolveAttachment(image.AttachmentId);
                        if (resolved is null) continue;
                        parts.Add(new Dictionary<string, object?>
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new Dictionary<string, object?>
                            {
                                ["url"] = $"data:{resolved.Value.MimeType};base64,{Convert.ToBase64String(resolved.Value.Data)}",
                            },
                        });
                    }
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["content"] = parts });
                    break;
                }
                case "user":
                    messages.Add(new Dictionary<string, object?> { ["role"] = "user", ["content"] = Flatten(message.Content) });
                    break;
                case "assistant":
                {
                    var reasoning = message.Content.OfType<ReasoningBlock>().FirstOrDefault()?.Text;
                    var assistantText = Flatten(message.Content);
                    var toolCalls = message.Content.OfType<ToolCallBlock>().ToList();
                    // Absent fields are omitted, never null: null dictionary values serialize
                    // through, and strict gateways 400 on them.
                    var assistant = new Dictionary<string, object?>
                    {
                        ["role"] = "assistant",
                        ["content"] = assistantText.Length > 0 ? assistantText : "",
                    };
                    if (!string.IsNullOrWhiteSpace(reasoning)) assistant["reasoning_content"] = reasoning;
                    if (toolCalls.Count > 0)
                    {
                        assistant["tool_calls"] = toolCalls.Select(tc => (object)new
                        {
                            id = tc.Id,
                            type = "function",
                            function = new { name = tc.Name, arguments = ToolCallWireFormat.CoerceArgumentsJson(tc.Arguments) },
                        }).ToList();
                    }
                    messages.Add(assistant);
                    break;
                }
            }
        }
        return messages;
    }

    private bool AttachmentResolverAvailable => _attachmentResolver is not null;

    private (byte[] Data, string MimeType)? ResolveAttachment(string id) => _attachmentResolver?.Invoke(id);

    private static string Flatten(IReadOnlyList<ContentBlock> blocks)
        => string.Concat(blocks.OfType<TextBlock>().Select(b => b.Text));

    /// <summary>Yields SSE data payloads; the stream ends at the literal [DONE] or EOF.</summary>
    internal static async IAsyncEnumerable<string?> SsePayloads(StreamReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        Action? onDone = null)
    {
        var data = new StringBuilder();
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw new LlmException(LlmErrorCodes.Aborted, "request cancelled");
            }
            if (line is null)
            {
                if (data.Length > 0)
                {
                    var trailing = data.ToString();
                    if (trailing != "[DONE]") yield return trailing;
                    else onDone?.Invoke();
                }
                yield break;
            }
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    var payload = data.ToString();
                    data.Clear();
                    if (payload == "[DONE]")
                    {
                        onDone?.Invoke();
                        yield break;
                    }
                    yield return payload;
                }
                continue;
            }
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line["data:".Length..].TrimStart());
            }
        }
    }

    /// <summary>Accumulates wire deltas and emits harness chunks: deltas live, block-ends at the end.</summary>
    private sealed class AdapterFold
    {
        private const int ReasoningIndex = 0;
        private const int TextIndex = 1;
        private int _nextToolIndex = 2;
        private readonly Dictionary<int, int> _toolWireToHarness = new();
        private readonly Dictionary<int, string> _toolIds = new();
        private readonly Dictionary<int, string> _toolNames = new();
        private readonly Dictionary<int, StringBuilder> _toolArgs = new();
        private readonly StringBuilder _text = new();
        private readonly StringBuilder _reasoning = new();
        private bool _textOpened;
        private bool _reasoningOpened;

        public TokenUsage? Usage { get; set; }
        public string? FinishReasonWire { get; set; }
        public bool Done { get; set; }

        public IEnumerable<StreamChunk> ReasoningDelta(string delta)
        {
            if (delta.Length == 0) yield break;
            if (!_reasoningOpened)
            {
                _reasoningOpened = true;
                yield return new BlockStartChunk(ReasoningIndex, "reasoning");
            }
            _reasoning.Append(delta);
            yield return new ReasoningDeltaChunk(ReasoningIndex, delta);
        }

        public IEnumerable<StreamChunk> TextDelta(string delta)
        {
            if (delta.Length == 0) yield break;
            if (!_textOpened)
            {
                _textOpened = true;
                yield return new BlockStartChunk(TextIndex, "text");
            }
            _text.Append(delta);
            yield return new TextDeltaChunk(TextIndex, delta);
        }

        public IEnumerable<StreamChunk> ToolCallDelta(int wireIndex, string? id, string? name, string argsDelta)
        {
            if (!_toolWireToHarness.TryGetValue(wireIndex, out var harnessIndex))
            {
                harnessIndex = _nextToolIndex++;
                _toolWireToHarness[wireIndex] = harnessIndex;
                _toolIds[harnessIndex] = id ?? Ids.NewCallId();
                _toolArgs[harnessIndex] = new StringBuilder();
                yield return new BlockStartChunk(harnessIndex, "tool-call");
            }
            if (id is { Length: > 0 }) _toolIds[harnessIndex] = id;
            if (name is { Length: > 0 }) _toolNames[harnessIndex] = name;
            var sb = _toolArgs[harnessIndex];
            if (argsDelta.Length > 0)
            {
                sb.Append(argsDelta);
                yield return new ToolCallDeltaChunk(harnessIndex, _toolIds[harnessIndex], name, argsDelta);
            }
        }

        public IReadOnlyList<StreamChunk> ToChunks()
        {
            if (FinishReasonWire is null && !Done)
                throw new LlmException(LlmErrorCodes.StreamClosed, "Provider stream ended before a completion was reported.");
            var chunks = new List<StreamChunk>();
            if (Usage is not null) chunks.Add(new UsageChunk(Usage));
            if (_reasoningOpened && _reasoning.Length > 0)
            {
                chunks.Add(new BlockEndChunk(ReasoningIndex, new ReasoningBlock(_reasoning.ToString())));
            }
            if (_textOpened && _text.Length > 0)
            {
                chunks.Add(new BlockEndChunk(TextIndex, new TextBlock(_text.ToString())));
            }
            else if (!_reasoningOpened && _toolIds.Count == 0)
            {
                throw new LlmException(LlmErrorCodes.EmptyResponse, "provider returned no content");
            }
            foreach (var (index, id) in _toolIds)
            {
                var block = new ToolCallBlock(id, _toolNames.GetValueOrDefault(index) ?? "", _toolArgs.GetValueOrDefault(index)?.ToString() ?? "{}");
                chunks.Add(new BlockEndChunk(index, block));
            }
            chunks.Add(new FinishChunk(MapFinish(FinishReasonWire ?? (_toolIds.Count > 0 ? "tool_calls" : "stop"))));
            return chunks;
        }

        private static string MapFinish(string? wire) => wire switch
        {
            "tool_calls" => FinishReason.ToolCalls,
            "length" => FinishReason.MaxTokens,
            _ => FinishReason.Stop,
        };
    }
}
