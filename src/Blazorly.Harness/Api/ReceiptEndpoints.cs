using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class ReceiptEndpoints
{
    public static void MapReceiptEndpoints(this WebApplication app)
    {
        app.MapGet("/api/receipt.get", async (string? sessionId, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                return Results.Json(ReceiptProjector.Build(session));
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/receipt.markdown", async (string? sessionId, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                return Results.Json(new { markdown = ReceiptMarkdown.Render(ReceiptProjector.Build(session)) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/receipt.contract", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ReceiptContractRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            if (body.Criteria is null || body.Criteria.Count == 0)
                return Results.BadRequest(new { error = "at least one acceptance criterion is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                ReceiptLedger.AppendContract(session, body.Criteria, body.Assumptions, body.NonGoals, "user");
                await facade.FlushAsync(session.Id);
                return Results.Json(ReceiptProjector.Build(session));
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/receipt.verify", async (HttpContext http, SessionFacade facade, ReceiptVerifier verifier) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ReceiptVerifyRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                var result = await verifier.VerifyAsync(session, http.RequestAborted);
                await facade.FlushAsync(session.Id);
                return Results.Json(new { result, receipt = ReceiptProjector.Build(session) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    public sealed record ReceiptContractRequest(
        string? SessionId,
        IReadOnlyList<string>? Criteria,
        IReadOnlyList<string>? Assumptions,
        IReadOnlyList<string>? NonGoals);

    public sealed record ReceiptVerifyRequest(string? SessionId);
}
