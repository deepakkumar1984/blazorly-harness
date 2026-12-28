using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Api;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Services;
using Microsoft.Extensions.FileProviders;

namespace Blazorly.Harness;

/// <summary>The UI host, callable from the product launcher (`blazorly serve`) and the
/// standalone web project alike. Binds http://localhost:5080 unless ASPNETCORE_URLS
/// says otherwise; an explicit --port/--host always overrides both. --no-open suppresses
/// the welcome browser tab. --host 0.0.0.0 listens on all interfaces — the console has
/// no login, so that bind prints a warning and should sit behind auth or a firewall.</summary>
public static class UiHost
{
    public static async Task<int> RunAsync(string[] args)
    {
        var uiArgs = UiArgs.Parse(args);
        if (uiArgs.WantsVersion)
        {
            Console.WriteLine(UiVersion.Text);
            return 0;
        }

        // GUI launchers (e.g. macOS .app bundles) and background daemons often inherit a minimal
        // PATH that hides npm, node, dotnet, Homebrew, nvm, etc. Hydrate once from the login shell.
        HostPathEnvironment.HydrateProcessPath();

        var remoteStore = new RemoteAccessStore();
        var gate = new UiAccessGate(uiArgs.Token, remoteStore);
        var app = await BuildAppAsync(args, uiArgs, gate, remoteStore);

        var url = $"{uiArgs.OpenUrl}?token={Uri.EscapeDataString(gate.Token)}";
        Console.WriteLine($"blazorly {UiVersion.Text} — UI at {url} (Ctrl+C to stop)");
        Console.WriteLine(gate.Pinned
            ? "blazorly access token: pinned via --token"
            : "blazorly access token: persistent (~/.blazorly/remote.json · run `blazorly pair` for QR pairing)");
        if (!uiArgs.IsLoopbackOnly)
        {
            Console.Error.WriteLine(
                $"blazorly: WARNING — UI bound to {uiArgs.ListenUrl}, reachable beyond this machine. "
                + "The console has no login: anyone who can reach it can run shells and read your API keys. "
                + "Prefer localhost behind an SSH tunnel (ssh -L 5080:localhost:5080 <host>), a reverse proxy "
                + "with auth, or at minimum a firewall rule on the port.");
        }
        if (!uiArgs.NoOpen)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(600);
                OpenBrowser(url);
            });
        }

        try
        {
            await app.RunAsync();
        }
        catch (IOException ex) when (ex.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
        {
            // a busy port is a user-facing condition, not a crash: say what to do, exit cleanly
            Console.Error.WriteLine(
                $"blazorly: port {uiArgs.Port} is already in use — another blazorly, or another app?\n" +
                $"  stop it (macOS/Linux: lsof -ti :{uiArgs.Port} | xargs kill; Windows: netstat -ano | findstr :{uiArgs.Port})\n" +
                $"  or start elsewhere: blazorly --port {uiArgs.Port + 1}");
            return 1;
        }
        return 0;
    }

    internal static async Task<WebApplication> BuildAppAsync(
        string[] args,
        UiArgs uiArgs,
        UiAccessGate gate,
        RemoteAccessStore? explicitRemoteStore = null,
        bool enableAutoUpdateCheck = true,
        bool preloadSessions = true)
    {
        var builder = WebApplication.CreateBuilder(args);

        // Published binaries have no launchSettings.json: bind :5080 explicitly unless
        // the environment (ASPNETCORE_URLS / --urls) already chose something. An explicit
        // --port/-p or --host/-h always wins — `dotnet run` injects ASPNETCORE_URLS from
        // launchSettings, which would otherwise silently bury the flags.
        if (uiArgs.PortExplicit || uiArgs.HostExplicit
            || (Environment.GetEnvironmentVariable("ASPNETCORE_URLS") is not { Length: > 0 }
                && args.All(a => !a.StartsWith("--urls", StringComparison.Ordinal))))
        {
            builder.WebHost.UseUrls(uiArgs.ListenUrl);
        }

        // The packaged product talks to humans on stdout, not through ASP.NET's info
        // chatter (DataProtection keys, hosting lifetime). Dev runs keep full logs.
        // Hosting errors are handled locally (see the bind-failure catch in RunAsync).
        if (Assembly.GetEntryAssembly()?.GetName().Name != "Blazorly.Harness")
        {
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.Critical);
        }

        builder.Services.Configure<HostOptions>(options =>
        {
            // Keep Ctrl+C / SIGTERM shutdown snappy even if a browser tab, WebSocket,
            // or slow HTTP request is still connected (the default is 30 seconds).
            options.ShutdownTimeout = TimeSpan.FromSeconds(5);
        });

        builder.Services.AddHttpClient();

        builder.Services.AddSingleton(gate);
        builder.Services.AddSingleton<HarnessBootstrapper>();
        builder.Services.AddSingleton(sp =>
        {
            var harness = sp.GetRequiredService<HarnessBootstrapper>();
            var store = explicitRemoteStore ?? new RemoteAccessStore(harness.DataDirectory);
            gate.AttachStore(store);
            return store;
        });
        builder.Services.AddSingleton(sp =>
        {
            var harness = sp.GetRequiredService<HarnessBootstrapper>();
            return new ServiceDaemonManager(harness.DataDirectory);
        });
        builder.Services.AddSingleton(sp =>
        {
            var harness = sp.GetRequiredService<HarnessBootstrapper>();
            return new HostServicesManager(harness.DataDirectory);
        });
        builder.Services.AddSingleton(sp =>
        {
            var harness = sp.GetRequiredService<HarnessBootstrapper>();
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            return new DomainAndTunnelManager(httpFactory, harness.DataDirectory);
        });
        builder.Services.AddSingleton<RelayTunnelClient>();
        builder.Services.AddSingleton<UiEventBroker>();
        builder.Services.AddSingleton<UiInteractions>();
        builder.Services.AddSingleton<SessionFacade>();
        builder.Services.AddSingleton(sp =>
        {
            var harness = sp.GetRequiredService<HarnessBootstrapper>();
            return new ConversationAssembler(harness.Tools, harness.Meter, harness.Sessions, harness.Agents);
        });
        builder.Services.AddSingleton<SessionSnapshotCache>();
        builder.Services.AddSingleton<ReceiptVerifier>();
        builder.Services.AddSingleton<CheckpointService>();
        builder.Services.AddSingleton<PlaybookService>();
        builder.Services.AddSingleton<PortfolioService>();
        builder.Services.AddSingleton<RunSupervisor>();
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddSingleton<AppRestartService>();
        builder.Services.AddSingleton<WorkspaceDeletionService>();
        builder.Services.AddSingleton<CodeGraphExplorerService>();
        builder.Services.AddSingleton<UiHostRuntimeInfo>();

        var app = builder.Build();

        // Boot the harness composition before serving anything.
        var bootstrapper = app.Services.GetRequiredService<HarnessBootstrapper>();
        bootstrapper.PreloadSessionsOnStart = preloadSessions;
        await bootstrapper.StartAsync(default);
        _ = app.Services.GetRequiredService<RemoteAccessStore>(); // ensure attached to gate
        var interactions = app.Services.GetRequiredService<UiInteractions>();
        interactions.Mount(bootstrapper);
        var runSupervisor = app.Services.GetRequiredService<RunSupervisor>();
        var relayTunnel = app.Services.GetRequiredService<RelayTunnelClient>();
        var runtimeInfo = app.Services.GetRequiredService<UiHostRuntimeInfo>();
        var eventBroker = app.Services.GetRequiredService<UiEventBroker>();
        var updateService = app.Services.GetRequiredService<UpdateService>();
        var checkpointService = app.Services.GetRequiredService<CheckpointService>();

        // Checkpoints at turn boundaries: before the first step (awaited, so no tool can race
        // the snapshot) and after the turn-end event lands. Snapshot failures are advisory and
        // never block the agent.
        bootstrapper.Context.Events.OnWaterfall<PreStepEvent, List<Message>, PreStepDecision>(
            "agent/pre-step", async (payload, value, next, ct) =>
            {
                if (payload.Step == 1)
                {
                    try
                    {
                        await checkpointService.SnapshotAsync(
                            payload.Agent.Session, "before-turn", $"Before turn {payload.Turn}", payload.Turn, ct: ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        app.Logger.LogWarning(ex, "Could not create a before-turn checkpoint");
                    }
                }
                return await next(value);
            });
        bootstrapper.Context.Events.On<SessionEventNotification>("session/event", (notification, _ct) =>
        {
            if (notification.Event.Type == SessionEventTypes.TurnEnd)
            {
                var session = notification.Session;
                var turn = SessionEventRead.TurnOf(notification.Event);
                var anchor = notification.Event.Seq;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await checkpointService.SnapshotAsync(
                            session, "after-turn", $"After turn {turn}", turn, anchor);
                    }
                    catch (Exception ex)
                    {
                        app.Logger.LogWarning(ex, "Could not create an after-turn checkpoint");
                    }
                });
            }
            return Task.CompletedTask;
        });

        // Child agents log to their own sessions but are not attached to the UI broker. Forward
        // their turn/tool activity to the parent session's stream so the parent's agents rail
        // refreshes live while a background child runs or a failed child is restarted manually
        // from its own chat. Chunks are skipped to avoid a refresh per streamed token.
        bootstrapper.Context.Events.On<SessionEventNotification>("session/event", (notification, ct) =>
        {
            var child = notification.Session;
            if (child.Header.ParentSession is not { Length: > 0 } parentId) return Task.CompletedTask;
            var type = notification.Event.Type;
            if (type is not (SessionEventTypes.TurnStart or SessionEventTypes.TurnEnd
                or SessionEventTypes.StepStart or SessionEventTypes.StepEnd
                or SessionEventTypes.ToolCall or SessionEventTypes.ToolResult
                or SessionEventTypes.AssistantMessage or SessionEventTypes.UserMessage))
                return Task.CompletedTask;
            _ = eventBroker.PublishAsync(new UiEventBroker.Frame(parentId, new SessionEvent
            {
                Type = "ui/subagent-activity",
                Seq = -1,
                Time = notification.Event.Time,
                Data = JsonSerializer.SerializeToElement(new
                {
                    childSessionId = child.Id,
                    eventType = type,
                }),
            }));
            return Task.CompletedTask;
        });

        // Broadcast update-status transitions so desktop/browser clients show update notifications live.
        Action onUpdateChanged = () =>
        {
            _ = eventBroker.PublishAsync(new UiEventBroker.Frame("", new SessionEvent
            {
                Type = "ui/update-status",
                Seq = -1,
                Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Data = JsonSerializer.SerializeToElement(new
                {
                    state = updateService.Current.ToString().ToLowerInvariant(),
                    latestVersion = updateService.LatestVersion,
                }),
            }));
        };
        updateService.Changed += onUpdateChanged;

        // Begin winding down active agents, parked interactions, and child processes as soon as
        // Ctrl+C / SIGTERM fires rather than waiting until after Kestrel finishes draining.
        app.Lifetime.ApplicationStopping.Register(() =>
        {
            updateService.Changed -= onUpdateChanged;
            interactions.CancelAll();
            bootstrapper.CancelAllAgents();
            runSupervisor.StopAll();
        });

        // Resolve built React SPA (`Blazorly.Harness.App/dist` staged under `wwwroot/app`).
        // Bare API-only test hosts without a built SPA still serve `/api/*` normally.
        var reactAppRoot = ResolveReactAppRoot(app.Environment.WebRootPath, app.Environment.ContentRootPath);
        var servingReact = reactAppRoot is not null;
        runtimeInfo.Configure(servingReact ? "react" : "api-only", reactAppRoot, uiArgs.ListenUrl, uiArgs.IsLoopbackOnly, uiArgs.Port);

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var boundPort = uiArgs.Port;
            var firstUrl = app.Urls.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(firstUrl) && Uri.TryCreate(firstUrl, UriKind.Absolute, out var parsedUri) && parsedUri.Port > 0)
                boundPort = parsedUri.Port;
            runtimeInfo.SetBoundPort(boundPort);
            relayTunnel.Start(boundPort, app.Lifetime.ApplicationStopping);
            if (enableAutoUpdateCheck)
                updateService.StartBackgroundChecks(app.Lifetime.ApplicationStopping);
        });

        app.UseWebSockets();

        // Cross-origin Bearer API support for Desktop, Mobile (Expo), and multi-host Web clients.
        // Credentials (cookies) are intentionally NOT allowed cross-origin so ambient browser
        // cookies cannot be abused across origins; remote clients present `Authorization: Bearer`.
        app.Use(async (context, next) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            if (!string.IsNullOrEmpty(origin))
            {
                context.Response.Headers["Access-Control-Allow-Origin"] = origin;
                context.Response.Headers["Vary"] = "Origin";
                context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE, OPTIONS";
                context.Response.Headers["Access-Control-Allow-Headers"] = "Authorization, Content-Type, Accept, X-Requested-With";
            }
            if (HttpMethods.IsOptions(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
            await next();
        });

        // Token gate ahead of API and protected routes: loopback passes; network callers present
        // the persistent host token or a revocable paired-device token. Public `/api/auth.*` and
        // the static React SPA shell pass through so unauthenticated mobile/desktop browsers get
        // the interactive Pair / Sign-In UI instead of a dead-end error page.
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            var isPublicAuthApi = path.StartsWith("/api/auth.", StringComparison.OrdinalIgnoreCase);

            if (gate.TryMatchPresentedToken(context, out var matchedToken))
            {
                if (context.Request.Query.ContainsKey(UiAccessGate.QueryParameter))
                    gate.IssueCookie(context, matchedToken);
                await next();
                return;
            }

            if (isPublicAuthApi)
            {
                await next();
                return;
            }

            var isApiRequest = path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                || path.Equals("/api", StringComparison.OrdinalIgnoreCase);

            if (isApiRequest)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "Authentication required.",
                    code = "AUTH_REQUIRED",
                });
                return;
            }

            if (servingReact)
            {
                await next();
                return;
            }

            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(UiAccessGate.LockedPage);
        });

        // Static assets: React SPA serves its own hashed bundle from `reactAppRoot` (with long
        // immutable cache headers for content-hashed `/assets/*` and `/fonts/*` and `no-cache`
        // for everything else).
        if (servingReact)
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(reactAppRoot!),
                OnPrepareResponse = ctx =>
                {
                    var reqPath = ctx.Context.Request.Path.Value ?? "";
                    var immutable = reqPath.StartsWith("/assets/", StringComparison.Ordinal)
                        || reqPath.StartsWith("/fonts/", StringComparison.Ordinal);
                    ctx.Context.Response.Headers.CacheControl = immutable
                        ? "public, max-age=31536000, immutable"
                        : "no-cache";
                },
            });
        }

        // ---- Modular REST API surface ----
        app.MapSessionEndpoints();
        app.MapReceiptEndpoints();
        app.MapCheckpointEndpoints();
        app.MapPlaybookEndpoints();
        app.MapMissionEndpoints();
        app.MapPortfolioEndpoints();
        app.MapWorkspaceEndpoints();
        app.MapWorkspaceFilesEndpoints();
        app.MapGitEndpoints();
        app.MapSettingsEndpoints();
        app.MapRunAndTerminalEndpoints();
        app.MapSystemEndpoints();
        app.MapRemoteAndAuthEndpoints();
        app.MapServicesEndpoints();
        app.MapCodeGraphEndpoints();
        app.MapMcpEndpoints();

        // ---- Live WebSocket event stream ----
        app.MapGet("/api/events", async (HttpContext http, UiEventBroker brokerRef, SessionFacade facade, IHostApplicationLifetime lifetime) =>
        {
            if (!http.WebSockets.IsWebSocketRequest) return Results.BadRequest(new { error = "websocket required" });
            if (lifetime.ApplicationStopping.IsCancellationRequested) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            var sessionId = http.Request.Query["sessionId"].ToString();
            var replay = !string.Equals(http.Request.Query["replay"].ToString(), "false", StringComparison.OrdinalIgnoreCase);
            var hasAfterSeq = int.TryParse(http.Request.Query["afterSeq"].ToString(), out var afterSeq);
            using var socket = await http.WebSockets.AcceptWebSocketAsync();
            // Link ApplicationStopping with RequestAborted so Ctrl+C / SIGTERM closes open
            // WebSockets immediately instead of holding Kestrel until HostOptions.ShutdownTimeout.
            using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
            var ct = shutdownCts.Token;
            if (!string.IsNullOrEmpty(sessionId))
            {
                // Opening a session over the API keeps it live for event replay.
                try { await facade.OpenSessionAsync(sessionId); } catch { /* unknown session streams anyway */ }
            }
            var queue = Channel.CreateUnbounded<UiEventBroker.Frame>();
            using var subscription = brokerRef.Subscribe(frame =>
            {
                if (string.IsNullOrEmpty(sessionId) || frame.SessionId == sessionId) queue.Writer.TryWrite(frame);
                return Task.CompletedTask;
            });

            // Observe incoming frames so a client Close frame releases this handler immediately
            // rather than keeping the connection open until the next outbound event.
            var receiveTask = Task.Run(async () =>
            {
                var buffer = new byte[256];
                try
                {
                    while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                    {
                        var result = await socket.ReceiveAsync(buffer, ct);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            shutdownCts.Cancel();
                            break;
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (WebSocketException)
                {
                    shutdownCts.Cancel();
                }
            }, CancellationToken.None);

            try
            {
                var replayedUpTo = hasAfterSeq ? afterSeq : -1;
                if (!string.IsNullOrEmpty(sessionId) && replay)
                {
                    var session = facade.Harness.Sessions.Get(sessionId);
                    if (session is not null)
                    {
                        foreach (var e in session.Events)
                        {
                            if (hasAfterSeq && e.Seq <= afterSeq) continue;
                            await SendEvent(socket, sessionId, e, ct);
                            if (e.Seq > replayedUpTo) replayedUpTo = e.Seq;
                        }
                    }
                }
                while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var frame = await queue.Reader.ReadAsync(ct);
                    // Avoid duplicating events already emitted during replay (single-session stream only;
                    // ui/* events carry Seq = -1 and always pass).
                    if (!string.IsNullOrEmpty(sessionId) && replay && frame.Event.Seq >= 0 && frame.Event.Seq <= replayedUpTo) continue;
                    await SendEvent(socket, frame.SessionId, frame.Event, ct);
                    if (!string.IsNullOrEmpty(sessionId) && frame.Event.Seq > replayedUpTo) replayedUpTo = frame.Event.Seq;
                }
            }
            catch (OperationCanceledException)
            {
                // client disconnected or server shutting down
            }
            catch (WebSocketException)
            {
                // client disconnected
            }
            finally
            {
                shutdownCts.Cancel();
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    try
                    {
                        using var closeTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                        var stopping = lifetime.ApplicationStopping.IsCancellationRequested;
                        await socket.CloseOutputAsync(
                            stopping ? WebSocketCloseStatus.EndpointUnavailable : WebSocketCloseStatus.NormalClosure,
                            stopping ? "Server shutting down" : "Closing",
                            closeTimeout.Token);
                    }
                    catch
                    {
                        // best-effort close frame on teardown
                    }
                }
                try { await receiveTask.WaitAsync(TimeSpan.FromMilliseconds(250)); }
                catch { /* socket disposal aborts any pending receive */ }
            }
            return Results.Empty;
        });

        // Unknown /api/* routes return JSON 404 instead of falling through to SPA HTML.
        app.Map("/api/{**unmatched}", () => Results.NotFound(new { error = "unknown API endpoint" }))
            .WithOrder(int.MaxValue);

        if (servingReact)
        {
            var indexPath = Path.Combine(reactAppRoot!, "index.html");
            app.MapFallback("{*path:nonfile}", async (HttpContext http) =>
            {
                var p = http.Request.Path.Value ?? "";
                if (p.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                    || p.Equals("/api", StringComparison.OrdinalIgnoreCase)
                    || p.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
                    || p.StartsWith("/fonts/", StringComparison.OrdinalIgnoreCase))
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                http.Response.Headers.CacheControl = "no-cache";
                http.Response.ContentType = "text/html; charset=utf-8";
                await http.Response.SendFileAsync(indexPath, http.RequestAborted);
            });
        }
        else
        {
            app.MapFallback("{*path:nonfile}", async (HttpContext http) =>
            {
                http.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                http.Response.ContentType = "text/html; charset=utf-8";
                await http.Response.WriteAsync(
                    "<!doctype html><meta charset=utf-8><title>Blazorly Harness</title>"
                    + "<body style=\"font-family:system-ui,sans-serif;max-width:40rem;margin:4rem auto;padding:0 1.5rem\">"
                    + "<h1>UI bundle not found</h1>"
                    + "<p>The API server is running, but the frontend app bundle (<code>Blazorly.Harness.App/dist</code>) has not been built.</p>"
                    + "<pre style=\"background:#f4f4f5;padding:1rem;border-radius:8px\">cd src/Blazorly.Harness.App &amp;&amp; npm install &amp;&amp; npm run build</pre>"
                    + "</body>",
                    http.RequestAborted);
            });
        }

        return app;
    }

    /// <summary>Locate the built React SPA directory (`index.html`). Resolution order:
    /// 1) `BLAZORLY_APP_DIST` env var override,
    /// 2) `wwwroot/app` beside the running binary (published archives and build outputs),
    /// 3) `WebRootPath/app`,
    /// 4) sibling repo `src/Blazorly.Harness.App/dist` for local `dotnet run`.</summary>
    internal static string? ResolveReactAppRoot(string? webRootPath, string? contentRootPath)
    {
        static string? Valid(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            var full = Path.GetFullPath(dir);
            return File.Exists(Path.Combine(full, "index.html")) ? full : null;
        }

        if (Valid(Environment.GetEnvironmentVariable("BLAZORLY_APP_DIST")) is { } envDist) return envDist;
        if (Valid(Path.Combine(AppContext.BaseDirectory, "wwwroot", "app")) is { } baseDist) return baseDist;
        if (!string.IsNullOrWhiteSpace(webRootPath) && Valid(Path.Combine(webRootPath, "app")) is { } webDist) return webDist;

        foreach (var start in new[] { contentRootPath, AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            var dir = new DirectoryInfo(Path.GetFullPath(start));
            for (var depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
            {
                if (Valid(Path.Combine(dir.FullName, "src", "Blazorly.Harness.App", "dist")) is { } repoDist) return repoDist;
                if (Valid(Path.Combine(dir.FullName, "Blazorly.Harness.App", "dist")) is { } siblingDist) return siblingDist;
            }
        }
        return null;
    }

    private static async Task SendEvent(WebSocket socket, string sessionId, SessionEvent e, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            type = "session/event",
            sessionId,
            @event = new { e.Type, e.Seq, e.Time, data = e.Data },
        });
        await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(payload)),
            WebSocketMessageType.Text, true, ct);
    }

    private static void OpenBrowser(string url)
    {
        // best-effort welcome tab; failures (headless hosts, missing xdg-open) are silent
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c start {url}") { CreateNoWindow = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", url);
            else
                Process.Start("xdg-open", url);
        }
        catch
        {
            // no opener on PATH — the URL is printed anyway
        }
    }
}

public sealed class UiHostRuntimeInfo
{
    public string UiMode { get; private set; } = "react";
    public string? ReactAppRoot { get; private set; }
    public string ListenUrl { get; private set; } = "http://localhost:5080";
    public bool IsLoopbackOnly { get; private set; } = true;
    public int BoundPort { get; private set; } = 5080;

    internal void Configure(string uiMode, string? reactAppRoot, string listenUrl, bool isLoopbackOnly, int port)
    {
        UiMode = uiMode;
        ReactAppRoot = reactAppRoot;
        ListenUrl = listenUrl;
        IsLoopbackOnly = isLoopbackOnly;
        BoundPort = port;
    }

    internal void SetBoundPort(int port)
    {
        if (port > 0) BoundPort = port;
    }
}

public sealed record PromptRequest(string? SessionId, string? Content, string? Mode, string[]? AttachmentIds);
public sealed record ForkRequest(string? SessionId, int? AtSeq);
public sealed record DocsRequest(string? SessionId, int? Depth, bool? Force);
public sealed record AnswerRequest(string? Id, string? Answer);
public sealed record WorkspaceRequest(string? Id, string? Name, string? Root);
public sealed record ArchiveRequest(string? SessionId, bool Archived);
public sealed record CredentialRequest(string? Name, string? Value);
public sealed record DiscoverRequest(string? Provider, string? BaseUrl = null, string? ApiKey = null);
