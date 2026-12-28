using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Blazorly.Harness.Core.Mcp;

public static class McpServerScope
{
    public const string Global = "global";
    public const string Project = "project";

    public static string Normalize(string? scope) =>
        string.Equals(scope, Project, StringComparison.OrdinalIgnoreCase) ? Project : Global;
}

public static class McpApprovalMode
{
    public const string Default = "default";
    public const string Always = "always";
    public const string Never = "never";
}

/// <summary>
/// One configured MCP server (local stdio command or remote HTTP/SSE endpoint).
/// Legacy entries without <see cref="Enabled"/> default to enabled.
/// </summary>
public sealed class McpServerConfig
{
    private static readonly Regex NamePattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    public McpServerConfig()
    {
    }

    /// <summary>Compatibility constructor for callers that pass stdio fields positionally (ACP).</summary>
    public McpServerConfig(string name, string command, IReadOnlyList<string>? args, IReadOnlyDictionary<string, string>? env)
    {
        Name = name;
        Command = command;
        Args = args?.ToList() ?? [];
        Env = env is null ? null : new Dictionary<string, string>(env, StringComparer.Ordinal);
        Transport = "stdio";
    }

    public string Name { get; set; } = "";

    /// <summary>Null means enabled (back-compat with pre-Enabled mcp.json files).</summary>
    public bool? Enabled { get; set; }

    [JsonIgnore]
    public bool IsEnabled => Enabled ?? true;

    /// <summary>stdio | http | sse. "http" uses AutoDetect (Streamable HTTP with legacy SSE fallback).</summary>
    public string Transport { get; set; } = "stdio";

    public string? Command { get; set; }
    public List<string> Args { get; set; } = [];
    public Dictionary<string, string>? Env { get; set; }
    public string? WorkingDirectory { get; set; }

    public string? Url { get; set; }
    public Dictionary<string, string>? Headers { get; set; }

    /// <summary>none | bearer | oauth</summary>
    public string AuthType { get; set; } = "none";

    public string? BearerToken { get; set; }
    public string? BearerTokenEnv { get; set; }

    /// <summary>default | always | never</summary>
    public string Approval { get; set; } = McpApprovalMode.Default;

    public int? CallTimeoutMs { get; set; }
    public bool? DeferLoading { get; set; }

    public static string NormalizeTransport(string? transport) => (transport ?? "stdio").Trim().ToLowerInvariant() switch
    {
        "" or "stdio" or "command" or "local" => "stdio",
        "http" or "streamable-http" or "streamable_http" or "streamablehttp" => "http",
        "auto" or "auto-detect" => "http",
        "sse" => "sse",
        var other => other,
    };

    public static string NormalizeAuthType(string? authType) => (authType ?? "none").Trim().ToLowerInvariant() switch
    {
        "" or "none" => "none",
        "bearer" or "token" or "header" => "bearer",
        "oauth" => "oauth",
        var other => other,
    };

    public static string NormalizeApproval(string? approval) => (approval ?? "default").Trim().ToLowerInvariant() switch
    {
        "" or "default" or "auto" => McpApprovalMode.Default,
        "always" or "ask" or "prompt" => McpApprovalMode.Always,
        "never" or "off" => McpApprovalMode.Never,
        var other => other,
    };

    public McpServerConfig NormalizedCopy()
    {
        var copy = Clone();
        copy.Name = (copy.Name ?? "").Trim();
        copy.Transport = NormalizeTransport(copy.Transport);
        copy.Command = string.IsNullOrWhiteSpace(copy.Command) ? null : copy.Command.Trim();
        copy.Args = copy.Args?.Where(a => a is not null).ToList() ?? [];
        copy.Env = CleanMap(copy.Env);
        copy.WorkingDirectory = string.IsNullOrWhiteSpace(copy.WorkingDirectory) ? null : ExpandHome(copy.WorkingDirectory.Trim());
        copy.Url = string.IsNullOrWhiteSpace(copy.Url) ? null : copy.Url.Trim();
        copy.Headers = CleanMap(copy.Headers);
        copy.AuthType = NormalizeAuthType(copy.AuthType);
        copy.BearerToken = string.IsNullOrWhiteSpace(copy.BearerToken) ? null : copy.BearerToken.Trim();
        copy.BearerTokenEnv = string.IsNullOrWhiteSpace(copy.BearerTokenEnv) ? null : copy.BearerTokenEnv.Trim();
        copy.Approval = NormalizeApproval(copy.Approval);
        copy.Enabled = IsEnabled;
        if (copy.Transport == "stdio")
        {
            copy.Url = null;
            copy.Headers = null;
            copy.AuthType = "none";
            copy.BearerToken = null;
            copy.BearerTokenEnv = null;
        }
        else
        {
            copy.Command = null;
            copy.Args = [];
            copy.Env = null;
            copy.WorkingDirectory = null;
        }
        return copy;
    }

    public void Validate()
    {
        var name = (Name ?? "").Trim();
        if (!NamePattern.IsMatch(name))
            throw new ArgumentException("Server name must be 1-64 letters, digits, dashes or underscores (e.g. github, my-server).");
        var transport = NormalizeTransport(Transport);
        if (transport is not ("stdio" or "http" or "sse"))
            throw new ArgumentException($"Unknown transport '{Transport}'. Use stdio, http, or sse.");
        if (transport == "stdio")
        {
            if (string.IsNullOrWhiteSpace(Command))
                throw new ArgumentException("Command is required for a local (stdio) MCP server (e.g. npx, uvx, python3).");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(Url)
                || !Uri.TryCreate(Url.Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
                throw new ArgumentException("URL must be an absolute http:// or https:// URL for a remote MCP server.");
            var auth = NormalizeAuthType(AuthType);
            if (auth is not ("none" or "bearer" or "oauth"))
                throw new ArgumentException($"Unknown auth type '{AuthType}'. Use none, bearer, or oauth.");
        }
        var approval = NormalizeApproval(Approval);
        if (approval is not (McpApprovalMode.Default or McpApprovalMode.Always or McpApprovalMode.Never))
            throw new ArgumentException($"Unknown approval mode '{Approval}'. Use default, always, or never.");
        if (CallTimeoutMs is < 1000 or > 3_600_000)
            throw new ArgumentException("Call timeout must be between 1000 ms and 3600000 ms (1 hour).");
    }

    public McpServerConfig Clone() => new()
    {
        Name = Name,
        Enabled = Enabled,
        Transport = Transport,
        Command = Command,
        Args = Args is null ? [] : [.. Args],
        Env = Env is null ? null : new Dictionary<string, string>(Env, StringComparer.Ordinal),
        WorkingDirectory = WorkingDirectory,
        Url = Url,
        Headers = Headers is null ? null : new Dictionary<string, string>(Headers, StringComparer.Ordinal),
        AuthType = AuthType,
        BearerToken = BearerToken,
        BearerTokenEnv = BearerTokenEnv,
        Approval = Approval,
        CallTimeoutMs = CallTimeoutMs,
        DeferLoading = DeferLoading,
    };

    public string Fingerprint() => System.Text.Json.JsonSerializer.Serialize(NormalizedCopy(), FingerprintJson);

    private static readonly System.Text.Json.JsonSerializerOptions FingerprintJson = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static Dictionary<string, string>? CleanMap(Dictionary<string, string>? map)
    {
        if (map is null) return null;
        var clean = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in map)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            clean[k.Trim()] = v ?? "";
        }
        return clean.Count == 0 ? null : clean;
    }

    private static string ExpandHome(string path)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return path.Length <= 2 ? home : Path.Combine(home, path[2..]);
        }
        return path;
    }
}
