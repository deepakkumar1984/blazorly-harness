using System.Net.Http.Json;
using System.Text.Json;
using Blazorly.Harness;
using Blazorly.Harness.Relay;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Cli;

internal static class RemoteCliCommands
{
    public static async Task<int> UpAsync(string[] args)
    {
        var port = 5080;
        var host = "0.0.0.0";
        var daemonMode = false;
        string? relayUrl = Environment.GetEnvironmentVariable("BLAZORLY_RELAY_URL");

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" or "-p" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p) && p is > 0 and < 65536:
                    port = p;
                    i++;
                    break;
                case "--host" when i + 1 < args.Length:
                    host = args[++i];
                    break;
                case "--local":
                    host = "localhost";
                    break;
                case "--lan":
                    host = "0.0.0.0";
                    break;
                case "--relay" when i + 1 < args.Length:
                    relayUrl = args[++i];
                    break;
                case "--daemon" or "-d":
                    daemonMode = true;
                    break;
            }
        }

        var store = new RemoteAccessStore();
        if (!string.IsNullOrWhiteSpace(relayUrl))
        {
            var existing = store.Relay;
            if (existing is null || !string.Equals(existing.RelayUrl.TrimEnd('/'), relayUrl.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(existing.AccountToken))
            {
                var loginCode = await LoginAsync(["--relay", relayUrl]);
                if (loginCode != 0) return loginCode;
            }
        }

        if (daemonMode)
        {
            var daemon = new ServiceDaemonManager();
            var (ok, output, _) = daemon.Install(host, port);
            Console.WriteLine(output);
            if (!ok) return 1;
            await Task.Delay(1200);
            _ = await PairAsync(["--port", port.ToString()]);
            return 0;
        }

        var endpoints = RemoteAccessStore.DiscoverEndpoints(port);
        var bestUrl = endpoints.FirstOrDefault(e => e.Kind == "tailscale")?.Url
            ?? endpoints.FirstOrDefault(e => e.Kind == "lan")?.Url
            ?? $"http://localhost:{port}";

        Console.WriteLine($"==> Blazorly Remote Host: {store.MachineName} ({store.EnvironmentId})");
        foreach (var ep in endpoints)
            Console.WriteLine($"    {ep.Label,-26} {ep.Url}");
        if (store.Relay is { Enabled: true } r)
            Console.WriteLine($"    {"Blazorly Connect Relay",-26} {r.RelayUrl} ({r.AccountLabel})");

        var directTokenUrl = $"{bestUrl}/?token={Uri.EscapeDataString(store.HostToken)}";
        Console.WriteLine();
        Console.WriteLine("Scan to connect from Mobile or open on Desktop:");
        Console.Write(QrCodeGenerator.ToTerminal(directTokenUrl));
        Console.WriteLine($"  Tip: run `blazorly pair --port {port}` in another shell anytime for a 6-digit pairing code.");
        Console.WriteLine();

        return await UiHost.RunAsync(["--host", host, "--port", port.ToString(), "--no-open"]);
    }

    public static async Task<int> PairAsync(string[] args)
    {
        var port = 5080;
        string? explicitBaseUrl = null;
        for (var i = 0; i < args.Length; i++)
        {
            if ((args[i] == "--port" || args[i] == "-p") && i + 1 < args.Length && int.TryParse(args[i + 1], out var p))
            {
                port = p;
                i++;
            }
            else if (args[i] == "--url" && i + 1 < args.Length)
            {
                explicitBaseUrl = args[++i];
            }
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var res = await http.PostAsJsonAsync($"http://127.0.0.1:{port}/api/remote.pair.create", new { baseUrl = explicitBaseUrl });
            if (!res.IsSuccessStatusCode)
            {
                string? detail = null;
                try
                {
                    using var errorDoc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                    if (errorDoc.RootElement.TryGetProperty("error", out var errorProp))
                        detail = errorProp.GetString();
                }
                catch (JsonException)
                {
                    // Not a Blazorly JSON response; fall back to the status-code message below.
                }
                Console.Error.WriteLine(detail
                    ?? $"Local daemon on port {port} returned {(int)res.StatusCode}. Is `blazorly` running?");
                return 1;
            }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var code = root.GetProperty("code").GetString() ?? "";
            var webPairUrl = root.GetProperty("webPairUrl").GetString() ?? "";
            var deepLink = root.GetProperty("deepLink").GetString() ?? "";

            Console.WriteLine();
            Console.Write(QrCodeGenerator.ToTerminal(webPairUrl));
            Console.WriteLine($"  Pairing code (10 min):  {code}");
            Console.WriteLine($"  Browser / Mobile URL:   {webPairUrl}");
            Console.WriteLine($"  App deep link:          {deepLink}");
            Console.WriteLine("  Use one of these once — the code is consumed by the first successful pairing.");
            Console.WriteLine();
            return 0;
        }
        catch (Exception)
        {
            Console.Error.WriteLine($"Could not reach local Blazorly engine on http://127.0.0.1:{port}.");
            Console.Error.WriteLine("Start it first with `blazorly up` or `blazorly service install`.");
            return 1;
        }
    }

    public static async Task<int> LoginAsync(string[] args)
    {
        string? relayUrl = Environment.GetEnvironmentVariable("BLAZORLY_RELAY_URL");
        var port = 5080;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--relay" && i + 1 < args.Length) relayUrl = args[++i];
            else if (args[i].StartsWith("--relay=", StringComparison.Ordinal)) relayUrl = args[i]["--relay=".Length..];
            else if ((args[i] == "--port" || args[i] == "-p") && i + 1 < args.Length && int.TryParse(args[i + 1], out var p)) { port = p; i++; }
            else if (!args[i].StartsWith('-') && string.IsNullOrWhiteSpace(relayUrl)) relayUrl = args[i];
        }

        if (string.IsNullOrWhiteSpace(relayUrl))
        {
            Console.Error.WriteLine("Usage: blazorly login --relay https://<your-relay-host>");
            Console.Error.WriteLine("  (Run `blazorly relay --port 5090` on a reachable VPS/server to host your own Blazorly Connect relay.)");
            return 1;
        }

        var cleanRelay = relayUrl.Trim().TrimEnd('/');
        var store = new RemoteAccessStore();
        var platform = OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsWindows() ? "win32" : "linux";

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        JsonElement startRoot;
        try
        {
            using var startRes = await http.PostAsJsonAsync($"{cleanRelay}/relay/v1/auth/device/start", new
            {
                machineName = store.MachineName,
                platform,
            });
            startRes.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await startRes.Content.ReadAsStringAsync());
            startRoot = doc.RootElement.Clone();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not reach Blazorly Relay at {cleanRelay}: {ex.Message}");
            return 1;
        }

        var deviceCode = startRoot.GetProperty("deviceCode").GetString()!;
        var userCode = startRoot.GetProperty("userCode").GetString()!;
        var verificationUrl = startRoot.GetProperty("verificationUrl").GetString()!;

        Console.WriteLine();
        Console.WriteLine("==> Authorize this machine on Blazorly Connect:");
        Console.WriteLine($"    Open:  {verificationUrl}");
        Console.WriteLine($"    Code:  {userCode}");
        Console.WriteLine();
        Console.Write("Waiting for browser authorization");

        var deadline = DateTimeOffset.UtcNow.AddMinutes(10);
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(2000);
            Console.Write(".");
            try
            {
                using var pollRes = await http.PostAsJsonAsync($"{cleanRelay}/relay/v1/auth/device/poll", new { deviceCode });
                if (!pollRes.IsSuccessStatusCode) continue;
                using var pollDoc = JsonDocument.Parse(await pollRes.Content.ReadAsStringAsync());
                var status = pollDoc.RootElement.GetProperty("status").GetString();
                if (status == "approved")
                {
                    var token = pollDoc.RootElement.GetProperty("token").GetString()!;
                    var email = pollDoc.RootElement.GetProperty("account").GetProperty("email").GetString() ?? "linked";
                    store.SetRelayConfig(new RelayConnectionConfig(
                        RelayUrl: cleanRelay,
                        AccountToken: token,
                        AccountLabel: email,
                        Enabled: true,
                        LinkedAtMs: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

                    // Notify running local daemon if active so it connects immediately without restart.
                    try
                    {
                        await http.PostAsJsonAsync($"http://127.0.0.1:{port}/api/remote.relay.configure", new
                        {
                            relayUrl = cleanRelay,
                            accountToken = token,
                            accountLabel = email,
                            enabled = true,
                        });
                    }
                    catch { /* daemon not running yet; will read from remote.json on boot */ }

                    Console.WriteLine();
                    Console.WriteLine($"==> Signed in as {email}! Host '{store.MachineName}' is now synced via {cleanRelay}.");
                    return 0;
                }
                if (status == "expired")
                {
                    Console.WriteLine();
                    Console.Error.WriteLine("Device login code expired.");
                    return 1;
                }
            }
            catch { }
        }

        Console.WriteLine();
        Console.Error.WriteLine("Timed out waiting for authorization.");
        return 1;
    }

    public static async Task<int> LogoutAsync(string[] args)
    {
        var store = new RemoteAccessStore();
        store.SetRelayConfig(null);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        try { await http.PostAsJsonAsync("http://127.0.0.1:5080/api/remote.relay.configure", new { disconnect = true }); } catch { }
        Console.WriteLine("Disconnected this machine from Blazorly Connect relay.");
        return 0;
    }

    public static int Service(string[] args)
    {
        var daemon = new ServiceDaemonManager();
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "install":
            {
                var host = "0.0.0.0";
                var port = 5080;
                for (var i = 1; i < args.Length; i++)
                {
                    if (args[i] == "--host" && i + 1 < args.Length) host = args[++i];
                    else if ((args[i] == "--port" || args[i] == "-p") && i + 1 < args.Length && int.TryParse(args[i + 1], out var p)) { port = p; i++; }
                }
                var (ok, output, _) = daemon.Install(host, port);
                Console.WriteLine(output);
                return ok ? 0 : 1;
            }
            case "uninstall" or "remove":
            {
                var (ok, output, _) = daemon.Uninstall();
                Console.WriteLine(output);
                return ok ? 0 : 1;
            }
            case "start" or "stop" or "restart":
            {
                var (ok, output, _) = daemon.Control(sub);
                Console.WriteLine(output);
                return ok ? 0 : 1;
            }
            case "logs":
            {
                var lines = 120;
                for (var i = 1; i < args.Length; i++)
                {
                    if ((args[i] == "--lines" || args[i] == "-n") && i + 1 < args.Length && int.TryParse(args[i + 1], out var n))
                    {
                        lines = n;
                        i++;
                    }
                }
                Console.WriteLine(daemon.ReadLogs(lines));
                return 0;
            }
            case "status":
            {
                var st = daemon.GetStatus();
                Console.WriteLine($"Platform:   {st.Platform} ({st.Kind})");
                Console.WriteLine($"Installed:  {(st.Installed ? "yes" : "no")} ({st.UnitPath})");
                Console.WriteLine($"Running:    {(st.Running ? "active" : "stopped")}");
                Console.WriteLine($"Bind:       http://{st.Host}:{st.Port}");
                Console.WriteLine($"Launcher:   {st.ExecutablePath}");
                if (!string.IsNullOrWhiteSpace(st.Message))
                    Console.WriteLine($"Note:       {st.Message}");
                return 0;
            }
            default:
                Console.WriteLine("Usage: blazorly service <install|uninstall|start|stop|restart|status|logs> [--host 0.0.0.0] [--port 5080]");
                return sub is "--help" or "-h" or "help" ? 0 : 1;
        }
    }

    public static async Task<int> DevicesAsync(string[] args)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var port = 5080;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };

        if (sub == "approve" && args.Length > 1)
        {
            var code = args[1];
            try
            {
                using var res = await http.PostAsJsonAsync($"http://127.0.0.1:{port}/api/remote.devices.approve", new { code });
                var json = await res.Content.ReadAsStringAsync();
                if (res.IsSuccessStatusCode)
                {
                    Console.WriteLine($"Approved device code {code}.");
                    return 0;
                }
                Console.Error.WriteLine($"Failed to approve {code}: {json}");
                return 1;
            }
            catch
            {
                Console.Error.WriteLine("Could not contact running local Blazorly daemon on port 5080.");
                return 1;
            }
        }

        if (sub == "revoke" && args.Length > 1)
        {
            var id = args[1];
            var store = new RemoteAccessStore();
            var removed = store.RevokeDevice(id);
            try { await http.PostAsJsonAsync($"http://127.0.0.1:{port}/api/remote.devices.revoke", new { id }); } catch { }
            Console.WriteLine(removed ? $"Revoked device {id}." : $"Device {id} not found.");
            return removed ? 0 : 1;
        }

        if (sub == "list")
        {
            var store = new RemoteAccessStore();
            var devices = store.ListDevices();
            if (devices.Count == 0)
            {
                Console.WriteLine("No paired devices yet. Run `blazorly pair` to pair Desktop or Mobile.");
                return 0;
            }
            Console.WriteLine($"{"ID",-16} {"NAME",-24} {"PLATFORM",-12} {"LAST SEEN"}");
            foreach (var d in devices)
            {
                var seen = DateTimeOffset.FromUnixTimeMilliseconds(d.LastSeenAtMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                Console.WriteLine($"{d.Id,-16} {d.Name,-24} {d.Platform,-12} {seen}");
            }
            return 0;
        }

        Console.WriteLine("Usage: blazorly devices [list | approve <code> | revoke <id>]");
        return 0;
    }

    public static int Status()
    {
        var store = new RemoteAccessStore();
        var daemon = new ServiceDaemonManager().GetStatus();
        var endpoints = RemoteAccessStore.DiscoverEndpoints(daemon.Port);

        Console.WriteLine($"Blazorly Harness {UiVersion.Text}");
        Console.WriteLine($"  Machine:     {store.MachineName} ({store.EnvironmentId})");
        Console.WriteLine($"  Daemon:      {(daemon.Installed ? (daemon.Running ? "running" : "stopped") : "not installed")} ({daemon.Kind})");
        Console.WriteLine($"  Devices:     {store.ListDevices().Count} paired");
        if (store.Relay is { } r)
            Console.WriteLine($"  Relay:       {r.RelayUrl} ({r.AccountLabel}, {(r.Enabled ? "enabled" : "paused")})");
        else
            Console.WriteLine("  Relay:       not linked (`blazorly login --relay <url>`)");
        Console.WriteLine("  Endpoints:");
        foreach (var ep in endpoints)
            Console.WriteLine($"    - {ep.Label}: {ep.Url}");
        return 0;
    }

    public static Task<int> RelayAsync(string[] args) => RelayHost.RunAsync(args);
}
