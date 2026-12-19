using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Blazorly.Harness.Core.Playbooks;

public static class PlaybookStatus
{
    public const string Proposed = "proposed";
    public const string Adopted = "adopted";
    public const string Rejected = "rejected";
}

public sealed record PlaybookEvidenceRef(
    string SessionId,
    int EvidenceSeq,
    string Title,
    string? Command,
    bool Passed,
    long CapturedAt,
    int Turn);

public sealed record PlaybookGate(
    bool Passed,
    int? ExitCode,
    string Output,
    long DurationMs,
    long RanAt,
    string TreeHash);

public sealed record PlaybookRecord(
    string Id,
    string WorkspaceRoot,
    string Title,
    string Rule,
    string? Command,
    string Kind,
    string Status,
    string Source,
    long CreatedAt,
    long UpdatedAt,
    long? AdoptedAt,
    IReadOnlyList<PlaybookEvidenceRef> Evidence,
    PlaybookGate? Gate,
    int UseCount);

/// <summary>
/// Durable workspace playbooks under &lt;home&gt;/playbooks.json. Playbooks are earned from
/// receipt evidence (not model claims), gated by a fresh command run, and can be revoked.
/// </summary>
public sealed class PlaybookStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private Store _store = new();

    private sealed class Store
    {
        public int Version { get; set; } = 1;
        public List<PlaybookRecord> Playbooks { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public PlaybookStore(string home)
    {
        _path = Path.Combine(home, "playbooks.json");
        Load();
    }

    public IReadOnlyList<PlaybookRecord> List(string workspaceRoot)
    {
        var root = Normalize(workspaceRoot);
        lock (_gate)
        {
            return _store.Playbooks.Where(p => Same(p.WorkspaceRoot, root))
                .OrderBy(p => StatusRank(p.Status)).ThenByDescending(p => p.UpdatedAt).ToList();
        }
    }

    public IReadOnlyList<PlaybookRecord> Adopted(string workspaceRoot)
        => List(workspaceRoot).Where(p => p.Status == PlaybookStatus.Adopted).ToList();

    public PlaybookRecord? Get(string workspaceRoot, string id)
    {
        lock (_gate) return _store.Playbooks.FirstOrDefault(p => p.Id == id && Same(p.WorkspaceRoot, workspaceRoot));
    }

    /// <summary>Adds new evidence to a proposal (or adopted playbook) and returns the record.</summary>
    public PlaybookRecord? Upsert(string workspaceRoot, string title, string rule, string command,
        IEnumerable<PlaybookEvidenceRef> evidence)
    {
        var root = Normalize(workspaceRoot);
        var id = IdFor(root, command);
        lock (_gate)
        {
            var record = _store.Playbooks.FirstOrDefault(p => p.Id == id);
            if (record?.Status == PlaybookStatus.Rejected) return record;
            var refs = (record?.Evidence ?? []).Concat(evidence)
                .GroupBy(e => (e.SessionId, e.EvidenceSeq)).Select(g => g.First())
                .OrderByDescending(e => e.CapturedAt).Take(20).ToList();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (record is null)
            {
                record = new PlaybookRecord(
                    id, root, title, rule, command, "verify-command", PlaybookStatus.Proposed,
                    "evidence", now, now, null, refs, null, refs.Count(e => e.Passed));
                _store.Playbooks.Add(record);
            }
            else
            {
                record = record with
                {
                    Title = title, Rule = rule, Evidence = refs, UpdatedAt = now,
                    UseCount = refs.Count(e => e.Passed),
                };
                Replace(record);
            }
            Save();
            return record;
        }
    }

    public PlaybookRecord? SetGate(string workspaceRoot, string id, PlaybookGate gate)
    {
        lock (_gate)
        {
            var record = _store.Playbooks.FirstOrDefault(p => p.Id == id && Same(p.WorkspaceRoot, workspaceRoot));
            if (record is null) return null;
            var updated = record with { Gate = gate, UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            Replace(updated);
            Save();
            return updated;
        }
    }

    public PlaybookRecord? SetStatus(string workspaceRoot, string id, string status)
    {
        if (status is not (PlaybookStatus.Proposed or PlaybookStatus.Adopted or PlaybookStatus.Rejected))
            throw new ArgumentException("unknown playbook status");
        lock (_gate)
        {
            var record = _store.Playbooks.FirstOrDefault(p => p.Id == id && Same(p.WorkspaceRoot, workspaceRoot));
            if (record is null) return null;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var updated = record with
            {
                Status = status,
                UpdatedAt = now,
                AdoptedAt = status == PlaybookStatus.Adopted ? now : null,
            };
            Replace(updated);
            Save();
            return updated;
        }
    }

    public static string IdFor(string workspaceRoot, string command)
    {
        var key = Normalize(workspaceRoot).ToLowerInvariant() + "|verify-command|" + command.Trim();
        return "pb_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant()[..20];
    }

    private void Replace(PlaybookRecord record)
    {
        var index = _store.Playbooks.FindIndex(p => p.Id == record.Id);
        if (index >= 0) _store.Playbooks[index] = record;
        else _store.Playbooks.Add(record);
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_path))
                _store = JsonSerializer.Deserialize<Store>(File.ReadAllText(_path), Json) ?? new Store();
        }
        catch
        {
            _store = new Store();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_store, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    private static int StatusRank(string status) => status switch
    {
        PlaybookStatus.Adopted => 0,
        PlaybookStatus.Proposed => 1,
        _ => 2,
    };

    private static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private static bool Same(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(Normalize(left), Normalize(right), comparison);
    }
}
