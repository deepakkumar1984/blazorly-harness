using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Api;

internal static class WorkspaceFilesEndpoints
{
    public static void MapWorkspaceFilesEndpoints(this WebApplication app)
    {
        app.MapGet("/api/workspace.files.list", (string? workspaceId, string? root, string? path, SessionFacade facade) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            try
            {
                var entries = WorkspaceFiles.List(resolvedRoot!, path);
                return Results.Json(new
                {
                    root = resolvedRoot,
                    path = path ?? "",
                    entries = entries.Select(n => new { n.Name, n.RelativePath, n.IsDirectory }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/workspace.files.read", (string? workspaceId, string? root, string? path, SessionFacade facade) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(path)) return Results.BadRequest(new { error = "path is required" });
            try
            {
                var doc = WorkspaceFiles.Read(resolvedRoot!, path);
                return Results.Json(new
                {
                    doc.RelativePath,
                    doc.Text,
                    doc.Binary,
                    doc.TooLarge,
                    doc.Bytes,
                    doc.Version,
                    doc.Utf8Bom,
                    maxBytes = WorkspaceFiles.MaxBytes,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/workspace.files.stat", (string? workspaceId, string? root, string? path, SessionFacade facade) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(path)) return Results.BadRequest(new { error = "path is required" });
            try
            {
                var full = WorkspaceFiles.Resolve(resolvedRoot!, path);
                if (Directory.Exists(full) || !File.Exists(full))
                    return Results.Json(new { exists = false, relativePath = path });
                var doc = WorkspaceFiles.Read(resolvedRoot!, path);
                return Results.Json(new
                {
                    exists = true,
                    doc.RelativePath,
                    doc.Binary,
                    doc.TooLarge,
                    doc.Bytes,
                    doc.Version,
                    doc.Utf8Bom,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.files.write", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<WriteFileRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Path))
                return Results.BadRequest(new { error = "path is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                var doc = WorkspaceFiles.Write(resolvedRoot!, body.Path, body.Content ?? "", body.ExpectedVersion);
                return Results.Json(new
                {
                    ok = true,
                    doc.RelativePath,
                    doc.Bytes,
                    doc.Version,
                    doc.Utf8Bom,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.files.create", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<FilePathRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Path))
                return Results.BadRequest(new { error = "path is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                var relativePath = WorkspaceFiles.CreateFile(resolvedRoot!, body.Path);
                return Results.Json(new { ok = true, relativePath });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.files.mkdir", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<FilePathRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Path))
                return Results.BadRequest(new { error = "path is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                var relativePath = WorkspaceFiles.CreateDirectory(resolvedRoot!, body.Path);
                return Results.Json(new { ok = true, relativePath });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.files.rename", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<RenameFileRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Path) || string.IsNullOrWhiteSpace(body.NewName))
                return Results.BadRequest(new { error = "path and newName are required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                var newPath = WorkspaceFiles.Rename(resolvedRoot!, body.Path, body.NewName);
                return Results.Json(new { ok = true, oldPath = body.Path, newPath });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/workspace.files.delete", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<FilePathRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Path))
                return Results.BadRequest(new { error = "path is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                WorkspaceFiles.Delete(resolvedRoot!, body.Path);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    public sealed record FilePathRequest(string? WorkspaceId, string? Root, string? Path);
    public sealed record WriteFileRequest(string? WorkspaceId, string? Root, string? Path, string? Content, string? ExpectedVersion);
    public sealed record RenameFileRequest(string? WorkspaceId, string? Root, string? Path, string? NewName);
}
