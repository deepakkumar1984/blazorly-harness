using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Blazorly.Harness.Web.Relay;

public sealed class RelayEnvelope
{
    public string Type { get; set; } = ""; // "ping" | "pong" | "http.req" | "http.res" | "ws.open" | "ws.msg" | "ws.close"
    public string? Id { get; set; }
    public string? Method { get; set; }
    public string? PathAndQuery { get; set; }
    public int Status { get; set; }
    public Dictionary<string, string>? Headers { get; set; }
    public string? BodyBase64 { get; set; }
    public string? Text { get; set; }
}

internal static class RelayWire
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public static async Task SendEnvelopeAsync(WebSocket socket, SemaphoreSlim writeLock, RelayEnvelope envelope, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (socket.State == WebSocketState.Open)
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    public static async Task<RelayEnvelope?> ReceiveEnvelopeAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                if (ms.Length == 0) continue;
                return JsonSerializer.Deserialize<RelayEnvelope>(ms.GetBuffer().AsSpan(0, (int)ms.Length), JsonOptions);
            }
        }
        return null;
    }

    public static string EncodeTextFrame(byte[] bytes, int count) =>
        Encoding.UTF8.GetString(bytes, 0, count);
}
