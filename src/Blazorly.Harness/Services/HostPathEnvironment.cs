using System.Diagnostics;

namespace Blazorly.Harness.Services;

/// <summary>
/// Hydrates and resolves executables against the user's real shell PATH on Unix hosts.
/// macOS/Linux GUI launchers (like the Electron desktop app) and background daemons often
/// start with a stripped PATH (e.g. /usr/bin:/bin:/usr/sbin:/sbin), which hides npm, node,
/// dotnet, cargo, go, bun, Homebrew, nvm, and other developer toolchains.
/// </summary>
public static class HostPathEnvironment
{
    internal const string MarkerStart = "__BLAZORLY_PATH_BEGIN__";
    internal const string MarkerEnd = "__BLAZORLY_PATH_END__";

    private const string PosixProbeScript =
        "printf '%s%s%s%s%s' '__BLAZORLY_' 'PATH_BEGIN__' \"$PATH\" '__BLAZORLY_' 'PATH_END__'";

    private const string FishProbeScript =
        "printf '%s%s%s%s%s' '__BLAZORLY_' 'PATH_BEGIN__' (string join : $PATH) '__BLAZORLY_' 'PATH_END__'";

    private static readonly HashSet<string> MinimalSystemDirs = new(StringComparer.Ordinal)
    {
        "/usr/bin",
        "/bin",
        "/usr/sbin",
        "/sbin",
        "/System/Cryptexes/App/usr/bin",
        "/Library/Apple/usr/bin",
    };

    private static readonly HashSet<string> SupportedPosixShells = new(StringComparer.Ordinal)
    {
        "zsh",
        "bash",
        "sh",
        "dash",
        "ksh",
        "mksh",
        "ash",
    };

    private static readonly TimeSpan RefreshCooldown = TimeSpan.FromSeconds(5);
    private static readonly object Gate = new();
    private static string? _cachedShellPath;
    private static bool _shellProbed;
    private static long _lastProbeTick;

    /// <summary>
    /// Enriches the current process PATH once from the user's login shell and well-known tool
    /// locations so every spawned child process (RunSupervisor, BashTool, TerminalService,
    /// GitService, MCP, LSP, host services) sees installed developer toolchains.
    /// </summary>
    public static void HydrateProcessPath()
    {
        if (OperatingSystem.IsWindows()) return;
        var current = Environment.GetEnvironmentVariable("PATH");
        var effective = BuildEffectivePath(current, probeShell: true, forceRefresh: false);
        if (!string.IsNullOrWhiteSpace(effective) && !string.Equals(effective, current, StringComparison.Ordinal))
            Environment.SetEnvironmentVariable("PATH", effective);
    }

    /// <summary>
    /// Returns an effective PATH string for launching child processes on Unix.
    /// Uses the cached login-shell PATH when already hydrated; probes on demand if the process
    /// PATH looks like a stripped GUI PATH or when <paramref name="ensureShellProbe"/> /
    /// <paramref name="refresh"/> is requested.
    /// </summary>
    public static string GetEffectivePath(bool ensureShellProbe = false, bool refresh = false)
    {
        var current = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (OperatingSystem.IsWindows()) return current;

        var shouldProbe = ensureShellProbe || refresh || IsMinimalSystemPath(current);
        return BuildEffectivePath(current, probeShell: shouldProbe, forceRefresh: refresh);
    }

    /// <summary>
    /// Resolves a bare executable name (no directory separators) against <paramref name="searchPath"/>.
    /// Returns null when the name is not bare or no executable file matches.
    /// </summary>
    public static string? ResolveExecutable(string executable, string? searchPath)
    {
        if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(searchPath))
            return null;
        if (Path.IsPathRooted(executable) || executable.Contains('/') || executable.Contains('\\'))
            return null;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var raw in searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = NormalizeEntry(raw, home);
            if (dir.Length == 0) continue;
            var candidate = Path.Combine(dir, executable);
            if (IsExecutableFile(candidate)) return candidate;
        }
        return null;
    }

    internal static bool IsMinimalSystemPath(string? path)
    {
        var entries = SplitAndNormalize(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        return IsMinimalSystemPathEntries(entries);
    }

    internal static string MergePaths(
        string? currentPath,
        string? shellPath,
        IEnumerable<string> fallbackDirs,
        string? userHome = null)
    {
        var home = userHome ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var currentEntries = SplitAndNormalize(currentPath, home);
        var shellEntries = SplitAndNormalize(shellPath, home);
        var fallbackEntries = fallbackDirs.SelectMany(d => SplitAndNormalize(d, home)).ToList();

        // When launched from a macOS/Linux GUI with only bare OS dirs (/usr/bin:/bin:...),
        // put the user's login-shell PATH and Homebrew/local toolchains FIRST so user-installed
        // runtimes (npm, node, Homebrew python3/ruby/git) shadow older OS stubs in /usr/bin.
        // When launched from a terminal/custom env, keep inherited entries first so active
        // overrides (nvm use, virtualenvs, explicit PATH=...) always win.
        IEnumerable<string> ordered = IsMinimalSystemPathEntries(currentEntries)
            ? shellEntries.Concat(fallbackEntries).Concat(currentEntries)
            : currentEntries.Concat(shellEntries).Concat(fallbackEntries);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<string>();
        foreach (var entry in ordered)
        {
            if (entry.Length == 0) continue;
            if (seen.Add(entry)) merged.Add(entry);
        }
        return string.Join(Path.PathSeparator, merged);
    }

    internal static string? ExtractMarkedPath(string? output)
    {
        if (string.IsNullOrEmpty(output)) return null;
        var end = output.LastIndexOf(MarkerEnd, StringComparison.Ordinal);
        if (end < 0) return null;
        var start = output.LastIndexOf(MarkerStart, end, StringComparison.Ordinal);
        if (start < 0) return null;

        var startIndex = start + MarkerStart.Length;
        var value = output[startIndex..end].Replace("\r", "").Replace("\n", "").Trim();
        if (value.Length == 0 || value.Contains('\0')) return null;
        return value;
    }

    internal static string BuildEffectivePath(string? currentPath, bool probeShell, bool forceRefresh)
    {
        string? shellPath;
        lock (Gate)
        {
            var canReuse = _shellProbed
                && (!forceRefresh || Environment.TickCount64 - _lastProbeTick < (long)RefreshCooldown.TotalMilliseconds);
            if (canReuse)
            {
                shellPath = _cachedShellPath;
            }
            else if (probeShell)
            {
                _cachedShellPath = ProbeLoginShellPath();
                _shellProbed = true;
                _lastProbeTick = Environment.TickCount64;
                shellPath = _cachedShellPath;
            }
            else
            {
                shellPath = _cachedShellPath;
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var fallbacks = DiscoverFallbackDirectories(home);
        return MergePaths(currentPath, shellPath, fallbacks, home);
    }

    private static bool IsMinimalSystemPathEntries(IReadOnlyList<string> entries)
    {
        if (entries.Count == 0) return true;
        foreach (var entry in entries)
        {
            if (!MinimalSystemDirs.Contains(entry)) return false;
        }
        return true;
    }

    private static List<string> SplitAndNormalize(string? raw, string? home)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(raw)) return result;
        foreach (var part in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var normalized = NormalizeEntry(part, home);
            if (normalized.Length > 0) result.Add(normalized);
        }
        return result;
    }

    private static string NormalizeEntry(string raw, string? home)
    {
        var entry = raw.Trim();
        if (entry.Length == 0) return "";
        if (!string.IsNullOrWhiteSpace(home))
        {
            if (entry == "~") entry = home;
            else if (entry.StartsWith("~/", StringComparison.Ordinal))
                entry = Path.Combine(home, entry[2..]);
        }
        if (entry.Length > 1) entry = entry.TrimEnd('/');
        return entry;
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            if (OperatingSystem.IsWindows()) return true;
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static string? ProbeLoginShellPath()
    {
        var shell = ResolveUserShell();
        if (shell is null) return null;

        var isFish = string.Equals(Path.GetFileName(shell), "fish", StringComparison.Ordinal);
        var script = isFish ? FishProbeScript : PosixProbeScript;

        // Interactive login shell picks up ~/.zshrc / ~/.bashrc (nvm, bun, pnpm, cargo, brew, etc.).
        // Fall back to non-interactive login shell if interactive rc is slow or fails.
        return RunShellProbe(shell, ["-i", "-l", "-c", script], timeoutMs: 2500)
            ?? RunShellProbe(shell, ["-l", "-c", script], timeoutMs: 1500);
    }

    private static string? ResolveUserShell()
    {
        var envShell = Environment.GetEnvironmentVariable("SHELL")?.Trim();
        if (!string.IsNullOrWhiteSpace(envShell) && Path.IsPathRooted(envShell) && File.Exists(envShell))
        {
            var name = Path.GetFileName(envShell);
            if (SupportedPosixShells.Contains(name) || string.Equals(name, "fish", StringComparison.Ordinal))
                return envShell;
        }

        string[] candidates = OperatingSystem.IsMacOS()
            ? ["/bin/zsh", "/bin/bash", "/bin/sh"]
            : ["/bin/bash", "/bin/zsh", "/bin/sh"];
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string? RunShellProbe(string shell, string[] args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(shell)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.Environment["DISABLE_AUTO_UPDATE"] = "true";
            psi.Environment["ZSH_DISABLE_COMPFIX"] = "true";
            foreach (var arg in args) psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            // Close stdin immediately so interactive prompts (e.g. oh-my-zsh update) never block.
            try { proc.StandardInput.Close(); } catch (IOException) { }

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            string? stdout = null;
            try
            {
                if (stdoutTask.Wait(500)) stdout = stdoutTask.Result;
            }
            catch (AggregateException) { }
            _ = stderrTask;

            return ExtractMarkedPath(stdout);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> DiscoverFallbackDirectories(string? userHome)
    {
        var candidates = new List<string>
        {
            "/opt/homebrew/bin",
            "/opt/homebrew/sbin",
            "/usr/local/bin",
            "/usr/local/sbin",
            "/usr/local/share/dotnet",
            "/usr/local/go/bin",
        };

        if (!string.IsNullOrWhiteSpace(userHome))
        {
            candidates.AddRange([
                Path.Combine(userHome, ".local", "bin"),
                Path.Combine(userHome, ".bun", "bin"),
                Path.Combine(userHome, ".cargo", "bin"),
                Path.Combine(userHome, ".dotnet"),
                Path.Combine(userHome, ".dotnet", "tools"),
                Path.Combine(userHome, "go", "bin"),
                Path.Combine(userHome, ".volta", "bin"),
                Path.Combine(userHome, ".asdf", "shims"),
                Path.Combine(userHome, ".local", "share", "mise", "shims"),
                Path.Combine(userHome, ".fnm", "current", "bin"),
                Path.Combine(userHome, ".nodenv", "shims"),
                Path.Combine(userHome, ".pyenv", "shims"),
                Path.Combine(userHome, ".rbenv", "shims"),
                OperatingSystem.IsMacOS()
                    ? Path.Combine(userHome, "Library", "pnpm")
                    : Path.Combine(userHome, ".local", "share", "pnpm"),
            ]);

            if (FindLatestNvmNodeBin(userHome) is { } nvmBin)
                candidates.Add(nvmBin);
        }

        // On macOS, /etc/paths.d/* and /etc/paths register standard installers (Node.js, .NET, Go, etc.).
        // Read after Homebrew/user toolchains so /usr/bin in /etc/paths never shadows them.
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                if (Directory.Exists("/etc/paths.d"))
                {
                    foreach (var file in Directory.EnumerateFiles("/etc/paths.d").OrderBy(f => f, StringComparer.Ordinal))
                        ReadPathsFile(file, candidates);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            ReadPathsFile("/etc/paths", candidates);
        }

        var existing = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in candidates)
        {
            var dir = NormalizeEntry(raw, userHome);
            if (dir.Length == 0 || !seen.Add(dir)) continue;
            try
            {
                if (Directory.Exists(dir)) existing.Add(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return existing;
    }

    private static void ReadPathsFile(string path, List<string> target)
    {
        try
        {
            if (!File.Exists(path)) return;
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                target.Add(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string? FindLatestNvmNodeBin(string userHome)
    {
        try
        {
            var versionsDir = Path.Combine(userHome, ".nvm", "versions", "node");
            if (!Directory.Exists(versionsDir)) return null;

            string? bestBin = null;
            Version? bestVersion = null;
            string? fallbackName = null;
            foreach (var dir in Directory.EnumerateDirectories(versionsDir))
            {
                var bin = Path.Combine(dir, "bin");
                if (!Directory.Exists(bin)) continue;
                var name = Path.GetFileName(dir);
                var trimmed = name.StartsWith('v') || name.StartsWith('V') ? name[1..] : name;
                if (Version.TryParse(trimmed, out var parsed))
                {
                    if (bestVersion is null || parsed > bestVersion)
                    {
                        bestVersion = parsed;
                        bestBin = bin;
                    }
                }
                else if (bestVersion is null && (fallbackName is null || string.CompareOrdinal(name, fallbackName) > 0))
                {
                    fallbackName = name;
                    bestBin = bin;
                }
            }
            return bestBin;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
