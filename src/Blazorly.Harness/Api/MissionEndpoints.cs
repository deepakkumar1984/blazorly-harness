using Blazorly.Harness.Core.Missions;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Portfolio;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class MissionEndpoints
{
    public static void MapMissionEndpoints(this WebApplication app)
    {
        app.MapGet("/api/mission.get", async (string? sessionId, SessionFacade facade, HarnessBootstrapper harness) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                var mission = MissionLedger.Resolve(session);
                if (mission is { MaxCostUsd: > 0 })
                {
                    var cost = UsageCostLedger.Compute(session, harness.Settings.ModelPricing, mission.CreatedAt);
                    if (cost.CostComplete && cost.EstimatedCostUsd is { } usd)
                        mission = mission with { CostUsdMicros = (long)Math.Round(usd * 1_000_000d) };
                }
                return Results.Json(new
                {
                    mission,
                    receiptStatus = ReceiptProjector.Build(session).Status,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/mission.set", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<MissionSetRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            if (string.IsNullOrWhiteSpace(body.Objective))
                return Results.BadRequest(new { error = "objective is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                if (body.MaxTokens is <= 0 || body.MaxMinutes is <= 0 || body.MaxCostUsd is <= 0)
                    return Results.BadRequest(new { error = "budgets must be positive when supplied" });
                MissionLedger.Set(session,
                    string.IsNullOrWhiteSpace(body.Title) ? "Workspace mission" : body.Title.Trim(),
                    body.Objective.Trim(), body.MaxTokens, body.MaxMinutes, body.MaxCostUsd);
                await facade.FlushAsync(session.Id);
                return Results.Json(new { mission = MissionLedger.Resolve(session) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/inbox.list", async (SessionFacade facade, UiInteractions interactions) =>
        {
            try
            {
                var items = new List<object>();
                var seenSessions = new Dictionary<string, (string Title, string Workspace)>(StringComparer.Ordinal);
                foreach (var pending in interactions.Pending
                    .Where(p => !string.IsNullOrWhiteSpace(p.SessionId))
                    .OrderByDescending(p => p.Kind == "question"))
                {
                    var (title, workspace) = await DescribeSessionAsync(facade, pending.SessionId, seenSessions);
                    var text = pending.Questions?.FirstOrDefault()?.Question
                        ?? pending.Reason
                        ?? (pending.Kind == "approval" ? $"Approve {pending.ToolName ?? "tool"}" : "Waiting for your answer");
                    items.Add(new
                    {
                        id = "interaction:" + pending.Id,
                        type = "interaction",
                        kind = pending.Kind,
                        sessionId = pending.SessionId,
                        sessionTitle = title,
                        workspaceName = workspace,
                        title = text,
                        detail = pending.Kind == "question" ? "The agent is paused until you answer." : $"The agent wants to use {pending.ToolName ?? "a tool"}.",
                        interactionId = pending.Id,
                        interaction = ApiHelpers.ToInteractionDto(pending),
                        updatedAt = (long?)null,
                    });
                }

                foreach (var session in facade.LiveSessions())
                {
                    if (session.Header.ParentSession is not null) continue;
                    var mission = MissionLedger.Resolve(session);
                    if (mission is null) continue;
                    if (!mission.Paused && !mission.TokenBudgetReached && !mission.TimeBudgetReached) continue;
                    var (title, workspace) = await DescribeSessionAsync(facade, session.Id, seenSessions);
                    var detail = mission.PausedReason
                        ?? (mission.TokenBudgetReached
                            ? $"Token budget reached: {mission.TokensUsed:N0} of {mission.MaxTokens:N0}. Update the mission budget to continue."
                            : $"Time budget reached: {mission.MaxMinutes} minute(s) elapsed. Update the mission budget to continue.");
                    items.Add(new
                    {
                        id = "mission:" + session.Id,
                        type = "mission",
                        kind = "budget",
                        sessionId = session.Id,
                        sessionTitle = title,
                        workspaceName = workspace,
                        title = mission.Title,
                        detail,
                        interactionId = (string?)null,
                        updatedAt = mission.PausedAt ?? mission.CreatedAt,
                    });
                }

                return Results.Json(new { items, count = items.Count });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    private static async Task<(string Title, string Workspace)> DescribeSessionAsync(
        SessionFacade facade, string sessionId, Dictionary<string, (string Title, string Workspace)> cache)
    {
        if (cache.TryGetValue(sessionId, out var cached)) return cached;
        try
        {
            var session = await facade.OpenSessionAsync(sessionId);
            var workspace = facade.WorkspaceOf(session)?.Name ?? Path.GetFileName(session.Header.Cwd ?? "") ?? "Unfiled";
            var result = (SessionFacade.DeriveTitle(session), workspace);
            cache[sessionId] = result;
            return result;
        }
        catch
        {
            return (sessionId, "");
        }
    }

    public sealed record MissionSetRequest(
        string? SessionId,
        string? Title,
        string? Objective,
        long? MaxTokens,
        int? MaxMinutes,
        double? MaxCostUsd);
}
