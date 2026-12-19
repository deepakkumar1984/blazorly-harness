using System.Net.Http.Json;
using System.Text.Json;
using Blazorly.Harness;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public sealed class WorkflowApiTests : BootstrapperTestBase
{
    [Fact]
    public async Task ReceiptCheckpointMissionPlaybookAndPortfolio_Endpoints_Smoke()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "blazorly-workflow-api-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workspace);
        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true, Token: "api-test");
        var gate = new UiAccessGate(uiArgs.Token);
        var app = await UiHost.BuildAppAsync([], uiArgs, gate, enableAutoUpdateCheck: false);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            var ws = await JsonAsync(await client.PostAsJsonAsync("/api/workspace.add", new { name = "Workflow", root = workspace }));
            var workspaceId = ws.GetProperty("id").GetString()!;
            var created = await JsonAsync(await client.PostAsJsonAsync("/api/session.create", new { workspaceId }));
            var sessionId = created.GetProperty("id").GetString()!;

            var snapshot = await JsonAsync(await client.GetAsync($"/api/session.snapshot?id={sessionId}"));
            Assert.False(snapshot.GetProperty("compacting").GetBoolean());

            var receipt = await JsonAsync(await client.GetAsync($"/api/receipt.get?sessionId={sessionId}"));
            Assert.Equal("unverified", receipt.GetProperty("status").GetString());
            Assert.True(receipt.GetProperty("criteria").GetArrayLength() >= 1);

            receipt = await JsonAsync(await client.PostAsJsonAsync("/api/receipt.contract", new
            {
                sessionId,
                criteria = new[] { "The endpoint returns 201", "Existing tests pass" },
                nonGoals = new[] { "Do not redesign auth" },
            }));
            Assert.Equal(2, receipt.GetProperty("criteria").GetArrayLength());
            Assert.Contains("201", receipt.GetProperty("criteria")[0].GetProperty("text").GetString());

            var clean = await JsonAsync(await client.PostAsJsonAsync("/api/receipt.verify", new { sessionId }));
            Assert.False(clean.GetProperty("result").GetProperty("passed").GetBoolean());
            Assert.Contains("No verification command", clean.GetProperty("result").GetProperty("error").GetString());

            var createdCheckpoint = await JsonAsync(await client.PostAsJsonAsync("/api/checkpoint.create", new { sessionId, label = "api smoke" }));
            var checkpointId = createdCheckpoint.GetProperty("checkpoint").GetProperty("id").GetString()!;
            var checkpoints = await JsonAsync(await client.GetAsync($"/api/checkpoint.list?sessionId={sessionId}"));
            Assert.Contains(checkpoints.GetProperty("checkpoints").EnumerateArray(),
                c => c.GetProperty("id").GetString() == checkpointId);
            var preview = await JsonAsync(await client.GetAsync($"/api/checkpoint.preview?sessionId={sessionId}&id={checkpointId}"));
            Assert.True(preview.TryGetProperty("added", out _));

            var mission = await JsonAsync(await client.PostAsJsonAsync("/api/mission.set", new
            {
                sessionId, title = "API mission", objective = "Ship a verified change", maxTokens = 50000, maxMinutes = 30,
            }));
            Assert.Equal("Ship a verified change", mission.GetProperty("mission").GetProperty("objective").GetString());
            Assert.False(mission.GetProperty("mission").GetProperty("paused").GetBoolean());
            var missionGet = await JsonAsync(await client.GetAsync($"/api/mission.get?sessionId={sessionId}"));
            Assert.Equal("API mission", missionGet.GetProperty("mission").GetProperty("title").GetString());

            var playbooks = await JsonAsync(await client.GetAsync($"/api/playbooks.list?sessionId={sessionId}"));
            Assert.True(playbooks.TryGetProperty("playbooks", out _));
            var inbox = await JsonAsync(await client.GetAsync("/api/inbox.list"));
            Assert.True(inbox.TryGetProperty("items", out _));

            var portfolio = await JsonAsync(await client.GetAsync("/api/portfolio.get"));
            Assert.True(portfolio.TryGetProperty("roleDefinitions", out var roles));
            Assert.Contains(roles.EnumerateArray(), r => r.GetProperty("id").GetString() == "compactor");
            var saved = await JsonAsync(await client.PutAsJsonAsync("/api/portfolio.set", new
            {
                enabled = true,
                roles = new Dictionary<string, object> { ["explorer"] = new { provider = "cheap", model = "fast" } },
                pricing = new[] { new { provider = "priced", model = "m1", inputUsdPerMillion = 1.0, outputUsdPerMillion = 2.0 } },
            }));
            Assert.True(saved.GetProperty("enabled").GetBoolean());
            Assert.Equal("fast", saved.GetProperty("roles").GetProperty("explorer").GetProperty("model").GetString());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(workspace, recursive: true); } catch { /* best effort */ }
        }
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}
