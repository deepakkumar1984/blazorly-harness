using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Text;

namespace Blazorly.Harness.Web.Services;

public sealed record DaemonStatus(
    string Platform,
    string Kind,
    bool Supported,
    bool Installed,
    bool Running,
    bool LingerEnabled,
    string UnitPath,
    string ExecutablePath,
    string Host,
    int Port,
    string? Message);

/// <summary>
/// Installs, inspects, restarts, and tails logs for the persistent Blazorly OS user daemon
/// (<c>systemd --user</c> on Linux, <c>launchd</c> LaunchAgent on macOS, Scheduled Task on Windows),
/// mirroring <c>t3 service</c>.
/// </summary>
public sealed class ServiceDaemonManager
{
    public const string SystemdUnitName = "blazorly.service";
    public const string LaunchdLabel = "com.blazorly.harness";
    public const string WindowsTaskName = "BlazorlyHarness";

    private readonly string _homeDir;

    public ServiceDaemonManager(string? homeDirectory = null)
    {
        _homeDir = RemoteAccessStore.ResolveHomeDirectory(homeDirectory);
    }

    public static bool IsManagedServiceProcess =>
        string.Equals(Environment.GetEnvironmentVariable("BLAZORLY_MANAGED_SERVICE"), "1", StringComparison.Ordinal);

    public DaemonStatus GetStatus()
    {
        var (host, port) = ReadServiceEnv();
        var exe = ResolvePreferredLauncher();

        if (OperatingSystem.IsLinux())
        {
            var unitPath = GetSystemdUnitPath();
            var installed = File.Exists(unitPath);
            var active = installed && RunQuick("systemctl", "--user", "is-active", SystemdUnitName) is (0, var s, _)
                && s.Trim().Equals("active", StringComparison.OrdinalIgnoreCase);
            var linger = CheckLinuxLinger();
            var msg = !installed
                ? "Not installed. Install as a user service to stay online across SSH disconnects and reboots."
                : active
                    ? (linger ? "Running under systemd --user (linger enabled)." : "Running under systemd --user (run `loginctl enable-linger` so it survives logout).")
                    : "Installed, but currently stopped.";
            return new DaemonStatus("linux", "systemd-user", true, installed, active, linger, unitPath, exe, host, port, msg);
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistPath = GetLaunchdPlistPath();
            var installed = File.Exists(plistPath);
            var uid = GetUnixUid();
            var active = installed && RunQuick("launchctl", "print", $"gui/{uid}/{LaunchdLabel}") is (0, var stdout, _)
                && stdout.Contains("state = running", StringComparison.OrdinalIgnoreCase);
            var msg = !installed
                ? "Not installed. Install LaunchAgent to keep Blazorly running in the background."
                : active ? "Running under macOS launchd." : "LaunchAgent installed, currently not running.";
            return new DaemonStatus("darwin", "launchd", true, installed, active, true, plistPath, exe, host, port, msg);
        }

        if (OperatingSystem.IsWindows())
        {
            var scriptPath = Path.Combine(_homeDir, "run-service.cmd");
            var (code, stdout, _) = RunQuick("schtasks", "/Query", "/TN", WindowsTaskName);
            var installed = code == 0 && File.Exists(scriptPath);
            var active = installed && stdout.Contains("Running", StringComparison.OrdinalIgnoreCase);
            return new DaemonStatus("win32", "schtasks", true, installed, active, true, scriptPath, exe, host, port,
                installed ? "Registered in Windows Task Scheduler." : "Not installed.");
        }

        return new DaemonStatus("unknown", "none", false, false, false, false, "", exe, host, port, "Unsupported OS.");
    }

    public (bool Ok, string Output, DaemonStatus Status) Install(string host = "0.0.0.0", int port = 5080)
    {
        Directory.CreateDirectory(_homeDir);
        Directory.CreateDirectory(Path.Combine(_homeDir, "logs"));
        WriteServiceEnv(host, port);
        var exe = ResolvePreferredLauncher();
        var log = new StringBuilder();

        if (OperatingSystem.IsLinux())
        {
            var unitPath = GetSystemdUnitPath();
            Directory.CreateDirectory(Path.GetDirectoryName(unitPath)!);
            File.WriteAllText(unitPath, BuildSystemdUnit(exe, _homeDir, port, host));
            log.AppendLine($"Wrote {unitPath}");

            var reload = RunQuick("systemctl", "--user", "daemon-reload");
            if (reload.ExitCode != 0)
                return (false, $"{log}\nsystemctl --user daemon-reload failed: {reload.Stderr}".Trim(), GetStatus());

            var enable = RunQuick("systemctl", "--user", "enable", "--now", SystemdUnitName);
            if (enable.ExitCode != 0)
                return (false, $"{log}\nsystemctl --user enable --now failed: {enable.Stderr}".Trim(), GetStatus());

            var restart = RunQuick("systemctl", "--user", "restart", SystemdUnitName);
            if (restart.ExitCode != 0)
                log.AppendLine($"Note: restart returned {restart.ExitCode}: {restart.Stderr}");

            if (!CheckLinuxLinger())
            {
                var user = Environment.UserName;
                var linger = RunQuick("loginctl", "enable-linger", user);
                if (linger.ExitCode == 0)
                    log.AppendLine($"Enabled systemd linger for {user}.");
                else
                    log.AppendLine($"Tip: run `sudo loginctl enable-linger {user}` so the daemon stays alive after SSH logout.");
            }
            log.AppendLine("Blazorly systemd user service installed and started.");
            return (true, log.ToString().Trim(), GetStatus());
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistPath = GetLaunchdPlistPath();
            Directory.CreateDirectory(Path.GetDirectoryName(plistPath)!);
            File.WriteAllText(plistPath, BuildLaunchdPlist(exe, _homeDir, port, host));
            log.AppendLine($"Wrote {plistPath}");

            var uid = GetUnixUid();
            _ = RunQuick("launchctl", "bootout", $"gui/{uid}", plistPath);
            var boot = RunQuick("launchctl", "bootstrap", $"gui/{uid}", plistPath);
            if (boot.ExitCode != 0)
                return (false, $"{log}\nlaunchctl bootstrap failed: {boot.Stderr}".Trim(), GetStatus());
            _ = RunQuick("launchctl", "kickstart", "-k", $"gui/{uid}/{LaunchdLabel}");
            log.AppendLine("Blazorly LaunchAgent installed and started.");
            return (true, log.ToString().Trim(), GetStatus());
        }

        if (OperatingSystem.IsWindows())
        {
            var scriptPath = Path.Combine(_homeDir, "run-service.cmd");
            File.WriteAllText(scriptPath,
                $"@echo off\r\nset BLAZORLY_MANAGED_SERVICE=1\r\n\"{exe}\" serve --no-open --host {host} --port {port} >> \"{_homeDir}\\logs\\service.log\" 2>&1\r\n");
            var create = RunQuick("schtasks", "/Create", "/F", "/SC", "ONLOGON", "/TN", WindowsTaskName, "/TR", $"\"{scriptPath}\"");
            if (create.ExitCode != 0)
                return (false, $"schtasks /Create failed: {create.Stderr}", GetStatus());
            _ = RunQuick("schtasks", "/Run", "/TN", WindowsTaskName);
            return (true, "Registered and started Windows Scheduled Task BlazorlyHarness.", GetStatus());
        }

        return (false, "OS service installation is not supported on this platform.", GetStatus());
    }

    public (bool Ok, string Output, DaemonStatus Status) Uninstall()
    {
        if (OperatingSystem.IsLinux())
        {
            var unitPath = GetSystemdUnitPath();
            _ = RunQuick("systemctl", "--user", "disable", "--now", SystemdUnitName);
            if (File.Exists(unitPath)) File.Delete(unitPath);
            _ = RunQuick("systemctl", "--user", "daemon-reload");
            return (true, "Removed blazorly.service from systemd --user.", GetStatus());
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistPath = GetLaunchdPlistPath();
            var uid = GetUnixUid();
            _ = RunQuick("launchctl", "bootout", $"gui/{uid}", plistPath);
            if (File.Exists(plistPath)) File.Delete(plistPath);
            return (true, "Removed com.blazorly.harness LaunchAgent.", GetStatus());
        }

        if (OperatingSystem.IsWindows())
        {
            _ = RunQuick("schtasks", "/End", "/TN", WindowsTaskName);
            _ = RunQuick("schtasks", "/Delete", "/F", "/TN", WindowsTaskName);
            var scriptPath = Path.Combine(_homeDir, "run-service.cmd");
            if (File.Exists(scriptPath)) File.Delete(scriptPath);
            return (true, "Removed BlazorlyHarness Scheduled Task.", GetStatus());
        }

        return (false, "Unsupported OS.", GetStatus());
    }

    public (bool Ok, string Output, DaemonStatus Status) Control(string action)
    {
        var verb = action.Trim().ToLowerInvariant();
        if (verb is not ("start" or "stop" or "restart"))
            return (false, $"Unknown action '{action}'. Expected start, stop, or restart.", GetStatus());

        if (OperatingSystem.IsLinux())
        {
            var res = RunQuick("systemctl", "--user", verb, SystemdUnitName);
            var ok = res.ExitCode == 0;
            return (ok, ok ? $"systemd --user {verb} {SystemdUnitName}: OK" : res.Stderr.Trim(), GetStatus());
        }

        if (OperatingSystem.IsMacOS())
        {
            var plistPath = GetLaunchdPlistPath();
            var uid = GetUnixUid();
            if (verb == "stop")
            {
                var res = RunQuick("launchctl", "bootout", $"gui/{uid}", plistPath);
                return (res.ExitCode == 0, res.ExitCode == 0 ? "Stopped LaunchAgent." : res.Stderr.Trim(), GetStatus());
            }
            if (verb == "start")
            {
                _ = RunQuick("launchctl", "bootstrap", $"gui/{uid}", plistPath);
                var res = RunQuick("launchctl", "kickstart", $"gui/{uid}/{LaunchdLabel}");
                return (res.ExitCode == 0, res.ExitCode == 0 ? "Started LaunchAgent." : res.Stderr.Trim(), GetStatus());
            }
            var kick = RunQuick("launchctl", "kickstart", "-k", $"gui/{uid}/{LaunchdLabel}");
            return (kick.ExitCode == 0, kick.ExitCode == 0 ? "Restarted LaunchAgent." : kick.Stderr.Trim(), GetStatus());
        }

        if (OperatingSystem.IsWindows())
        {
            if (verb == "stop")
            {
                var res = RunQuick("schtasks", "/End", "/TN", WindowsTaskName);
                return (res.ExitCode == 0, res.Stdout + res.Stderr, GetStatus());
            }
            if (verb == "restart")
                _ = RunQuick("schtasks", "/End", "/TN", WindowsTaskName);
            var run = RunQuick("schtasks", "/Run", "/TN", WindowsTaskName);
            return (run.ExitCode == 0, run.Stdout + run.Stderr, GetStatus());
        }

        return (false, "Unsupported OS.", GetStatus());
    }

    public string ReadLogs(int lines = 120)
    {
        lines = Math.Clamp(lines, 10, 500);
        if (OperatingSystem.IsLinux())
        {
            var res = RunQuick("journalctl", "--user", "-u", SystemdUnitName, "-n", lines.ToString(CultureInfo.InvariantCulture), "--no-pager");
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout))
                return res.Stdout.Trim();
        }

        var logFile = Path.Combine(_homeDir, "logs", "service.log");
        if (File.Exists(logFile))
        {
            try
            {
                var all = File.ReadAllLines(logFile);
                return string.Join('\n', all[^Math.Min(lines, all.Length)..]);
            }
            catch (IOException ex)
            {
                return $"Could not read {logFile}: {ex.Message}";
            }
        }
        return "No service logs recorded yet.";
    }

    public static string BuildSystemdUnit(string executablePath, string homeDir, int port, string host)
    {
        var envFile = Path.Combine(homeDir, "service.env");
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(userHome)) userHome = homeDir;
        var pathEnv = $"{Path.Combine(userHome, ".local", "bin")}:{Path.Combine(userHome, ".dotnet")}:/usr/local/bin:/usr/bin:/bin";

        return $"""
            [Unit]
            Description=Blazorly Harness Remote Daemon
            After=network-online.target
            Wants=network-online.target

            [Service]
            Type=simple
            Environment=BLAZORLY_MANAGED_SERVICE=1
            Environment=BLAZORLY_HOME={homeDir}
            Environment=PATH={pathEnv}
            EnvironmentFile=-{envFile}
            WorkingDirectory={userHome}
            ExecStart="{executablePath}" serve --no-open --host {host} --port {port}
            Restart=always
            RestartSec=2

            [Install]
            WantedBy=default.target
            """ + "\n";
    }

    public static string BuildLaunchdPlist(string executablePath, string homeDir, int port, string host)
    {
        var logFile = SecurityElement.Escape(Path.Combine(homeDir, "logs", "service.log"));
        var escapedExe = SecurityElement.Escape(executablePath);
        var escapedHome = SecurityElement.Escape(homeDir);
        var escapedHost = SecurityElement.Escape(host);
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pathEnv = SecurityElement.Escape($"{Path.Combine(userHome, ".local", "bin")}:/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin");

        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{LaunchdLabel}</string>
              <key>ProgramArguments</key>
              <array>
                <string>{escapedExe}</string>
                <string>serve</string>
                <string>--no-open</string>
                <string>--host</string>
                <string>{escapedHost}</string>
                <string>--port</string>
                <string>{port}</string>
              </array>
              <key>EnvironmentVariables</key>
              <dict>
                <key>BLAZORLY_MANAGED_SERVICE</key>
                <string>1</string>
                <key>BLAZORLY_HOME</key>
                <string>{escapedHome}</string>
                <key>PATH</key>
                <string>{pathEnv}</string>
              </dict>
              <key>RunAtLoad</key>
              <true/>
              <key>KeepAlive</key>
              <true/>
              <key>StandardOutPath</key>
              <string>{logFile}</string>
              <key>StandardErrorPath</key>
              <string>{logFile}</string>
            </dict>
            </plist>
            """ + "\n";
    }

    private void WriteServiceEnv(string host, int port)
    {
        var envPath = Path.Combine(_homeDir, "service.env");
        File.WriteAllText(envPath, $"BLAZORLY_HOST={host}\nBLAZORLY_PORT={port}\n");
    }

    public (string Host, int Port) ReadServiceEnv()
    {
        var host = "0.0.0.0";
        var port = 5080;
        var envPath = Path.Combine(_homeDir, "service.env");
        if (!File.Exists(envPath)) return (host, port);
        try
        {
            foreach (var raw in File.ReadAllLines(envPath))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var eq = line.IndexOf('=');
                if (eq <= 0) continue;
                var k = line[..eq].Trim();
                var v = line[(eq + 1)..].Trim().Trim('"');
                if (k == "BLAZORLY_HOST" && v.Length > 0) host = v;
                else if (k == "BLAZORLY_PORT" && int.TryParse(v, out var p) && p is > 0 and < 65536) port = p;
            }
        }
        catch { }
        return (host, port);
    }

    public string ResolvePreferredLauncher()
    {
        var exeName = OperatingSystem.IsWindows() ? "blazorly.exe" : "blazorly";
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Prefer ~/.blazorly/app/current/blazorly or ~/.local/bin/blazorly so `blazorly update`
        // atomically updates the binary executed on the next daemon restart.
        var installedCurrent = Path.Combine(_homeDir, "app", "current", exeName);
        if (File.Exists(installedCurrent)) return installedCurrent;
        var userInstalled = Path.Combine(userHome, ".blazorly", "app", "current", exeName);
        if (File.Exists(userInstalled)) return userInstalled;
        var localBin = Path.Combine(userHome, ".local", "bin", exeName);
        if (File.Exists(localBin)) return localBin;
        return Environment.ProcessPath ?? exeName;
    }

    private static string GetSystemdUnitPath()
    {
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome))
            configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configHome, "systemd", "user", SystemdUnitName);
    }

    private static string GetLaunchdPlistPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", $"{LaunchdLabel}.plist");

    private static bool CheckLinuxLinger()
    {
        var res = RunQuick("loginctl", "show-user", Environment.UserName, "-p", "Linger");
        return res.ExitCode == 0 && res.Stdout.Contains("Linger=yes", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetUnixUid()
    {
        var res = RunQuick("id", "-u");
        return res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.Stdout) ? res.Stdout.Trim() : "501";
    }

    private static (int ExitCode, string Stdout, string Stderr) RunQuick(string fileName, params string[] args)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo(fileName)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            foreach (var a in args) proc.StartInfo.ArgumentList.Add(a);
            if (!proc.Start()) return (-1, "", "failed to start");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(10_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, "", "command timed out");
            }
            return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
