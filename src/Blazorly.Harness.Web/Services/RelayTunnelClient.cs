using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using Blazorly.Harness.Web.Relay;

namespace Blazorly.Harness.Web.Services;

/// <summary>
/// Outbound multiplexed WebSocket tunnel connecting this Blazorly host to a
/// <c>blazorly relay</c> server ("Blazorly Connect"), forwarding authenticated
/// HTTP API requests and live <c>/api/events</c> WebSocket streams to local loopback.
/// </summary>
public sealed class RelayTunnelClient : IAsyncDisposable
{
    private readonly RemoteAccessStore _store;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<RelayTunnelClient> _log;
    private readonly Lock _stateLock = new();

    private CancellationTokenSource? _runnerCts;
    private CancellationTokenSource? _reconnectSignalCts;
    private Task? _runnerTask;
    private int _localPort = 5080;

    public string State { get; private set; } = "disconnected"; // disconnected | connecting | connected | error
    public string? LastError { get; private set; }
    public DateTimeOffset? ConnectedSince { get; private set; }

    public RelayTunnelClient(RemoteAccessStore store, IHttpClientFactory httpFactory, ILogger<RelayTunnelClient> log)
    {
        _store = store;
        _httpFactory = httpFactory;
        _log = log;
        _store.Changed += TriggerReconfigure;
    }

    public void Start(int localPort, CancellationToken stoppingToken)
    {
        lock (_stateLock)
        {
            _localPort = localPort;
            if (_runnerTask is not null) return;
            _runnerCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _runnerTask = Task.Run(() => RunLoopAsync(_runnerCts.Token), CancellationToken.None);
        }
    }

    public void TriggerReconfigure()
    {
        lock (_stateLock)
        {
            try { _reconnectSignalCts?.Cancel(); } catch { }
        }
    }

    private async Task RunLoopAsync(CancellationToken stoppingToken)
    {
        var backoffMs = 1_000;
        while (!stoppingToken.IsCancellationRequested)
        {
            _store.ReloadFromDisk();
            var cfg = _store.Relay;
            if (cfg is null || !cfg.Enabled || string.IsNullOrWhiteSpace(cfg.RelayUrl) || string.IsNullOrWhiteSpace(cfg.AccountToken))
            {
                State = "disconnected";
                ConnectedSince = null;
                await WaitForChangeOrDelayAsync(TimeSpan.FromSeconds(5), stoppingToken);
                continue;
            }

            CancellationTokenSource cycleCts;
            lock (_stateLock)
            {
                _reconnectSignalCts?.Dispose();
                _reconnectSignalCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                cycleCts = _reconnectSignalCts;
            }

            try
            {
                State = "connecting";
                LastError = null;
                await ConnectOnceAsync(cfg, cycleCts.Token);
                backoffMs = 1_000;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // Reconfigured by user; retry immediately.
                backoffMs = 500;
            }
            catch (Exception ex)
            {
                State = "error";
                ConnectedSince = null;
                LastError = ex.Message;
                _log.LogDebug(ex, "Relay tunnel disconnected; retrying in {DelayMs}ms", backoffMs);
                await WaitForChangeOrDelayAsync(TimeSpan.FromMilliseconds(backoffMs), stoppingToken);
                backoffMs = Math.Min(backoffMs * 2, 15_000);
            }
        }
        State = "disconnected";
        ConnectedSince = null;
    }

    private async Task ConnectOnceAsync(RelayConnectionConfig cfg, CancellationToken ct)
    {
        var wsUri = BuildRelayWsUri(cfg.RelayUrl);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {cfg.AccountToken}");
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        await socket.ConnectAsync(wsUri, ct);
        State = "connected";
        ConnectedSince = DateTimeOffset.UtcNow;
        LastError = null;

        using var writeLock = new SemaphoreSlim(1, 1);
        var localStreams = new ConcurrentDictionary<string, ClientWebSocket>(StringComparer.Ordinal);

        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var env = await RelayWire.ReceiveEnvelopeAsync(socket, ct);
                if (env is null) break;

                switch (env.Type)
                {
                    case "ping":
                        await RelayWire.SendEnvelopeAsync(socket, writeLock, new RelayEnvelope { Type = "pong", Id = env.Id }, ct);
                        break;

                    case "http.req":
                        _ = Task.Run(() => HandleHttpRequestAsync(socket, writeLock, env, ct), CancellationToken.None);
                        break;

                    case "ws.open":
                        if (!string.IsNullOrEmpty(env.Id))
                            _ = Task.Run(() => OpenLocalEventStreamAsync(socket, writeLock, localStreams, env.Id!, env.PathAndQuery ?? "/api/events", ct), CancellationToken.None);
                        break;

                    case "ws.msg":
                        if (!string.IsNullOrEmpty(env.Id) && localStreams.TryGetValue(env.Id, out var upstream) && upstream.State == WebSocketState.Open && env.Text is not null)
                        {
                            var bytes = Encoding.UTF8.GetBytes(env.Text);
                            try { await upstream.SendAsync(bytes, WebSocketMessageType.Text, true, ct); } catch { }
                        }
                        break;

                    case "ws.close":
                        if (!string.IsNullOrEmpty(env.Id) && localStreams.TryRemove(env.Id, out var closing))
                        {
                            try { closing.Abort(); closing.Dispose(); } catch { }
                        }
                        break;
                }
            }
        }
        finally
        {
            foreach (var ws in localStreams.Values)
            {
                try { ws.Abort(); ws.Dispose(); } catch { }
            }
            localStreams.Clear();
            State = "disconnected";
            ConnectedSince = null;
        }
    }

    private async Task HandleHttpRequestAsync(WebSocket relaySocket, SemaphoreSlim writeLock, RelayEnvelope req, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(req.Id)) return;
        try
        {
            using var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromMinutes(5);

            var path = req.PathAndQuery ?? "/";
            if (!path.StartsWith('/')) path = "/" + path;
            var targetUri = new Uri($"http://127.0.0.1:{_localPort}{path}");

            using var httpReq = new HttpRequestMessage(new HttpMethod(req.Method ?? "GET"), targetUri);
            if (!string.IsNullOrEmpty(req.BodyBase64))
            {
                var bodyBytes = Convert.FromBase64String(req.BodyBase64);
                httpReq.Content = new ByteArrayContent(bodyBytes);
                if (req.Headers is not null && req.Headers.TryGetValue("Content-Type", out var contentType))
                    httpReq.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }

            if (req.Headers is not null)
            {
                foreach (var (k, v) in req.Headers)
                {
                    if (k.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        continue;
                    httpReq.Headers.TryAddWithoutValidation(k, v);
                }
            }

            using var httpRes = await client.SendAsync(httpReq, HttpCompletionOption.ResponseContentRead, ct);
            var resBytes = await httpRes.Content.ReadAsByteArrayAsync(ct);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (httpRes.Content.Headers.ContentType is { } ctHeader)
                headers["Content-Type"] = ctHeader.ToString();

            await RelayWire.SendEnvelopeAsync(relaySocket, writeLock, new RelayEnvelope
            {
                Type = "http.res",
                Id = req.Id,
                Status = (int)httpRes.StatusCode,
                Headers = headers,
                BodyBase64 = resBytes.Length > 0 ? Convert.ToBase64String(resBytes) : null,
            }, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var errBytes = Encoding.UTF8.GetBytes($"{{\"error\":\"Relay upstream error: {ex.Message.Replace('"', '\'')}\"}}");
            try
            {
                await RelayWire.SendEnvelopeAsync(relaySocket, writeLock, new RelayEnvelope
                {
                    Type = "http.res",
                    Id = req.Id,
                    Status = 502,
                    Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                    BodyBase64 = Convert.ToBase64String(errBytes),
                }, ct);
            }
            catch { }
        }
    }

    private async Task OpenLocalEventStreamAsync(
        WebSocket relaySocket,
        SemaphoreSlim writeLock,
        ConcurrentDictionary<string, ClientWebSocket> localStreams,
        string streamId,
        string pathAndQuery,
        CancellationToken ct)
    {
        var localWs = new ClientWebSocket();
        localStreams[streamId] = localWs;
        try
        {
            var path = pathAndQuery.StartsWith('/') ? pathAndQuery : "/" + pathAndQuery;
            var uri = new Uri($"ws://127.0.0.1:{_localPort}{path}");
            await localWs.ConnectAsync(uri, ct);

            var buffer = new byte[16 * 1024];
            using var ms = new MemoryStream();
            while (localWs.State == WebSocketState.Open && relaySocket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var result = await localWs.ReceiveAsync(buffer, ct);
                if (result.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    var text = RelayWire.EncodeTextFrame(ms.GetBuffer(), (int)ms.Length);
                    ms.SetLength(0);
                    await RelayWire.SendEnvelopeAsync(relaySocket, writeLock, new RelayEnvelope
                    {
                        Type = "ws.msg",
                        Id = streamId,
                        Text = text,
                    }, ct);
                }
            }
        }
        catch
        {
            // Stream closed or failed
        }
        finally
        {
            localStreams.TryRemove(streamId, out _);
            try { localWs.Dispose(); } catch { }
            try
            {
                await RelayWire.SendEnvelopeAsync(relaySocket, writeLock, new RelayEnvelope
                {
                    Type = "ws.close",
                    Id = streamId,
                }, CancellationToken.None);
            }
            catch { }
        }
    }

    private Uri BuildRelayWsUri(string relayBaseUrl)
    {
        var clean = relayBaseUrl.Trim().TrimEnd('/');
        if (clean.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            clean = "wss://" + clean["https://".Length..];
        else if (clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            clean = "ws://" + clean["http://".Length..];
        else if (!clean.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) && !clean.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            clean = "wss://" + clean;

        var platform = OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsWindows() ? "win32" : "linux";
        var lanEndpoint = RemoteAccessStore.DiscoverEndpoints(_localPort).FirstOrDefault(e => e.Kind is "tailscale" or "lan")?.Url ?? "";

        var query = $"envId={Uri.EscapeDataString(_store.EnvironmentId)}"
            + $"&name={Uri.EscapeDataString(_store.MachineName)}"
            + $"&platform={Uri.EscapeDataString(platform)}"
            + $"&version={Uri.EscapeDataString(AppVersion.Display)}"
            + $"&lanUrl={Uri.EscapeDataString(lanEndpoint)}";
        return new Uri($"{clean}/relay/v1/host/connect?{query}");
    }

    private async Task WaitForChangeOrDelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        CancellationTokenSource waitCts;
        lock (_stateLock)
        {
            _reconnectSignalCts?.Dispose();
            _reconnectSignalCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            waitCts = _reconnectSignalCts;
        }
        try
        {
            await Task.Delay(delay, waitCts.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // TriggerReconfigure woke us up early.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _store.Changed -= TriggerReconfigure;
        CancellationTokenSource? cts;
        Task? task;
        lock (_stateLock)
        {
            cts = _runnerCts;
            task = _runnerTask;
            _runnerCts = null;
            _runnerTask = null;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        if (task is not null)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
