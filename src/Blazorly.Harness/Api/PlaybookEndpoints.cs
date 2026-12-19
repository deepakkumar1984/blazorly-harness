using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class PlaybookEndpoints
{
    public static void MapPlaybookEndpoints(this WebApplication app)
    {
        app.MapGet("/api/playbooks.list", async (string? sessionId, SessionFacade facade, PlaybookService playbooks) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                return Results.Json(new
                {
                    playbooks = playbooks.List(session),
                    treeHash = WorkspaceFingerprint.Compute(session.Header.Cwd),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/playbooks.gate", async (HttpContext http, SessionFacade facade, PlaybookService playbooks) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PlaybookActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "sessionId and id are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var gate = await playbooks.SetGateAsync(session, body.Id, http.RequestAborted);
                await facade.FlushAsync(session.Id);
                return Results.Json(new { gate, playbook = playbooks.List(session).FirstOrDefault(p => p.Id == body.Id) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/playbooks.adopt", async (HttpContext http, SessionFacade facade, PlaybookService playbooks) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PlaybookActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "sessionId and id are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var (record, gate) = await playbooks.AdoptAsync(session, body.Id, http.RequestAborted);
                await facade.FlushAsync(session.Id);
                return Results.Json(new { playbook = record, gate });
            }
            catch (PlaybookGateFailedException ex)
            {
                return Results.Json(new { error = ex.Message, gate = ex.Gate }, statusCode: StatusCodes.Status409Conflict);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/playbooks.reject", async (HttpContext http, SessionFacade facade, PlaybookService playbooks) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PlaybookActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "sessionId and id are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var record = playbooks.Reject(session, body.Id);
                await facade.FlushAsync(session.Id);
                return record is null ? Results.NotFound(new { error = "playbook not found" }) : Results.Json(new { playbook = record });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    public sealed record PlaybookActionRequest(string? SessionId, string? Id);
}
