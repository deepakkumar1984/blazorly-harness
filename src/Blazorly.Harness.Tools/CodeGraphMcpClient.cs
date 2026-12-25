using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Blazorly.Harness.Core.Tools;

namespace Blazorly.Harness.Tools;

public sealed record CodeGraphMcpResult(string Text, bool IsError);

/// <summary>
/// Single long-lived direct-mode (`serve --mcp` with CODEGRAPH_NO_DAEMON=1) stdio MCP client.
/// Passing projectPath per tools/call lets one process serve multiple workspaces; CodeGraph's
/// file watcher and catch-up sync keep open projects fresh. Process lifetime is owned here.
/// </summary>
public sealed class CodeGraphMcpClient : IAsyncDisposable
{
    private readonly CodeGraphSidecarService _owner;
    private readonly object _lifecycleLock = new();
    private readonly SemaphoreSlim _callGate = new(1, 1);
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly List<string> _stderrTail = [];
    private readonly object _stderrLock = new();

    private Process? _process;
    private StreamWriter? _stdin;
    private long _nextId;
    private int _started;

    public CodeGraphMcpClient(CodeGraphSidecarService owner)
    {
        _owner = owner;
    }

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleLock)
            {
                try { return _process is { HasExited: false }; }
                catch { return false; }
            }
        }
    }

    public IReadOnlyList<string> StderrTail()
    {
        lock (_stderrLock) return [.. _stderrTail];
    }

    private void AddStderr(string line)
    {
        lock (_stderrLock)
        {
            _stderrTail.Add(line);
            if (_stderrTail.Count > 50) _stderrTail.RemoveAt(0);
        }
    }

    public async Task EnsureStartedAsync(CancellationToken ct)
    {
        lock (_lifecycleLock)
        {
            if (_started == 1 && _process is { HasExited: false }) return;
        }

        await _owner.EnsureInstalledAsync(ct).ConfigureAwait(false);

        Process proc;
        lock (_lifecycleLock)
        {
            if (_started == 1 && _process is { HasExited: false }) return;
            CleanupProcessLocked();

            var psi = _owner.BuildStartInfo(["serve", "--mcp", "--no-telemetry"], _owner.Options.HomeDirectory, redirectStdin: true);
            proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.Start();
            _process = proc;
            _stdin = proc.StandardInput;
            _stdin.AutoFlush = true;
            _started = 1;
        }

        _ = Task.Run(() => StdoutLoopAsync(proc), CancellationToken.None);
        _ = Task.Run(() => StderrLoopAsync(proc), CancellationToken.None);

        proc.Exited += (_, _) => OnProcessExited(proc);

        using var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        initCts.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            await SendRequestAsync("initialize", new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { },
                clientInfo = new { name = "blazorly-harness", version = CodeGraphSidecarService.CurrentAssemblyVersion() },
            }, initCts.Token).ConfigureAwait(false);

            await SendNotificationAsync("notifications/initialized", new { }, initCts.Token).ConfigureAwait(false);
        }
        catch
        {
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_process, proc))
                {
                    CodeGraphSidecarService.TryKillTree(proc);
                    CleanupProcessLocked();
                }
            }
            throw;
        }
    }

    public async Task<CodeGraphMcpResult> CallToolAsync(
        string mcpToolName,
        Dictionary<string, object?> arguments,
        string workspaceRoot,
        bool ensureIndexed,
        CancellationToken ct,
        int? timeoutMs = null)
    {
        await _callGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var fullRoot = Path.GetFullPath(workspaceRoot);
            arguments["projectPath"] = fullRoot;

            if (ensureIndexed && !CodeGraphSidecarService.HasIndexFiles(fullRoot))
            {
                await _owner.RunIndexAsync(fullRoot, "full", null, ct).ConfigureAwait(false);
            }

            for (var attempt = 0; attempt < 2; attempt++)
            {
                await EnsureStartedAsync(ct).ConfigureAwait(false);
                try
                {
                    var result = await SendRequestAsync("tools/call", new
                    {
                        name = mcpToolName,
                        arguments = arguments,
                    }, ct, timeoutMs ?? _owner.Options.CallTimeoutMs).ConfigureAwait(false);

                    return ParseToolResult(result);
                }
                catch (ToolException ex) when (ex.Code == "CODEGRAPH_MCP_EXITED" && attempt == 0 && !ct.IsCancellationRequested)
                {
                    lock (_lifecycleLock) CleanupProcessLocked();
                }
            }

            throw new ToolException("CODEGRAPH_MCP_EXITED", "CodeGraph MCP server exited unexpectedly.");
        }
        finally
        {
            _callGate.Release();
        }
    }

    private static CodeGraphMcpResult ParseToolResult(JsonElement result)
    {
        var isError = result.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True;
        var parts = new List<string>();
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var t) && t.GetString() == "text"
                    && block.TryGetProperty("text", out var text))
                {
                    parts.Add(text.GetString() ?? "");
                }
            }
        }
        return new CodeGraphMcpResult(string.Join("\n", parts).Trim(), isError);
    }

    private async Task<JsonElement> SendRequestAsync(string method, object payload, CancellationToken ct, int timeoutMs = 45_000)
    {
        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        try
        {
            var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = payload });
            await WriteLineAsync(line, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _pending.TryRemove(id, out _);
                lock (_lifecycleLock)
                {
                    CodeGraphSidecarService.TryKillTree(_process);
                }
                throw new ToolException("TOOL_TIMEOUT", $"CodeGraph MCP '{method}' timed out after {timeoutMs / 1000}s.");
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task SendNotificationAsync(string method, object payload, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = payload });
        await WriteLineAsync(line, ct).ConfigureAwait(false);
    }

    private async Task SendRawResponseAsync(object response)
    {
        var line = JsonSerializer.Serialize(response);
        try { await WriteLineAsync(line, CancellationToken.None).ConfigureAwait(false); } catch { }
    }

    private async Task WriteLineAsync(string line, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StreamWriter writer;
            lock (_lifecycleLock)
            {
                if (_stdin is null) throw new ToolException("CODEGRAPH_MCP_EXITED", "CodeGraph MCP stdin is closed.");
                writer = _stdin;
            }
            await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new ToolException("CODEGRAPH_MCP_EXITED", $"CodeGraph MCP pipe closed: {ex.Message}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task StdoutLoopAsync(Process proc)
    {
        try
        {
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;

                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); }
                catch (JsonException)
                {
                    AddStderr("[stdout non-json] " + line);
                    continue;
                }

                using (doc)
                {
                    var root = doc.RootElement;
                    var hasId = root.TryGetProperty("id", out var idEl);
                    var hasMethod = root.TryGetProperty("method", out var methodEl);

                    if (hasMethod)
                    {
                        if (hasId)
                        {
                            var method = methodEl.GetString() ?? "";
                            if (method == "roots/list")
                            {
                                _ = SendRawResponseAsync(new { jsonrpc = "2.0", id = idEl.Clone(), result = new { roots = Array.Empty<object>() } });
                            }
                            else
                            {
                                _ = SendRawResponseAsync(new { jsonrpc = "2.0", id = idEl.Clone(), result = new { } });
                            }
                        }
                        continue;
                    }

                    if (hasId)
                    {
                        long id = idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var n) ? n : -1;
                        if (id >= 0 && _pending.TryRemove(id, out var tcs))
                        {
                            if (root.TryGetProperty("error", out var err))
                                tcs.TrySetException(new ToolException("CODEGRAPH_MCP_ERROR", err.GetRawText()));
                            else if (root.TryGetProperty("result", out var res))
                                tcs.TrySetResult(res.Clone());
                            else
                                tcs.TrySetException(new ToolException("CODEGRAPH_MCP_ERROR", "Malformed MCP response without result."));
                        }
                    }
                }
            }
        }
        catch
        {
            // Pipe closed during teardown.
        }
        finally
        {
            FailPending("CodeGraph MCP output stream closed.");
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_process, proc)) _started = 0;
            }
        }
    }

    private async Task StderrLoopAsync(Process proc)
    {
        try
        {
            while (true)
            {
                var line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false);
                if (line is null) break;
                if (line.Trim().Length > 0) AddStderr(line.Trim());
            }
        }
        catch
        {
            // Stream closed.
        }
    }

    private void OnProcessExited(Process proc)
    {
        lock (_lifecycleLock)
        {
            if (!ReferenceEquals(_process, proc)) return;
            _started = 0;
        }
        string detail;
        lock (_stderrLock) detail = string.Join(" | ", _stderrTail.TakeLast(3));
        FailPending($"CodeGraph MCP exited (code {SafeExitCode(proc)}). {detail}".Trim());
    }

    private static string SafeExitCode(Process proc)
    {
        try { return proc.ExitCode.ToString(); } catch { return "?"; }
    }

    private void FailPending(string message)
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetException(new ToolException("CODEGRAPH_MCP_EXITED", message));
        }
    }

    private void CleanupProcessLocked()
    {
        if (_stdin is not null)
        {
            try { _stdin.Close(); } catch { }
            _stdin = null;
        }
        if (_process is not null)
        {
            CodeGraphSidecarService.TryKillTree(_process);
            try { _process.Dispose(); } catch { }
            _process = null;
        }
        _started = 0;
    }

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        Process? proc;
        lock (_lifecycleLock)
        {
            if (_stdin is not null)
            {
                try { _stdin.Close(); } catch { }
                _stdin = null;
            }
            proc = _process;
        }

        if (proc is not null)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch
            {
                CodeGraphSidecarService.TryKillTree(proc);
            }
        }

        lock (_lifecycleLock)
        {
            CleanupProcessLocked();
        }
        FailPending("CodeGraph MCP client disposed.");
        _callGate.Dispose();
        _writeGate.Dispose();
    }
}
