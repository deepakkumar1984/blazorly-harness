using Blazorly.Harness.Core.Mcp;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class McpEndpoints
{
    public static void MapMcpEndpoints(this WebApplication app)
    {
        app.MapGet("/api/mcp.list", async (HttpContext http, string? projectRoot, SessionFacade facade) =>
            await BuildPayloadAsync(facade, projectRoot, http.RequestAborted));

        app.MapPost("/api/mcp.save", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpSaveRequest>(http);
            if (error is not null) return error;
            if (body?.Server is null) return Results.BadRequest(new { error = "server is required." });

            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var mcp = facade.Harness.Mcp;
                if (mcp is not null)
                {
                    var status = await mcp.UpsertAsync(body.Server, scope, projectRoot, body.PreviousName, http.RequestAborted);
                    cache.InvalidateContext();
                    return Results.Json(new { ok = true, server = status, snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted) });
                }
                var store = StoreFor(scope, projectRoot, facade.Harness.DataDirectory);
                var saved = store.Upsert(body.Server, body.PreviousName);
                cache.InvalidateContext();
                return Results.Json(new { ok = true, server = saved.Name, snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.remove", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpServerActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "name is required." });
            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var removed = facade.Harness.Mcp is { } mcp
                    ? await mcp.RemoveAsync(body.Name.Trim(), scope, projectRoot, http.RequestAborted)
                    : StoreFor(scope, projectRoot, facade.Harness.DataDirectory).Remove(body.Name.Trim());
                cache.InvalidateContext();
                return Results.Json(new { ok = true, removed, snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.enable", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpEnableRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "name is required." });
            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var ok = facade.Harness.Mcp is { } mcp
                    ? await mcp.SetEnabledAsync(body.Name.Trim(), body.Enabled, scope, projectRoot, http.RequestAborted)
                    : StoreFor(scope, projectRoot, facade.Harness.DataDirectory).SetEnabled(body.Name.Trim(), body.Enabled);
                if (!ok) return Results.NotFound(new { error = $"MCP server '{body.Name}' not found in {scope} scope." });
                cache.InvalidateContext();
                return Results.Json(new { ok = true, snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.restart", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpServerActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "name is required." });
            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var ok = facade.Harness.Mcp is { } mcp
                    ? await mcp.RestartAsync(body.Name.Trim(), scope, projectRoot, http.RequestAborted)
                    : false;
                cache.InvalidateContext();
                return Results.Json(new { ok, snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.test", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpTestRequest>(http);
            if (error is not null) return error;
            if (body?.Server is null) return Results.BadRequest(new { error = "server is required." });
            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var store = StoreFor(scope, projectRoot, facade.Harness.DataDirectory);
                var merged = store.MergeForPreview(body.Server, body.PreviousName);
                if (merged.Transport != "stdio" && merged.AuthType == "oauth" && body.AllowOAuth != true)
                    return Results.Json(new McpProbeResult(false, "This server uses OAuth. Click Save & Sign in to authorize it in your browser.", [], NeedsOAuth: true));

                var probe = facade.Harness.Mcp is { } mcp
                    ? await mcp.ProbeAsync(merged, body.AllowOAuth == true, http.RequestAborted, scope, projectRoot)
                    : McpProbeResult.Fail("MCP client service is unavailable.");
                return Results.Json(new
                {
                    ok = probe.Ok,
                    error = probe.Error,
                    needsOAuth = probe.NeedsOAuth,
                    tools = probe.Tools.Select(t => new { name = t.Name, description = t.Description }),
                    pendingOAuth = facade.Harness.Mcp?.PendingOAuthPrompts ?? [],
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.signin", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpServerActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "name is required." });
            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var store = StoreFor(scope, projectRoot, facade.Harness.DataDirectory);
                var cfg = store.Load().FirstOrDefault(c => string.Equals(c.Name, body.Name.Trim(), StringComparison.Ordinal));
                if (cfg is null) return Results.NotFound(new { error = $"MCP server '{body.Name}' was not found in {scope} scope." });
                if (facade.Harness.Mcp is not { } mcp) return Results.BadRequest(new { error = "MCP service is unavailable." });

                var signInCfg = cfg.Clone();
                signInCfg.AuthType = "oauth";
                // Keep the probe in the server's real scope so the tokens land under the same
                // cache key the persistent connection uses (project-scoped sign-in previously
                // cached under "global" and could never reconnect).
                var probe = await mcp.ProbeAsync(signInCfg, allowOAuth: true, http.RequestAborted, scope, projectRoot);
                if (probe.Ok)
                    await mcp.RestartAsync(body.Name.Trim(), scope, projectRoot, http.RequestAborted);

                return Results.Json(new
                {
                    ok = probe.Ok,
                    error = probe.Error,
                    tools = probe.Tools.Select(t => new { name = t.Name, description = t.Description }),
                    pendingOAuth = mcp.PendingOAuthPrompts,
                    snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.import", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpImportRequest>(http);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(body?.Json)) return Results.BadRequest(new { error = "json is required." });
            try
            {
                var (scope, projectRoot) = ResolveScope(body.Scope, body.ProjectRoot, facade, requireProjectExists: false);
                var parsed = McpConfigStore.ParseJsonList(body.Json).ToList();
                var mcp = facade.Harness.Mcp;
                foreach (var cfg in parsed)
                {
                    if (mcp is not null)
                        await mcp.UpsertAsync(cfg, scope, projectRoot, null, http.RequestAborted);
                    else
                        StoreFor(scope, projectRoot, facade.Harness.DataDirectory).Upsert(cfg);
                }
                cache.InvalidateContext();
                return Results.Json(new { ok = true, imported = parsed.Count, names = parsed.Select(p => p.Name), snapshot = await BuildPayloadAsync(facade, projectRoot, http.RequestAborted) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mcp.global", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<McpGlobalRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "enabled is required." });
            var harness = facade.Harness;
            harness.Settings.EnableMcp = body.Enabled;
            harness.SaveSettings();
            if (harness.Mcp is { } mcp) await mcp.SetGlobalEnabledAsync(body.Enabled, http.RequestAborted);
            harness.WorkspaceAgents?.RefreshAll();
            cache.InvalidateContext();
            return Results.Json(new { ok = true, enableMcp = harness.Settings.EnableMcp, snapshot = await BuildPayloadAsync(facade, null, http.RequestAborted) });
        });

        app.MapGet("/api/mcp.oauth", (HarnessBootstrapper harness) => Results.Json(new
        {
            pending = harness.Mcp?.PendingOAuthPrompts ?? (IReadOnlyList<McpPendingOAuth>)[],
        }));

        app.MapPost("/api/mcp.oauth.input", (OAuthInputRequest body, HarnessBootstrapper harness) =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Server) || string.IsNullOrWhiteSpace(body.Input))
                return Results.BadRequest(new { error = "server and input are required." });
            if (harness.Mcp is null) return Results.BadRequest(new { error = "MCP service is unavailable." });
            var ok = harness.Mcp.SubmitOAuthInput(body.Server, McpServerScope.Normalize(body.Scope), body.ProjectRoot, body.Input);
            return ok
                ? Results.Json(new { ok = true })
                : Results.BadRequest(new { error = "No matching sign-in in progress, or the pasted value has no code/state. Copy the full localhost redirect URL from your browser's address bar." });
        });

        app.MapPost("/api/mcp.oauth.cancel", (OAuthCancelRequest body, HarnessBootstrapper harness) =>
        {
            var ok = harness.Mcp is not null && body is not null && harness.Mcp.CancelOAuthPrompt(body.Key ?? "");
            return Results.Json(new { ok });
        });
    }

    private static async Task<object> BuildPayloadAsync(SessionFacade facade, string? projectRoot, CancellationToken ct)
    {
        var harness = facade.Harness;
        var workspaces = facade.Workspaces().Select(w => new { id = w.Id, name = w.Name, root = w.Root }).ToList();
        IReadOnlyList<McpServerStatus> servers;
        if (harness.Mcp is { } mcp)
        {
            // Build full list across global + all known project roots, plus the requested projectRoot if given.
            var roots = workspaces.Select(w => w.root).Concat(projectRoot is { Length: > 0 } p ? [p] : []);
            servers = await CollectAllStatusesAsync(mcp, roots, ct);
        }
        else
        {
            servers = ReadStoreStatuses(new McpConfigStore(Path.Combine(harness.DataDirectory, "mcp.json")), "global", null, harness.DataDirectory)
                .Concat(workspaces.SelectMany(w => ReadStoreStatuses(new McpConfigStore(McpConfigStore.ProjectConfigPath(w.root)), "project", w.root, harness.DataDirectory)))
                .ToList();
        }

        return new
        {
            enableMcp = harness.Settings.EnableMcp,
            globalConfigPath = Path.Combine(harness.DataDirectory, "mcp.json"),
            workspaces,
            servers,
            pendingOAuth = harness.Mcp?.PendingOAuthPrompts ?? (IReadOnlyList<McpPendingOAuth>)[],
        };
    }

    private static async Task<List<McpServerStatus>> CollectAllStatusesAsync(McpClientService mcp, IEnumerable<string> projectRoots, CancellationToken ct)
    {
        var seen = new HashSet<(string Name, string Scope, string Root)>();
        var result = new List<McpServerStatus>();
        foreach (var item in (await mcp.ListStatusesAsync(null, ct)))
        {
            var key = (item.Name, item.Scope, item.ProjectRoot ?? "");
            if (seen.Add(key)) result.Add(item);
        }
        foreach (var root in projectRoots)
        {
            foreach (var item in await mcp.ListStatusesAsync(root, ct))
            {
                if (item.Scope != McpServerScope.Project) continue;
                var key = (item.Name, item.Scope, item.ProjectRoot ?? "");
                if (seen.Add(key)) result.Add(item);
            }
        }
        return result.OrderBy(s => s.Scope).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<McpServerStatus> ReadStoreStatuses(McpConfigStore store, string scope, string? projectRoot, string home)
    {
        List<McpServerConfig> list;
        try { list = store.Load().ToList(); } catch { yield break; }
        foreach (var c in list)
        {
            yield return new McpServerStatus(
                c.Name, scope, projectRoot, c.IsEnabled, c.Transport, "stopped",
                c.Command, c.Args ?? [], c.WorkingDirectory, c.Url, c.AuthType, c.BearerTokenEnv,
                !string.IsNullOrWhiteSpace(c.BearerToken) || !string.IsNullOrWhiteSpace(c.BearerTokenEnv),
                c.Env?.Keys.ToList() ?? [],
                c.Env?.ToDictionary(k => k.Key, k => string.IsNullOrEmpty(k.Value) ? "(empty)" : "••••" + (k.Value.Length > 4 ? k.Value[^4..] : "")) ?? new Dictionary<string, string>(),
                c.Headers?.Keys.ToList() ?? [],
                c.Headers?.ToDictionary(k => k.Key, k => string.IsNullOrEmpty(k.Value) ? "(empty)" : "••••" + (k.Value.Length > 4 ? k.Value[^4..] : "")) ?? new Dictionary<string, string>(),
                c.Approval, c.CallTimeoutMs, c.DeferLoading,
                McpFileTokenCache.HasTokens(Path.Combine(home, "mcp-oauth"), McpClientService.OAuthKey(c.Name, scope, projectRoot)),
                false, 0, [], null, [], scope, store.FilePath);
        }
    }

    private static McpConfigStore StoreFor(string scope, string? projectRoot, string home)
        => scope == McpServerScope.Project
            ? new McpConfigStore(McpConfigStore.ProjectConfigPath(projectRoot!))
            : new McpConfigStore(Path.Combine(home, "mcp.json"));

    private static (string Scope, string? ProjectRoot) ResolveScope(
        string? scope, string? projectRoot, SessionFacade facade, bool requireProjectExists)
    {
        var norm = McpServerScope.Normalize(scope);
        if (norm != McpServerScope.Project) return (McpServerScope.Global, null);
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            var def = facade.Workspaces().FirstOrDefault();
            if (def is not null) projectRoot = def.Root;
            else throw new ArgumentException("Choose a workspace (projectRoot) for a project-scoped MCP server.");
        }
        return (McpServerScope.Project, Path.GetFullPath(projectRoot.Trim()));
    }

    private sealed record McpSaveRequest(McpServerConfig? Server, string? Scope, string? ProjectRoot, string? PreviousName);
    private sealed record McpServerActionRequest(string? Name, string? Scope, string? ProjectRoot);
    private sealed record McpEnableRequest(string? Name, bool Enabled, string? Scope, string? ProjectRoot);
    private sealed record McpTestRequest(McpServerConfig? Server, string? Scope, string? ProjectRoot, string? PreviousName, bool? AllowOAuth);
    private sealed record McpImportRequest(string? Json, string? Scope, string? ProjectRoot, bool? Overwrite);
    private sealed record McpGlobalRequest(bool Enabled);
    private sealed record OAuthInputRequest(string? Server, string? Scope, string? ProjectRoot, string? Input);
    private sealed record OAuthCancelRequest(string? Key);
}
