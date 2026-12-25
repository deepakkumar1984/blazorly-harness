using Blazorly.Harness.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Blazorly.Harness.Api;

internal static class CodeGraphEndpoints
{
    public static void MapCodeGraphEndpoints(this WebApplication app)
    {
        app.MapGet("/api/codegraph.status", (string? workspaceId, string? repoPath, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, repoPath);
            if (error is not null) return error;
            try { return Results.Json(cg.GetStatus(root!)); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/codegraph.index", async (HttpContext http, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (body, bad) = await ApiHelpers.ReadJsonAsync<IndexBody>(http);
            if (bad is not null) return bad;
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, body!.WorkspaceId, body.RepoPath);
            if (error is not null) return error;
            try { return Results.Json(cg.StartIndex(root!, body.Mode ?? "incremental")); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/codegraph.cancel", async (HttpContext http, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (body, bad) = await ApiHelpers.ReadJsonAsync<CancelBody>(http, optional: true);
            if (bad is not null) return bad;
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, body?.WorkspaceId, body?.RepoPath);
            if (error is not null) return error;
            try { return Results.Json(cg.CancelIndex(root!)); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/codegraph.search", (string? workspaceId, string? q, string? kinds, int? limit, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, null);
            if (error is not null) return error;
            try { return Results.Json(new { items = cg.SearchSymbols(root!, q, kinds, limit) }); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/codegraph.routes", (string? workspaceId, string? q, int? limit, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, null);
            if (error is not null) return error;
            try { return Results.Json(new { items = cg.GetRoutes(root!, q, limit) }); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/codegraph.architecture", (string? workspaceId, string? level, string? moduleFilter, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, null);
            if (error is not null) return error;
            try { return Results.Json(cg.GetArchitecture(root!, level, moduleFilter)); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/codegraph.subgraph", async (HttpContext http, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (body, bad) = await ApiHelpers.ReadJsonAsync<GraphSubgraphRequest>(http);
            if (bad is not null) return bad;
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, body!.WorkspaceId, body.RepoPath);
            if (error is not null) return error;
            try { return Results.Json(cg.GetSubgraph(root!, body)); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/codegraph.symbol", (string? workspaceId, string? id, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, null);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try
            {
                var detail = cg.GetSymbolDetail(root!, id);
                return detail is null ? Results.NotFound(new { error = "symbol not found" }) : Results.Json(detail);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/codegraph.source", (string? workspaceId, string? id, int? lines, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, null);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            try { return Results.Json(cg.GetSource(root!, id, lines)); }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/codegraph.positions", async (HttpContext http, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (body, bad) = await ApiHelpers.ReadJsonAsync<PositionsBody>(http);
            if (bad is not null) return bad;
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, body!.WorkspaceId, null);
            if (error is not null) return error;
            try
            {
                var items = (body.Positions ?? [])
                    .Where(p => !string.IsNullOrWhiteSpace(p.Id))
                    .Select(p => (p.Id, p.X, p.Y))
                    .ToList();
                var saved = cg.SavePositions(root!, body.Scope ?? "explorer", items);
                return Results.Json(new { saved });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/codegraph.resetPositions", async (HttpContext http, string? scope, SessionFacade facade, CodeGraphExplorerService cg) =>
        {
            var (body, bad) = await ApiHelpers.ReadJsonAsync<ResetPositionsBody>(http, optional: true);
            if (bad is not null) return bad;
            var (root, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, body?.WorkspaceId, null);
            if (error is not null) return error;
            try
            {
                var cleared = cg.ResetPositions(root!, body?.Scope ?? scope ?? "explorer");
                return Results.Json(new { cleared });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    public sealed record IndexBody(string? WorkspaceId, string? RepoPath, string? Mode, string? SolutionPath, bool? Restore);
    public sealed record CancelBody(string? WorkspaceId, string? RepoPath);
    public sealed record PositionEntry(string Id, double X, double Y);
    public sealed record PositionsBody(string? WorkspaceId, string? Scope, List<PositionEntry>? Positions);
    public sealed record ResetPositionsBody(string? WorkspaceId, string? Scope);
}
