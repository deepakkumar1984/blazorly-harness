using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazorly.Harness.Core.Mcp;
using Blazorly.Harness.Core.SystemPrompt;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Cli;

/// <summary>
/// `blazorly mcp` — Claude Code / Codex style CLI for MCP servers.
/// Mutations go to a running local daemon first (live apply) and fall back to the cross-process
/// locked mcp.json store (picked up within a few seconds by the daemon's config watcher).
/// </summary>
public static class McpCliCommand
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            Console.WriteLine(HelpText());
            return 0;
        }

        var sub = args[0].ToLowerInvariant();
        var rest = args[1..];
        try
        {
            return sub switch
            {
                "list" or "ls" => await ListAsync(rest),
                "get" => await GetAsync(rest),
                "add" => await AddAsync(rest, fromJsonArg: false),
                "add-json" => await AddAsync(rest, fromJsonArg: true),
                "remove" or "rm" or "delete" => await RemoveAsync(rest),
                "enable" => await EnableAsync(rest, true),
                "disable" => await EnableAsync(rest, false),
                "restart" => await RestartAsync(rest),
                "test" => await TestAsync(rest),
                "import" => await ImportAsync(rest),
                _ => Unknown(sub),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"mcp {sub} failed: {ex.Message}");
            return 1;
        }
    }

    private static string HelpText() => """
        blazorly mcp — manage Model Context Protocol (MCP) servers

        Usage:
          blazorly mcp list [--scope global|project] [--project-root <dir>] [--json]
          blazorly mcp get <name> [--scope global|project] [--json]
          blazorly mcp add <name> --command <cmd> [--args "<args>"] [options]
          blazorly mcp add <name> -- <cmd> [args...]
          blazorly mcp add <name> --url <url> [--transport http|sse] [options]
          blazorly mcp add-json <name> '<json>' [--scope global|project]
          blazorly mcp remove <name> [--scope global|project]
          blazorly mcp enable|disable <name> [--scope global|project]
          blazorly mcp restart <name> [--scope global|project]
          blazorly mcp test [name] [--url <url> | --command <cmd> --args "<args>"] [--allow-oauth]
          blazorly mcp import <file.json|json-string> [--scope global|project]

        Options for add / add-json / test:
          --transport <stdio|http|sse>  Connection transport (default: stdio, or http when --url is given)
          --command <cmd>               Executable for local stdio servers (e.g. npx, uvx, python3)
          --args "<a1 a2>"              Arguments string (parsed shell-style)
          --cwd <dir>                   Working directory for stdio servers
          --env KEY=VALUE               Environment variable (repeatable; ${VAR} expands at runtime)
          --url <url>                   Endpoint URL for http / sse servers
          --header KEY=VALUE            HTTP header (repeatable; ${VAR} expands at runtime)
          --auth <none|bearer|oauth>    Auth mode for remote servers (default: none)
          --bearer-token <token>        Bearer token value (supports ${VAR})
          --bearer-token-env <VAR>      Environment variable holding the bearer token
          --approval <default|always|never>
                                        Per-server tool approval policy (default: follow session permissions)
          --disabled                    Add the server turned off
          --scope <global|project>      Global ~/.blazorly/mcp.json (default) or project <workspace>/.blazorly/mcp.json
          --project-root <dir>          Workspace folder for project scope (default: current directory)
          --home <dir>                  Override harness home directory (writes files directly)
          --port <n>                    Local running Blazorly host port (default: 5080)
          --json                        Print machine-readable JSON

        Examples:
          blazorly mcp add filesystem -- npx -y @modelcontextprotocol/server-filesystem ~/code
          blazorly mcp add github --command npx --args "-y @modelcontextprotocol/server-github" --env GITHUB_PERSONAL_ACCESS_TOKEN=ghp_xxx
          blazorly mcp add context7 --url https://mcp.context7.com/mcp
          blazorly mcp add linear --url https://mcp.linear.app/mcp --auth oauth
          blazorly mcp add my-local-db --scope project --command uvx --args mcp-server-postgres --cwd .
        """;

    private sealed class CliFlags
    {
        public Dictionary<string, string?> Opts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> MultiEnv { get; } = [];
        public List<string> MultiHeader { get; } = [];
        public List<string> Positional { get; } = [];
        public List<string>? AfterDoubleDash { get; set; }

        public string? Get(string key) => Opts.TryGetValue(key, out var v) ? v : null;
        public bool Has(string key) => Opts.ContainsKey(key);
    }

    private static CliFlags ParseFlags(string[] args)
    {
        var f = new CliFlags();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--")
            {
                f.AfterDoubleDash = args[(i + 1)..].ToList();
                break;
            }
            if (!a.StartsWith("--", StringComparison.Ordinal))
            {
                f.Positional.Add(a);
                continue;
            }
            var body = a[2..];
            var eq = body.IndexOf('=');
            string key, val;
            if (eq >= 0)
            {
                key = body[..eq];
                val = body[(eq + 1)..];
            }
            else
            {
                key = body;
                val = key is "disabled" or "json" or "allow-oauth" or "no-daemon" ? "true"
                    : i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
            }
            if (key == "env") f.MultiEnv.Add(val);
            else if (key == "header") f.MultiHeader.Add(val);
            else f.Opts[key.ToLowerInvariant()] = val;
        }
        return f;
    }

    private static string ResolveHome(CliFlags f)
        => f.Get("home") is { Length: > 0 } h
            ? Path.GetFullPath(h)
            : RemoteAccessStore.ResolveHomeDirectory();

    private static (string Scope, string? ProjectRoot) ResolveScopeArgs(CliFlags f)
    {
        var scope = McpServerScope.Normalize(f.Get("scope"));
        string? root = f.Get("project-root") ?? f.Get("cwd-project");
        if (scope == McpServerScope.Project)
            root = Path.GetFullPath(root ?? Directory.GetCurrentDirectory());
        else
            root = null;
        return (scope, root);
    }

    private static McpServerConfig ParseServerFromFlags(CliFlags f, string name, McpServerConfig? existing = null)
    {
        var cmdAfterDash = f.AfterDoubleDash;
        var url = f.Get("url");
        var command = f.Get("command") ?? cmdAfterDash?.FirstOrDefault() ?? existing?.Command;
        var transportRaw = f.Get("transport");
        var transport = McpServerConfig.NormalizeTransport(
            transportRaw ?? (url is not null ? "http" : command is not null ? "stdio" : existing?.Transport ?? "stdio"));

        List<string> args;
        if (cmdAfterDash is { Count: > 1 })
            args = cmdAfterDash.Skip(1).ToList();
        else if (f.Get("args") is { } argsStr)
            args = SplitArgs(argsStr);
        else
            args = existing?.Args?.ToList() ?? [];

        var env = existing?.Env is { } e ? new Dictionary<string, string>(e) : new Dictionary<string, string>();
        foreach (var kv in f.MultiEnv) PutPair(env, kv);
        if (f.Opts.TryGetValue("env", out var singleEnv) && singleEnv is not null && !f.MultiEnv.Contains(singleEnv))
            PutPair(env, singleEnv);

        var headers = existing?.Headers is { } h ? new Dictionary<string, string>(h) : new Dictionary<string, string>();
        foreach (var kv in f.MultiHeader) PutPair(headers, kv);

        var auth = McpServerConfig.NormalizeAuthType(f.Get("auth") ?? existing?.AuthType ?? (f.Has("bearer-token") || f.Has("bearer-token-env") ? "bearer" : "none"));

        var cfg = new McpServerConfig
        {
            Name = name,
            Enabled = f.Has("disabled") ? false : existing?.Enabled ?? true,
            Transport = transport,
            Command = transport == "stdio" ? command : null,
            Args = transport == "stdio" ? args : [],
            WorkingDirectory = transport == "stdio" ? f.Get("cwd") ?? existing?.WorkingDirectory : null,
            Env = transport == "stdio" && env.Count > 0 ? env : null,
            Url = transport != "stdio" ? url ?? existing?.Url : null,
            Headers = transport != "stdio" && headers.Count > 0 ? headers : null,
            AuthType = transport != "stdio" ? auth : "none",
            BearerToken = f.Get("bearer-token") ?? (auth == existing?.AuthType ? existing?.BearerToken : null),
            BearerTokenEnv = f.Get("bearer-token-env") ?? (auth == existing?.AuthType ? existing?.BearerTokenEnv : null),
            Approval = f.Get("approval") ?? existing?.Approval ?? McpApprovalMode.Default,
            CallTimeoutMs = existing?.CallTimeoutMs,
            DeferLoading = existing?.DeferLoading,
        };
        return cfg.NormalizedCopy();
    }

    private static void PutPair(Dictionary<string, string> map, string pair)
    {
        var eq = pair.IndexOf('=');
        if (eq <= 0) throw new ArgumentException($"Expected KEY=VALUE, got '{pair}'.");
        map[pair[..eq].Trim()] = pair[(eq + 1)..];
    }

    internal static List<string> SplitArgs(string input)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(input)) return result;
        var current = new System.Text.StringBuilder();
        char? quote = null;
        var inToken = false;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (quote is not null)
            {
                if (ch == quote) quote = null;
                else current.Append(ch);
            }
            else if (ch is '"' or '\'')
            {
                quote = ch;
                inToken = true;
            }
            else if (char.IsWhiteSpace(ch))
            {
                if (inToken || current.Length > 0) { result.Add(current.ToString()); current.Clear(); inToken = false; }
            }
            else
            {
                current.Append(ch);
                inToken = true;
            }
        }
        if (inToken || current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static bool UseDaemon(CliFlags f) => f.Get("home") is null && !f.Has("no-daemon");
    private static string BaseUrl(CliFlags f)
        => $"http://127.0.0.1:{(f.Get("port") ?? "5080")}";

    private static async Task<bool> TryDaemonPostAsync(CliFlags f, string path, object payload, string verbForMessage)
    {
        if (!UseDaemon(f)) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            using var res = await http.PostAsJsonAsync(BaseUrl(f) + path, payload);
            var text = await res.Content.ReadAsStringAsync();
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(text);
                var ok = !doc.RootElement.TryGetProperty("ok", out var okEl) || okEl.ValueKind == JsonValueKind.True;
                Console.WriteLine(verbForMessage);
                if (!ok && doc.RootElement.TryGetProperty("error", out var err))
                    Console.Error.WriteLine("Note: " + err.GetString());
                return true;
            }
            Console.WriteLine(verbForMessage + " (saved to config; running host rejected live apply: HTTP " + (int)res.StatusCode + ")");
        }
        catch { /* daemon not running */ }
        return false;
    }

    private static async Task<int> ListAsync(string[] args)
    {
        var f = ParseFlags(args);
        var (scope, root) = ResolveScopeArgs(f);
        var home = ResolveHome(f);
        var jsonOnly = f.Has("json");

        if (UseDaemon(f) && !jsonOnly)
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
                using var res = await http.GetAsync($"{BaseUrl(f)}/api/mcp.list" + (root is not null ? $"?projectRoot={Uri.EscapeDataString(root)}" : ""));
                if (res.IsSuccessStatusCode)
                {
                    var text = await res.Content.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(text);
                    PrintServersFromJson(doc.RootElement.GetProperty("servers"), doc.RootElement.GetProperty("enableMcp").GetBoolean());
                    return 0;
                }
            }
            catch { /* fall through to file store */ }
        }

        var rows = new List<(string Name, string Scope, bool Enabled, string Detail, string Source)>();
        foreach (var s in LoadSafe(Path.Combine(home, "mcp.json")))
            if (scope != McpServerScope.Project) rows.Add((s.Name, "global", s.IsEnabled, DescribeTarget(s), Path.Combine(home, "mcp.json")));

        var projectRoot = root ?? (scope == McpServerScope.Project ? Directory.GetCurrentDirectory() : null);
        if (projectRoot is not null)
        {
            foreach (var s in LoadSafe(McpConfigStore.ProjectConfigPath(projectRoot)))
                rows.Add((s.Name, "project", s.IsEnabled, DescribeTarget(s), McpConfigStore.ProjectConfigPath(projectRoot)));
        }
        else if (scope == McpServerScope.Global)
        {
            // Show project servers for cwd if a project config exists there.
            foreach (var s in LoadSafe(McpConfigStore.ProjectConfigPath(Directory.GetCurrentDirectory())))
                rows.Add((s.Name, "project", s.IsEnabled, DescribeTarget(s), McpConfigStore.ProjectConfigPath(Directory.GetCurrentDirectory())));
        }

        if (rows.Count == 0)
        {
            if (jsonOnly) Console.WriteLine("[]");
            else Console.WriteLine("No MCP servers configured. Add one with `blazorly mcp add <name> -- <command>` or in Settings → MCP servers.");
            return 0;
        }
        if (jsonOnly)
        {
            Console.WriteLine(JsonSerializer.Serialize(rows.Select(r => new { name = r.Name, scope = r.Scope, enabled = r.Enabled, target = r.Detail }), PrettyJson));
            return 0;
        }

        Console.WriteLine($"{"NAME",-20} {"SCOPE",-8} {"ENABLED",-8} {"TARGET"}");
        foreach (var r in rows.OrderBy(x => x.Scope).ThenBy(x => x.Name, StringComparer.Ordinal))
            Console.WriteLine($"{r.Name,-20} {r.Scope,-8} {(r.Enabled ? "yes" : "no"),-8} {r.Detail}");
        Console.WriteLine($"Config: {Path.Combine(home, "mcp.json")}");
        return 0;
    }

    private static void PrintServersFromJson(JsonElement serversEl, bool enableMcp)
    {
        if (serversEl.ValueKind != JsonValueKind.Array || serversEl.GetArrayLength() == 0)
        {
            Console.WriteLine("No MCP servers configured. Add one with `blazorly mcp add <name> -- <command>` or in Settings → MCP servers.");
            return;
        }
        if (!enableMcp) Console.WriteLine("(Note: MCP is disabled globally — servers are saved but paused.)");
        Console.WriteLine($"{"NAME",-20} {"SCOPE",-8} {"STATE",-12} {"TOOLS",-6} TARGET");
        foreach (var s in serversEl.EnumerateArray())
        {
            var name = s.GetProperty("name").GetString() ?? "";
            var scope = s.GetProperty("scope").GetString() ?? "global";
            var enabled = s.GetProperty("enabled").GetBoolean();
            var state = enabled ? (s.GetProperty("state").GetString() ?? "") : "disabled";
            var tools = s.GetProperty("toolCount").GetInt32().ToString();
            var transport = s.GetProperty("transport").GetString() ?? "stdio";
            string target;
            if (transport == "stdio")
            {
                var parts = new List<string>();
                if (s.TryGetProperty("command", out var c) && c.ValueKind == JsonValueKind.String) parts.Add(c.GetString()!);
                if (s.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Array)
                    foreach (var item in a.EnumerateArray()) parts.Add(item.GetString() ?? "");
                target = string.Join(' ', parts);
            }
            else
            {
                target = s.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? "" : "";
            }
            if (target.Length > 64) target = target[..64] + "…";
            Console.WriteLine($"{name,-20} {scope,-8} {state,-12} {tools,-6} {target}");
        }
        Console.WriteLine("\nRun `blazorly mcp get <name>` for details, or use Settings → MCP servers in the web UI.");
    }

    private static async Task<int> GetAsync(string[] args)
    {
        var f = ParseFlags(args);
        if (f.Positional.Count == 0) { Console.Error.WriteLine("usage: blazorly mcp get <name>"); return 1; }
        var name = f.Positional[0];
        var (scope, root) = ResolveScopeArgs(f);
        var store = StoreFor(scope, root, ResolveHome(f));
        var cfg = store.Load().FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
        if (cfg is null) { Console.Error.WriteLine($"MCP server '{name}' not found in {scope} scope."); return 1; }

        if (f.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                name = cfg.Name,
                scope,
                projectRoot = root,
                enabled = cfg.IsEnabled,
                transport = cfg.Transport,
                command = cfg.Command,
                args = cfg.Args,
                env = cfg.Env?.ToDictionary(kv => kv.Key, kv => Mask(kv.Value)),
                url = cfg.Url,
                headers = cfg.Headers?.ToDictionary(kv => kv.Key, kv => Mask(kv.Value)),
                authType = cfg.AuthType,
                approval = cfg.Approval,
                configPath = store.FilePath,
            }, PrettyJson));
            return 0;
        }

        Console.WriteLine($"Name:      {cfg.Name} ({scope}{(root is not null ? " — " + root : "")})");
        Console.WriteLine($"Enabled:   {(cfg.IsEnabled ? "yes" : "no")}");
        Console.WriteLine($"Transport: {cfg.Transport}");
        if (cfg.Transport == "stdio")
        {
            Console.WriteLine($"Command:   {cfg.Command}");
            Console.WriteLine($"Args:      {string.Join(' ', cfg.Args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");
            if (cfg.WorkingDirectory is not null) Console.WriteLine($"Cwd:       {cfg.WorkingDirectory}");
            if (cfg.Env is { Count: > 0 })
                foreach (var kv in cfg.Env) Console.WriteLine($"Env:       {kv.Key}={Mask(kv.Value)}");
        }
        else
        {
            Console.WriteLine($"URL:       {cfg.Url}");
            Console.WriteLine($"Auth:      {cfg.AuthType}{(cfg.HasTokenHint() ? " (token set)" : "")}");
            if (cfg.Headers is { Count: > 0 })
                foreach (var kv in cfg.Headers) Console.WriteLine($"Header:    {kv.Key}={Mask(kv.Value)}");
        }
        Console.WriteLine($"Approval:  {cfg.Approval}");
        Console.WriteLine($"Config:    {store.FilePath}");
        return 0;
    }

    private static async Task<int> AddAsync(string[] args, bool fromJsonArg)
    {
        var f = ParseFlags(args);
        string? name;
        McpServerConfig cfg;

        if (fromJsonArg)
        {
            var jsonStr = f.Positional.Count >= 2 ? f.Positional[1] : f.Positional.Count == 1 ? f.Positional[0] : null;
            name = f.Positional.Count >= 2 ? f.Positional[0] : f.Get("name");
            if (jsonStr is null) { Console.Error.WriteLine("usage: blazorly mcp add-json <name> '<json>'"); return 1; }
            using var doc = JsonDocument.Parse(jsonStr);
            cfg = McpConfigStore.FromElement(doc.RootElement, name).NormalizedCopy();
            name = cfg.Name;
        }
        else
        {
            name = f.Positional.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(name))
            {
                Console.Error.WriteLine("usage: blazorly mcp add <name> [--command <cmd> --args \"...\"] | [--url <url>] | -- <cmd> [args...]");
                return 1;
            }
            cfg = ParseServerFromFlags(f, name);
        }

        var (scope, root) = ResolveScopeArgs(f);
        var home = ResolveHome(f);
        cfg.Validate();

        if (await TryDaemonPostAsync(f, "/api/mcp.save",
            new { server = cfg, scope, projectRoot = root },
            $"Saved MCP server '{cfg.Name}' ({scope} scope) and connected."))
            return 0;

        var store = StoreFor(scope, root, home);
        store.Upsert(cfg);
        Console.WriteLine($"Saved MCP server '{cfg.Name}' ({scope} scope) to {store.FilePath}.");
        Console.WriteLine("A running Blazorly host picks up this change within a few seconds.");
        return 0;
    }

    private static async Task<int> RemoveAsync(string[] args)
    {
        var f = ParseFlags(args);
        if (f.Positional.Count == 0) { Console.Error.WriteLine("usage: blazorly mcp remove <name>"); return 1; }
        var name = f.Positional[0];
        var (scope, root) = ResolveScopeArgs(f);
        var home = ResolveHome(f);

        if (await TryDaemonPostAsync(f, "/api/mcp.remove",
            new { name, scope, projectRoot = root },
            $"Removed MCP server '{name}' ({scope} scope)."))
            return 0;

        var store = StoreFor(scope, root, home);
        if (!store.Remove(name))
        {
            Console.Error.WriteLine($"MCP server '{name}' not found in {scope} scope.");
            return 1;
        }
        McpFileTokenCache.Clear(Path.Combine(home, "mcp-oauth"), McpClientService.OAuthKey(name, scope, root));
        Console.WriteLine($"Removed MCP server '{name}' ({scope} scope).");
        return 0;
    }

    private static async Task<int> EnableAsync(string[] args, bool enabled)
    {
        var f = ParseFlags(args);
        if (f.Positional.Count == 0) { Console.Error.WriteLine($"usage: blazorly mcp {(enabled ? "enable" : "disable")} <name>"); return 1; }
        var name = f.Positional[0];
        var (scope, root) = ResolveScopeArgs(f);
        var home = ResolveHome(f);

        if (await TryDaemonPostAsync(f, "/api/mcp.enable",
            new { name, enabled, scope, projectRoot = root },
            $"{(enabled ? "Enabled" : "Disabled")} MCP server '{name}' ({scope} scope)."))
            return 0;

        var store = StoreFor(scope, root, home);
        if (!store.SetEnabled(name, enabled))
        {
            Console.Error.WriteLine($"MCP server '{name}' not found in {scope} scope.");
            return 1;
        }
        Console.WriteLine($"{(enabled ? "Enabled" : "Disabled")} MCP server '{name}' ({scope} scope).");
        return 0;
    }

    private static async Task<int> RestartAsync(string[] args)
    {
        var f = ParseFlags(args);
        if (f.Positional.Count == 0) { Console.Error.WriteLine("usage: blazorly mcp restart <name>"); return 1; }
        var name = f.Positional[0];
        var (scope, root) = ResolveScopeArgs(f);
        if (await TryDaemonPostAsync(f, "/api/mcp.restart",
            new { name, scope, projectRoot = root },
            $"Restarting MCP server '{name}'…"))
            return 0;
        Console.Error.WriteLine("No running local Blazorly host found. Start `blazorly` to run MCP servers, or check status with `blazorly mcp test " + name + "`.");
        return 1;
    }

    private static async Task<int> TestAsync(string[] args)
    {
        var f = ParseFlags(args);
        var (scope, root) = ResolveScopeArgs(f);
        var home = ResolveHome(f);
        McpServerConfig cfg;

        if (f.Positional.Count >= 1 && !f.Has("url") && !f.Has("command") && f.AfterDoubleDash is null)
        {
            var store = StoreFor(scope, root, home);
            cfg = store.Load().FirstOrDefault(c => string.Equals(c.Name, f.Positional[0], StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"MCP server '{f.Positional[0]}' not found in {scope} scope.");
        }
        else
        {
            var name = f.Positional.FirstOrDefault() ?? "test-probe";
            cfg = ParseServerFromFlags(f, name);
        }
        cfg.Validate();

        if (UseDaemon(f) && cfg.AuthType == "oauth")
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                using var res = await http.PostAsJsonAsync(BaseUrl(f) + "/api/mcp.test",
                    new { server = cfg, scope, projectRoot = root, allowOAuth = f.Has("allow-oauth") });
                if (res.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                    return PrintProbeResult(doc.RootElement.GetProperty("ok").GetBoolean(),
                        doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null,
                        doc.RootElement.GetProperty("tools"));
                }
            }
            catch { }
        }

        await using var ctx = HarnessContext.CreateRoot();
        var prompt = new SystemPromptService(ctx);
        var tools = new ToolRuntime(ctx, prompt);
        var mcp = new McpClientService(tools, new McpOptions
        {
            ConfigPath = Path.Combine(home, "mcp.json"),
            HomeDirectory = home,
            AllowInteractiveOAuth = f.Has("allow-oauth"),
        });
        var result = await mcp.ProbeAsync(cfg, allowOAuth: f.Has("allow-oauth"));

        if (f.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = result.Ok,
                error = result.Error,
                needsOAuth = result.NeedsOAuth,
                tools = result.Tools.Select(t => new { name = t.Name, description = t.Description }),
            }, PrettyJson));
            return result.Ok ? 0 : 1;
        }

        if (!result.Ok)
        {
            Console.Error.WriteLine($"Connection failed: {result.Error}");
            if (result.NeedsOAuth) Console.Error.WriteLine("Sign in from Settings → MCP servers (click Sign in), or run with --allow-oauth.");
            return 1;
        }
        Console.WriteLine($"Connected! {result.Tools.Count} tool(s) available:");
        foreach (var t in result.Tools)
        {
            var d = t.Description.Length > 90 ? t.Description[..90] + "…" : t.Description;
            Console.WriteLine($"  mcp__{cfg.Name}__{t.Name} — {d}");
        }
        return 0;
    }

    private static int PrintProbeResult(bool ok, string? error, JsonElement tools)
    {
        if (!ok) { Console.Error.WriteLine($"Connection failed: {error}"); return 1; }
        Console.WriteLine($"Connected! {tools.GetArrayLength()} tool(s) available:");
        foreach (var t in tools.EnumerateArray())
            Console.WriteLine($"  - {t.GetProperty("name").GetString()}");
        return 0;
    }

    private static async Task<int> ImportAsync(string[] args)
    {
        var f = ParseFlags(args);
        if (f.Positional.Count == 0) { Console.Error.WriteLine("usage: blazorly mcp import <file.json|json-string>"); return 1; }
        var input = f.Positional[0];
        var json = File.Exists(input) ? await File.ReadAllTextAsync(input) : input;
        var parsed = McpConfigStore.ParseJsonList(json);
        var (scope, root) = ResolveScopeArgs(f);
        var store = StoreFor(scope, root, ResolveHome(f));
        foreach (var cfg in parsed) store.Upsert(cfg);
        Console.WriteLine($"Imported {parsed.Count} server(s) into {scope} scope ({store.FilePath}).");
        return 0;
    }

    private static IEnumerable<McpServerConfig> LoadSafe(string path)
    {
        try { return new McpConfigStore(path).Load(); }
        catch { return []; }
    }

    private static McpConfigStore StoreFor(string scope, string? projectRoot, string home)
        => scope == McpServerScope.Project
            ? new McpConfigStore(McpConfigStore.ProjectConfigPath(projectRoot ?? Directory.GetCurrentDirectory()))
            : new McpConfigStore(Path.Combine(home, "mcp.json"));

    private static string DescribeTarget(McpServerConfig s) => s.Transport == "stdio"
        ? string.Join(' ', new[] { s.Command ?? "" }.Concat(s.Args ?? []).Where(x => x.Length > 0))
        : $"{s.Url} ({s.AuthType})";

    private static string Mask(string v)
        => string.IsNullOrEmpty(v) ? "(empty)" : v.Contains("${", StringComparison.Ordinal) ? v : "••••";

    private static int Unknown(string sub)
    {
        Console.Error.WriteLine($"unknown mcp subcommand '{sub}' — run `blazorly mcp --help`");
        return 1;
    }

    private static bool HasTokenHint(this McpServerConfig c)
        => !string.IsNullOrEmpty(c.BearerToken) || !string.IsNullOrEmpty(c.BearerTokenEnv);
}
