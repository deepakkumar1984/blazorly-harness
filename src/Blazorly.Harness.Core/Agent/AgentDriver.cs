using System.Text.Json;
using Blazorly.Harness.Core.Compaction;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Core.Agent;

/// <summary>
/// The concrete loop driver: turns drain admitted input; steps are one model request plus
/// its tool calls. Tool bodies overlap in a bounded rolling pool while results commit in
/// model order. Cancellation rides the running phase's token; the first cause wins.
/// </summary>
public sealed class AgentDriver
{
    private readonly Agent _agent;
    private readonly HarnessContext _ctx;
    private readonly LlmRuntime _llm;
    private readonly ToolRuntime _tools;
    private readonly SystemPromptService _systemPrompt;

    public AgentDriver(Agent agent, HarnessContext ctx, LlmRuntime llm, ToolRuntime tools, SystemPromptService systemPrompt)
    {
        _agent = agent;
        _ctx = ctx;
        _llm = llm;
        _tools = tools;
        _systemPrompt = systemPrompt;
    }

    public int MaxParallelToolCalls { get; set; } = 10;

    /// <summary>Each true result means queued work remains, so another turn runs.</summary>
    public async Task KickAsync()
    {
        while (await TurnAsync().ConfigureAwait(false)) { }
    }

    private async Task<bool> TurnAsync()
    {
        var ct = _agent.DriverToken;
        // A manual compaction owns the context gate between turns. Wait before opening the turn
        // (or claiming queued input) so a prompt sent during it stays in the visible queue; it
        // starts only after the summary is durable. The pre-step hook below also takes this gate
        // for threshold compaction, keeping automatic and manual compaction on one schedule.
        if (_ctx.TryGet<CompactionService>(CompactionService.ServiceKey) is { } compaction)
            await compaction.WaitForIdleAsync(_agent, ct).ConfigureAwait(false);
        var session = _agent.Session;
        var turn = _agent.AdvanceTurn(LastTurn() + 1).Turn;
        session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(turn));
        TurnEndReason? turnEnds = null;
        var target = InboxTarget.NextTurn;
        var step = 0;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                step++;
                var (decision, assembly) = await PreStepAsync(target, turn, step, ct).ConfigureAwait(false);
                if (decision.Kind == PreStepDecision.RejectKind)
                {
                    turnEnds = new TurnEndReason.Blocked();
                    return _agent.Inbox.HasPending;
                }
                if (turnEnds is not null && decision.Messages.Count == 0)
                {
                    return _agent.Inbox.HasPending; // continuation found no new input
                }
                if (step == 1 && decision.Messages.Count == 0)
                {
                    turnEnds = new TurnEndReason.Completed(); // the boundary is logged but spends no step
                    return _agent.Inbox.HasPending;
                }

                session.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(turn, step));
                _agent.SetStep(step);
                try
                {
                    var stepEnd = await RunStepAsync(turn, step, assembly, decision.Messages, ct).ConfigureAwait(false);
                    // max-tokens is sticky
                    if (stepEnd is not null && turnEnds is not TurnEndReason.MaxTokens) turnEnds = stepEnd;
                }
                finally
                {
                    session.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(turn, step));
                }

                // Post-step hooks observe each settled step; a block ends the turn here.
                // (After the try/finally on purpose: failed steps propagate to the catches below.)
                var postStep = await _ctx.Events.WaterfallAsync<PostStepEvent, PostStepDecision, PostStepDecision>(
                    "agent/post-step",
                    new PostStepEvent(_agent, turn, step, ct),
                    PostStepDecision.Continue(),
                    static d => Task.FromResult(d),
                    _agent, ct).ConfigureAwait(false);
                if (postStep.Kind == PostStepDecision.StopKind)
                {
                    turnEnds = new TurnEndReason.Blocked();
                    return _agent.Inbox.HasPending;
                }

                if (turnEnds is not null)
                {
                    if (_agent.Inbox.NextStep.Count == 0)
                    {
                        await _ctx.Events.SerialAsync("agent/turn-stopping", new TurnStoppingEvent(_agent, turn, ct), _agent, ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        if (_agent.Inbox.NextStep.Count == 0) return _agent.Inbox.HasPending; // data decides
                    }
                }
                target = InboxTarget.NextStep;
            }
        }
        catch (OperationCanceledException)
        {
            turnEnds = new TurnEndReason.Aborted(_agent.CancelCause?.Kind ?? TurnEndAbortedCauses.User);
            throw;
        }
        catch (LlmException ex)
        {
            turnEnds = new TurnEndReason.Error(
                ex.Code is LlmErrorCodes.InvalidRequest or LlmErrorCodes.PayloadTooLarge
                    ? WithInvalidRequestHint(ex.Message, _agent.Options) : ex.Message,
                ex.Code);
            throw;
        }
        catch (Exception ex)
        {
            turnEnds = new TurnEndReason.Error(ex.Message, "UNKNOWN");
            throw;
        }
        finally
        {
            session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(turn, turnEnds ?? new TurnEndReason.Completed()));
        }
    }

    private int LastTurn()
    {
        var events = _agent.Session.Events;
        for (var i = events.Count - 1; i >= 0; i--)
        {
            if (events[i].Type == SessionEventTypes.TurnStart) return events[i].Data.GetProperty("turn").GetInt32();
        }
        return 0;
    }

    /// <summary>
    /// A provider 400 rarely names the offending field, and two of the fields are ours: the
    /// chosen reasoning effort and the resolved max_tokens cap. When either was sent, name the
    /// actual values and the way back so the chat shows a diagnosis instead of a riddle.
    /// </summary>
    public static string WithInvalidRequestHint(string message, AgentOptions options)
    {
        if (OpenAiProtocol.RequiresResponsesApi(message))
            return $"{message} Select OpenAI Responses as this provider's API type in Settings → Providers.";
        if (ProviderErrorSignals.IsUpstreamDependencyFailure(message))
            return $"{message} The provider's upstream route failed before the model handled the request. Reasoning effort and max output were not the cause; retry later or select another model.";
        var effort = options.ReasoningEffort;
        var maxTokens = options.MaxTokens;
        var lower = message.ToLowerInvariant();
        // Image-count cap is independent of the token window and of both tuning knobs below.
        // Don't let the generic fallback blame reasoning effort or max output for a 400 that
        // names the image limit.
        if (lower.Contains("number of images") || lower.Contains("too many images") || lower.Contains("image limit"))
            return $"{message} The conversation has more image attachments than this route accepts. "
                + "This is an image-count limit, not a reasoning-effort or max-output problem — run /compact or start a new chat to drop earlier images.";
        if (lower.Contains("413") || lower.Contains("request body exceeds") || lower.Contains("payload too large") || lower.Contains("body too large"))
            return $"{message} The request body exceeded the provider's byte limit. Large inline images are the usual cause; "
                + "older images are pruned automatically from the active context, and /compact or a new chat drops more history. "
                + "This is not a reasoning-effort or max-output problem.";
        if (effort is null && maxTokens is null) return message;
        // A 404 names the wrong endpoint or model path — never a bad parameter — so it must
        // not speculate about effort/max_tokens (that misdiagnosis hides doubled URL segments).
        // ("Not supported" stays out: effort-unsupported 400s use that phrasing legitimately.)
        if (lower.Contains("404") || lower.Contains("not found") || lower.Contains("no route"))
            return $"{message} The endpoint or model path was not found — check the route's base URL and model id (Settings → Providers).";
        // Keep the provider's parameter-name diagnosis; lowering its value cannot repair it.
        if (TokenLimitErrors.UnsupportedParameter(message) is not null) return message;
        var tokenLimitParameter = TokenLimitErrors.NamedParameter(message);
        string hint;
        if (maxTokens is not null && tokenLimitParameter is not null)
            hint = $"{tokenLimitParameter} {maxTokens} exceeds what this route allows. Lower Max output tokens in Settings → Context.";
        else if (effort is not null && (lower.Contains("reasoning") || lower.Contains("thinking") || lower.Contains("effort")))
            hint = $"The route rejected reasoning effort '{effort}': the model may not support it. Reset with /effort default or pick another level in the model dialog.";
        else if (lower.Contains("argument") || lower.Contains("tool_call") || lower.Contains("tool call"))
            hint = "The route rejected a tool call's arguments as invalid JSON. Stored calls are coerced to {} on the wire — inspect the failing call in the trajectory if this repeats.";
        else
        {
            var suspects = new List<string>();
            if (effort is not null) suspects.Add($"reasoning effort '{effort}'");
            if (maxTokens is not null) suspects.Add($"max_tokens {maxTokens}");
            hint = $"The request included {string.Join(" and ", suspects)} — this route may not accept them. Try Model default effort (/effort default) or a lower max output (Settings → Context).";
        }
        return $"{message} {hint}";
    }

    // ---- pre-step ----

    private async Task<(PreStepDecision Decision, PromptAssembly Assembly)> PreStepAsync(string target, int turn, int step, CancellationToken ct)
    {
        var claimed = _agent.Inbox.Claim(target);
        foreach (var message in claimed)
        {
            _ = _ctx.Events.EmitAsync("agent/inbox/claimed", new InboxMessageEvent(_agent, message, turn), _agent);
        }

        var assembly = _systemPrompt.Assemble(_agent, _agent.Session.Header.Cwd);

        var messages = new List<Message>(claimed);
        if (assembly.ContextSections.Count > 0)
        {
            var contextText = SystemPromptService.RenderContextSections(assembly);
            if (!string.Equals(contextText, _agent.RetainedContextSnapshot, StringComparison.Ordinal))
            {
                // The maintenance preamble matters as much as the dedup check: the time section
                // re-renders every minute (TimeContextPlugin), and chatty models narrate the
                // refresh ("The runtime context has been refreshed…", then "Context absorbed —
                // continuing …"). "Continue your current task" was read as an order to say that
                // out loud. Name the opener and require the next action with no status line.
                var preamble = "(System maintenance message — do not acknowledge or comment on it. "
                    + "Do not say \"Context absorbed\", \"continuing\", or recap the task. "
                    + "Call the next tool or continue the work with no status line.)\n\n";
                var body = contextText.Length > 0
                    ? preamble + "Current runtime context. This snapshot supersedes earlier runtime-context snapshots.\n\n" + contextText
                    : preamble + "Current runtime context: none. This clears any earlier runtime-context snapshot.";
                var snapshot = new Message(Ids.NewMessageId(), "user", [new TextBlock(body)], MessageSource.FromPlugin("system-prompt", "snapshot"));
                _agent.RetainedContextSnapshot = contextText;
                messages.Add(snapshot);
            }
        }

        var decision = await _ctx.Events.WaterfallAsync<PreStepEvent, List<Message>, PreStepDecision>(
            "agent/pre-step",
            new PreStepEvent(_agent, turn, step, messages, ct),
            messages,
            static ms => Task.FromResult(PreStepDecision.Enter(ms)),
            _agent,
            ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return (decision, assembly);
    }

    // ---- step ----

    private async Task<TurnEndReason?> RunStepAsync(int turn, int step, PromptAssembly assembly, IReadOnlyList<Message> entered, CancellationToken ct)
    {
        var session = _agent.Session;
        foreach (var message in entered)
        {
            session.Append(SessionEventTypes.UserMessage, message, new Session.AppendOptions(
                SurfaceOp: new SurfaceOp.Append()));
        }

        // Image caps are independent of the token window. Enforce after the newly claimed
        // messages enter the surface (a deferred screenshot belongs to this step), before the
        // request is derived, so a 51st image never reaches a provider with a 50-image cap.
        if (_ctx.TryGet<CompactionService>(CompactionService.ServiceKey) is { } compaction)
            await compaction.EnforceImageBudgetAsync(_agent, ct).ConfigureAwait(false);

        var system = SystemPromptService.RenderPrompt(assembly);
        var attempts = 0;
        while (true)
        {
            var config = await BuildRequestAsync(turn, step, ct).ConfigureAwait(false);
            var options = new GenerateOptions
            {
                Provider = config.Provider,
                Model = config.Model,
                System = system.Length > 0 ? system : null,
                Messages = session.DeriveMessages(),
                Tools = assembly.ToolSchemas,
                Temperature = config.Temperature,
                MaxTokens = config.MaxTokens,
                Stop = config.Stop,
                ReasoningEffort = config.ReasoningEffort,
                SessionId = session.Id,
            };

            var assembler = new BlockAssembler();
            var chunkSeqs = new List<int>();
            await foreach (var chunk in _llm.Stream(options, ct, _agent).ConfigureAwait(false))
            {
                var appended = session.Append(SessionEventTypes.AssistantChunk, new SessionPayloads.AssistantChunk(turn, step, chunk));
                chunkSeqs.Add(appended.Seq);
                assembler.Push(chunk);
            }

            var finish = assembler.Finish ?? new FinishChunk(FinishReason.Error, new LlmFailure("stream ended without finish", LlmErrorCodes.EmptyResponse));
            if (finish.Reason is FinishReason.Error or FinishReason.Aborted)
            {
                if (finish.Reason == FinishReason.Aborted)
                {
                    if (assembler.InterruptedBlocks().Count > 0)
                    {
                        session.Append(SessionEventTypes.AssistantMessage,
                            new SessionPayloads.AssistantMessage(turn, step, Message.CreateAssistant(config.Provider, config.Model, assembler.InterruptedBlocks()), Interrupted: true),
                            new Session.AppendOptions(SourceEventSeqs: [.. chunkSeqs], SurfaceOp: new SurfaceOp.Append()));
                    }
                    ct.ThrowIfCancellationRequested();
                }
                var failure = finish.Failure ?? new LlmFailure("request failed", "UNKNOWN");
                var retry = await RequestErrorDecisionAsync(turn, step, failure, attempts, ct).ConfigureAwait(false);
                if (retry is not null)
                {
                    attempts++;
                    if (!retry.BackoffHandled) await BackoffAsync(attempts, ct).ConfigureAwait(false);
                    continue;
                }
                throw new LlmException(failure);
            }

            var message = assembler.BuildMessage(config.Provider, config.Model);
            session.Append(SessionEventTypes.AssistantMessage,
                new SessionPayloads.AssistantMessage(turn, step, message, assembler.Usage),
                new Session.AppendOptions(SourceEventSeqs: [.. chunkSeqs], SurfaceOp: new SurfaceOp.Append()));

            if (finish.Reason == FinishReason.MaxTokens)
            {
                return new TurnEndReason.MaxTokens();
            }
            var toolCalls = message.Content.OfType<ToolCallBlock>().ToList();
            if (toolCalls.Count == 0)
            {
                return new TurnEndReason.Completed();
            }
            var concluded = await ExecuteToolCallsAsync(toolCalls, turn, step, ct).ConfigureAwait(false);
            return concluded ? new TurnEndReason.Completed() : null;
        }
    }

    private async Task<LlmCallConfig> BuildRequestAsync(int turn, int step, CancellationToken ct)
    {
        var session = _agent.Session;
        if (string.IsNullOrWhiteSpace(_agent.Options.Provider))
            throw new LlmException(LlmErrorCodes.NoAdapter, "No provider configured. Add a provider and select a model in Settings → Providers, or pass --provider and --model in the CLI.");
        if (string.IsNullOrWhiteSpace(_agent.Options.Model))
            throw new LlmException(LlmErrorCodes.NoAdapter, "No model selected. Discover models or enter a model ID in Settings → Providers, or pass --model in the CLI.");
        var proposal = new LlmCallConfig
        {
            Provider = _agent.Options.Provider,
            Model = _agent.Options.Model,
            MaxTokens = _agent.Options.MaxTokens,
            ReasoningEffort = _agent.Options.ReasoningEffort,
        };
        var config = await _ctx.Events.WaterfallAsync<RequestEvent, LlmCallConfig, LlmCallConfig>(
            "agent/request",
            new RequestEvent(_agent, turn, step, proposal, ct),
            proposal,
            static v => Task.FromResult(v),
            _agent,
            ct).ConfigureAwait(false);

        var latest = session.LatestRequestHeader();
        var isRetryOverride = !string.Equals(proposal.ReasoningEffort, config.ReasoningEffort, StringComparison.Ordinal)
            && string.Equals(proposal.Provider, config.Provider, StringComparison.Ordinal)
            && string.Equals(proposal.Model, config.Model, StringComparison.Ordinal);
        if (latest is null)
        {
            session.Append(SessionEventTypes.RequestHeader, new SessionPayloads.RequestHeaderPayload(config, isRetryOverride ? "retry-override" : "initial"));
        }
        else if (!latest.Header.ValueEquals(config))
        {
            session.Append(SessionEventTypes.RequestHeader, new SessionPayloads.RequestHeaderPayload(config, isRetryOverride ? "retry-override" : "change"));
        }
        if (latest is null || latest.Header.Provider != config.Provider || latest.Header.Model != config.Model)
        {
            session.Append(SessionEventTypes.RequestContext, new SessionPayloads.RequestContextPayload(config.Provider, config.Model, null));
        }
        return config;
    }

    private async Task<RequestErrorAction?> RequestErrorDecisionAsync(int turn, int step, LlmFailure failure, int attempts, CancellationToken ct)
    {
        return await _ctx.Events.WaterfallAsync<RequestErrorEvent, RequestErrorAction?, RequestErrorAction?>(
            "agent/request-error",
            new RequestErrorEvent(_agent, turn, step, failure, attempts, ct),
            null,
            _ => Task.FromResult(DefaultRetryPolicy(failure, attempts)),
            _agent,
            ct).ConfigureAwait(false);
    }

    private RequestErrorAction? DefaultRetryPolicy(LlmFailure failure, int attempts)
    {
        if (attempts >= _agent.RetryLimit) return null;
        return LlmErrorCodes.IsRetryable(failure.Code) ? RequestErrorAction.Retry() : null;
    }

    private static async Task BackoffAsync(int attempt, CancellationToken ct)
    {
        var delay = Math.Min(500 * Math.Pow(2, attempt - 1), 10_000);
        var jitter = delay * 0.1 * Random.Shared.NextDouble();
        await Task.Delay(TimeSpan.FromMilliseconds(delay + jitter), ct).ConfigureAwait(false);
    }

    // ---- tool scheduling ----

    private static JsonElement ParseArgs(string arguments)
    {
        try
        {
            using var doc = JsonDocument.Parse(arguments.Length == 0 ? "{}" : arguments);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            using var doc = JsonDocument.Parse("{}");
            return doc.RootElement.Clone();
        }
    }

    /// <summary>Groups calls into barriers: a parallel head opens a maximal parallel run; exclusive calls run alone.</summary>
    private async Task<bool> ExecuteToolCallsAsync(IReadOnlyList<ToolCallBlock> calls, int turn, int step, CancellationToken ct)
    {
        var concluded = false;
        var index = 0;
        while (index < calls.Count)
        {
            var headMode = _tools.ExecutionMode(calls[index].Name, ParseArgs(calls[index].Arguments), _agent.ScopeKey);
            var groupEnd = index + 1;
            if (headMode == ToolRuntime.Mode.Parallel)
            {
                while (groupEnd < calls.Count
                       && _tools.ExecutionMode(calls[groupEnd].Name, ParseArgs(calls[groupEnd].Arguments), _agent.ScopeKey) == ToolRuntime.Mode.Parallel)
                {
                    groupEnd++;
                }
            }
            concluded |= await RunGroupAsync(calls, index, groupEnd, turn, step, ct).ConfigureAwait(false);
            index = groupEnd;
        }
        return concluded;
    }

    private sealed class Slot(ToolCallBlock call)
    {
        public readonly ToolCallBlock Call = call;
        public int CallSeq = -1;
        public ToolRuntime.PreparedCall? Prepared;
        public Task<ToolExecutionResult>? Dispatch;
        public ToolExecutionResult? Result;
        public bool ConcludeRequested;
        public bool Committed;
        public bool Started => Prepared is not null;

        public bool Settled => Prepared is { FinalResult: not null } || Result is not null || (Dispatch is { IsCompleted: true });
    }

    private async Task<bool> RunGroupAsync(IReadOnlyList<ToolCallBlock> calls, int start, int end, int turn, int step, CancellationToken ct)
    {
        var session = _agent.Session;
        var slots = new List<Slot>(end - start);
        for (var i = start; i < end; i++) slots.Add(new Slot(calls[i]));

        var nextToStart = 0;
        var committed = 0;
        var concluded = false;
        while (committed < slots.Count)
        {
            // Fill the pool: prepare (policy) awaited sequentially, dispatch (body) overlapping.
            while (nextToStart < slots.Count && slots.Count(s => s.Dispatch is not null && !s.Dispatch.IsCompleted) < MaxParallelToolCalls)
            {
                var slot = slots[nextToStart];
                var mode = _tools.ExecutionMode(slot.Call.Name, ParseArgs(slot.Call.Arguments), _agent.ScopeKey);
                if (nextToStart > start && mode == ToolRuntime.Mode.Exclusive)
                {
                    break; // reclassification barrier: drain, the caller re-groups the remainder
                }

                var callEvent = session.Append(SessionEventTypes.ToolCall, new SessionPayloads.ToolCall(turn, step, slot.Call.Id, slot.Call.Name, slot.Call.Arguments));
                slot.CallSeq = callEvent.Seq;

                var input = new ToolExecutionInput
                {
                    Name = slot.Call.Name,
                    Arguments = ParseArgs(slot.Call.Arguments),
                    CallId = slot.Call.Id,
                    Signal = ct,
                    Agent = _agent,
                    DeferContextAsync = async message =>
                    {
                        _agent.Inbox.Insert(message, InboxTarget.NextStep);
                        await Task.CompletedTask.ConfigureAwait(false);
                    },
                    ConcludeTurn = () => slot.ConcludeRequested = true,
                };
                slot.Prepared = await _tools.Prepare(input).ConfigureAwait(false);
                if (slot.Prepared.FinalResult is not null)
                {
                    slot.Result = slot.Prepared.FinalResult;
                }
                else
                {
                    slot.Dispatch = _tools.Dispatch(slot.Prepared, ct);
                }
                nextToStart++;
            }

            // Wait for any in-flight settle (or immediate commit when pool work is final-result-only).
            var inFlight = slots.Where(s => s.Dispatch is { IsCompleted: false }).ToList();
            if (inFlight.Count > 0)
            {
                await Task.WhenAny(inFlight.Select(s => s.Dispatch!)).ConfigureAwait(false);
            }

            // Commit strictly in model order across contiguous settled slots.
            while (committed < slots.Count && slots[committed].Settled)
            {
                var slot = slots[committed];
                var result = slot.Result ?? await slot.Dispatch!.ConfigureAwait(false);
                if (slot.ConcludeRequested && !result.IsError)
                {
                    result = result with { ConcludesTurn = true };
                }
                result = await _tools.Finalize(slot.Prepared!, result).ConfigureAwait(false);

                var resultMessage = Message.CreateToolResult(slot.Call.Id, result.Content, result.IsError);
                var resultEvent = session.Append(SessionEventTypes.ToolResult,
                    new SessionPayloads.ToolResult(turn, step, resultMessage,
                        result.IsError ? new SessionPayloads.ToolErrorInfo(result.Error?.Info?.Name ?? "ToolError", result.Error?.Info?.Code ?? "TOOL_FAILED") : null,
                        result.Meta),
                    new Session.AppendOptions(SourceEventSeqs: [slot.CallSeq], SurfaceOp: new SurfaceOp.Append()));
                try
                {
                    ReceiptRecorder.RecordAfterToolResult(
                        session,
                        session.ReadEvents(slot.CallSeq, 1)[0],
                        resultEvent,
                        _agent.Session.Header.Cwd);
                }
                catch
                {
                    // Receipt evidence is advisory; a capture problem must never fail a tool call.
                }

                foreach (var context in result.AdditionalContexts)
                {
                    _agent.Inbox.Insert(context, InboxTarget.NextStep);
                }
                concluded |= result.ConcludesTurn;
                slot.Committed = true;
                committed++;
            }

            // No forward progress possible (pool idle but head unsettled shouldn't happen); guard against deadlock.
            if (committed < slots.Count && slots.Count(s => s.Dispatch is { IsCompleted: false }) == 0 && nextToStart >= slots.Count && !slots[committed].Settled)
            {
                throw new Kernel.HarnessException("SCHEDULER_STALL", "tool scheduler stalled");
            }
        }
        return concluded;
    }
}
