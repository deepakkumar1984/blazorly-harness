using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blazorly.Harness.Core.Mcp;

/// <summary>
/// Reads and writes one mcp.json file (canonical shape <c>{"servers":[...]}</c>, legacy entries supported).
/// Also reads Claude/Codex <c>{"mcpServers": {"name": {...}}}</c> shape on import so hand-edited or pasted
/// configs work out of the box. Writes use a cross-process lock, atomic temp rename, and 0600 on Unix.
/// </summary>
public sealed class McpConfigStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _filePath;
    private readonly Lock _gate = new();

    public McpConfigStore(string filePath) => _filePath = filePath;

    public string FilePath => _filePath;

    public static string ProjectConfigPath(string workspaceRoot)
        => Path.Combine(workspaceRoot, ".blazorly", "mcp.json");

    public IReadOnlyList<McpServerConfig> Load() => LoadWithErrors().Servers;

    public (IReadOnlyList<McpServerConfig> Servers, IReadOnlyList<string> Errors) LoadWithErrors()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath)) return ([], []);
            var text = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(text)) return ([], []);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException($"mcp.json root must be a JSON object ({_filePath}).");
            return ParseEntries(doc.RootElement);
        }
    }

    public void SaveAll(IEnumerable<McpServerConfig> servers)
    {
        var normalized = new List<McpServerConfig>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var server in servers)
        {
            var copy = server.NormalizedCopy();
            copy.Validate();
            if (!seen.Add(copy.Name)) throw new ArgumentException($"Duplicate MCP server name '{copy.Name}'.");
            normalized.Add(copy);
        }

        using (AcquireFileLock())
        {
            lock (_gate)
            {
                WriteAtomically(new McpConfigFile(normalized));
            }
        }
    }

    public McpServerConfig Upsert(McpServerConfig server, string? previousName = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        var copy = server.NormalizedCopy();
        copy.Validate();

        using (AcquireFileLock())
        {
            lock (_gate)
            {
                var existing = LoadStrictForWrite();
                var targetKey = previousName?.Trim() is { Length: > 0 } prev ? prev : copy.Name;
                var index = existing.FindIndex(s => string.Equals(s.Name, targetKey, StringComparison.Ordinal));
                if (index >= 0)
                {
                    // Preserve stored secrets that the caller left out (e.g. masked edit form).
                    MergePreservedSecrets(existing[index], server, ref copy);
                    existing.RemoveAt(index);
                    if (previousName is not null && !string.Equals(previousName.Trim(), copy.Name, StringComparison.Ordinal))
                    {
                        var dupIdx = existing.FindIndex(s => string.Equals(s.Name, copy.Name, StringComparison.Ordinal));
                        if (dupIdx >= 0) existing.RemoveAt(dupIdx);
                    }
                    existing.Insert(Math.Min(index, existing.Count), copy);
                }
                else
                {
                    var dupIdx = existing.FindIndex(s => string.Equals(s.Name, copy.Name, StringComparison.Ordinal));
                    if (dupIdx >= 0) existing[dupIdx] = copy;
                    else existing.Add(copy);
                }
                WriteAtomically(new McpConfigFile(existing));
            }
        }
        return copy;
    }

    public bool Remove(string name)
    {
        using (AcquireFileLock())
        {
            lock (_gate)
            {
                var existing = LoadStrictForWrite();
                var removed = existing.RemoveAll(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                if (removed == 0) return false;
                WriteAtomically(new McpConfigFile(existing));
                return true;
            }
        }
    }

    public bool SetEnabled(string name, bool enabled)
    {
        using (AcquireFileLock())
        {
            lock (_gate)
            {
                var existing = LoadStrictForWrite();
                var idx = existing.FindIndex(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                if (idx < 0) return false;
                var updated = existing[idx].Clone();
                updated.Enabled = enabled;
                existing[idx] = updated;
                WriteAtomically(new McpConfigFile(existing));
                return true;
            }
        }
    }

    /// <summary>Merges stored secrets into a draft config for test-before-save without writing to disk.</summary>
    public McpServerConfig MergeForPreview(McpServerConfig incoming, string? previousName = null)
    {
        var copy = incoming.NormalizedCopy();
        var key = string.IsNullOrWhiteSpace(previousName) ? copy.Name : previousName.Trim();
        McpServerConfig? stored = null;
        try { stored = Load().FirstOrDefault(s => string.Equals(s.Name, key, StringComparison.Ordinal)); }
        catch { }
        if (stored is null) return copy;
        MergePreservedSecrets(stored, incoming, ref copy);
        return copy.NormalizedCopy();
    }

    private static void MergePreservedSecrets(McpServerConfig stored, McpServerConfig incomingRaw, ref McpServerConfig copy)
    {
        // Keep existing env/header/bearer secrets that the caller omitted or passed the keep sentinel for.
        if (incomingRaw.Env is null && stored.Env is { Count: > 0 })
            copy.Env = new Dictionary<string, string>(stored.Env, StringComparer.Ordinal);
        else if (incomingRaw.Env is { } incomingEnv && stored.Env is { Count: > 0 } storedEnv)
        {
            var merged = new Dictionary<string, string>(incomingEnv, StringComparer.Ordinal);
            foreach (var (key, value) in storedEnv)
                if (!merged.ContainsKey(key) || merged[key] == McpKeepSecret.Sentinel)
                    merged[key] = value;
            foreach (var key in merged.Where(kv => kv.Value == McpKeepSecret.Sentinel).Select(kv => kv.Key).ToList())
                merged.Remove(key);
            copy.Env = merged.Count == 0 ? null : merged;
        }

        if (incomingRaw.Headers is null && stored.Headers is { Count: > 0 })
            copy.Headers = new Dictionary<string, string>(stored.Headers, StringComparer.Ordinal);
        else if (incomingRaw.Headers is { } incomingHeaders && stored.Headers is { Count: > 0 } storedHeaders)
        {
            var merged = new Dictionary<string, string>(incomingHeaders, StringComparer.Ordinal);
            foreach (var (key, value) in storedHeaders)
                if (!merged.ContainsKey(key) || merged[key] == McpKeepSecret.Sentinel)
                    merged[key] = value;
            foreach (var key in merged.Where(kv => kv.Value == McpKeepSecret.Sentinel).Select(kv => kv.Key).ToList())
                merged.Remove(key);
            copy.Headers = merged.Count == 0 ? null : merged;
        }

        if (string.IsNullOrWhiteSpace(incomingRaw.BearerToken) || incomingRaw.BearerToken == McpKeepSecret.Sentinel)
            copy.BearerToken = stored.BearerToken;
        if (string.IsNullOrWhiteSpace(incomingRaw.BearerTokenEnv))
            copy.BearerTokenEnv = stored.BearerTokenEnv;
        if (string.IsNullOrWhiteSpace(incomingRaw.Approval))
            copy.Approval = stored.Approval;
        if (incomingRaw.CallTimeoutMs is null)
            copy.CallTimeoutMs = stored.CallTimeoutMs;
    }

    private List<McpServerConfig> LoadStrictForWrite()
    {
        if (!File.Exists(_filePath)) return [];
        var text = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(text)) return [];
        using var doc = JsonDocument.Parse(text); // throws on corrupt root JSON: never silently overwrite
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"mcp.json root must be a JSON object ({_filePath}).");
        return LoadWithErrors().Servers.ToList();
    }

    private static (IReadOnlyList<McpServerConfig> Servers, IReadOnlyList<string> Errors) ParseEntries(JsonElement root)
    {
        var list = new List<McpServerConfig>();
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddOne(McpServerConfig cfg)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(cfg.Name))
                    throw new ArgumentException("Server name is required.");
                var norm = cfg.NormalizedCopy();
                norm.Validate();
                if (!seen.Add(norm.Name))
                {
                    errors.Add($"Skipped duplicate MCP server '{norm.Name}'.");
                    return;
                }
                list.Add(norm);
            }
            catch (Exception ex)
            {
                errors.Add($"Skipped MCP entry '{cfg.Name}': {ex.Message}");
            }
        }

        if (root.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in servers.EnumerateArray())
            {
                try { AddOne(FromElement(el, null)); }
                catch (Exception ex) { errors.Add($"Skipped MCP entry: {ex.Message}"); }
            }
        }
        else if (root.TryGetProperty("mcpServers", out var map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in map.EnumerateObject())
            {
                try { AddOne(FromElement(prop.Value, prop.Name)); }
                catch (Exception ex) { errors.Add($"Skipped MCP entry '{prop.Name}': {ex.Message}"); }
            }
        }
        return (list, errors);
    }

    public static McpServerConfig FromElement(JsonElement el, string? fallbackName)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("server entry must be a JSON object");
        var cfg = JsonSerializer.Deserialize<McpServerConfig>(el.GetRawText(), JsonOptions) ?? new McpServerConfig();
        if (string.IsNullOrWhiteSpace(cfg.Name)) cfg.Name = fallbackName ?? "";
        if (el.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String && cfg.Transport == "stdio")
            cfg.Transport = typeEl.GetString() ?? "stdio";
        // Claude/Codex remote entries often only carry {"url": "https://..."} with no transport field.
        if (el.TryGetProperty("transport", out _) == false && el.TryGetProperty("type", out _) == false
            && string.IsNullOrWhiteSpace(cfg.Command) && !string.IsNullOrWhiteSpace(cfg.Url))
            cfg.Transport = "http";
        return cfg;
    }

    /// <summary>Writes a list of configs directly to a file path (used for JSON import preview / bulk save).</summary>
    public static IReadOnlyList<McpServerConfig> ParseJsonList(string json)
    {
        using var doc = JsonDocument.Parse(json);
        IReadOnlyList<McpServerConfig> servers;
        IReadOnlyList<string> errors;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            var tmp = new List<McpServerConfig>();
            foreach (var el in doc.RootElement.EnumerateArray())
                tmp.Add(FromElement(el, null));
            servers = tmp;
            errors = [];
            foreach (var s in servers) s.NormalizedCopy().Validate();
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            (servers, errors) = ParseEntries(doc.RootElement);
        }
        else
        {
            throw new ArgumentException("Paste a JSON object with \"servers\" or \"mcpServers\", or a JSON array of servers.");
        }
        if (servers.Count == 0 && errors.Count > 0)
            throw new ArgumentException(string.Join("; ", errors));
        return servers;
    }

    private sealed record McpConfigFile(IReadOnlyList<McpServerConfig> Servers);

    private FileStream AcquireFileLock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_filePath))!);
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

    private void WriteAtomically(McpConfigFile payload)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_filePath))!;
        Directory.CreateDirectory(dir);
        var tmp = _filePath + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var json = JsonSerializer.Serialize(payload, JsonOptions);
            File.WriteAllText(tmp, json);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }
            File.Move(tmp, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) { try { File.Delete(tmp); } catch { } }
        }
    }
}

public static class McpKeepSecret
{
    /// <summary>Sentinel value sent by edit forms to keep an existing stored env/header/bearer secret.</summary>
    public const string Sentinel = "__BLAZORLY_KEEP__";
}
