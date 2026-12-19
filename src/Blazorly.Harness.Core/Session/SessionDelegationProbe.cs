namespace Blazorly.Harness.Core.Sessions;

/// <summary>
/// Compact read of a session's newest turn for delegation rows: whether that turn is still
/// open, how it ended, the latest assistant output, and what the agent is doing (or last did).
/// Built by <see cref="Session.ProbeDelegation"/> with a backward scan under the session lock —
/// no full-log copy, so a live agents rail can recompute it on every snapshot tick.
/// </summary>
public sealed record SessionDelegationProbe(
    bool HasTurn,
    bool IsOpen,
    TurnEndReason? EndReason,
    string? ErrorMessage,
    string? LastAssistantText,
    string? PendingToolName,
    string? PendingToolArguments,
    int PendingToolCount,
    string? LastToolName,
    string? LastToolArguments,
    string? LatestChunkType,
    bool HasAssistantMessageInTurn,
    long? TurnStartedAt);
