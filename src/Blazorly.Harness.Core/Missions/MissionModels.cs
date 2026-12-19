using Blazorly.Harness.Core.Sessions;

namespace Blazorly.Harness.Core.Missions;

public static class MissionEventTypes
{
    public const string Set = "mission/set";
    public const string Paused = "mission/paused";
}

/// <summary>Mission definition persisted in the session log. A later set starts a fresh budget window.</summary>
public sealed record MissionSetPayload(
    string MissionId,
    string Title,
    string Objective,
    long? MaxTokens,
    int? MaxMinutes,
    double? MaxCostUsd,
    long CreatedAt);

public sealed record MissionPausedPayload(
    string MissionId,
    string Reason,
    long PausedAt,
    long TokensUsed,
    long ElapsedMs);

public sealed record MissionState(
    string MissionId,
    string Title,
    string Objective,
    long? MaxTokens,
    int? MaxMinutes,
    double? MaxCostUsd,
    long CreatedAt,
    bool Paused,
    string? PausedReason,
    long? PausedAt,
    long TokensUsed,
    long ElapsedMs,
    long? CostUsdMicros = null)
{
    public double? CostUsd => CostUsdMicros is { } micros ? micros / 1_000_000d : null;
    public bool TokenBudgetReached => MaxTokens is > 0 && TokensUsed >= MaxTokens;
    public bool TimeBudgetReached => MaxMinutes is > 0 && ElapsedMs >= MaxMinutes.Value * 60_000L;
}

public static class MissionLedger
{
    public static MissionState? Resolve(Session session, long? now = null)
    {
        MissionSetPayload? set = null;
        MissionPausedPayload? pause = null;
        foreach (var e in session.Events)
        {
            try
            {
                if (e.Type == MissionEventTypes.Set)
                {
                    set = SessionJson.FromElement<MissionSetPayload>(e.Data);
                    pause = null;
                }
                else if (e.Type == MissionEventTypes.Paused && set is not null)
                {
                    pause = SessionJson.FromElement<MissionPausedPayload>(e.Data);
                }
            }
            catch { /* ignore malformed mission events */ }
        }
        if (set is null) return null;
        var clock = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var tokens = TokensSince(session, set.CreatedAt);
        var elapsed = Math.Max(0, (pause?.PausedAt ?? clock) - set.CreatedAt);
        return new MissionState(set.MissionId, set.Title, set.Objective, set.MaxTokens, set.MaxMinutes, set.MaxCostUsd,
            set.CreatedAt, pause is not null, pause?.Reason, pause?.PausedAt, tokens, elapsed);
    }

    public static long TokensSince(Session session, long sinceUnixMs)
    {
        long total = 0;
        foreach (var e in session.Events)
        {
            if (e.Time < sinceUnixMs || e.Type != SessionEventTypes.AssistantMessage) continue;
            try
            {
                var payload = SessionEventRead.AssistantMessageOf(e);
                if (payload.Usage is { } usage) total += usage.UsageTokens();
            }
            catch { /* ignore malformed usage rows */ }
        }
        return total;
    }

    public static SessionEvent Set(
        Session session,
        string title,
        string objective,
        long? maxTokens,
        int? maxMinutes,
        double? maxCostUsd = null)
    {
        var payload = new MissionSetPayload(
            "mission_" + Guid.NewGuid().ToString("N")[..10],
            (title ?? "").Trim() is { Length: > 0 } t ? t.Trim() : "Workspace mission",
            (objective ?? "").Trim(),
            maxTokens is > 0 ? maxTokens : null,
            maxMinutes is > 0 ? maxMinutes : null,
            maxCostUsd is > 0 ? maxCostUsd : null,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return session.Append(MissionEventTypes.Set, payload, new Session.AppendOptions(Ignorable: true));
    }

    /// <summary>
    /// Returns a reason when this request must not be sent. A first breach appends the durable
    /// pause event; later requests keep receiving the same explanation without new events.
    /// </summary>
    public static string? EnforceRequest(Session session, long? now = null, long? costUsdMicros = null)
    {
        var state = Resolve(session, now);
        if (state is null) return null;
        if (state.Paused) return state.PausedReason ?? "Mission is paused.";
        var clock = now ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string? reason = null;
        if (state.MaxTokens is > 0 && state.TokensUsed >= state.MaxTokens)
            reason = $"Mission token budget reached: {state.TokensUsed:N0} of {state.MaxTokens:N0} tokens used. Update the mission budget to continue.";
        else if (state.MaxMinutes is > 0 && state.ElapsedMs >= state.MaxMinutes.Value * 60_000L)
            reason = $"Mission time budget reached: {state.MaxMinutes} minute(s) elapsed. Update the mission budget to continue.";
        else if (state.MaxCostUsd is > 0 && costUsdMicros is not null && costUsdMicros.Value / 1_000_000d >= state.MaxCostUsd.Value)
            reason = $"Mission cost budget reached: ${costUsdMicros.Value / 1_000_000d:0.00} of ${state.MaxCostUsd.Value:0.00} estimated. Update the mission budget to continue.";
        if (reason is null) return null;
        session.Append(MissionEventTypes.Paused, new MissionPausedPayload(
            state.MissionId, reason, clock, state.TokensUsed, state.ElapsedMs), new Session.AppendOptions(Ignorable: true));
        return reason;
    }
}
