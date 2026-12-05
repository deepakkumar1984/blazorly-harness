using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace Blazorly.Harness.Web.Services;

/// <summary>
/// Restarts the harness process in place after a self-update. The running process
/// spawns a detached shell that waits for this process to exit and then re-executes
/// the same command (with <c>--no-open</c>, so a restart never opens another tab).
/// Desktop-hosted engines are restarted by the Electron shell instead — the UI probes
/// <c>blazorly.restartTarget</c> before choosing a path.
/// </summary>
public sealed class AppRestartService(IHostApplicationLifetime lifetime, ILogger<AppRestartService> log)
{
    /// <summary>Null when in-process restart is supported; otherwise what to show instead.</summary>
    public string? BlockedReason
    {
        get
        {
            if (ServiceDaemonManager.IsManagedServiceProcess)
                return null;
            if (OperatingSystem.IsWindows())
                return "Restart from the app is not supported on Windows unless installed via `blazorly service install`.";
            return ResolveRestartExecutablePath(Environment.ProcessPath) is null
                ? "Cannot locate the running executable."
                : null;
        }
    }

    private static string? ResolveRestartExecutablePath(string? processPath)
    {
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            var cleaned = processPath.EndsWith(" (deleted)", StringComparison.Ordinal)
                ? processPath[..^" (deleted)".Length]
                : processPath;
            if (File.Exists(cleaned)) return cleaned;
            // After `blazorly update`, the old directory was moved to `.old` and deleted while
            // the new binary now lives at `current/<exe>`.
            var replaced = cleaned.Replace($"{Path.DirectorySeparatorChar}.old{Path.DirectorySeparatorChar}",
                $"{Path.DirectorySeparatorChar}current{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
            if (File.Exists(replaced)) return replaced;
        }
        var exeName = OperatingSystem.IsWindows() ? "blazorly.exe" : "blazorly";
        var candidate = Path.Combine(RemoteAccessStore.ResolveHomeDirectory(), "app", "current", exeName);
        return File.Exists(candidate) ? candidate : processPath;
    }

    /// <summary>Starts the restart helper and schedules this process to stop. Returns false
    /// with a user-facing reason when the helper could not be started (nothing has stopped).</summary>
    public bool TryRestart(out string? error)
    {
        error = null;
        if (BlockedReason is { } blocked)
        {
            error = blocked;
            return false;
        }

        // Under systemd --user (Restart=always) or launchd (KeepAlive=true), stopping cleanly
        // lets the OS supervisor respawn the freshly updated `~/.blazorly/app/current/blazorly`
        // inside a clean cgroup without orphan shell wrappers.
        if (ServiceDaemonManager.IsManagedServiceProcess)
        {
            log.LogInformation("managed service restart requested; stopping host for supervisor respawn");
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                lifetime.StopApplication();
                await Task.Delay(4_000).ConfigureAwait(false);
                Environment.Exit(0);
            });
            return true;
        }

        var resolvedExe = ResolveRestartExecutablePath(Environment.ProcessPath)!;
        var (fileName, arguments) = RelaunchCommand(
            Assembly.GetEntryAssembly()?.GetName().Name ?? "",
            resolvedExe,
            Environment.GetCommandLineArgs());
        try
        {
            // sh, not a temp script: pass the exe and its args as positional parameters so
            // spaces and quoting survive without building a shell string. HUP is ignored so
            // closing the terminal that launched the old process does not kill the waiter.
            var psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                // Preserve the launch directory: dev runs resolve relative paths against it.
                WorkingDirectory = Environment.CurrentDirectory,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("trap '' HUP; while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; shift; exec \"$@\"");
            psi.ArgumentList.Add("sh");
            psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(fileName);
            foreach (var argument in arguments) psi.ArgumentList.Add(argument);
            Process.Start(psi);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Win32Exception)
        {
            error = $"Could not restart: {ex.Message}";
            log.LogWarning(ex, "restart helper failed to start");
            return false;
        }

        log.LogInformation("restart scheduled: {File} {Arguments}", fileName, string.Join(' ', arguments));
        _ = Task.Run(async () =>
        {
            // Let the click's response reach the browser before the circuit drops.
            await Task.Delay(250).ConfigureAwait(false);
            lifetime.StopApplication();
            // A live Blazor circuit can hold graceful shutdown for the host timeout; the
            // detached helper only relaunches once this process is gone, so bound the wait.
            await Task.Delay(4_000).ConfigureAwait(false);
            Environment.Exit(0);
        });
        return true;
    }

    /// <summary>
    /// Rebuilds the command that started this process, with the browser tab suppressed.
    /// Handles both the apphost (<c>blazorly …</c>, where argv[0] is the process image) and
    /// a framework-dependent launch (<c>dotnet app.dll …</c>, where argv[0] is the managed
    /// entry and must ride along). Pure, so the relaunch shapes are unit-tested.
    /// </summary>
    public static (string FileName, IReadOnlyList<string> Arguments) RelaunchCommand(
        string entryAssemblyName, string processPath, IReadOnlyList<string> argv)
    {
        // An apphost's argv[0] is the executable itself; a dotnet host's argv[0] is the dll.
        // Compare file names, not full paths: `blazorly` invoked from PATH keeps that bare
        // name in argv[0], which GetFullPath would resolve against the working directory.
        var apphost = argv.Count > 0
            && string.Equals(Path.GetFileName(argv[0]), Path.GetFileName(processPath), StringComparison.OrdinalIgnoreCase);
        var arguments = new List<string>();
        arguments.AddRange(apphost ? argv.Skip(1) : argv);
        // Where the CLI's own command starts (after a dotnet host's managed entry).
        var commandIndex = apphost || argv.Count == 0 ? 0 : 1;

        if (string.Equals(entryAssemblyName, "Blazorly.Harness.Web", StringComparison.Ordinal))
        {
            if (!arguments.Contains("--no-open", StringComparer.Ordinal)) arguments.Add("--no-open");
        }
        else
        {
            // The CLI dispatches on its first argument; bare `blazorly` means "serve", and
            // passing --no-open alone would be an unknown command.
            if (arguments.Count <= commandIndex) arguments.Add("serve");
            if (arguments[commandIndex] == "serve" && !arguments.Contains("--no-open", StringComparer.Ordinal))
                arguments.Add("--no-open");
        }
        return (processPath, arguments);
    }
}
