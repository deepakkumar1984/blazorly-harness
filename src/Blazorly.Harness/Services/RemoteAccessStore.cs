using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Blazorly.Harness.Services;

public sealed record PairedDeviceRecord(
    string Id,
    string Name,
    string Platform,
    string TokenHash,
    long CreatedAtMs,
    long LastSeenAtMs);

public sealed record RelayConnectionConfig(
    string RelayUrl,
    string AccountToken,
    string AccountLabel,
    bool Enabled,
    long LinkedAtMs);

public sealed record PairingInviteRecord(
    string CodeHash,
    string BaseUrl,
    long CreatedAtMs,
    long ExpiresAtMs);

public sealed class RemoteAccessState
{
    public string EnvironmentId { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string HostToken { get; set; } = "";
    public bool RequireApproval { get; set; }
    public List<PairedDeviceRecord> PairedDevices { get; set; } = [];
    public List<PairingInviteRecord> PairingInvites { get; set; } = [];
    public RelayConnectionConfig? Relay { get; set; }
}

public sealed record PairingInvite(
    string Code,
    string NormalizedCode,
    string BaseUrl,
    string WebPairUrl,
    string DeepLink,
    string QrSvg,
    long ExpiresAtMs);

public sealed record PendingDeviceApproval(
    string RequestId,
    string UserCode,
    string NormalizedCode,
    string DeviceName,
    string Platform,
    string PollSecretHash,
    long CreatedAtMs,
    long ExpiresAtMs,
    string Status,
    string? IssuedToken = null,
    string? DeviceId = null);

public sealed record DiscoveredEndpoint(string Kind, string Label, string Url, string Host);

/// <summary>
/// Persistent host identity, revocable paired-device tokens, short-lived QR pairing invites,
/// 6-digit device approval requests, and Relay ("Blazorly Connect") credentials stored under
/// <c>&lt;BLAZORLY_HOME&gt;/remote.json</c>.
/// </summary>
public sealed class RemoteAccessStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private RemoteAccessState _state;
    private readonly Dictionary<string, PendingDeviceApproval> _approvals = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastSeenFlush = DateTimeOffset.MinValue;

    public RemoteAccessStore(string? homeDirectory = null)
    {
        HomeDirectory = ResolveHomeDirectory(homeDirectory);
        Directory.CreateDirectory(HomeDirectory);
        _filePath = Path.Combine(HomeDirectory, "remote.json");
        using (AcquireStateLock())
        {
            _state = LoadOrInitialize(_filePath);
        }
    }

    public string HomeDirectory { get; }

    public string EnvironmentId { get { lock (_gate) return _state.EnvironmentId; } }
    public string MachineName { get { lock (_gate) return _state.MachineName; } }
    public string HostToken { get { lock (_gate) return _state.HostToken; } }
    public bool RequireApproval { get { lock (_gate) return _state.RequireApproval; } }
    public RelayConnectionConfig? Relay { get { lock (_gate) return _state.Relay; } }

    public event Action? Changed;

    public static string ResolveHomeDirectory(string? explicitHome = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitHome))
            return Path.GetFullPath(explicitHome);
        if (Environment.GetEnvironmentVariable("BLAZORLY_HOME") is { Length: > 0 } envHome)
            return Path.GetFullPath(envHome);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blazorly");
    }

    /// <summary>Reloads disk state so changes made by CLI commands (`blazorly login`, `blazorly devices`)
    /// are picked up live by a running daemon.</summary>
    public void ReloadFromDisk()
    {
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
        }
    }

    public IReadOnlyList<PairedDeviceRecord> ListDevices()
    {
        lock (_gate)
        {
            ReloadFromDiskLocked();
            return _state.PairedDevices
                .OrderByDescending(d => d.LastSeenAtMs)
                .ToList();
        }
    }

    public IReadOnlyList<PendingDeviceApproval> ListPendingApprovals()
    {
        lock (_gate)
        {
            PruneExpiredLocked();
            return _approvals.Values
                .Where(a => a.Status == "pending")
                .OrderByDescending(a => a.CreatedAtMs)
                .Select(a => a with { PollSecretHash = "", IssuedToken = null })
                .ToList();
        }
    }

    public void UpdateSettings(string? machineName, bool? requireApproval)
    {
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            if (!string.IsNullOrWhiteSpace(machineName))
                _state.MachineName = machineName.Trim();
            if (requireApproval.HasValue)
                _state.RequireApproval = requireApproval.Value;
            SaveLocked();
        }
        Changed?.Invoke();
    }

    public string RotateHostToken()
    {
        string token;
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            token = GenerateRandomToken();
            _state.HostToken = token;
            SaveLocked();
        }
        Changed?.Invoke();
        return token;
    }

    public void SetRelayConfig(RelayConnectionConfig? config)
    {
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            _state.Relay = config;
            SaveLocked();
        }
        Changed?.Invoke();
    }

    /// <summary>Validates either the host token or any active paired-device token.</summary>
    public bool ValidateToken(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        var trimmed = candidate.Trim();
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            if (FixedEquals(trimmed, _state.HostToken))
                return true;

            var hash = HashSecret(trimmed);
            for (var i = 0; i < _state.PairedDevices.Count; i++)
            {
                var dev = _state.PairedDevices[i];
                if (FixedEquals(hash, dev.TokenHash))
                {
                    var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    _state.PairedDevices[i] = dev with { LastSeenAtMs = now };
                    if (DateTimeOffset.UtcNow - _lastSeenFlush > TimeSpan.FromMinutes(2))
                    {
                        _lastSeenFlush = DateTimeOffset.UtcNow;
                        SaveLocked();
                    }
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Mints a 10-minute QR + 6-digit pairing invite.</summary>
    public PairingInvite CreatePairingInvite(string baseUrl, TimeSpan? ttl = null)
    {
        var cleanBase = string.IsNullOrWhiteSpace(baseUrl) ? "http://localhost:5080" : baseUrl.TrimEnd('/');
        var digits = RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString();
        var formatted = $"{digits[..3]}-{digits[3..]}";
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now.Add(ttl ?? TimeSpan.FromMinutes(10)).ToUnixTimeMilliseconds();

        string machineName;
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            PruneExpiredLocked();
            machineName = _state.MachineName;
            _state.PairingInvites.Add(new PairingInviteRecord(
                CodeHash: HashSecret(digits),
                BaseUrl: cleanBase,
                CreatedAtMs: now.ToUnixTimeMilliseconds(),
                ExpiresAtMs: expiresAt));
            SaveLocked();
        }

        var webPairUrl = $"{cleanBase}/?pair={digits}";
        var deepLink = $"blazorly://pair?url={Uri.EscapeDataString(cleanBase)}&code={digits}&name={Uri.EscapeDataString(machineName)}";
        var qrSvg = QrCodeGenerator.ToSvg(webPairUrl);
        return new PairingInvite(formatted, digits, cleanBase, webPairUrl, deepLink, qrSvg, expiresAt);
    }

    /// <summary>Redeems a 6-digit pairing code and registers a revocable paired device token.</summary>
    public (bool Ok, string? DeviceToken, PairedDeviceRecord? Device, string? Error) RedeemPairingCode(
        string code, string? deviceName, string? platform)
    {
        var normalized = NormalizeCode(code);
        if (string.IsNullOrEmpty(normalized))
            return (false, null, null, "Pairing code is required.");

        var codeHash = HashSecret(normalized);
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            PruneExpiredLocked();
            var invite = _state.PairingInvites.FirstOrDefault(candidate =>
                FixedEquals(candidate.CodeHash, codeHash));
            if (invite is null)
                return (false, null, null, "Pairing code is invalid, already used, or expired. Generate a fresh code and try again.");

            _state.PairingInvites.Remove(invite);
            var (token, record) = CreateDeviceLocked(deviceName, platform);
            SaveLocked();
            Changed?.Invoke();
            return (true, token, record, null);
        }
    }

    /// <summary>Registers a named paired device when authenticating with the master HostToken.</summary>
    public (string DeviceToken, PairedDeviceRecord Device) RegisterDeviceFromHostToken(string? deviceName, string? platform)
    {
        (string Token, PairedDeviceRecord Record) created;
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            created = CreateDeviceLocked(deviceName, platform);
            SaveLocked();
        }
        Changed?.Invoke();
        return created;
    }

    public bool RevokeDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        bool removed;
        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            removed = _state.PairedDevices.RemoveAll(d => string.Equals(d.Id, deviceId.Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) SaveLocked();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    // ---- 6-Digit Device Approval Flow (T3-style `blazorly devices approve <code>`) ----

    public (PendingDeviceApproval Approval, string PollSecret) StartDeviceApproval(string? deviceName, string? platform)
    {
        var requestId = "req_" + Guid.NewGuid().ToString("N")[..12];
        var digits = RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString();
        var userCode = $"{digits[..3]}-{digits[3..]}";
        var pollSecret = GenerateRandomToken();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var expires = DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds();

        var approval = new PendingDeviceApproval(
            RequestId: requestId,
            UserCode: userCode,
            NormalizedCode: digits,
            DeviceName: string.IsNullOrWhiteSpace(deviceName) ? "Remote device" : deviceName.Trim(),
            Platform: string.IsNullOrWhiteSpace(platform) ? "unknown" : platform.Trim(),
            PollSecretHash: HashSecret(pollSecret),
            CreatedAtMs: now,
            ExpiresAtMs: expires,
            Status: "pending");

        lock (_gate)
        {
            PruneExpiredLocked();
            _approvals[requestId] = approval;
        }
        Changed?.Invoke();
        return (approval with { PollSecretHash = "" }, pollSecret);
    }

    public (bool Ok, PairedDeviceRecord? Device, string? Error) ApproveDevice(string codeOrRequestId)
    {
        var key = codeOrRequestId?.Trim() ?? "";
        var normalized = NormalizeCode(key);
        PendingDeviceApproval? target = null;
        PairedDeviceRecord? createdRecord = null;

        lock (_gate)
        {
            using var stateLock = AcquireStateLock();
            ReloadFromDiskLocked();
            PruneExpiredLocked();
            target = _approvals.Values.FirstOrDefault(a =>
                a.Status == "pending" &&
                (string.Equals(a.RequestId, key, StringComparison.OrdinalIgnoreCase) ||
                 (!string.IsNullOrEmpty(normalized) && string.Equals(a.NormalizedCode, normalized, StringComparison.Ordinal))));

            if (target is null)
                return (false, null, "No pending device request matches that code.");

            var (token, record) = CreateDeviceLocked(target.DeviceName, target.Platform);
            createdRecord = record;
            _approvals[target.RequestId] = target with
            {
                Status = "approved",
                IssuedToken = token,
                DeviceId = record.Id,
            };
            SaveLocked();
        }
        Changed?.Invoke();
        return (true, createdRecord, null);
    }

    public bool DenyDevice(string codeOrRequestId)
    {
        var key = codeOrRequestId?.Trim() ?? "";
        var normalized = NormalizeCode(key);
        bool updated = false;
        lock (_gate)
        {
            PruneExpiredLocked();
            var target = _approvals.Values.FirstOrDefault(a =>
                a.Status == "pending" &&
                (string.Equals(a.RequestId, key, StringComparison.OrdinalIgnoreCase) ||
                 (!string.IsNullOrEmpty(normalized) && string.Equals(a.NormalizedCode, normalized, StringComparison.Ordinal))));
            if (target is not null)
            {
                _approvals[target.RequestId] = target with { Status = "denied" };
                updated = true;
            }
        }
        if (updated) Changed?.Invoke();
        return updated;
    }

    public (string Status, string? Token, string? DeviceId) PollDeviceApproval(string requestId, string pollSecret)
    {
        if (string.IsNullOrWhiteSpace(requestId) || string.IsNullOrWhiteSpace(pollSecret))
            return ("invalid", null, null);

        lock (_gate)
        {
            PruneExpiredLocked();
            if (!_approvals.TryGetValue(requestId.Trim(), out var approval))
                return ("expired", null, null);

            if (!FixedEquals(HashSecret(pollSecret.Trim()), approval.PollSecretHash))
                return ("invalid", null, null);

            if (approval.Status == "approved" && approval.IssuedToken is not null)
            {
                var token = approval.IssuedToken;
                var devId = approval.DeviceId;
                _approvals.Remove(approval.RequestId);
                return ("approved", token, devId);
            }

            if (approval.Status == "denied")
            {
                _approvals.Remove(approval.RequestId);
                return ("denied", null, null);
            }

            return (approval.Status, null, null);
        }
    }

    // ---- Network & Tailscale Endpoint Discovery ----

    public static IReadOnlyList<DiscoveredEndpoint> DiscoverEndpoints(int port)
    {
        var list = new List<DiscoveredEndpoint>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string kind, string label, string host)
        {
            var bracketed = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
            var url = $"http://{bracketed}:{port}";
            if (seen.Add(url))
                list.Add(new DiscoveredEndpoint(kind, label, url, host));
        }

        // Probe Tailscale MagicDNS hostname if tailscale CLI is present (fast bounded check).
        var tailscaleDns = TryReadTailscaleDnsName();
        if (!string.IsNullOrWhiteSpace(tailscaleDns))
            Add("tailscale", $"Tailscale ({tailscaleDns})", tailscaleDns);

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var nicName = nic.Name ?? "";
                if (nicName.StartsWith("docker", StringComparison.OrdinalIgnoreCase)
                    || nicName.StartsWith("br-", StringComparison.OrdinalIgnoreCase)
                    || nicName.StartsWith("veth", StringComparison.OrdinalIgnoreCase)
                    || nicName.StartsWith("virbr", StringComparison.OrdinalIgnoreCase)
                    || nicName.StartsWith("cni", StringComparison.OrdinalIgnoreCase)
                    || nicName.StartsWith("podman", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("127.", StringComparison.Ordinal) || ip.StartsWith("169.254.", StringComparison.Ordinal))
                        continue;

                    var bytes = ua.Address.GetAddressBytes();
                    var isTailscaleCgnat = bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
                    if (isTailscaleCgnat || nicName.Contains("tailscale", StringComparison.OrdinalIgnoreCase))
                        Add("tailscale", $"Tailscale IP ({ip})", ip);
                    else
                        Add("lan", $"LAN ({nicName}: {ip})", ip);
                }
            }
        }
        catch
        {
            // Interface enumeration can fail in restricted containers; fall back to localhost.
        }

        Add("local", "Localhost", "localhost");
        return list;
    }

    private static string? TryReadTailscaleDnsName()
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo("tailscale", "status --json")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            if (!proc.Start()) return null;
            if (!proc.WaitForExit(700) || proc.ExitCode != 0)
            {
                try { proc.Kill(); } catch { }
                return null;
            }
            var json = proc.StandardOutput.ReadToEnd();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Self", out var self) &&
                self.TryGetProperty("DNSName", out var dns))
            {
                return dns.GetString()?.TrimEnd('.');
            }
        }
        catch
        {
            // tailscale not installed or daemon stopped
        }
        return null;
    }

    private (string Token, PairedDeviceRecord Record) CreateDeviceLocked(string? deviceName, string? platform)
    {
        var token = "blz_dev_" + GenerateRandomToken();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var record = new PairedDeviceRecord(
            Id: "dev_" + Guid.NewGuid().ToString("N")[..10],
            Name: string.IsNullOrWhiteSpace(deviceName) ? "Paired device" : deviceName.Trim(),
            Platform: string.IsNullOrWhiteSpace(platform) ? "web" : platform.Trim(),
            TokenHash: HashSecret(token),
            CreatedAtMs: now,
            LastSeenAtMs: now);
        _state.PairedDevices.Add(record);
        return (token, record);
    }

    private void PruneExpiredLocked()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _state.PairingInvites.RemoveAll(invite => invite.ExpiresAtMs <= now);
        foreach (var k in _approvals.Where(kv => kv.Value.ExpiresAtMs <= now).Select(kv => kv.Key).ToList())
            _approvals.Remove(k);
    }

    private void ReloadFromDiskLocked()
    {
        if (File.Exists(_filePath))
            _state = LoadOrInitialize(_filePath);
    }

    private static RemoteAccessState LoadOrInitialize(string filePath)
    {
        RemoteAccessState? loaded = null;
        if (File.Exists(filePath))
        {
            try
            {
                loaded = JsonSerializer.Deserialize<RemoteAccessState>(File.ReadAllText(filePath), JsonOptions);
            }
            catch
            {
                loaded = null;
            }
        }

        var changed = false;
        loaded ??= new RemoteAccessState();
        if (string.IsNullOrWhiteSpace(loaded.EnvironmentId))
        {
            loaded.EnvironmentId = "env_" + Guid.NewGuid().ToString("N")[..16];
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(loaded.MachineName))
        {
            loaded.MachineName = SafeMachineName();
            changed = true;
        }
        if (string.IsNullOrWhiteSpace(loaded.HostToken))
        {
            loaded.HostToken = GenerateRandomToken();
            changed = true;
        }
        loaded.PairedDevices ??= [];
        loaded.PairingInvites ??= [];

        if (changed || !File.Exists(filePath))
            WriteAtomically(filePath, loaded);

        return loaded;
    }

    private void SaveLocked() => WriteAtomically(_filePath, _state);

    /// <summary>
    /// Serializes read-modify-write cycles that touch remote.json across all Blazorly processes
    /// sharing this home. The in-process <see cref="_gate"/> cannot protect a desktop window and
    /// its background daemon from overwriting each other's fresh pairing invites/devices.
    /// </summary>
    private FileStream AcquireStateLock()
    {
        var lockPath = _filePath + ".lock";
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static void WriteAtomically(string filePath, RemoteAccessState state)
    {
        var dir = Path.GetDirectoryName(filePath)!;
        Directory.CreateDirectory(dir);
        var tmp = filePath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        var json = JsonSerializer.Serialize(state, JsonOptions);
        File.WriteAllText(tmp, json);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch { }
        }
        File.Move(tmp, filePath, overwrite: true);
    }

    private static string SafeMachineName()
    {
        try
        {
            var name = Environment.MachineName;
            return string.IsNullOrWhiteSpace(name) ? "blazorly-host" : name;
        }
        catch
        {
            return "blazorly-host";
        }
    }

    public static string NormalizeCode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToUpperInvariant(ch));
        }
        return sb.ToString();
    }

    public static string GenerateRandomToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return WebEncoders.Base64UrlEncode(bytes);
    }

    public static string HashSecret(string secret)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool FixedEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}
