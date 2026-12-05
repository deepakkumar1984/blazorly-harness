using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Blazorly.Harness.Web.Services;

public sealed class DomainSetupState
{
    public string Mode { get; set; } = "none"; // "none" | "cloudflare" | "caddy" | "tailscale" | "custom"
    public string PublicUrl { get; set; } = "";
    public string CloudflareMode { get; set; } = "token"; // "token" | "quick"
    public string? CloudflareTunnelToken { get; set; }
    public string? CaddyEmail { get; set; }
    public bool TailscaleFunnel { get; set; }
    public bool Verified { get; set; }
    public long? VerifiedAtMs { get; set; }
    public string? VerificationMessage { get; set; }
}

public sealed record DomainStatusSnapshot(
    string Mode,
    string PublicUrl,
    string CloudflareMode,
    bool HasCloudflareToken,
    string? CaddyEmail,
    bool TailscaleFunnel,
    bool Verified,
    long? VerifiedAtMs,
    string? VerificationMessage,
    bool CloudflaredInstalled,
    string? CloudflaredVersion,
    bool TunnelRunning,
    bool CaddyInstalled,
    bool TailscaleInstalled,
    string? TailscaleDnsName,
    string CaddyfilePreview,
    string NginxConfigPreview,
    bool RelayDaemonInstalled,
    bool RelayDaemonRunning,
    int RelayDaemonPort);

/// <summary>
/// Manages custom domain setup, Cloudflare Tunnel (<c>cloudflared</c> install + background service
/// or quick <c>trycloudflare.com</c> tunnel), Caddy Auto-HTTPS config, Tailscale Serve/Funnel,
/// live domain/TLS reachability checks, and an optional background <c>blazorly relay</c> service.
/// </summary>
public sealed class DomainAndTunnelManager
{
    public const string CloudflaredUnitName = "blazorly-cloudflared.service";
    public const string CloudflaredLaunchdLabel = "com.blazorly.cloudflared";
    public const string RelayUnitName = "blazorly-relay.service";
    public const string RelayLaunchdLabel = "com.blazorly.relay";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly Regex QuickTunnelUrlRegex = new(
        @"https://[a-z0-9-]+\.trycloudflare\.com",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly Lock _gate = new();
    private readonly string _homeDir;
    private readonly string _statePath;
    private readonly IHttpClientFactory _httpFactory;
    private DomainSetupState _state;

    public DomainAndTunnelManager(IHttpClientFactory httpFactory, string? homeDirectory = null)
    {
        _httpFactory = httpFactory;
        _homeDir = RemoteAccessStore.ResolveHomeDirectory(homeDirectory);
        Directory.CreateDirectory(_homeDir);
        Directory.CreateDirectory(Path.Combine(_homeDir, "logs"));
        _statePath = Path.Combine(_homeDir, "domain.json");
        _state = Load(_statePath);
    }

    public string PublicUrl
    {
        get { lock (_gate) return _state.PublicUrl; }
    }

    public DomainStatusSnapshot GetStatus(int localPort = 5080)
    {
        DomainSetupState snap;
        lock (_gate)
        {
            // Refresh quick tunnel URL from log if quick mode is active
            if (_state.Mode == "cloudflare" && _state.CloudflareMode == "quick" && string.IsNullOrWhiteSpace(_state.PublicUrl))
            {
                var detected = TryExtractQuickTunnelUrl();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    _state.PublicUrl = detected;
                    SaveLocked();
                }
            }
            snap = Clone(_state);
        }

        var cfExe = ResolveCloudflaredBinary();
        var cfInstalled = cfExe is not null;
        string? cfVersion = null;
        if (cfInstalled)
        {
            var v = RunQuick(cfExe!, "--version");
            if (v.ExitCode == 0) cfVersion = FirstLine(v.Stdout + "\n" + v.Stderr);
        }

        var caddyCheck = RunQuick("caddy", "version");
        var caddyInstalled = caddyCheck.ExitCode == 0;

        var tsCheck = RunQuick("tailscale", "version");
        var tsInstalled = tsCheck.ExitCode == 0;
        var tsDns = RemoteAccessStore.DiscoverEndpoints(localPort).FirstOrDefault(e => e.Kind == "tailscale" && e.Host.Contains('.'))?.Host;

        var hostForPreview = ExtractHostname(snap.PublicUrl) ?? "code.yourdomain.com";
        var (relayInstalled, relayRunning, relayPort) = GetRelayDaemonStatus();

        return new DomainStatusSnapshot(
            Mode: snap.Mode,
            PublicUrl: snap.PublicUrl,
            CloudflareMode: snap.CloudflareMode,
            HasCloudflareToken: !string.IsNullOrWhiteSpace(snap.CloudflareTunnelToken),
            CaddyEmail: snap.CaddyEmail,
            TailscaleFunnel: snap.TailscaleFunnel,
            Verified: snap.Verified,
            VerifiedAtMs: snap.VerifiedAtMs,
            VerificationMessage: snap.VerificationMessage,
            CloudflaredInstalled: cfInstalled,
            CloudflaredVersion: cfVersion,
            TunnelRunning: IsCloudflaredRunning(),
            CaddyInstalled: caddyInstalled,
            TailscaleInstalled: tsInstalled,
            TailscaleDnsName: tsDns,
            CaddyfilePreview: BuildCaddyfile(hostForPreview, localPort, snap.CaddyEmail),
            NginxConfigPreview: BuildNginxConfig(hostForPreview, localPort),
            RelayDaemonInstalled: relayInstalled,
            RelayDaemonRunning: relayRunning,
            RelayDaemonPort: relayPort);
    }

    public async Task<(bool Ok, string Message, DomainStatusSnapshot Status)> InstallCloudflaredAsync(int localPort = 5080, CancellationToken ct = default)
    {
        if (ResolveCloudflaredBinary() is { } existing)
            return (true, $"cloudflared is already installed at {existing}.", GetStatus(localPort));

        var binDir = OperatingSystem.IsWindows()
            ? Path.Combine(_homeDir, "bin")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        Directory.CreateDirectory(binDir);

        try
        {
            if (OperatingSystem.IsMacOS())
            {
                var brew = RunQuick("brew", "install", "cloudflared");
                if (brew.ExitCode == 0 && ResolveCloudflaredBinary() is not null)
                    return (true, "Installed cloudflared via Homebrew.", GetStatus(localPort));
            }

            var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "amd64";
            string downloadUrl;
            string targetFile;

            if (OperatingSystem.IsLinux())
            {
                downloadUrl = $"https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-linux-{arch}";
                targetFile = Path.Combine(binDir, "cloudflared");
            }
            else if (OperatingSystem.IsWindows())
            {
                downloadUrl = "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";
                targetFile = Path.Combine(binDir, "cloudflared.exe");
            }
            else
            {
                return (false, "Automatic download on macOS requires Homebrew (`brew install cloudflared`).", GetStatus(localPort));
            }

            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromMinutes(3);
            var bytes = await client.GetByteArrayAsync(downloadUrl, ct);
            var tmp = targetFile + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tmp,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            File.Move(tmp, targetFile, overwrite: true);
            return (true, $"Installed cloudflared to {targetFile}.", GetStatus(localPort));
        }
        catch (Exception ex)
        {
            return (false, $"Failed to install cloudflared: {ex.Message}", GetStatus(localPort));
        }
    }

    public async Task<(bool Ok, string Message, DomainStatusSnapshot Status)> ConfigureAndStartCloudflareAsync(
        string cloudflareMode,
        string? publicUrl,
        string? tunnelToken,
        int localPort = 5080,
        CancellationToken ct = default)
    {
        var cfExe = ResolveCloudflaredBinary();
        if (cfExe is null)
            return (false, "cloudflared is not installed yet. Click 'Install cloudflared' first.", GetStatus(localPort));

        var mode = string.Equals(cloudflareMode, "quick", StringComparison.OrdinalIgnoreCase) ? "quick" : "token";
        string? effectiveToken;

        lock (_gate)
        {
            effectiveToken = !string.IsNullOrWhiteSpace(tunnelToken) ? tunnelToken.Trim() : _state.CloudflareTunnelToken;
            if (mode == "token" && string.IsNullOrWhiteSpace(effectiveToken))
                return (false, "Paste your Cloudflare Tunnel token (from Zero Trust → Networks → Tunnels).", GetStatus(localPort));

            _state.Mode = "cloudflare";
            _state.CloudflareMode = mode;
            if (!string.IsNullOrWhiteSpace(tunnelToken))
                _state.CloudflareTunnelToken = tunnelToken.Trim();
            if (mode == "token" && !string.IsNullOrWhiteSpace(publicUrl))
                _state.PublicUrl = NormalizePublicUrl(publicUrl);
            else if (mode == "quick")
                _state.PublicUrl = "";
            _state.Verified = false;
            SaveLocked();
        }

        StopCloudflaredProcessAndUnits();

        var logPath = Path.Combine(_homeDir, "logs", "cloudflared.log");
        try { if (File.Exists(logPath)) File.Delete(logPath); } catch { }

        if (mode == "token")
        {
            var envFile = Path.Combine(_homeDir, "cloudflared.env");
            WriteSecretFile(envFile, $"TUNNEL_TOKEN={effectiveToken}\n");

            if (OperatingSystem.IsLinux() && IsSystemdUserAvailable())
            {
                var unitPath = GetSystemdUnitPath(CloudflaredUnitName);
                Directory.CreateDirectory(Path.GetDirectoryName(unitPath)!);
                File.WriteAllText(unitPath, $"""
                    [Unit]
                    Description=Blazorly Cloudflare Domain Tunnel
                    After=network-online.target

                    [Service]
                    Type=simple
                    EnvironmentFile={envFile}
                    ExecStart="{cfExe}" tunnel --no-autoupdate run
                    Restart=always
                    RestartSec=3

                    [Install]
                    WantedBy=default.target
                    """ + "\n");
                _ = RunQuick("systemctl", "--user", "daemon-reload");
                var en = RunQuick("systemctl", "--user", "enable", "--now", CloudflaredUnitName);
                _ = RunQuick("systemctl", "--user", "restart", CloudflaredUnitName);
                if (en.ExitCode == 0)
                    return (true, "Cloudflare Tunnel service installed and running.", GetStatus(localPort));
            }

            // Fallback detached background process (works in containers, macOS, Windows)
            StartDetachedCloudflared(cfExe, ["tunnel", "--no-autoupdate", "run"], effectiveToken, logPath);
            await Task.Delay(1200, ct);
            return (IsCloudflaredRunning(), "Started Cloudflare Tunnel in the background.", GetStatus(localPort));
        }
        else
        {
            // Quick trycloudflare.com tunnel
            StartDetachedCloudflared(cfExe, ["tunnel", "--no-autoupdate", "--url", $"http://127.0.0.1:{localPort}"], null, logPath);
            string? quickUrl = null;
            for (var i = 0; i < 24; i++)
            {
                await Task.Delay(500, ct);
                quickUrl = TryExtractQuickTunnelUrl();
                if (!string.IsNullOrWhiteSpace(quickUrl)) break;
            }

            if (!string.IsNullOrWhiteSpace(quickUrl))
            {
                lock (_gate)
                {
                    _state.PublicUrl = quickUrl;
                    _state.Verified = true;
                    _state.VerifiedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _state.VerificationMessage = $"Live temporary HTTPS tunnel: {quickUrl}";
                    SaveLocked();
                }
                return (true, $"Quick HTTPS tunnel active at {quickUrl}", GetStatus(localPort));
            }
            return (IsCloudflaredRunning(), "Quick tunnel started — check status in a moment for the public URL.", GetStatus(localPort));
        }
    }

    public (bool Ok, string Message, DomainStatusSnapshot Status) StopOrUninstallTunnel(bool clearConfig, int localPort = 5080)
    {
        StopCloudflaredProcessAndUnits();
        if (clearConfig)
        {
            lock (_gate)
            {
                _state.Mode = "none";
                _state.PublicUrl = "";
                _state.CloudflareTunnelToken = null;
                _state.Verified = false;
                _state.VerificationMessage = null;
                SaveLocked();
            }
            var envFile = Path.Combine(_homeDir, "cloudflared.env");
            try { if (File.Exists(envFile)) File.Delete(envFile); } catch { }
        }
        return (true, clearConfig ? "Disconnected domain and uninstalled tunnel service." : "Stopped tunnel service.", GetStatus(localPort));
    }

    public (bool Ok, string Message, DomainStatusSnapshot Status) ConfigureCaddyDomain(
        string domainOrUrl,
        string? email,
        bool startManagedCaddy,
        int localPort = 5080)
    {
        var normalizedUrl = NormalizePublicUrl(domainOrUrl);
        var host = ExtractHostname(normalizedUrl);
        if (string.IsNullOrWhiteSpace(host))
            return (false, "Enter a valid domain name (e.g. code.yourdomain.com).", GetStatus(localPort));

        var caddyContent = BuildCaddyfile(host, localPort, email);
        var caddyPath = Path.Combine(_homeDir, "Caddyfile");
        File.WriteAllText(caddyPath, caddyContent);

        lock (_gate)
        {
            _state.Mode = "caddy";
            _state.PublicUrl = $"https://{host}";
            _state.CaddyEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
            _state.Verified = false;
            SaveLocked();
        }

        if (startManagedCaddy)
        {
            var reload = RunQuick("caddy", "reload", "--config", caddyPath);
            if (reload.ExitCode != 0)
            {
                var start = RunQuick("caddy", "start", "--config", caddyPath);
                if (start.ExitCode != 0)
                {
                    return (false,
                        $"Wrote {caddyPath}, but Caddy could not bind 80/443 directly ({FirstLine(start.Stderr)}). Run: sudo cp \"{caddyPath}\" /etc/caddy/Caddyfile && sudo systemctl reload caddy",
                        GetStatus(localPort));
                }
            }
            return (true, $"Caddy configured and running for https://{host}.", GetStatus(localPort));
        }

        return (true, $"Saved {caddyPath} and set public domain to https://{host}.", GetStatus(localPort));
    }

    public (bool Ok, string Message, DomainStatusSnapshot Status) ConfigureTailscaleDomain(bool funnel, int localPort = 5080)
    {
        var verb = funnel ? "funnel" : "serve";
        var res = RunQuick("tailscale", verb, "--bg", localPort.ToString(CultureInfo.InvariantCulture));
        if (res.ExitCode != 0)
            return (false, $"tailscale {verb} failed: {FirstLine(res.Stderr + "\n" + res.Stdout)}", GetStatus(localPort));

        var dns = RemoteAccessStore.DiscoverEndpoints(localPort)
            .FirstOrDefault(e => e.Kind == "tailscale" && e.Host.Contains('.'))?.Host;
        var url = !string.IsNullOrWhiteSpace(dns) ? $"https://{dns}" : "";

        lock (_gate)
        {
            _state.Mode = "tailscale";
            _state.TailscaleFunnel = funnel;
            if (!string.IsNullOrEmpty(url)) _state.PublicUrl = url;
            _state.Verified = !string.IsNullOrEmpty(url);
            _state.VerifiedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _state.VerificationMessage = string.IsNullOrEmpty(url) ? $"Tailscale {verb} enabled." : $"Active at {url}";
            SaveLocked();
        }
        return (true, string.IsNullOrEmpty(url) ? $"Enabled tailscale {verb}." : $"Enabled Tailscale HTTPS at {url}", GetStatus(localPort));
    }

    public (bool Ok, string Message, DomainStatusSnapshot Status) DisableTailscaleDomain(int localPort = 5080)
    {
        _ = RunQuick("tailscale", "funnel", "reset");
        _ = RunQuick("tailscale", "serve", "reset");
        lock (_gate)
        {
            if (_state.Mode == "tailscale")
            {
                _state.Mode = "none";
                _state.PublicUrl = "";
                _state.Verified = false;
                SaveLocked();
            }
        }
        return (true, "Disabled Tailscale Serve/Funnel.", GetStatus(localPort));
    }

    public (bool Ok, string Message, DomainStatusSnapshot Status) SaveCustomDomain(string publicUrl, int localPort = 5080)
    {
        if (string.IsNullOrWhiteSpace(publicUrl))
        {
            lock (_gate)
            {
                _state.Mode = "none";
                _state.PublicUrl = "";
                _state.Verified = false;
                _state.VerificationMessage = null;
                SaveLocked();
            }
            return (true, "Cleared custom domain.", GetStatus(localPort));
        }

        var normalized = NormalizePublicUrl(publicUrl);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out _))
            return (false, "Enter a valid URL such as https://code.yourdomain.com", GetStatus(localPort));

        lock (_gate)
        {
            _state.Mode = "custom";
            _state.PublicUrl = normalized;
            _state.Verified = false;
            _state.VerificationMessage = "Saved. Click 'Verify Domain' to test HTTPS routing.";
            SaveLocked();
        }
        return (true, $"Saved public domain {normalized}.", GetStatus(localPort));
    }

    public async Task<(bool Ok, string Message, DomainStatusSnapshot Status)> VerifyDomainAsync(
        string expectedEnvironmentId,
        int localPort = 5080,
        CancellationToken ct = default)
    {
        string url;
        lock (_gate) url = _state.PublicUrl;
        if (string.IsNullOrWhiteSpace(url))
            return (false, "No public domain URL is configured yet.", GetStatus(localPort));

        try
        {
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);
            using var res = await client.GetAsync($"{url.TrimEnd('/')}/api/auth.status", ct);
            if (!res.IsSuccessStatusCode)
            {
                var failMsg = $"{url} returned HTTP {(int)res.StatusCode}. Check DNS or proxy upstream.";
                UpdateVerification(false, failMsg);
                return (false, failMsg, GetStatus(localPort));
            }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var remoteEnvId = doc.RootElement.TryGetProperty("environmentId", out var eid) ? eid.GetString() : null;
            if (!string.Equals(remoteEnvId, expectedEnvironmentId, StringComparison.OrdinalIgnoreCase))
            {
                var mismatch = $"{url} answered, but routed to a different server ({remoteEnvId ?? "unknown"}).";
                UpdateVerification(false, mismatch);
                return (false, mismatch, GetStatus(localPort));
            }

            var okMsg = $"Verified! {url} securely routes to this Blazorly server.";
            UpdateVerification(true, okMsg);
            return (true, okMsg, GetStatus(localPort));
        }
        catch (Exception ex)
        {
            var errMsg = $"Could not reach {url}: {ex.Message}";
            UpdateVerification(false, errMsg);
            return (false, errMsg, GetStatus(localPort));
        }
    }

    public string ReadTunnelLogs(int lines = 100)
    {
        lines = Math.Clamp(lines, 10, 400);
        if (OperatingSystem.IsLinux() && IsSystemdUserAvailable())
        {
            var j = RunQuick("journalctl", "--user", "-u", CloudflaredUnitName, "-n", lines.ToString(CultureInfo.InvariantCulture), "--no-pager");
            if (j.ExitCode == 0 && !string.IsNullOrWhiteSpace(j.Stdout))
                return j.Stdout.Trim();
        }
        var logPath = Path.Combine(_homeDir, "logs", "cloudflared.log");
        if (File.Exists(logPath))
        {
            var all = File.ReadAllLines(logPath);
            return string.Join('\n', all[^Math.Min(lines, all.Length)..]);
        }
        return "No tunnel logs recorded yet.";
    }

    // ---- Optional Self-Hosted `blazorly relay` Background Service ----

    public (bool Ok, string Message, DomainStatusSnapshot Status) ControlRelayDaemon(string action, int relayPort = 5090, int localPort = 5080)
    {
        var verb = action.Trim().ToLowerInvariant();
        var launcher = new ServiceDaemonManager(_homeDir).ResolvePreferredLauncher();
        var pidFile = Path.Combine(_homeDir, "relay-daemon.pid");
        var logFile = Path.Combine(_homeDir, "logs", "relay.log");

        if (verb == "install" || verb == "start")
        {
            File.WriteAllText(Path.Combine(_homeDir, "relay.port"), relayPort.ToString(CultureInfo.InvariantCulture));
            if (OperatingSystem.IsLinux() && IsSystemdUserAvailable())
            {
                var unitPath = GetSystemdUnitPath(RelayUnitName);
                Directory.CreateDirectory(Path.GetDirectoryName(unitPath)!);
                File.WriteAllText(unitPath, $"""
                    [Unit]
                    Description=Blazorly Connect Self-Hosted Relay Server
                    After=network-online.target

                    [Service]
                    Type=simple
                    Environment=BLAZORLY_HOME={_homeDir}
                    ExecStart="{launcher}" relay --host 0.0.0.0 --port {relayPort}
                    Restart=always
                    RestartSec=2

                    [Install]
                    WantedBy=default.target
                    """ + "\n");
                _ = RunQuick("systemctl", "--user", "daemon-reload");
                var en = RunQuick("systemctl", "--user", "enable", "--now", RelayUnitName);
                _ = RunQuick("systemctl", "--user", "restart", RelayUnitName);
                if (en.ExitCode == 0)
                    return (true, $"Installed & started Blazorly Relay service on port {relayPort}.", GetStatus(localPort));
            }

            StopPidFile(pidFile);
            StartDetachedProcess(launcher, ["relay", "--host", "0.0.0.0", "--port", relayPort.ToString(CultureInfo.InvariantCulture)], pidFile, logFile, null);
            return (true, $"Started Blazorly Relay server on port {relayPort}.", GetStatus(localPort));
        }

        if (verb == "uninstall" || verb == "stop")
        {
            if (OperatingSystem.IsLinux())
            {
                _ = RunQuick("systemctl", "--user", "disable", "--now", RelayUnitName);
                var unitPath = GetSystemdUnitPath(RelayUnitName);
                if (verb == "uninstall" && File.Exists(unitPath))
                {
                    File.Delete(unitPath);
                    _ = RunQuick("systemctl", "--user", "daemon-reload");
                }
            }
            StopPidFile(pidFile);
            return (true, verb == "uninstall" ? "Uninstalled Blazorly Relay service." : "Stopped Blazorly Relay service.", GetStatus(localPort));
        }

        return (false, $"Unknown relay daemon action '{action}'.", GetStatus(localPort));
    }

    public static string BuildCaddyfile(string hostname, int localPort, string? email)
    {
        var globalBlock = string.IsNullOrWhiteSpace(email) ? "" : $"{{\n    email {email.Trim()}\n}}\n\n";
        return $"{globalBlock}{hostname} {{\n    reverse_proxy 127.0.0.1:{localPort}\n}}\n";
    }

    public static string BuildNginxConfig(string hostname, int localPort) => $$"""
        server {
            listen 443 ssl http2;
            server_name {{hostname}};

            # Managed by Certbot or your TLS certificates
            # ssl_certificate /etc/letsencrypt/live/{{hostname}}/fullchain.pem;
            # ssl_certificate_key /etc/letsencrypt/live/{{hostname}}/privkey.pem;

            location / {
                proxy_pass http://127.0.0.1:{{localPort}};
                proxy_http_version 1.1;
                proxy_set_header Upgrade $http_upgrade;
                proxy_set_header Connection "upgrade";
                proxy_set_header Host $host;
                proxy_set_header X-Real-IP $remote_addr;
                proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
                proxy_set_header X-Forwarded-Proto $scheme;
                proxy_read_timeout 3600s;
            }
        }
        """;

    public static string NormalizePublicUrl(string raw)
    {
        var trimmed = raw.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed)) return "";
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "https://" + trimmed;
        }
        return trimmed;
    }

    private static string? ExtractHostname(string? urlOrHost)
    {
        if (string.IsNullOrWhiteSpace(urlOrHost)) return null;
        var normalized = NormalizePublicUrl(urlOrHost);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ? uri.Host : null;
    }

    private void UpdateVerification(bool ok, string msg)
    {
        lock (_gate)
        {
            _state.Verified = ok;
            _state.VerifiedAtMs = ok ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : _state.VerifiedAtMs;
            _state.VerificationMessage = msg;
            SaveLocked();
        }
    }

    private string? ResolveCloudflaredBinary()
    {
        var exe = OperatingSystem.IsWindows() ? "cloudflared.exe" : "cloudflared";
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", exe),
            Path.Combine(_homeDir, "bin", exe),
            "/opt/homebrew/bin/cloudflared",
            "/usr/local/bin/cloudflared",
            "/usr/bin/cloudflared",
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var p = Path.Combine(dir, exe);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private bool IsCloudflaredRunning()
    {
        if (OperatingSystem.IsLinux() && IsSystemdUserAvailable())
        {
            var r = RunQuick("systemctl", "--user", "is-active", CloudflaredUnitName);
            if (r.ExitCode == 0 && r.Stdout.Trim().Equals("active", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return IsPidAlive(Path.Combine(_homeDir, "cloudflared.pid"));
    }

    private (bool Installed, bool Running, int Port) GetRelayDaemonStatus()
    {
        var port = 5090;
        var portFile = Path.Combine(_homeDir, "relay.port");
        if (File.Exists(portFile) && int.TryParse(File.ReadAllText(portFile).Trim(), out var p)) port = p;

        if (OperatingSystem.IsLinux() && IsSystemdUserAvailable())
        {
            var unitPath = GetSystemdUnitPath(RelayUnitName);
            if (File.Exists(unitPath))
            {
                var r = RunQuick("systemctl", "--user", "is-active", RelayUnitName);
                return (true, r.ExitCode == 0 && r.Stdout.Trim().Equals("active", StringComparison.OrdinalIgnoreCase), port);
            }
        }
        var pidAlive = IsPidAlive(Path.Combine(_homeDir, "relay-daemon.pid"));
        return (pidAlive, pidAlive, port);
    }

    private void StopCloudflaredProcessAndUnits()
    {
        if (OperatingSystem.IsLinux())
        {
            _ = RunQuick("systemctl", "--user", "disable", "--now", CloudflaredUnitName);
            var unitPath = GetSystemdUnitPath(CloudflaredUnitName);
            if (File.Exists(unitPath))
            {
                try { File.Delete(unitPath); } catch { }
                _ = RunQuick("systemctl", "--user", "daemon-reload");
            }
        }
        StopPidFile(Path.Combine(_homeDir, "cloudflared.pid"));
    }

    private void StartDetachedCloudflared(string cfExe, IReadOnlyList<string> args, string? tunnelToken, string logPath)
    {
        var env = tunnelToken is not null
            ? new Dictionary<string, string> { ["TUNNEL_TOKEN"] = tunnelToken }
            : null;
        StartDetachedProcess(cfExe, args, Path.Combine(_homeDir, "cloudflared.pid"), logPath, env);
    }

    private static void StartDetachedProcess(
        string exe,
        IReadOnlyList<string> args,
        string pidFile,
        string logFile,
        Dictionary<string, string>? extraEnv)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            if (extraEnv is not null)
                foreach (var (k, v) in extraEnv) psi.Environment[k] = v;
            var proc = Process.Start(psi);
            if (proc is not null) File.WriteAllText(pidFile, proc.Id.ToString(CultureInfo.InvariantCulture));
            return;
        }

        // Unix detached background launcher writing PID + redirecting output cleanly to logFile
        var psiUnix = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psiUnix.ArgumentList.Add("-c");
        psiUnix.ArgumentList.Add("nohup \"$1\" $(shift; for a in \"$@\"; do printf '%s ' \"$a\"; done) >> \"$BLAZORLY_BG_LOG\" 2>&1 </dev/null & echo $! > \"$BLAZORLY_BG_PID\"");
        // Safer positional exec without word-splitting:
        psiUnix.ArgumentList.Clear();
        psiUnix.ArgumentList.Add("-c");
        psiUnix.ArgumentList.Add("log=\"$1\"; pid=\"$2\"; shift 2; nohup \"$@\" >> \"$log\" 2>&1 </dev/null & echo $! > \"$pid\"");
        psiUnix.ArgumentList.Add("sh");
        psiUnix.ArgumentList.Add(logFile);
        psiUnix.ArgumentList.Add(pidFile);
        psiUnix.ArgumentList.Add(exe);
        foreach (var a in args) psiUnix.ArgumentList.Add(a);

        if (extraEnv is not null)
            foreach (var (k, v) in extraEnv) psiUnix.Environment[k] = v;

        using var starter = Process.Start(psiUnix);
        starter?.WaitForExit(3000);
    }

    private static bool IsPidAlive(string pidFile)
    {
        if (!File.Exists(pidFile)) return false;
        if (!int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid) || pid <= 0) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void StopPidFile(string pidFile)
    {
        if (!File.Exists(pidFile)) return;
        if (int.TryParse(File.ReadAllText(pidFile).Trim(), out var pid) && pid > 0)
        {
            try
            {
                using var proc = Process.GetProcessById(pid);
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
            catch { }
        }
        try { File.Delete(pidFile); } catch { }
    }

    private string? TryExtractQuickTunnelUrl()
    {
        var logPath = Path.Combine(_homeDir, "logs", "cloudflared.log");
        if (!File.Exists(logPath)) return null;
        try
        {
            var text = File.ReadAllText(logPath);
            var m = QuickTunnelUrlRegex.Matches(text);
            return m.Count > 0 ? m[^1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsSystemdUserAvailable()
    {
        if (!OperatingSystem.IsLinux()) return false;
        var r = RunQuick("systemctl", "--user", "show-environment");
        return r.ExitCode == 0;
    }

    private static string GetSystemdUnitPath(string unitName)
    {
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome))
            configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configHome, "systemd", "user", unitName);
    }

    private static DomainSetupState Load(string path)
    {
        if (!File.Exists(path)) return new DomainSetupState();
        try
        {
            return JsonSerializer.Deserialize<DomainSetupState>(File.ReadAllText(path), JsonOptions) ?? new DomainSetupState();
        }
        catch
        {
            return new DomainSetupState();
        }
    }

    private void SaveLocked() => WriteSecretFile(_statePath, JsonSerializer.Serialize(_state, JsonOptions));

    private static void WriteSecretFile(string path, string content)
    {
        var tmp = path + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        File.WriteAllText(tmp, content);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static DomainSetupState Clone(DomainSetupState s) => new()
    {
        Mode = s.Mode,
        PublicUrl = s.PublicUrl,
        CloudflareMode = s.CloudflareMode,
        CloudflareTunnelToken = s.CloudflareTunnelToken,
        CaddyEmail = s.CaddyEmail,
        TailscaleFunnel = s.TailscaleFunnel,
        Verified = s.Verified,
        VerifiedAtMs = s.VerifiedAtMs,
        VerificationMessage = s.VerificationMessage,
    };

    private static string FirstLine(string s) =>
        s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";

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
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(15_000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, "", "timed out");
            }
            return (proc.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
