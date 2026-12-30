using System.Runtime.CompilerServices;
using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Attachments;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Llm;
using Agent = Blazorly.Harness.Core.Agent.Agent;

namespace Blazorly.Harness.Core.Compaction;

/// <summary>Compaction policy knobs; resolved from user settings by the host.</summary>
public sealed record CompactionOptions
{
    /// <summary>Context window used for pressure math (fallback when the model catalog has none).</summary>
    public long ContextWindowTokens { get; init; } = 262_144;

    /// <summary>Fraction of the window that triggers compaction.</summary>
    public double Threshold { get; init; } = 0.9;

    /// <summary>Fraction of the window kept unshadowed (recent messages stay verbatim).</summary>
    public double KeepRatio { get; init; } = 0.25;

    /// <summary>Cap for the durable summary. Large enough to carry task state, decisions,
    /// paths, and next steps for a long coding session without crowding the window.</summary>
    public int SummaryMaxTokens { get; init; } = 2048;

    /// <summary>Old tool results rendering more than this many chars are pruned to a placeholder.</summary>
    public int PrunerChars { get; init; } = 4_000;

    /// <summary>
    /// Inline images are limited independently of the token window: OpenAI Responses routes
    /// reject a request carrying more than 50 image parts before the model ever sees it.
    /// Keeping a small buffer lets a few new image reads land before the next prune.
    /// </summary>
    public int MaxImagesPerRequest { get; init; } = 50;
    public int ImagePruneBuffer { get; init; } = 5;

    /// <summary>
    /// Inline image bytes are capped as well as image count. A few large screenshots can push a
    /// request past a provider's 20 MB body limit while both the image count and the token
    /// window look comfortable. This budget is measured in base64-encoded image payload bytes
    /// (the exact bytes the adapters add to the JSON request) and leaves room for text, tools
    /// and JSON overhead.
    /// </summary>
    public long MaxImageBytesPerRequest { get; init; } = 12L * 1024 * 1024;
    public long ImageBytePruneBuffer { get; init; } = 2L * 1024 * 1024;

    public long TriggerTokens => (long)(ContextWindowTokens * Threshold);
    public long KeepTokens => (long)(ContextWindowTokens * KeepRatio);
}

/// <summary>
/// Context management: measures replay-consistent pressure, and when the projected request
/// exceeds the threshold, shadows the old surface behind a durable summary (surface-replacing
/// user message) via a compaction model call. Also recovers from CONTEXT_WINDOW_EXCEEDED
/// request errors by compacting harder and retrying.
/// </summary>
public sealed class CompactionService
{
    public const string ServiceKey = "compaction";

    private readonly HarnessContext _ctx;
    private readonly LlmRuntime _llm;
    private readonly SystemPromptService _systemPrompt;
    private CompactionOptions _options = new();
    private int _counter;

    /// <summary>
    /// One exclusive context gate per live agent. Manual compaction, automatic compaction, and
    /// the driver's pre-step share it so a summary never races a model request, a tool call, or
    /// another compaction. The driver waits for the gate before claiming input; a queued turn
    /// therefore keeps its place in the inbox and starts only after the summary is durable.
    /// </summary>
    private readonly ConditionalWeakTable<Agent.Agent, CompactionGate> _gates = new();

    private sealed class CompactionGate
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public int Active;
    }

    /// <summary>Optional model-portfolio route for the compaction role. Null keeps the chat's route.</summary>
    public Func<Agent.Agent, (string? Provider, string? Model, string? ReasoningEffort)>? RouteForCompaction { get; set; }

    public CompactionService(HarnessContext ctx)
    {
        _ctx = ctx;
        _llm = ctx.Get<LlmRuntime>("llm");
        _systemPrompt = ctx.Get<SystemPromptService>("systemPrompt");
    }

    public static CompactionService Mount(HarnessContext ctx, CompactionOptions? options = null)
    {
        var service = new CompactionService(ctx);
        if (options is not null) service._options = options;
        ctx.Provide(ServiceKey, service);

        // Pressure check before request derivation (dsh: agent/pre-step). The model-free
        // pruner runs first; summarization only fires when pruning alone is not enough.
        ctx.OnWaterfall<PreStepEvent, List<Llm.Message>, PreStepDecision>("agent/pre-step",
            async (payload, value, next, ct) =>
            {
                await service.CompactIfNeededAsync(payload.Agent, ct).ConfigureAwait(false);
                return await next(value).ConfigureAwait(false);
            });

        // Canonical context-overflow recovery (dsh: agent/request-error).
        ctx.OnWaterfall<RequestErrorEvent, RequestErrorAction?, RequestErrorAction?>("agent/request-error",
            async (payload, value, next, ct) =>
            {
                if (payload.Failure.Code == LlmErrorCodes.ContextWindowExceeded)
                {
                    await service.CompactForOverflowAsync(payload.Agent, ct).ConfigureAwait(false);
                    return RequestErrorAction.Retry();
                }
                if (payload.Failure.Code == LlmErrorCodes.PayloadTooLarge && payload.Attempts < 3
                    && await service.RecoverOversizedRequestAsync(payload.Agent, ct).ConfigureAwait(false))
                {
                    return RequestErrorAction.Retry();
                }
                return await next(value).ConfigureAwait(false);
            });

        return service;
    }

    public CompactionOptions Options
    {
        get => _options;
        set => _options = value;
    }

    /// <summary>Window for this session: the model catalog's context size capped by the global
    /// setting — the catalog states the model's advertised maximum (GLM-5.3 claims 1M), but the
    /// service class may never deliver it usefully (coding-plan prefill ≈500 tok/s → a 1M surface
    /// is half an hour to first token). The setting is the operator's usable-window preference.</summary>
    public long ResolveWindow(Agent.Agent agent)
    {
        var cap = _options.ContextWindowTokens;
        if (agent.Options.Provider is { } provider && agent.Options.Model is { } model)
        {
            var info = _llm.ListModels(provider).FirstOrDefault(m => m.Id == model);
            if (info?.ContextWindowTokens is { } window && window > 0) return Math.Min(window, cap);
        }
        return cap;
    }

    /// <summary>Trigger threshold against this session's resolved window.</summary>
    public long TriggerFor(Agent.Agent agent) => (long)(ResolveWindow(agent) * _options.Threshold);

    /// <summary>Estimated tokens of the next request: header (system + tools) + surface.</summary>
    public long Measure(Agent.Agent agent)
    {
        var assembly = _systemPrompt.Assemble(agent, agent.Session.Header.Cwd);
        var header = TokenEstimator.EstimateHeader(
            string.Join("\n\n", assembly.Sections.Select(s => s.Text)),
            [.. assembly.ToolSchemas]);
        var surface = TokenEstimator.EstimateMessages(agent.Session.DeriveMessages());
        return header + surface;
    }

    public bool ShouldCompact(Agent.Agent agent) => Measure(agent) > TriggerFor(agent);

    private CompactionGate GateFor(Agent.Agent agent)
        => _gates.GetValue(agent, static _ => new CompactionGate());

    /// <summary>True while a prune/summarize operation owns this agent's context.</summary>
    public bool IsCompacting(Agent.Agent agent)
        => _gates.TryGetValue(agent, out var gate) && Volatile.Read(ref gate.Active) > 0;

    /// <summary>
    /// Waits for an in-flight compaction without starting one. The driver calls this before
    /// claiming queued input, so a prompt sent during a manual compaction stays visibly queued
    /// and is not lost if the user cancels that turn.
    /// </summary>
    public async Task WaitForIdleAsync(Agent.Agent agent, CancellationToken ct = default)
    {
        var gate = GateFor(agent);
        await gate.Gate.WaitAsync(ct).ConfigureAwait(false);
        gate.Gate.Release();
    }

    private async Task<T> RunExclusiveAsync<T>(Agent.Agent agent, Func<Task<T>> work, CancellationToken ct)
    {
        var gate = GateFor(agent);
        await gate.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Interlocked.Increment(ref gate.Active);
            try
            {
                return await work().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref gate.Active);
            }
        }
        finally
        {
            gate.Gate.Release();
        }
    }

    /// <summary>
    /// Automatic compaction for one step boundary. Takes the gate even when the threshold is not
    /// crossed: that is what makes a queued turn wait for an already-running manual compaction
    /// instead of measuring (and later sending) the context it is about to shadow.
    /// </summary>
    public async Task<bool> CompactIfNeededAsync(Agent.Agent agent, CancellationToken ct = default)
    {
        var gate = GateFor(agent);
        await gate.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!ShouldCompact(agent)) return false;
            Interlocked.Increment(ref gate.Active);
            try
            {
                await PruneCoreAsync(agent, ct).ConfigureAwait(false);
                if (ShouldCompact(agent))
                    await CompactCoreAsync(agent, keepTokens: null, ct, pruneFirst: false).ConfigureAwait(false);
                return true;
            }
            finally
            {
                Interlocked.Decrement(ref gate.Active);
            }
        }
        finally
        {
            gate.Gate.Release();
        }
    }

    /// <summary>Context-overflow recovery: prune, summarize harder, all under one gate.</summary>
    public async Task CompactForOverflowAsync(Agent.Agent agent, CancellationToken ct = default)
    {
        await RunExclusiveAsync(agent, async () =>
        {
            await PruneCoreAsync(agent, ct).ConfigureAwait(false);
            await CompactCoreAsync(agent, _options.KeepTokens / 2, ct, pruneFirst: false).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Model-free pruning (dsh compaction-tool-result-pruner): old oversized tool results on
    /// the surface are replaced in place by one-line placeholders, each a 1:1 surface
    /// replacement that preserves tool-call pairing and narrative context. Returns the
    /// estimated tokens removed; a durable compaction/prune event records the accounting.
    /// </summary>
    public async Task<long> PruneAsync(Agent.Agent agent, CancellationToken ct = default)
        => await RunExclusiveAsync(agent, () => PruneCoreAsync(agent, ct), ct).ConfigureAwait(false);

    /// <summary>
    /// Model-free guard for providers that cap the number of image parts in one request.
    /// Token pressure does not catch this: 51 small images can sit far below the compaction
    /// threshold and still produce a hard 400. Replace the oldest image blocks with a short
    /// placeholder in place (keeping the transcript and every non-image block), thereby
    /// staying inside the per-request budget on the next step.
    /// </summary>
    public Task<int> EnforceImageBudgetAsync(Agent.Agent agent, CancellationToken ct = default)
        => RunExclusiveAsync(agent, () => Task.FromResult(PruneImagesCore(agent, ct)), ct);

    /// <summary>
    /// Recovery for providers that still reject the request body as too large (413) despite the
    /// proactive image-size budget: prune old tool output and then cut the oldest image bytes
    /// until a retry has meaningfully less payload. Bounded by the caller's attempt count.
    /// </summary>
    public Task<bool> RecoverOversizedRequestAsync(Agent.Agent agent, CancellationToken ct = default)
        => RunExclusiveAsync(agent, async () =>
        {
            var prunedTokens = await PruneCoreAsync(agent, ct).ConfigureAwait(false);
            var prunedImages = PruneImagesForOverflowCore(agent, ct);
            return prunedTokens > 0 || prunedImages > 0;
        }, ct);

    private int PruneImagesCore(Agent.Agent agent, CancellationToken ct)
    {
        // Cheap path for the common case: DeriveMessages is already cached by the surface
        // manager, so checking the budget here avoids walking the durable log on every step.
        var count = 0;
        long bytes = 0;
        foreach (var message in agent.Session.DeriveMessages())
        {
            foreach (var image in message.Content.OfType<ImageBlock>())
            {
                count++;
                bytes += EncodedImageBytes(image);
            }
        }
        var overCount = count > _options.MaxImagesPerRequest;
        var overBytes = bytes > _options.MaxImageBytesPerRequest;
        if (!overCount && !overBytes) return 0;

        var stats = ScanSurfaceImages(agent);
        var targetCount = overCount
            ? Math.Max(0, _options.MaxImagesPerRequest - Math.Max(0, _options.ImagePruneBuffer))
            : _options.MaxImagesPerRequest;
        var targetBytes = overBytes
            ? Math.Max(0, _options.MaxImageBytesPerRequest - Math.Max(0, _options.ImageBytePruneBuffer))
            : _options.MaxImageBytesPerRequest;
        var reason = overCount && overBytes ? "count-and-bytes" : overCount ? "image-count" : "image-bytes";
        return PruneImagesOnSurface(agent, stats, targetCount, targetBytes, reason, ct);
    }

    private int PruneImagesForOverflowCore(Agent.Agent agent, CancellationToken ct)
    {
        var stats = ScanSurfaceImages(agent);
        if (stats.Count == 0) return 0;
        var targetCount = Math.Max(0, stats.Count - 1);
        var cut = Math.Max(4L * 1024 * 1024, stats.Bytes / 4);
        var targetBytes = Math.Max(0, stats.Bytes - cut);
        return PruneImagesOnSurface(agent, stats, targetCount, targetBytes, "payload-too-large", ct);
    }

    private sealed record SurfaceImageMessage(int Position, int Seq, Message Message);
    private sealed record SurfaceImageStats(IReadOnlyList<SurfaceImageMessage> Messages, int Count, long Bytes);

    private SurfaceImageStats ScanSurfaceImages(Agent.Agent agent)
    {
        var session = agent.Session;
        var surface = session.SurfaceSeqs;
        var messages = new List<SurfaceImageMessage>();
        var count = 0;
        long bytes = 0;
        session.WithEvents(events =>
        {
            for (var position = 0; position < surface.Count; position++)
            {
                var seq = surface[position];
                if (seq < 0 || seq >= events.Count) continue;
                var e = events[seq];
                if (e.Type != SessionEventTypes.UserMessage) continue;
                var message = SessionEventRead.MessageOf(e);
                var images = message.Content.OfType<ImageBlock>().ToList();
                if (images.Count == 0) continue;
                messages.Add(new SurfaceImageMessage(position, e.Seq, message));
                count += images.Count;
                foreach (var image in images) bytes += EncodedImageBytes(image);
            }
            return 0;
        });
        return new SurfaceImageStats(messages, count, bytes);
    }

    private long EncodedImageBytes(ImageBlock image)
    {
        var size = _ctx.TryGet<AttachmentService>(AttachmentService.ServiceKey)?.GetMeta(image.AttachmentId)?.Size ?? 0;
        return size <= 0 ? 0 : ((long)size + 2) / 3 * 4; // exact base64 length
    }

    private int PruneImagesOnSurface(
        Agent.Agent agent, SurfaceImageStats stats, int targetCount, long targetBytes, string reason, CancellationToken ct)
    {
        var session = agent.Session;
        var remainingImages = stats.Count;
        long remainingBytes = stats.Bytes;
        var prunedImages = 0;
        long prunedImageBytes = 0;
        var prunedSeqs = new List<int>();

        foreach (var entry in stats.Messages)
        {
            ct.ThrowIfCancellationRequested();
            if (remainingImages <= targetCount && remainingBytes <= targetBytes) break;
            var blocks = new List<ContentBlock>(entry.Message.Content.Count);
            var replaced = 0;
            foreach (var block in entry.Message.Content)
            {
                if (block is ImageBlock image && (remainingImages > targetCount || remainingBytes > targetBytes))
                {
                    var size = EncodedImageBytes(image);
                    remainingImages--;
                    remainingBytes = Math.Max(0, remainingBytes - size);
                    prunedImages++;
                    prunedImageBytes += size;
                    replaced++;
                    blocks.Add(new TextBlock(
                        "[Image omitted from the active context to stay within the provider's request limits "
                        + $"(attachment {image.AttachmentId}, {image.MimeType}). The file remains available — read it again if needed.]"));
                }
                else
                {
                    blocks.Add(block);
                }
            }
            if (replaced == 0) continue;

            // The replacement is bookkeeping, not human input: a plugin source keeps the
            // transcript's original image bubble (or hidden tool note) and avoids a duplicate.
            var replacement = new Message(Ids.NewMessageId(), entry.Message.Role, blocks,
                MessageSource.FromPlugin("compaction", "image-prune"));
            session.Append(SessionEventTypes.UserMessage, replacement, new Session.AppendOptions(
                SourceEventSeqs: [entry.Seq],
                SurfaceOp: new SurfaceOp.Replace(entry.Position, entry.Position)));
            prunedSeqs.Add(entry.Seq);
        }

        if (prunedImages == 0) return 0;
        session.Append(SessionEventTypes.CompactionImagePrune, new
        {
            compactionId = $"imageprune_{Interlocked.Increment(ref _counter)}",
            prunedImages,
            prunedImageBytes,
            prunedSeqs,
            reason,
            maxImagesPerRequest = _options.MaxImagesPerRequest,
            maxImageBytesPerRequest = _options.MaxImageBytesPerRequest,
        });
        return prunedImages;
    }

    private async Task<long> PruneCoreAsync(Agent.Agent agent, CancellationToken ct)
    {
        var session = agent.Session;
        var surface = session.SurfaceSeqs.ToList();
        var keepRecent = Math.Max(4, surface.Count / 4); // the newest quarter stays verbatim
        var pruned = new List<int>();
        long prunedChars = 0;

        foreach (var seq in surface.Take(Math.Max(0, surface.Count - keepRecent)))
        {
            ct.ThrowIfCancellationRequested();
            var @event = session.Events.FirstOrDefault(e => e.Seq == seq);
            if (@event?.Type != SessionEventTypes.ToolResult) continue;
            var message = SessionEventRead.ToolResultOf(@event).Message;
            var block = message.Content.OfType<ToolResultBlock>().FirstOrDefault();
            if (block is null) continue;
            var text = string.Concat(block.Content.OfType<TextBlock>().Select(b => b.Text));
            if (text.Length <= _options.PrunerChars) continue;

            var callName = "tool";
            var callSeq = @event.SourceEventSeqs is { Length: > 0 } sources ? sources[0] : -1;
            var callEvent = session.Events.FirstOrDefault(e => e.Seq == callSeq && e.Type == SessionEventTypes.ToolCall);
            if (callEvent is not null) callName = SessionEventRead.ToolCallOf(callEvent).Name;

            var placeholder = $"[tool output pruned: {text.Length} chars from '{callName}' to reduce context; re-run the tool if you need it]";
            var replacement = Llm.Message.CreateToolResult(block.ToolCallId, [new TextBlock(placeholder)], block.IsError == true);
            var position = surface.IndexOf(seq);
            if (position < 0) continue;
            session.Append(SessionEventTypes.UserMessage, replacement, new Session.AppendOptions(
                SourceEventSeqs: [seq],
                SurfaceOp: new SurfaceOp.Replace(position, position)));
            pruned.Add(seq);
            prunedChars += text.Length;
        }

        if (pruned.Count == 0) return 0;
        var compactionId = $"prune_{Interlocked.Increment(ref _counter)}";
        var prunedTokens = (prunedChars + 3) / 4; // chars/4 heuristic for the removed bulk
        session.Append(SessionEventTypes.CompactionPrune, new
        {
            compactionId,
            prunedChars,
            prunedTokens,
            prunedSeqs = pruned,
        });
        agent.RetainedContextSnapshot = null; // snapshot may reference pruned output
        return prunedTokens;
    }

    /// <summary>
    /// Shadows the old surface behind a durable summary. The summary replaces surface
    /// positions [0..k); the tail stays verbatim. Returns the number of shadowed nodes.
    /// </summary>
    public Task<int> CompactAsync(Agent.Agent agent, long? keepTokens = null, CancellationToken ct = default)
        => RunExclusiveAsync(agent, () => CompactCoreAsync(agent, keepTokens, ct), ct);

    private async Task<int> CompactCoreAsync(Agent.Agent agent, long? keepTokens, CancellationToken ct, bool pruneFirst = true)
    {
        var session = agent.Session;
        if (session.SurfaceSeqs.Count < 3) return 0;

        // Prune oversized tool results first: it is free, shrinks the summary input, and the
        // 1:1 replacements keep the surface length (positions are re-read below).
        if (pruneFirst) await PruneCoreAsync(agent, ct).ConfigureAwait(false);
        // A manual `/compact` is also a recovery path for an already-oversized image budget;
        // trim before choosing the summary boundary so the summarizer request itself stays
        // under the provider's image cap.
        PruneImagesCore(agent, ct);

        var window = ResolveWindow(agent);
        var keep = keepTokens ?? (long)(window * _options.KeepRatio);
        var surface = session.SurfaceSeqs;
        if (surface.Count < 3) return 0;

        var assembly = _systemPrompt.Assemble(agent, session.Header.Cwd);

        // Walk the surface tail-first to find the keep boundary.
        var boundary = surface.Count;
        long kept = 0;
        var crossed = false;
        for (var i = surface.Count - 1; i >= 0; i--)
        {
            var message = ProjectNode(session, surface[i]);
            if (message is null) continue;
            kept += TokenEstimator.EstimateMessage(message);
            if (kept > keep && boundary > i + 1)
            {
                boundary = i + 1;
                crossed = true;
                break;
            }
        }
        if (!crossed && keepTokens.HasValue && surface.Count > 2)
        {
            // Forced compaction (manual /compact, overflow recovery): shadow everything
            // except the most recent node even when the surface is under budget.
            boundary = surface.Count - 1;
        }
        if (boundary <= 1) boundary = 2; // always keep at least one recent node
        if (boundary >= surface.Count) return 0;
        // A boundary that lands between an assistant tool_calls message and its results would
        // shadow the call and keep the results — a history every provider rejects with a 400.
        boundary = AlignBoundaryToToolPairs(session, surface, boundary);
        if (boundary < 2) return 0; // only reachable by keeping a pair whole; nothing worth shadowing

        var shadowSeqs = surface.Take(boundary).ToList();
        var shadowedMessages = shadowSeqs.Select(seq => ProjectNode(session, seq)).Where(m => m is not null).ToList()!;

        var compactionId = $"compact_{Interlocked.Increment(ref _counter)}";
        var turn = CurrentTurn(session);
        session.Append(SessionEventTypes.CompactionStart, new { compactionId, turn });

        var (summary, summaryUsage) = await SummarizeAsync(agent, assembly, shadowedMessages!, ct).ConfigureAwait(false);

        session.Append(SessionEventTypes.CompactionSummary, new
        {
            compactionId,
            summary,
            shadowedRange = new { start = 0, end = boundary - 1 },
            shadowSeqs,
            shadowedTokenCount = shadowedMessages!.Sum(m => TokenEstimator.EstimateMessage(m!)),
            provider = agent.Options.Provider,
            model = agent.Options.Model,
            // The summary call is a separate model request. Keep its usage on this event so a
            // later ledger does not treat compaction as free when the provider metered it.
            usage = summaryUsage,
            usageUnavailable = summaryUsage is null,
        });

        // The surface-replacing summary message: enters model history at the shadowed position.
        var summaryMessage = new Llm.Message(
            Ids.NewMessageId(),
            "user",
            [new TextBlock($"[Context compacted] Summary of the earlier conversation. System bookkeeping, not a user message — do not acknowledge it, and do not say \"Context absorbed\" or \"continuing\". Continue from the summary with no status line.\n\n{summary}")],
            MessageSource.FromPlugin("compaction", "summary"));
        session.Append(SessionEventTypes.UserMessage, summaryMessage, new Session.AppendOptions(
            SourceEventSeqs: [.. shadowSeqs],
            SurfaceOp: new SurfaceOp.Replace(0, boundary - 1)));

        session.Append(SessionEventTypes.CompactionEnd, new { compactionId, turn });
        // Re-arm: the summary may have shadowed the runtime-context snapshot (project
        // instructions); clearing the retained snapshot re-appends a fresh one next pre-step.
        agent.RetainedContextSnapshot = null;
        return shadowSeqs.Count;
    }

    /// <summary>
    /// Manual compaction with a live tail: prune oversized tool output first, then shadow the
    /// older surface while keeping the newest quarter of the *current* surface verbatim. This
    /// is deliberately milder than <c>keepTokens: 0</c> (a single surviving node): the next
    /// turn still sees the recent conversation, and the summary only carries older history.
    /// Works below the automatic threshold because the tail budget is proportional to the
    /// live surface rather than the model window.
    /// </summary>
    public async Task<int> CompactKeepingRecentAsync(Agent.Agent agent, CancellationToken ct = default)
    {
        return await RunExclusiveAsync(agent, async () =>
        {
            if (agent.Session.SurfaceSeqs.Count < 3) return 0;
            await PruneCoreAsync(agent, ct).ConfigureAwait(false);
            var surfaceTokens = TokenEstimator.EstimateMessages(agent.Session.DeriveMessages());
            var keep = Math.Max(1, surfaceTokens / 4);
            return await CompactCoreAsync(agent, keepTokens: keep, ct, pruneFirst: false).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Manual compaction entry point: returns null instead of waiting when another compaction
    /// already owns this agent. That lets <c>/compact</c> answer "already running" immediately,
    /// while a caller that does get the gate awaits the summary and the durable end event.
    /// </summary>
    public async Task<int?> TryCompactKeepingRecentAsync(Agent.Agent agent, CancellationToken ct = default)
    {
        var gate = GateFor(agent);
        if (!gate.Gate.Wait(0)) return null;
        try
        {
            Interlocked.Increment(ref gate.Active);
            try
            {
                if (agent.Session.SurfaceSeqs.Count < 3) return 0;
                await PruneCoreAsync(agent, ct).ConfigureAwait(false);
                var surfaceTokens = TokenEstimator.EstimateMessages(agent.Session.DeriveMessages());
                var keep = Math.Max(1, surfaceTokens / 4);
                return await CompactCoreAsync(agent, keepTokens: keep, ct, pruneFirst: false).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref gate.Active);
            }
        }
        finally
        {
            gate.Gate.Release();
        }
    }

    private static int CurrentTurn(Sessions.Session session)
    {
        var events = session.Events;
        for (var i = events.Count - 1; i >= 0; i--)
        {
            if (events[i].Type == SessionEventTypes.TurnStart) return SessionEventRead.TurnOf(events[i]);
        }
        return 0;
    }

    private static Llm.Message? ProjectNode(Sessions.Session session, int seq)
    {
        var e = session.Events.FirstOrDefault(ev => ev.Seq == seq);
        if (e is null) return null;
        return e.Type switch
        {
            SessionEventTypes.UserMessage => SessionEventRead.MessageOf(e),
            SessionEventTypes.AssistantMessage => SessionEventRead.AssistantMessageOf(e).Message.Content.Count == 0
                ? null
                : SessionEventRead.AssistantMessageOf(e).Message,
            SessionEventTypes.ToolResult => SessionEventRead.ToolResultOf(e).Message,
            _ => null,
        };
    }

    /// <summary>
    /// Retreats the keep-boundary so a tool-call/result pair is never split: when the first
    /// retained node is a tool result, the assistant message that owns the call is retained too.
    /// Shadowing both would also be valid, but keeping the pair preserves the live detail the
    /// model is still working from. Strictly decreasing, so the walk terminates.
    /// </summary>
    private static int AlignBoundaryToToolPairs(Core.Sessions.Session session, IReadOnlyList<int> surface, int boundary)
    {
        while (boundary > 0 && boundary < surface.Count)
        {
            var first = ProjectNode(session, surface[boundary]);
            if (first is null) break;
            var wanted = first.Content.OfType<Llm.ToolResultBlock>()
                .Select(block => block.ToolCallId)
                .ToHashSet(StringComparer.Ordinal);
            if (wanted.Count == 0) break;

            var owner = -1;
            for (var i = boundary - 1; i >= 0; i--)
            {
                var candidate = ProjectNode(session, surface[i]);
                if (candidate is null) continue;
                if (candidate.Content.OfType<Llm.ToolCallBlock>().Any(call => wanted.Contains(call.Id)))
                {
                    owner = i;
                    break;
                }
                if (candidate.Role == "assistant") break; // a different assistant step: the owner is already gone
            }
            if (owner < 0 || owner >= boundary) break;
            boundary = owner;
        }
        return boundary;
    }

    /// <summary>
    /// Summarizes the pruned shadowed messages by replaying the conversation's own system
    /// prompt, tool schemas, and message order verbatim (dsh: reuse the provider's warm KV
    /// cache), with the summarization instruction appended as the final user message.
    /// </summary>
    private async Task<(string Summary, Llm.TokenUsage? Usage)> SummarizeAsync(Agent.Agent agent, PromptAssembly assembly, IReadOnlyList<Llm.Message> shadowed, CancellationToken ct)
    {
        var portfolio = RouteForCompaction?.Invoke(agent);
        var compactionProvider = !string.IsNullOrWhiteSpace(portfolio?.Provider) ? portfolio.Value.Provider : agent.Options.Provider;
        var compactionModel = !string.IsNullOrWhiteSpace(portfolio?.Model) ? portfolio.Value.Model : agent.Options.Model;
        var request = new GenerateOptions
        {
            Provider = compactionProvider ?? throw new LlmException(LlmErrorCodes.NoAdapter, "no provider configured for compaction"),
            Model = compactionModel ?? throw new LlmException(LlmErrorCodes.NoAdapter, "no model configured for compaction"),
            Purpose = "compaction",
            ReasoningEffort = !string.IsNullOrWhiteSpace(portfolio?.Provider) ? portfolio.Value.ReasoningEffort : null,
            MaxTokens = _options.SummaryMaxTokens,
            System = SystemPromptService.RenderPrompt(assembly),
            Tools = assembly.ToolSchemas,
            Messages = [.. Llm.MessagePairing.Repair(shadowed), Llm.Message.CreateUserText("""
                Summarize the conversation above so work can continue without it. Capture:
                the user's goal and constraints; what is done, in progress, and not started;
                decisions and the reasons behind them; files touched with their paths;
                commands and tools run with their outcomes; exact errors, identifiers, test
                names, and unresolved details that matter; open problems; and the
                immediate next steps. Keep anything a successor needs to act immediately;
                do not invent anything absent from the conversation. Be concrete and terse;
                plain text only.
                """)],
        };
        var assembler = new BlockAssembler();
        await foreach (var chunk in _llm.Stream(request, ct).ConfigureAwait(false))
        {
            assembler.Push(chunk);
        }
        var text = string.Join("\n", assembler.Blocks().OfType<TextBlock>().Select(b => b.Text)).Trim();
        if (text.Length == 0) text = "(compaction produced no summary; earlier context was dropped)";
        return (text, assembler.Usage);
    }
}
