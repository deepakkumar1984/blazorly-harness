using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Api;

internal static class ServicesEndpoints
{
    public static void MapServicesEndpoints(this WebApplication app)
    {
        app.MapGet("/api/services.list", async (
            bool? refreshTools,
            HttpContext http,
            SessionFacade facade,
            ServiceDaemonManager daemon,
            HostServicesManager hostServices) =>
        {
            var workspaces = facade.Workspaces().Select(w => (w.Name, w.Root)).ToList();
            var services = await hostServices.ListServicesAsync(workspaces, http.RequestAborted);
            var cliTools = await hostServices.ListCliToolsAsync(refreshTools == true, http.RequestAborted);
            return Results.Json(new
            {
                daemon = daemon.GetStatus(),
                services,
                cliTools,
            });
        });

        app.MapPost("/api/services.daemon", async (HttpContext http, ServiceDaemonManager daemon) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DaemonActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Action))
                return Results.BadRequest(new { error = "action is required." });

            var action = body.Action.Trim().ToLowerInvariant();
            return action switch
            {
                "install" => WrapDaemonResult(daemon.Install(
                    string.IsNullOrWhiteSpace(body.Host) ? "0.0.0.0" : body.Host.Trim(),
                    body.Port is > 0 and < 65536 ? body.Port.Value : 5080)),
                "uninstall" => WrapDaemonResult(daemon.Uninstall()),
                "start" or "stop" or "restart" => WrapDaemonResult(daemon.Control(action)),
                "logs" => Results.Json(new
                {
                    ok = true,
                    output = daemon.ReadLogs(body.Lines ?? 120),
                    daemon = daemon.GetStatus(),
                }),
                "status" => Results.Json(new
                {
                    ok = true,
                    output = daemon.GetStatus().Message ?? "",
                    daemon = daemon.GetStatus(),
                }),
                _ => Results.BadRequest(new { error = $"Unknown daemon action '{body.Action}'." }),
            };
        });

        app.MapPost("/api/services.action", async (
            HttpContext http,
            SessionFacade facade,
            HostServicesManager hostServices) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ServiceActionRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id) || string.IsNullOrWhiteSpace(body.Action))
                return Results.BadRequest(new { error = "id and action are required." });

            var workspaces = facade.Workspaces().Select(w => (w.Name, w.Root)).ToList();
            var (ok, output) = await hostServices.ExecuteServiceActionAsync(body.Id.Trim(), body.Action.Trim(), workspaces, http.RequestAborted);
            var services = await hostServices.ListServicesAsync(workspaces, http.RequestAborted);
            return Results.Json(new
            {
                ok,
                output,
                services,
            });
        });

        app.MapPost("/api/services.save", async (
            HttpContext http,
            SessionFacade facade,
            HostServicesManager hostServices) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<ManagedServiceConfig>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest(new { error = "Service name is required." });

            try
            {
                var saved = hostServices.SaveCustomService(body);
                var workspaces = facade.Workspaces().Select(w => (w.Name, w.Root)).ToList();
                var services = await hostServices.ListServicesAsync(workspaces, http.RequestAborted);
                return Results.Json(new { ok = true, service = saved, services });
            }
            catch (Exception ex)
            {
                return ApiHelpers.MapError(ex);
            }
        });

        app.MapPost("/api/services.remove", async (
            HttpContext http,
            SessionFacade facade,
            HostServicesManager hostServices) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<RemoveServiceRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "id is required." });

            var removed = hostServices.RemoveCustomService(body.Id);
            var workspaces = facade.Workspaces().Select(w => (w.Name, w.Root)).ToList();
            var services = await hostServices.ListServicesAsync(workspaces, http.RequestAborted);
            return Results.Json(new { ok = removed, services });
        });

        app.MapPost("/api/services.tool.update", async (HttpContext http, HostServicesManager hostServices) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<UpdateToolRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.ToolId))
                return Results.BadRequest(new { error = "toolId is required." });

            var (ok, output, cliTools) = await hostServices.UpdateCliToolAsync(body.ToolId, http.RequestAborted);
            return Results.Json(new { ok, output, cliTools });
        });
    }

    private static IResult WrapDaemonResult((bool Ok, string Output, DaemonStatus Status) res) =>
        Results.Json(new
        {
            ok = res.Ok,
            output = res.Output,
            daemon = res.Status,
        });

    private sealed record DaemonActionRequest(string? Action, string? Host, int? Port, int? Lines);
    private sealed record ServiceActionRequest(string? Id, string? Action);
    private sealed record RemoveServiceRequest(string? Id);
    private sealed record UpdateToolRequest(string? ToolId);
}
