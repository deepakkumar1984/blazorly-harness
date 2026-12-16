using Blazorly.Harness.Tools;
using Blazorly.Harness.Web.Services;

namespace Blazorly.Harness.Web.Api;

internal static class SystemEndpoints
{
    public static void MapSystemEndpoints(this WebApplication app)
    {
        app.MapGet("/api/system.info", (SessionFacade facade, UiHostRuntimeInfo runtime, RemoteAccessStore remote) =>
        {
            var harness = facade.Harness;
            var platform = OperatingSystem.IsMacOS() ? "darwin"
                : OperatingSystem.IsWindows() ? "win32"
                : "linux";
            return Results.Json(new
            {
                environmentId = remote.EnvironmentId,
                machineName = remote.MachineName,
                version = AppVersion.Current,
                displayVersion = AppVersion.Display,
                isInstalled = AppVersion.IsInstalled,
                platform,
                uiMode = runtime.UiMode,
                homeDirectory = facade.HomeDirectory,
                dataDirectory = harness.DataDirectory,
                settingsFilePath = harness.SettingsFilePath,
                settingsLoadError = harness.SettingsLoadError,
                confinementSupported = SandboxPolicy.ConfinementSupported,
                terminalSupported = !OperatingSystem.IsWindows(),
                hasConfiguredProviders = harness.Llm.ListProviders().Count > 0,
            });
        });

        app.MapGet("/api/update.status", (UpdateService update, AppRestartService restart) =>
            Results.Json(BuildUpdateStatus(update, restart)));

        app.MapPost("/api/update.check", async (HttpContext http, UpdateService update, AppRestartService restart) =>
        {
            await update.CheckAsync(http.RequestAborted);
            return Results.Json(BuildUpdateStatus(update, restart));
        });

        app.MapPost("/api/update.install", async (HttpContext http, UpdateService update, AppRestartService restart) =>
        {
            await update.StartUpdateAsync(http.RequestAborted);
            return Results.Json(BuildUpdateStatus(update, restart));
        });

        app.MapPost("/api/app.restart", (AppRestartService restart) =>
        {
            if (!restart.TryRestart(out var error))
                return Results.BadRequest(new { ok = false, error });
            return Results.Json(new { ok = true });
        });
    }

    private static object BuildUpdateStatus(UpdateService update, AppRestartService restart) => new
    {
        state = update.Current.ToString().ToLowerInvariant(),
        currentVersion = AppVersion.Current,
        displayVersion = AppVersion.Display,
        isInstalled = AppVersion.IsInstalled,
        latestVersion = update.LatestVersion,
        message = update.Message,
        checkedAt = update.CheckedAt?.ToUnixTimeMilliseconds(),
        updateLog = update.UpdateLog,
        updateBlockedReason = update.UpdateBlockedReason,
        restartBlockedReason = restart.BlockedReason,
    };
}
