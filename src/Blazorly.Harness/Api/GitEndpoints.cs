using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Api;

internal static class GitEndpoints
{
    public static void MapGitEndpoints(this WebApplication app)
    {
        app.MapGet("/api/git.status", (string? workspaceId, string? root, SessionFacade facade) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            try
            {
                var status = GitService.Status(resolvedRoot!);
                return Results.Json(new
                {
                    isRepository = true,
                    status.Branch,
                    status.Ahead,
                    status.Behind,
                    status.Total,
                    status.Staged,
                    status.Unstaged,
                    status.Untracked,
                });
            }
            catch (GitNotRepositoryException)
            {
                return Results.Json(new
                {
                    isRepository = false,
                    branch = "",
                    ahead = 0,
                    behind = 0,
                    total = 0,
                    staged = Array.Empty<GitChange>(),
                    unstaged = Array.Empty<GitChange>(),
                    untracked = Array.Empty<GitChange>(),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/git.diff", (string? workspaceId, string? root, string? path, bool? staged, bool? untracked, SessionFacade facade) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(path)) return Results.BadRequest(new { error = "path is required" });
            try
            {
                var diff = GitService.Diff(resolvedRoot!, path, staged ?? false, untracked ?? false);
                return Results.Json(diff);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/git.stage", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GitPathsRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "request body is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                if (body.All == true)
                {
                    GitService.StageAll(resolvedRoot!);
                }
                else if (body.Paths is { Count: > 0 })
                {
                    GitService.Stage(resolvedRoot!, body.Paths);
                }
                else
                {
                    return Results.BadRequest(new { error = "paths or all=true is required" });
                }
                return Results.Json(new { ok = true, status = GitService.Status(resolvedRoot!) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/git.unstage", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GitPathsRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "request body is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                if (body.All == true)
                {
                    GitService.UnstageAll(resolvedRoot!);
                }
                else if (body.Paths is { Count: > 0 })
                {
                    GitService.Unstage(resolvedRoot!, body.Paths);
                }
                else
                {
                    return Results.BadRequest(new { error = "paths or all=true is required" });
                }
                return Results.Json(new { ok = true, status = GitService.Status(resolvedRoot!) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/git.commit", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GitCommitRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Message))
                return Results.BadRequest(new { error = "message is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                var summary = GitService.Commit(resolvedRoot!, body.Message);
                return Results.Json(new { ok = true, summary, status = GitService.Status(resolvedRoot!) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/git.push", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GitRootRequest>(http);
            if (error is not null) return error;
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body?.WorkspaceId, body?.Root);
            if (rootError is not null) return rootError;
            try
            {
                var summary = GitService.Push(resolvedRoot!);
                return Results.Json(new { ok = true, summary, status = GitService.Status(resolvedRoot!) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/git.pull", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GitRootRequest>(http);
            if (error is not null) return error;
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body?.WorkspaceId, body?.Root);
            if (rootError is not null) return rootError;
            try
            {
                var summary = GitService.Pull(resolvedRoot!);
                return Results.Json(new { ok = true, summary, status = GitService.Status(resolvedRoot!) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/git.sync", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<GitRootRequest>(http);
            if (error is not null) return error;
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body?.WorkspaceId, body?.Root);
            if (rootError is not null) return rootError;
            try
            {
                var summary = GitService.Sync(resolvedRoot!);
                return Results.Json(new { ok = true, summary, status = GitService.Status(resolvedRoot!) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    public sealed record GitRootRequest(string? WorkspaceId, string? Root);
    public sealed record GitPathsRequest(string? WorkspaceId, string? Root, List<string>? Paths, bool? All);
    public sealed record GitCommitRequest(string? WorkspaceId, string? Root, string? Message);
}
