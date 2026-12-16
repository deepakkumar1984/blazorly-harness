using System.Diagnostics;
using System.Text.Json;

namespace Blazorly.Harness.Web.Services;

public sealed class ManagedServiceConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string WorkingDirectory { get; set; } = "";
    public string? StatusCommand { get; set; }
    public string? StartCommand { get; set; }
    public string? StopCommand { get; set; }
    public string? RestartCommand { get; set; }
    public string? UpdateCommand { get; set; }
    public string? LogsCommand { get; set; }
}

public sealed record HostServiceItem(
    string Id,
    string Name,
    string Source, // "custom" | "docker-compose" | "systemd-user"
    string Status, // "running" | "stopped" | "unknown"
    string WorkingDirectory,
    string? Description,
    bool CanStart,
    bool CanStop,
    bool CanRestart,
    bool CanUpdate,
    bool CanLogs,
    bool Editable,
    ManagedServiceConfig? Config = null);

public sealed record CliToolStatus(
    string Id,
    string Name,
    string Binary,
    bool Installed,
    string? Version,
    bool CanUpdate,
    string? UpdateHint);

/// <summary>
/// Discovers, controls, tails logs for, and updates services &amp; CLI tools on the host
/// machine (custom services in <c>&lt;BLAZORLY_HOME&gt;/services.json</c>, Docker Compose
/// stacks in registered workspaces, Linux <c>systemd --user</c> units, and developer/agent CLIs).
/// </summary>
public sealed class HostServicesManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly (string Id, string Name, string Binary, string VersionArg, string? UpdateCmd, string? Hint)[] KnownCliTools =
    [
        ("claude", "Claude Code", "claude", "--version", "claude update || npm install -g @anthropic-ai/claude-code@latest", "Updates Claude Code CLI"),
        ("codex", "OpenAI Codex CLI", "codex", "--version", "npm install -g @openai/codex@latest", "Updates @openai/codex via npm"),
        ("gemini", "Gemini CLI", "gemini", "--version", "npm install -g @google/gemini-cli@latest", "Updates @google/gemini-cli via npm"),
        ("gh", "GitHub CLI", "gh", "--version", null, "Managed by OS package manager"),
        ("docker", "Docker", "docker", "--version", null, "Container runtime"),
        ("tailscale", "Tailscale", "tailscale", "version", null, "Mesh VPN"),
        ("dotnet", ".NET SDK", "dotnet", "--version", null, "Runtime & SDK"),
        ("node", "Node.js", "node", "--version", null, "JS runtime"),
        ("git", "Git", "git", "--version", null, "Source control"),
    ];

    private readonly Lock _gate = new();
    private readonly string _homeDir;
    private readonly string _servicesPath;
    private IReadOnlyList<CliToolStatus>? _cachedTools;
    private DateTimeOffset _cachedToolsAt = DateTimeOffset.MinValue;

    public HostServicesManager(string? homeDirectory = null)
    {
        _homeDir = RemoteAccessStore.ResolveHomeDirectory(homeDirectory);
        Directory.CreateDirectory(_homeDir);
        _servicesPath = Path.Combine(_homeDir, "services.json");
    }

    public async Task<IReadOnlyList<HostServiceItem>> ListServicesAsync(
        IEnumerable<(string Name, string Root)> workspaces,
        CancellationToken ct = default)
    {
        var items = new List<HostServiceItem>();

        // 1. Custom managed services in services.json
        var custom = LoadCustomServices();
        foreach (var svc in custom)
        {
            var status = "unknown";
            if (!string.IsNullOrWhiteSpace(svc.StatusCommand))
            {
                var cwd = ResolveWorkingDirectory(svc.WorkingDirectory);
                var (code, _, _) = await RunShellAsync(svc.StatusCommand, cwd, TimeSpan.FromSeconds(4), ct);
                status = code == 0 ? "running" : "stopped";
            }
            items.Add(new HostServiceItem(
                Id: $"custom:{svc.Id}",
                Name: svc.Name,
                Source: "custom",
                Status: status,
                WorkingDirectory: svc.WorkingDirectory,
                Description: svc.Description,
                CanStart: !string.IsNullOrWhiteSpace(svc.StartCommand),
                CanStop: !string.IsNullOrWhiteSpace(svc.StopCommand),
                CanRestart: !string.IsNullOrWhiteSpace(svc.RestartCommand),
                CanUpdate: !string.IsNullOrWhiteSpace(svc.UpdateCommand),
                CanLogs: !string.IsNullOrWhiteSpace(svc.LogsCommand),
                Editable: true,
                Config: svc));
        }

        // 2. Auto-discovered Docker Compose stacks inside registered workspaces
        var composeFiles = new[] { "compose.yaml", "compose.yml", "docker-compose.yaml", "docker-compose.yml" };
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (wsName, wsRoot) in workspaces)
        {
            if (string.IsNullOrWhiteSpace(wsRoot) || !Directory.Exists(wsRoot) || !seenRoots.Add(wsRoot))
                continue;

            var foundFile = composeFiles.FirstOrDefault(f => File.Exists(Path.Combine(wsRoot, f)));
            if (foundFile is null) continue;

            var (psCode, psOut, _) = await RunProcessAsync("docker", ["compose", "ps", "--status", "running", "-q"], wsRoot, TimeSpan.FromSeconds(3), ct);
            var status = psCode != 0 ? "unknown"
                : !string.IsNullOrWhiteSpace(psOut) ? "running" : "stopped";

            items.Add(new HostServiceItem(
                Id: $"compose:{wsRoot}",
                Name: $"{wsName} (Docker Compose)",
                Source: "docker-compose",
                Status: status,
                WorkingDirectory: wsRoot,
                Description: foundFile,
                CanStart: true,
                CanStop: true,
                CanRestart: true,
                CanUpdate: true,
                CanLogs: true,
                Editable: false));
        }

        // 3. Auto-discovered systemd --user units on Linux (excluding blazorly.service)
        if (OperatingSystem.IsLinux())
        {
            var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrWhiteSpace(configHome))
                configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            var userUnitsDir = Path.Combine(configHome, "systemd", "user");
            if (Directory.Exists(userUnitsDir))
            {
                foreach (var unitFile in Directory.EnumerateFiles(userUnitsDir, "*.service").OrderBy(p => p))
                {
                    var unitName = Path.GetFileName(unitFile);
                    if (string.Equals(unitName, ServiceDaemonManager.SystemdUnitName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var (activeCode, activeOut, _) = await RunProcessAsync("systemctl", ["--user", "is-active", unitName], userUnitsDir, TimeSpan.FromSeconds(2), ct);
                    var status = activeCode == 0 && activeOut.Trim().Equals("active", StringComparison.OrdinalIgnoreCase)
                        ? "running"
                        : "stopped";

                    items.Add(new HostServiceItem(
                        Id: $"systemd:{unitName}",
                        Name: unitName,
                        Source: "systemd-user",
                        Status: status,
                        WorkingDirectory: userUnitsDir,
                        Description: "systemd --user unit",
                        CanStart: true,
                        CanStop: true,
                        CanRestart: true,
                        CanUpdate: false,
                        CanLogs: true,
                        Editable: false));
                }
            }
        }

        return items;
    }

    public async Task<(bool Ok, string Output)> ExecuteServiceActionAsync(
        string id,
        string action,
        IEnumerable<(string Name, string Root)> workspaces,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(action))
            return (false, "Service id and action are required.");

        var verb = action.Trim().ToLowerInvariant();
        var timeout = verb == "update" ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(45);

        if (id.StartsWith("custom:", StringComparison.Ordinal))
        {
            var rawId = id["custom:".Length..];
            var svc = LoadCustomServices().FirstOrDefault(s => string.Equals(s.Id, rawId, StringComparison.OrdinalIgnoreCase));
            if (svc is null) return (false, $"Service '{rawId}' was not found.");

            var cmd = verb switch
            {
                "start" => svc.StartCommand,
                "stop" => svc.StopCommand,
                "restart" => svc.RestartCommand,
                "update" => svc.UpdateCommand,
                "logs" => svc.LogsCommand,
                "status" => svc.StatusCommand,
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(cmd))
                return (false, $"No '{verb}' command configured for '{svc.Name}'.");

            var cwd = ResolveWorkingDirectory(svc.WorkingDirectory);
            var (code, stdout, stderr) = await RunShellAsync(cmd, cwd, timeout, ct);
            return (code == 0, CombineOutput(stdout, stderr, $"Exited with code {code}."));
        }

        if (id.StartsWith("compose:", StringComparison.Ordinal))
        {
            var root = id["compose:".Length..];
            var allowed = workspaces.Any(w => string.Equals(Path.GetFullPath(w.Root), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase));
            if (!allowed || !Directory.Exists(root))
                return (false, "Compose directory is not a registered workspace.");

            if (verb == "update")
            {
                var pull = await RunProcessAsync("docker", ["compose", "pull"], root, timeout, ct);
                if (pull.ExitCode != 0)
                    return (false, CombineOutput(pull.Stdout, pull.Stderr, "docker compose pull failed."));
                var up = await RunProcessAsync("docker", ["compose", "up", "-d", "--remove-orphans"], root, timeout, ct);
                return (up.ExitCode == 0, CombineOutput(pull.Stdout + "\n" + up.Stdout, pull.Stderr + "\n" + up.Stderr, "Updated stack."));
            }

            string[] composeArgs = verb switch
            {
                "start" => ["compose", "up", "-d"],
                "stop" => ["compose", "stop"],
                "restart" => ["compose", "restart"],
                "logs" => ["compose", "logs", "--tail=120", "--no-color"],
                _ => [],
            };
            if (composeArgs.Length == 0)
                return (false, $"Unsupported compose action '{verb}'.");

            var res = await RunProcessAsync("docker", composeArgs, root, timeout, ct);
            return (res.ExitCode == 0, CombineOutput(res.Stdout, res.Stderr, "Done."));
        }

        if (id.StartsWith("systemd:", StringComparison.Ordinal) && OperatingSystem.IsLinux())
        {
            var unit = Path.GetFileName(id["systemd:".Length..]);
            if (string.IsNullOrWhiteSpace(unit) || !unit.EndsWith(".service", StringComparison.OrdinalIgnoreCase))
                return (false, "Invalid systemd unit name.");

            if (verb == "logs")
            {
                var logs = await RunProcessAsync("journalctl", ["--user", "-u", unit, "-n", "120", "--no-pager"], _homeDir, TimeSpan.FromSeconds(10), ct);
                return (logs.ExitCode == 0, CombineOutput(logs.Stdout, logs.Stderr, "No logs."));
            }
            if (verb is "start" or "stop" or "restart")
            {
                var ctl = await RunProcessAsync("systemctl", ["--user", verb, unit], _homeDir, timeout, ct);
                return (ctl.ExitCode == 0, CombineOutput(ctl.Stdout, ctl.Stderr, $"systemctl --user {verb} {unit} completed."));
            }
            return (false, $"Unsupported systemd action '{verb}'.");
        }

        return (false, $"Unknown service '{id}'.");
    }

    public ManagedServiceConfig SaveCustomService(ManagedServiceConfig input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new ArgumentException("Service name is required.");

        lock (_gate)
        {
            var list = LoadCustomServicesLocked();
            var id = string.IsNullOrWhiteSpace(input.Id)
                ? "svc_" + Guid.NewGuid().ToString("N")[..10]
                : input.Id.Trim();
            if (id.StartsWith("custom:", StringComparison.Ordinal))
                id = id["custom:".Length..];

            var normalized = new ManagedServiceConfig
            {
                Id = id,
                Name = input.Name.Trim(),
                Description = NullIfBlank(input.Description),
                WorkingDirectory = string.IsNullOrWhiteSpace(input.WorkingDirectory)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    : input.WorkingDirectory.Trim(),
                StatusCommand = NullIfBlank(input.StatusCommand),
                StartCommand = NullIfBlank(input.StartCommand),
                StopCommand = NullIfBlank(input.StopCommand),
                RestartCommand = NullIfBlank(input.RestartCommand),
                UpdateCommand = NullIfBlank(input.UpdateCommand),
                LogsCommand = NullIfBlank(input.LogsCommand),
            };

            var idx = list.FindIndex(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) list[idx] = normalized;
            else list.Add(normalized);

            SaveCustomServicesLocked(list);
            return normalized;
        }
    }

    public bool RemoveCustomService(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var raw = id.StartsWith("custom:", StringComparison.Ordinal) ? id["custom:".Length..] : id.Trim();
        lock (_gate)
        {
            var list = LoadCustomServicesLocked();
            var removed = list.RemoveAll(s => string.Equals(s.Id, raw, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveCustomServicesLocked(list);
            return removed;
        }
    }

    public async Task<IReadOnlyList<CliToolStatus>> ListCliToolsAsync(bool forceRefresh = false, CancellationToken ct = default)
    {
        if (!forceRefresh && _cachedTools is not null && DateTimeOffset.UtcNow - _cachedToolsAt < TimeSpan.FromSeconds(60))
            return _cachedTools;

        var tasks = KnownCliTools.Select(async tool =>
        {
            var (code, stdout, stderr) = await RunProcessAsync(tool.Binary, [tool.VersionArg], _homeDir, TimeSpan.FromSeconds(2), ct);
            var installed = code == 0;
            var firstLine = (stdout + "\n" + stderr)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault();
            return new CliToolStatus(
                tool.Id,
                tool.Name,
                tool.Binary,
                installed,
                installed ? firstLine : null,
                installed && tool.UpdateCmd is not null,
                tool.Hint);
        });

        var resolved = await Task.WhenAll(tasks);
        _cachedTools = resolved;
        _cachedToolsAt = DateTimeOffset.UtcNow;
        return resolved;
    }

    public async Task<(bool Ok, string Output, IReadOnlyList<CliToolStatus> Tools)> UpdateCliToolAsync(string toolId, CancellationToken ct = default)
    {
        var tool = KnownCliTools.FirstOrDefault(t => string.Equals(t.Id, toolId?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (tool.Id is null || tool.UpdateCmd is null)
            return (false, $"Tool '{toolId}' does not have an automated updater.", await ListCliToolsAsync(false, ct));

        var (code, stdout, stderr) = await RunShellAsync(tool.UpdateCmd, _homeDir, TimeSpan.FromMinutes(4), ct);
        var refreshed = await ListCliToolsAsync(forceRefresh: true, ct);
        return (code == 0, CombineOutput(stdout, stderr, code == 0 ? $"Updated {tool.Name}." : $"Update exited with code {code}."), refreshed);
    }

    private List<ManagedServiceConfig> LoadCustomServices()
    {
        lock (_gate) return LoadCustomServicesLocked();
    }

    private List<ManagedServiceConfig> LoadCustomServicesLocked()
    {
        if (!File.Exists(_servicesPath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ManagedServiceConfig>>(File.ReadAllText(_servicesPath), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveCustomServicesLocked(List<ManagedServiceConfig> list)
    {
        var tmp = _servicesPath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, JsonOptions));
        File.Move(tmp, _servicesPath, overwrite: true);
    }

    private string ResolveWorkingDirectory(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured))
            return configured;
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(userHome) ? userHome : _homeDir;
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string CombineOutput(string stdout, string stderr, string fallback)
    {
        var merged = (stdout.Trim() + "\n" + stderr.Trim()).Trim();
        if (merged.Length == 0) return fallback;
        var lines = merged.Split('\n');
        return string.Join('\n', lines[^Math.Min(160, lines.Length)..]);
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> RunShellAsync(
        string command, string cwd, TimeSpan timeout, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
            return RunProcessAsync("cmd.exe", ["/c", command], cwd, timeout, ct);
        return RunProcessAsync("/bin/sh", ["-c", command], cwd, timeout, ct);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName, IReadOnlyList<string> args, string cwd, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo(fileName)
                {
                    WorkingDirectory = Directory.Exists(cwd) ? cwd : Path.GetTempPath(),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            foreach (var a in args) proc.StartInfo.ArgumentList.Add(a);
            if (!proc.Start()) return (-1, "", "Failed to start process.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);

            var outTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);
            await proc.WaitForExitAsync(timeoutCts.Token);
            return (proc.ExitCode, await outTask, await errTask);
        }
        catch (OperationCanceledException)
        {
            return (-1, "", "Operation timed out or cancelled.");
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
