using System.Diagnostics;
using System.Text.Json;

namespace Blazorly.Harness.Services;

/// <summary>Update state for the Settings UI and the sidebar badge. Check hits the
/// GitHub Releases API; install reuses the same flow as `blazorly update` by
/// spawning the installed launcher, so the checksum + swap logic stays in one place.</summary>
public sealed class UpdateService
{
    internal static readonly TimeSpan DefaultStartupCheckDelay = TimeSpan.FromSeconds(4);
    internal static readonly TimeSpan DefaultPeriodicCheckInterval = TimeSpan.FromHours(4);

    private readonly IHttpClientFactory _http;
    private readonly Func<string> _currentVersion;
    private readonly Func<string> _displayVersion;
    private int _checkInFlight;
    private int _backgroundStarted;

    public UpdateService(IHttpClientFactory http)
        : this(http, () => AppVersion.Current, () => AppVersion.Display)
    {
    }

    internal UpdateService(IHttpClientFactory http, Func<string> currentVersion, Func<string> displayVersion)
    {
        _http = http;
        _currentVersion = currentVersion;
        _displayVersion = displayVersion;
    }

    public enum State
    {
        Unknown,
        Checking,
        UpToDate,
        Available,
        Updating,
        ReadyToRestart,
        Failed,
        Unsupported,
    }

    public State Current { get; private set; } = State.Unknown;
    public string? LatestVersion { get; private set; }
    public string? Message { get; private set; }
    public DateTimeOffset? CheckedAt { get; private set; }
    public string UpdateLog { get; private set; } = "";

    /// <summary>Fired on every state change so the badge and Settings tab refresh.</summary>
    public event Action? Changed;

    /// <summary>One-click update only works for installed builds on Unix: on Windows
    /// the running binary locks its own directory, and dev layouts have nothing to swap.</summary>
    public string? UpdateBlockedReason
    {
        get
        {
            if (OperatingSystem.IsWindows())
                return "One-click update is not available on Windows while the app is running — stop the app and run `blazorly update` instead.";
            if (!AppVersion.IsInstalled)
                return "This is a development build (no VERSION marker beside the binary) — update via the install one-liner instead.";
            if (Environment.ProcessPath is null)
                return "Cannot locate the installed launcher.";
            return null;
        }
    }

    /// <summary>Runs a silent startup check followed by periodic checks until
    /// <paramref name="stoppingToken"/> cancels. Set BLAZORLY_DISABLE_UPDATE_CHECK=1 to opt out.</summary>
    public void StartBackgroundChecks(
        CancellationToken stoppingToken,
        TimeSpan? initialDelay = null,
        TimeSpan? interval = null)
    {
        if (IsBackgroundCheckDisabled()) return;
        if (Interlocked.Exchange(ref _backgroundStarted, 1) != 0) return;

        var delay = initialDelay ?? DefaultStartupCheckDelay;
        var period = interval ?? DefaultPeriodicCheckInterval;

        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                await CheckAsync(stoppingToken, silent: true).ConfigureAwait(false);

                using var timer = new PeriodicTimer(period);
                while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
                {
                    await CheckAsync(stoppingToken, silent: true).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // host shutting down
            }
            catch
            {
                // background update checks must never crash the host
            }
        }, CancellationToken.None);
    }

    public async Task CheckAsync(CancellationToken ct = default, bool silent = false)
    {
        if (Current is State.Updating) return;
        if (silent && Current is State.ReadyToRestart) return;
        if (Interlocked.CompareExchange(ref _checkInFlight, 1, 0) != 0) return;

        try
        {
            if (!silent)
                Set(State.Checking, null);

            var repo = Environment.GetEnvironmentVariable("BLAZORLY_REPO") is { Length: > 0 } r
                ? r : "deepakkumar1984/blazorly-harness";
            using var client = _http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/releases/latest");
            req.Headers.UserAgent.ParseAdd("blazorly-update-check");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await client.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                if (!silent)
                    Set(State.Failed, $"GitHub API returned {(int)res.StatusCode} — try again later.");
                return;
            }
            var tag = ParseLatestTag(await res.Content.ReadAsStringAsync(ct));
            if (tag is null)
            {
                if (!silent)
                    Set(State.Failed, "Could not read the latest release tag.");
                return;
            }
            if (Current is State.Updating or State.ReadyToRestart)
                return;

            LatestVersion = tag;
            CheckedAt = DateTimeOffset.Now;
            var current = _currentVersion();
            var display = _displayVersion();
            var available = AppVersion.IsUpdateAvailable(current, tag);
            Set(available ? State.Available : State.UpToDate,
                available
                    ? $"{display} → {tag} is available."
                    : $"Up to date ({display}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            if (!silent)
                Set(State.Failed, $"Update check failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _checkInFlight, 0);
        }
    }

    private static bool IsBackgroundCheckDisabled()
    {
        var raw = Environment.GetEnvironmentVariable("BLAZORLY_DISABLE_UPDATE_CHECK")?.Trim();
        return string.Equals(raw, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase);
    }

    public async Task StartUpdateAsync(CancellationToken ct = default)
    {
        if (Current is State.Updating) return;
        if (UpdateBlockedReason is { } reason)
        {
            Set(State.Unsupported, reason);
            return;
        }
        Set(State.Updating, $"Installing {LatestVersion ?? "latest"} — the UI stays up; restart when it finishes.");
        UpdateLog = "";
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, "update")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                Set(State.Failed, "Could not start the updater.");
                return;
            }
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            var errors = await proc.StandardError.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            UpdateLog = Tail(output + errors, 40);
            if (proc.ExitCode == 0)
                Set(State.ReadyToRestart, $"Installed {LatestVersion ?? "the update"} — restart the app to pick it up.");
            else
                Set(State.Failed, $"Updater exited with code {proc.ExitCode}. See the log below.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TaskCanceledException)
        {
            Set(State.Failed, $"Update failed: {ex.Message}");
        }
    }

    /// <summary>Reads tag_name out of a releases/latest payload; null when absent.</summary>
    public static string? ParseLatestTag(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("tag_name", out var tag)
            ? tag.GetString() : null;
    }

    private void Set(State state, string? message)
    {
        Current = state;
        Message = message;
        Changed?.Invoke();
    }

    private static string Tail(string text, int lines)
    {
        var all = text.Split('\n');
        return string.Join('\n', all[^Math.Min(lines, all.Length)..]).Trim();
    }
}
