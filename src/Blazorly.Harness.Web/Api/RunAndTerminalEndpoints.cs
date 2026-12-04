using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Api;

internal static class RunAndTerminalEndpoints
{
    public static void MapRunAndTerminalEndpoints(this WebApplication app)
    {
        // ---- Project Run Supervisor ----

        app.MapGet("/api/run.commands", (string? workspaceId, string? root, SessionFacade facade) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            try
            {
                var commands = ProjectCommandDiscovery.Discover(resolvedRoot!);
                return Results.Json(new
                {
                    root = resolvedRoot,
                    commands = commands.Select(c => new { c.Id, c.Label, c.Detail, c.Group, c.CommandLine, c.WorkingDirectory }),
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/run.list", (string? workspaceId, string? root, SessionFacade facade, RunSupervisor runs) =>
        {
            var (resolvedRoot, _, error) = ApiHelpers.ResolveWorkspaceRoot(facade, workspaceId, root);
            if (error is not null) return error;
            return Results.Json(new { runs = runs.ForRoot(resolvedRoot!) });
        });

        app.MapGet("/api/run.get", (string id, RunSupervisor runs) =>
        {
            if (string.IsNullOrWhiteSpace(id)) return Results.BadRequest(new { error = "id is required" });
            var snapshot = runs.Get(id.Trim());
            return snapshot is null
                ? Results.NotFound(new { error = $"run '{id}' was not found" })
                : Results.Json(snapshot);
        });

        app.MapPost("/api/run.start", async (HttpContext http, SessionFacade facade, RunSupervisor runs) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<StartRunRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.CommandId))
                return Results.BadRequest(new { error = "commandId is required" });
            var (resolvedRoot, _, rootError) = ApiHelpers.ResolveWorkspaceRoot(facade, body.WorkspaceId, body.Root);
            if (rootError is not null) return rootError;
            try
            {
                // Fresh discovery ensures the browser can only start a recognized project command by ID.
                var command = ProjectCommandDiscovery.Find(resolvedRoot!, body.CommandId.Trim())
                    ?? throw new InvalidOperationException("That command is no longer in the workspace. Refresh the Run menu.");
                var started = runs.Start(command);
                return Results.Json(started);
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/run.stop", async (HttpContext http, RunSupervisor runs) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<StopRunRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "id is required" });
            try
            {
                runs.Stop(body.Id.Trim());
                return Results.Json(new { ok = true, run = runs.Get(body.Id.Trim()) });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        // ---- Interactive Session Terminal ----

        app.MapGet("/api/terminal.status", async (string sessionId, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                facade.EnsureAgent(session);
                var terminalId = facade.UiTerminalId(sessionId);
                var running = terminalId is not null && facade.UiTerminalRunning(sessionId, terminalId);
                return Results.Json(new
                {
                    supported = !OperatingSystem.IsWindows(),
                    enabled = facade.Terminals is not null,
                    terminalId,
                    running,
                });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/terminal.open", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<TerminalSessionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            if (OperatingSystem.IsWindows())
                return Results.BadRequest(new { error = "The interactive terminal is not available on Windows yet. Use Run to start project commands." });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                facade.EnsureAgent(session);
                var terminalId = facade.UiTerminalOpen(body.SessionId);
                var output = ClampTerminalOutput(facade.UiTerminalRead(body.SessionId, terminalId));
                var running = facade.UiTerminalRunning(body.SessionId, terminalId);
                return Results.Json(new { terminalId, running, output });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/terminal.send", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<TerminalSendRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId) || body.Text is null)
                return Results.BadRequest(new { error = "sessionId and text are required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                facade.EnsureAgent(session);
                var terminalId = string.IsNullOrWhiteSpace(body.TerminalId)
                    ? facade.UiTerminalId(body.SessionId) ?? facade.UiTerminalOpen(body.SessionId)
                    : body.TerminalId.Trim();
                await facade.UiTerminalSendAsync(body.SessionId, terminalId, body.Text);
                var output = ClampTerminalOutput(facade.UiTerminalRead(body.SessionId, terminalId));
                var running = facade.UiTerminalRunning(body.SessionId, terminalId);
                return Results.Json(new { terminalId, running, output });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapGet("/api/terminal.read", async (string sessionId, string? terminalId, SessionFacade facade) =>
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(sessionId);
                facade.EnsureAgent(session);
                var resolvedId = string.IsNullOrWhiteSpace(terminalId) ? facade.UiTerminalId(sessionId) : terminalId.Trim();
                if (resolvedId is null)
                    return Results.Json(new { terminalId = (string?)null, running = false, output = "" });
                var running = facade.UiTerminalRunning(sessionId, resolvedId);
                var output = ClampTerminalOutput(facade.UiTerminalRead(sessionId, resolvedId));
                return Results.Json(new { terminalId = resolvedId, running, output });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/terminal.signal", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<TerminalSignalRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                facade.EnsureAgent(session);
                var terminalId = string.IsNullOrWhiteSpace(body.TerminalId) ? facade.UiTerminalId(body.SessionId) : body.TerminalId.Trim();
                if (terminalId is null) return Results.NotFound(new { error = "no active terminal for this session" });
                facade.UiTerminalSignal(body.SessionId, terminalId, string.IsNullOrWhiteSpace(body.Signal) ? "SIGINT" : body.Signal.Trim());
                return Results.Json(new { ok = true, terminalId });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/terminal.clear", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<TerminalSessionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                facade.EnsureAgent(session);
                var terminalId = string.IsNullOrWhiteSpace(body.TerminalId) ? facade.UiTerminalId(body.SessionId) : body.TerminalId.Trim();
                if (terminalId is not null) facade.UiTerminalClear(body.SessionId, terminalId);
                return Results.Json(new { ok = true, terminalId });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });

        app.MapPost("/api/terminal.close", async (HttpContext http, SessionFacade facade) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<TerminalSessionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.SessionId))
                return Results.BadRequest(new { error = "sessionId is required" });
            try
            {
                var session = await facade.OpenSessionAsync(body.SessionId);
                facade.EnsureAgent(session);
                var terminalId = string.IsNullOrWhiteSpace(body.TerminalId) ? facade.UiTerminalId(body.SessionId) : body.TerminalId.Trim();
                if (terminalId is not null) facade.UiTerminalClose(body.SessionId, terminalId);
                return Results.Json(new { ok = true });
            }
            catch (Exception ex) { return ApiHelpers.MapError(ex); }
        });
    }

    private static string ClampTerminalOutput(string output)
        => output.Length > 64_000 ? "…\n" + output[^64_000..] : output;

    public sealed record StartRunRequest(string? WorkspaceId, string? Root, string? CommandId);
    public sealed record StopRunRequest(string? Id);
    public sealed record TerminalSessionRequest(string? SessionId, string? TerminalId);
    public sealed record TerminalSendRequest(string? SessionId, string? TerminalId, string? Text);
    public sealed record TerminalSignalRequest(string? SessionId, string? TerminalId, string? Signal);
}
