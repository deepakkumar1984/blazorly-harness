namespace Blazorly.Harness.Core.Checkpoints;

public static class CheckpointEventTypes
{
    public const string Created = "checkpoint/created";
    public const string Restored = "checkpoint/restored";
}

/// <summary>Log-only marker appended to a session when a workspace checkpoint is taken.</summary>
public sealed record CheckpointMarkerPayload(
    string Id,
    int Turn,
    string Kind,
    string Label,
    long CreatedAt,
    int FileCount,
    long TotalBytes,
    int AnchorSeq);

public sealed record CheckpointRestoredPayload(string RestoredTo, string SafetyCheckpoint, string SessionId, long RestoredAt);

public sealed record CheckpointFileEntry(string Path, long Size, long LastWriteTicks, string Blob);

/// <summary>Immutable manifest stored outside the workspace; content blobs are shared by hash.</summary>
public sealed record CheckpointManifest(
    string Id,
    string WorkspaceRoot,
    string SessionId,
    int Turn,
    string Kind,
    string Label,
    long CreatedAt,
    int AnchorSeq,
    IReadOnlyList<CheckpointFileEntry> Files,
    long TotalBytes,
    string ContentSeal);

public sealed record CheckpointSummary(
    string Id,
    string SessionId,
    int Turn,
    string Kind,
    string Label,
    long CreatedAt,
    int FileCount,
    long TotalBytes,
    int AnchorSeq,
    bool CanFork);

public sealed record CheckpointDeltaEntry(string Path, string Kind, long? CurrentBytes = null, long? SnapshotBytes = null);

public sealed record CheckpointPreview(
    string Id,
    string SessionId,
    IReadOnlyList<CheckpointDeltaEntry> Added,
    IReadOnlyList<CheckpointDeltaEntry> Modified,
    IReadOnlyList<CheckpointDeltaEntry> Removed,
    int Unchanged);
