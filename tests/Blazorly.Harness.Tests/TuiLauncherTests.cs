using System.Net.Http.Json;
using System.Text.Json;
using Blazorly.Harness.Cli.Tui;
using Xunit;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public class TuiEmbeddedHostTests : BootstrapperTestBase
{
    [Fact]
    public async Task EmbeddedHost_UsesAnEphemeralLoopbackPort_AndTheSharedSessionApi()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "blazorly-tui-host-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workspace);
        try
        {
            await using var host = await EmbeddedUiHost.StartAsync();
            Assert.StartsWith("http://127.0.0.1:", host.BaseUrl);
            Assert.DoesNotContain(":0", host.BaseUrl);
            using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl + "/") };

            var add = await http.PostAsJsonAsync("/api/workspace.add", new { name = "tui-test", root = workspace });
            add.EnsureSuccessStatusCode();
            var workspaceId = (await add.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            var create = await http.PostAsJsonAsync("/api/session.create", new { workspaceId });
            create.EnsureSuccessStatusCode();
            var sessionId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

            var snapshot = await http.GetFromJsonAsync<JsonElement>(
                $"/api/session.snapshot?id={Uri.EscapeDataString(sessionId)}&take=100");
            Assert.Equal(sessionId, snapshot.GetProperty("id").GetString());
            Assert.Equal(workspaceId, snapshot.GetProperty("workspaceId").GetString());
            Assert.False(string.IsNullOrWhiteSpace(snapshot.GetProperty("effectiveSandboxMode").GetString()));

            var commands = await http.GetFromJsonAsync<JsonElement>("/api/session.commands");
            Assert.True(commands.GetProperty("commands").GetArrayLength() > 0);
        }
        finally
        {
            try { Directory.Delete(workspace, true); } catch { }
        }
    }

    [Fact]
    public async Task EmbeddedHost_ListsPersistedSessionsAfterAColdStart()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "blazorly-tui-cold-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(workspace);
        try
        {
            string workspaceId;
            string sessionId;
            await using (var host = await EmbeddedUiHost.StartAsync())
            {
                using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl + "/") };
                var add = await http.PostAsJsonAsync("/api/workspace.add", new { name = "tui-cold", root = workspace });
                add.EnsureSuccessStatusCode();
                workspaceId = (await add.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
                var create = await http.PostAsJsonAsync("/api/session.create", new { workspaceId });
                create.EnsureSuccessStatusCode();
                sessionId = (await create.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
                var rename = await http.PostAsJsonAsync("/api/session.rename", new { sessionId, content = "Cold summary" });
                rename.EnsureSuccessStatusCode();
                await Task.Delay(150);
            }

            // The second host does not preload event logs; the picker still needs this row.
            await using (var host = await EmbeddedUiHost.StartAsync())
            {
                using var http = new HttpClient { BaseAddress = new Uri(host.BaseUrl + "/") };
                var list = await http.GetFromJsonAsync<JsonElement>($"/api/session.summaries?workspaceId={workspaceId}");
                var row = list.GetProperty("sessions").EnumerateArray()
                    .Single(session => session.GetProperty("id").GetString() == sessionId);
                Assert.Equal("Cold summary", row.GetProperty("title").GetString());
                Assert.True(row.GetProperty("eventCount").GetInt32() > 0);
                Assert.False(row.GetProperty("running").GetBoolean());

                var snapshot = await http.GetFromJsonAsync<JsonElement>(
                    $"/api/session.snapshot?id={Uri.EscapeDataString(sessionId)}&take=10");
                Assert.Equal(sessionId, snapshot.GetProperty("id").GetString());
            }
        }
        finally
        {
            try { Directory.Delete(workspace, true); } catch { }
        }
    }
}

public class TuiSidecarLocatorTests
{
    [Fact]
    public void Checkout_Root_IsDiscoverableFromTestBinaries()
    {
        var root = TuiSidecarLocator.FindRepositoryRoot();
        Assert.NotNull(root);
        Assert.True(File.Exists(Path.Combine(root!, "Blazorly.Harness.slnx")));
        Assert.True(File.Exists(Path.Combine(root!, "src", "Blazorly.Harness.App", "tui", "index.tsx")));
    }
}
