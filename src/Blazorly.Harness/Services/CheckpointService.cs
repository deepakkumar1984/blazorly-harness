using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core.Checkpoints;
using Blazorly.Harness.Core.Receipts;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;

namespace Blazorly.Harness.Services;

/// <summary>
/// Content-addressed workspace checkpoints. Every manifest records the files (except ignored
/// build/dependency dirs) that make up a workspace state; unchanged blobs are stored once.
/// Restores always take a safety checkpoint first and never touch Git metadata.
/// </summary>
public sealed class CheckpointService(HarnessBootstrapper harness, ILogger<CheckpointService> logger)
{
    private readonly string _root = Path.Combine(harness.DataDirectory, "checkpoints");
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public async Task<CheckpointManifest?> SnapshotAsync(
        Session session,
        string kind,
        string? label = null,
        int? turn = null,
        int? anchorSeq = null,
        CancellationToken ct = default)
    {
        var workspaceRoot = session.Header.Cwd;
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot)) return null;
        var gate = _gates.GetOrAdd(WorkspaceKey(workspaceRoot), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await SnapshotLockedAsync(session, workspaceRoot, kind, label, turn, anchorSeq, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public IReadOnlyList<CheckpointSummary> List(Session session, int limit = 80)
    {
        var root = session.Header.Cwd;
        if (string.IsNullOrWhiteSpace(root)) return [];
        try
        {
            return ReadManifests(root).TakeLast(Math.Clamp(limit, 1, 500)).Reverse()
                .Select(cp => new CheckpointSummary(cp.Id, cp.SessionId, cp.Turn, cp.Kind, cp.Label,
                    cp.CreatedAt, cp.Files.Count, cp.TotalBytes, cp.AnchorSeq,
                    cp.SessionId == session.Id && cp.AnchorSeq >= 0)).ToList();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not list checkpoints for {Root}", root);
            return [];
        }
    }

    public CheckpointPreview? Preview(Session session, string id)
    {
        var manifest = Find(session.Header.Cwd, id);
        if (manifest is null) return null;
        var current = ReadCurrentHashes(manifest.WorkspaceRoot);
        var snapshot = manifest.Files.ToDictionary(f => f.Path, f => f.Blob, StringComparer.Ordinal);
        var added = current.Where(kv => !snapshot.ContainsKey(kv.Key))
            .Select(kv => new CheckpointDeltaEntry(kv.Key, "added", CurrentSize(manifest.WorkspaceRoot, kv.Key))).ToList();
        var modified = current.Where(kv => snapshot.TryGetValue(kv.Key, out var blob) && blob != kv.Value)
            .Select(kv => new CheckpointDeltaEntry(kv.Key, "modified", CurrentSize(manifest.WorkspaceRoot, kv.Key),
                manifest.Files.FirstOrDefault(f => f.Path == kv.Key)?.Size)).ToList();
        var removed = snapshot.Where(kv => !current.ContainsKey(kv.Key))
            .Select(kv => new CheckpointDeltaEntry(kv.Key, "removed", null,
                manifest.Files.FirstOrDefault(f => f.Path == kv.Key)?.Size)).ToList();
        var unchanged = current.Count(kv => snapshot.TryGetValue(kv.Key, out var blob) && blob == kv.Value);
        return new CheckpointPreview(id, manifest.SessionId, added, modified, removed, unchanged);
    }

    public async Task<(CheckpointManifest Target, CheckpointPreview Preview, CheckpointManifest Safety)> RestoreAsync(
        Session session, string id, CancellationToken ct = default)
    {
        var manifest = Find(session.Header.Cwd, id)
            ?? throw new KeyNotFoundException($"checkpoint '{id}' was not found for this workspace");
        var gate = _gates.GetOrAdd(WorkspaceKey(manifest.WorkspaceRoot), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var preview = Preview(session, id)!;
            var safety = await SnapshotLockedAsync(session, manifest.WorkspaceRoot, "pre-restore",
                $"Safety checkpoint before restoring {manifest.Label}", turn: null,
                anchorSeq: LatestTurnEndSeq(session), ct: ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Could not create a safety checkpoint; restore was cancelled.");
            var root = Normalize(manifest.WorkspaceRoot);
            var currentFiles = WorkspaceFingerprint.EnumerateFiles(root)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).ToList();
            var wanted = manifest.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);

            foreach (var relative in currentFiles.Where(path => !wanted.ContainsKey(path)))
                SafeDelete(root, relative);
            foreach (var file in manifest.Files)
            {
                ct.ThrowIfCancellationRequested();
                var target = SafePath(root, file.Path);
                var blob = BlobPath(file.Blob);
                if (!File.Exists(blob))
                    throw new InvalidOperationException($"Checkpoint blob is missing for {file.Path}.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(blob, target, overwrite: true);
            }

            session.Append(CheckpointEventTypes.Restored, new CheckpointRestoredPayload(
                manifest.Id, safety.Id, session.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                new Session.AppendOptions(Ignorable: true));
            return (manifest, preview, safety);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<CheckpointManifest> SnapshotLockedAsync(
        Session session, string workspaceRoot, string kind, string? label, int? turn, int? anchorSeq, CancellationToken ct)
    {
        var turnNo = turn ?? LatestTurn(session);
        var anchor = anchorSeq ?? LatestTurnEndSeq(session);
        var snapshot = await BuildManifestAsync(session, workspaceRoot, kind, label, turnNo, anchor, ct).ConfigureAwait(false);
        var existing = ReadManifests(workspaceRoot);
        var newest = existing.LastOrDefault();
        if (newest is not null && string.Equals(newest.ContentSeal, snapshot.ContentSeal, StringComparison.Ordinal))
            return newest;
        WriteManifest(workspaceRoot, snapshot);
        session.Append(CheckpointEventTypes.Created, new CheckpointMarkerPayload(
            snapshot.Id, snapshot.Turn, snapshot.Kind, snapshot.Label,
            snapshot.CreatedAt, snapshot.Files.Count, snapshot.TotalBytes, snapshot.AnchorSeq),
            new Session.AppendOptions(Ignorable: true));
        return snapshot;
    }

    private async Task<CheckpointManifest> BuildManifestAsync(
        Session session, string root, string kind, string? label, int turn, int anchor, CancellationToken ct)
    {
        var fullRoot = Normalize(root);
        var entries = new List<CheckpointFileEntry>();
        long totalBytes = 0;
        foreach (var file in WorkspaceFingerprint.EnumerateFiles(fullRoot))
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
            var info = new FileInfo(file);
            try
            {
                var (hash, bytes) = await HashAndStoreAsync(file, ct).ConfigureAwait(false);
                entries.Add(new CheckpointFileEntry(relative, bytes, info.LastWriteTimeUtc.Ticks, hash));
                totalBytes += bytes;
            }
            catch (IOException) { /* a file may disappear while snapshotting */ }
            catch (UnauthorizedAccessException) { /* skip unreadable */ }
        }
        entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        var sealBuilder = new StringBuilder();
        foreach (var entry in entries) sealBuilder.Append(entry.Path).Append('\0').Append(entry.Blob).Append('\n');
        var seal = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sealBuilder.ToString()))).ToLowerInvariant();
        return new CheckpointManifest(
            "cp_" + Ids.New(), fullRoot, session.Id, turn, kind,
            string.IsNullOrWhiteSpace(label) ? DefaultLabel(kind, turn) : label!,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), anchor, entries, totalBytes, seal);
    }

    private async Task<(string Hash, long Bytes)> HashAndStoreAsync(string file, CancellationToken ct)
    {
        await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            64 * 1024, useAsync: true);
        using var sha = SHA256.Create();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            sha.TransformBlock(buffer, 0, read, null, 0);
        sha.TransformFinalBlock([], 0, 0);
        var hash = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        var blob = BlobPath(hash);
        if (!File.Exists(blob))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
            var tmp = blob + "." + GodId() + ".tmp";
            source.Position = 0;
            await using (var target = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, useAsync: true))
                await source.CopyToAsync(target, ct).ConfigureAwait(false);
            try { File.Move(tmp, blob, overwrite: false); }
            catch (IOException) when (File.Exists(blob)) { try { File.Delete(tmp); } catch { /* best effort */ } }
        }
        return (hash, source.Length);
    }

    private IReadOnlyList<CheckpointManifest> ReadManifests(string workspaceRoot)
    {
        var dir = ManifestDir(workspaceRoot);
        if (!Directory.Exists(dir)) return [];
        var list = new List<CheckpointManifest>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var manifest = JsonSerializer.Deserialize<CheckpointManifest>(File.ReadAllText(file), Json);
                if (manifest is not null) list.Add(manifest);
            }
            catch { /* ignore corrupt manifest */ }
        }
        return list.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
    }

    private CheckpointManifest? Find(string? sessionRoot, string id)
    {
        if (string.IsNullOrWhiteSpace(sessionRoot) || string.IsNullOrWhiteSpace(id)) return null;
        return ReadManifests(sessionRoot).FirstOrDefault(m => m.Id == id);
    }

    private void WriteManifest(string workspaceRoot, CheckpointManifest manifest)
    {
        var dir = ManifestDir(workspaceRoot);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, manifest.Id + ".json");
        var tmp = path + "." + GodId() + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(manifest, Json));
        File.Move(tmp, path);
    }

    private Dictionary<string, string> ReadCurrentHashes(string workspaceRoot)
    {
        var root = Normalize(workspaceRoot);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in WorkspaceFingerprint.EnumerateFiles(root))
        {
            try
            {
                using var stream = File.OpenRead(file);
                map[Path.GetRelativePath(root, file).Replace('\\', '/')] =
                    Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            }
            catch { /* skip vanished/unreadable */ }
        }
        return map;
    }

    private string ManifestDir(string workspaceRoot)
        => Path.Combine(_root, "workspaces", WorkspaceKey(workspaceRoot), "manifests");

    private string BlobPath(string hash)
        => Path.Combine(_root, "blobs", hash[..2], hash);

    private static string WorkspaceKey(string root)
    {
        var normalized = Normalize(root);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) normalized = normalized.ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
    }

    private static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private static string SafePath(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var prefix = Normalize(root) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Checkpoint path escapes the workspace.");
        return full;
    }

    private static void SafeDelete(string root, string relative)
    {
        var target = SafePath(root, relative);
        if (File.Exists(target)) File.Delete(target);
    }

    private static long? CurrentSize(string root, string relative)
    {
        try
        {
            var path = SafePath(root, relative);
            return File.Exists(path) ? new FileInfo(path).Length : null;
        }
        catch { return null; }
    }

    private static string DefaultLabel(string kind, int turn) => kind switch
    {
        "before-turn" => $"Before turn {turn}",
        "after-turn" => $"After turn {turn}",
        "pre-restore" => "Safety checkpoint before restore",
        "manual" => "Manual checkpoint",
        _ => kind,
    };

    private static int LatestTurn(Session session)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            var e = session.ReadEvents(i, 1)[0];
            if (e.Type == SessionEventTypes.TurnStart) return SessionEventRead.TurnOf(e);
        }
        return 0;
    }

    private static int LatestTurnEndSeq(Session session)
    {
        for (var i = session.Seq - 1; i >= 0; i--)
        {
            if (session.ReadEvents(i, 1)[0].Type == SessionEventTypes.TurnEnd) return i;
        }
        return -1;
    }

    private static string GodId() => Guid.NewGuid().ToString("N")[..8];
}
