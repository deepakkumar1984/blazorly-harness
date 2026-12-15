using System.Collections.Concurrent;
using System.Text.Json;
using Blazorly.Harness.Core;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Api;

/// <summary>
/// Incremental per-session ConversationFolder cache so repeated HTTP snapshot fetches during
/// streaming cost O(new events) rather than re-folding the entire session log every request.
/// </summary>
public sealed class SessionSnapshotCache
{
    private const int MaxCachedSessions = 64;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed class Entry(Session session, ConversationFolder folder, int retention)
    {
        public readonly object Gate = new();
        public Session Session = session;
        public ConversationFolder Folder = folder;
        public int Retention = retention;
        public long LastTouched = Environment.TickCount64;
    }

    public ConversationSnapshot Snapshot(ConversationAssembler assembler, Session session, Agent? agent, int take)
    {
        var desiredRetention = Math.Clamp(take, 1, 50_000);
        var entry = _entries.GetOrAdd(session.Id, _ =>
        {
            var initialRetention = Math.Max(desiredRetention, ConversationFolder.DefaultRetention);
            return new Entry(session, assembler.CreateFolder(session, initialRetention), initialRetention);
        });

        ConversationSnapshot snapshot;
        lock (entry.Gate)
        {
            if (!ReferenceEquals(entry.Session, session) || desiredRetention > entry.Retention)
            {
                var nextRetention = Math.Max(desiredRetention, ConversationFolder.DefaultRetention);
                entry.Session = session;
                entry.Retention = nextRetention;
                entry.Folder = assembler.CreateFolder(session, nextRetention);
            }
            entry.LastTouched = Environment.TickCount64;
            snapshot = entry.Folder.Update(agent);
        }

        if (_entries.Count > MaxCachedSessions)
        {
            var oldest = _entries.OrderBy(kv => kv.Value.LastTouched).Take(_entries.Count - MaxCachedSessions).Select(kv => kv.Key).ToArray();
            foreach (var key in oldest) _entries.TryRemove(key, out _);
        }

        return snapshot;
    }

    public void Evict(string sessionId) => _entries.TryRemove(sessionId, out _);

    public void InvalidateContext(string? sessionId = null)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            if (_entries.TryGetValue(sessionId, out var entry))
            {
                lock (entry.Gate) entry.Folder.InvalidateContext();
            }
            return;
        }
        foreach (var entry in _entries.Values)
        {
            lock (entry.Gate) entry.Folder.InvalidateContext();
        }
    }
}

internal static class ApiHelpers
{
    public const string UnfiledWorkspaceId = "unfiled";

    public static async Task<(T? Body, IResult? Error)> ReadJsonAsync<T>(HttpContext http, bool optional = false)
    {
        var hasBody = http.Request.ContentLength is > 0 || http.Request.Headers.TransferEncoding.Count > 0;
        if (!hasBody)
            return optional ? (default, null) : (default, Results.BadRequest(new { error = "request body is required" }));
        try
        {
            var body = await http.Request.ReadFromJsonAsync<T>(http.RequestAborted);
            if (body is null && !optional)
                return (default, Results.BadRequest(new { error = "request body is required" }));
            return (body, null);
        }
        catch (JsonException ex)
        {
            return (default, Results.BadRequest(new { error = $"invalid JSON body: {ex.Message}" }));
        }
    }

    /// <summary>
    /// Resolves a workspace root from workspaceId or an explicit root path.
    /// Explicitly rejects roots that do not match a registered workspace or a known session cwd,
    /// preventing file/git/run APIs from escaping into arbitrary host directories.
    /// </summary>
    public static (string? Root, Workspace? Workspace, IResult? Error) ResolveWorkspaceRoot(
        SessionFacade facade, string? workspaceId, string? root)
    {
        if (!string.IsNullOrWhiteSpace(workspaceId))
        {
            var ws = facade.Harness.Workspaces.Get(workspaceId.Trim());
            if (ws is null)
                return (null, null, Results.NotFound(new { error = $"workspace '{workspaceId}' was not found" }));
            return (WorkspaceFiles.NormalizeRoot(ws.Root), ws, null);
        }

        if (!string.IsNullOrWhiteSpace(root))
        {
            string normalized;
            try { normalized = WorkspaceFiles.NormalizeRoot(root.Trim()); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return (null, null, Results.BadRequest(new { error = $"invalid workspace path: {ex.Message}" }));
            }

            var registered = facade.Workspaces().FirstOrDefault(w => WorkspaceFiles.SameRoot(w.Root, normalized));
            if (registered is not null)
                return (WorkspaceFiles.NormalizeRoot(registered.Root), registered, null);

            var matchingSession = facade.LiveSessions()
                .FirstOrDefault(s => s.Header.Cwd is { Length: > 0 } cwd && WorkspaceFiles.SameRoot(cwd, normalized));
            if (matchingSession is not null)
                return (normalized, null, null);

            return (null, null, Results.Json(
                new { error = "path does not match a registered workspace" },
                statusCode: StatusCodes.Status403Forbidden));
        }

        return (null, null, Results.BadRequest(new { error = "workspaceId or root is required" }));
    }

    public static IResult MapError(Exception ex) => ex switch
    {
        WorkspaceConflictException => Results.Conflict(new { error = ex.Message, conflict = true }),
        GitNotRepositoryException => Results.BadRequest(new { error = ex.Message, notRepository = true }),
        HarnessException hx when hx.Code is "SESSION_NOT_FOUND" or "UNKNOWN_PROJECTION" or "NO_PERSISTENCE"
            => Results.NotFound(new { error = hx.Message, code = hx.Code }),
        HarnessException hx => Results.BadRequest(new { error = hx.Message, code = hx.Code }),
        UnauthorizedAccessException => Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status403Forbidden),
        KeyNotFoundException => Results.NotFound(new { error = ex.Message }),
        InvalidOperationException or ArgumentException or IOException or TimeoutException or System.ComponentModel.Win32Exception
            => Results.BadRequest(new { error = ex.Message }),
        _ => Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status500InternalServerError),
    };

    /// <summary>Masks an API key for safe display in settings responses (never returns plaintext).</summary>
    public static string MaskSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret)) return "";
        var trimmed = secret.Trim();
        if (trimmed.Length <= 8) return "••••";
        var prefixLen = trimmed.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) ? 5 : 3;
        return $"{trimmed[..prefixLen]}…{trimmed[^4..]}";
    }

    public sealed record OutlineItem(int Level, string Text);

    public sealed record DocumentDto(string Title, string Markdown, string Preview, IReadOnlyList<OutlineItem> Outline);

    public sealed record InteractionDto(
        string Id,
        string SessionId,
        string Kind,
        string? ToolName,
        string? Reason,
        IReadOnlyList<AskQuestion>? Questions,
        DocumentDto? Document);

    public static InteractionDto ToInteractionDto(PendingInteraction interaction)
        => new(
            interaction.Id,
            interaction.SessionId,
            interaction.Kind,
            interaction.ToolName,
            interaction.Reason,
            interaction.Questions,
            interaction.Document is { } doc
                ? new DocumentDto(doc.Title, doc.Markdown, PreviewOf(doc.Markdown), OutlineOf(doc.Markdown))
                : null);

    public static IReadOnlyList<OutlineItem> OutlineOf(string markdown)
    {
        var outline = new List<OutlineItem>();
        var inFence = false;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r').TrimStart();
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence) continue;
            var level = 0;
            while (level < line.Length && line[level] == '#') level++;
            if (level is < 1 or > 4 || level + 1 >= line.Length || line[level] != ' ') continue;
            var text = line[(level + 1)..].Trim();
            if (text.Length > 0) outline.Add(new OutlineItem(level, text));
        }
        return outline;
    }

    public static string PreviewOf(string markdown, int maxChars = 320)
    {
        var inFence = false;
        var lines = new List<string>();
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }
            if (inFence || line.Length == 0) continue;
            lines.Add(line.TrimStart('#').Trim());
            if (lines.Count == 3) break;
        }
        var preview = string.Join("  …  ", lines);
        return preview.Length <= maxChars ? preview : preview[..maxChars] + "…";
    }
}
