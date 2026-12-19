using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class CheckpointEndpoints
{
    public static void MapCheckpointEndpoints(this WebApplication app)
    {
        app.MapGet("/api/checkpoint.list", async (string? sessionId, SessionFacade facade, CheckpointService checkpoints) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                return Results.Json(new { checkpoints = checkpoints.List(session) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/checkpoint.create", async (HttpContext http, SessionFacade facade, CheckpointService checkpoints) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CheckpointCreateRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var manifest = await checkpoints.SnapshotAsync(session, "manual",
                    string.IsNullOrWhiteSpace(body.Label) ? "Manual checkpoint" : body.Label.Trim(), ct: http.RequestAborted);
                await facade.FlushAsync(session.Id);
                return Results.Json(new { checkpoint = manifest is null ? null : new { id = manifest.Id, label = manifest.Label } });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/checkpoint.preview", async (string? sessionId, string? id, SessionFacade facade, CheckpointService checkpoints) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(id))
                return Results.BadRequest(new { error = "sessionId and id are required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                var preview = checkpoints.Preview(session, id);
                return preview is null ? Results.NotFound(new { error = "checkpoint not found" }) : Results.Json(preview);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/checkpoint.restore", async (HttpContext http, SessionFacade facade, CheckpointService checkpoints) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CheckpointRestoreRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "sessionId and id are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var busy = facade.LiveSessions().Any(s =>
                    WorkspaceFiles.SameRoot(s.Header.Cwd, session.Header.Cwd)
                    && facade.EnsureAgent(s).Status == Blazorly.Harness.Core.Agent.AgentStatus.Running);
                if (busy)
                    return Results.Conflict(new { error = "Stop running agents in this workspace before restoring a checkpoint." });
                var restored = await checkpoints.RestoreAsync(session, body.Id, http.RequestAborted);
                await facade.FlushAsync(session.Id);
                return Results.Json(new
                {
                    ok = true,
                    checkpointId = restored.Target.Id,
                    safetyCheckpointId = restored.Safety.Id,
                    preview = restored.Preview,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/checkpoint.fork", async (HttpContext http, SessionFacade facade, CheckpointService checkpoints) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CheckpointForkRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "sessionId and id are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var checkpoint = checkpoints.List(session, 500).FirstOrDefault(c => c.Id == body.Id)
                    ?? throw new KeyNotFoundException("checkpoint not found for this workspace");
                if (checkpoint.SessionId != session.Id || checkpoint.AnchorSeq < 0)
                    return Results.BadRequest(new { error = "This checkpoint was taken by another chat or before a completed turn, so it cannot fork this chat." });
                var child = facade.Fork(session.Id, checkpoint.AnchorSeq);
                await facade.FlushAsync(child.Id);
                return Results.Json(new { id = child.Id });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    public sealed record CheckpointCreateRequest(string? SessionId, string? Label);
    public sealed record CheckpointRestoreRequest(string? SessionId, string? Id);
    public sealed record CheckpointForkRequest(string? SessionId, string? Id);
}
