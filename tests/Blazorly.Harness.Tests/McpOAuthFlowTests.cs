using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blazorly.Harness.Core.Mcp;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Services;
using Xunit;

namespace Blazorly.Harness.Tests;

/// <summary>
/// A tiny but standards-shaped MCP resource server + OAuth authorization server. It requires a
/// Bearer token, advertises protected-resource and authorization-server metadata, supports dynamic
/// client registration and PKCE, and exposes one MCP tool once authorized. Used to exercise the real
/// SDK OAuth flow (not a mock of our own token code).
/// </summary>
internal sealed class FakeOAuthMcpServer : IDisposable
{
    private readonly bool _useCimd;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly string _baseUrl;
    private readonly object _gate = new();
    private string _codeChallenge = "";
    private string _redirectUri = "";
    private string _state = "";
    private string _issuedCode = "";
    private int _authorizeRequests;
    private int _tokenRequests;
    private int _authorizedMcpRequests;
    private int _registrationRequests;

    public FakeOAuthMcpServer(bool useCimd = false)
    {
        _useCimd = useCimd;
        Port = FreePort();
        _baseUrl = $"http://127.0.0.1:{Port}";
        _listener.Prefixes.Add(_baseUrl + "/");
        _listener.Start();
        _ = Task.Run(() => LoopAsync(_cts.Token));
    }

    public int Port { get; }
    public string BaseUrl => _baseUrl;
    public string Url => _baseUrl + "/mcp";
    public int AuthorizeRequests => Volatile.Read(ref _authorizeRequests);
    public int TokenRequests => Volatile.Read(ref _tokenRequests);
    public int AuthorizedMcpRequests => Volatile.Read(ref _authorizedMcpRequests);
    public int RegistrationRequests => Volatile.Read(ref _registrationRequests);
    public string? LastClientId { get; private set; }
    public string? LastRedirectUri { get; private set; }
    public bool UseOAuthOnlyUnauthorizedMessage { get; set; }
    public ConcurrentQueue<string> RequestLog { get; } = new();

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().WaitAsync(ct).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            var path = ctx.Request.Url!.AbsolutePath;
            var method = ctx.Request.HttpMethod;
            RequestLog.Enqueue(method + " " + path);

            // ---- OAuth metadata ----
            if ((path.StartsWith("/.well-known/oauth-protected-resource", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("/mcp/.well-known/oauth-protected-resource", StringComparison.OrdinalIgnoreCase))
                && method == "GET")
            {
                await SendJsonAsync(ctx, 200, new
                {
                    resource = Url,
                    authorization_servers = new[] { BaseUrl },
                    bearer_methods_supported = new[] { "header" },
                    scopes_supported = new[] { "mcp:tools" },
                }).ConfigureAwait(false);
                return;
            }

            if ((path.StartsWith("/.well-known/oauth-authorization-server", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("/.well-known/openid-configuration", StringComparison.OrdinalIgnoreCase))
                && method == "GET")
            {
                var metadata = new Dictionary<string, object?>
                {
                    ["issuer"] = BaseUrl,
                    ["authorization_endpoint"] = BaseUrl + "/authorize",
                    ["token_endpoint"] = BaseUrl + "/token",
                    ["response_types_supported"] = new[] { "code" },
                    ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
                    ["code_challenge_methods_supported"] = new[] { "S256" },
                    ["token_endpoint_auth_methods_supported"] = new[] { "none" },
                    ["scopes_supported"] = new[] { "mcp:tools" },
                    ["authorization_response_iss_parameter_supported"] = true,
                };
                if (_useCimd) metadata["client_id_metadata_document_supported"] = true;
                else metadata["registration_endpoint"] = BaseUrl + "/register";
                await SendJsonAsync(ctx, 200, metadata).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/register", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                Interlocked.Increment(ref _registrationRequests);
                if (_useCimd)
                {
                    await SendTextAsync(ctx, 404, "not found").ConfigureAwait(false);
                    return;
                }
                var body = await ReadBodyAsync(ctx).ConfigureAwait(false);
                string[] redirects = [];
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("redirect_uris", out var ru) && ru.ValueKind == JsonValueKind.Array)
                        redirects = ru.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToArray();
                }
                catch { }
                ctx.Response.StatusCode = 201;
                ctx.Response.ContentType = "application/json";
                var payload = JsonSerializer.Serialize(new
                {
                    client_id = "blazorly-test-client",
                    client_id_issued_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    redirect_uris = redirects,
                    grant_types = new[] { "authorization_code", "refresh_token" },
                    response_types = new[] { "code" },
                    token_endpoint_auth_method = "none",
                    client_name = "Blazorly Harness",
                });
                await WriteAsync(ctx, Encoding.UTF8.GetBytes(payload)).ConfigureAwait(false);
                return;
            }

            if (path.Equals("/authorize", StringComparison.OrdinalIgnoreCase) && method == "GET")
            {
                Interlocked.Increment(ref _authorizeRequests);
                var q = ParseQuery(ctx.Request.Url.Query);
                var redirect = q.GetValueOrDefault("redirect_uri") ?? "";
                var state = q.GetValueOrDefault("state") ?? "";
                var challenge = q.GetValueOrDefault("code_challenge") ?? "";
                var responseType = q.GetValueOrDefault("response_type") ?? "";
                var methodPkce = q.GetValueOrDefault("code_challenge_method") ?? "";
                LastClientId = q.GetValueOrDefault("client_id") ?? "";
                LastRedirectUri = redirect;
                if (_useCimd)
                {
                    var allowedRedirects = McpOAuthClient.CallbackPorts
                        .Select(p => $"http://127.0.0.1:{p}{McpOAuthClient.CallbackPath}")
                        .ToArray();
                    if (!string.Equals(LastClientId, McpOAuthClient.MetadataDocumentUrl, StringComparison.Ordinal)
                        || !allowedRedirects.Contains(redirect, StringComparer.Ordinal))
                    {
                        await SendTextAsync(ctx, 400, "invalid client_id or redirect_uri").ConfigureAwait(false);
                        return;
                    }
                }
                if (!string.Equals(responseType, "code", StringComparison.Ordinal) || redirect.Length == 0)
                {
                    await SendTextAsync(ctx, 400, "invalid authorization request").ConfigureAwait(false);
                    return;
                }
                lock (_gate)
                {
                    _issuedCode = "auth-code-" + Guid.NewGuid().ToString("N")[..12];
                    _redirectUri = redirect;
                    _state = state;
                    _codeChallenge = methodPkce == "S256" ? challenge : "";
                }
                var location = redirect + (redirect.Contains('?') ? "&" : "?")
                    + "code=" + Uri.EscapeDataString(_issuedCode)
                    + "&state=" + Uri.EscapeDataString(state)
                    + "&iss=" + Uri.EscapeDataString(BaseUrl);
                ctx.Response.StatusCode = 302;
                ctx.Response.Headers["Location"] = location;
                ctx.Response.Close();
                return;
            }

            if (path.Equals("/token", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                Interlocked.Increment(ref _tokenRequests);
                var form = ParseQuery(await ReadBodyAsync(ctx).ConfigureAwait(false));
                var grantType = form.GetValueOrDefault("grant_type") ?? "";
                if (grantType == "authorization_code")
                {
                    var codeOk = false;
                    lock (_gate) codeOk = form.GetValueOrDefault("code") == _issuedCode && _issuedCode.Length > 0;
                    if (!codeOk)
                    {
                        await SendJsonAsync(ctx, 400, new { error = "invalid_grant", error_description = "bad code" }).ConfigureAwait(false);
                        return;
                    }
                    var verifier = form.GetValueOrDefault("code_verifier") ?? "";
                    var pkceFailed = false;
                    lock (_gate)
                    {
                        if (_codeChallenge.Length > 0)
                        {
                            var actual = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                            pkceFailed = !string.Equals(actual, _codeChallenge, StringComparison.Ordinal);
                        }
                        _issuedCode = "";
                    }
                    if (pkceFailed)
                    {
                        await SendJsonAsync(ctx, 400, new { error = "invalid_grant", error_description = "PKCE verification failed" }).ConfigureAwait(false);
                        return;
                    }
                }
                else if (grantType != "refresh_token")
                {
                    await SendJsonAsync(ctx, 400, new { error = "unsupported_grant_type" }).ConfigureAwait(false);
                    return;
                }

                await SendJsonAsync(ctx, 200, new
                {
                    access_token = "access-token-" + Guid.NewGuid().ToString("N")[..8],
                    token_type = "Bearer",
                    expires_in = 3600,
                    refresh_token = "refresh-token-" + Guid.NewGuid().ToString("N")[..8],
                    scope = "mcp:tools",
                }).ConfigureAwait(false);
                return;
            }

            // ---- MCP streamable HTTP endpoint ----
            if (path.Equals("/mcp", StringComparison.OrdinalIgnoreCase))
            {
                if (method == "GET")
                {
                    ctx.Response.StatusCode = 405;
                    ctx.Response.Close();
                    return;
                }
                var auth = ctx.Request.Headers["Authorization"] ?? "";
                if (!auth.StartsWith("Bearer access-token-", StringComparison.Ordinal))
                {
                    ctx.Response.StatusCode = 401;
                    ctx.Response.Headers["WWW-Authenticate"] =
                        $"Bearer resource_metadata=\"{BaseUrl}/.well-known/oauth-protected-resource\"";
                    object unauthorizedBody = UseOAuthOnlyUnauthorizedMessage
                        ? new { detail = "OAuth bearer token required for the hosted MCP." }
                        : new { error = "invalid_token" };
                    await SendJsonAsync(ctx, 401, unauthorizedBody, keepStatus: true).ConfigureAwait(false);
                    return;
                }

                Interlocked.Increment(ref _authorizedMcpRequests);
                var body = await ReadBodyAsync(ctx).ConfigureAwait(false);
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
                var rpcMethod = root.GetProperty("method").GetString();
                string? resultJson = rpcMethod switch
                {
                    "initialize" => JsonSerializer.Serialize(new
                    {
                        protocolVersion = root.GetProperty("params").TryGetProperty("protocolVersion", out var pvEl)
                            ? pvEl.GetString()
                            : "2025-03-26",
                        capabilities = new { tools = new { } },
                        serverInfo = new { name = "oauth-fake", version = "1.0.0" },
                    }),
                    "tools/list" => """
                        {"tools":[{"name":"greet","description":"Greets by name.","annotations":{"readOnlyHint":true},"inputSchema":{"type":"object","properties":{"name":{"type":"string"}}}}]}
                        """,
                    "tools/call" => JsonSerializer.Serialize(new
                    {
                        content = new[]
                        {
                            new
                            {
                                type = "text",
                                text = "hi " + (root.GetProperty("params").GetProperty("arguments").TryGetProperty("name", out var n)
                                    ? n.GetString()
                                    : "world"),
                            },
                        },
                    }),
                    _ => null,
                };
                if (resultJson is null)
                {
                    await SendTextAsync(ctx, 200,
                        $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"error\":{{\"code\":-32601,\"message\":\"Method not found\"}}}}").ConfigureAwait(false);
                    return;
                }

                ctx.Response.Headers["Mcp-Session-Id"] = "oauth-sess-1";
                await SendTextAsync(ctx, 200,
                    $"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{resultJson}}}").ConfigureAwait(false);
                return;
            }

            await SendTextAsync(ctx, 404, "not found").ConfigureAwait(false);
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { }
        }
    }

    private static async Task<string> ReadBodyAsync(HttpListenerContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    private static async Task SendJsonAsync(HttpListenerContext ctx, int status, object payload, bool keepStatus = false)
    {
        if (!keepStatus) ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await WriteAsync(ctx, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload))).ConfigureAwait(false);
    }

    private static async Task SendTextAsync(HttpListenerContext ctx, int status, string text)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await WriteAsync(ctx, Encoding.UTF8.GetBytes(text)).ConfigureAwait(false);
    }

    private static async Task WriteAsync(HttpListenerContext ctx, byte[] payload)
    {
        ctx.Response.ContentLength64 = payload.Length;
        await ctx.Response.OutputStream.WriteAsync(payload).ConfigureAwait(false);
        ctx.Response.Close();
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var k = eq < 0 ? pair : pair[..eq];
            var v = eq < 0 ? "" : pair[(eq + 1)..];
            map[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' '));
        }
        return map;
    }

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}

[Collection("BlazorlyHome")]
public sealed class McpOAuthFlowTests
{
    private static async Task<McpPendingOAuth> WaitForPromptAsync(McpClientService mcp, string server, int timeoutMs = 12_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var prompt = mcp.PendingOAuthPrompts.FirstOrDefault(p => string.Equals(p.Server, server, StringComparison.Ordinal));
            if (prompt is not null) return prompt;
            await Task.Delay(50);
        }
        throw new Xunit.Sdk.XunitException($"Timed out waiting for an OAuth prompt for '{server}'.");
    }

    private static async Task<McpServerStatus> WaitForStatusAsync(
        McpClientService mcp, string name, Func<McpServerStatus, bool> predicate, int timeoutMs = 12_000, string? projectRoot = null)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        McpServerStatus? last = null;
        while (DateTime.UtcNow < deadline)
        {
            var statuses = await mcp.ListStatusesAsync(projectRoot);
            last = statuses.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
            if (last is not null && predicate(last)) return last;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException(
            $"Timed out waiting for MCP server '{name}'. Last state: {last?.State}, needsOAuth={last?.NeedsOAuth}, error={last?.LastError}");
    }

    internal static async Task<string> CaptureRedirectAsync(string authorizationUrl)
    {
        using var browser = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false });
        var response = await browser.GetAsync(authorizationUrl);
        Assert.True((int)response.StatusCode is 301 or 302 or 303 or 307,
            $"authorize endpoint returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var location = response.Headers.Location;
        Assert.NotNull(location);
        return location!.ToString();
    }

    [Fact]
    public async Task Probe_CompletesRealOAuthFlow_AndReturnsTools()
    {
        using var server = new FakeOAuthMcpServer();
        var home = Path.Combine(Path.GetTempPath(), "blazorly-oauth-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(home);
        try
        {
            await using var harness = TestHarness.Create();
            await using var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                ControlTimeoutMs = 5_000,
                OAuthInteractiveTimeoutMs = 30_000,
            });

            var draft = new McpServerConfig { Name = "oauthsrv", Transport = "http", Url = server.Url, AuthType = "oauth" };
            var probeTask = mcp.ProbeAsync(draft, allowOAuth: true);
            var prompt = await WaitForPromptAsync(mcp, "oauthsrv");
            Assert.Contains("/authorize?", prompt.AuthorizationUrl);
            Assert.StartsWith($"http://127.0.0.1:", prompt.RedirectUri);

            var redirect = await CaptureRedirectAsync(prompt.AuthorizationUrl);
            Assert.Contains("code=", redirect);
            Assert.Contains("state=", redirect);
            Assert.True(mcp.SubmitOAuthInput("oauthsrv", McpServerScope.Global, null, redirect));

            var probe = await probeTask.WaitAsync(TimeSpan.FromSeconds(25));
            Assert.True(probe.Ok, probe.Error);
            Assert.Contains(probe.Tools, t => t.Name == "greet");
            Assert.Empty(mcp.PendingOAuthPrompts);
            Assert.True(server.AuthorizeRequests >= 1);
            Assert.True(server.TokenRequests >= 1);
            Assert.True(server.AuthorizedMcpRequests >= 1);
        }
        finally
        {
            try { Directory.Delete(home, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Probe_CompletesCimdOAuthFlow_WithoutDynamicClientRegistration()
    {
        using var server = new FakeOAuthMcpServer(useCimd: true);
        var home = Path.Combine(Path.GetTempPath(), "blazorly-cimd-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(home);
        try
        {
            await using var harness = TestHarness.Create();
            await using var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                ControlTimeoutMs = 5_000,
                OAuthInteractiveTimeoutMs = 30_000,
            });

            var draft = new McpServerConfig { Name = "cimdsrv", Transport = "http", Url = server.Url, AuthType = "oauth" };
            var probeTask = mcp.ProbeAsync(draft, allowOAuth: true);
            var prompt = await WaitForPromptAsync(mcp, "cimdsrv");
            var redirect = await CaptureRedirectAsync(prompt.AuthorizationUrl);

            Assert.Equal(McpOAuthClient.MetadataDocumentUrl, server.LastClientId);
            Assert.Contains(server.LastRedirectUri, McpOAuthClient.CallbackPorts
                .Select(p => $"http://127.0.0.1:{p}{McpOAuthClient.CallbackPath}"));
            Assert.Equal(0, server.RegistrationRequests);
            Assert.True(mcp.SubmitOAuthInput("cimdsrv", McpServerScope.Global, null, redirect));

            var probe = await probeTask.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(probe.Ok, probe.Error);
            Assert.Contains(probe.Tools, t => t.Name == "greet");
        }
        finally
        {
            try { Directory.Delete(home, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PublicClientMetadataDocument_MatchesOAuthClientIdentity()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Blazorly.Harness.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var path = Path.Combine(dir!.FullName, "website", "static", "oauth", "mcp-client.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        Assert.Equal(McpOAuthClient.MetadataDocumentUrl, root.GetProperty("client_id").GetString());
        var expected = McpOAuthClient.CallbackPorts
            .Select(p => $"http://127.0.0.1:{p}{McpOAuthClient.CallbackPath}").ToArray();
        var actual = root.GetProperty("redirect_uris").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal("none", root.GetProperty("token_endpoint_auth_method").GetString());
        Assert.Equal("native", root.GetProperty("application_type").GetString());
        Assert.Contains("refresh_token", root.GetProperty("grant_types").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task StaticBearerTokenAgainstOAuthOnlyServer_ExplainsApiKeysAreRejected()
    {
        using var server = new FakeOAuthMcpServer { UseOAuthOnlyUnauthorizedMessage = true };
        var home = Path.Combine(Path.GetTempPath(), "blazorly-apikey-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(home);
        try
        {
            await using var harness = TestHarness.Create();
            await using var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                ControlTimeoutMs = 5_000,
            });
            var draft = new McpServerConfig
            {
                Name = "elevenlabslike",
                Transport = "http",
                Url = server.Url,
                AuthType = "bearer",
                BearerToken = "an-api-key-the-server-does-not-accept",
            };
            var result = await mcp.ProbeAsync(draft);
            Assert.False(result.Ok);
            Assert.Contains("does not accept API keys", result.Error);
            Assert.Contains("Change Authentication to OAuth", result.Error);
        }
        finally
        {
            try { Directory.Delete(home, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task SavedOAuthServer_DoesNotAutoPrompt_AndInteractiveSignInOutlivesRpcTimeout()
    {
        using var server = new FakeOAuthMcpServer();
        var home = Path.Combine(Path.GetTempPath(), "blazorly-oauth-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(home);
        try
        {
            await using var harness = TestHarness.Create();
            await using var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                // Deliberately much shorter than the human OAuth round-trip to prove the two
                // timeouts are independent (the old code reused 30s for the whole flow).
                ControlTimeoutMs = 1_500,
                OAuthInteractiveTimeoutMs = 30_000,
            });

            var cfg = new McpServerConfig { Name = "oauthsrv", Transport = "http", Url = server.Url, AuthType = "oauth" };
            await mcp.UpsertAsync(cfg, McpServerScope.Global, null);

            // Background reconnect must not open a browser / create a pending prompt. It should
            // settle into "needs sign-in" until the user explicitly signs in.
            var failed = await WaitForStatusAsync(mcp, "oauthsrv", s => s.NeedsOAuth && s.State == "failed");
            Assert.Empty(mcp.PendingOAuthPrompts);
            Assert.Equal(0, server.AuthorizeRequests);
            Assert.True(failed.Enabled);

            // Explicit sign-in: while the user takes longer than the RPC timeout to authorize, the
            // flow must stay alive and complete when the redirect is submitted.
            var probeTask = mcp.ProbeAsync(cfg, allowOAuth: true);
            var prompt = await WaitForPromptAsync(mcp, "oauthsrv");
            await Task.Delay(2_400); // > ControlTimeoutMs (1.5s)
            Assert.False(probeTask.IsCompleted, "interactive sign-in should still be waiting for the user");
            var redirect = await CaptureRedirectAsync(prompt.AuthorizationUrl);
            Assert.True(mcp.SubmitOAuthInput("oauthsrv", McpServerScope.Global, null, redirect));
            var probe = await probeTask.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(probe.Ok, probe.Error);
            Assert.Contains(probe.Tools, t => t.Name == "greet");

            // Persisted connection picks up the cached token after an explicit restart.
            Assert.True(await mcp.RestartAsync("oauthsrv", McpServerScope.Global, null));
            var ready = await WaitForStatusAsync(mcp, "oauthsrv", s => s.State == "ready" && s.ToolCount == 1);
            Assert.True(ready.HasOAuthToken);
            Assert.False(ready.NeedsOAuth);
            Assert.Equal(1, server.AuthorizeRequests);
            Assert.NotNull(harness.Tools.Get("mcp__oauthsrv__greet"));
        }
        finally
        {
            try { Directory.Delete(home, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ProjectScopedSignIn_UsesProjectOAuthCacheAndRestartsItsConnection()
    {
        using var server = new FakeOAuthMcpServer();
        var home = Path.Combine(Path.GetTempPath(), "blazorly-oauth-home-" + Guid.NewGuid().ToString("N")[..8]);
        var workspace = Path.Combine(Path.GetTempPath(), "blazorly-oauth-ws-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(home);
        Directory.CreateDirectory(workspace);
        try
        {
            await using var harness = TestHarness.Create();
            await using var mcp = McpClientService.Mount(harness.Ctx, new McpOptions
            {
                ConfigPath = Path.Combine(home, "mcp.json"),
                HomeDirectory = home,
                ControlTimeoutMs = 5_000,
                OAuthInteractiveTimeoutMs = 30_000,
            });

            var cfg = new McpServerConfig { Name = "oauthproj", Transport = "http", Url = server.Url, AuthType = "oauth" };
            await mcp.UpsertAsync(cfg, McpServerScope.Project, workspace);
            await WaitForStatusAsync(mcp, "oauthproj",
                s => s.Scope == McpServerScope.Project && s.NeedsOAuth && s.State == "failed", projectRoot: workspace);
            Assert.Empty(mcp.PendingOAuthPrompts);

            var probeTask = mcp.ProbeAsync(cfg, allowOAuth: true, scope: McpServerScope.Project, projectRoot: workspace);
            var prompt = await WaitForPromptAsync(mcp, "oauthproj");
            Assert.Equal(McpServerScope.Project, prompt.Scope);
            Assert.Equal(Path.GetFullPath(workspace), prompt.ProjectRoot);
            var redirect = await CaptureRedirectAsync(prompt.AuthorizationUrl);
            Assert.True(mcp.SubmitOAuthInput("oauthproj", McpServerScope.Project, workspace, redirect));
            var probe = await probeTask.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(probe.Ok, probe.Error);

            Assert.True(await mcp.RestartAsync("oauthproj", McpServerScope.Project, workspace));
            var ready = await WaitForStatusAsync(mcp, "oauthproj",
                s => s.Scope == McpServerScope.Project && s.State == "ready" && s.ToolCount == 1, projectRoot: workspace);
            Assert.True(ready.HasOAuthToken);
            Assert.NotNull(harness.Tools.Get("mcp__oauthproj__greet"));
        }
        finally
        {
            try { Directory.Delete(home, recursive: true); } catch { }
            try { Directory.Delete(workspace, recursive: true); } catch { }
        }
    }
}

[Collection("BlazorlyHome")]
public class McpOAuthApiTests : BootstrapperTestBase, IAsyncLifetime
{
    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> WaitForListAsync(
        HttpClient client,
        string projectRoot,
        Func<JsonElement, bool> predicate,
        int timeoutMs = 15_000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        JsonElement last = default;
        while (DateTime.UtcNow < deadline)
        {
            last = await client.GetFromJsonAsync<JsonElement>(
                $"/api/mcp.list?projectRoot={Uri.EscapeDataString(projectRoot)}");
            if (predicate(last)) return last;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException("Timed out waiting for MCP list state. Last payload: " + last);
    }

    [Fact]
    public async Task SignInEndpoint_ProjectScope_CompletesSingleOAuthFlowAndReconnects()
    {
        var previousNoBrowser = Environment.GetEnvironmentVariable("BLAZORLY_MCP_NO_BROWSER");
        Environment.SetEnvironmentVariable("BLAZORLY_MCP_NO_BROWSER", "1");
        using var oauth = new FakeOAuthMcpServer();
        var workspace = Path.Combine(Home, "oauth-workspace");
        Directory.CreateDirectory(workspace);

        var uiArgs = new UiArgs(Port: 0, NoOpen: true, PortExplicit: true, Host: "127.0.0.1", HostExplicit: true, Token: "test-token");
        var gate = new UiAccessGate(uiArgs.Token);
        var app = await UiHost.BuildAppAsync([], uiArgs, gate, enableAutoUpdateCheck: false, preloadSessions: false);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()), Timeout = TimeSpan.FromMinutes(2) };

        try
        {
            var wsRes = await client.PostAsJsonAsync("/api/workspace.add", new { root = workspace, name = "oauth-workspace" });
            Assert.True(wsRes.IsSuccessStatusCode, await wsRes.Content.ReadAsStringAsync());

            var saveRes = await client.PostAsJsonAsync("/api/mcp.save", new
            {
                scope = "project",
                projectRoot = workspace,
                server = new
                {
                    name = "oauth-api",
                    enabled = true,
                    transport = "http",
                    url = oauth.Url,
                    authType = "oauth",
                    approval = "default",
                },
            });
            Assert.Equal(HttpStatusCode.OK, saveRes.StatusCode);

            // Saving must not start an interactive flow on its own.
            var failedList = await WaitForListAsync(client, workspace, list =>
                list.GetProperty("servers").EnumerateArray().Any(s =>
                    s.GetProperty("name").GetString() == "oauth-api"
                    && s.GetProperty("state").GetString() == "failed"
                    && s.GetProperty("needsOAuth").GetBoolean())
                && list.GetProperty("pendingOAuth").GetArrayLength() == 0);
            Assert.Equal(0, oauth.AuthorizeRequests);
            var failedServer = failedList.GetProperty("servers").EnumerateArray()
                .Single(s => s.GetProperty("name").GetString() == "oauth-api");
            Assert.False(string.IsNullOrWhiteSpace(failedServer.GetProperty("lastError").GetString()));

            // Explicit Sign in: one blocking request, one pending prompt, actual scope/project root.
            var signInTask = client.PostAsJsonAsync("/api/mcp.signin", new
            {
                name = "oauth-api",
                scope = "project",
                projectRoot = workspace,
            });
            var promptList = await WaitForListAsync(client, workspace, list =>
                list.GetProperty("pendingOAuth").EnumerateArray().Any(p => p.GetProperty("server").GetString() == "oauth-api"));
            var prompt = promptList.GetProperty("pendingOAuth").EnumerateArray()
                .Single(p => p.GetProperty("server").GetString() == "oauth-api");
            Assert.Equal("project", prompt.GetProperty("scope").GetString());
            Assert.Equal(Path.GetFullPath(workspace), prompt.GetProperty("projectRoot").GetString());

            var redirect = await McpOAuthFlowTests.CaptureRedirectAsync(prompt.GetProperty("authorizationUrl").GetString()!);
            var inputRes = await client.PostAsJsonAsync("/api/mcp.oauth.input", new
            {
                server = "oauth-api",
                scope = "project",
                projectRoot = workspace,
                input = redirect,
            });
            Assert.Equal(HttpStatusCode.OK, inputRes.StatusCode);

            var signInRes = await signInTask.WaitAsync(TimeSpan.FromSeconds(30));
            var signInText = await signInRes.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, signInRes.StatusCode);
            using (var signDoc = JsonDocument.Parse(signInText))
                Assert.True(signDoc.RootElement.GetProperty("ok").GetBoolean(), signInText);

            var readyList = await WaitForListAsync(client, workspace, list =>
                list.GetProperty("servers").EnumerateArray().Any(s =>
                    s.GetProperty("name").GetString() == "oauth-api"
                    && s.GetProperty("state").GetString() == "ready"
                    && s.GetProperty("toolCount").GetInt32() == 1
                    && s.GetProperty("hasOAuthToken").GetBoolean())
                && list.GetProperty("pendingOAuth").GetArrayLength() == 0);
            var ready = readyList.GetProperty("servers").EnumerateArray()
                .Single(s => s.GetProperty("name").GetString() == "oauth-api");
            Assert.Equal("project", ready.GetProperty("scope").GetString());
            Assert.Contains("mcp__oauth-api__greet", ready.GetProperty("tools").EnumerateArray().Select(t => t.GetString()));
            Assert.Equal(1, oauth.AuthorizeRequests);

            var remove = await client.PostAsJsonAsync("/api/mcp.remove", new
            {
                name = "oauth-api",
                scope = "project",
                projectRoot = workspace,
            });
            Assert.Equal(HttpStatusCode.OK, remove.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            Environment.SetEnvironmentVariable("BLAZORLY_MCP_NO_BROWSER", previousNoBrowser);
        }
    }
}
