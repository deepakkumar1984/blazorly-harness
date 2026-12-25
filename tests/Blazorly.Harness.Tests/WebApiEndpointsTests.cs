using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness;
using Blazorly.Harness.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public class WebApiEndpointsTests : BootstrapperTestBase
{
    private readonly List<string> _tempDirs = [];

    private string CreateTempWorkspace(string prefix = "ws")
    {
        var tempRoot = Path.GetTempPath();
        // On macOS /var is a symlink to /private/var; resolve the physical directory so
        // WorkspaceDeletionService's reparse-point guard accepts our test workspace.
        if (OperatingSystem.IsMacOS() && tempRoot.StartsWith("/var/", StringComparison.Ordinal))
            tempRoot = "/private" + tempRoot;
        var dir = Path.Combine(tempRoot, $"blazorly-api-{prefix}-{Guid.NewGuid():N}"[..32]);
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private sealed class RunningHost : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Client { get; init; }
        public required Uri BaseUri { get; init; }
        public required string Token { get; init; }

        public HarnessBootstrapper Harness => App.Services.GetRequiredService<HarnessBootstrapper>();
        public SessionFacade Facade => App.Services.GetRequiredService<SessionFacade>();

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }

    private async Task<RunningHost> StartHostAsync()
    {
        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true, Token: "test-token");
        var gate = new UiAccessGate(uiArgs.Token);
        var app = await UiHost.BuildAppAsync([], uiArgs, gate, enableAutoUpdateCheck: false);
        await app.StartAsync();
        var baseUri = new Uri(app.Urls.First());
        var client = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(15) };
        return new RunningHost { App = app, Client = client, BaseUri = baseUri, Token = gate.Token };
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.False(string.IsNullOrWhiteSpace(text), $"Empty body for HTTP {(int)response.StatusCode}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void RunGit(string cwd, params string[] args)
    {
        using var proc = new Process();
        proc.StartInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) proc.StartInfo.ArgumentList.Add(a);
        proc.Start();
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15_000);
        Assert.True(proc.ExitCode == 0, $"git {string.Join(' ', args)} failed: {stdout}\n{stderr}");
    }

    [Fact]
    public async Task SystemInfo_UpdateStatus_And_UnknownApiReturnsJson404()
    {
        await using var host = await StartHostAsync();

        var infoRes = await host.Client.GetAsync("/api/system.info");
        Assert.Equal(HttpStatusCode.OK, infoRes.StatusCode);
        var info = await ReadJsonAsync(infoRes);
        Assert.False(string.IsNullOrWhiteSpace(info.GetProperty("displayVersion").GetString()));
        Assert.Equal(Home, info.GetProperty("dataDirectory").GetString());

        var updateRes = await host.Client.GetAsync("/api/update.status");
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var update = await ReadJsonAsync(updateRes);
        Assert.Equal("unknown", update.GetProperty("state").GetString());

        var missingRes = await host.Client.GetAsync("/api/not-a-real-endpoint");
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
        Assert.Contains("application/json", missingRes.Content.Headers.ContentType?.MediaType ?? "");
        var missing = await ReadJsonAsync(missingRes);
        Assert.Contains("unknown API endpoint", missing.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Workspaces_Tools_Rename_AgentConfig_And_DeletePreview()
    {
        await using var host = await StartHostAsync();
        var dirA = CreateTempWorkspace("a");
        var dirB = CreateTempWorkspace("b");
        try
        {
            var addA = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "Alpha", root = dirA }));
            var idA = addA.GetProperty("id").GetString()!;
            var addB = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "Beta", root = dirB }));
            var idB = addB.GetProperty("id").GetString()!;

            var renameRes = await host.Client.PostAsJsonAsync("/api/workspace.rename", new { id = idA, name = "Alpha Renamed" });
            Assert.Equal(HttpStatusCode.OK, renameRes.StatusCode);

            var defRes = await host.Client.PostAsJsonAsync("/api/workspace.setDefault", new { id = idB });
            Assert.Equal(HttpStatusCode.OK, defRes.StatusCode);

            var list = await ReadJsonAsync(await host.Client.GetAsync("/api/workspace.list"));
            Assert.Equal(idB, list.GetProperty("defaultWorkspaceId").GetString());
            var names = list.GetProperty("workspaces").EnumerateArray().Select(w => w.GetProperty("name").GetString()).ToList();
            Assert.Contains("Alpha Renamed", names);
            Assert.Contains("Beta", names);

            var tools = await ReadJsonAsync(await host.Client.GetAsync("/api/tools.list"));
            Assert.True(tools.GetProperty("tools").GetArrayLength() > 0);
            Assert.True(tools.GetProperty("groups").GetArrayLength() > 0);
            Assert.False(string.IsNullOrWhiteSpace(tools.GetProperty("defaultSystemInstructions").GetString()));

            // Set custom instructions + restricted tools
            var firstTool = tools.GetProperty("tools")[0].GetProperty("name").GetString()!;
            var cfg = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.agentConfig", new
            {
                id = idA,
                systemPrompt = "Always answer in haiku.",
                enabledTools = new[] { firstTool },
            }));
            Assert.Equal("Always answer in haiku.", cfg.GetProperty("workspace").GetProperty("systemPrompt").GetString());
            Assert.Equal([firstTool], cfg.GetProperty("workspace").GetProperty("enabledTools").EnumerateArray().Select(e => e.GetString()!).ToArray());

            // Delete preview works without deleting anything
            var previewRes = await host.Client.GetAsync($"/api/workspace.deletePreview?id={Uri.EscapeDataString(idA)}");
            Assert.Equal(HttpStatusCode.OK, previewRes.StatusCode);
            var preview = await ReadJsonAsync(previewRes);
            Assert.Equal(idA, preview.GetProperty("workspace").GetProperty("id").GetString());
            Assert.Equal(0, preview.GetProperty("totalSessions").GetInt32());
            Assert.True(Directory.Exists(dirA));
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task WorkspaceFiles_Crud_ConcurrencyConflict_And_UnregisteredRootForbidden()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("files");
        var outsiderDir = CreateTempWorkspace("outside");
        try
        {
            var add = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "FilesWs", root = wsDir }));
            var wsId = add.GetProperty("id").GetString()!;

            // Unregistered root is rejected with 403
            var forbiddenRes = await host.Client.GetAsync($"/api/workspace.files.list?root={Uri.EscapeDataString(outsiderDir)}");
            Assert.Equal(HttpStatusCode.Forbidden, forbiddenRes.StatusCode);

            // Mkdir + create + write
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/workspace.files.mkdir", new { workspaceId = wsId, path = "src" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/workspace.files.create", new { workspaceId = wsId, path = "src/hello.txt" })).StatusCode);

            var initial = await ReadJsonAsync(await host.Client.GetAsync($"/api/workspace.files.read?workspaceId={wsId}&path=src/hello.txt"));
            var v0 = initial.GetProperty("version").GetString()!;

            var written = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.files.write", new
            {
                workspaceId = wsId,
                path = "src/hello.txt",
                content = "hello phase 0\n",
                expectedVersion = v0,
            }));
            var v1 = written.GetProperty("version").GetString()!;
            Assert.NotEqual(v0, v1);

            // Stale expectedVersion returns 409 Conflict
            var conflictRes = await host.Client.PostAsJsonAsync("/api/workspace.files.write", new
            {
                workspaceId = wsId,
                path = "src/hello.txt",
                content = "stale overwrite",
                expectedVersion = v0,
            });
            Assert.Equal(HttpStatusCode.Conflict, conflictRes.StatusCode);
            var conflict = await ReadJsonAsync(conflictRes);
            Assert.True(conflict.GetProperty("conflict").GetBoolean());

            // List + stat + rename + delete
            var listed = await ReadJsonAsync(await host.Client.GetAsync($"/api/workspace.files.list?workspaceId={wsId}&path=src"));
            Assert.Equal("hello.txt", Assert.Single(listed.GetProperty("entries").EnumerateArray()).GetProperty("name").GetString());

            var stat = await ReadJsonAsync(await host.Client.GetAsync($"/api/workspace.files.stat?workspaceId={wsId}&path=src/hello.txt"));
            Assert.True(stat.GetProperty("exists").GetBoolean());
            Assert.Equal(v1, stat.GetProperty("version").GetString());

            var renamed = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.files.rename", new
            {
                workspaceId = wsId,
                path = "src/hello.txt",
                newName = "renamed.txt",
            }));
            Assert.Equal("src/renamed.txt", renamed.GetProperty("newPath").GetString());

            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/workspace.files.delete", new { workspaceId = wsId, path = "src/renamed.txt" })).StatusCode);
            var afterDelete = await ReadJsonAsync(await host.Client.GetAsync($"/api/workspace.files.stat?workspaceId={wsId}&path=src/renamed.txt"));
            Assert.False(afterDelete.GetProperty("exists").GetBoolean());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task Git_Status_Diff_Stage_Unstage_And_Commit()
    {
        await using var host = await StartHostAsync();
        var nonGitDir = CreateTempWorkspace("nogit");
        var gitDir = CreateTempWorkspace("git");
        try
        {
            var nonGit = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "NoGit", root = nonGitDir }));
            var nonGitStatus = await ReadJsonAsync(await host.Client.GetAsync($"/api/git.status?workspaceId={nonGit.GetProperty("id").GetString()}"));
            Assert.False(nonGitStatus.GetProperty("isRepository").GetBoolean());

            RunGit(gitDir, "init");
            RunGit(gitDir, "config", "user.email", "test@blazorly.local");
            RunGit(gitDir, "config", "user.name", "Test User");
            File.WriteAllText(Path.Combine(gitDir, "README.md"), "# initial\n");
            RunGit(gitDir, "add", "README.md");
            RunGit(gitDir, "commit", "-m", "initial commit");

            var gitWs = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "GitWs", root = gitDir }));
            var wsId = gitWs.GetProperty("id").GetString()!;

            // Untracked file diff + status
            File.WriteAllText(Path.Combine(gitDir, "notes.txt"), "line one\nline two\n");
            var st1 = await ReadJsonAsync(await host.Client.GetAsync($"/api/git.status?workspaceId={wsId}"));
            Assert.True(st1.GetProperty("isRepository").GetBoolean());
            Assert.Equal(1, st1.GetProperty("untracked").GetArrayLength());

            var untrackedDiff = await ReadJsonAsync(await host.Client.GetAsync($"/api/git.diff?workspaceId={wsId}&path=notes.txt&untracked=true"));
            Assert.Contains("+line one", untrackedDiff.GetProperty("diff").GetString());

            // Stage -> staged diff -> unstage -> stage all -> commit
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/git.stage", new { workspaceId = wsId, paths = new[] { "notes.txt" } })).StatusCode);
            var stagedDiff = await ReadJsonAsync(await host.Client.GetAsync($"/api/git.diff?workspaceId={wsId}&path=notes.txt&staged=true"));
            Assert.Contains("+line two", stagedDiff.GetProperty("diff").GetString());

            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/git.unstage", new { workspaceId = wsId, paths = new[] { "notes.txt" } })).StatusCode);
            var stAfterUnstage = await ReadJsonAsync(await host.Client.GetAsync($"/api/git.status?workspaceId={wsId}"));
            Assert.Equal(0, stAfterUnstage.GetProperty("staged").GetArrayLength());

            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/git.stage", new { workspaceId = wsId, all = true })).StatusCode);
            var commit = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/git.commit", new { workspaceId = wsId, message = "add notes" }));
            Assert.True(commit.GetProperty("ok").GetBoolean());
            Assert.Equal(0, commit.GetProperty("status").GetProperty("total").GetInt32());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task Sessions_Snapshot_Trajectory_Model_Sandbox_Queue_Attachment_And_Delete()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("sess");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "SessWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;

            // Empty POST still works (backwards compatible) AND explicit workspaceId works
            var createdEmpty = await ReadJsonAsync(await host.Client.PostAsync("/api/session.create", content: null));
            Assert.False(string.IsNullOrWhiteSpace(createdEmpty.GetProperty("id").GetString()));

            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var sessionId = created.GetProperty("id").GetString()!;
            Assert.Equal(wsId, created.GetProperty("workspaceId").GetString());

            // Commands catalog & summaries
            var commands = await ReadJsonAsync(await host.Client.GetAsync("/api/session.commands"));
            var commandNames = commands.GetProperty("commands").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToList();
            Assert.Contains("/compact", commandNames);
            Assert.Contains("/review", commandNames);
            Assert.Contains("/security-audit", commandNames);

            var summaries = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.summaries?workspaceId={wsId}"));
            Assert.Contains(summaries.GetProperty("sessions").EnumerateArray(), s => s.GetProperty("id").GetString() == sessionId);

            // Sandbox + model + rename + slash command
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.setSandbox", new { sessionId, mode = "workspace-write" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.setModel", new { sessionId, provider = "openai", model = "gpt-5.4", reasoningEffort = "high" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.rename", new { sessionId, content = "Phase 0 Chat" })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.command", new { sessionId, content = "/help" })).StatusCode);

            // Inbox queue edit / steer / remove
            var session = host.Harness.Sessions.Get(sessionId)!;
            var agent = host.Facade.EnsureAgent(session);
            var queuedMsg = new Message(Ids.NewMessageId(), "user", [new TextBlock("first queued")], MessageSource.User());
            agent.Inbox.Insert(queuedMsg, InboxTarget.NextTurn);

            var snap = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={sessionId}&take=50"));
            Assert.Equal("Phase 0 Chat", snap.GetProperty("title").GetString());
            Assert.Equal("workspace-write", snap.GetProperty("sandboxMode").GetString());
            Assert.Equal("openai", snap.GetProperty("route").GetProperty("provider").GetString());
            Assert.Equal("gpt-5.4", snap.GetProperty("route").GetProperty("model").GetString());
            Assert.Equal("high", snap.GetProperty("route").GetProperty("reasoningEffort").GetString());
            Assert.Equal(1, snap.GetProperty("queue").GetProperty("nextTurn").GetArrayLength());

            // Switching models with reasoningEffort omitted must preserve the current effort,
            // and the remembered effort must appear in settings and apply to newly created chats.
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.setModel", new { sessionId, provider = "openai", model = "gpt-5.4" })).StatusCode);
            var afterModelReselect = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={sessionId}&take=50"));
            Assert.Equal("high", afterModelReselect.GetProperty("route").GetProperty("reasoningEffort").GetString());

            var settingsAfterEffort = await ReadJsonAsync(await host.Client.GetAsync("/api/settings"));
            Assert.Equal("high", settingsAfterEffort.GetProperty("activeReasoningEffort").GetString());

            var secondChat = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var secondChatId = secondChat.GetProperty("id").GetString()!;
            var secondSnap = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={secondChatId}&take=50"));
            Assert.Equal("high", secondSnap.GetProperty("route").GetProperty("reasoningEffort").GetString());
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.delete", new { sessionId = secondChatId })).StatusCode);

            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.queue.edit", new { sessionId, messageId = queuedMsg.Id, content = "edited queued" })).StatusCode);
            var editedId = agent.Inbox.NextTurn[0].Id;
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.queue.steer", new { sessionId, messageId = editedId })).StatusCode);
            Assert.Empty(agent.Inbox.NextTurn);
            Assert.Single(agent.Inbox.NextStep);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.queue.remove", new { sessionId, messageId = editedId })).StatusCode);
            Assert.Empty(agent.Inbox.NextStep);

            // Structured & raw trajectory + stats
            var trajStruct = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.trajectory?id={sessionId}&mode=structured"));
            Assert.Equal("structured", trajStruct.GetProperty("mode").GetString());
            Assert.True(trajStruct.GetProperty("totalEvents").GetInt32() > 0);

            var trajRaw = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.trajectory?id={sessionId}&mode=raw&page=0"));
            Assert.Equal("raw", trajRaw.GetProperty("mode").GetString());
            Assert.True(trajRaw.GetProperty("rows").GetArrayLength() > 0);

            var stats = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.stats?id={sessionId}"));
            Assert.Equal(sessionId, stats.GetProperty("id").GetString());

            // Upload attachment and read back via /api/session.attachment
            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(sessionId), "sessionId");
            form.Add(new ByteArrayContent(pngBytes), "file", "shot.png");
            var uploaded = await ReadJsonAsync(await host.Client.PostAsync("/api/session.uploadFile", form));
            var attId = uploaded.GetProperty("id").GetString()!;

            var attRes = await host.Client.GetAsync($"/api/session.attachment?id={Uri.EscapeDataString(attId)}");
            Assert.Equal(HttpStatusCode.OK, attRes.StatusCode);
            Assert.Equal("nosniff", Assert.Single(attRes.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(pngBytes, await attRes.Content.ReadAsByteArrayAsync());

            // Clear todos + delete session
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.todos.clear", new { sessionId })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/session.delete", new { sessionId })).StatusCode);
            var afterDelete = await host.Client.GetAsync($"/api/session.snapshot?id={sessionId}");
            Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task Settings_SaveProvider_MasksSecrets_PreservesKeyOnEdit_And_UpdatesPreferences()
    {
        await using var host = await StartHostAsync();
        const string secretKey = "sk-super-secret-value-987654321";

        // Save a custom gateway with a secret key
        var saveRes = await host.Client.PostAsJsonAsync("/api/settings.provider.save", new
        {
            isCustom = true,
            id = "my-gw",
            baseUrl = "https://gw.example.com/v1",
            apiType = "openai",
            apiKey = secretKey,
            models = new[] { new { id = "gw-fast", contextWindowTokens = (long?)128_000, maxOutputTokens = (int?)8192 } },
            makeDefault = true,
        });
        Assert.Equal(HttpStatusCode.OK, saveRes.StatusCode);
        var rawSettingsText = await saveRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(secretKey, rawSettingsText); // plaintext secret is never echoed back

        using var doc = JsonDocument.Parse(rawSettingsText);
        var root = doc.RootElement;
        Assert.Equal("my-gw", root.GetProperty("activeProvider").GetString());
        Assert.Equal("gw-fast", root.GetProperty("activeModel").GetString());
        var gwRow = root.GetProperty("providers").EnumerateArray().Single(p => p.GetProperty("id").GetString() == "my-gw");
        Assert.True(gwRow.GetProperty("hasSavedKey").GetBoolean());
        Assert.Equal("saved", gwRow.GetProperty("keyStatus").GetString());
        Assert.Contains("4321", gwRow.GetProperty("keyHint").GetString());

        // Editing provider with apiKey omitted (null) preserves the saved key!
        var editRes = await host.Client.PostAsJsonAsync("/api/settings.provider.save", new
        {
            isCustom = true,
            originalName = "my-gw",
            id = "my-gw",
            baseUrl = "https://gw.example.com/v1",
            apiType = "responses",
            apiKey = (string?)null,
            models = new[] { new { id = "gw-fast" }, new { id = "gw-smart" } },
        });
        Assert.Equal(HttpStatusCode.OK, editRes.StatusCode);
        Assert.Equal(secretKey, host.Harness.Settings.ApiKeyFor("my-gw"));

        // PUT /api/settings updates answerStyle, tokenSaver, context, sandbox
        var putRes = await host.Client.PutAsJsonAsync("/api/settings", new
        {
            answerStyle = "technical",
            tokenSaver = new { toolOutput = true, minimalCode = true },
            context = new { compactionThreshold = 0.8 },
            sandbox = new { mode = "workspace-write" },
        });
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var updated = await ReadJsonAsync(putRes);
        Assert.Equal("technical", updated.GetProperty("answers").GetProperty("answerStyle").GetString());
        Assert.True(updated.GetProperty("tokenSaver").GetProperty("toolOutput").GetBoolean());
        Assert.True(updated.GetProperty("tokenSaver").GetProperty("minimalCode").GetBoolean());
        Assert.Equal(0.8, updated.GetProperty("context").GetProperty("compactionThreshold").GetDouble(), 2);
        Assert.Equal("workspace-write", updated.GetProperty("sandbox").GetProperty("mode").GetString());

        // Remove provider clears it
        var removeRes = await host.Client.PostAsJsonAsync("/api/settings.provider.remove", new { id = "my-gw" });
        Assert.Equal(HttpStatusCode.OK, removeRes.StatusCode);
        var afterRemove = await ReadJsonAsync(removeRes);
        Assert.Equal("", afterRemove.GetProperty("activeProvider").GetString());
        Assert.DoesNotContain(afterRemove.GetProperty("providers").EnumerateArray(), p => p.GetProperty("id").GetString() == "my-gw");
    }

    [Fact]
    public async Task Settings_ManualModelLimits_ImmediatelyUpdateSessionContextWindow()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("ctx");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "ctx-ws", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;

            // Gateway reports 128K for ds/deepseek-flash; global context window is 500K.
            await host.Client.PutAsJsonAsync("/api/settings", new { context = new { contextWindowTokens = 500_000L } });
            await host.Client.PostAsJsonAsync("/api/settings.provider.save", new
            {
                isCustom = true,
                id = "9router",
                baseUrl = "https://gw.example.com/v1",
                apiType = "responses",
                models = new[] { new { id = "ds/deepseek-flash", contextWindowTokens = (long?)128_000, maxOutputTokens = (int?)64_000 } },
                makeDefault = true,
            });

            var createRes = await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId });
            var sessionId = (await ReadJsonAsync(createRes)).GetProperty("id").GetString()!;

            var before = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={sessionId}"));
            Assert.Equal(128_000, before.GetProperty("context").GetProperty("contextWindowTokens").GetInt64());
            Assert.Equal(128_000, before.GetProperty("route").GetProperty("modelContextWindowTokens").GetInt64());
            Assert.Equal(500_000, before.GetProperty("route").GetProperty("configuredContextWindowTokens").GetInt64());

            // User overrides ds/deepseek-flash to 1M in Providers: cached snapshot immediately reflects 500K cap.
            var saveOverride = await host.Client.PostAsJsonAsync("/api/settings.provider.save", new
            {
                isCustom = true,
                originalName = "9router",
                id = "9router",
                baseUrl = "https://gw.example.com/v1",
                apiType = "responses",
                models = new[] { new { id = "ds/deepseek-flash", contextWindowTokens = (long?)1_000_000, maxOutputTokens = (int?)256_000, manualLimits = true } },
            });
            Assert.Equal(HttpStatusCode.OK, saveOverride.StatusCode);
            var savedSettings = await ReadJsonAsync(saveOverride);
            var savedModel = savedSettings.GetProperty("activeModels").EnumerateArray().Single();
            Assert.True(savedModel.GetProperty("manualLimits").GetBoolean());
            Assert.Equal(1_000_000, savedModel.GetProperty("contextWindowTokens").GetInt64());

            var afterOverride = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={sessionId}"));
            Assert.Equal(500_000, afterOverride.GetProperty("context").GetProperty("contextWindowTokens").GetInt64());
            Assert.Equal(1_000_000, afterOverride.GetProperty("route").GetProperty("modelContextWindowTokens").GetInt64());

            // Raising the global setting to 1M immediately lifts the session meter to 1M as well.
            await host.Client.PutAsJsonAsync("/api/settings", new { context = new { contextWindowTokens = 1_000_000L } });
            var afterCapRaise = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={sessionId}"));
            Assert.Equal(1_000_000, afterCapRaise.GetProperty("context").GetProperty("contextWindowTokens").GetInt64());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task RunCommands_Start_And_TerminalLifecycle()
    {
        File.WriteAllText(Path.Combine(Home, "settings.json"), """{"enableTerminals":true}""");
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("run");
        try
        {
            File.WriteAllText(Path.Combine(wsDir, "package.json"), """{"name":"demo","scripts":{"hi":"echo hello-phase-0"}}""");
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "RunWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;

            var cmds = await ReadJsonAsync(await host.Client.GetAsync($"/api/run.commands?workspaceId={wsId}"));
            var hiCmd = cmds.GetProperty("commands").EnumerateArray().First(c => c.GetProperty("label").GetString() == "hi");
            var cmdId = hiCmd.GetProperty("id").GetString()!;

            var started = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/run.start", new { workspaceId = wsId, commandId = cmdId }));
            var runId = started.GetProperty("id").GetString()!;

            // Wait briefly for the short echo command to finish
            string output = "";
            for (var i = 0; i < 40; i++)
            {
                var current = await ReadJsonAsync(await host.Client.GetAsync($"/api/run.get?id={Uri.EscapeDataString(runId)}"));
                output = current.GetProperty("output").GetString() ?? "";
                if (!current.GetProperty("running").GetBoolean()) break;
                await Task.Delay(100);
            }
            Assert.Contains("hello-phase-0", output);

            var runList = await ReadJsonAsync(await host.Client.GetAsync($"/api/run.list?workspaceId={wsId}"));
            Assert.Contains(runList.GetProperty("runs").EnumerateArray(), r => r.GetProperty("id").GetString() == runId);

            if (!OperatingSystem.IsWindows())
            {
                var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
                var sessionId = created.GetProperty("id").GetString()!;

                var status = await ReadJsonAsync(await host.Client.GetAsync($"/api/terminal.status?sessionId={sessionId}"));
                Assert.True(status.GetProperty("supported").GetBoolean());

                var opened = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/terminal.open", new { sessionId }));
                var termId = opened.GetProperty("terminalId").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(termId));

                var sent = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/terminal.send", new { sessionId, terminalId = termId, text = "echo term-ok" }));
                var termOut = sent.GetProperty("output").GetString() ?? "";
                for (var i = 0; i < 20 && !termOut.Contains("term-ok", StringComparison.Ordinal); i++)
                {
                    await Task.Delay(100);
                    var read = await ReadJsonAsync(await host.Client.GetAsync($"/api/terminal.read?sessionId={sessionId}&terminalId={Uri.EscapeDataString(termId)}"));
                    termOut = read.GetProperty("output").GetString() ?? "";
                }
                Assert.Contains("term-ok", termOut);

                Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/terminal.clear", new { sessionId, terminalId = termId })).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsJsonAsync("/api/terminal.close", new { sessionId, terminalId = termId })).StatusCode);
            }
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task Interactions_PendingEndpoint_And_EnrichedWebSocketEvents()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("ask");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "AskWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;
            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var sessionId = created.GetProperty("id").GetString()!;

            // Connect WebSocket with replay=false so we only receive live events
            using var wsClient = new ClientWebSocket();
            var wsUri = new Uri($"ws://127.0.0.1:{host.BaseUri.Port}/api/events?sessionId={Uri.EscapeDataString(sessionId)}&replay=false");
            await wsClient.ConnectAsync(wsUri, CancellationToken.None);

            var askTask = host.Harness.UserQuestions.AskAsync(
                new AskRequest(
                    [new AskQuestion("q1", "Approve this plan?", "Plan", [new AskOption("Approve"), new AskOption("Revise")])],
                    new AskOrigin(sessionId),
                    new AskDocument("Migration Plan", "# Phase 0\n## Endpoints\nExpose missing routes.")),
                CancellationToken.None);

            // Receive the enriched ui/question-requested WS frame
            var requestedMsg = await ReceiveWsJsonAsync(wsClient);
            Assert.Equal("ui/question-requested", requestedMsg.GetProperty("event").GetProperty("Type").GetString());
            var reqData = requestedMsg.GetProperty("event").GetProperty("data");
            var askId = reqData.GetProperty("id").GetString()!;
            Assert.Equal("question", reqData.GetProperty("kind").GetString());
            Assert.Equal("Migration Plan", reqData.GetProperty("document").GetProperty("title").GetString());

            // Verify GET /api/interaction.pending returns full payload + ATX outline
            var pending = await ReadJsonAsync(await host.Client.GetAsync($"/api/interaction.pending?sessionId={sessionId}"));
            var item = Assert.Single(pending.GetProperty("interactions").EnumerateArray());
            Assert.Equal(askId, item.GetProperty("id").GetString());
            Assert.Equal(2, item.GetProperty("document").GetProperty("outline").GetArrayLength());

            // Answer via HTTP and confirm both the AskAsync task and WS resolved event complete
            var ansRes = await host.Client.PostAsJsonAsync("/api/interaction.answer", new { id = askId, answer = "q1=Approve" });
            Assert.Equal(HttpStatusCode.OK, ansRes.StatusCode);

            var answers = await askTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("Approve", Assert.Single(answers).Text);

            var resolvedMsg = await ReceiveWsJsonAsync(wsClient);
            Assert.Equal("ui/question-resolved", resolvedMsg.GetProperty("event").GetProperty("Type").GetString());
            Assert.Equal(askId, resolvedMsg.GetProperty("event").GetProperty("data").GetProperty("id").GetString());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task ReactSpa_ServesStaticAssetsAndClientRoutes()
    {
        // Point BLAZORLY_APP_DIST at a controlled fixture so this test is self-contained even without prior npm build.
        var fakeDist = CreateTempWorkspace("spa");
        Directory.CreateDirectory(Path.Combine(fakeDist, "assets"));
        await File.WriteAllTextAsync(Path.Combine(fakeDist, "index.html"), "<!doctype html><div id=\"root\">spa-ok</div>");
        await File.WriteAllTextAsync(Path.Combine(fakeDist, "assets", "app-abc123.js"), "console.log('ok');");

        var prevDist = Environment.GetEnvironmentVariable("BLAZORLY_APP_DIST");
        Environment.SetEnvironmentVariable("BLAZORLY_APP_DIST", fakeDist);
        try
        {
            await using (var host = await StartHostAsync())
            {
                var info = await ReadJsonAsync(await host.Client.GetAsync("/api/system.info"));
                Assert.Equal("react", info.GetProperty("uiMode").GetString());

                // Root & client-side SPA routes return index.html with no-cache
                foreach (var route in new[] { "/", "/session/demo-123", "/settings", "/code" })
                {
                    var res = await host.Client.GetAsync(route);
                    Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                    Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
                    Assert.Contains("no-cache", res.Headers.CacheControl?.ToString() ?? "");
                    var html = await res.Content.ReadAsStringAsync();
                    Assert.Contains("spa-ok", html);
                }

                // Content-hashed asset gets immutable long-lived cache header
                var jsRes = await host.Client.GetAsync("/assets/app-abc123.js");
                Assert.Equal(HttpStatusCode.OK, jsRes.StatusCode);
                Assert.Contains("immutable", jsRes.Headers.CacheControl?.ToString() ?? "");

                // Missing asset returns real 404 (not SPA HTML)
                var missingAsset = await host.Client.GetAsync("/assets/does-not-exist.js");
                Assert.Equal(HttpStatusCode.NotFound, missingAsset.StatusCode);

                // Unknown API routes (with and without dots) return JSON 404
                foreach (var badApi in new[] { "/api/does-not-exist", "/api/session.nope" })
                {
                    var apiRes = await host.Client.GetAsync(badApi);
                    Assert.Equal(HttpStatusCode.NotFound, apiRes.StatusCode);
                    Assert.Equal("application/json", apiRes.Content.Headers.ContentType?.MediaType);
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("BLAZORLY_APP_DIST", prevDist);
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task Host_ShutsDownPromptly_WithOpenEventStreamWebSocket()
    {
        var host = await StartHostAsync();
        using var wsClient = new ClientWebSocket();
        try
        {
            var wsUri = new Uri($"ws://127.0.0.1:{host.BaseUri.Port}/api/events?replay=false");
            await wsClient.ConnectAsync(wsUri, CancellationToken.None);

            // Simulate Ctrl+C while a browser tab still holds /api/events open.
            var sw = Stopwatch.StartNew();
            await host.App.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3),
                $"Expected prompt shutdown with open /api/events WebSocket, took {sw.Elapsed.TotalSeconds:F2}s");
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [Fact]
    public async Task ToolsList_ExposesFeatureModules_AndSessionSnapshot_ExposesSpeed()
    {
        var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("speed-tools");
        try
        {
            var toolsPayload = await ReadJsonAsync(await host.Client.GetAsync("/api/tools.list"));
            var modules = toolsPayload.GetProperty("featureModules").EnumerateArray().ToList();
            Assert.NotEmpty(modules);
            var web = modules.Single(m => m.GetProperty("featureKey").GetString() == "web");
            Assert.True(web.GetProperty("loaded").GetBoolean());
            Assert.Contains(web.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()),
                n => n == "web_search");
            var terminals = modules.Single(m => m.GetProperty("featureKey").GetString() == "terminals");
            Assert.False(terminals.GetProperty("loaded").GetBoolean());

            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "SpeedWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;
            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var sessionId = created.GetProperty("id").GetString()!;
            var snapshot = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={Uri.EscapeDataString(sessionId)}"));
            var speed = snapshot.GetProperty("speed");
            Assert.False(speed.GetProperty("isStreaming").GetBoolean());
            Assert.Equal(0, speed.GetProperty("measuredSteps").GetInt32());
        }
        finally
        {
            await host.DisposeAsync();
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task TodosClearEndpoint_DefaultsToCompletedOnly_AndPreservesOpenTasks()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("todos-clear");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "TodosWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;
            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var sessionId = created.GetProperty("id").GetString()!;
            var session = host.Facade.Harness.Sessions.Get(sessionId)!;

            session.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
            session.Append(SessionEventTypes.TodoWrite, new SessionPayloads.TodoWrite(
            [
                new TodoItem("Done first", TodoItem.Completed),
                new TodoItem("Done second", TodoItem.Completed),
                new TodoItem("Active WIP", TodoItem.InProgress),
                new TodoItem("Not started yet", TodoItem.Pending),
            ]));
            session.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));

            // Default clear (no mode specified) clears ONLY completed tasks.
            var clearRes = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.todos.clear", new { sessionId }));
            Assert.True(clearRes.GetProperty("ok").GetBoolean());
            Assert.Equal(2, clearRes.GetProperty("cleared").GetInt32());

            var snapshot = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={Uri.EscapeDataString(sessionId)}"));
            var todos = snapshot.GetProperty("todos").EnumerateArray()
                .Select(t => (Content: t.GetProperty("content").GetString()!, Status: t.GetProperty("status").GetString()!))
                .ToList();
            Assert.Equal(
            [
                ("Active WIP", TodoItem.InProgress),
                ("Not started yet", TodoItem.Pending),
            ], todos);

            // Clearing again when only open tasks remain is a safe no-op.
            var seqBefore = session.Seq;
            var secondClear = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.todos.clear", new { sessionId, mode = "completed" }));
            Assert.Equal(0, secondClear.GetProperty("cleared").GetInt32());
            Assert.Equal(seqBefore, session.Seq);

            // Explicit mode="all" still clears the full list when requested.
            var clearAll = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.todos.clear", new { sessionId, mode = "all" }));
            Assert.Equal(2, clearAll.GetProperty("cleared").GetInt32());
            var afterAll = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={Uri.EscapeDataString(sessionId)}"));
            Assert.Empty(afterAll.GetProperty("todos").EnumerateArray());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task SessionSnapshot_DelegationShowsChildActivityAndRestartClearsFailure()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("delegation-activity");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "AgentWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;
            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var parentId = created.GetProperty("id").GetString()!;
            var parent = host.Harness.Sessions.Get(parentId)!;
            var child = host.Harness.Sessions.Create($"session-sub-api-{Guid.NewGuid():N}",
                new SessionMeta(Cwd: wsDir, ParentSession: parentId, DelegationDepth: 1));

            parent.Append(SessionEventTypes.SubagentStatus,
                new SessionPayloads.SubagentStatusPayload(child.Id, "api worker", "error", "failed before"));
            child.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));
            child.Append(SessionEventTypes.StepStart, new SessionPayloads.StepStart(1, 1));
            child.Append(SessionEventTypes.AssistantChunk,
                new SessionPayloads.AssistantChunk(1, 1, new ReasoningDeltaChunk(0, "working")));

            var snapshot = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={Uri.EscapeDataString(parentId)}"));
            var row = Assert.Single(snapshot.GetProperty("delegations").EnumerateArray());
            Assert.Equal("running", row.GetProperty("status").GetString());
            Assert.True(row.GetProperty("isInProgress").GetBoolean());
            Assert.Equal("Thinking", row.GetProperty("activity").GetString());
            Assert.Equal("api worker", row.GetProperty("description").GetString());
            Assert.True(!row.TryGetProperty("summary", out var summary) || summary.ValueKind == JsonValueKind.Null);

            child.Append(SessionEventTypes.ToolCall,
                new SessionPayloads.ToolCall(1, 1, "call-1", "bash", "{\"command\":\"echo hi\"}"));
            var toolSnapshot = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={Uri.EscapeDataString(parentId)}"));
            var toolRow = Assert.Single(toolSnapshot.GetProperty("delegations").EnumerateArray());
            Assert.Contains("bash", toolRow.GetProperty("activity").GetString());
            Assert.Contains("echo hi", toolRow.GetProperty("activity").GetString());

            var surfaceAppend = new Session.AppendOptions(SurfaceOp: new SurfaceOp.Append());
            child.Append(SessionEventTypes.ToolResult,
                new SessionPayloads.ToolResult(1, 1, Message.CreateToolResult("call-1", [new TextBlock("hi")])), surfaceAppend);
            child.Append(SessionEventTypes.AssistantMessage,
                new SessionPayloads.AssistantMessage(1, 1, Message.CreateAssistant("scripted", "test", [new TextBlock("done after restart")])), surfaceAppend);
            child.Append(SessionEventTypes.StepEnd, new SessionPayloads.StepEnd(1, 1));
            child.Append(SessionEventTypes.TurnEnd, new SessionPayloads.TurnEnd(1, new TurnEndReason.Completed()));

            var doneSnapshot = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.snapshot?id={Uri.EscapeDataString(parentId)}"));
            var doneRow = Assert.Single(doneSnapshot.GetProperty("delegations").EnumerateArray());
            Assert.Equal("finished", doneRow.GetProperty("status").GetString());
            Assert.Equal("done after restart", doneRow.GetProperty("summary").GetString());
            Assert.Contains("bash", doneRow.GetProperty("activity").GetString());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task EventStream_ChildActivity_RefreshesParentSession()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("delegation-ws");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "AgentWs", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;
            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var parentId = created.GetProperty("id").GetString()!;

            using var wsClient = new ClientWebSocket();
            var wsUri = new Uri($"ws://127.0.0.1:{host.BaseUri.Port}/api/events?replay=false");
            await wsClient.ConnectAsync(wsUri, CancellationToken.None);

            var child = host.Harness.Sessions.Create($"session-sub-ws-{Guid.NewGuid():N}",
                new SessionMeta(Cwd: wsDir, ParentSession: parentId, DelegationDepth: 1));
            child.Append(SessionEventTypes.TurnStart, new SessionPayloads.TurnStart(1));

            var frame = await ReceiveWsJsonAsync(wsClient);
            Assert.Equal("session/event", frame.GetProperty("type").GetString());
            Assert.Equal(parentId, frame.GetProperty("sessionId").GetString());
            var ev = frame.GetProperty("event");
            Assert.Equal("ui/subagent-activity", ev.GetProperty("Type").GetString());
            var data = ev.GetProperty("data");
            Assert.Equal(child.Id, data.GetProperty("childSessionId").GetString());
            Assert.Equal("turn/start", data.GetProperty("eventType").GetString());
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    private static async Task<JsonElement> ReceiveWsJsonAsync(ClientWebSocket ws)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(buffer, cts.Token);
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(ms.ToArray()));
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task SessionFile_ServesWorkspaceImages_ButNotOtherFilesOrEscapes()
    {
        await using var host = await StartHostAsync();
        var wsDir = CreateTempWorkspace("session-file");
        try
        {
            var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "Images", root = wsDir }));
            var wsId = ws.GetProperty("id").GetString()!;
            var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
            var sessionId = created.GetProperty("id").GetString()!;

            var imageDir = Path.Combine(wsDir, "docs", "phase-7-evidence");
            Directory.CreateDirectory(imageDir);
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03 };
            await File.WriteAllBytesAsync(Path.Combine(imageDir, "before-hq.png"), png);
            await File.WriteAllTextAsync(Path.Combine(wsDir, "notes.md"), "# not an image");
            var outsideDir = CreateTempWorkspace("session-file-outside");
            await File.WriteAllBytesAsync(Path.Combine(outsideDir, "escape.png"), png);
            var escapePath = Path.GetRelativePath(wsDir, Path.Combine(outsideDir, "escape.png")).Replace('\\', '/');

            // Relative markdown image targets in a final answer resolve to this route.
            var imageUrl = $"/api/session.file?sessionId={Uri.EscapeDataString(sessionId)}&path={Uri.EscapeDataString("docs/phase-7-evidence/before-hq.png")}";
            var imageRes = await host.Client.GetAsync(imageUrl);
            Assert.Equal(HttpStatusCode.OK, imageRes.StatusCode);
            Assert.Equal("image/png", imageRes.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", Assert.Single(imageRes.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(png, await imageRes.Content.ReadAsByteArrayAsync());

            var markdownRes = await host.Client.GetAsync(
                $"/api/session.file?sessionId={Uri.EscapeDataString(sessionId)}&path=notes.md");
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, markdownRes.StatusCode);

            var escapeRes = await host.Client.GetAsync(
                $"/api/session.file?sessionId={Uri.EscapeDataString(sessionId)}&path={Uri.EscapeDataString(escapePath)}");
            Assert.Equal(HttpStatusCode.BadRequest, escapeRes.StatusCode);
        }
        finally
        {
            CleanupTempDirs();
        }
    }

    [Fact]
    public async Task CommandsCatalog_ListsInstalledSkillsAsSlashCommands()
    {
        var skillDir = Path.Combine(Home, "skills", "crew-audit");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"),
            "---\nname: crew-audit\ndescription: audit the crew interface\n---\n\nbody");
        await using var host = await StartHostAsync();

        var commands = await ReadJsonAsync(await host.Client.GetAsync("/api/session.commands"));
        var command = Assert.Single(commands.GetProperty("commands").EnumerateArray(),
            c => c.GetProperty("name").GetString() == "/crew-audit");
        Assert.Equal("<request>", command.GetProperty("args").GetString());
        Assert.Equal("audit the crew interface", command.GetProperty("description").GetString());
    }

    [Fact]
    public async Task CommandsCatalog_WithSessionId_IncludesWorkspaceSkillsOnlyForThatSession()
    {
        var wsDir = CreateTempWorkspace("skills");
        var skillDir = Path.Combine(wsDir, ".blazorly", "skills", "ws-only-skill");
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"),
            "---\nname: ws-only-skill\ndescription: workspace-local skill\n---\n\nbody");
        await using var host = await StartHostAsync();

        var ws = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/workspace.add", new { name = "SkillWs", root = wsDir }));
        var wsId = ws.GetProperty("id").GetString()!;
        var created = await ReadJsonAsync(await host.Client.PostAsJsonAsync("/api/session.create", new { workspaceId = wsId }));
        var sessionId = created.GetProperty("id").GetString()!;

        var scoped = await ReadJsonAsync(await host.Client.GetAsync($"/api/session.commands?sessionId={sessionId}"));
        Assert.Contains(scoped.GetProperty("commands").EnumerateArray(), c => c.GetProperty("name").GetString() == "/ws-only-skill");

        var unscoped = await ReadJsonAsync(await host.Client.GetAsync("/api/session.commands"));
        Assert.DoesNotContain(unscoped.GetProperty("commands").EnumerateArray(), c => c.GetProperty("name").GetString() == "/ws-only-skill");
        CleanupTempDirs();
    }

    private void CleanupTempDirs()
    {
        foreach (var dir in _tempDirs)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _tempDirs.Clear();
    }
}
