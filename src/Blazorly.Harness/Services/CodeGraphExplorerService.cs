using System.Collections.Concurrent;
using System.Diagnostics;
using Blazorly.Harness.Tools;
using Microsoft.Data.Sqlite;

namespace Blazorly.Harness.Services;

/// <summary>
/// Powers /api/codegraph.* for the /graph WebGL explorer by reading CodeGraph's per-workspace
/// SQLite index (.codegraph/codegraph.db) read-only, and driving index/sync through the shared
/// CodeGraph sidecar. UI positions live in our own database under the Blazorly home so we never
/// write into CodeGraph's database.
/// </summary>
public sealed partial class CodeGraphExplorerService : IAsyncDisposable
{
    private static readonly string[] ManifestFileNames =
    [
        "package.json", "pyproject.toml", "setup.py", "composer.json", "go.mod", "Cargo.toml",
        "pom.xml", "build.gradle", "build.gradle.kts", "Package.swift", "mix.exs",
    ];

    private static readonly HashSet<string> SkipDirs = new(StringComparer.Ordinal)
    {
        "node_modules", "vendor", "bin", "obj", "dist", "build", "target", "out", ".next", ".nuxt",
        "__pycache__", ".venv", "venv", "Pods", "DerivedData", ".gradle", ".idea", ".vs",
    };

    private readonly HarnessBootstrapper _harness;
    private readonly object _positionsLock = new();
    private bool _positionsReady;
    private CodeGraphSidecarService? _ownedSidecar;

    private sealed class IndexJob
    {
        public readonly object Gate = new();
        public bool Running;
        public string Status = "missing";
        public string Mode = "incremental";
        public string Phase = "Idle";
        public DateTimeOffset? StartedAt;
        public DateTimeOffset? CompletedAt;
        public string? Error;
        public CancellationTokenSource? Cts;
        public readonly List<string> Logs = [];
        public readonly List<string> StderrTail = [];
    }

    private sealed record CachedSnapshot(
        string Stamp,
        ProjectMap ProjectMap,
        List<(string Sf, string Tf, int Weight)> FilePairs,
        Dictionary<string, int> FileSymbolCounts,
        HashSet<string> ErrorFiles,
        Dictionary<string, string> FirstFileError,
        long IndexVersion);

    private readonly ConcurrentDictionary<string, IndexJob> _jobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CachedSnapshot> _snapshots = new(StringComparer.Ordinal);

    public CodeGraphExplorerService(HarnessBootstrapper harness)
    {
        _harness = harness;
        SQLitePCL.Batteries_V2.Init();
    }

    private CodeGraphSidecarService GetSidecar()
    {
        if (_harness.CodeGraph is { } shared) return shared;
        return _ownedSidecar ??= new CodeGraphSidecarService(CodeGraphOptions.FromEnvironment(
            _harness.DataDirectory, _harness.Settings.CodeGraphAutoInstall, _harness.Settings.CodeGraphCommand));
    }

    private bool IsEnabled => _harness.Settings.EnableCodeGraph
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BLAZORLY_CODEGRAPH"));

    public static string CodeGraphDbPath(string repoRoot)
        => Path.Combine(repoRoot, ".codegraph", "codegraph.db");

    private static bool HasUsableIndex(string dbPath)
    {
        if (!File.Exists(dbPath)) return false;
        try
        {
            using var conn = OpenRead(dbPath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'nodes'";
            return cmd.ExecuteScalar() is not null;
        }
        catch
        {
            return false;
        }
    }

    private static SqliteConnection OpenRead(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            Cache = SqliteCacheMode.Private,
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    public CodeGraphStatusDto GetStatus(string repoRoot)
    {
        repoRoot = Path.GetFullPath(repoRoot);
        var dbPath = CodeGraphDbPath(repoRoot);
        var sidecar = GetSidecar();
        var scStatus = sidecar.GetStatus();
        var hasIndex = HasUsableIndex(dbPath);
        var job = _jobs.GetValueOrDefault(repoRoot);

        string status;
        bool running;
        string phase;
        DateTimeOffset? startedAt = null;
        DateTimeOffset? completedAt = null;
        string? error = null;
        List<string> logs = [];
        List<string> stderrTail = [];
        string mode = "incremental";

        if (job is not null)
        {
            lock (job.Gate)
            {
                running = job.Running;
                status = job.Status;
                phase = job.Phase;
                startedAt = job.StartedAt;
                completedAt = job.CompletedAt;
                error = job.Error;
                logs = [.. job.Logs];
                stderrTail = [.. job.StderrTail];
                mode = job.Mode;
            }
        }
        else
        {
            running = false;
            status = hasIndex ? "ready" : "missing";
            phase = hasIndex ? "Ready" : "Not indexed";
            mode = hasIndex ? "incremental" : "full";
        }

        if (!running && status != "error" && scStatus.State == "provisioning")
        {
            status = hasIndex ? "ready" : "provisioning";
            phase = scStatus.Progress.Length > 0 ? scStatus.Progress : $"Downloading CodeGraph {scStatus.Version}…";
        }

        if (status == "ready" && !running) phase = "Ready";
        if (!running && status == "building") status = hasIndex ? "ready" : "missing";
        if (!IsEnabled && !running) status = hasIndex ? "ready" : "disabled";

        string? schemaVersion = null;
        string? commitSha = null;
        long indexVersion = 0;
        var counts = new CodeGraphCountsDto(0, 0, 0, 0, 0);
        var partials = new List<CodeGraphDiagnosticItem>();

        if (hasIndex)
        {
            try
            {
                var stamp = ComputeDbStamp(dbPath);
                indexVersion = stamp.Ticks;
                using var conn = OpenRead(dbPath);
                using (var meta = conn.CreateCommand())
                {
                    meta.CommandText = "SELECT key, value FROM project_metadata WHERE key IN ('indexed_with_version', 'indexed_with_extraction_version', 'indexed_at_commit')";
                    using var r = meta.ExecuteReader();
                    while (r.Read())
                    {
                        var k = r.GetString(0);
                        var v = r.GetString(1);
                        if (k == "indexed_with_extraction_version" && v.Length > 0) schemaVersion = v;
                        if (k == "indexed_at_commit" && v.Length > 0) commitSha = v;
                    }
                }

                using (var c = conn.CreateCommand())
                {
                    c.CommandText = "SELECT COUNT(*) FROM nodes WHERE kind NOT IN ('file', 'import')";
                    var symbols = Convert.ToInt32(c.ExecuteScalar());
                    c.CommandText = "SELECT COUNT(*) FROM edges";
                    var edges = Convert.ToInt32(c.ExecuteScalar());
                    c.CommandText = "SELECT COUNT(*) FROM nodes WHERE kind = 'route'";
                    var routes = Convert.ToInt32(c.ExecuteScalar());
                    c.CommandText = "SELECT path, substr(errors, 1, 400) FROM files WHERE errors IS NOT NULL AND errors <> '' AND errors <> '[]' LIMIT 60";
                    using var r = c.ExecuteReader();
                    while (r.Read())
                        partials.Add(new CodeGraphDiagnosticItem(r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1)));
                    var errCount = partials.Count;
                    if (errCount == 60)
                    {
                        c.CommandText = "SELECT COUNT(*) FROM files WHERE errors IS NOT NULL AND errors <> '' AND errors <> '[]'";
                        errCount = Convert.ToInt32(c.ExecuteScalar());
                    }
                    var projects = hasIndex ? GetSnapshot(repoRoot, dbPath).ProjectMap.Projects.Count : 0;
                    counts = new CodeGraphCountsDto(projects, symbols, edges, routes, errCount);
                }
            }
            catch (Exception ex)
            {
                logs.Add("Status query warning: " + ex.Message);
            }
        }

        var (currentSha, branch) = ReadGitHead(repoRoot);
        var headChanged = commitSha is not null && currentSha is not null
            && !commitSha.Equals(currentSha, StringComparison.OrdinalIgnoreCase);

        return new CodeGraphStatusDto(
            RepoRoot: repoRoot,
            SolutionPath: null,
            WorkerAvailable: IsEnabled,
            WorkerSource: sidecar.IsInstalled ? $"CodeGraph {scStatus.Version}" : scStatus.State == "provisioning" ? scStatus.Progress : $"CodeGraph {scStatus.Version} (auto-install)",
            Status: status,
            Running: running,
            HasIndex: hasIndex,
            SchemaVersion: schemaVersion,
            IndexVersion: indexVersion,
            Phase: phase,
            Done: null,
            Total: null,
            CurrentProject: Path.GetFileName(repoRoot.TrimEnd(Path.DirectorySeparatorChar)),
            Mode: mode,
            CommitSha: commitSha,
            CurrentCommitSha: currentSha,
            Branch: branch,
            HeadChanged: headChanged && hasIndex,
            StartedAt: startedAt?.ToString("O"),
            CompletedAt: completedAt?.ToString("O"),
            Counts: counts,
            PartialProjects: partials,
            RestoreNote: null,
            Error: error ?? (scStatus.State == "error" ? scStatus.Error : null),
            Logs: logs,
            StderrTail: stderrTail);
    }

    public CodeGraphStatusDto StartIndex(string repoRoot, string mode)
    {
        repoRoot = Path.GetFullPath(repoRoot);
        if (!IsEnabled)
            throw new InvalidOperationException("Code graph is disabled. Enable 'Code graph' in Settings → Capabilities first.");
        if (!Directory.Exists(repoRoot))
            throw new DirectoryNotFoundException($"Workspace folder '{repoRoot}' does not exist.");
        if (!CodeGraphSidecarService.IsSafeIndexRoot(repoRoot))
            throw new InvalidOperationException($"'{repoRoot}' is the filesystem root or home directory — open a project folder as the workspace.");

        var job = _jobs.GetOrAdd(repoRoot, _ => new IndexJob());
        lock (job.Gate)
        {
            if (job.Running)
                return GetStatus(repoRoot);

            job.Cts?.Dispose();
            job.Cts = new CancellationTokenSource();
            job.Running = true;
            job.Status = "building";
            job.Mode = mode == "full" ? "full" : "incremental";
            job.Phase = CodeGraphSidecarService.HasIndexFiles(repoRoot) && job.Mode == "incremental"
                ? "Syncing changed files…" : "Indexing project…";
            job.StartedAt = DateTimeOffset.UtcNow;
            job.CompletedAt = null;
            job.Error = null;
            job.Logs.Clear();
            job.StderrTail.Clear();
            job.Logs.Add($"[{DateTime.Now:HH:mm:ss}] Starting CodeGraph {job.Mode} index for {repoRoot}");
        }

        _ = Task.Run(() => RunIndexJobAsync(repoRoot, job));
        return GetStatus(repoRoot);
    }

    private async Task RunIndexJobAsync(string repoRoot, IndexJob job)
    {
        var ct = job.Cts!.Token;
        try
        {
            var sidecar = GetSidecar();
            var result = await sidecar.RunIndexAsync(repoRoot, job.Mode, line =>
            {
                lock (job.Gate)
                {
                    job.Logs.Add(line);
                    if (job.Logs.Count > 200) job.Logs.RemoveAt(0);
                }
            }, ct).ConfigureAwait(false);

            lock (job.Gate)
            {
                job.Logs.Add($"Completed in {result.ElapsedMs} ms ({result.Mode}).");
            }
            _snapshots.TryRemove(repoRoot, out _);
            lock (job.Gate)
            {
                job.Status = "ready";
                job.Phase = "Ready";
                job.CompletedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (job.Gate)
            {
                var has = CodeGraphSidecarService.HasIndexFiles(repoRoot);
                job.Status = has ? "ready" : "interrupted";
                job.Phase = "Cancelled";
                job.Logs.Add("Index cancelled by user.");
                job.CompletedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception ex)
        {
            lock (job.Gate)
            {
                job.Status = "error";
                job.Phase = "Failed";
                job.Error = ex.Message;
                job.StderrTail.Add(ex.Message);
                job.CompletedAt = DateTimeOffset.UtcNow;
            }
        }
        finally
        {
            lock (job.Gate) job.Running = false;
        }
    }

    public CodeGraphStatusDto CancelIndex(string repoRoot)
    {
        repoRoot = Path.GetFullPath(repoRoot);
        if (_jobs.TryGetValue(repoRoot, out var job))
        {
            CancellationTokenSource? cts;
            lock (job.Gate) cts = job.Cts;
            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        }
        return GetStatus(repoRoot);
    }

    private static DateTime ComputeDbStamp(string dbPath)
    {
        var db = new FileInfo(dbPath);
        var wal = new FileInfo(dbPath + "-wal");
        var dbTicks = db.Exists ? db.LastWriteTimeUtc.Ticks : 0;
        var walTicks = wal.Exists ? wal.LastWriteTimeUtc.Ticks + wal.Length : 0;
        return new DateTime(Math.Max(dbTicks, walTicks ^ (db.Length * 31)), DateTimeKind.Utc);
    }

    private static string StampString(string dbPath)
    {
        var db = new FileInfo(dbPath);
        var wal = new FileInfo(dbPath + "-wal");
        return $"{(db.Exists ? db.LastWriteTimeUtc.Ticks : 0)}:{(db.Exists ? db.Length : 0)}:{(wal.Exists ? wal.LastWriteTimeUtc.Ticks : 0)}:{(wal.Exists ? wal.Length : 0)}";
    }

    private static (string? Sha, string? Branch) ReadGitHead(string repoRoot)
    {
        try
        {
            if (!Directory.Exists(Path.Combine(repoRoot, ".git")) && !File.Exists(Path.Combine(repoRoot, ".git")))
                return (null, null);

            string? RunGit(string args)
            {
                using var p = new Process
                {
                    StartInfo = new ProcessStartInfo("git", args)
                    {
                        WorkingDirectory = repoRoot,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    },
                };
                p.Start();
                var outText = p.StandardOutput.ReadToEnd().Trim();
                if (!p.WaitForExit(1500)) { CodeGraphSidecarService.TryKillTree(p); return null; }
                return p.ExitCode == 0 && outText.Length > 0 ? outText : null;
            }

            return (RunGit("rev-parse HEAD"), RunGit("rev-parse --abbrev-ref HEAD"));
        }
        catch
        {
            return (null, null);
        }
    }

    private string PositionsDbPath => Path.Combine(_harness.DataDirectory, "codegraph", "ui-positions.db");

    private void EnsurePositionsDb()
    {
        if (_positionsReady) return;
        lock (_positionsLock)
        {
            if (_positionsReady) return;
            Directory.CreateDirectory(Path.GetDirectoryName(PositionsDbPath)!);
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = PositionsDbPath,
                Pooling = false,
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS positions (
                    repo_root TEXT NOT NULL,
                    scope TEXT NOT NULL,
                    node_id TEXT NOT NULL,
                    x REAL NOT NULL,
                    y REAL NOT NULL,
                    PRIMARY KEY (repo_root, scope, node_id)
                );
                """;
            cmd.ExecuteNonQuery();
            _positionsReady = true;
        }
    }

    private SqliteConnection OpenPositions()
    {
        EnsurePositionsDb();
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = PositionsDbPath,
            Pooling = false,
        }.ToString());
        conn.Open();
        return conn;
    }

    public int SavePositions(string repoRoot, string scope, IReadOnlyList<(string Id, double X, double Y)> positions)
    {
        if (positions.Count == 0) return 0;
        scope = string.IsNullOrWhiteSpace(scope) ? "explorer" : scope;
        var saved = 0;
        lock (_positionsLock)
        {
            using var conn = OpenPositions();
            using var tx = conn.BeginTransaction();
            foreach (var (id, x, y) in positions.Take(2000))
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO positions (repo_root, scope, node_id, x, y) VALUES (@r, @s, @id, @x, @y)
                    ON CONFLICT(repo_root, scope, node_id) DO UPDATE SET x = excluded.x, y = excluded.y
                    """;
                cmd.Parameters.AddWithValue("@r", repoRoot);
                cmd.Parameters.AddWithValue("@s", scope);
                cmd.Parameters.AddWithValue("@id", id);
                cmd.Parameters.AddWithValue("@x", x);
                cmd.Parameters.AddWithValue("@y", y);
                saved += cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return saved;
    }

    public int ResetPositions(string repoRoot, string scope)
    {
        scope = string.IsNullOrWhiteSpace(scope) ? "explorer" : scope;
        lock (_positionsLock)
        {
            using var conn = OpenPositions();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM positions WHERE repo_root = @r AND scope = @s";
            cmd.Parameters.AddWithValue("@r", repoRoot);
            cmd.Parameters.AddWithValue("@s", scope);
            return cmd.ExecuteNonQuery();
        }
    }

    private Dictionary<string, (double X, double Y)> LoadSavedPositions(string repoRoot, string scope)
    {
        var result = new Dictionary<string, (double, double)>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(scope)) return result;
        try
        {
            lock (_positionsLock)
            {
                using var conn = OpenPositions();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT node_id, x, y FROM positions WHERE repo_root = @r AND scope = @s";
                cmd.Parameters.AddWithValue("@r", repoRoot);
                cmd.Parameters.AddWithValue("@s", scope);
                using var r = cmd.ExecuteReader();
                while (r.Read()) result[r.GetString(0)] = (r.GetDouble(1), r.GetDouble(2));
            }
        }
        catch
        {
            // Positions are best-effort; layout falls back to computed coordinates.
        }
        return result;
    }

    internal static string DirOf(string relativeFile)
    {
        var norm = relativeFile.Replace('\\', '/');
        var idx = norm.LastIndexOf('/');
        return idx <= 0 ? "" : norm[..idx];
    }

    private sealed class ProjectMap
    {
        public required Dictionary<string, ProjectInfo> ProjectsByKey;
        public required List<ProjectInfo> Projects;
        public required Dictionary<string, string> DirToProjectKey;
        public required HashSet<string> ManifestDirs;

        public string ProjectKeyForDir(string dir)
            => DirToProjectKey.TryGetValue(dir, out var pk) ? pk : "";

        public ProjectInfo ProjectForKey(string key) => ProjectsByKey[key];
    }

    private sealed record ProjectInfo(string Key, string Id, string Label, string RelDir, string FullDir);

    private static ProjectMap BuildProjectMap(string repoRoot, IEnumerable<string> filePaths)
    {
        var manifestDirs = FindManifestDirs(repoRoot);
        var repoName = Path.GetFileName(repoRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(repoName)) repoName = repoRoot;

        var dirs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fp in filePaths) dirs.Add(DirOf(fp));

        var dirToProject = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in dirs)
        {
            string? found = null;
            if (manifestDirs.Count > 0)
            {
                var probe = dir;
                while (true)
                {
                    if (manifestDirs.Contains(probe)) { found = probe; break; }
                    if (probe.Length == 0) break;
                    probe = DirOf(probe);
                }
            }
            if (found is null)
            {
                var idx = dir.IndexOf('/');
                found = idx > 0 ? dir[..idx] : dir;
            }
            dirToProject[dir] = found;
        }

        var keys = new HashSet<string>(dirToProject.Values, StringComparer.Ordinal);
        var projects = new Dictionary<string, ProjectInfo>(StringComparer.Ordinal);
        foreach (var key in keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            var label = key.Length == 0 ? repoName : key[(key.LastIndexOf('/') + 1)..];
            var fullDir = key.Length == 0 ? repoRoot : Path.Combine(repoRoot, key);
            projects[key] = new ProjectInfo(key, "proj:" + key, label, key, fullDir);
        }

        return new ProjectMap
        {
            ProjectsByKey = projects,
            Projects = projects.Values.ToList(),
            DirToProjectKey = dirToProject,
            ManifestDirs = manifestDirs,
        };
    }

    private static HashSet<string> FindManifestDirs(string repoRoot)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string Full, string Rel, int Depth)>();
        queue.Enqueue((repoRoot, "", 0));
        var visited = 0;

        while (queue.Count > 0 && visited < 25_000)
        {
            var (full, rel, depth) = queue.Dequeue();
            visited++;

            try
            {
                var hasManifest = false;
                foreach (var name in ManifestFileNames)
                {
                    if (File.Exists(Path.Combine(full, name))) { hasManifest = true; break; }
                }
                if (!hasManifest)
                {
                    foreach (var ext in new[] { "*.csproj", "*.fsproj", "*.vbproj" })
                    {
                        if (Directory.EnumerateFiles(full, ext, SearchOption.TopDirectoryOnly).Any())
                        {
                            hasManifest = true;
                            break;
                        }
                    }
                }
                if (hasManifest) result.Add(rel);
            }
            catch
            {
                // Unreadable directory — skip.
            }

            if (depth >= 4) continue;
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(full))
                {
                    var name = Path.GetFileName(sub);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (name.StartsWith('.') && name != ".") continue;
                    if (SkipDirs.Contains(name)) continue;
                    var subRel = rel.Length == 0 ? name : rel + "/" + name;
                    queue.Enqueue((sub, subRel, depth + 1));
                }
            }
            catch
            {
                // Ignore directory enumeration errors.
            }
        }
        return result;
    }

    private CachedSnapshot GetSnapshot(string repoRoot, string dbPath)
    {
        var stamp = StampString(dbPath);
        if (_snapshots.TryGetValue(repoRoot, out var cached) && cached.Stamp == stamp)
            return cached;

        var snap = BuildSnapshot(repoRoot, dbPath, stamp);
        _snapshots[repoRoot] = snap;
        return snap;
    }

    private CachedSnapshot BuildSnapshot(string repoRoot, string dbPath, string stamp)
    {
        var projectMap = BuildProjectMap(repoRoot, []);
        var fileSymbolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var errorFiles = new HashSet<string>(StringComparer.Ordinal);
        var firstFileError = new Dictionary<string, string>(StringComparer.Ordinal);
        var filePairs = new List<(string Sf, string Tf, int Weight)>();
        long indexVersion = ComputeDbStamp(dbPath).Ticks;

        using (var conn = OpenRead(dbPath))
        {
            var allFiles = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT path, errors FROM files WHERE COALESCE(generated, 0) = 0";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var path = r.GetString(0);
                    allFiles.Add(path);
                    if (!r.IsDBNull(1))
                    {
                        var err = r.GetString(1);
                        if (err.Length > 2)
                        {
                            errorFiles.Add(path);
                            firstFileError[path] = err.Length > 240 ? err[..240] + "…" : err;
                        }
                    }
                }
            }

            projectMap = BuildProjectMap(repoRoot, allFiles);

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT nodes.file_path, COUNT(*)
                    FROM nodes
                    JOIN files f ON f.path = nodes.file_path AND COALESCE(f.generated, 0) = 0
                    WHERE nodes.kind NOT IN ('file', 'import')
                    GROUP BY nodes.file_path
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read()) fileSymbolCounts[r.GetString(0)] = r.GetInt32(1);
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandTimeout = 30;
                cmd.CommandText = """
                    SELECT s.file_path AS sf, t.file_path AS tf, COUNT(*) AS w
                    FROM edges e
                    JOIN nodes s ON s.id = e.source
                    JOIN nodes t ON t.id = e.target
                    JOIN files fs ON fs.path = s.file_path AND COALESCE(fs.generated, 0) = 0
                    JOIN files ft ON ft.path = t.file_path AND COALESCE(ft.generated, 0) = 0
                    WHERE e.kind IN ('calls', 'imports', 'instantiates', 'extends', 'implements')
                      AND s.file_path <> t.file_path
                    GROUP BY s.file_path, t.file_path
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read()) filePairs.Add((r.GetString(0), r.GetString(1), r.GetInt32(2)));
            }
        }

        return new CachedSnapshot(stamp, projectMap, filePairs, fileSymbolCounts, errorFiles, firstFileError, indexVersion);
    }

    private static string EscapeLike(string value)
        => value.Replace("!", "!!", StringComparison.Ordinal)
            .Replace("%", "!%", StringComparison.Ordinal)
            .Replace("_", "!_", StringComparison.Ordinal);

    private static string BuildMods(bool isStatic, bool isAbstract, string? visibility)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(visibility)) parts.Add(visibility);
        if (isStatic) parts.Add("static");
        if (isAbstract) parts.Add("abstract");
        return string.Join(" ", parts);
    }

    private static (string Method, string Pattern) SplitRouteName(string name)
    {
        var trimmed = name.Trim();
        var idx = trimmed.IndexOf(' ');
        if (idx > 0)
        {
            var verb = trimmed[..idx];
            if (verb.All(char.IsLetter) && verb.Length <= 10)
                return (verb.ToUpperInvariant(), trimmed[(idx + 1)..].Trim());
        }
        return ("PAGE", trimmed);
    }

    private sealed class DegreeInfo
    {
        public int InCalls, OutCalls, InAll, OutAll;
    }

    private static void FillDegrees(SqliteConnection conn, IList<string> nodeIds, Dictionary<string, DegreeInfo> map)
    {
        foreach (var id in nodeIds)
            if (!map.ContainsKey(id)) map[id] = new DegreeInfo();

        foreach (var chunk in nodeIds.Chunk(400))
        {
            using (var cmd = conn.CreateCommand())
            {
                var pars = new List<string>(chunk.Length);
                for (var i = 0; i < chunk.Length; i++)
                {
                    var p = "@p" + i;
                    pars.Add(p);
                    cmd.Parameters.AddWithValue(p, chunk[i]);
                }
                cmd.CommandText = $"""
                    SELECT source AS id,
                           SUM(CASE WHEN kind IN ('calls', 'instantiates') THEN 1 ELSE 0 END) AS c,
                           COUNT(*) AS a
                    FROM edges
                    WHERE kind <> 'contains' AND source IN ({string.Join(",", pars)})
                    GROUP BY source
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetString(0);
                    if (!map.TryGetValue(id, out var d)) continue;
                    d.OutCalls = Convert.ToInt32(r.GetValue(1));
                    d.OutAll = r.GetInt32(2);
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                var pars = new List<string>(chunk.Length);
                for (var i = 0; i < chunk.Length; i++)
                {
                    var p = "@p" + i;
                    pars.Add(p);
                    cmd.Parameters.AddWithValue(p, chunk[i]);
                }
                cmd.CommandText = $"""
                    SELECT target AS id,
                           SUM(CASE WHEN kind IN ('calls', 'instantiates') THEN 1 ELSE 0 END) AS c,
                           COUNT(*) AS a
                    FROM edges
                    WHERE kind <> 'contains' AND target IN ({string.Join(",", pars)})
                    GROUP BY target
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetString(0);
                    if (!map.TryGetValue(id, out var d)) continue;
                    d.InCalls = Convert.ToInt32(r.GetValue(1));
                    d.InAll = r.GetInt32(2);
                }
            }
        }
    }

    private sealed record RawNode(
        string Id, string Kind, string Name, string QualifiedName, string FilePath, int StartLine,
        string? Signature, string? Visibility, bool IsStatic, bool IsAbstract)
    {
        public string ContainerId = "";

        public string ProjectOf(ProjectMap map)
        {
            var dir = DirOf(FilePath);
            return map.ProjectsByKey.TryGetValue(map.ProjectKeyForDir(dir), out var p) ? p.Label : dir;
        }
    }

    private static RawNode ReadRawNode(SqliteDataReader r, int offset = 0)
        => new(
            r.GetString(offset),
            r.GetString(offset + 1),
            r.GetString(offset + 2),
            r.GetString(offset + 3),
            r.GetString(offset + 4),
            r.GetInt32(offset + 5),
            r.IsDBNull(offset + 6) ? null : r.GetString(offset + 6),
            r.IsDBNull(offset + 7) ? null : r.GetString(offset + 7),
            !r.IsDBNull(offset + 8) && r.GetInt32(offset + 8) != 0,
            !r.IsDBNull(offset + 9) && r.GetInt32(offset + 9) != 0);

    private const string RawNodeColumns =
        "id, kind, name, qualified_name, file_path, start_line, signature, visibility, is_static, is_abstract";

    public async ValueTask DisposeAsync()
    {
        if (_ownedSidecar is not null)
        {
            await _ownedSidecar.DisposeAsync().ConfigureAwait(false);
            _ownedSidecar = null;
        }
    }
}
