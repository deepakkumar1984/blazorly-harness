using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Blazorly.Harness;
using Blazorly.Harness.Relay;
using Blazorly.Harness.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Blazorly.Harness.Tests;

[Collection("BlazorlyHome")]
public class RemoteConnectTests : BootstrapperTestBase
{
    [Fact]
    public void QrCodeGenerator_EncodesShortAndLongPayloads_ToValidMatrixSvgAndTerminal()
    {
        var shortUrl = "http://192.168.1.42:5080/?pair=842910";
        var m1 = QrCodeGenerator.Encode(shortUrl);
        Assert.Equal(m1.GetLength(0), m1.GetLength(1));
        Assert.True(m1[0, 0]); // top-left finder outer corner
        Assert.True(m1[3, 3]); // top-left finder center
        Assert.True(m1[m1.GetLength(0) - 8, 8]); // ISO 18004 always-dark module

        var svg = QrCodeGenerator.ToSvg(shortUrl);
        Assert.StartsWith("<svg ", svg);
        Assert.Contains("<path fill=\"#0a0a0a\"", svg);

        var term = QrCodeGenerator.ToTerminal(shortUrl);
        Assert.False(string.IsNullOrWhiteSpace(term));

        // Version >= 7 payload (exercises 18-bit BCH version info block)
        var longLink = "blazorly://pair?url=" + Uri.EscapeDataString("https://devbox-alpha-01.tailnet-example.ts.net:5080")
            + "&code=918273&name=" + Uri.EscapeDataString("Production Linux Build Host (ARM64)");
        var mLong = QrCodeGenerator.Encode(longLink);
        Assert.True(mLong.GetLength(0) >= 45); // v7 is 45x45
    }

    [Fact]
    public void RemoteAccessStore_PersistsTokens_PairsDevices_Approves6DigitCodes_AndRevokes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-remote-store-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            var store = new RemoteAccessStore(dir);
            var envId = store.EnvironmentId;
            var hostToken = store.HostToken;

            // Reload preserves identity & host token across restarts
            var reloaded = new RemoteAccessStore(dir);
            Assert.Equal(envId, reloaded.EnvironmentId);
            Assert.Equal(hostToken, reloaded.HostToken);

            // QR 6-digit pairing invite mints a dedicated revocable device token
            var invite = store.CreatePairingInvite("http://100.64.0.9:5080");
            Assert.Contains("?pair=", invite.WebPairUrl);
            // A desktop window and background daemon can be different server processes sharing
            // ~/.blazorly. The fresh invite must therefore survive the handoff between instances.
            var (ok, devToken, devRecord, _) = reloaded.RedeemPairingCode(invite.Code, "Test iPhone", "ios");
            Assert.True(ok);
            Assert.NotNull(devToken);
            Assert.StartsWith("blz_dev_", devToken);

            var gate = new UiAccessGate(null, store);
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("100.64.0.22");
            ctx.Request.Headers.Authorization = $"Bearer {devToken}";
            Assert.True(gate.IsAuthorized(ctx));

            // One-time code cannot be redeemed twice
            var replay = new RemoteAccessStore(dir).RedeemPairingCode(invite.Code, "Attacker", "web");
            Assert.False(replay.Ok);

            // Revoking the device immediately blocks its token while keeping HostToken valid
            Assert.True(store.RevokeDevice(devRecord!.Id));
            Assert.False(gate.IsAuthorized(ctx));

            ctx.Request.Headers.Authorization = $"Bearer {hostToken}";
            Assert.True(gate.IsAuthorized(ctx));

            // 6-digit device approval flow (`blazorly devices approve <code>`)
            var (approval, pollSecret) = store.StartDeviceApproval("MacBook Pro", "darwin");
            Assert.Equal("pending", store.PollDeviceApproval(approval.RequestId, pollSecret).Status);

            var approved = store.ApproveDevice(approval.UserCode);
            Assert.True(approved.Ok);

            var polled = store.PollDeviceApproval(approval.RequestId, pollSecret);
            Assert.Equal("approved", polled.Status);
            Assert.NotNull(polled.Token);
            Assert.True(store.ValidateToken(polled.Token));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RemoteAccessStore_HandedOffInvite_RedeemsExactlyOnceUnderConcurrency()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-remote-race-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            var creator = new RemoteAccessStore(dir);
            var invite = creator.CreatePairingInvite("http://192.168.1.42:5080");

            // A desktop window and its daemon (or two engines started at once) share one home.
            // They serialize through remote.json.lock, so only one may consume the invite.
            var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
                new RemoteAccessStore(dir).RedeemPairingCode(invite.Code, $"Phone {i}", "ios"))));

            Assert.Single(attempts, attempt => attempt.Ok);
            var devices = new RemoteAccessStore(dir).ListDevices();
            Assert.Single(devices);
            Assert.Equal("Phone " + Array.FindIndex(attempts, attempt => attempt.Ok), devices[0].Name);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void RemoteAccessStore_ExpiredHandedOffInvite_IsRejected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "blazorly-remote-expired-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        try
        {
            var invite = new RemoteAccessStore(dir).CreatePairingInvite("http://192.168.1.42:5080", TimeSpan.Zero);
            var (ok, _, _, error) = new RemoteAccessStore(dir).RedeemPairingCode(invite.Code, "Late Phone", "ios");
            Assert.False(ok);
            Assert.Contains("expired", error, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(new RemoteAccessStore(dir).ListDevices());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ServiceDaemonManager_BuildsValidSystemdAndLaunchdDefinitions()
    {
        var systemd = ServiceDaemonManager.BuildSystemdUnit(
            "/home/dev/.blazorly/app/current/blazorly",
            "/home/dev/.blazorly",
            5080,
            "0.0.0.0");
        Assert.Contains("BLAZORLY_MANAGED_SERVICE=1", systemd);
        Assert.Contains("Restart=always", systemd);
        Assert.Contains("serve --no-open --host 0.0.0.0 --port 5080", systemd);

        var plist = ServiceDaemonManager.BuildLaunchdPlist(
            "/Users/dev/.blazorly/app/current/blazorly",
            "/Users/dev/.blazorly",
            5080,
            "0.0.0.0");
        Assert.Contains("<string>com.blazorly.harness</string>", plist);
        Assert.Contains("<key>KeepAlive</key>", plist);
        Assert.Contains("<key>BLAZORLY_MANAGED_SERVICE</key>", plist);
    }

    [Fact]
    public async Task HostServicesManager_CrudStatusUpdateAndLogs_WorkEndToEnd()
    {
        if (OperatingSystem.IsWindows()) return;

        var dir = Path.Combine(Path.GetTempPath(), "blazorly-svc-mgr-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        var markerFile = Path.Combine(dir, "version.txt");
        await File.WriteAllTextAsync(markerFile, "v1");

        try
        {
            var mgr = new HostServicesManager(dir);
            var saved = mgr.SaveCustomService(new ManagedServiceConfig
            {
                Name = "Demo Worker",
                WorkingDirectory = dir,
                StatusCommand = $"test -f \"{markerFile}\"",
                UpdateCommand = $"printf 'v2-updated' > \"{markerFile}\" && echo 'updated worker to v2'",
                LogsCommand = $"cat \"{markerFile}\"",
            });

            var list = await mgr.ListServicesAsync([]);
            var item = Assert.Single(list, s => s.Id == $"custom:{saved.Id}");
            Assert.Equal("running", item.Status);
            Assert.True(item.CanUpdate);

            var (updOk, updOut) = await mgr.ExecuteServiceActionAsync(item.Id, "update", []);
            Assert.True(updOk);
            Assert.Contains("updated worker to v2", updOut);
            Assert.Equal("v2-updated", await File.ReadAllTextAsync(markerFile));

            var (logOk, logOut) = await mgr.ExecuteServiceActionAsync(item.Id, "logs", []);
            Assert.True(logOk);
            Assert.Equal("v2-updated", logOut.Trim());

            Assert.True(mgr.RemoveCustomService(item.Id));
            var afterRemove = await mgr.ListServicesAsync([]);
            Assert.DoesNotContain(afterRemove, s => s.Id == item.Id);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RelayServer_DeviceLogin_EnvironmentSync_HttpProxy_And_WebSocketStream_WorkEndToEnd()
    {
        var relayHome = Path.Combine(Path.GetTempPath(), "blazorly-relay-home-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(relayHome);

        WebApplication? relayApp = null;
        WebApplication? hostApp = null;
        try
        {
            // 1. Boot self-hosted Blazorly Connect Relay on ephemeral port
            relayApp = RelayHost.BuildApp([], port: 0, host: "127.0.0.1", homeDirectory: relayHome);
            await relayApp.StartAsync();
            var relayBaseUrl = relayApp.Urls.First().TrimEnd('/');

            // 2. Boot Blazorly Host on ephemeral port
            var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true);
            var remoteStore = new RemoteAccessStore(Home);
            var gate = new UiAccessGate(null, remoteStore);
            hostApp = await UiHost.BuildAppAsync([], uiArgs, gate, remoteStore, enableAutoUpdateCheck: false);
            await hostApp.StartAsync();
            var hostBaseUrl = hostApp.Urls.First().TrimEnd('/');

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            // 3. Register an account on Relay & execute CLI OAuth-style Device Login flow
            var regRes = await http.PostAsJsonAsync($"{relayBaseUrl}/relay/v1/auth/register", new
            {
                email = "dev@blazorly.test",
                password = "secret-password-123",
                displayName = "Dev User",
            });
            Assert.Equal(HttpStatusCode.OK, regRes.StatusCode);
            using var regDoc = JsonDocument.Parse(await regRes.Content.ReadAsStringAsync());
            var webAccountToken = regDoc.RootElement.GetProperty("token").GetString()!;

            var startFlowRes = await http.PostAsJsonAsync($"{relayBaseUrl}/relay/v1/auth/device/start", new
            {
                machineName = "remote-gpu-box",
                platform = "linux",
            });
            using var startFlowDoc = JsonDocument.Parse(await startFlowRes.Content.ReadAsStringAsync());
            var deviceCode = startFlowDoc.RootElement.GetProperty("deviceCode").GetString()!;
            var userCode = startFlowDoc.RootElement.GetProperty("userCode").GetString()!;

            using var approveReq = new HttpRequestMessage(HttpMethod.Post, $"{relayBaseUrl}/relay/v1/auth/device/approve")
            {
                Content = JsonContent.Create(new { userCode }),
            };
            approveReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", webAccountToken);
            var approveRes = await http.SendAsync(approveReq);
            Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);

            var pollRes = await http.PostAsJsonAsync($"{relayBaseUrl}/relay/v1/auth/device/poll", new { deviceCode });
            using var pollDoc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
            Assert.Equal("approved", pollDoc.RootElement.GetProperty("status").GetString());
            var cliHostToken = pollDoc.RootElement.GetProperty("token").GetString()!;

            // 4. Configure the running Host to connect outbound to Relay
            var cfgRes = await http.PostAsJsonAsync($"{hostBaseUrl}/api/remote.relay.configure", new
            {
                relayUrl = relayBaseUrl,
                accountToken = cliHostToken,
                accountLabel = "dev@blazorly.test",
                enabled = true,
            });
            Assert.Equal(HttpStatusCode.OK, cfgRes.StatusCode);

            // 5. Wait for Host tunnel to register as online in Relay environments list
            string? proxyBaseUrl = null;
            for (var i = 0; i < 40; i++)
            {
                using var envReq = new HttpRequestMessage(HttpMethod.Get, $"{relayBaseUrl}/relay/v1/environments");
                envReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", webAccountToken);
                using var envRes = await http.SendAsync(envReq);
                using var envDoc = JsonDocument.Parse(await envRes.Content.ReadAsStringAsync());
                var envs = envDoc.RootElement.GetProperty("environments").EnumerateArray().ToList();
                if (envs.Count == 1 && envs[0].GetProperty("online").GetBoolean())
                {
                    proxyBaseUrl = envs[0].GetProperty("proxyBaseUrl").GetString();
                    break;
                }
                await Task.Delay(100);
            }
            Assert.False(string.IsNullOrWhiteSpace(proxyBaseUrl), "Host did not come online on Relay within timeout.");

            // 6. Proxy REST call (system.info + workspace.add) from Mobile/Desktop client -> Relay -> Host
            using var sysReq = new HttpRequestMessage(HttpMethod.Get, $"{proxyBaseUrl}/api/system.info");
            sysReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", webAccountToken);
            using var sysRes = await http.SendAsync(sysReq);
            Assert.Equal(HttpStatusCode.OK, sysRes.StatusCode);
            using var sysDoc = JsonDocument.Parse(await sysRes.Content.ReadAsStringAsync());
            Assert.Equal(remoteStore.EnvironmentId, sysDoc.RootElement.GetProperty("environmentId").GetString());

            var wsDir = Path.Combine(relayHome, "sample-ws");
            Directory.CreateDirectory(wsDir);
            using var addWsReq = new HttpRequestMessage(HttpMethod.Post, $"{proxyBaseUrl}/api/workspace.add")
            {
                Content = JsonContent.Create(new { name = "RemoteRepo", root = wsDir }),
            };
            addWsReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", webAccountToken);
            using var addWsRes = await http.SendAsync(addWsReq);
            Assert.Equal(HttpStatusCode.OK, addWsRes.StatusCode);
            using var addWsDoc = JsonDocument.Parse(await addWsRes.Content.ReadAsStringAsync());
            var workspaceId = addWsDoc.RootElement.GetProperty("id").GetString()!;

            // 7. Proxy live WebSocket `/api/events` stream through Relay!
            var wsProxyUrl = "ws://" + proxyBaseUrl!["http://".Length..]
                + $"/api/events?replay=false&token={Uri.EscapeDataString(webAccountToken)}";
            using var clientWs = new ClientWebSocket();
            await clientWs.ConnectAsync(new Uri(wsProxyUrl), CancellationToken.None);
            Assert.Equal(WebSocketState.Open, clientWs.State);

            // Create a session & rename it via Relay HTTP proxy so an event fires on UiEventBroker
            using var newSessReq = new HttpRequestMessage(HttpMethod.Post, $"{proxyBaseUrl}/api/session.create")
            {
                Content = JsonContent.Create(new { workspaceId }),
            };
            newSessReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", webAccountToken);
            using var newSessRes = await http.SendAsync(newSessReq);
            using var newSessDoc = JsonDocument.Parse(await newSessRes.Content.ReadAsStringAsync());
            var sessionId = newSessDoc.RootElement.GetProperty("id").GetString()!;

            using var renameReq = new HttpRequestMessage(HttpMethod.Post, $"{proxyBaseUrl}/api/session.rename")
            {
                Content = JsonContent.Create(new { sessionId, content = "Streamed Over Relay" }),
            };
            renameReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", webAccountToken);
            _ = await http.SendAsync(renameReq);

            using var recvCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var buf = new byte[4096];
            var received = await clientWs.ReceiveAsync(buf, recvCts.Token);
            Assert.Equal(WebSocketMessageType.Text, received.MessageType);
            var frameJson = Encoding.UTF8.GetString(buf, 0, received.Count);
            Assert.Contains(sessionId, frameJson);
        }
        finally
        {
            if (hostApp is not null)
            {
                await hostApp.StopAsync();
                await hostApp.DisposeAsync();
            }
            if (relayApp is not null)
            {
                await relayApp.StopAsync();
                await relayApp.DisposeAsync();
            }
            try { Directory.Delete(relayHome, recursive: true); } catch { }
        }
    }

    [Fact]
    public void UiAccessGate_ReverseProxyAndCustomDomainLoopback_RequiresAuth()
    {
        var gate = new UiAccessGate("s3cret");

        // Direct localhost passes
        var direct = new DefaultHttpContext();
        direct.Connection.RemoteIpAddress = IPAddress.Loopback;
        direct.Request.Host = new HostString("localhost", 5080);
        Assert.True(gate.IsAuthorized(direct));

        // Loopback with X-Forwarded-For (Caddy / Nginx) MUST require token
        var proxied = new DefaultHttpContext();
        proxied.Connection.RemoteIpAddress = IPAddress.Loopback;
        proxied.Request.Host = new HostString("localhost", 5080);
        proxied.Request.Headers["X-Forwarded-For"] = "203.0.113.9";
        Assert.False(gate.IsAuthorized(proxied));
        proxied.Request.Headers.Authorization = "Bearer s3cret";
        Assert.True(gate.IsAuthorized(proxied));

        // Loopback with custom domain Host header (cloudflared tunnel) MUST require token
        var cfTunnel = new DefaultHttpContext();
        cfTunnel.Connection.RemoteIpAddress = IPAddress.Loopback;
        cfTunnel.Request.Host = new HostString("code.example.com");
        Assert.False(gate.IsAuthorized(cfTunnel));
        cfTunnel.Request.Headers.Cookie = $"{UiAccessGate.CookieName}=s3cret";
        Assert.True(gate.IsAuthorized(cfTunnel));
    }

    [Fact]
    public async Task DomainSetup_CustomAndCaddyDomain_PropagatesToQrPairingEndpoints()
    {
        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true);
        var remoteStore = new RemoteAccessStore(Home);
        var gate = new UiAccessGate(null, remoteStore);
        await using var app = await UiHost.BuildAppAsync([], uiArgs, gate, remoteStore, enableAutoUpdateCheck: false);
        await app.StartAsync();
        try
        {
            var baseUri = new Uri(app.Urls.First());
            using var client = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(15) };

            var saveRes = await client.PostAsJsonAsync("/api/domain.custom.save", new { publicUrl = "code.example.com" });
            Assert.Equal(HttpStatusCode.OK, saveRes.StatusCode);
            using var saveDoc = JsonDocument.Parse(await saveRes.Content.ReadAsStringAsync());
            var domainSnap = saveDoc.RootElement.GetProperty("domain");
            Assert.Equal("https://code.example.com", domainSnap.GetProperty("publicUrl").GetString());
            Assert.Contains("server_name code.example.com;", domainSnap.GetProperty("nginxConfigPreview").GetString());
            Assert.Contains("code.example.com {", domainSnap.GetProperty("caddyfilePreview").GetString());

            // Pairing QR invite now defaults to the configured custom HTTPS domain!
            var pairRes = await client.PostAsJsonAsync("/api/remote.pair.create", new { });
            Assert.Equal(HttpStatusCode.OK, pairRes.StatusCode);
            using var pairDoc = JsonDocument.Parse(await pairRes.Content.ReadAsStringAsync());
            var webPairUrl = pairDoc.RootElement.GetProperty("webPairUrl").GetString()!;
            Assert.StartsWith("https://code.example.com/?pair=", webPairUrl);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task LoopbackOnlyServer_RejectsLanPairingUrl_AndAcceptsLoopbackUrl()
    {
        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true);
        var remoteStore = new RemoteAccessStore(Home);
        var gate = new UiAccessGate(null, remoteStore);
        await using var app = await UiHost.BuildAppAsync([], uiArgs, gate, remoteStore, enableAutoUpdateCheck: false);
        await app.StartAsync();
        try
        {
            var baseUri = new Uri(app.Urls.First());
            using var client = new HttpClient { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(15) };

            // A loopback listener cannot be reached at the LAN address the QR would contain.
            var lan = await client.PostAsJsonAsync("/api/remote.pair.create", new { baseUrl = "http://192.168.1.42:5080" });
            Assert.Equal(HttpStatusCode.Conflict, lan.StatusCode);
            using (var lanDoc = JsonDocument.Parse(await lan.Content.ReadAsStringAsync()))
                Assert.Contains("only listening on this computer",
                    lanDoc.RootElement.GetProperty("error").GetString());

            // The same feature still works for an address that can reach a loopback listener.
            var local = await client.PostAsJsonAsync("/api/remote.pair.create", new { baseUrl = "http://localhost:5080" });
            Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task PairingInvite_IsRedeemableBySecondServerInstanceSharingHome()
    {
        var firstProcess = new RemoteAccessStore(Home);
        var invite = firstProcess.CreatePairingInvite("http://192.168.1.42:5080");

        // Stand up a fresh engine with its own store over the same home, as happens when the
        // desktop window hands over to a background daemon.
        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true);
        var secondProcess = new RemoteAccessStore(Home);
        var gate = new UiAccessGate(null, secondProcess);
        await using var app = await UiHost.BuildAppAsync([], uiArgs, gate, secondProcess, enableAutoUpdateCheck: false);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = TimeSpan.FromSeconds(15) };
            var res = await client.PostAsJsonAsync("/api/auth.unlock", new
            {
                pairingCode = invite.Code,
                deviceName = "Handoff Phone",
                platform = "ios",
            });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var token = doc.RootElement.GetProperty("token").GetString();
            Assert.StartsWith("blz_dev_", token);

            // The first process must also honor the token minted by the second one.
            var ctx = new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.99");
            ctx.Request.Headers.Authorization = $"Bearer {token}";
            Assert.True(new UiAccessGate(null, firstProcess).IsAuthorized(ctx));
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
