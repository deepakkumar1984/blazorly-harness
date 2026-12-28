using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class WorkspaceEndpoints
{
    public static void MapWorkspaceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/workspace.list", (SessionFacade facade) =>
        {
            string? defaultId = null;
            try { defaultId = facade.Harness.Workspaces.Default().Id; }
            catch (InvalidOperationException) { }
            return Results.Json(new
            {
                defaultWorkspaceId = defaultId,
                workspaces = facade.Workspaces().Select(w => new { w.Id, w.Name, w.Root, w.Order, w.SystemPrompt, w.EnabledTools }),
            });
        });

        app.MapPost("/api/workspace.add", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WorkspaceRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Root))
                return Results.BadRequest(new { error = "root is required" });
            try
            {
                var workspace = facade.AddWorkspace(body.Name ?? "", body.Root);
                return Results.Json(new { workspace.Id, workspace.Name, workspace.Root });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.rename", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WorkspaceRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id) || string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest(new { error = "id and name are required" });
            try
            {
                facade.RenameWorkspace(body.Id.Trim(), body.Name.Trim());
                var updated = facade.Harness.Workspaces.Get(body.Id.Trim());
                return Results.Json(new { ok = true, workspace = updated });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.setDefault", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WorkspaceRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "id is required" });
            try
            {
                if (facade.Harness.Workspaces.Get(body.Id.Trim()) is null)
                    return Results.NotFound(new { error = $"workspace '{body.Id}' was not found" });
                facade.Harness.Workspaces.SetDefault(body.Id.Trim());
                return Results.Json(new { ok = true, defaultWorkspaceId = body.Id.Trim() });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.remove", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WorkspaceRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id)) return Results.BadRequest(new { error = "id is required" });
            facade.RemoveWorkspace(body.Id);
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/workspace.deletePreview", async (string id, HttpContext http, WorkspaceDeletionService deletion) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var preview = await deletion.PreviewAsync(id.Trim(), http.RequestAborted);
                var topLevel = preview.Sessions.Count(s => s.ParentSession is null);
                var children = preview.Sessions.Count - topLevel;
                return Results.Json(new
                {
                    workspace = new { preview.Workspace.Id, preview.Workspace.Name, preview.Workspace.Root },
                    sessionCount = topLevel,
                    childSessionCount = children,
                    totalSessions = preview.Sessions.Count,
                    sessions = preview.Sessions.Select(s => new { s.Id, s.CreatedAt, s.ParentSession, s.DelegationDepth }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.delete", async (HttpContext http, WorkspaceDeletionService deletion) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WorkspaceRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id) || string.IsNullOrWhiteSpace(body.Root))
                return Results.BadRequest(new { error = "The workspace id and confirmed folder path are required." });
            try
            {
                await deletion.DeleteAsync(body.Id, body.Root, http.RequestAborted);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/workspace.agentConfig", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WorkspaceAgentConfigRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "id is required" });
            try
            {
                string? normalizedPrompt = null;
                if (body.SystemPrompt is not null)
                {
                    var prompt = body.SystemPrompt.Replace("\r\n", "\n").Trim();
                    var defaultPrompt = facade.DefaultSystemInstructions.Replace("\r\n", "\n").Trim();
                    normalizedPrompt = prompt.Length == 0 || string.Equals(prompt, defaultPrompt, StringComparison.Ordinal)
                        ? null
                        : prompt;
                }

                List<string>? normalizedTools = null;
                if (body.EnabledTools is not null)
                {
                    var tools = facade.NormalizeToolSelection(body.EnabledTools);
                    var inherited = facade.NormalizeToolSelection(facade.DefaultEnabledTools);
                    var sameAsInherited = tools is null
                        ? inherited is null
                        : inherited is not null && tools.Count == inherited.Count && tools.All(inherited.Contains);
                    normalizedTools = sameAsInherited ? null : tools;
                }

                var updated = facade.UpdateWorkspaceAgentConfig(body.Id.Trim(), normalizedPrompt, normalizedTools);
                return Results.Json(new
                {
                    ok = true,
                    workspace = new { updated.Id, updated.Name, updated.Root, updated.Order, updated.SystemPrompt, updated.EnabledTools },
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/tools.list", (SessionFacade facade) =>
        {
            var tools = facade.AvailableTools();
            var groups = tools
                .GroupBy(t => t.Group.Id)
                .Select(g =>
                {
                    var first = g.First().Group;
                    return new
                    {
                        id = first.Id,
                        label = first.Label,
                        hint = first.Hint,
                        order = first.Order,
                        tools = g.Select(t => new { name = t.Name, description = t.Description }).ToList(),
                    };
                })
                .OrderBy(g => g.order)
                .ThenBy(g => g.label, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var appliedPlugins = new HashSet<string>(facade.Harness.AppliedPlugins, StringComparer.OrdinalIgnoreCase);
            var registeredByName = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
            var featureModules = SessionFacade.FeatureToolModules.Select(m => new
            {
                featureKey = m.FeatureKey,
                pluginName = m.PluginName,
                label = m.Label,
                hint = m.Hint,
                groupId = m.Group.Id,
                groupLabel = m.Group.Label,
                groupHint = m.Group.Hint,
                groupOrder = m.Group.Order,
                toolPrefix = m.ToolPrefix,
                loaded = appliedPlugins.Contains(m.PluginName) && (m.FeatureKey != "mcp" || facade.Harness.Settings.EnableMcp),
                tools = m.Tools.Select(t => new
                {
                    name = t.Name,
                    description = registeredByName.TryGetValue(t.Name, out var live) ? live.Description : t.Description,
                }).ToList(),
            }).ToList();

            return Results.Json(new
            {
                tools = tools.Select(t => new
                {
                    name = t.Name,
                    description = t.Description,
                    groupId = t.Group.Id,
                    groupLabel = t.Group.Label,
                    groupHint = t.Group.Hint,
                    groupOrder = t.Group.Order,
                }),
                groups,
                featureModules,
                defaultEnabledTools = facade.DefaultEnabledTools,
                defaultSystemInstructions = facade.DefaultSystemInstructions,
            });
        });

        app.MapGet("/api/host.browse", (string? path) =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(path) ? "/" : path;
                var full = Path.GetFullPath(target);
                var entries = DirectoryBrowser.List(target);
                return Results.Json(new
                {
                    path = full,
                    parent = Directory.GetParent(full)?.FullName,
                    entries,
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }

    public sealed record WorkspaceAgentConfigRequest(string? Id, string? SystemPrompt, List<string>? EnabledTools);
}
