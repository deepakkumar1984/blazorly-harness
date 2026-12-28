using System.Text.Json;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Instructions;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Tools;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class SessionEndpoints
{
    internal sealed record SlashCommandDescriptor(string Name, string Args, string Description);

    internal static readonly SlashCommandDescriptor[] SlashCommands =
    [
        new("/permission", "<read-only|workspace-write|full-access>", "switch sandbox preset"),
        new("/model", "<provider/model>", "switch the model route"),
        new("/effort", "<off|low|high|max>", "set reasoning effort"),
        new("/title", "<text>", "rename this session"),
        new("/plan", "", "toggle plan mode (restricts mutations until approved)"),
        new("/goal", "<objective>", "set a persistent goal"),
        new("/compact", "", "summarize older context, keep the recent tail"),
        new("/review", "[focus]", "review the work done in this session (read-only)"),
        new("/security-audit", "[scope]", "run a full read-only security audit"),
        new("/mcp", "[enable|disable|restart <name>]", "show MCP server status or toggle a server"),
        new("/help", "", "list commands"),
    ];

    public static void MapSessionEndpoints(this WebApplication app)
    {
        // Preserved verbatim for desktop/CLI/automation compatibility.
        app.MapGet("/api/session.list", async (SessionFacade facade) =>
            JsonSerializer.Serialize(new
            {
                sessions = (await facade.ListPersistedAsync()).Select(h => new { h.Id, h.CreatedAt, h.Cwd, h.ParentSession }).ToList(),
            }));

        // Rich sidebar summary list (top-level chats by default; optional workspace filter & child inclusion).
        app.MapGet("/api/session.summaries", async (string? workspaceId, bool? includeChildren, SessionFacade facade) =>
        {
            var wantChildren = includeChildren ?? false;
            var items = new List<object>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var session in facade.LiveSessions())
            {
                seen.Add(session.Id);
                if (!wantChildren && session.Header.ParentSession is not null) continue;
                var ws = facade.WorkspaceOf(session);
                var wsId = ws?.Id ?? ApiHelpers.UnfiledWorkspaceId;
                if (!string.IsNullOrWhiteSpace(workspaceId) && !string.Equals(wsId, workspaceId.Trim(), StringComparison.Ordinal))
                    continue;
                var agent = facade.Harness.Agents.Get(session.Id);
                var updatedAt = session.Seq > 0
                    ? session.ReadEvents(session.Seq - 1, 1).FirstOrDefault()?.Time ?? session.Header.CreatedAt
                    : session.Header.CreatedAt;
                items.Add(new
                {
                    id = session.Id,
                    title = SessionFacade.DeriveTitle(session),
                    createdAt = session.Header.CreatedAt,
                    updatedAt,
                    cwd = session.Header.Cwd,
                    workspaceId = wsId,
                    workspaceName = ws?.Name,
                    parentSession = session.Header.ParentSession,
                    running = agent?.Status == AgentStatus.Running,
                    status = agent?.Status ?? AgentStatus.Idle,
                    archived = facade.IsArchived(session.Id),
                    eventCount = session.Seq,
                });
            }

            // Cold sessions: show their rows from persistence metadata without opening
            // (and retaining) every session's complete event log at boot.
            var coldIds = (await facade.ListPersistedAsync())
                .Select(header => header.Id)
                .ToHashSet(StringComparer.Ordinal);
            coldIds.ExceptWith(seen);
            if (coldIds.Count == 0) return Results.Json(new { sessions = items });
            foreach (var row in await facade.ListPersistedSummariesAsync())
            {
                if (!coldIds.Contains(row.Id)) continue;
                if (!wantChildren && row.ParentSession is not null) continue;
                var ws = facade.WorkspaceOfCwd(row.Cwd);
                var wsId = ws?.Id ?? ApiHelpers.UnfiledWorkspaceId;
                if (!string.IsNullOrWhiteSpace(workspaceId) && !string.Equals(wsId, workspaceId.Trim(), StringComparison.Ordinal))
                    continue;
                items.Add(new
                {
                    id = row.Id,
                    title = row.Title,
                    createdAt = row.CreatedAt,
                    updatedAt = row.UpdatedAt,
                    cwd = row.Cwd,
                    workspaceId = wsId,
                    workspaceName = ws?.Name,
                    parentSession = row.ParentSession,
                    running = false,
                    status = "idle",
                    archived = facade.IsArchived(row.Id),
                    eventCount = row.EventCount,
                });
            }
            return Results.Json(new { sessions = items });
        });

        app.MapPost("/api/session.create", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CreateSessionRequest>(http, optional: true);
            if (error is not null) return error;
            try
            {
                var session = facade.CreateSession(string.IsNullOrWhiteSpace(body?.WorkspaceId) ? null : body.WorkspaceId.Trim());
                var ws = facade.WorkspaceOf(session);
                return Results.Json(new
                {
                    id = session.Id,
                    workspaceId = ws?.Id ?? ApiHelpers.UnfiledWorkspaceId,
                    cwd = session.Header.Cwd,
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/session.prompt", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PromptRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Content))
                return Results.BadRequest(new { error = "sessionId and content are required" });
            try
            {
                await facade.PromptAsync(body.SessionId, body.Content, string.IsNullOrWhiteSpace(body.Mode) ? "queue" : body.Mode, body.AttachmentIds);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.cancel", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PromptRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                facade.Cancel(body.SessionId);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.delete", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<SessionIdRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var deleteError = await facade.DeleteSession(body.SessionId);
                if (deleteError is not null) return Results.Conflict(new { error = deleteError });
                cache.Evict(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/session.history", async (string id, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var session = await facade.OpenSessionAsync(id);
                return Results.Json(new
                {
                    id = session.Id,
                    seq = session.Seq,
                    events = session.Events.Select(e => new
                    {
                        e.Type,
                        e.Seq,
                        e.Time,
                        data = e.Data,
                    }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        // Folded UI state for a session: transcript window, route, sandbox, todos, delegations,
        // context meter, active goal, inbox queue, pending interactions, and stats.
        app.MapGet("/api/session.snapshot", async (
            string id,
            int? take,
            SessionFacade facade,
            ConversationAssembler assembler,
            SessionSnapshotCache cache,
            UiInteractions interactions) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var session = await facade.OpenSessionAsync(id);
                var agent = facade.EnsureAgent(session);
                var windowSize = Math.Clamp(take ?? 200, 1, 50_000);
                var snapshot = cache.Snapshot(assembler, session, agent, windowSize);
                var nodes = snapshot.Nodes.TakeLast(windowSize).ToList();
                var hiddenCount = Math.Max(0, snapshot.TotalNodes - nodes.Count);

                var ws = facade.WorkspaceOf(session);
                var effectiveSandbox = facade.Harness.Sandbox.ResolveMode(snapshot.SandboxMode);
                var sandboxDegraded = snapshot.SandboxMode is null
                    && !SandboxPolicy.ConfinementSupported
                    && facade.Harness.Sandbox.ResolveProcessMode(null) == SandboxPolicy.DangerFullAccess
                    && effectiveSandbox != SandboxPolicy.DangerFullAccess;

                var provider = agent.Options.Provider ?? "";
                var modelId = agent.Options.Model ?? "";
                var runtimeModels = provider.Length > 0 ? facade.Harness.RuntimeModels(provider) : [];
                var modelInfo = runtimeModels.FirstOrDefault(m => m.Id == modelId);
                var hasModelRoute = provider.Length > 0
                    && modelId.Length > 0
                    && facade.Harness.Llm.ListProviders().Contains(provider, StringComparer.Ordinal);

                var activeGoal = facade.Harness.Context.TryGet<GoalService>("goals") is not null
                    ? GoalService.Active(session)
                    : null;

                var latestTurnEnd = session.LatestTurnEndSeq();
                var canFork = agent.Status != AgentStatus.Running && latestTurnEnd is not null;
                var pending = interactions.Pending
                    .Where(p => p.SessionId == session.Id)
                    .Select(ApiHelpers.ToInteractionDto)
                    .ToList();

                var stats = facade.Harness.Projections.Stats(session);

                return Results.Json(new
                {
                    id = session.Id,
                    title = snapshot.Title is { Length: > 0 } t ? t : SessionFacade.DeriveTitle(session),
                    createdAt = session.Header.CreatedAt,
                    cwd = session.Header.Cwd,
                    parentSession = session.Header.ParentSession,
                    workspaceId = ws?.Id ?? ApiHelpers.UnfiledWorkspaceId,
                    workspaceName = ws?.Name ?? "Unfiled",
                    archived = facade.IsArchived(session.Id),
                    status = snapshot.Status,
                    running = agent.Status == AgentStatus.Running,
                    compacting = facade.Harness.Compaction?.IsCompacting(agent) == true,
                    lastSeq = snapshot.LastSeq,
                    totalNodes = snapshot.TotalNodes,
                    hiddenCount,
                    hasMoreNodes = hiddenCount > 0,
                    nodes,
                    todos = snapshot.Todos,
                    delegations = snapshot.Delegations,
                    planMode = snapshot.PlanMode,
                    sandboxMode = snapshot.SandboxMode,
                    effectiveSandboxMode = effectiveSandbox,
                    sandboxDegraded,
                    confinementSupported = SandboxPolicy.ConfinementSupported,
                    context = snapshot.Context,
                    speed = snapshot.Speed,
                    activeGoal = activeGoal is null ? null : new
                    {
                        activeGoal.Objective,
                        activeGoal.RoundsStarted,
                        activeGoal.MaxRounds,
                    },
                    route = new
                    {
                        provider,
                        model = modelId,
                        modelName = modelInfo?.Name ?? modelId,
                        reasoningEffort = agent.Options.ReasoningEffort,
                        defaultReasoningEffort = modelInfo?.EffectiveDefaultEffort,
                        supportedEfforts = modelInfo?.EffectiveReasoningEfforts ?? [],
                        maxTokens = agent.Options.MaxTokens,
                        modelContextWindowTokens = modelInfo?.ContextWindowTokens,
                        configuredContextWindowTokens = facade.Harness.Settings.ContextWindowTokens,
                        hasModelRoute,
                    },
                    queue = new
                    {
                        nextTurn = agent.Inbox.NextTurn.Select(MapQueueItem).ToList(),
                        nextStep = agent.Inbox.NextStep.Select(MapQueueItem).ToList(),
                    },
                    pendingInteractions = pending,
                    canFork,
                    latestTurnEndSeq = latestTurnEnd,
                    stats,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/session.trajectory", async (string id, string? mode, int? page, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var session = await facade.OpenSessionAsync(id);
                if (string.Equals(mode, "raw", StringComparison.OrdinalIgnoreCase))
                {
                    var pageIndex = Math.Max(0, page ?? 0);
                    var reader = new RawTrajectoryPage();
                    var rows = reader.Read(session, pageIndex);
                    var totalPages = session.Seq == 0 ? 1 : (session.Seq + RawTrajectoryPage.PageSize - 1) / RawTrajectoryPage.PageSize;
                    return Results.Json(new
                    {
                        id = session.Id,
                        mode = "raw",
                        page = pageIndex,
                        pageSize = RawTrajectoryPage.PageSize,
                        totalEvents = session.Seq,
                        totalPages,
                        rows,
                    });
                }

                var model = TrajectoryBuilder.Build(session.Events);
                return Results.Json(new
                {
                    id = session.Id,
                    mode = "structured",
                    totalEvents = session.Seq,
                    preamble = model.Preamble,
                    turns = model.Turns,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/session.stats", async (string id, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var session = await facade.OpenSessionAsync(id);
                var agent = facade.EnsureAgent(session);
                var stats = facade.Harness.Projections.Stats(session);
                var context = facade.Harness.Meter?.Measure(agent);
                return Results.Json(new { id = session.Id, stats, context });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/session.commands", (string? sessionId, HarnessBootstrapper harness) =>
        {
            var commands = SlashCommands.ToList();
            if (harness.Context.TryGet<SkillsService>("skills") is { } skills)
            {
                var workspaceRoot = sessionId is not null ? harness.Sessions.Get(sessionId)?.Header.Cwd : null;
                commands.AddRange(skills.List(workspaceRoot)
                    .Where(skill => !SlashCommands.Any(command =>
                        string.Equals(command.Name, "/" + skill.Name, StringComparison.OrdinalIgnoreCase)))
                    .Select(skill => new SlashCommandDescriptor(
                        "/" + skill.Name, "<request>", skill.Description)));
            }
            return Results.Json(new { commands });
        });

        app.MapGet("/api/session.projection", async (string sessionId, string name, HarnessBootstrapper harness) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "sessionId and name are required" });
            try
            {
                var (value, throughEvents) = await harness.Projections.ProjectAsync(sessionId, name);
                return Results.Json(new { sessionId, name, throughEvents, value });
            }
            catch (HarnessException ex) when (ex.Code is "SESSION_NOT_FOUND" or "UNKNOWN_PROJECTION")
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapGet("/api/session.export", async (string id, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var session = await facade.OpenSessionAsync(id);
                var zip = SessionExport.BuildZip(session.Header, session.Events);
                return Results.File(zip, "application/zip", $"{session.Id}.zip");
            }
            catch (HarnessException ex) when (ex.Code is "SESSION_NOT_FOUND" or "NO_PERSISTENCE")
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapPost("/api/session.fork", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ForkRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var child = facade.Fork(body.SessionId, body.AtSeq);
                await facade.FlushAsync(child.Id);
                return Results.Json(new { id = child.Id });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.setModel", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<SetModelRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var agent = facade.EnsureAgent(session);
                var provider = !string.IsNullOrWhiteSpace(body.Provider) ? body.Provider.Trim() : (agent.Options.Provider ?? "");
                var model = !string.IsNullOrWhiteSpace(body.Model) ? body.Model.Trim() : (agent.Options.Model ?? "");
                if (provider.Length == 0 || model.Length == 0)
                    return Results.BadRequest(new { error = "provider and model are required" });

                var models = facade.Harness.RuntimeModels(provider);
                var modelInfo = models.FirstOrDefault(m => m.Id == model);
                string? requestedEffort;
                if (body.ReasoningEffort is null)
                {
                    // Effort omitted: keep existing effort only if valid for the target model.
                    requestedEffort = agent.Options.ReasoningEffort is { Length: > 0 } current
                        && (modelInfo is null || modelInfo.EffectiveReasoningEfforts.Contains(current, StringComparer.Ordinal))
                        ? current
                        : null;
                }
                else
                {
                    var trimmed = body.ReasoningEffort.Trim().ToLowerInvariant();
                    requestedEffort = trimmed is "" or "default" or "reset" ? null : trimmed;
                }

                if (requestedEffort is not null && modelInfo is not null
                    && !modelInfo.EffectiveReasoningEfforts.Contains(requestedEffort, StringComparer.Ordinal))
                {
                    return Results.BadRequest(new
                    {
                        error = $"unknown reasoning effort '{requestedEffort}' for {model}; allowed: {string.Join(", ", modelInfo.EffectiveReasoningEfforts)}",
                    });
                }

                var maxTokens = HarnessBootstrapper.ResolveMaxOutputTokens(facade.Harness.Settings, models, model);
                agent.Options = agent.Options with
                {
                    Provider = provider,
                    Model = model,
                    ReasoningEffort = requestedEffort,
                    MaxTokens = maxTokens,
                };
                facade.RecordSessionRoute(session, agent.Options, "user");
                await facade.FlushAsync(session.Id);
                if (body.ReasoningEffort is not null)
                    facade.Harness.RememberReasoningEffort(requestedEffort);
                cache.InvalidateContext(session.Id);
                return Results.Json(new
                {
                    ok = true,
                    provider,
                    model,
                    reasoningEffort = requestedEffort,
                    maxTokens,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.setSandbox", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<SetSandboxRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Mode))
                return Results.BadRequest(new { error = "sessionId and mode are required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                facade.SetSessionSandboxMode(body.SessionId, body.Mode.Trim());
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true, mode = SandboxPolicy.Normalize(body.Mode.Trim()) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.docs-preview", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DocsRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                var preview = facade.PreviewSessionDocs(body.SessionId, Math.Clamp(body.Depth ?? DocsInitService.DefaultDepth, 0, 5));
                return Results.Json(new
                {
                    root = preview.Root,
                    files = preview.Files.Select(f => new { path = f.RelativePath, chars = f.Content.Length, exists = f.Exists, changed = f.Changed }),
                    stale = preview.StaleReferences.Select(s => new { doc = s.DocPath, line = s.Line, reference = s.Reference }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.docs-apply", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DocsRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                var result = facade.ApplySessionDocs(body.SessionId, Math.Clamp(body.Depth ?? DocsInitService.DefaultDepth, 0, 5), body.Force ?? false);
                return Results.Json(new
                {
                    root = result.Root,
                    written = result.Written,
                    unchanged = result.Unchanged,
                    stale = result.StaleReferences.Select(s => new { doc = s.DocPath, line = s.Line, reference = s.Reference }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.docs-generate", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GenerateDocsRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var agent = facade.EnsureAgent(session);
                var provider = !string.IsNullOrWhiteSpace(body.Provider) ? body.Provider.Trim() : agent.Options.Provider;
                var model = !string.IsNullOrWhiteSpace(body.Model) ? body.Model.Trim() : agent.Options.Model;
                var effort = body.ReasoningEffort ?? agent.Options.ReasoningEffort;
                if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(model))
                    return Results.BadRequest(new { error = "pick a provider and model first — drafting is AI-generated" });
                var depth = Math.Clamp(body.Depth ?? DocsInitService.DefaultDepth, 0, 5);
                var result = await facade.GenerateSessionDocsAsync(body.SessionId, depth, provider, model, effort, http.RequestAborted);
                return Results.Json(new
                {
                    root = result.Root,
                    model = result.Model,
                    written = result.Written,
                    unchanged = result.Unchanged,
                    unresolved = result.Unresolved.Select(u => new { doc = u.DocPath, line = u.Line, reference = u.Reference }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.todos.clear", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ClearTodosRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                var cleared = facade.ClearTodos(body.SessionId, body.Mode);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true, cleared });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.delegations.dismiss", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DismissDelegationRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.ChildSessionId))
                return Results.BadRequest(new { error = "sessionId and childSessionId are required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                facade.DismissDelegation(body.SessionId, body.ChildSessionId);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.delegations.clear", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ClearDelegationsRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                var dismissed = string.Equals(body.Mode, "all", StringComparison.OrdinalIgnoreCase)
                    ? facade.ClearAllDelegations(body.SessionId)
                    : facade.ClearSettledDelegations(body.SessionId);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true, dismissed });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.queue.remove", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<QueueItemRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.MessageId))
                return Results.BadRequest(new { error = "sessionId and messageId are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var agent = facade.EnsureAgent(session);
                var message = FindQueuedMessage(agent, body.MessageId);
                if (message is null) return Results.NotFound(new { error = $"queued message '{body.MessageId}' was not found" });
                agent.Inbox.Remove(message);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.queue.steer", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<QueueItemRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.MessageId))
                return Results.BadRequest(new { error = "sessionId and messageId are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var agent = facade.EnsureAgent(session);
                var message = agent.Inbox.NextTurn.FirstOrDefault(m => m.Id == body.MessageId);
                if (message is null) return Results.NotFound(new { error = $"queued next-turn message '{body.MessageId}' was not found" });
                agent.Inbox.PromoteToNextStep(message);
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.queue.edit", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<QueueEditRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)
                || string.IsNullOrWhiteSpace(body.MessageId) || string.IsNullOrWhiteSpace(body.Content))
                return Results.BadRequest(new { error = "sessionId, messageId, and content are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var agent = facade.EnsureAgent(session);
                var message = FindQueuedMessage(agent, body.MessageId);
                if (message is null) return Results.NotFound(new { error = $"queued message '{body.MessageId}' was not found" });
                agent.Inbox.Replace(message, body.Content.Trim());
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/interaction.pending", (string? sessionId, UiInteractions ui) =>
        {
            var items = ui.Pending
                .Where(p => string.IsNullOrWhiteSpace(sessionId) || p.SessionId == sessionId)
                .Select(ApiHelpers.ToInteractionDto)
                .ToList();
            return Results.Json(new { interactions = items });
        });

        app.MapPost("/api/interaction.answer", async (HttpContext http, UiInteractions ui) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<AnswerRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id)) return Results.BadRequest(new { error = "id is required" });
            var ok = ui.TryAnswer(body.Id, body.Answer ?? "");
            return Results.Json(new { ok });
        });

        app.MapPost("/api/session.rename", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PromptRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                facade.RenameSession(body.SessionId, body.Content ?? "");
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/session.archive", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ArchiveRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            facade.Archive(body.SessionId, body.Archived);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/session.command", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PromptRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Content))
                return Results.BadRequest(new { error = "sessionId and content are required" });
            try
            {
                await facade.OpenSessionAsync(body.SessionId);
                var outcome = await facade.TryCommandAsync(body.SessionId, body.Content);
                if (outcome is null) return Results.BadRequest(new { error = "not a command" });
                await facade.FlushAsync(body.SessionId);
                return Results.Json(new { outcome.Name, outcome.Ok, outcome.Text });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/session.search", (string q, SessionFacade facade) =>
            Results.Json(new { hits = facade.Search(q).Select(h => new { h.SessionId, h.Title, h.Kind, h.Snippet }) }));

        app.MapGet("/api/session.files", (string sessionId, string? q, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            var files = facade.FileCandidates(sessionId, q);
            return Results.Json(new { files = files.Select(f => new { f.Path, isDir = f.IsDir, f.Size }) });
        });

        app.MapPost("/api/session.uploadFile", async (HttpContext http, SessionFacade facade) =>
        {
            var form = await http.Request.ReadFormAsync();
            var sessionId = form["sessionId"].FirstOrDefault();
            var file = form.Files.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(sessionId) || file is null)
                return Results.BadRequest(new { error = "sessionId and one file are required" });
            const long maxBytes = 32 * 1024 * 1024;
            if (file.Length > maxBytes)
                return Results.BadRequest(new { error = $"file exceeds {maxBytes / (1024 * 1024)} MB cap" });
            var mime = file.ContentType;
            if (string.IsNullOrWhiteSpace(mime))
                mime = GuessMime(file.FileName);
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            var result = await facade.UploadFileAsync(sessionId, ms.ToArray(), mime, file.FileName);
            return Results.Json(new
            {
                result.Id,
                result.FileName,
                result.MimeType,
                result.Kind,
                textIncluded = result.TextContent is { Length: > 0 },
            });
        }).DisableAntiforgery();

        app.MapGet("/api/session.attachment", async (string id, HttpContext http, HarnessBootstrapper harness) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var content = await harness.Attachments.ReadAsync(id, http.RequestAborted);
                if (content is null) return Results.NotFound(new { error = $"attachment '{id}' was not found" });
                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                return Results.File(content.Data, content.MimeType);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        // Markdown responses routinely reference workspace files relatively (for example a
        // screenshot at docs/evidence/shot.png). The chat page lives at /session/<id>, so the
        // browser would otherwise resolve those paths against the page URL and get the SPA
        // instead of the image. Serve images from the session's own workspace here.
        app.MapGet("/api/session.file", async (string? sessionId, string? path, HttpContext http, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(path))
                return Results.BadRequest(new { error = "sessionId and path are required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                var root = session.Header.Cwd;
                if (string.IsNullOrWhiteSpace(root))
                    root = facade.WorkspaceOf(session)?.Root;
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                    return Results.NotFound(new { error = "This session has no workspace folder." });

                var full = WorkspaceFiles.Resolve(root, path);
                if (!File.Exists(full))
                    return Results.NotFound(new { error = "File not found." });
                var mime = GuessMime(full);
                if (!mime.StartsWith("image/", StringComparison.Ordinal))
                    return Results.Json(
                        new { error = "Only image files can be displayed inline." },
                        statusCode: StatusCodes.Status415UnsupportedMediaType);
                const long maxImageBytes = 64L * 1024 * 1024;
                if (new FileInfo(full).Length > maxImageBytes)
                    return Results.Json(
                        new { error = "Image exceeds the 64 MB display limit." },
                        statusCode: StatusCodes.Status413PayloadTooLarge);

                http.Response.Headers["X-Content-Type-Options"] = "nosniff";
                http.Response.Headers["Cache-Control"] = "private, no-cache";
                return Results.File(full, mime);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    private static Llm.Message? FindQueuedMessage(Agent agent, string messageId)
        => agent.Inbox.NextTurn.FirstOrDefault(m => m.Id == messageId)
            ?? agent.Inbox.NextStep.FirstOrDefault(m => m.Id == messageId);

    private static object MapQueueItem(Llm.Message m) => new
    {
        id = m.Id,
        text = m.FlattenText(),
        source = m.Source.Kind,
        fold = m.Source.Fold,
        foldCount = m.Source.FoldCount,
        editable = m.Source.Fold is null,
    };

    private static string GuessMime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        _ => "application/octet-stream",
    };

    public sealed record CreateSessionRequest(string? WorkspaceId);
    public sealed record SessionIdRequest(string? SessionId);
    public sealed record SetModelRequest(string? SessionId, string? Provider, string? Model, string? ReasoningEffort);
    public sealed record SetSandboxRequest(string? SessionId, string? Mode);
    public sealed record GenerateDocsRequest(string? SessionId, int? Depth, string? Provider, string? Model, string? ReasoningEffort);
    public sealed record ClearTodosRequest(string? SessionId, string? Mode = null);
    public sealed record DismissDelegationRequest(string? SessionId, string? ChildSessionId);
    public sealed record ClearDelegationsRequest(string? SessionId, string? Mode);
    public sealed record QueueItemRequest(string? SessionId, string? MessageId);
    public sealed record QueueEditRequest(string? SessionId, string? MessageId, string? Content);
}
