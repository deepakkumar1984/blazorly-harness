using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Relay;

public sealed class RelayAccountRecord
{
    public string Id { get; set; } = "";
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordSaltHex { get; set; } = "";
    public string PasswordHashHex { get; set; } = "";
    public List<string> SessionTokenHashes { get; set; } = [];
    public long CreatedAtMs { get; set; }
}

public sealed class RelayEnvironmentRecord
{
    public string Id { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Platform { get; set; } = "linux";
    public string Version { get; set; } = "";
    public string LanUrl { get; set; } = "";
    public long LastSeenAtMs { get; set; }
}

public sealed class RelayPersistedData
{
    public List<RelayAccountRecord> Accounts { get; set; } = [];
    public List<RelayEnvironmentRecord> Environments { get; set; } = [];
}

public sealed record RelayDeviceLoginFlow(
    string DeviceCode,
    string UserCode,
    string NormalizedUserCode,
    string MachineName,
    string Platform,
    long ExpiresAtMs,
    string Status,
    string? IssuedToken = null,
    string? AccountId = null,
    string? Email = null,
    string? DisplayName = null);

internal sealed class ConnectedHostTunnel(
    string envId,
    string accountId,
    WebSocket socket) : IDisposable
{
    public string EnvironmentId { get; } = envId;
    public string AccountId { get; } = accountId;
    public WebSocket Socket { get; } = socket;
    public SemaphoreSlim WriteLock { get; } = new(1, 1);
    public ConcurrentDictionary<string, TaskCompletionSource<RelayEnvelope>> PendingHttp { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, Channel<string>> ActiveWebSockets { get; } = new(StringComparer.Ordinal);

    public void Dispose()
    {
        foreach (var pending in PendingHttp.Values)
            pending.TrySetCanceled();
        PendingHttp.Clear();
        foreach (var ch in ActiveWebSockets.Values)
            ch.Writer.TryComplete();
        ActiveWebSockets.Clear();
        WriteLock.Dispose();
    }
}

/// <summary>
/// Self-hostable "Blazorly Connect" control-plane &amp; multiplexed WebSocket relay
/// (<c>blazorly relay --port 5090 --host 0.0.0.0</c>). Lets CLI hosts sign in once
/// (<c>blazorly login</c> / <c>blazorly up --connect</c>) and syncs all online/offline
/// machines automatically to Desktop, Web, and Mobile without port-forwarding.
/// </summary>
public static class RelayHost
{
    public const int DefaultPort = 5090;

    public static async Task<int> RunAsync(string[] args)
    {
        var port = DefaultPort;
        var host = "0.0.0.0";
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" or "-p" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and < 65536:
                    port = p;
                    i++;
                    break;
                case var p when p.StartsWith("--port=", StringComparison.Ordinal) && int.TryParse(p["--port=".Length..], out var eq) && eq is > 0 and < 65536:
                    port = eq;
                    break;
                case "--host" or "-h" when i + 1 < args.Length && !args[i + 1].StartsWith('-'):
                    host = args[++i].Trim();
                    break;
                case var h when h.StartsWith("--host=", StringComparison.Ordinal):
                    host = h["--host=".Length..].Trim();
                    break;
            }
        }

        var app = BuildApp(args, port, host);
        var bracketed = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        Console.WriteLine($"blazorly relay {UiVersion.Text} — listening on http://{bracketed}:{port} (Ctrl+C to stop)");
        Console.WriteLine($"  Link hosts with: blazorly login --relay http://<your-relay-host>:{port}");
        await app.RunAsync();
        return 0;
    }

    public static WebApplication BuildApp(string[] args, int port = DefaultPort, string host = "0.0.0.0", string? homeDirectory = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        var bracketed = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        builder.WebHost.UseUrls($"http://{bracketed}:{port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));

        var store = new RelayStateStore(homeDirectory);
        builder.Services.AddSingleton(store);

        var app = builder.Build();
        var tunnels = new ConcurrentDictionary<string, ConnectedHostTunnel>(StringComparer.OrdinalIgnoreCase);

        app.Lifetime.ApplicationStopping.Register(() =>
        {
            foreach (var t in tunnels.Values)
            {
                try { t.Socket.Abort(); t.Dispose(); } catch { }
            }
            tunnels.Clear();
        });

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        // Universal CORS for Desktop, Web SPA, and Mobile clients.
        app.Use(async (ctx, next) =>
        {
            var origin = ctx.Request.Headers.Origin.ToString();
            ctx.Response.Headers["Access-Control-Allow-Origin"] = string.IsNullOrEmpty(origin) ? "*" : origin;
            ctx.Response.Headers["Vary"] = "Origin";
            ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE, OPTIONS";
            ctx.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type, Accept, X-Requested-With";
            if (HttpMethods.IsOptions(ctx.Request.Method))
            {
                ctx.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            await next();
        });

        app.MapGet("/", () => Results.Redirect("/activate"));

        app.MapGet("/relay/v1/health", () => Results.Json(new
        {
            ok = true,
            service = "blazorly-relay",
            version = UiVersion.Text,
        }));

        app.MapPost("/relay/v1/auth/register", async (HttpContext http) =>
        {
            var body = await ReadBodyAsync<AuthRegisterRequest>(http);
            if (body is null || string.IsNullOrWhiteSpace(body.Email) || string.IsNullOrWhiteSpace(body.Password))
                return Results.BadRequest(new { error = "Email and password are required." });
            if (body.Password.Length < 6)
                return Results.BadRequest(new { error = "Password must be at least 6 characters." });

            var (ok, token, account, err) = store.Register(body.Email, body.Password, body.DisplayName);
            if (!ok || account is null)
                return Results.Conflict(new { error = err ?? "Account already exists." });

            return Results.Json(new
            {
                token,
                account = new { account.Id, account.Email, account.DisplayName },
            });
        });

        app.MapPost("/relay/v1/auth/login", async (HttpContext http) =>
        {
            var body = await ReadBodyAsync<AuthLoginRequest>(http);
            if (body is null || string.IsNullOrWhiteSpace(body.Email) || string.IsNullOrWhiteSpace(body.Password))
                return Results.BadRequest(new { error = "Email and password are required." });

            var (ok, token, account) = store.Login(body.Email, body.Password);
            if (!ok || account is null)
                return Results.Json(new { error = "Invalid email or password." }, statusCode: StatusCodes.Status401Unauthorized);

            return Results.Json(new
            {
                token,
                account = new { account.Id, account.Email, account.DisplayName },
            });
        });

        app.MapGet("/relay/v1/auth/me", (HttpContext http) =>
        {
            var account = Authenticate(http, store);
            if (account is null)
                return Results.Json(new { error = "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);
            return Results.Json(new { account = new { account.Id, account.Email, account.DisplayName } });
        });

        app.MapPost("/relay/v1/auth/device/start", async (HttpContext http) =>
        {
            var body = await ReadBodyAsync<DeviceStartRequest>(http);
            var flow = store.StartDeviceFlow(body?.MachineName, body?.Platform);
            var origin = $"{http.Request.Scheme}://{http.Request.Host}";
            return Results.Json(new
            {
                deviceCode = flow.DeviceCode,
                userCode = flow.UserCode,
                verificationUrl = $"{origin}/activate?code={Uri.EscapeDataString(flow.UserCode)}",
                expiresInSeconds = 600,
            });
        });

        app.MapPost("/relay/v1/auth/device/approve", async (HttpContext http) =>
        {
            var account = Authenticate(http, store);
            if (account is null)
                return Results.Json(new { error = "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

            var body = await ReadBodyAsync<DeviceApproveRequest>(http);
            if (body is null || string.IsNullOrWhiteSpace(body.UserCode))
                return Results.BadRequest(new { error = "userCode is required." });

            var (ok, err) = store.ApproveDeviceFlow(body.UserCode, account);
            return ok ? Results.Json(new { ok = true }) : Results.BadRequest(new { ok = false, error = err });
        });

        app.MapPost("/relay/v1/auth/device/poll", async (HttpContext http) =>
        {
            var body = await ReadBodyAsync<DevicePollRequest>(http);
            if (body is null || string.IsNullOrWhiteSpace(body.DeviceCode))
                return Results.BadRequest(new { error = "deviceCode is required." });

            var res = store.PollDeviceFlow(body.DeviceCode);
            return Results.Json(res);
        });

        app.MapGet("/activate", (HttpContext http) =>
        {
            var code = http.Request.Query["code"].ToString();
            http.Response.ContentType = "text/html; charset=utf-8";
            return http.Response.WriteAsync(BuildActivatePageHtml(code));
        });

        app.MapGet("/relay/v1/environments", (HttpContext http) =>
        {
            var account = Authenticate(http, store);
            if (account is null)
                return Results.Json(new { error = "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

            var origin = $"{http.Request.Scheme}://{http.Request.Host}";
            var envs = store.ListEnvironments(account.Id).Select(e => new
            {
                id = e.Id,
                name = e.Name,
                platform = e.Platform,
                version = e.Version,
                lanUrl = e.LanUrl,
                online = tunnels.TryGetValue(e.Id, out var t) && t.Socket.State == WebSocketState.Open,
                lastSeenAtMs = e.LastSeenAtMs,
                proxyBaseUrl = $"{origin}/relay/v1/env/{Uri.EscapeDataString(e.Id)}",
            });
            return Results.Json(new { environments = envs });
        });

        app.MapDelete("/relay/v1/environments/{envId}", (string envId, HttpContext http) =>
        {
            var account = Authenticate(http, store);
            if (account is null)
                return Results.Json(new { error = "Unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

            var removed = store.RemoveEnvironment(account.Id, envId);
            if (removed && tunnels.TryRemove(envId, out var old))
            {
                try { old.Socket.Abort(); old.Dispose(); } catch { }
            }
            return Results.Json(new { ok = removed });
        });

        // Host outbound WebSocket registration & multiplex loop
        app.MapGet("/relay/v1/host/connect", async (HttpContext http, IHostApplicationLifetime lifetime) =>
        {
            if (!http.WebSockets.IsWebSocketRequest)
                return Results.BadRequest(new { error = "WebSocket required." });

            var account = Authenticate(http, store);
            if (account is null)
                return Results.StatusCode(StatusCodes.Status401Unauthorized);

            var envId = http.Request.Query["envId"].ToString().Trim();
            if (string.IsNullOrWhiteSpace(envId))
                return Results.BadRequest(new { error = "envId is required." });

            var name = http.Request.Query["name"].ToString().Trim();
            var platform = http.Request.Query["platform"].ToString().Trim();
            var version = http.Request.Query["version"].ToString().Trim();
            var lanUrl = http.Request.Query["lanUrl"].ToString().Trim();

            var upsertOk = store.UpsertEnvironment(account.Id, envId,
                string.IsNullOrEmpty(name) ? envId : name,
                string.IsNullOrEmpty(platform) ? "linux" : platform,
                version,
                lanUrl);
            if (!upsertOk)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            using var ws = await http.WebSockets.AcceptWebSocketAsync();
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
            var ct = linkedCts.Token;

            var tunnel = new ConnectedHostTunnel(envId, account.Id, ws);
            if (tunnels.TryRemove(envId, out var previous))
            {
                try { previous.Socket.Abort(); previous.Dispose(); } catch { }
            }
            tunnels[envId] = tunnel;

            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var env = await RelayWire.ReceiveEnvelopeAsync(ws, ct);
                    if (env is null) break;
                    store.TouchEnvironment(account.Id, envId);

                    switch (env.Type)
                    {
                        case "http.res":
                            if (!string.IsNullOrEmpty(env.Id) && tunnel.PendingHttp.TryRemove(env.Id, out var tcs))
                                tcs.TrySetResult(env);
                            break;

                        case "ws.msg":
                            if (!string.IsNullOrEmpty(env.Id) && env.Text is not null && tunnel.ActiveWebSockets.TryGetValue(env.Id, out var ch))
                                ch.Writer.TryWrite(env.Text);
                            break;

                        case "ws.close":
                            if (!string.IsNullOrEmpty(env.Id) && tunnel.ActiveWebSockets.TryRemove(env.Id, out var closedCh))
                                closedCh.Writer.TryComplete();
                            break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
            finally
            {
                if (tunnels.TryGetValue(envId, out var current) && ReferenceEquals(current, tunnel))
                    tunnels.TryRemove(envId, out _);
                store.TouchEnvironment(account.Id, envId);
                tunnel.Dispose();
            }

            return Results.Empty;
        });

        // Transparent Client -> Relay -> Host HTTP & WebSocket Proxy
        app.Map("/relay/v1/env/{envId}/{**rest}", async (string envId, string? rest, HttpContext http, IHostApplicationLifetime lifetime) =>
        {
            var account = Authenticate(http, store);
            if (account is null)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await http.Response.WriteAsJsonAsync(new { error = "Unauthorized", code = "AUTH_REQUIRED" });
                return;
            }

            var envRecord = store.GetEnvironment(account.Id, envId);
            if (envRecord is null)
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                await http.Response.WriteAsJsonAsync(new { error = $"Environment '{envId}' was not found on your account." });
                return;
            }

            if (!tunnels.TryGetValue(envId, out var tunnel) || tunnel.Socket.State != WebSocketState.Open)
            {
                http.Response.StatusCode = StatusCodes.Status502BadGateway;
                await http.Response.WriteAsJsonAsync(new { error = $"Remote machine '{envRecord.Name}' is currently offline." });
                return;
            }

            // Strip `?token=` when forwarding query string to loopback so internal handlers stay clean.
            var forwardedQuery = StripAuthQuery(http.Request.Query);
            var targetPath = "/" + (rest ?? "").TrimStart('/') + forwardedQuery;

            if (http.WebSockets.IsWebSocketRequest)
            {
                using var clientWs = await http.WebSockets.AcceptWebSocketAsync();
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
                var ct = linkedCts.Token;

                var streamId = "ws_" + Guid.NewGuid().ToString("N")[..12];
                var channel = Channel.CreateUnbounded<string>();
                tunnel.ActiveWebSockets[streamId] = channel;

                await RelayWire.SendEnvelopeAsync(tunnel.Socket, tunnel.WriteLock, new RelayEnvelope
                {
                    Type = "ws.open",
                    Id = streamId,
                    PathAndQuery = targetPath,
                }, ct);

                var pumpInbound = Task.Run(async () =>
                {
                    var buf = new byte[8 * 1024];
                    using var ms = new MemoryStream();
                    try
                    {
                        while (clientWs.State == WebSocketState.Open && !ct.IsCancellationRequested)
                        {
                            var r = await clientWs.ReceiveAsync(buf, ct);
                            if (r.MessageType == WebSocketMessageType.Close)
                            {
                                linkedCts.Cancel();
                                break;
                            }
                            ms.Write(buf, 0, r.Count);
                            if (r.EndOfMessage)
                            {
                                var text = RelayWire.EncodeTextFrame(ms.GetBuffer(), (int)ms.Length);
                                ms.SetLength(0);
                                await RelayWire.SendEnvelopeAsync(tunnel.Socket, tunnel.WriteLock, new RelayEnvelope
                                {
                                    Type = "ws.msg",
                                    Id = streamId,
                                    Text = text,
                                }, ct);
                            }
                        }
                    }
                    catch { linkedCts.Cancel(); }
                }, CancellationToken.None);

                try
                {
                    await foreach (var frameText in channel.Reader.ReadAllAsync(ct))
                    {
                        if (clientWs.State != WebSocketState.Open) break;
                        var bytes = Encoding.UTF8.GetBytes(frameText);
                        await clientWs.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
                    }
                }
                catch (OperationCanceledException) { }
                catch (WebSocketException) { }
                finally
                {
                    tunnel.ActiveWebSockets.TryRemove(streamId, out _);
                    try
                    {
                        await RelayWire.SendEnvelopeAsync(tunnel.Socket, tunnel.WriteLock, new RelayEnvelope
                        {
                            Type = "ws.close",
                            Id = streamId,
                        }, CancellationToken.None);
                    }
                    catch { }
                    if (clientWs.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                        try { await clientWs.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closed", closeCts.Token); } catch { }
                    }
                    try { await pumpInbound; } catch { }
                }
                return;
            }

            // Standard HTTP Request Proxying
            var reqId = "req_" + Guid.NewGuid().ToString("N")[..12];
            var tcs = new TaskCompletionSource<RelayEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            tunnel.PendingHttp[reqId] = tcs;

            try
            {
                using var bodyMs = new MemoryStream();
                await http.Request.Body.CopyToAsync(bodyMs, http.RequestAborted);
                var bodyBytes = bodyMs.ToArray();

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(http.Request.ContentType))
                    headers["Content-Type"] = http.Request.ContentType;

                await RelayWire.SendEnvelopeAsync(tunnel.Socket, tunnel.WriteLock, new RelayEnvelope
                {
                    Type = "http.req",
                    Id = reqId,
                    Method = http.Request.Method,
                    PathAndQuery = targetPath,
                    Headers = headers,
                    BodyBase64 = bodyBytes.Length > 0 ? Convert.ToBase64String(bodyBytes) : null,
                }, http.RequestAborted);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
                timeoutCts.CancelAfter(TimeSpan.FromMinutes(2));

                var res = await tcs.Task.WaitAsync(timeoutCts.Token);
                http.Response.StatusCode = res.Status > 0 ? res.Status : 200;
                if (res.Headers is not null && res.Headers.TryGetValue("Content-Type", out var ctHeader))
                    http.Response.ContentType = ctHeader;

                if (!string.IsNullOrEmpty(res.BodyBase64))
                {
                    var outBytes = Convert.FromBase64String(res.BodyBase64);
                    await http.Response.Body.WriteAsync(outBytes, http.RequestAborted);
                }
            }
            catch (OperationCanceledException)
            {
                if (!http.Response.HasStarted)
                    http.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
            }
            finally
            {
                tunnel.PendingHttp.TryRemove(reqId, out _);
            }
        });

        return app;
    }

    private static RelayAccountRecord? Authenticate(HttpContext http, RelayStateStore store)
    {
        var auth = http.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var bearer = auth["Bearer ".Length..].Trim();
            if (store.FindByToken(bearer) is { } acc) return acc;
        }
        if (http.Request.Query.TryGetValue("token", out var qToken))
        {
            if (store.FindByToken(qToken.ToString().Trim()) is { } acc) return acc;
        }
        return null;
    }

    private static string StripAuthQuery(IQueryCollection query)
    {
        var pairs = new List<string>();
        foreach (var kv in query)
        {
            if (string.Equals(kv.Key, "token", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var v in kv.Value)
                pairs.Add($"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(v ?? "")}");
        }
        return pairs.Count == 0 ? "" : "?" + string.Join("&", pairs);
    }

    private static async Task<T?> ReadBodyAsync<T>(HttpContext http)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, RelayWire.JsonOptions, http.RequestAborted);
        }
        catch
        {
            return default;
        }
    }

    private static string BuildActivatePageHtml(string prefilledCode)
    {
        var safeCode = System.Net.WebUtility.HtmlEncode(prefilledCode ?? "");
        return $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1" />
          <title>Blazorly Connect — Device Sign-In</title>
          <style>
            :root { color-scheme: dark; }
            * { box-sizing: border-box; }
            body { margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 20px; background: #0a0a0c; color: #f4f4f6; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; }
            .card { width: 100%; max-width: 400px; background: #141418; border: 1px solid #26262e; border-radius: 18px; padding: 28px; box-shadow: 0 20px 50px rgba(0,0,0,0.45); }
            h1 { margin: 0 0 6px; font-size: 20px; font-weight: 600; letter-spacing: -0.02em; }
            p { margin: 0 0 20px; font-size: 13px; color: #9a9aa6; line-height: 1.5; }
            label { display: block; font-size: 12px; color: #b8b8c4; margin-bottom: 6px; font-weight: 500; }
            input { width: 100%; padding: 10px 12px; border-radius: 10px; border: 1px solid #2c2c36; background: #0d0d10; color: #fff; font-size: 14px; margin-bottom: 14px; outline: none; }
            input:focus { border-color: #6e8efb; }
            .code-input { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-size: 18px; text-align: center; letter-spacing: 0.14em; text-transform: uppercase; }
            .tabs { display: grid; grid-template-columns: 1fr 1fr; gap: 6px; background: #0d0d10; padding: 4px; border-radius: 10px; margin-bottom: 18px; }
            .tab { border: 0; padding: 8px; border-radius: 7px; background: transparent; color: #9a9aa6; font-size: 12px; font-weight: 600; cursor: pointer; }
            .tab.active { background: #22222a; color: #fff; }
            button.primary { width: 100%; padding: 11px; border: 0; border-radius: 10px; background: #f4f4f6; color: #0a0a0c; font-weight: 600; font-size: 14px; cursor: pointer; margin-top: 4px; }
            button.primary:disabled { opacity: 0.5; cursor: default; }
            .msg { margin-top: 14px; padding: 10px 12px; border-radius: 10px; font-size: 13px; display: none; }
            .msg.ok { display: block; background: rgba(16,185,129,0.14); border: 1px solid rgba(16,185,129,0.35); color: #6ee7b7; }
            .msg.err { display: block; background: rgba(239,68,68,0.14); border: 1px solid rgba(239,68,68,0.35); color: #fca5a5; }
          </style>
        </head>
        <body>
          <div class="card">
            <h1>Blazorly Connect</h1>
            <p>Sign in or create an account to link your CLI host and sync environments across Desktop &amp; Mobile.</p>
            <div class="tabs">
              <button type="button" class="tab active" id="tab-login" onclick="setMode('login')">Sign in</button>
              <button type="button" class="tab" id="tab-register" onclick="setMode('register')">Create account</button>
            </div>
            <form onsubmit="submitForm(event)">
              <div id="name-wrap" style="display:none">
                <label>Display name</label>
                <input id="displayName" placeholder="Your name" />
              </div>
              <label>Email</label>
              <input id="email" type="email" required placeholder="you@example.com" />
              <label>Password</label>
              <input id="password" type="password" required minlength="6" placeholder="••••••••" />
              <label>CLI Device Code (optional if only creating account)</label>
              <input id="userCode" class="code-input" value="{{safeCode}}" placeholder="ABCD-1234" />
              <button type="submit" class="primary" id="submit-btn">Continue &amp; Authorize</button>
            </form>
            <div id="status" class="msg"></div>
          </div>
          <script>
            let mode = 'login';
            function setMode(m) {
              mode = m;
              document.getElementById('tab-login').classList.toggle('active', m === 'login');
              document.getElementById('tab-register').classList.toggle('active', m === 'register');
              document.getElementById('name-wrap').style.display = m === 'register' ? 'block' : 'none';
            }
            async function submitForm(e) {
              e.preventDefault();
              const btn = document.getElementById('submit-btn');
              const box = document.getElementById('status');
              box.className = 'msg';
              btn.disabled = true;
              try {
                const email = document.getElementById('email').value.trim();
                const password = document.getElementById('password').value;
                const displayName = document.getElementById('displayName').value.trim();
                const userCode = document.getElementById('userCode').value.trim();

                const authUrl = mode === 'register' ? '/relay/v1/auth/register' : '/relay/v1/auth/login';
                const authRes = await fetch(authUrl, {
                  method: 'POST',
                  headers: { 'Content-Type': 'application/json' },
                  body: JSON.stringify({ email, password, displayName })
                });
                const authData = await authRes.json();
                if (!authRes.ok) throw new Error(authData.error || 'Authentication failed.');

                if (userCode) {
                  const appRes = await fetch('/relay/v1/auth/device/approve', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json', 'Authorization': 'Bearer ' + authData.token },
                    body: JSON.stringify({ userCode })
                  });
                  const appData = await appRes.json();
                  if (!appRes.ok) throw new Error(appData.error || 'Could not approve device code.');
                  box.className = 'msg ok';
                  box.textContent = 'Device authorized! You can return to your terminal now.';
                } else {
                  box.className = 'msg ok';
                  box.textContent = 'Signed in as ' + authData.account.email + '. Use these credentials in Desktop & Mobile.';
                }
              } catch (err) {
                box.className = 'msg err';
                box.textContent = err.message || String(err);
              } finally {
                btn.disabled = false;
              }
            }
          </script>
        </body>
        </html>
        """;
    }

    private sealed record AuthRegisterRequest(string? Email, string? Password, string? DisplayName);
    private sealed record AuthLoginRequest(string? Email, string? Password);
    private sealed record DeviceStartRequest(string? MachineName, string? Platform);
    private sealed record DeviceApproveRequest(string? UserCode);
    private sealed record DevicePollRequest(string? DeviceCode);
}

public sealed class RelayStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private RelayPersistedData _data;
    private readonly Dictionary<string, RelayDeviceLoginFlow> _deviceFlows = new(StringComparer.Ordinal);

    public RelayStateStore(string? homeDirectory = null)
    {
        var root = Path.Combine(RemoteAccessStore.ResolveHomeDirectory(homeDirectory), "relay");
        Directory.CreateDirectory(root);
        _filePath = Path.Combine(root, "relay-store.json");
        _data = Load(_filePath);
    }

    public (bool Ok, string? Token, RelayAccountRecord? Account, string? Error) Register(string email, string password, string? displayName)
    {
        var cleanEmail = email.Trim().ToLowerInvariant();
        lock (_gate)
        {
            if (_data.Accounts.Any(a => string.Equals(a.Email, cleanEmail, StringComparison.OrdinalIgnoreCase)))
                return (false, null, null, "An account with that email already exists.");

            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
            var token = "blz_acc_" + RemoteAccessStore.GenerateRandomToken();
            var account = new RelayAccountRecord
            {
                Id = "acc_" + Guid.NewGuid().ToString("N")[..12],
                Email = cleanEmail,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? cleanEmail.Split('@')[0] : displayName.Trim(),
                PasswordSaltHex = Convert.ToHexString(salt).ToLowerInvariant(),
                PasswordHashHex = Convert.ToHexString(hash).ToLowerInvariant(),
                SessionTokenHashes = [RemoteAccessStore.HashSecret(token)],
                CreatedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            _data.Accounts.Add(account);
            SaveLocked();
            return (true, token, account, null);
        }
    }

    public (bool Ok, string? Token, RelayAccountRecord? Account) Login(string email, string password)
    {
        var cleanEmail = email.Trim().ToLowerInvariant();
        lock (_gate)
        {
            var account = _data.Accounts.FirstOrDefault(a => string.Equals(a.Email, cleanEmail, StringComparison.OrdinalIgnoreCase));
            if (account is null) return (false, null, null);

            var salt = Convert.FromHexString(account.PasswordSaltHex);
            var expected = Convert.FromHexString(account.PasswordHashHex);
            var candidate = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
            if (!CryptographicOperations.FixedTimeEquals(candidate, expected))
                return (false, null, null);

            var token = "blz_acc_" + RemoteAccessStore.GenerateRandomToken();
            account.SessionTokenHashes.Add(RemoteAccessStore.HashSecret(token));
            if (account.SessionTokenHashes.Count > 32)
                account.SessionTokenHashes.RemoveAt(0);
            SaveLocked();
            return (true, token, account);
        }
    }

    public RelayAccountRecord? FindByToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = RemoteAccessStore.HashSecret(token.Trim());
        lock (_gate)
        {
            return _data.Accounts.FirstOrDefault(a => a.SessionTokenHashes.Any(h => string.Equals(h, hash, StringComparison.Ordinal)));
        }
    }

    public RelayDeviceLoginFlow StartDeviceFlow(string? machineName, string? platform)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var part1 = new string(Enumerable.Range(0, 4).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
        var part2 = new string(Enumerable.Range(0, 4).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());
        var userCode = $"{part1}-{part2}";
        var deviceCode = "devflow_" + RemoteAccessStore.GenerateRandomToken();

        var flow = new RelayDeviceLoginFlow(
            DeviceCode: deviceCode,
            UserCode: userCode,
            NormalizedUserCode: part1 + part2,
            MachineName: string.IsNullOrWhiteSpace(machineName) ? "blazorly-host" : machineName.Trim(),
            Platform: string.IsNullOrWhiteSpace(platform) ? "linux" : platform.Trim(),
            ExpiresAtMs: DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds(),
            Status: "pending");

        lock (_gate)
        {
            PruneFlowsLocked();
            _deviceFlows[deviceCode] = flow;
        }
        return flow;
    }

    public (bool Ok, string? Error) ApproveDeviceFlow(string userCode, RelayAccountRecord account)
    {
        var normalized = RemoteAccessStore.NormalizeCode(userCode);
        lock (_gate)
        {
            PruneFlowsLocked();
            var target = _deviceFlows.Values.FirstOrDefault(f =>
                f.Status == "pending" && string.Equals(f.NormalizedUserCode, normalized, StringComparison.OrdinalIgnoreCase));
            if (target is null)
                return (false, "Invalid or expired device code.");

            var token = "blz_acc_" + RemoteAccessStore.GenerateRandomToken();
            account.SessionTokenHashes.Add(RemoteAccessStore.HashSecret(token));
            SaveLocked();

            _deviceFlows[target.DeviceCode] = target with
            {
                Status = "approved",
                IssuedToken = token,
                AccountId = account.Id,
                Email = account.Email,
                DisplayName = account.DisplayName,
            };
            return (true, null);
        }
    }

    public object PollDeviceFlow(string deviceCode)
    {
        lock (_gate)
        {
            PruneFlowsLocked();
            if (!_deviceFlows.TryGetValue(deviceCode.Trim(), out var flow))
                return new { status = "expired" };
            if (flow.Status == "approved" && flow.IssuedToken is not null)
            {
                _deviceFlows.Remove(flow.DeviceCode);
                return new
                {
                    status = "approved",
                    token = flow.IssuedToken,
                    account = new { id = flow.AccountId, email = flow.Email, displayName = flow.DisplayName },
                };
            }
            return new { status = flow.Status };
        }
    }

    public bool UpsertEnvironment(string accountId, string envId, string name, string platform, string version, string lanUrl)
    {
        lock (_gate)
        {
            var existing = _data.Environments.FirstOrDefault(e => string.Equals(e.Id, envId, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && !string.Equals(existing.AccountId, accountId, StringComparison.Ordinal))
                return false;

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (existing is null)
            {
                _data.Environments.Add(new RelayEnvironmentRecord
                {
                    Id = envId,
                    AccountId = accountId,
                    Name = name,
                    Platform = platform,
                    Version = version,
                    LanUrl = lanUrl,
                    LastSeenAtMs = now,
                });
            }
            else
            {
                existing.Name = name;
                existing.Platform = platform;
                existing.Version = version;
                existing.LanUrl = lanUrl;
                existing.LastSeenAtMs = now;
            }
            SaveLocked();
            return true;
        }
    }

    public void TouchEnvironment(string accountId, string envId)
    {
        lock (_gate)
        {
            var existing = _data.Environments.FirstOrDefault(e =>
                string.Equals(e.AccountId, accountId, StringComparison.Ordinal) &&
                string.Equals(e.Id, envId, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
                existing.LastSeenAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }
    }

    public IReadOnlyList<RelayEnvironmentRecord> ListEnvironments(string accountId)
    {
        lock (_gate)
        {
            return _data.Environments
                .Where(e => string.Equals(e.AccountId, accountId, StringComparison.Ordinal))
                .OrderByDescending(e => e.LastSeenAtMs)
                .ToList();
        }
    }

    public RelayEnvironmentRecord? GetEnvironment(string accountId, string envId)
    {
        lock (_gate)
        {
            return _data.Environments.FirstOrDefault(e =>
                string.Equals(e.AccountId, accountId, StringComparison.Ordinal) &&
                string.Equals(e.Id, envId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool RemoveEnvironment(string accountId, string envId)
    {
        lock (_gate)
        {
            var removed = _data.Environments.RemoveAll(e =>
                string.Equals(e.AccountId, accountId, StringComparison.Ordinal) &&
                string.Equals(e.Id, envId, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveLocked();
            return removed;
        }
    }

    private void PruneFlowsLocked()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var k in _deviceFlows.Where(kv => kv.Value.ExpiresAtMs <= now).Select(kv => kv.Key).ToList())
            _deviceFlows.Remove(k);
    }

    private static RelayPersistedData Load(string path)
    {
        if (!File.Exists(path)) return new RelayPersistedData();
        try
        {
            return JsonSerializer.Deserialize<RelayPersistedData>(File.ReadAllText(path), JsonOptions) ?? new RelayPersistedData();
        }
        catch
        {
            return new RelayPersistedData();
        }
    }

    private void SaveLocked()
    {
        var tmp = _filePath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, JsonSerializer.Serialize(_data, JsonOptions));
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
        File.Move(tmp, _filePath, overwrite: true);
    }
}
