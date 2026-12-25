using System.Text.Json;
using Blazorly.Harness.Tools;
using Microsoft.Data.Sqlite;

namespace Blazorly.Harness.Services;

public sealed partial class CodeGraphExplorerService
{
    private const string SymbolFilterN =
        "n.kind NOT IN ('file', 'import') AND NOT EXISTS (SELECT 1 FROM files f WHERE f.path = n.file_path AND COALESCE(f.generated, 0) = 1)";

    private const string RawNodeColumnsN =
        "n.id, n.kind, n.name, n.qualified_name, n.file_path, n.start_line, n.signature, n.visibility, n.is_static, n.is_abstract";

    private static readonly Dictionary<string, string> UiToSqlEdgeKind = new(StringComparer.Ordinal)
    {
        ["Call"] = "calls",
        ["Instantiate"] = "instantiates",
        ["Implement"] = "implements",
        ["Inherit"] = "extends",
        ["References"] = "references",
        ["Imports"] = "imports",
    };

    private static readonly Dictionary<string, string> SqlToUiEdgeKind = new(StringComparer.Ordinal)
    {
        ["calls"] = "Call",
        ["instantiates"] = "Instantiate",
        ["implements"] = "Implement",
        ["extends"] = "Inherit",
        ["references"] = "References",
        ["imports"] = "Imports",
        ["contains"] = "Member",
    };

    public GraphArchResponseDto GetArchitecture(string repoRoot, string? level, string? moduleFilter)
    {
        var dbPath = CodeGraphDbPath(repoRoot);
        if (!HasUsableIndex(dbPath))
            throw new InvalidOperationException("No code graph index exists yet for this workspace — click Build index first.");

        var normLevel = level switch { "module" => "module", "types" => "types", _ => "project" };
        var snap = GetSnapshot(repoRoot, dbPath);
        var map = snap.ProjectMap;

        return normLevel switch
        {
            "module" => BuildModuleArchitecture(repoRoot, snap, moduleFilter),
            "types" => BuildTypesArchitecture(repoRoot, snap, moduleFilter, dbPath),
            _ => BuildProjectArchitecture(repoRoot, snap),
        };
    }

    private GraphArchResponseDto BuildProjectArchitecture(string repoRoot, CachedSnapshot snap)
    {
        var map = snap.ProjectMap;
        var fileToProjKey = new Dictionary<string, string>(StringComparer.Ordinal);
        string ProjKeyOf(string file)
        {
            if (fileToProjKey.TryGetValue(file, out var pk)) return pk;
            pk = map.ProjectKeyForDir(DirOf(file));
            fileToProjKey[file] = pk;
            return pk;
        }

        var symbolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (file, count) in snap.FileSymbolCounts)
        {
            var pk = ProjKeyOf(file);
            symbolCounts[pk] = symbolCounts.GetValueOrDefault(pk) + count;
        }

        var errorCountByProj = new Dictionary<string, int>(StringComparer.Ordinal);
        var sampleDiagByProj = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ef in snap.ErrorFiles)
        {
            var pk = ProjKeyOf(ef);
            errorCountByProj[pk] = errorCountByProj.GetValueOrDefault(pk) + 1;
            if (!sampleDiagByProj.ContainsKey(pk)) sampleDiagByProj[pk] = snap.FirstFileError.GetValueOrDefault(ef, "");
        }

        var pairWeights = new Dictionary<(string Src, string Dst), int>();
        foreach (var (sf, tf, w) in snap.FilePairs)
        {
            var ps = ProjKeyOf(sf);
            var pd = ProjKeyOf(tf);
            if (ps == pd) continue;
            pairWeights[(ps, pd)] = pairWeights.GetValueOrDefault((ps, pd)) + w;
        }

        var selected = map.Projects
            .Where(p => symbolCounts.GetValueOrDefault(p.Key) > 0 || pairWeights.Keys.Any(k => k.Src == p.Key || k.Dst == p.Key))
            .OrderByDescending(p => symbolCounts.GetValueOrDefault(p.Key))
            .Take(250)
            .ToList();
        var selectedKeys = new HashSet<string>(selected.Select(p => p.Key), StringComparer.Ordinal);

        var inW = new Dictionary<string, int>(StringComparer.Ordinal);
        var outW = new Dictionary<string, int>(StringComparer.Ordinal);
        var edges = new List<GraphEdgeDto>();
        foreach (var ((s, d), w) in pairWeights)
        {
            if (!selectedKeys.Contains(s) || !selectedKeys.Contains(d)) continue;
            edges.Add(new GraphEdgeDto("proj:" + s, "proj:" + d, "Architecture", w));
            inW[d] = inW.GetValueOrDefault(d) + w;
            outW[s] = outW.GetValueOrDefault(s) + w;
        }

        var nodes = selected.Select(p => new GraphArchNodeDto(
            p.Id, p.Label, "project", p.RelDir.Length == 0 ? "workspace root" : p.RelDir,
            symbolCounts.GetValueOrDefault(p.Key), 1,
            errorCountByProj.GetValueOrDefault(p.Key) > 0,
            sampleDiagByProj.GetValueOrDefault(p.Key),
            null, null,
            inW.GetValueOrDefault(p.Key), outW.GetValueOrDefault(p.Key), 0, 0, 0)).ToList();

        var scope = "arch:project:";
        return FinishArchLayout("project", null, scope, nodes, edges, snap.IndexVersion, 560, 170, LoadSavedPositions(repoRoot, scope));
    }

    private GraphArchResponseDto BuildModuleArchitecture(string repoRoot, CachedSnapshot snap, string? moduleFilter)
    {
        var map = snap.ProjectMap;
        string? projKeyFilter = null;
        if (!string.IsNullOrWhiteSpace(moduleFilter))
        {
            var raw = moduleFilter.StartsWith("proj:", StringComparison.Ordinal) ? moduleFilter[5..] : moduleFilter;
            if (map.ProjectsByKey.ContainsKey(raw))
                projKeyFilter = raw;
            else
            {
                var byLabel = map.Projects.FirstOrDefault(p => p.Label == raw);
                if (byLabel is not null) projKeyFilter = byLabel.Key;
            }
        }

        var fileToDir = new Dictionary<string, string>(StringComparer.Ordinal);
        string DirOfCached(string f)
        {
            if (fileToDir.TryGetValue(f, out var d)) return d;
            d = DirOf(f);
            fileToDir[f] = d;
            return d;
        }

        var dirSymbols = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (file, count) in snap.FileSymbolCounts)
        {
            var dir = DirOfCached(file);
            dirSymbols[dir] = dirSymbols.GetValueOrDefault(dir) + count;
        }

        var dirProjKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in dirSymbols.Keys)
            dirProjKey[dir] = map.ProjectKeyForDir(dir);

        var errorCountByDir = new Dictionary<string, int>(StringComparer.Ordinal);
        var sampleDiagByDir = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ef in snap.ErrorFiles)
        {
            var dir = DirOfCached(ef);
            errorCountByDir[dir] = errorCountByDir.GetValueOrDefault(dir) + 1;
            if (!sampleDiagByDir.ContainsKey(dir)) sampleDiagByDir[dir] = snap.FirstFileError.GetValueOrDefault(ef, "");
        }

        var pairWeights = new Dictionary<(string Src, string Dst), int>();
        foreach (var (sf, tf, w) in snap.FilePairs)
        {
            var ds = DirOfCached(sf);
            var dd = DirOfCached(tf);
            if (ds == dd) continue;
            pairWeights[(ds, dd)] = pairWeights.GetValueOrDefault((ds, dd)) + w;
        }

        IEnumerable<string> candidateDirs = dirSymbols.Where(kv => kv.Value > 0).Select(kv => kv.Key);
        if (projKeyFilter is not null)
            candidateDirs = candidateDirs.Where(d => dirProjKey.GetValueOrDefault(d) == projKeyFilter);

        var selectedDirs = candidateDirs
            .OrderByDescending(d => dirSymbols.GetValueOrDefault(d))
            .Take(projKeyFilter is not null ? 500 : 250)
            .ToList();
        var selectedSet = new HashSet<string>(selectedDirs, StringComparer.Ordinal);

        var inW = new Dictionary<string, int>(StringComparer.Ordinal);
        var outW = new Dictionary<string, int>(StringComparer.Ordinal);
        var edges = new List<GraphEdgeDto>();
        foreach (var ((s, d), w) in pairWeights)
        {
            if (!selectedSet.Contains(s) || !selectedSet.Contains(d)) continue;
            edges.Add(new GraphEdgeDto("mod:" + s, "mod:" + d, "Architecture", w));
            inW[d] = inW.GetValueOrDefault(d) + w;
            outW[s] = outW.GetValueOrDefault(s) + w;
        }

        var nodes = selectedDirs.Select(dir =>
        {
            var pk = dirProjKey.GetValueOrDefault(dir, "");
            var projLabel = map.ProjectsByKey.TryGetValue(pk, out var pi) ? pi.Label : pk;
            return new GraphArchNodeDto(
                "mod:" + dir,
                dir.Length == 0 ? "(root)" : dir,
                "module",
                projLabel,
                dirSymbols.GetValueOrDefault(dir), 1,
                errorCountByDir.GetValueOrDefault(dir) > 0,
                sampleDiagByDir.GetValueOrDefault(dir),
                null, null,
                inW.GetValueOrDefault(dir), outW.GetValueOrDefault(dir), 0, 0, 0);
        }).ToList();

        var scope = "arch:module:" + (moduleFilter ?? "");
        return FinishArchLayout("module", moduleFilter, scope, nodes, edges, snap.IndexVersion, 640, 150, LoadSavedPositions(repoRoot, scope));
    }

    private GraphArchResponseDto BuildTypesArchitecture(string repoRoot, CachedSnapshot snap, string? moduleFilter, string dbPath)
    {
        var moduleDir = moduleFilter ?? "";
        if (moduleDir.StartsWith("mod:", StringComparison.Ordinal)) moduleDir = moduleDir[4..];
        else if (moduleDir.StartsWith("proj:", StringComparison.Ordinal)) moduleDir = moduleDir[5..];

        using var conn = OpenRead(dbPath);
        using var cmd = conn.CreateCommand();
        string dirPredicate;
        if (moduleDir.Length == 0)
        {
            dirPredicate = "n.file_path NOT LIKE '%/%'";
        }
        else
        {
            dirPredicate = "n.file_path LIKE @prefix ESCAPE '!'";
            cmd.Parameters.AddWithValue("@prefix", EscapeLike(moduleDir) + "/%");
        }

        cmd.CommandText = $"""
            SELECT {RawNodeColumnsN}
            FROM nodes n
            WHERE n.file_path <> '' AND ({dirPredicate}) AND n.kind NOT IN ('file', 'import')
            ORDER BY CASE n.kind
                WHEN 'class' THEN 0 WHEN 'interface' THEN 1 WHEN 'struct' THEN 2 WHEN 'enum' THEN 3
                WHEN 'trait' THEN 4 WHEN 'component' THEN 5 WHEN 'type_alias' THEN 6
                WHEN 'function' THEN 7 WHEN 'method' THEN 8 ELSE 9 END, n.start_line
            LIMIT 3000
            """;

        var candidates = new List<RawNode>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var node = ReadRawNode(r);
                if (DirOf(node.FilePath) == moduleDir) candidates.Add(node);
            }
        }

        if (candidates.Count == 0)
        {
            var emptyScope = "arch:types:" + moduleDir;
            return new GraphArchResponseDto("types", moduleFilter, emptyScope, [], [], new GraphArchMeta(snap.IndexVersion, 0, 0));
        }

        var degrees = new Dictionary<string, DegreeInfo>(StringComparer.Ordinal);
        FillDegrees(conn, candidates.Select(c => c.Id).ToList(), degrees);

        static int TypeBoost(string kind) => kind switch
        {
            "class" or "interface" or "struct" or "trait" or "enum" or "component" => 40,
            "type_alias" => 25,
            _ => 0,
        };

        var selected = candidates
            .OrderByDescending(c => TypeBoost(c.Kind) + (degrees.TryGetValue(c.Id, out var d) ? d.InAll + d.OutAll : 0))
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .Take(320)
            .ToList();
        var selectedIds = new HashSet<string>(selected.Select(s => s.Id), StringComparer.Ordinal);

        var edgeWeights = new Dictionary<(string Src, string Dst), int>();
        foreach (var chunk in selectedIds.Chunk(400))
        {
            using var ec = conn.CreateCommand();
            var pars = new List<string>();
            for (var i = 0; i < chunk.Length; i++)
            {
                var p = "@p" + i;
                pars.Add(p);
                ec.Parameters.AddWithValue(p, chunk[i]);
            }
            var list = string.Join(",", pars);
            ec.CommandText = $"""
                SELECT source, target, COUNT(*) FROM edges
                WHERE kind IN ('calls', 'instantiates', 'extends', 'implements')
                  AND source IN ({list}) AND target IN ({list})
                GROUP BY source, target
                """;
            using var r = ec.ExecuteReader();
            while (r.Read())
                edgeWeights[(r.GetString(0), r.GetString(1))] = r.GetInt32(2);
        }

        var edges = edgeWeights
            .Where(kv => selectedIds.Contains(kv.Key.Src) && selectedIds.Contains(kv.Key.Dst))
            .Select(kv => new GraphEdgeDto(kv.Key.Src, kv.Key.Dst, "Architecture", kv.Value))
            .ToList();

        var nodes = selected.Select(n =>
        {
            degrees.TryGetValue(n.Id, out var deg);
            return new GraphArchNodeDto(
                n.Id, n.Name, n.Kind, n.QualifiedName, 1, 1, false, null, n.FilePath, n.StartLine,
                deg?.InAll ?? 0, deg?.OutAll ?? 0, 0, 0, 0);
        }).ToList();

        var scope = "arch:types:" + moduleDir;
        return FinishArchLayout("types", moduleFilter, scope, nodes, edges, snap.IndexVersion, 340, 100, LoadSavedPositions(repoRoot, scope));
    }

    public GraphSubgraphResponseDto GetSubgraph(string repoRoot, GraphSubgraphRequest req)
    {
        var dbPath = CodeGraphDbPath(repoRoot);
        if (!HasUsableIndex(dbPath))
            throw new InvalidOperationException("No code graph index exists yet — build the index first.");

        var seedIds = (req.Ids ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToList();
        var maxNodes = Math.Clamp(req.MaxNodes ?? 300, 10, 1500);
        var perNodeLimit = Math.Clamp(req.PerNodeLimit ?? 60, 5, 400);
        var scope = string.IsNullOrWhiteSpace(req.Scope) ? "explorer" : req.Scope;
        var mode = req.Mode == "members" ? "members" : "symbol";

        using var conn = OpenRead(dbPath);
        var nodesById = new Dictionary<string, RawNode>(StringComparer.Ordinal);
        foreach (var batch in seedIds.Chunk(400))
        {
            foreach (var n in LoadNodesByIds(conn, batch)) nodesById[n.Id] = n;
        }

        var foundSeedIds = new HashSet<string>(nodesById.Keys, StringComparer.Ordinal);
        var missingIds = seedIds.Where(id => !foundSeedIds.Contains(id)).ToList();
        var truncated = false;
        var truncatedIds = new HashSet<string>(StringComparer.Ordinal);

        if (nodesById.Count > maxNodes)
        {
            foreach (var extra in nodesById.Keys.Skip(maxNodes).ToList()) nodesById.Remove(extra);
            truncated = true;
        }

        var edges = new List<GraphEdgeDto>();
        var edgeSeen = new HashSet<(string Src, string Dst, string Kind)>();

        void AddEdge(string src, string dst, string uiKind)
        {
            if (!nodesById.ContainsKey(src) || !nodesById.ContainsKey(dst)) return;
            if (!edgeSeen.Add((src, dst, uiKind))) return;
            edges.Add(new GraphEdgeDto(src, dst, uiKind));
        }

        if (mode == "members")
        {
            var seedSet = new HashSet<string>(nodesById.Keys, StringComparer.Ordinal);
            foreach (var batch in seedSet.Chunk(300))
            {
                using var cmd = conn.CreateCommand();
                var pars = new List<string>();
                for (var i = 0; i < batch.Length; i++)
                {
                    var p = "@p" + i;
                    pars.Add(p);
                    cmd.Parameters.AddWithValue(p, batch[i]);
                }
                cmd.CommandText = $"""
                    SELECT x.parent_id, {RawNodeColumnsN}
                    FROM (
                        SELECT e.source AS parent_id, e.target AS child_id,
                               ROW_NUMBER() OVER (PARTITION BY e.source ORDER BY n2.start_line, n2.id) AS rn
                        FROM edges e
                        JOIN nodes n2 ON n2.id = e.target
                        WHERE e.kind = 'contains' AND e.source IN ({string.Join(",", pars)})
                          AND n2.kind NOT IN ('file', 'import')
                    ) x
                    JOIN nodes n ON n.id = x.child_id
                    WHERE x.rn <= @cap
                    """;
                cmd.Parameters.AddWithValue("@cap", Math.Min(300, perNodeLimit * 4));
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var parentId = r.GetString(0);
                    var child = ReadRawNode(r, 1);
                    if (!nodesById.ContainsKey(child.Id))
                    {
                        if (nodesById.Count >= maxNodes)
                        {
                            truncated = true;
                            truncatedIds.Add(child.Id);
                            continue;
                        }
                        nodesById[child.Id] = child;
                    }
                    AddEdge(parentId, child.Id, "Member");
                }
            }
        }
        else
        {
            var sqlKinds = (req.EdgeKinds ?? [])
                .Where(UiToSqlEdgeKind.ContainsKey)
                .Select(k => UiToSqlEdgeKind[k])
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (sqlKinds.Count == 0) sqlKinds = ["calls", "instantiates"];

            var direction = req.Direction switch { "callers" => "callers", "callees" => "callees", _ => "both" };
            var depth = Math.Clamp(req.Depth ?? 1, 1, 4);
            var exclude = new HashSet<string>(req.ExcludeIds ?? [], StringComparer.Ordinal);
            foreach (var id in nodesById.Keys) exclude.Remove(id);

            var frontier = nodesById.Keys.ToList();
            for (var hop = 1; hop <= depth && frontier.Count > 0; hop++)
            {
                var nextFrontier = new List<string>();
                foreach (var batch in frontier.Chunk(300))
                {
                    foreach (var query in BuildHopQueries(batch, sqlKinds, direction, perNodeLimit))
                    {
                        using var cmd = conn.CreateCommand();
                        foreach (var (name, val) in query.Parameters) cmd.Parameters.AddWithValue(name, val);
                        cmd.CommandText = query.Sql;
                        using var r = cmd.ExecuteReader();
                        while (r.Read())
                        {
                            var src = r.GetString(0);
                            var dst = r.GetString(1);
                            var sqlKind = r.GetString(2);
                            var neighborId = r.GetString(3);
                            var node = ReadRawNode(r, 4);

                            if (!SqlToUiEdgeKind.TryGetValue(sqlKind, out var uiKind)) continue;

                            if (!nodesById.ContainsKey(neighborId))
                            {
                                if (exclude.Contains(neighborId)) continue;
                                if (nodesById.Count >= maxNodes)
                                {
                                    truncated = true;
                                    truncatedIds.Add(neighborId);
                                    continue;
                                }
                                nodesById[neighborId] = node;
                                nextFrontier.Add(neighborId);
                            }

                            if (nodesById.ContainsKey(src) && nodesById.ContainsKey(dst))
                            {
                                if (edgeSeen.Add((src, dst, uiKind)))
                                    edges.Add(new GraphEdgeDto(src, dst, uiKind));
                            }
                        }
                    }
                }
                frontier = nextFrontier;
            }
        }

        var allIds = nodesById.Keys.ToList();
        var containerMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in allIds.Chunk(400))
        {
            using var cmd = conn.CreateCommand();
            var pars = new List<string>();
            for (var i = 0; i < batch.Length; i++)
            {
                var p = "@p" + i;
                pars.Add(p);
                cmd.Parameters.AddWithValue(p, batch[i]);
            }
            cmd.CommandText = $"""
                SELECT e.target, e.source
                FROM edges e
                JOIN nodes p ON p.id = e.source
                WHERE e.kind = 'contains' AND p.kind NOT IN ('file', 'import')
                  AND e.target IN ({string.Join(",", pars)})
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var child = r.GetString(0);
                if (!containerMap.ContainsKey(child)) containerMap[child] = r.GetString(1);
            }
        }

        var degrees = new Dictionary<string, DegreeInfo>(StringComparer.Ordinal);
        FillDegrees(conn, allIds, degrees);
        var projectMap = GetSnapshot(repoRoot, dbPath).ProjectMap;
        var saved = LoadSavedPositions(repoRoot, scope);
        var seedCheck = new HashSet<string>(seedIds, StringComparer.Ordinal);

        var resultNodes = new List<GraphSubgraphNodeDto>(allIds.Count);
        foreach (var id in allIds)
        {
            var n = nodesById[id];
            degrees.TryGetValue(id, out var deg);
            double? sx = saved.TryGetValue(id, out var pos) ? pos.X : null;
            double? sy = saved.TryGetValue(id, out var pos2) ? pos2.Y : null;
            resultNodes.Add(new GraphSubgraphNodeDto(
                n.Id, n.Name, n.QualifiedName, n.Kind,
                containerMap.GetValueOrDefault(id, ""), n.ProjectOf(projectMap), n.FilePath, n.StartLine,
                n.Signature ?? n.QualifiedName, BuildMods(n.IsStatic, n.IsAbstract, n.Visibility),
                deg?.InCalls ?? 0, deg?.OutCalls ?? 0, deg?.InAll ?? 0, deg?.OutAll ?? 0,
                seedCheck.Contains(id),
                sx, sy));
        }

        var meta = new GraphSubgraphMeta(ComputeDbStamp(dbPath).Ticks, resultNodes.Count, edges.Count);
        return new GraphSubgraphResponseDto(resultNodes, edges, missingIds, truncated, truncatedIds.Take(50).ToList(), meta);
    }

    private sealed record HopQuery(string Sql, List<(string Name, object Value)> Parameters);

    private static List<HopQuery> BuildHopQueries(string[] batch, List<string> sqlKinds, string direction, int perNodeLimit)
    {
        var result = new List<HopQuery>();
        var cap = perNodeLimit;

        List<(string Name, object Value)> MakeParams(out string frontierIn, out string kindsIn)
        {
            var ps = new List<(string Name, object Value)>();
            var fp = new List<string>(batch.Length);
            for (var i = 0; i < batch.Length; i++)
            {
                var name = "@f" + i;
                fp.Add(name);
                ps.Add((name, batch[i]));
            }
            frontierIn = string.Join(",", fp);

            var kp = new List<string>(sqlKinds.Count);
            for (var i = 0; i < sqlKinds.Count; i++)
            {
                var name = "@k" + i;
                kp.Add(name);
                ps.Add((name, sqlKinds[i]));
            }
            kindsIn = string.Join(",", kp);
            ps.Add(("@cap", cap));
            return ps;
        }

        const string OrderByKind = "CASE e.kind WHEN 'calls' THEN 0 WHEN 'instantiates' THEN 1 WHEN 'extends' THEN 2 WHEN 'implements' THEN 3 ELSE 4 END";

        if (direction is "callees" or "both")
        {
            var p = MakeParams(out var fIn, out var kIn);
            result.Add(new HopQuery($"""
                SELECT x.src, x.dst, x.kind, x.neighbor_id, {RawNodeColumnsN}
                FROM (
                    SELECT e.source AS src, e.target AS dst, e.kind, e.target AS neighbor_id,
                           ROW_NUMBER() OVER (PARTITION BY e.source ORDER BY {OrderByKind}, e.target) AS rn
                    FROM edges e
                    JOIN nodes nb ON nb.id = e.target
                    WHERE e.source IN ({fIn}) AND e.kind IN ({kIn})
                      AND nb.kind NOT IN ('file', 'import')
                      AND NOT EXISTS (SELECT 1 FROM files f WHERE f.path = nb.file_path AND COALESCE(f.generated, 0) = 1)
                ) x
                JOIN nodes n ON n.id = x.neighbor_id
                WHERE x.rn <= @cap
                """, p));
        }

        if (direction is "callers" or "both")
        {
            var p = MakeParams(out var fIn, out var kIn);
            result.Add(new HopQuery($"""
                SELECT x.src, x.dst, x.kind, x.neighbor_id, {RawNodeColumnsN}
                FROM (
                    SELECT e.source AS src, e.target AS dst, e.kind, e.source AS neighbor_id,
                           ROW_NUMBER() OVER (PARTITION BY e.target ORDER BY {OrderByKind}, e.source) AS rn
                    FROM edges e
                    JOIN nodes nb ON nb.id = e.source
                    WHERE e.target IN ({fIn}) AND e.kind IN ({kIn})
                      AND nb.kind NOT IN ('file', 'import')
                      AND NOT EXISTS (SELECT 1 FROM files f WHERE f.path = nb.file_path AND COALESCE(f.generated, 0) = 1)
                ) x
                JOIN nodes n ON n.id = x.neighbor_id
                WHERE x.rn <= @cap
                """, p));
        }

        return result;
    }

    private static List<RawNode> LoadNodesByIds(SqliteConnection conn, IReadOnlyList<string> ids)
    {
        var list = new List<RawNode>();
        if (ids.Count == 0) return list;
        using var cmd = conn.CreateCommand();
        var pars = new List<string>(ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var p = "@p" + i;
            pars.Add(p);
            cmd.Parameters.AddWithValue(p, ids[i]);
        }
        cmd.CommandText = $"SELECT {RawNodeColumns} FROM nodes WHERE id IN ({string.Join(",", pars)})";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadRawNode(r));
        return list;
    }

    private static RawNode? LoadSingleNode(SqliteConnection conn, string id)
        => LoadNodesByIds(conn, [id]).FirstOrDefault();

    public List<GraphSearchItemDto> SearchSymbols(string repoRoot, string? q, string? kinds, int? limit)
    {
        var dbPath = CodeGraphDbPath(repoRoot);
        if (!HasUsableIndex(dbPath)) return [];
        var take = Math.Clamp(limit ?? 45, 1, 200);
        var kindList = (kinds ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        using var conn = OpenRead(dbPath);
        var raw = new List<RawNode>();
        var queryText = (q ?? "").Trim();

        string kindClause = "";
        if (kindList.Count > 0)
        {
            var kps = Enumerable.Range(0, kindList.Count).Select(i => "@k" + i).ToList();
            kindClause = $" AND n.kind IN ({string.Join(",", kps)})";
        }

        if (queryText.Length == 0)
        {
            var pool = new List<RawNode>();
            using (var cmd = conn.CreateCommand())
            {
                var kps = new List<string>();
                for (var i = 0; i < kindList.Count; i++)
                {
                    kps.Add("@k" + i);
                    cmd.Parameters.AddWithValue("@k" + i, kindList[i]);
                }
                cmd.CommandText = $"""
                    SELECT {RawNodeColumns} FROM nodes n
                    WHERE {SymbolFilterN}{kindClause}
                    ORDER BY CASE WHEN n.kind IN ('function', 'method') THEN 0 WHEN n.kind = 'class' THEN 1 ELSE 2 END, n.file_path, n.start_line
                    LIMIT @lim
                    """;
                cmd.Parameters.AddWithValue("@lim", Math.Min(4000, take * 40));
                using var r = cmd.ExecuteReader();
                while (r.Read()) pool.Add(ReadRawNode(r));
            }
            var poolDegrees = new Dictionary<string, DegreeInfo>(StringComparer.Ordinal);
            FillDegrees(conn, pool.Select(p => p.Id).ToList(), poolDegrees);
            raw = pool.OrderByDescending(n => poolDegrees.TryGetValue(n.Id, out var d) ? d.InCalls + d.OutCalls : 0)
                .Take(take).ToList();
        }
        else
        {
            var terms = queryText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            using var cmd = conn.CreateCommand();
            if (kindList.Count > 0)
            {
                for (var i = 0; i < kindList.Count; i++)
                    cmd.Parameters.AddWithValue("@k" + i, kindList[i]);
            }

            var orParts = new List<string>();
            for (var i = 0; i < terms.Length; i++)
            {
                var param = "@t" + i;
                cmd.Parameters.AddWithValue(param, "%" + EscapeLike(terms[i]) + "%");
                orParts.Add($"(n.name LIKE {param} ESCAPE '!' OR n.qualified_name LIKE {param} ESCAPE '!')");
            }
            cmd.Parameters.AddWithValue("@exact", queryText);
            cmd.Parameters.AddWithValue("@prefix", EscapeLike(queryText) + "%");
            cmd.Parameters.AddWithValue("@lim", take * 4);
            cmd.CommandText = $"""
                SELECT {RawNodeColumns} FROM nodes n
                WHERE {SymbolFilterN}{kindClause} AND ({string.Join(" AND ", orParts)})
                ORDER BY CASE WHEN n.name = @exact THEN 0
                              WHEN lower(n.name) = lower(@exact) THEN 1
                              WHEN n.name LIKE @prefix ESCAPE '!' THEN 2
                              ELSE 3 END,
                         length(n.name), n.name
                LIMIT @lim
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read()) raw.Add(ReadRawNode(r));
        }

        var selected = raw.Take(take).ToList();
        var degrees = new Dictionary<string, DegreeInfo>(StringComparer.Ordinal);
        FillDegrees(conn, selected.Select(s => s.Id).ToList(), degrees);
        var projectMap = GetSnapshot(repoRoot, dbPath).ProjectMap;

        return selected.Select(n =>
        {
            degrees.TryGetValue(n.Id, out var deg);
            return new GraphSearchItemDto(
                n.Id, n.Name, n.QualifiedName, n.Kind, n.ProjectOf(projectMap), n.FilePath, n.StartLine,
                deg?.InCalls ?? 0, deg?.OutCalls ?? 0, deg?.InAll ?? 0, deg?.OutAll ?? 0);
        }).ToList();
    }

    public List<GraphRouteItemDto> GetRoutes(string repoRoot, string? q, int? limit)
    {
        var dbPath = CodeGraphDbPath(repoRoot);
        if (!HasUsableIndex(dbPath)) return [];
        var take = Math.Clamp(limit ?? 350, 1, 1000);

        using var conn = OpenRead(dbPath);
        var routes = new List<RawNode>();
        using (var cmd = conn.CreateCommand())
        {
            var where = "kind = 'route'";
            if (!string.IsNullOrWhiteSpace(q))
            {
                where += " AND (name LIKE @q ESCAPE '!' OR qualified_name LIKE @q ESCAPE '!')";
                cmd.Parameters.AddWithValue("@q", "%" + EscapeLike(q.Trim()) + "%");
            }
            cmd.CommandText = $"SELECT {RawNodeColumns} FROM nodes WHERE {where} ORDER BY name, file_path, start_line LIMIT @lim";
            cmd.Parameters.AddWithValue("@lim", take);
            using var r = cmd.ExecuteReader();
            while (r.Read()) routes.Add(ReadRawNode(r));
        }

        if (routes.Count == 0) return [];

        var handlers = new Dictionary<string, (string Id, string Name, string Kind, string File, int Line, int Rank)>(StringComparer.Ordinal);
        foreach (var batch in routes.Select(r => r.Id).Chunk(300))
        {
            using var cmd = conn.CreateCommand();
            var pars = new List<string>(batch.Length);
            for (var i = 0; i < batch.Length; i++)
            {
                var p = "@p" + i;
                pars.Add(p);
                cmd.Parameters.AddWithValue(p, batch[i]);
            }
            cmd.CommandText = $"""
                SELECT e.source, n.id, n.name, n.kind, n.file_path, n.start_line,
                       CASE e.kind WHEN 'calls' THEN 0 ELSE 1 END AS rk
                FROM edges e
                JOIN nodes n ON n.id = e.target
                WHERE e.source IN ({string.Join(",", pars)})
                  AND e.kind IN ('calls', 'references')
                  AND n.kind NOT IN ('file', 'import')
                ORDER BY rk, n.start_line
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var routeId = r.GetString(0);
                if (handlers.ContainsKey(routeId)) continue;
                handlers[routeId] = (r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetInt32(6));
            }
        }

        return routes.Select(route =>
        {
            var (method, pattern) = SplitRouteName(route.Name);
            if (handlers.TryGetValue(route.Id, out var h))
                return new GraphRouteItemDto(method, pattern, h.Id, h.Name, h.Kind, h.Line, h.File);
            var fileName = Path.GetFileName(route.FilePath.Replace('/', Path.DirectorySeparatorChar));
            return new GraphRouteItemDto(method, pattern, route.Id, fileName.Length > 0 ? fileName : route.Name, "route", route.StartLine, route.FilePath);
        }).ToList();
    }

    public GraphSymbolDetailDto? GetSymbolDetail(string repoRoot, string id)
    {
        var dbPath = CodeGraphDbPath(repoRoot);
        if (!HasUsableIndex(dbPath)) return null;

        using var conn = OpenRead(dbPath);
        var node = LoadSingleNode(conn, id);
        if (node is null) return null;

        var degrees = new Dictionary<string, DegreeInfo>(StringComparer.Ordinal);
        FillDegrees(conn, [id], degrees);
        degrees.TryGetValue(id, out var deg);
        var projectMap = GetSnapshot(repoRoot, dbPath).ProjectMap;

        var containerId = "";
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT e.source FROM edges e JOIN nodes p ON p.id = e.source
                WHERE e.target = @id AND e.kind = 'contains' AND p.kind NOT IN ('file', 'import') LIMIT 1
                """;
            cmd.Parameters.AddWithValue("@id", id);
            containerId = cmd.ExecuteScalar() as string ?? "";
        }

        List<GraphNeighborDto> LoadNeighbors(bool callers)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = callers
                ? """
                  SELECT s.id, s.name, s.kind, s.file_path, s.start_line, COUNT(*) AS w
                  FROM edges e JOIN nodes s ON s.id = e.source
                  WHERE e.target = @id AND e.kind <> 'contains' AND s.kind NOT IN ('file', 'import')
                  GROUP BY s.id ORDER BY w DESC, s.name ASC LIMIT 40
                  """
                : """
                  SELECT t.id, t.name, t.kind, t.file_path, t.start_line, COUNT(*) AS w
                  FROM edges e JOIN nodes t ON t.id = e.target
                  WHERE e.source = @id AND e.kind <> 'contains' AND t.kind NOT IN ('file', 'import')
                  GROUP BY t.id ORDER BY w DESC, t.name ASC LIMIT 40
                  """;
            cmd.Parameters.AddWithValue("@id", id);
            var list = new List<GraphNeighborDto>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new GraphNeighborDto(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5)));
            return list;
        }

        var callers = LoadNeighbors(true);
        var callees = LoadNeighbors(false);

        int memberCount;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM edges e JOIN nodes t ON t.id = e.target WHERE e.source = @id AND e.kind = 'contains' AND t.kind NOT IN ('file', 'import')";
            cmd.Parameters.AddWithValue("@id", id);
            memberCount = Convert.ToInt32(cmd.ExecuteScalar());
        }

        var routeTags = new List<GraphRouteTagDto>();
        var routeNames = new List<string>();
        if (node.Kind == "route") routeNames.Add(node.Name);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT DISTINCT s.name FROM edges e JOIN nodes s ON s.id = e.source WHERE e.target = @id AND s.kind = 'route' LIMIT 20";
            cmd.Parameters.AddWithValue("@id", id);
            using var r = cmd.ExecuteReader();
            while (r.Read()) routeNames.Add(r.GetString(0));
        }
        foreach (var rn in routeNames.Distinct(StringComparer.Ordinal).Take(20))
            routeTags.Add(new GraphRouteTagDto(SplitRouteName(rn).Method, SplitRouteName(rn).Pattern));

        var saved = LoadSavedPositions(repoRoot, "explorer");
        saved.TryGetValue(id, out var pos);
        double? sx = saved.ContainsKey(id) ? pos.X : null;
        double? sy = saved.ContainsKey(id) ? pos.Y : null;

        var symbol = new GraphSubgraphNodeDto(
            node.Id, node.Name, node.QualifiedName, node.Kind, containerId, node.ProjectOf(projectMap), node.FilePath, node.StartLine,
            node.Signature ?? node.QualifiedName, BuildMods(node.IsStatic, node.IsAbstract, node.Visibility),
            deg?.InCalls ?? 0, deg?.OutCalls ?? 0, deg?.InAll ?? 0, deg?.OutAll ?? 0,
            false, sx, sy);

        return new GraphSymbolDetailDto(symbol, callers, callees, memberCount, routeTags);
    }

    public GraphSourceResponseDto GetSource(string repoRoot, string id, int? maxLines)
    {
        var dbPath = CodeGraphDbPath(repoRoot);
        if (!HasUsableIndex(dbPath))
            return new GraphSourceResponseDto("", false, 0, 0, 0, [], "No code graph index yet.");

        string filePath;
        int symbolLine;
        using (var conn = OpenRead(dbPath))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_path, start_line FROM nodes WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return new GraphSourceResponseDto("", false, 0, 0, 0, [], "Symbol not found in index.");
            filePath = r.GetString(0);
            symbolLine = r.GetInt32(1);
        }

        string full;
        try
        {
            var rel = filePath.Replace('/', Path.DirectorySeparatorChar);
            full = Path.GetFullPath(Path.Combine(repoRoot, rel));
            var rootWithSep = Path.GetFullPath(repoRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootWithSep, StringComparison.Ordinal))
                return new GraphSourceResponseDto(filePath, false, 0, 0, symbolLine, [], "Path escapes workspace.");
        }
        catch
        {
            return new GraphSourceResponseDto(filePath, false, 0, 0, symbolLine, [], "Invalid file path.");
        }

        if (!File.Exists(full))
            return new GraphSourceResponseDto(filePath, false, 0, 0, symbolLine, [], "File not found on disk.");

        var take = Math.Clamp(maxLines ?? 120, 20, 400);
        var startLine = Math.Max(1, symbolLine - 12);
        var lines = File.ReadLines(full).Skip(startLine - 1).Take(take).Select(l => l.TrimEnd('\r')).ToList();
        return new GraphSourceResponseDto(filePath, lines.Count > 0, startLine, startLine + lines.Count - 1, symbolLine, lines, null);
    }

    private static GraphArchResponseDto FinishArchLayout(
        string level, string? moduleFilter, string scope,
        List<GraphArchNodeDto> nodes, List<GraphEdgeDto> edges, long indexVersion,
        double colSpacing, double rowSpacing,
        Dictionary<string, (double X, double Y)> savedPositions)
    {
        var ids = nodes.Select(n => n.Id).ToList();
        var layoutEdges = edges.Select(e => (e.Src, e.Dst, (double)(e.Weight ?? 1))).ToList();
        var layout = GraphLayout.LayoutLayered(ids, layoutEdges, colSpacing, rowSpacing);

        var positioned = nodes.Select(n =>
        {
            var hasSaved = savedPositions.TryGetValue(n.Id, out var sp);
            var (lx, ly, layer) = layout.Positions.TryGetValue(n.Id, out var lp) ? lp : (0, 0, 0);
            return n with
            {
                X = hasSaved ? sp.X : lx,
                Y = hasSaved ? sp.Y : ly,
                Layer = layer,
            };
        }).ToList();

        return new GraphArchResponseDto(level, moduleFilter, scope, positioned, edges,
            new GraphArchMeta(indexVersion, positioned.Count, edges.Count));
    }

}
