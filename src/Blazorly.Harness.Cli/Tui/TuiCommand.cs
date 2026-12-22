using System.Diagnostics;
using System.ComponentModel;

namespace Blazorly.Harness.Cli.Tui;

/// <summary>
/// Launches the Ink (React) terminal sidecar. For the normal local path this command starts
/// the same embedded loopback API host as before, then hands its URL to the sidecar; --url
/// bypasses the embedded host. All session UI lives in the TypeScript/React client.
/// </summary>
internal static class TuiCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            return await RunCoreAsync(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"blazorly tui: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunCoreAsync(string[] args)
    {
        if (args.Any(arg => arg is "--help" or "-h"))
        {
            PrintUsage(Console.Out);
            return 0;
        }

        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine(
                "blazorly tui needs an interactive terminal (stdin and stdout are redirected).\n" +
                "  Use `blazorly run \"task\"` for headless prompts, or run this command in a terminal.");
            return 1;
        }

        var launch = TuiSidecarLocator.Resolve();
        if (launch is null)
        {
            Console.Error.WriteLine(
                "blazorly tui: the Ink terminal sidecar is not built.\n" +
                "  From the repository root run:\n" +
                "    (cd src/Blazorly.Harness.App && npm ci && npm run tui:build)\n" +
                "  Release archives include blazorly-tui beside the launcher.");
            return 1;
        }

        var explicitUrl = FindOption(args, "--url");
        if (explicitUrl is null && args.Any(arg => arg == "--token" || arg.StartsWith("--token=", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("blazorly tui: --token only applies together with --url");
            return 1;
        }
        EmbeddedUiHost? embedded = null;
        var sidecarArgs = new List<string>();
        try
        {
            if (explicitUrl is null)
            {
                try
                {
                    embedded = await EmbeddedUiHost.StartAsync();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"blazorly tui: could not start the embedded host: {ex.Message}");
                    return 1;
                }
                sidecarArgs.Add("--url");
                sidecarArgs.Add(embedded.BaseUrl);
            }
            // The sidecar parses and validates its own flags. When no --url was supplied we
            // append the embedded host URL after the user's flags; last value wins.
            sidecarArgs.AddRange(args);

            var startInfo = new ProcessStartInfo
            {
                FileName = launch.Executable,
                WorkingDirectory = Environment.CurrentDirectory,
                UseShellExecute = false,
            };
            foreach (var argument in launch.PrefixArguments) startInfo.ArgumentList.Add(argument);
            foreach (var argument in sidecarArgs) startInfo.ArgumentList.Add(argument);
            if (args.Any(arg => arg == "--no-color")) startInfo.Environment["NO_COLOR"] = "1";
            startInfo.Environment["BLAZORLY_TUI_LAUNCHED_BY"] = "blazorly";

            using var process = Start(startInfo);
            try
            {
                await process.WaitForExitAsync();
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                return 130;
            }
            return process.ExitCode;
        }
        finally
        {
            if (embedded is not null) await embedded.DisposeAsync();
        }
    }

    private static Process Start(ProcessStartInfo info)
    {
        try
        {
            return Process.Start(info) ?? throw new InvalidOperationException("no terminal process was started");
        }
        catch (Win32Exception ex) when (!string.IsNullOrEmpty(info.FileName) && info.FileName == "bun")
        {
            throw new InvalidOperationException(
                "Bun is required to run the terminal UI from source. Install Bun (https://bun.sh) or build the bundled sidecar with `npm run tui:build`.",
                ex);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"could not start the terminal UI ({info.FileName}): {ex.Message}", ex);
        }
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* best effort */ }
    }

    private static string? FindOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name)
                return i + 1 < args.Length && !args[i + 1].StartsWith('-') ? args[i + 1] : "";
            if (args[i].StartsWith(name + "=", StringComparison.Ordinal))
                return args[i][(name.Length + 1)..];
        }
        return null;
    }

    private static void PrintUsage(TextWriter output)
    {
        output.WriteLine(
            """
            Usage: blazorly tui [options]

            A React/Ink terminal UI over the same API and shared TypeScript client as the
            Blazorly web app. The current directory is registered as the workspace; there
            is no workspace picker. Inside, /help lists commands and keys.

            Options:
              -c, --continue             resume the newest session in this workspace
                  --resume <id>          resume a specific session
                  --new                  start a new session (default)
                  --model <provider/model>  switch the model route before the first turn
                  --permission <preset>  read-only | workspace-write | full-access
                  --effort <level>       reasoning effort for the session model
                  --workspace <path>     use this folder instead of the current one
                  --url <url>            connect to an already-running Blazorly host
                  --token <token>        bearer token for --url (loopback needs none)
                  --no-color             omit color (also honors NO_COLOR)
                  --help                 show this help

            Examples:
              blazorly tui
              blazorly tui --continue
              blazorly tui --resume 3f9c2a1d
              blazorly tui --model openai/gpt-5 --permission workspace-write
            """);
    }
}

internal sealed record TuiSidecarLaunch(string Executable, IReadOnlyList<string> PrefixArguments);

internal static class TuiSidecarLocator
{
    public static TuiSidecarLaunch? Resolve()
    {
        var overridePath = Environment.GetEnvironmentVariable("BLAZORLY_TUI_BIN");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return new TuiSidecarLaunch(Path.GetFullPath(overridePath), []);

        var exeName = OperatingSystem.IsWindows() ? "blazorly-tui.exe" : "blazorly-tui";
        var baseDirectories = new List<string> { AppContext.BaseDirectory };
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            baseDirectories.Add(Path.GetDirectoryName(processPath)!);
            try
            {
                var resolved = File.ResolveLinkTarget(processPath, returnFinalTarget: true);
                if (resolved is not null) baseDirectories.Add(Path.GetDirectoryName(resolved.FullName)!);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // not a symlink (or not resolvable): the regular beside-process path still applies
            }
        }
        foreach (var directory in baseDirectories.Distinct(StringComparer.Ordinal))
        {
            var besideExecutable = Path.Combine(directory, exeName);
            if (File.Exists(besideExecutable)) return new TuiSidecarLaunch(besideExecutable, []);
        }

        var root = FindRepositoryRoot();
        if (root is null) return null;
        var built = Path.Combine(root, "src", "Blazorly.Harness.App", "tui-dist", exeName);
        if (File.Exists(built)) return new TuiSidecarLaunch(built, []);

        // Source-run fallback for contributors with Bun: no compile step needed once npm ci has
        // populated the App's node_modules. Release installs always take one of the paths above.
        var appDir = Path.Combine(root, "src", "Blazorly.Harness.App");
        var entry = Path.Combine(appDir, "tui", "index.tsx");
        var inkDir = Path.Combine(appDir, "node_modules", "ink");
        if (File.Exists(entry) && Directory.Exists(inkDir) && FindOnPath("bun") is { } bun)
            return new TuiSidecarLaunch(bun, [entry]);
        return null;
    }

    internal static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && directory is not null; i++, directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Blazorly.Harness.slnx")))
                return directory.FullName;
        }
        return null;
    }

    private static string? FindOnPath(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [""];
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory.Trim('"'), name + (OperatingSystem.IsWindows() ? extension : ""));
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
