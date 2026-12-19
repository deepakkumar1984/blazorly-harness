using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class RemoteAndAuthEndpoints
{
    public static void MapRemoteAndAuthEndpoints(this WebApplication app)
    {
        // ---- Public Auth & Pairing Endpoints (exempt from UiAccessGate) ----

        app.MapGet("/api/auth.status", (HttpContext http, UiAccessGate gate, RemoteAccessStore store) =>
        {
            var platform = OperatingSystem.IsMacOS() ? "darwin"
                : OperatingSystem.IsWindows() ? "win32"
                : "linux";
            return Results.Json(new
            {
                authorized = gate.IsAuthorized(http),
                environmentId = store.EnvironmentId,
                machineName = store.MachineName,
                version = AppVersion.Display,
                platform,
                requireApproval = store.RequireApproval,
            });
        });

        app.MapPost("/api/auth.unlock", async (HttpContext http, UiAccessGate gate, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<UnlockRequest>(http);
            if (error is not null) return error;
            if (body is null)
                return Results.BadRequest(new { error = "Request body is required." });

            var platform = OperatingSystem.IsMacOS() ? "darwin"
                : OperatingSystem.IsWindows() ? "win32"
                : "linux";

            // 1. Pairing code redemption (`blazorly pair` / QR code `?pair=...`)
            if (!string.IsNullOrWhiteSpace(body.PairingCode))
            {
                var (ok, deviceToken, device, redeemErr) = store.RedeemPairingCode(body.PairingCode, body.DeviceName, body.Platform);
                if (!ok || deviceToken is null)
                    return Results.Json(new { ok = false, error = redeemErr ?? "Invalid pairing code." }, statusCode: StatusCodes.Status401Unauthorized);

                gate.IssueCookie(http, deviceToken);
                return Results.Json(new
                {
                    ok = true,
                    token = deviceToken,
                    deviceId = device?.Id,
                    environmentId = store.EnvironmentId,
                    machineName = store.MachineName,
                    version = AppVersion.Display,
                    platform,
                });
            }

            // 2. Direct token unlock (master HostToken, pinned `--token`, or existing `blz_dev_...`)
            if (!string.IsNullOrWhiteSpace(body.Token))
            {
                var presented = body.Token.Trim();
                if (!gate.MatchesToken(presented))
                    return Results.Json(new { ok = false, error = "Invalid access token." }, statusCode: StatusCodes.Status401Unauthorized);

                var issuedToken = presented;
                string? deviceId = null;
                if (!presented.StartsWith("blz_dev_", StringComparison.Ordinal) &&
                    string.Equals(presented, store.HostToken, StringComparison.Ordinal))
                {
                    var (devTok, devRec) = store.RegisterDeviceFromHostToken(body.DeviceName, body.Platform);
                    issuedToken = devTok;
                    deviceId = devRec.Id;
                }

                gate.IssueCookie(http, issuedToken);
                return Results.Json(new
                {
                    ok = true,
                    token = issuedToken,
                    deviceId,
                    environmentId = store.EnvironmentId,
                    machineName = store.MachineName,
                    version = AppVersion.Display,
                    platform,
                });
            }

            return Results.BadRequest(new { error = "Provide either token or pairingCode." });
        });

        app.MapPost("/api/auth.device.request", async (HttpContext http, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DeviceApprovalStartRequest>(http);
            if (error is not null) return error;

            var (approval, pollSecret) = store.StartDeviceApproval(body?.DeviceName, body?.Platform);
            return Results.Json(new
            {
                requestId = approval.RequestId,
                userCode = approval.UserCode,
                pollSecret,
                expiresAtMs = approval.ExpiresAtMs,
                environmentId = store.EnvironmentId,
                machineName = store.MachineName,
            });
        });

        app.MapPost("/api/auth.device.poll", async (HttpContext http, UiAccessGate gate, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DeviceApprovalPollRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.RequestId) || string.IsNullOrWhiteSpace(body.PollSecret))
                return Results.BadRequest(new { error = "requestId and pollSecret are required." });

            var (status, token, deviceId) = store.PollDeviceApproval(body.RequestId, body.PollSecret);
            if (status == "approved" && token is not null)
                gate.IssueCookie(http, token);

            var platform = OperatingSystem.IsMacOS() ? "darwin"
                : OperatingSystem.IsWindows() ? "win32"
                : "linux";

            return Results.Json(new
            {
                status,
                token,
                deviceId,
                environmentId = store.EnvironmentId,
                machineName = store.MachineName,
                version = AppVersion.Display,
                platform,
            });
        });

        // ---- Authenticated Remote & Sharing Management Endpoints ----

        app.MapGet("/api/remote.status", (
            HttpContext http,
            RemoteAccessStore store,
            ServiceDaemonManager daemon,
            DomainAndTunnelManager domainMgr,
            RelayTunnelClient tunnel,
            UiHostRuntimeInfo runtime) =>
        {
            store.ReloadFromDisk();
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : (http.Connection.LocalPort > 0 ? http.Connection.LocalPort : 5080);
            var discovered = RemoteAccessStore.DiscoverEndpoints(port).ToList();
            var domainSnap = domainMgr.GetStatus(port);
            if (!string.IsNullOrWhiteSpace(domainSnap.PublicUrl))
            {
                var hostPart = Uri.TryCreate(domainSnap.PublicUrl, UriKind.Absolute, out var u) ? u.Host : domainSnap.PublicUrl;
                discovered.Insert(0, new DiscoveredEndpoint("domain", $"Domain ({hostPart})", domainSnap.PublicUrl.TrimEnd('/'), hostPart));
            }
            var relay = store.Relay;
            return Results.Json(new
            {
                environmentId = store.EnvironmentId,
                machineName = store.MachineName,
                requireApproval = store.RequireApproval,
                isLoopbackOnly = runtime.IsLoopbackOnly,
                listenUrl = runtime.ListenUrl,
                boundPort = port,
                hostTokenPreview = MaskToken(store.HostToken),
                endpoints = discovered,
                pairedDevices = store.ListDevices().Select(d => new
                {
                    d.Id,
                    d.Name,
                    d.Platform,
                    d.CreatedAtMs,
                    d.LastSeenAtMs,
                }),
                pendingApprovals = store.ListPendingApprovals().Select(a => new
                {
                    a.RequestId,
                    a.UserCode,
                    a.DeviceName,
                    a.Platform,
                    a.CreatedAtMs,
                    a.ExpiresAtMs,
                }),
                daemon = daemon.GetStatus(),
                domain = domainSnap,
                relay = new
                {
                    configured = relay is not null && !string.IsNullOrWhiteSpace(relay.RelayUrl),
                    enabled = relay?.Enabled ?? false,
                    relayUrl = relay?.RelayUrl ?? "",
                    accountLabel = relay?.AccountLabel ?? "",
                    linkedAtMs = relay?.LinkedAtMs,
                    state = tunnel.State,
                    lastError = tunnel.LastError,
                    connectedSince = tunnel.ConnectedSince?.ToUnixTimeMilliseconds(),
                },
            });
        });

        app.MapPost("/api/remote.settings", async (HttpContext http, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<RemoteSettingsUpdateRequest>(http);
            if (error is not null) return error;
            store.UpdateSettings(body?.MachineName, body?.RequireApproval);
            return Results.Json(new
            {
                ok = true,
                machineName = store.MachineName,
                requireApproval = store.RequireApproval,
            });
        });

        app.MapPost("/api/remote.pair.create", async (
            HttpContext http,
            RemoteAccessStore store,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            // The body is optional. Read it through the shared helper so chunked JSON bodies
            // (HttpClient's PostAsJsonAsync, and some proxies) are honored too.
            var (body, bodyError) = await ApiHelpers.ReadJsonAsync<RemotePairCreateRequest>(http, optional: true);
            if (bodyError is not null) return bodyError;

            var port = runtime.BoundPort > 0 ? runtime.BoundPort : (http.Connection.LocalPort > 0 ? http.Connection.LocalPort : 5080);
            var preferredBase = body?.BaseUrl;
            if (string.IsNullOrWhiteSpace(preferredBase))
            {
                if (!string.IsNullOrWhiteSpace(domainMgr.PublicUrl))
                {
                    preferredBase = domainMgr.PublicUrl;
                }
                else
                {
                    var discovered = RemoteAccessStore.DiscoverEndpoints(port);
                    preferredBase = discovered.FirstOrDefault(e => e.Kind == "tailscale")?.Url
                        ?? discovered.FirstOrDefault(e => e.Kind == "lan")?.Url
                        ?? $"{http.Request.Scheme}://{http.Request.Host}";
                }
            }

            // A LAN-IP invite on a loopback-only listener can never be redeemed: the phone would
            // dial a port that is not listening. Refuse to mint a QR that looks valid but is
            // guaranteed to fail. Hostnames are allowed because they may be reverse proxied.
            if (runtime.IsLoopbackOnly
                && Uri.TryCreate(preferredBase, UriKind.Absolute, out var baseUri)
                && IPAddress.TryParse(baseUri.Host.Trim('[', ']'), out var baseAddress)
                && !IPAddress.IsLoopback(baseAddress))
            {
                return Results.Json(new
                {
                    error = "This server is only listening on this computer. Turn on Wi-Fi access (or start it with --host 0.0.0.0) before creating a pairing code for a local network address.",
                    code = "REMOTE_LISTENER_LOOPBACK_ONLY",
                }, statusCode: StatusCodes.Status409Conflict);
            }

            var invite = store.CreatePairingInvite(preferredBase);
            return Results.Json(new
            {
                code = invite.Code,
                baseUrl = invite.BaseUrl,
                webPairUrl = invite.WebPairUrl,
                deepLink = invite.DeepLink,
                qrSvg = invite.QrSvg,
                expiresAtMs = invite.ExpiresAtMs,
            });
        });

        app.MapPost("/api/remote.token.show", (RemoteAccessStore store) =>
        {
            store.ReloadFromDisk();
            return Results.Json(new { token = store.HostToken });
        });

        app.MapPost("/api/remote.token.rotate", (HttpContext http, UiAccessGate gate, RemoteAccessStore store) =>
        {
            var fresh = store.RotateHostToken();
            gate.IssueCookie(http, fresh);
            return Results.Json(new
            {
                ok = true,
                token = fresh,
                hostTokenPreview = MaskToken(fresh),
            });
        });

        app.MapPost("/api/remote.devices.approve", async (HttpContext http, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CodeRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Code))
                return Results.BadRequest(new { error = "code is required." });

            var (ok, device, approveErr) = store.ApproveDevice(body.Code);
            return ok
                ? Results.Json(new { ok = true, device })
                : Results.BadRequest(new { ok = false, error = approveErr });
        });

        app.MapPost("/api/remote.devices.deny", async (HttpContext http, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CodeRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Code))
                return Results.BadRequest(new { error = "code is required." });
            return Results.Json(new { ok = store.DenyDevice(body.Code) });
        });

        app.MapPost("/api/remote.devices.revoke", async (HttpContext http, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<IdRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "id is required." });
            return Results.Json(new { ok = store.RevokeDevice(body.Id) });
        });

        app.MapPost("/api/remote.relay.login", async (
            HttpContext http,
            RemoteAccessStore store,
            IHttpClientFactory httpFactory) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<RelayLoginRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.RelayUrl) ||
                string.IsNullOrWhiteSpace(body.Email) || string.IsNullOrWhiteSpace(body.Password))
            {
                return Results.BadRequest(new { error = "relayUrl, email, and password are required." });
            }

            var cleanRelay = body.RelayUrl.Trim().TrimEnd('/');
            var endpoint = string.Equals(body.Mode, "register", StringComparison.OrdinalIgnoreCase)
                ? $"{cleanRelay}/relay/v1/auth/register"
                : $"{cleanRelay}/relay/v1/auth/login";

            try
            {
                using var client = httpFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(15);
                using var res = await client.PostAsJsonAsync(endpoint, new
                {
                    email = body.Email.Trim(),
                    password = body.Password,
                    displayName = body.DisplayName,
                }, http.RequestAborted);

                var raw = await res.Content.ReadAsStringAsync(http.RequestAborted);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw);
                if (!res.IsSuccessStatusCode)
                {
                    var errMsg = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : $"Relay returned {(int)res.StatusCode}";
                    return Results.BadRequest(new { ok = false, error = errMsg });
                }

                var token = doc.RootElement.GetProperty("token").GetString()!;
                var email = doc.RootElement.GetProperty("account").GetProperty("email").GetString() ?? body.Email.Trim();

                store.SetRelayConfig(new RelayConnectionConfig(
                    RelayUrl: cleanRelay,
                    AccountToken: token,
                    AccountLabel: email,
                    Enabled: true,
                    LinkedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

                return Results.Json(new
                {
                    ok = true,
                    relayUrl = cleanRelay,
                    accountLabel = email,
                    accountToken = token,
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { ok = false, error = $"Could not reach relay: {ex.Message}" });
            }
        });

        app.MapPost("/api/remote.relay.configure", async (HttpContext http, RemoteAccessStore store) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<RelayConfigureRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "Body is required." });

            if (body.Disconnect == true)
            {
                store.SetRelayConfig(null);
                return Results.Json(new { ok = true });
            }

            var current = store.Relay;
            if (!string.IsNullOrWhiteSpace(body.RelayUrl) && !string.IsNullOrWhiteSpace(body.AccountToken))
            {
                store.SetRelayConfig(new RelayConnectionConfig(
                    RelayUrl: body.RelayUrl.Trim().TrimEnd('/'),
                    AccountToken: body.AccountToken.Trim(),
                    AccountLabel: body.AccountLabel ?? current?.AccountLabel ?? "linked",
                    Enabled: body.Enabled ?? true,
                    LinkedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            }
            else if (current is not null && body.Enabled.HasValue)
            {
                store.SetRelayConfig(current with { Enabled = body.Enabled.Value });
            }
            return Results.Json(new { ok = true });
        });

        // ---- Server Domain, HTTPS Tunnel & Self-Hosted Relay Daemon Setup ----

        app.MapGet("/api/domain.status", (DomainAndTunnelManager domainMgr, UiHostRuntimeInfo runtime) =>
        {
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            return Results.Json(domainMgr.GetStatus(port));
        });

        app.MapPost("/api/domain.cloudflared.install", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = await domainMgr.InstallCloudflaredAsync(port, http.RequestAborted);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapPost("/api/domain.cloudflare.start", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CloudflareStartRequest>(http);
            if (error is not null) return error;
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = await domainMgr.ConfigureAndStartCloudflareAsync(
                body?.CloudflareMode ?? "token",
                body?.PublicUrl,
                body?.TunnelToken,
                port,
                http.RequestAborted);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapPost("/api/domain.cloudflare.stop", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            CloudflareStopRequest? body = null;
            if (http.Request.ContentLength is > 0)
            {
                var (parsed, _) = await ApiHelpers.ReadJsonAsync<CloudflareStopRequest>(http);
                body = parsed;
            }
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = domainMgr.StopOrUninstallTunnel(body?.ClearConfig == true, port);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapPost("/api/domain.caddy.configure", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CaddyConfigureRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Domain))
                return Results.BadRequest(new { error = "domain is required." });

            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = domainMgr.ConfigureCaddyDomain(
                body.Domain,
                body.Email,
                body.StartManagedCaddy == true,
                port);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapPost("/api/domain.tailscale", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<TailscaleDomainRequest>(http);
            if (error is not null) return error;
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = string.Equals(body?.Action, "disable", StringComparison.OrdinalIgnoreCase)
                ? domainMgr.DisableTailscaleDomain(port)
                : domainMgr.ConfigureTailscaleDomain(body?.Funnel == true, port);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapPost("/api/domain.custom.save", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CustomDomainRequest>(http);
            if (error is not null) return error;
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = domainMgr.SaveCustomDomain(body?.PublicUrl ?? "", port);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapPost("/api/domain.verify", async (
            HttpContext http,
            RemoteAccessStore store,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var port = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var (ok, message, status) = await domainMgr.VerifyDomainAsync(store.EnvironmentId, port, http.RequestAborted);
            return Results.Json(new { ok, message, domain = status });
        });

        app.MapGet("/api/domain.logs", (int? lines, DomainAndTunnelManager domainMgr) =>
            Results.Json(new { output = domainMgr.ReadTunnelLogs(lines ?? 120) }));

        app.MapPost("/api/domain.relay.daemon", async (
            HttpContext http,
            DomainAndTunnelManager domainMgr,
            UiHostRuntimeInfo runtime) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<RelayDaemonRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Action))
                return Results.BadRequest(new { error = "action is required." });

            var localPort = runtime.BoundPort > 0 ? runtime.BoundPort : 5080;
            var relayPort = body.Port is > 0 and < 65536 ? body.Port.Value : 5090;
            var (ok, message, status) = domainMgr.ControlRelayDaemon(body.Action, relayPort, localPort);
            return Results.Json(new { ok, message, domain = status });
        });
    }

    private static string MaskToken(string token) =>
        string.IsNullOrEmpty(token) || token.Length <= 8
            ? "••••••••"
            : $"{token[..4]}••••{token[^4..]}";

    private sealed record UnlockRequest(string? Token, string? PairingCode, string? DeviceName, string? Platform);
    private sealed record DeviceApprovalStartRequest(string? DeviceName, string? Platform);
    private sealed record DeviceApprovalPollRequest(string? RequestId, string? PollSecret);
    private sealed record RemoteSettingsUpdateRequest(string? MachineName, bool? RequireApproval);
    private sealed record RemotePairCreateRequest(string? BaseUrl);
    private sealed record CodeRequest(string? Code);
    private sealed record IdRequest(string? Id);
    private sealed record RelayLoginRequest(string? RelayUrl, string? Email, string? Password, string? Mode, string? DisplayName);
    private sealed record RelayConfigureRequest(string? RelayUrl, string? AccountToken, string? AccountLabel, bool? Enabled, bool? Disconnect);
    private sealed record CloudflareStartRequest(string? CloudflareMode, string? PublicUrl, string? TunnelToken);
    private sealed record CloudflareStopRequest(bool? ClearConfig);
    private sealed record CaddyConfigureRequest(string? Domain, string? Email, bool? StartManagedCaddy);
    private sealed record TailscaleDomainRequest(string? Action, bool? Funnel);
    private sealed record CustomDomainRequest(string? PublicUrl);
    private sealed record RelayDaemonRequest(string? Action, int? Port);
}
