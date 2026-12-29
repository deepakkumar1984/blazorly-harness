using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol;
using ModelContextProtocol.Authentication;

namespace Blazorly.Harness.Core.Mcp;

/// <summary>
/// Public OAuth client identity for providers that use Client ID Metadata Documents (CIMD)
/// instead of dynamic client registration, such as the ElevenLabs hosted MCP server. The
/// document is served by the product website; its redirect_uris must stay in sync with
/// <see cref="CallbackPorts"/>.
/// </summary>
public static class McpOAuthClient
{
    public const string MetadataDocumentUrl = "https://harness.blazorly.com/oauth/mcp-client.json";
    public const string CallbackPath = "/callback";
    public static readonly IReadOnlyList<int> CallbackPorts = [33418, 33419, 33420, 33421, 33422];
}

/// <summary>Persistent per-server OAuth token cache on disk (0600 on Unix, atomic writes).</summary>
public sealed class McpFileTokenCache(string directory, string serverKey) : ITokenCache
{
    private readonly Lock _gate = new();
    private string FilePath => Path.Combine(directory, SafeFileName(serverKey) + ".json");

    public ValueTask StoreTokensAsync(TokenContainer tokens, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        lock (_gate)
        {
            Directory.CreateDirectory(directory);
            var json = JsonSerializer.Serialize(tokens, McpJsonUtilities.DefaultOptions);
            var tmp = FilePath + ".tmp." + Guid.NewGuid().ToString("N")[..6];
            File.WriteAllText(tmp, json);
            TrySetPrivate(tmp);
            File.Move(tmp, FilePath, overwrite: true);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<TokenContainer?> GetTokensAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath)) return ValueTask.FromResult<TokenContainer?>(null);
            try
            {
                var json = File.ReadAllText(FilePath);
                return ValueTask.FromResult(JsonSerializer.Deserialize<TokenContainer>(json, McpJsonUtilities.DefaultOptions));
            }
            catch
            {
                return ValueTask.FromResult<TokenContainer?>(null);
            }
        }
    }

    public static bool HasTokens(string directory, string serverKey)
    {
        var file = Path.Combine(directory, SafeFileName(serverKey) + ".json");
        if (!File.Exists(file)) return false;
        try
        {
            var token = JsonSerializer.Deserialize<TokenContainer>(File.ReadAllText(file), McpJsonUtilities.DefaultOptions);
            return token is not null && !string.IsNullOrWhiteSpace(token.AccessToken);
        }
        catch
        {
            return false;
        }
    }

    public static void Clear(string directory, string serverKey)
    {
        var file = Path.Combine(directory, SafeFileName(serverKey) + ".json");
        try { if (File.Exists(file)) File.Delete(file); } catch { }
    }

    private static void TrySetPrivate(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }

    private static string SafeFileName(string key)
    {
        var safe = new string((key ?? "default").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        return safe.Length == 0 ? "default" : safe.Length > 120 ? safe[..120] : safe;
    }
}

/// <summary>
/// Minimal loopback HTTP callback receiver on an ephemeral 127.0.0.1 port (TcpListener, so it
/// needs no Windows URL ACL and works headless). Receives one OAuth redirect and serves a close-tab page.
/// </summary>
public sealed class McpOAuthLoopback : IAsyncDisposable
{
    private readonly TcpListener? _listener;
    private readonly TaskCompletionSource<AuthorizationResult> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _accepted;

    public McpOAuthLoopback(string path = "/callback")
    {
        Path = path.StartsWith('/') ? path : "/" + path;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        RedirectUri = new Uri($"http://127.0.0.1:{Port}{Path}");
    }

    /// <summary>Binds an existing redirect URI (http://127.0.0.1:&lt;port&gt;/path).</summary>
    public McpOAuthLoopback(Uri redirectUri)
    {
        RedirectUri = redirectUri;
        Port = redirectUri.Port;
        Path = redirectUri.AbsolutePath;
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start();
    }

    public int Port { get; }
    public string Path { get; }
    public Uri RedirectUri { get; }
    public Task<AuthorizationResult> Result => _result.Task;

    public bool TrySubmitResult(AuthorizationResult result)
        => result is not null && !string.IsNullOrWhiteSpace(result.Code) && _result.TrySetResult(result);

    /// <summary>Completes the pending flow from a pasted redirect URL or pasted authorization code.</summary>
    public bool TrySubmitInput(string input, Uri authorizationUri)
    {
        if (string.IsNullOrWhiteSpace(input)) return false;
        var trimmed = input.Trim();
        var expectedState = ParseQuery(authorizationUri.Query.TrimStart('?')).GetValueOrDefault("state");
        string? code = null, state = null, iss = null;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            var values = ParseQuery(uri.Query.TrimStart('?'));
            code = values.GetValueOrDefault("code");
            state = values.GetValueOrDefault("state");
            iss = values.GetValueOrDefault("iss");
        }
        else if (trimmed.Contains('=', StringComparison.Ordinal))
        {
            var values = ParseQuery(trimmed);
            code = values.GetValueOrDefault("code");
            state = values.GetValueOrDefault("state");
            iss = values.GetValueOrDefault("iss");
        }
        else
        {
            code = trimmed;
        }

        if (string.IsNullOrWhiteSpace(code)) return false;
        state = string.IsNullOrWhiteSpace(state) ? expectedState : state;
        if (string.IsNullOrWhiteSpace(state)) return false;
        return _result.TrySetResult(new AuthorizationResult { Code = code, State = state, Iss = string.IsNullOrWhiteSpace(iss) ? null : iss });
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (_listener is null) return;
        try
        {
            using var reg = ct.Register(() => _result.TrySetCanceled(ct));
            while (!ct.IsCancellationRequested && _accepted < 8)
            {
                using var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                await HandleClientAsync(client, ct).ConfigureAwait(false);
                if (_result.Task.IsCompleted) return;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _result.TrySetCanceled(ct);
        }
        catch (Exception ex)
        {
            _result.TrySetException(ex);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var stream = client.GetStream();
        var buffer = new byte[16384];
        var sb = new StringBuilder();
        while (sb.Length < 16384)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (n == 0) break;
            sb.Append(Encoding.ASCII.GetString(buffer, 0, n));
            if (sb.ToString().Contains("\r\n\r\n", StringComparison.Ordinal)) break;
        }

        var firstLine = sb.ToString().Split("\r\n")[0];
        var parts = firstLine.Split(' ');
        var target = parts.Length >= 2 ? parts[1] : "/";
        var qIndex = target.IndexOf('?');
        var reqPath = qIndex >= 0 ? target[..qIndex] : target;
        var query = qIndex >= 0 ? target[(qIndex + 1)..] : "";

        if (!string.Equals(reqPath, Path, StringComparison.OrdinalIgnoreCase))
        {
            await WriteResponseAsync(stream, "404 Not Found", "Not found", ct).ConfigureAwait(false);
            return;
        }

        var values = ParseQuery(query);
        values.TryGetValue("code", out var code);
        values.TryGetValue("state", out var state);
        values.TryGetValue("iss", out var iss);
        values.TryGetValue("error", out var error);

        if (!string.IsNullOrEmpty(error))
        {
            values.TryGetValue("error_description", out var desc);
            _accepted++;
            _result.TrySetResult(new AuthorizationResult { Code = "", State = state, Iss = null });
            await WriteResponseAsync(stream, "200 OK", ErrorHtml($"{error}: {desc}"), ct).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
        {
            await WriteResponseAsync(stream, "400 Bad Request", ErrorHtml("Missing authorization code or state."), ct).ConfigureAwait(false);
            return;
        }

        if (Interlocked.Increment(ref _accepted) == 1)
        {
            _result.TrySetResult(new AuthorizationResult { Code = code, State = state, Iss = iss });
        }
        await WriteResponseAsync(stream, "200 OK",
            "<!doctype html><html><body style=\"font-family:system-ui,sans-serif;padding:2.5rem;line-height:1.5\">" +
            "<h2>Connected to Blazorly Harness</h2><p>MCP sign-in succeeded. You can close this tab and return to Blazorly.</p></body></html>",
            ct).ConfigureAwait(false);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var k = eq < 0 ? pair : pair[..eq];
            var v = eq < 0 ? "" : pair[(eq + 1)..];
            map[UrlDecode(k)] = UrlDecode(v);
        }
        return map;
    }

    private static string UrlDecode(string s) => Uri.UnescapeDataString(s.Replace("+", " ", StringComparison.Ordinal));

    private static string ErrorHtml(string message)
        => "<!doctype html><html><body style=\"font-family:system-ui,sans-serif;padding:2.5rem\">"
           + $"<h2>MCP sign-in failed</h2><p>{System.Net.WebUtility.HtmlEncode(message)}</p><p>You can close this tab and try again.</p></body></html>";

    private static async Task WriteResponseAsync(Stream stream, string status, string html, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(html);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n");
        try
        {
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch { /* client closed */ }
    }

    public ValueTask DisposeAsync()
    {
        try { _listener?.Stop(); } catch { }
        return ValueTask.CompletedTask;
    }
}
