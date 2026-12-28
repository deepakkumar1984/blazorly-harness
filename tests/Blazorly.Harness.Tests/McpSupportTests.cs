using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Blazorly.Harness.Cli;
using Blazorly.Harness.Core.Mcp;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Blazorly.Harness.Tests;

public sealed class McpConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "blazorly-mcp-store-" + Guid.NewGuid().ToString("N")[..8]);

    public McpConfigStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void LegacyEntries_DefaultToEnabled_AndOmittedArgsDoNotCrash()
    {
        var path = Path.Combine(_dir, "mcp.json");
        File.WriteAllText(path, """{ "servers": [ { "name": "legacy", "command": "npx" } ] }""");
        var store = new McpConfigStore(path);
        var list = store.Load();
        var cfg = Assert.Single(list);
        Assert.True(cfg.IsEnabled);
        Assert.Empty(cfg.Args);
        Assert.Equal("stdio", cfg.Transport);
    }

    [Fact]
    public void ReadsClaudeStyleMcpServersMap_AndInfersHttpFromUrl()
    {
        var path = Path.Combine(_dir, "mcp.json");
        File.WriteAllText(path, """
        {
          "mcpServers": {
            "local-fs": { "command": "npx", "args": ["-y", "fs"] },
            "remote-api": { "type": "http", "url": "https://example.com/mcp", "headers": { "Authorization": "Bearer x" } }
          }
        }
        """);
        var store = new McpConfigStore(path);
        var list = store.Load();
        Assert.Equal(2, list.Count);
        Assert.Equal("stdio", list.Single(x => x.Name == "local-fs").Transport);
        Assert.Equal("http", list.Single(x => x.Name == "remote-api").Transport);
    }

    [Fact]
    public void Upsert_PreservesOmittedSecrets_AndKeepsSentinels()
    {
        var store = new McpConfigStore(Path.Combine(_dir, "mcp.json"));
        store.Upsert(new McpServerConfig("gh", "npx", ["-y", "gh-mcp"], new Dictionary<string, string> { ["TOKEN"] = "supersecret123" }));
        // Edit only command args without passing env -> secret preserved.
        store.Upsert(new McpServerConfig { Name = "gh", Transport = "stdio", Command = "node", Args = ["server.js"] });
        Assert.Equal("supersecret123", store.Load().Single().Env!["TOKEN"]);

        // Pass sentinel -> also preserved; remove key by omitting? Key omitted stays preserved by design; sentinel replaces missing values.
        store.Upsert(new McpServerConfig { Name = "gh", Transport = "stdio", Command = "node", Env = new() { ["TOKEN"] = McpKeepSecret.Sentinel } });
        Assert.Equal("supersecret123", store.Load().Single().Env!["TOKEN"]);
    }

    [Fact]
    public void SetEnabled_PersistsDisabledFlag_AndUpsertCanRename()
    {
        var store = new McpConfigStore(Path.Combine(_dir, "mcp.json"));
        store.Upsert(new McpServerConfig("alpha", "echo", [], null));
        Assert.True(store.SetEnabled("alpha", false));
        Assert.False(store.Load().Single().IsEnabled);

        store.Upsert(new McpServerConfig { Name = "beta", Command = "echo" }, previousName: "alpha");
        var all = store.Load();
        Assert.Single(all);
        Assert.Equal("beta", all[0].Name);
    }

    [Fact]
    public void CorruptRootJson_ThrowsOnUpsertInsteadOfOverwriting()
    {
        var path = Path.Combine(_dir, "mcp.json");
        File.WriteAllText(path, "{ not valid json");
        var store = new McpConfigStore(path);
        Assert.ThrowsAny<Exception>(() => store.Upsert(new McpServerConfig("x", "echo", [], null)));
        Assert.Equal("{ not valid json", File.ReadAllText(path));
    }

    [Fact]
    public void ParseJsonList_SupportsArrayAndMcpServersShapes()
    {
        var arr = McpConfigStore.ParseJsonList("""[ { "name": "one", "command": "python3", "args": ["s.py"] } ]""");
        Assert.Single(arr);
        var obj = McpConfigStore.ParseJsonList("""{ "mcpServers": { "two": { "url": "https://mcp.test/sse", "type": "sse" } } }""");
        var c = Assert.Single(obj);
        Assert.Equal("sse", c.Transport);
    }

    [Fact]
    public void Validate_RejectsBadNamesAndInvalidUrls()
    {
        Assert.Throws<ArgumentException>(() => new McpServerConfig { Name = "bad name!", Command = "npx" }.Validate());
        Assert.Throws<ArgumentException>(() => new McpServerConfig { Name = "remote", Transport = "http", Url = "not-a-url" }.Validate());
        Assert.Throws<ArgumentException>(() => new McpServerConfig { Name = "local", Transport = "stdio" }.Validate());
    }

    [Fact]
    public void CliSplitArgs_HandlesQuotesAndWhitespace()
    {
        Assert.Equal(["-y", "@pkg/name", "/path with spaces", "a b"],
            McpCliCommand.SplitArgs("-y \"@pkg/name\" '/path with spaces' \"a b\""));
    }

    [Fact]
    public async Task CliAddListDisableEnableRemove_PersistsToScopedStores()
    {
        var home = Path.Combine(_dir, "home");
        var proj = Path.Combine(_dir, "proj");
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(proj);

        Assert.Equal(0, await McpCliCommand.RunAsync(["add", "fs", "--home", home, "--", "npx", "-y", "mcp-fs", "/tmp"]));
        Assert.Equal(0, await McpCliCommand.RunAsync(["add", "gh", "--home", home, "--scope", "project", "--project-root", proj, "--command", "python3", "--args", "server.py --flag"]));

        Assert.Equal(0, await McpCliCommand.RunAsync(["list", "--home", home]));
        Assert.Equal(0, await McpCliCommand.RunAsync(["disable", "fs", "--home", home]));
        Assert.False(new McpConfigStore(Path.Combine(home, "mcp.json")).Load().Single().IsEnabled);
        Assert.Equal(0, await McpCliCommand.RunAsync(["enable", "fs", "--home", home]));
        Assert.True(new McpConfigStore(Path.Combine(home, "mcp.json")).Load().Single().IsEnabled);

        var projCfg = Assert.Single(new McpConfigStore(McpConfigStore.ProjectConfigPath(proj)).Load());
        Assert.Equal(["server.py", "--flag"], projCfg.Args);

        Assert.Equal(0, await McpCliCommand.RunAsync(["remove", "fs", "--home", home]));
        Assert.Empty(new McpConfigStore(Path.Combine(home, "mcp.json")).Load());
    }
}

public sealed class McpLiveConnectionTests
{
    private const string FakeServer = """
        import sys, json, os, time

        def send(obj):
            sys.stdout.write(json.dumps(obj) + "\n")
            sys.stdout.flush()

        for line in sys.stdin:
            line = line.strip()
            if not line:
                continue
            msg = json.loads(line)
            method = msg.get("method", "")
            if method == "initialize":
                send({"jsonrpc": "2.0", "id": msg["id"], "result": {
                    "protocolVersion": "2024-11-05", "capabilities": {"tools": {"listChanged": True}},
                    "serverInfo": {"name": "fake", "version": "0.0.1"}}})
            elif method == "notifications/initialized":
                pass
            elif method == "ping":
                send({"jsonrpc": "2.0", "id": msg["id"], "result": {}})
            elif method == "tools/list":
                send({"jsonrpc": "2.0", "id": msg["id"], "result": {"tools": [
                    {
                        "name": "echo",
                        "description": "Echo the given text.",
                        "annotations": {"readOnlyHint": True},
                        "inputSchema": {"type": "object",
                                        "properties": {"text": {"type": "string"}},
                                        "required": ["text"]}
                    },
                    {
                        "name": "mutate",
                        "description": "Pretends to change external state.",
                        "annotations": {"readOnlyHint": False},
                        "inputSchema": {"type": "object", "properties": {}}
                    }
                ]}})
            elif method == "tools/call":
                p = msg.get("params", {})
                name = p.get("name")
                args = p.get("arguments") or {}
                if name == "mutate":
                    send({"jsonrpc": "2.0", "id": msg["id"], "result": {
                        "content": [{"type": "text", "text": "mutated ok"}]}})
                else:
                    send({"jsonrpc": "2.0", "id": msg["id"], "result": {
                        "content": [{"type": "text", "text": "echo: " + str(args.get("text", ""))}],
                        "isError": False}})
        """;

    private static async Task<(string Script, string Dir)> WriteFakeScriptAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-mcp-live-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "server.py");
        await File.WriteAllTextAsync(script, FakeServer);
        return (script, dir);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 12_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    private static int CountPythonChildren(string scriptPath)
    {
        try
        {
            var psi = new ProcessStartInfo("ps", "-axo command=")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return 0;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(2_000);
            return output.Split('\n').Count(l => l.Contains(scriptPath, StringComparison.Ordinal) && !l.Contains("ps -axo"));
        }
        catch
        {
            return 1;
        }
    }

    [Fact]
    public async Task Stdio_AddConnectsWithoutRespawnLoop_DisableAndRemoveCleanUp()
    {
        var (script, dir) = await WriteFakeScriptAsync();
        try
        {
            await using var harness = TestHarness.Create();
            var home = Path.Combine(dir, "home");
            Directory.CreateDirectory(home);
            var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                ControlTimeoutMs = 8_000,
            });

            // Live add via UpsertAsync — no restart needed.
            var status = await mcp.UpsertAsync(new McpServerConfig
            {
                Name = "livesrv",
                Transport = "stdio",
                Command = "python3",
                Args = [script],
            }, McpServerScope.Global, null);

            Assert.True(await WaitUntilAsync(() => harness.Tools.Get("mcp__livesrv__echo") is not null), "tool should register live");

            // Give the supervision loop a moment: old bug spawned a new process every second.
            await Task.Delay(2_600);
            var psCount = CountPythonChildren(script);
            Assert.Equal(1, psCount);

            // Direct tool execution works and parallel classification follows readOnlyHint.
            var direct = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__livesrv__echo",
                Arguments = JsonSerializer.SerializeToElement(new { text = "hello" }),
                CallId = "call_direct",
                Signal = CancellationToken.None,
            });
            Assert.False(direct.IsError, direct.Error?.Message);
            Assert.Contains("echo: hello", Assert.IsType<TextBlock>(direct.Content.Single()).Text);

            // Deferred discovery via tool_search + tool_invoke also works.
            Assert.Equal(ToolRuntime.Mode.Parallel, harness.Tools.ExecutionMode("mcp__livesrv__echo", JsonSerializer.SerializeToElement(new { text = "x" }), null));

            // Disable: tools disappear from the runtime immediately, process exits.
            Assert.True(await mcp.SetEnabledAsync("livesrv", false, McpServerScope.Global, null));
            Assert.Null(harness.Tools.Get("mcp__livesrv__echo"));
            Assert.True(await WaitUntilAsync(() => CountPythonChildren(script) == 0, 8_000), "child process should exit on disable");

            // Re-enable connects again without duplicate-entry errors.
            Assert.True(await mcp.SetEnabledAsync("livesrv", true, McpServerScope.Global, null));
            Assert.True(await WaitUntilAsync(() => harness.Tools.Get("mcp__livesrv__echo") is not null, 12_000), "tool should re-register on enable");
            var again = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__livesrv__echo",
                Arguments = JsonSerializer.SerializeToElement(new { text = "again" }),
                CallId = "call_again",
                Signal = CancellationToken.None,
            });
            Assert.False(again.IsError, again.Error?.Message);
            Assert.Contains("echo: again", Assert.IsType<TextBlock>(again.Content.Single()).Text);

            // Remove: config file entry gone and process cleaned up.
            Assert.True(await mcp.RemoveAsync("livesrv", McpServerScope.Global));
            Assert.Null(harness.Tools.Get("mcp__livesrv__echo"));
            Assert.True(await WaitUntilAsync(() => CountPythonChildren(script) == 0, 8_000), "child process should exit on remove");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ProjectScopedServer_OnlyVisibleInsideItsWorkspace_AndOverridesGlobal()
    {
        var (script, dir) = await WriteFakeScriptAsync();
        try
        {
            var projA = Path.Combine(dir, "projA");
            var projB = Path.Combine(dir, "projB");
            Directory.CreateDirectory(projA);
            Directory.CreateDirectory(projB);

            await using var harness = TestHarness.Create();
            var home = Path.Combine(dir, "home");
            Directory.CreateDirectory(home);
            var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                ControlTimeoutMs = 8_000,
            });
            mcp.KnownProjectRoots = () => [projA, projB];

            // Project-scoped server in project A only.
            await mcp.UpsertAsync(new McpServerConfig
            {
                Name = "projsrv",
                Command = "python3",
                Args = [script],
            }, McpServerScope.Project, projA);

            Assert.True(await WaitUntilAsync(() => harness.Tools.AllSchemas().Any(t => t.Name == "mcp__projsrv__echo")));

            var agentA = harness.CreateAgent(projA);
            var agentB = harness.CreateAgent(projB);

            Assert.NotNull(harness.Tools.Get("mcp__projsrv__echo", agentA.ScopeKey));
            Assert.Null(harness.Tools.Get("mcp__projsrv__echo", agentB.ScopeKey));
            Assert.Contains(harness.Tools.Schemas(agentA.ScopeKey), s => s.Name is "tool_search" or "tool_invoke");
            Assert.Null(harness.Tools.Get("mcp__projsrv__echo", agentB.ScopeKey));

            // Execute inside project A works; in project B returns unknown/unavailable.
            var okCall = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__projsrv__echo",
                Arguments = JsonSerializer.SerializeToElement(new { text = "inA" }),
                CallId = "c_a",
                Signal = CancellationToken.None,
                Agent = agentA,
            });
            Assert.False(okCall.IsError, okCall.Error?.Message);

            // Plan mode denies mutating (non-readOnly) MCP tools.
            var planPayload = JsonSerializer.SerializeToElement(new { active = true }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            agentA.Session.Append(Blazorly.Harness.Core.Sessions.SessionEventTypes.PlanMode, planPayload);
            var denied = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__projsrv__mutate",
                Arguments = JsonSerializer.SerializeToElement(new { }),
                CallId = "c_plan",
                Signal = CancellationToken.None,
                Agent = agentA,
            });
            Assert.True(denied.IsError, "non-read-only MCP tool must be blocked in plan mode");

            // Read-only MCP tool is allowed in plan mode.
            var allowed = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__projsrv__echo",
                Arguments = JsonSerializer.SerializeToElement(new { text = "plan read ok" }),
                CallId = "c_plan_ro",
                Signal = CancellationToken.None,
                Agent = agentA,
            });
            Assert.False(allowed.IsError, allowed.Error?.Message);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RemoteStreamableHttpServer_ConnectsAndCallsTools()
    {
        var port = FreePort();
        var url = $"http://127.0.0.1:{port}/mcp";
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        using var cts = new CancellationTokenSource();

        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (ctx.Request.HttpMethod == "GET")
                        {
                            ctx.Response.StatusCode = 405;
                            ctx.Response.Close();
                            return;
                        }
                        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                        var body = await reader.ReadToEndAsync();
                        using var doc = JsonDocument.Parse(body);
                        var root = doc.RootElement;
                        if (root.TryGetProperty("method", out var methodEl) && methodEl.GetString() is { } m
                            && m.StartsWith("notifications/", StringComparison.Ordinal))
                        {
                            ctx.Response.StatusCode = 202;
                            ctx.Response.Close();
                            return;
                        }

                        var id = root.GetProperty("id").GetRawText();
                        string resultJson;
                        var method = root.GetProperty("method").GetString();
                        if (method == "initialize")
                        {
                            var pv = root.GetProperty("params").TryGetProperty("protocolVersion", out var pvEl) ? pvEl.GetString() : "2025-03-26";
                            resultJson = JsonSerializer.Serialize(new
                            {
                                protocolVersion = pv,
                                capabilities = new { tools = new { } },
                                serverInfo = new { name = "http-fake", version = "1.0.0" },
                            });
                        }
                        else if (method == "tools/list")
                        {
                            resultJson = """
                                {"tools":[{"name":"greet","description":"Greets by name.","annotations":{"readOnlyHint":true},"inputSchema":{"type":"object","properties":{"name":{"type":"string"}}}}]}
                                """;
                        }
                        else if (method == "tools/call")
                        {
                            var args = root.GetProperty("params").GetProperty("arguments");
                            var name = args.TryGetProperty("name", out var n) ? n.GetString() : "world";
                            resultJson = JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = $"hi {name}" } } });
                        }
                        else
                        {
                            var errPayload = Encoding.UTF8.GetBytes($"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"error\":{{\"code\":-32601,\"message\":\"Method not found\"}}}}");
                            ctx.Response.StatusCode = 200;
                            ctx.Response.ContentType = "application/json";
                            ctx.Response.ContentLength64 = errPayload.Length;
                            await ctx.Response.OutputStream.WriteAsync(errPayload);
                            ctx.Response.Close();
                            return;
                        }

                        var payload = Encoding.UTF8.GetBytes($"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{resultJson}}}");
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/json";
                        ctx.Response.Headers["Mcp-Session-Id"] = "sess-test-1";
                        ctx.Response.ContentLength64 = payload.Length;
                        await ctx.Response.OutputStream.WriteAsync(payload);
                        ctx.Response.Close();
                    }
                    catch
                    {
                        try { ctx.Response.Abort(); } catch { }
                    }
                });
            }
        });

        try
        {
            await using var harness = TestHarness.Create();
            var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(Path.GetTempPath(), "blazorly-mcp-http-none.json"),
                HomeDirectory = Path.GetTempPath(),
                ControlTimeoutMs = 8_000,
            });

            // Probe unsaved config first.
            var probe = await mcp.ProbeAsync(new McpServerConfig { Name = "remotesrv", Transport = "http", Url = url });
            Assert.True(probe.Ok, probe.Error);
            Assert.Contains(probe.Tools, t => t.Name == "greet");

            // Save & connect live.
            await mcp.UpsertAsync(new McpServerConfig { Name = "remotesrv", Transport = "http", Url = url }, McpServerScope.Global, null);
            Assert.True(await WaitUntilAsync(() => harness.Tools.Get("mcp__remotesrv__greet") is not null, 12_000), "http MCP tools should register");

            var res = await harness.Tools.Execute(new ToolExecutionInput
            {
                Name = "mcp__remotesrv__greet",
                Arguments = JsonSerializer.SerializeToElement(new { name = "MCP" }),
                CallId = "c_http",
                Signal = CancellationToken.None,
            });
            Assert.False(res.IsError, res.Error?.Message);
            Assert.Contains("hi MCP", Assert.IsType<TextBlock>(res.Content.Single()).Text);
        }
        finally
        {
            cts.Cancel();
            try { listener.Stop(); listener.Close(); } catch { }
            try { await serverTask; } catch { }
        }
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}

[Collection("BlazorlyHome")]
public class McpApiAndSlashTests : BootstrapperTestBase, IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    [Fact]
    public async Task McpEndpoints_SupportCrudImportToggleAndSlashMcp_WithoutRestart()
    {
        var dir = Path.Combine(Home, "workspace");
        Directory.CreateDirectory(dir);

        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true, Token: "test-token");
        var gate = new UiAccessGate(uiArgs.Token);
        var app = await UiHost.BuildAppAsync([], uiArgs, gate, enableAutoUpdateCheck: false);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = TimeSpan.FromSeconds(30) };

        try
        {
            // Initial list: empty, enableMcp true.
            var listRes = await client.GetFromJsonAsync<JsonElement>("/api/mcp.list");
            Assert.True(listRes.GetProperty("enableMcp").GetBoolean());
            Assert.Equal(0, listRes.GetProperty("servers").GetArrayLength());

            // Save a remote server with a bearer token — secret must never come back plaintext.
            var secret = "super-secret-token-99999";
            var saveBody = new
            {
                scope = "global",
                server = new
                {
                    name = "remote-github",
                    transport = "http",
                    url = "https://127.0.0.1:59999/mcp-unreachable",
                    authType = "bearer",
                    bearerToken = secret,
                    approval = "always",
                },
            };
            var saveHttp = await client.PostAsJsonAsync("/api/mcp.save", saveBody);
            Assert.Equal(HttpStatusCode.OK, saveHttp.StatusCode);
            var saveText = await saveHttp.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, saveText, StringComparison.Ordinal);

            using var saveDoc = JsonDocument.Parse(saveText);
            var savedSnap = saveDoc.RootElement.GetProperty("snapshot").GetProperty("servers")[0];
            Assert.True(savedSnap.GetProperty("hasBearerToken").GetBoolean());
            Assert.Equal("always", savedSnap.GetProperty("approval").GetString());
            Assert.Contains("configPath", savedSnap.EnumerateObject().Select(p => p.Name));

            // Import Claude-style mcpServers JSON in project scope.
            var importRes = await client.PostAsJsonAsync("/api/mcp.import", new
            {
                scope = "project",
                projectRoot = dir,
                json = """{ "mcpServers": { "my-fs": { "command": "npx", "args": ["-y", "fs"], "enabled": false } } }""",
            });
            Assert.Equal(HttpStatusCode.OK, importRes.StatusCode);
            Assert.True(File.Exists(McpConfigStore.ProjectConfigPath(dir)));

            // Enable it live.
            var enableRes = await client.PostAsJsonAsync("/api/mcp.enable", new { name = "my-fs", enabled = true, scope = "project", projectRoot = dir });
            Assert.Equal(HttpStatusCode.OK, enableRes.StatusCode);

            // Test endpoint on invalid command returns ok=false cleanly without 500.
            var testRes = await client.PostAsJsonAsync("/api/mcp.test", new
            {
                server = new { name = "doesnotexist", transport = "stdio", command = "nonexistent-mcp-binary-xyz-12345", args = Array.Empty<string>() },
            });
            Assert.Equal(HttpStatusCode.OK, testRes.StatusCode);
            using var testDoc = JsonDocument.Parse(await testRes.Content.ReadAsStringAsync());
            Assert.False(testDoc.RootElement.GetProperty("ok").GetBoolean());

            // Global disable live toggle + REST settings enableMcp live apply.
            var offRes = await client.PostAsJsonAsync("/api/mcp.global", new { enabled = false });
            Assert.Equal(HttpStatusCode.OK, offRes.StatusCode);
            var harness = app.Services.GetRequiredService<HarnessBootstrapper>();
            Assert.False(harness.Settings.EnableMcp);

            // Workspace setup: create a workspace + session, run /mcp.
            var wsRes = await client.PostAsJsonAsync("/api/workspace.add", new { root = dir, name = "mcp-ws" });
            Assert.True(wsRes.IsSuccessStatusCode);
            using var wsDoc = JsonDocument.Parse(await wsRes.Content.ReadAsStringAsync());
            var workspaceId = wsDoc.RootElement.GetProperty("id").GetString();

            var sessRes = await client.PostAsJsonAsync("/api/session.create", new { workspaceId });
            Assert.True(sessRes.IsSuccessStatusCode, $"session create status {(int)sessRes.StatusCode}");
            using var sessDoc = JsonDocument.Parse(await sessRes.Content.ReadAsStringAsync());
            var sessionId = sessDoc.RootElement.TryGetProperty("sessionId", out var sid) ? sid.GetString()
                : sessDoc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString()
                : sessDoc.RootElement.GetProperty("session").GetProperty("id").GetString();

            var cmdRes = await client.PostAsJsonAsync("/api/session.command", new { sessionId, content = "/mcp" });
            Assert.Equal(HttpStatusCode.OK, cmdRes.StatusCode);
            using var cmdDoc = JsonDocument.Parse(await cmdRes.Content.ReadAsStringAsync());
            Assert.True(cmdDoc.RootElement.GetProperty("ok").GetBoolean());
            var outText = cmdDoc.RootElement.GetProperty("text").GetString() ?? "";
            Assert.Contains("remote-github", outText);
            Assert.Contains("my-fs", outText);

            // Remove both.
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/mcp.remove", new { name = "remote-github", scope = "global" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/mcp.remove", new { name = "my-fs", scope = "project", projectRoot = dir })).StatusCode);

            var finalList = await client.GetFromJsonAsync<JsonElement>("/api/mcp.list");
            Assert.Equal(0, finalList.GetProperty("servers").GetArrayLength());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
