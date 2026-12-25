using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Blazorly.Harness.Api;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Services;
using Blazorly.Harness.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Blazorly.Harness.Tests;

public class CodeGraphSidecarUnitTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blazorly-cg-unit-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _home;

    public CodeGraphSidecarUnitTests()
    {
        _home = Path.Combine(_root, "home");
        Directory.CreateDirectory(_home);
        SQLitePCL.Batteries_V2.Init();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private string BuildLocalRelease(out string expectedSha, string? tamperSha = null)
    {
        var releaseRoot = Path.Combine(_root, "releases");
        var verDir = Path.Combine(releaseRoot, "v" + CodeGraphOptions.DefaultVersion);
        Directory.CreateDirectory(verDir);

        var target = CodeGraphSidecarService.CurrentTarget;
        var stageParent = Path.Combine(_root, "stage-" + Guid.NewGuid().ToString("N")[..6]);
        var bundleDir = Path.Combine(stageParent, "codegraph-" + target);
        Directory.CreateDirectory(Path.Combine(bundleDir, "lib", "dist", "bin"));
        Directory.CreateDirectory(Path.Combine(bundleDir, "bin"));

        var nodeName = OperatingSystem.IsWindows() ? "node.exe" : "node";
        var nodePath = Path.Combine(bundleDir, nodeName);
        File.WriteAllText(nodePath, "#!/bin/sh\nexit 0\n");
        File.WriteAllText(Path.Combine(bundleDir, "lib", "dist", "bin", "codegraph.js"), "// fake cli\n");

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(nodePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var archiveName = OperatingSystem.IsWindows()
            ? $"codegraph-{target}.zip"
            : $"codegraph-{target}.tar.gz";
        var archivePath = Path.Combine(verDir, archiveName);

        if (archivePath.EndsWith(".zip", StringComparison.Ordinal))
        {
            System.IO.Compression.ZipFile.CreateFromDirectory(stageParent, archivePath, CompressionLevel.Fastest, includeBaseDirectory: true);
        }
        else
        {
            using var fs = File.Create(archivePath);
            using var gz = new GZipStream(fs, CompressionLevel.Fastest);
            TarFile.CreateFromDirectory(stageParent, gz, includeBaseDirectory: true);
        }

        expectedSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archivePath))).ToLowerInvariant();
        var shaToWrite = tamperSha ?? expectedSha;
        File.WriteAllText(Path.Combine(verDir, "SHA256SUMS"), $"{shaToWrite}  {archiveName}\n");
        return releaseRoot;
    }

    [Fact]
    public async Task EnsureInstalled_FromLocalArchive_VerifiesHashExtractsAndConfiguresCleanEnv()
    {
        var releaseRoot = BuildLocalRelease(out _);
        var options = new CodeGraphOptions
        {
            HomeDirectory = _home,
            DownloadBaseUrl = releaseRoot,
            AutoInstall = true,
        };
        await using var svc = new CodeGraphSidecarService(options);

        Assert.False(svc.IsInstalled);
        await svc.EnsureInstalledAsync(CancellationToken.None);
        Assert.True(svc.IsInstalled);
        Assert.Equal("installed", svc.GetStatus().State);

        Assert.True(File.Exists(Path.Combine(svc.InstallDirectory, "lib", "dist", "bin", "codegraph.js")));
        Assert.True(File.Exists(Path.Combine(svc.InstallDirectory, "THIRD-PARTY-NOTICES.txt")));
        Assert.Contains("Colby Mchenry", await File.ReadAllTextAsync(Path.Combine(svc.InstallDirectory, "THIRD-PARTY-NOTICES.txt")));

        // No leftover download or staging artifacts.
        var installParent = Directory.GetParent(svc.InstallDirectory)!.FullName;
        Assert.Empty(Directory.EnumerateFiles(installParent, ".download-*"));
        Assert.Empty(Directory.EnumerateDirectories(installParent, ".extract-*"));

        var psi = svc.BuildStartInfo(["serve", "--mcp"], _home, redirectStdin: true);
        Assert.Equal("0", psi.Environment["CODEGRAPH_TELEMETRY"]);
        Assert.Equal("1", psi.Environment["DO_NOT_TRACK"]);
        Assert.Equal("1", psi.Environment["CODEGRAPH_NO_DAEMON"]);
        Assert.False(string.IsNullOrEmpty(psi.Environment["CODEGRAPH_MCP_TOOLS"]));
        Assert.False(psi.Environment.ContainsKey("NODE_OPTIONS"));

        // Second call is a fast no-op.
        await svc.EnsureInstalledAsync(CancellationToken.None);
    }

    [Fact]
    public async Task EnsureInstalled_BadChecksum_FailsClosedWithoutMarker()
    {
        var releaseRoot = BuildLocalRelease(out _, tamperSha: new string('0', 64));
        var options = new CodeGraphOptions
        {
            HomeDirectory = _home,
            DownloadBaseUrl = releaseRoot,
            AutoInstall = true,
        };
        await using var svc = new CodeGraphSidecarService(options);

        var ex = await Assert.ThrowsAsync<ToolException>(() => svc.EnsureInstalledAsync(CancellationToken.None));
        Assert.Equal("CODEGRAPH_INSTALL_FAILED", ex.Code);
        Assert.False(svc.IsInstalled);
        Assert.Equal("error", svc.GetStatus().State);
        Assert.False(Directory.Exists(svc.InstallDirectory));
    }

    [Fact]
    public void IsSafeIndexRoot_RejectsFilesystemRootAndHome()
    {
        Assert.False(CodeGraphSidecarService.IsSafeIndexRoot(Path.GetPathRoot(Path.GetTempPath())!));
        Assert.False(CodeGraphSidecarService.IsSafeIndexRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(CodeGraphSidecarService.IsSafeIndexRoot(Path.Combine(_root, "some-project")));
    }

    [Fact]
    public async Task McpClient_FakeStdioServer_InjectsProjectPathAndShutsDownCleanly()
    {
        if (OperatingSystem.IsWindows()) return;

        var scriptPath = Path.Combine(_root, "fake-mcp.py");
        var byeMarker = Path.Combine(_root, "clean-exit.txt");
        var script = """
            #!/usr/bin/env python3
            import sys, json, atexit
            def on_exit():
                open(__BYE__, 'w').write('bye')
            atexit.register(on_exit)
            for line in sys.stdin:
                line = line.strip()
                if not line:
                    continue
                msg = json.loads(line)
                if 'method' not in msg or 'id' not in msg:
                    continue
                mid = msg['id']
                m = msg['method']
                if m == 'initialize':
                    res = {"protocolVersion": "2024-11-05", "capabilities": {"tools": {}}, "serverInfo": {"name": "fake", "version": "1"}}
                elif m == 'tools/call':
                    p = msg.get('params', {})
                    if p.get('arguments', {}).get('query') == 'trigger-error':
                        res = {"content": [{"type": "text", "text": "boom failed"}], "isError": True}
                    else:
                        res = {"content": [{"type": "text", "text": json.dumps({"tool": p.get('name'), "args": p.get('arguments')})}], "isError": False}
                else:
                    res = {}
                sys.stdout.write(json.dumps({"jsonrpc": "2.0", "id": mid, "result": res}) + "\n")
                sys.stdout.flush()
            """.Replace("__BYE__", JsonSerializer.Serialize(byeMarker), StringComparison.Ordinal);

        await File.WriteAllTextAsync(scriptPath, script);
        File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var options = new CodeGraphOptions { HomeDirectory = _home, Command = scriptPath, AutoInstall = false };
        await using var svc = new CodeGraphSidecarService(options);
        var mcp = svc.GetMcpClient();
        var wsRoot = Path.Combine(_root, "my-workspace");

        var r1 = await mcp.CallToolAsync("codegraph_callers", new Dictionary<string, object?>
        {
            ["symbol"] = "login",
            ["projectPath"] = "/should/be/overridden",
        }, wsRoot, ensureIndexed: false, CancellationToken.None);

        Assert.False(r1.IsError);
        using (var doc = JsonDocument.Parse(r1.Text))
        {
            Assert.Equal("codegraph_callers", doc.RootElement.GetProperty("tool").GetString());
            var args = doc.RootElement.GetProperty("args");
            Assert.Equal("login", args.GetProperty("symbol").GetString());
            Assert.Equal(Path.GetFullPath(wsRoot), args.GetProperty("projectPath").GetString());
        }

        var r2 = await mcp.CallToolAsync("codegraph_explore", new Dictionary<string, object?> { ["query"] = "trigger-error" },
            wsRoot, ensureIndexed: false, CancellationToken.None);
        Assert.True(r2.IsError);
        Assert.Equal("boom failed", r2.Text);
        Assert.True(mcp.IsRunning);

        await svc.DisposeAsync();
        Assert.False(mcp.IsRunning);
        Assert.True(File.Exists(byeMarker), "MCP child did not exit cleanly via stdin EOF before timeout");
    }
}

public class CodeGraphExplorerQueryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "blazorly-cg-qry-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _home;
    private readonly string _ws;
    private readonly HarnessBootstrapper _boot;
    private readonly CodeGraphExplorerService _svc;

    public CodeGraphExplorerQueryTests()
    {
        _home = Path.Combine(_root, "home");
        _ws = Path.Combine(_root, "ws");
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_ws);
        SQLitePCL.Batteries_V2.Init();

        SeedWorkspace(_ws);

        _boot = new HarnessBootstrapper(new HarnessBootOptions(HomeDirectory: _home));
        _svc = new CodeGraphExplorerService(_boot);
    }

    public void Dispose()
    {
        _svc.DisposeAsync().AsTask().GetAwaiter().GetResult();
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    internal static void SeedWorkspace(string ws)
    {
        Directory.CreateDirectory(Path.Combine(ws, "packages", "web"));
        Directory.CreateDirectory(Path.Combine(ws, "packages", "api"));
        Directory.CreateDirectory(Path.Combine(ws, "packages", "php"));
        Directory.CreateDirectory(Path.Combine(ws, "gen"));
        File.WriteAllText(Path.Combine(ws, "packages", "web", "package.json"), "{\"name\":\"web\"}");
        File.WriteAllText(Path.Combine(ws, "packages", "api", "pyproject.toml"), "[project]\nname='api'");
        File.WriteAllText(Path.Combine(ws, "packages", "php", "composer.json"), "{}");
        File.WriteAllText(Path.Combine(ws, "outside-secret.txt"), "line1\nsecret\nline3\n");

        var authLines = Enumerable.Range(1, 30).Select(i => $"export function loginUser{ (i == 2 ? "Body" : "Line" + i) }() {{ return createUser(); }} // line {i}").ToArray();
        File.WriteAllLines(Path.Combine(ws, "packages", "web", "auth.ts"), authLines);
        File.WriteAllText(Path.Combine(ws, "packages", "api", "svc.py"), "def process_order(x):\n    return validate_order(x)\n\ndef validate_order(x):\n    return x\n");
        File.WriteAllText(Path.Combine(ws, "packages", "php", "Invoice.php"), "<?php\nclass Invoice {}\n");

        var dbDir = Path.Combine(ws, ".codegraph");
        Directory.CreateDirectory(dbDir);
        var dbPath = Path.Combine(dbDir, "codegraph.db");

        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        conn.Open();
        Exec(conn, """
            CREATE TABLE nodes (
                id TEXT PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL, qualified_name TEXT NOT NULL,
                file_path TEXT NOT NULL, language TEXT NOT NULL, start_line INTEGER NOT NULL, end_line INTEGER NOT NULL,
                start_column INTEGER DEFAULT 0, end_column INTEGER DEFAULT 0, docstring TEXT, signature TEXT,
                visibility TEXT, is_exported INTEGER DEFAULT 0, is_async INTEGER DEFAULT 0, is_static INTEGER DEFAULT 0,
                is_abstract INTEGER DEFAULT 0, decorators TEXT, type_parameters TEXT, return_type TEXT, updated_at INTEGER DEFAULT 0
            );
            CREATE TABLE edges (
                id INTEGER PRIMARY KEY AUTOINCREMENT, source TEXT NOT NULL, target TEXT NOT NULL, kind TEXT NOT NULL,
                metadata TEXT, line INTEGER, col INTEGER, provenance TEXT
            );
            CREATE TABLE files (
                path TEXT PRIMARY KEY, content_hash TEXT NOT NULL DEFAULT '', language TEXT NOT NULL DEFAULT 'ts',
                size INTEGER DEFAULT 10, modified_at INTEGER DEFAULT 0, indexed_at INTEGER DEFAULT 0,
                node_count INTEGER DEFAULT 0, errors TEXT, generated INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE project_metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL, updated_at INTEGER DEFAULT 0);
            INSERT INTO project_metadata (key, value, updated_at) VALUES
                ('indexed_with_version', '1.6.7', 0),
                ('indexed_with_extraction_version', '30', 0),
                ('indexed_at_commit', 'deadbeefcafebabe', 0);
            """);

        AddFile(conn, "packages/web/auth.ts", "typescript", 0, null);
        AddFile(conn, "packages/web/users.ts", "typescript", 0, null);
        AddFile(conn, "packages/api/svc.py", "python", 0, null);
        AddFile(conn, "packages/api/server.py", "python", 0, "[\"SyntaxError: bad indentation\"]");
        AddFile(conn, "packages/php/Invoice.php", "php", 0, null);
        AddFile(conn, "gen/schema.g.cs", "csharp", 1, null);

        AddNode(conn, "file:packages/web/auth.ts", "file", "auth.ts", "packages/web/auth.ts", "packages/web/auth.ts", 1, "typescript");
        AddNode(conn, "file:packages/web/users.ts", "file", "users.ts", "packages/web/users.ts", "packages/web/users.ts", 1, "typescript");
        AddNode(conn, "fn:login", "function", "loginUser", "loginUser", "packages/web/auth.ts", 2, "typescript", "export function loginUser()", "export");
        AddNode(conn, "fn:make", "function", "createUser", "createUser", "packages/web/users.ts", 1, "typescript", "export function createUser()", "export");
        AddNode(conn, "fn:gen", "function", "GeneratedHelper", "Gen.GeneratedHelper", "gen/schema.g.cs", 3, "csharp");
        AddNode(conn, "fn:orders", "function", "process_order", "process_order", "packages/api/svc.py", 1, "python", "def process_order(x)");
        AddNode(conn, "fn:validate", "function", "validate_order", "validate_order", "packages/api/svc.py", 4, "python", "def validate_order(x)");
        AddNode(conn, "cls:worker", "class", "Worker", "Worker", "packages/web/users.ts", 5, "typescript", "export class Worker");
        AddNode(conn, "cls:base", "class", "Base", "Base", "packages/web/users.ts", 10, "typescript", "export class Base");
        AddNode(conn, "ifc:runner", "interface", "Runner", "Runner", "packages/web/users.ts", 15, "typescript", "export interface Runner");
        AddNode(conn, "m:run", "method", "run", "Worker.run", "packages/web/users.ts", 6, "typescript", "run(): void", "public");
        AddNode(conn, "route:login", "route", "GET /api/login", "packages/web/auth.ts::GET:/api/login", "packages/web/auth.ts", 4, "typescript");
        AddNode(conn, "route:orders", "route", "POST /orders", "packages/api/server.py::POST:/orders", "packages/api/server.py", 6, "python");
        AddNode(conn, "route:page", "route", "/dashboard", "packages/web/App.tsx::/dashboard", "packages/web/auth.ts", 20, "typescript");
        AddNode(conn, "imp:1", "import", "./users", "./users", "packages/web/auth.ts", 1, "typescript");
        AddNode(conn, "cls:invoice", "class", "Invoice", "Invoice", "packages/php/Invoice.php", 2, "php");

        AddEdge(conn, "file:packages/web/auth.ts", "fn:login", "contains");
        AddEdge(conn, "file:packages/web/auth.ts", "route:login", "contains");
        AddEdge(conn, "file:packages/web/users.ts", "cls:worker", "contains");
        AddEdge(conn, "cls:worker", "m:run", "contains");
        AddEdge(conn, "fn:login", "fn:make", "calls");
        AddEdge(conn, "fn:login", "fn:orders", "calls");
        AddEdge(conn, "fn:login", "fn:gen", "calls");
        AddEdge(conn, "fn:orders", "fn:validate", "calls");
        AddEdge(conn, "cls:worker", "cls:base", "extends");
        AddEdge(conn, "cls:worker", "ifc:runner", "implements");
        AddEdge(conn, "fn:login", "cls:worker", "instantiates");
        AddEdge(conn, "file:packages/web/auth.ts", "fn:make", "imports");
        AddEdge(conn, "file:packages/web/auth.ts", "file:packages/web/users.ts", "imports");
        AddEdge(conn, "route:login", "fn:login", "references");
        AddEdge(conn, "route:orders", "fn:orders", "calls");
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static void AddFile(SqliteConnection conn, string path, string lang, int generated, string? errors)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO files (path, language, generated, errors) VALUES (@p, @l, @g, @e)";
        cmd.Parameters.AddWithValue("@p", path);
        cmd.Parameters.AddWithValue("@l", lang);
        cmd.Parameters.AddWithValue("@g", generated);
        cmd.Parameters.AddWithValue("@e", (object?)errors ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void AddNode(SqliteConnection conn, string id, string kind, string name, string qn, string file, int line, string lang, string? sig = null, string? vis = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO nodes (id, kind, name, qualified_name, file_path, language, start_line, end_line, signature, visibility)
            VALUES (@id, @k, @n, @qn, @fp, @lang, @ln, @ln, @sig, @vis)
            """;
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@k", kind);
        cmd.Parameters.AddWithValue("@n", name);
        cmd.Parameters.AddWithValue("@qn", qn);
        cmd.Parameters.AddWithValue("@fp", file);
        cmd.Parameters.AddWithValue("@lang", lang);
        cmd.Parameters.AddWithValue("@ln", line);
        cmd.Parameters.AddWithValue("@sig", (object?)sig ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@vis", (object?)vis ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void AddEdge(SqliteConnection conn, string src, string dst, string kind)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO edges (source, target, kind) VALUES (@s, @t, @k)";
        cmd.Parameters.AddWithValue("@s", src);
        cmd.Parameters.AddWithValue("@t", dst);
        cmd.Parameters.AddWithValue("@k", kind);
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public void StatusAndArchitecture_GroupByManifestPackagesAndFilterGenerated()
    {
        var st = _svc.GetStatus(_ws);
        Assert.True(st.HasIndex);
        Assert.Equal("ready", st.Status);
        Assert.Equal("30", st.SchemaVersion);
        Assert.True(st.Counts.Symbols >= 10);
        Assert.Equal(3, st.Counts.Routes);
        Assert.Equal(1, st.Counts.PartialProjects);
        Assert.Equal(3, st.Counts.Projects);
        Assert.Single(st.PartialProjects);
        Assert.Equal("packages/api/server.py", st.PartialProjects[0].Name);

        var arch = _svc.GetArchitecture(_ws, "project", null);
        Assert.Equal("project", arch.Level);
        Assert.Equal(3, arch.Nodes.Count);
        Assert.All(arch.Nodes, n => Assert.True(double.IsFinite(n.X) && double.IsFinite(n.Y)));
        Assert.Contains(arch.Edges, e => e.Kind == "Architecture" && e.Weight > 0);
        var webProj = Assert.Single(arch.Nodes, n => n.Label == "web");
        Assert.True(webProj.Partial == false);

        // Drill into project modules, then module symbols.
        var modules = _svc.GetArchitecture(_ws, "module", webProj.Id);
        Assert.NotEmpty(modules.Nodes);
        Assert.All(modules.Nodes, n => Assert.Equal("module", n.Kind));
        Assert.Contains(modules.Nodes, n => n.Label == "packages/web");

        var modNode = modules.Nodes.First(n => n.Label == "packages/web");
        var types = _svc.GetArchitecture(_ws, "types", modNode.Id);
        Assert.Contains(types.Nodes, n => n.Id == "fn:login" && n.Kind == "function");
        Assert.DoesNotContain(types.Nodes, n => n.Id == "imp:1" || n.Id == "fn:gen");

        // Whole-repo module view groups cross-project edges.
        var allModules = _svc.GetArchitecture(_ws, "module", null);
        Assert.True(allModules.Nodes.Count >= 3);
        Assert.DoesNotContain(allModules.Nodes, n => n.Id == "mod:gen");
    }

    [Fact]
    public void SubgraphAndSearch_FollowDirectionRespectKindsAndSkipGeneratedNeighbors()
    {
        var callees = _svc.GetSubgraph(_ws, new GraphSubgraphRequest(
            null, null, ["fn:login"], "symbol", "callees", 1, ["Call"], 100, 60, null, "explorer"));
        Assert.Contains(callees.Nodes, n => n.Id == "fn:make");
        Assert.DoesNotContain(callees.Nodes, n => n.Id == "fn:gen" || n.Id.StartsWith("file:") || n.Id.StartsWith("imp:"));
        Assert.Contains(callees.Edges, e => e.Src == "fn:login" && e.Dst == "fn:make" && e.Kind == "Call");
        Assert.All(callees.Nodes, n => Assert.True(n.IsSeed == (n.Id == "fn:login")));

        var callers = _svc.GetSubgraph(_ws, new GraphSubgraphRequest(
            null, null, ["fn:make"], "symbol", "callers", 1, ["Call"], 100, 60, null, "explorer"));
        Assert.Contains(callers.Nodes, n => n.Id == "fn:login");
        Assert.DoesNotContain(callers.Nodes, n => n.Id == "fn:orders");

        var inherit = _svc.GetSubgraph(_ws, new GraphSubgraphRequest(
            null, null, ["cls:worker"], "symbol", "callees", 1, ["Inherit", "Implement"], 100, 60, null, "explorer"));
        Assert.Contains(inherit.Nodes, n => n.Id == "cls:base");
        Assert.Contains(inherit.Nodes, n => n.Id == "ifc:runner");
        Assert.Contains(inherit.Edges, e => e.Kind == "Inherit");
        Assert.Contains(inherit.Edges, e => e.Kind == "Implement");

        var members = _svc.GetSubgraph(_ws, new GraphSubgraphRequest(
            null, null, ["cls:worker"], "members", "both", 1, ["Call"], 100, 60, null, "explorer"));
        Assert.Contains(members.Nodes, n => n.Id == "m:run" && !n.IsSeed);
        Assert.Contains(members.Edges, e => e.Kind == "Member" && e.Src == "cls:worker" && e.Dst == "m:run");

        // Nonexistent seeds reported in missingIds, not crashed.
        var missing = _svc.GetSubgraph(_ws, new GraphSubgraphRequest(
            null, null, ["does-not-exist"], "symbol", "both", 1, ["Call"], 100, 60, null, "explorer"));
        Assert.Equal(["does-not-exist"], missing.MissingIds);
        Assert.Empty(missing.Nodes);

        var search = _svc.SearchSymbols(_ws, "login", null, 10);
        Assert.Contains(search, s => s.Id == "fn:login");
        var kindFiltered = _svc.SearchSymbols(_ws, "login", "route", 10);
        Assert.NotEmpty(kindFiltered);
        Assert.All(kindFiltered, s => Assert.Equal("route", s.Kind));
        Assert.Empty(_svc.SearchSymbols(_ws, "loginUser", "route", 10));
        var emptyKindSearch = _svc.SearchSymbols(_ws, "", "route", 10);
        Assert.All(emptyKindSearch, s => Assert.Equal("route", s.Kind));
    }

    [Fact]
    public void Routes_Detail_SourceAndPositions_WorkAndConfinePaths()
    {
        var routes = _svc.GetRoutes(_ws, null, 50);
        Assert.Equal(3, routes.Count);
        var login = Assert.Single(routes, r => r.Pattern == "/api/login");
        Assert.Equal("GET", login.Method);
        Assert.Equal("fn:login", login.SymbolId);
        Assert.Equal("loginUser", login.SymbolName);

        var page = Assert.Single(routes, r => r.Pattern == "/dashboard");
        Assert.Equal("PAGE", page.Method);

        var detail = _svc.GetSymbolDetail(_ws, "fn:login");
        Assert.NotNull(detail);
        Assert.Equal("fn:login", detail!.Symbol.Id);
        Assert.True(detail.Symbol.OutCalls >= 1);
        Assert.Contains(detail.Callers, c => c.Id == "route:login");
        Assert.Contains(detail.Callees, c => c.Id == "fn:make");
        Assert.Contains(detail.Routes, r => r.Pattern == "/api/login");
        Assert.Null(_svc.GetSymbolDetail(_ws, "nope"));

        var handlerDetail = _svc.GetSymbolDetail(_ws, "cls:worker");
        Assert.Equal(1, handlerDetail!.MemberCount);

        var src = _svc.GetSource(_ws, "fn:login", 100);
        Assert.True(src.Found);
        Assert.Equal("packages/web/auth.ts", src.File);
        Assert.Contains(src.Lines, l => l.Contains("loginUserBody"));

        // Path confinement: a malicious DB row pointing outside the workspace never reads host files.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_ws, ".codegraph", "codegraph.db"), Pooling = false,
        }.ToString()))
        {
            conn.Open();
            Exec(conn, "INSERT INTO nodes (id, kind, name, qualified_name, file_path, language, start_line, end_line) VALUES ('evil', 'function', 'evil', 'evil', '../outside-secret.txt', 'txt', 2, 2)");
        }
        var escaped = _svc.GetSource(_ws, "evil", 50);
        Assert.False(escaped.Found);
        Assert.Contains("escapes workspace", escaped.Message);

        // Positions round-trip and stored outside CodeGraph's directory.
        var arch0 = _svc.GetArchitecture(_ws, "project", null);
        var targetId = arch0.Nodes[0].Id;
        Assert.Equal(1, _svc.SavePositions(_ws, "arch:project:", [(targetId, 123.5, 456.25)]));
        var arch1 = _svc.GetArchitecture(_ws, "project", null);
        var moved = Assert.Single(arch1.Nodes, n => n.Id == targetId);
        Assert.Equal(123.5, moved.X);
        Assert.Equal(456.25, moved.Y);
        Assert.True(File.Exists(Path.Combine(_home, "codegraph", "ui-positions.db")));
        Assert.Equal(0, _svc.ResetPositions(_ws, "arch:module:nonexistent"));
        Assert.True(_svc.ResetPositions(_ws, "arch:project:") >= 1);
    }
}

[Collection("BlazorlyHome")]
public class CodeGraphHttpTests : BootstrapperTestBase
{
    private sealed class RunningHost : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Client { get; init; }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private static async Task<RunningHost> StartHostAsync()
    {
        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true, Token: "test-token");
        var gate = new UiAccessGate(uiArgs.Token);
        var app = await UiHost.BuildAppAsync([], uiArgs, gate, enableAutoUpdateCheck: false);
        await app.StartAsync();
        var baseUri = new Uri(app.Urls.First());
        var client = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(20) };
        return new RunningHost { App = app, Client = client };
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrWhiteSpace(text), $"Empty body for HTTP {(int)response.StatusCode}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task HttpEndpoints_ReturnCamelCaseConfinementAndToolsIntegration()
    {
        var wsDir = Path.Combine(Path.GetTempPath(), "blazorly-cg-http-ws-" + Guid.NewGuid().ToString("N")[..8]);
        if (OperatingSystem.IsMacOS() && wsDir.StartsWith("/var/", StringComparison.Ordinal))
            wsDir = "/private" + wsDir;
        Directory.CreateDirectory(wsDir);

        await using var host = await StartHostAsync();
        try
        {
            var tools = await ReadJsonAsync(await host.Client.GetAsync("/api/tools.list"));
            var toolNames = tools.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
            Assert.Contains("code_graph", toolNames);
            Assert.Contains(tools.GetProperty("featureModules").EnumerateArray(),
                m => m.GetProperty("featureKey").GetString() == "codeGraph" && m.GetProperty("loaded").GetBoolean());

            var add = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "Poly", root = wsDir }));
            var wsId = add.GetProperty("id").GetString()!;

            var st0 = await ReadJsonAsync(await host.Client.GetAsync($"/api/codegraph.status?workspaceId={wsId}"));
            Assert.False(st0.GetProperty("hasIndex").GetBoolean());
            Assert.True(st0.GetProperty("workerAvailable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, st0.GetProperty("solutionPath").ValueKind);

            // Subgraph on unindexed workspace returns 400 (not 500) with error JSON.
            var early = await host.Client.PostAsJsonAsync("/api/codegraph.subgraph", new { workspaceId = wsId, ids = new[] { "x" } });
            Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);

            // Seed a real CodeGraph-shaped SQLite index on disk and query via HTTP.
            CodeGraphExplorerQueryTests.SeedWorkspace(wsDir);

            var st = await ReadJsonAsync(await host.Client.GetAsync($"/api/codegraph.status?workspaceId={wsId}"));
            Assert.True(st.GetProperty("hasIndex").GetBoolean());
            Assert.Equal("ready", st.GetProperty("status").GetString());
            Assert.Equal(3, st.GetProperty("counts").GetProperty("routes").GetInt32());

            var arch = await ReadJsonAsync(await host.Client.GetAsync($"/api/codegraph.architecture?workspaceId={wsId}&level=project"));
            Assert.True(arch.GetProperty("nodes").GetArrayLength() >= 3);
            Assert.Equal(JsonValueKind.String, arch.GetProperty("nodes")[0].GetProperty("kind").ValueKind);

            var sub = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/codegraph.subgraph", new
            {
                workspaceId = wsId, ids = new[] { "fn:login" }, mode = "symbol", direction = "callees",
                depth = 1, edgeKinds = new[] { "Call" }, maxNodes = 50, perNodeLimit = 30, scope = "explorer",
            }));
            Assert.True(sub.GetProperty("nodes").GetArrayLength() >= 2);
            Assert.Contains(sub.GetProperty("edges").EnumerateArray(), e => e.GetProperty("kind").GetString() == "Call");

            var detailRes = await host.Client.GetAsync($"/api/codegraph.symbol?workspaceId={wsId}&id={Uri.EscapeDataString("fn:login")}");
            Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
            var detail = await ReadJsonAsync(detailRes);
            Assert.Equal("loginUser", detail.GetProperty("symbol").GetProperty("name").GetString());

            var notFound = await host.Client.GetAsync($"/api/codegraph.symbol?workspaceId={wsId}&id=does-not-exist");
            Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

            var src = await ReadJsonAsync(await host.Client.GetAsync($"/api/codegraph.source?workspaceId={wsId}&id={Uri.EscapeDataString("fn:login")}&lines=80"));
            Assert.True(src.GetProperty("found").GetBoolean());
            Assert.True(src.GetProperty("lines").GetArrayLength() > 5);

            var routes = await ReadJsonAsync(await host.Client.GetAsync($"/api/codegraph.routes?workspaceId={wsId}"));
            Assert.Equal(3, routes.GetProperty("items").GetArrayLength());

            var savePos = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/codegraph.positions", new
            {
                workspaceId = wsId, scope = "explorer", positions = new[] { new { id = "fn:login", x = 100.5, y = 50.25 } },
            }));
            Assert.Equal(1, savePos.GetProperty("saved").GetInt32());

            // Unregistered paths are rejected with 403 by workspace confinement.
            var forbidden = await host.Client.GetAsync("/api/codegraph.status?repoPath=/etc");
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            var forbiddenSource = await host.Client.GetAsync($"/api/codegraph.source?workspaceId={Uri.EscapeDataString("unknown-ws")}&id=x");
            Assert.Equal(HttpStatusCode.NotFound, forbiddenSource.StatusCode);

            // Capability toggle round-trips through settings.
            var put = await host.Client.PutAsJsonAsync("/api/settings", new
            {
                capabilities = new { toggles = new { codeGraph = false } },
            });
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            var settingsSnap = await ReadJsonAsync(await host.Client.GetAsync("/api/settings"));
            Assert.False(settingsSnap.GetProperty("capabilities").GetProperty("toggles").GetProperty("codeGraph").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(wsDir, recursive: true); } catch { }
        }
    }
}

public class CodeGraphLiveIntegrationTests
{
    private static ToolRunContext NewExecCtx() => new()
    {
        Args = JsonDocument.Parse("{}").RootElement,
        Signal = CancellationToken.None,
        DeferContextAsync = _ => Task.CompletedTask,
        ConcludeTurn = () => { },
    };

    [Fact]
    public async Task RealCodeGraphDownloadIndexMcpAndExplorerSql_WorkEndToEnd()
    {
        if (Environment.GetEnvironmentVariable("BLAZORLY_RUN_CODEGRAPH_LIVE") != "1") return;

        var root = Path.Combine(Path.GetTempPath(), "blazorly-cg-live-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var home = Path.Combine(root, "home");
        var ws = Path.Combine(root, "poly-repo");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(Path.Combine(ws, "web"));
        Directory.CreateDirectory(Path.Combine(ws, "py"));

        try
        {
            File.WriteAllText(Path.Combine(ws, "package.json"), "{\"name\":\"poly-root\",\"dependencies\":{\"express\":\"^4.18.0\"}}");
            File.WriteAllText(Path.Combine(ws, "web", "auth.ts"), """
                export interface User { id: string }
                export function createUser(name: string): User {
                  return { id: name };
                }
                export function loginUser(name: string): User {
                  return createUser(name);
                }
                """);
            File.WriteAllText(Path.Combine(ws, "web", "server.ts"), """
                import express from 'express';
                import { loginUser } from './auth';
                const app = express();
                app.get('/api/login', (req, res) => { res.send(loginUser('bob')); });
                app.listen(3000);
                """);
            File.WriteAllText(Path.Combine(ws, "py", "main.py"), """
                from flask import Flask
                app = Flask(__name__)

                def validate_order(order_id: int) -> dict:
                    return {"id": order_id}

                def process_order(order_id: int) -> dict:
                    return validate_order(order_id)

                @app.route("/orders", methods=["POST"])
                def create_order():
                    return process_order(42)
                """);

            var options = new CodeGraphOptions { HomeDirectory = home, AutoInstall = true };
            await using var sidecar = new CodeGraphSidecarService(options);
            await sidecar.EnsureInstalledAsync(CancellationToken.None);
            Assert.True(sidecar.IsInstalled);

            var indexResult = await sidecar.RunIndexAsync(ws, "full", null, CancellationToken.None);
            Assert.True(indexResult.ElapsedMs >= 0);
            Assert.True(File.Exists(Path.Combine(ws, ".codegraph", "codegraph.db")));

            // MCP direct-mode client: explore, callers, search, status.
            var mcp = sidecar.GetMcpClient();
            var explore = await mcp.CallToolAsync("codegraph_explore", new Dictionary<string, object?> { ["query"] = "loginUser createUser" },
                ws, ensureIndexed: false, CancellationToken.None);
            Assert.False(explore.IsError, explore.Text);
            Assert.Contains("loginUser", explore.Text);
            Assert.Contains("createUser", explore.Text);

            var callers = await mcp.CallToolAsync("codegraph_callers", new Dictionary<string, object?> { ["symbol"] = "createUser" },
                ws, ensureIndexed: false, CancellationToken.None);
            Assert.False(callers.IsError);
            Assert.Contains("loginUser", callers.Text);

            // Exercise the actual code_graph ToolDefinition (schema validation + arg mapping + render).
            var tool = new CodeGraphTool(sidecar);
            var prevCwd = Directory.GetCurrentDirectory();
            string exploreJson, callersJson;
            try
            {
                Directory.SetCurrentDirectory(ws);
                exploreJson = (await tool.Execute(JsonSerializer.SerializeToElement(new { operation = "explore", query = "createUser" }), NewExecCtx())).GetRawText();
                callersJson = (await tool.Execute(JsonSerializer.SerializeToElement(new { operation = "callers", symbol = "createUser", limit = 5 }), NewExecCtx())).GetRawText();
            }
            finally
            {
                Directory.SetCurrentDirectory(prevCwd);
            }

            using (var edoc = JsonDocument.Parse(exploreJson))
            {
                Assert.Null(JsonSchema.Validate(edoc.RootElement, tool.Output));
                var rendered = tool.Render(JsonSerializer.SerializeToElement(new { operation = "explore" }), edoc.RootElement);
                Assert.Single(rendered);
                Assert.Contains("createUser", edoc.RootElement.GetProperty("text").GetString());
            }
            using (var cdoc = JsonDocument.Parse(callersJson))
            {
                Assert.Contains("loginUser", cdoc.RootElement.GetProperty("text").GetString());
                Assert.False(cdoc.RootElement.GetProperty("isError").GetBoolean());
            }

            // Invalid op / missing required arg throws INVALID_ARGS via tool schema/validation.
            var badOp = await Assert.ThrowsAsync<ToolException>(() =>
                tool.Execute(JsonSerializer.SerializeToElement(new { operation = "bogus" }), NewExecCtx()));
            Assert.Equal("INVALID_ARGS", badOp.Code);

            // Explorer service SQL against the real CodeGraph SQLite schema.
            var boot = new HarnessBootstrapper(new HarnessBootOptions(HomeDirectory: Path.Combine(root, "ui-home")));
            var explorer = new CodeGraphExplorerService(boot);
            await using (explorer)
            {
                var st = explorer.GetStatus(ws);
                Assert.True(st.HasIndex, "explorer should detect real index");
                Assert.True(st.Counts.Routes >= 2, $"expected Flask and Express routes in real DB, got {st.Counts.Routes}");

                var arch = explorer.GetArchitecture(ws, "project", null);
                Assert.NotEmpty(arch.Nodes);
                Assert.True(arch.Nodes.Sum(n => n.SymbolCount) >= 6);

                var search = explorer.SearchSymbols(ws, "loginUser", null, 10);
                var login = Assert.Single(search, s => s.Name == "loginUser" && s.Kind == "function");

                var sub = explorer.GetSubgraph(ws, new GraphSubgraphRequest(
                    null, null, [login.Id], "symbol", "callees", 2, ["Call", "Instantiate"], 100, 50, null, "explorer"));
                Assert.Contains(sub.Nodes, n => n.Name == "createUser");
                Assert.Contains(sub.Edges, e => e.Kind == "Call");

                var detail = explorer.GetSymbolDetail(ws, login.Id);
                Assert.NotNull(detail);
                Assert.True(detail!.Callees.Count >= 1);

                var src = explorer.GetSource(ws, login.Id, 60);
                Assert.True(src.Found);
                Assert.Contains(src.Lines, l => l.Contains("createUser(name)"));

                var routes = explorer.GetRoutes(ws, "orders", 20);
                Assert.Contains(routes, r => r.Pattern.Contains("/orders"));

                var modules = explorer.GetArchitecture(ws, "module", arch.Nodes.First().Id);
                Assert.NotNull(modules);
            }

            await sidecar.DisposeAsync();
            Assert.False(mcp.IsRunning, "MCP process should be stopped after dispose");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
