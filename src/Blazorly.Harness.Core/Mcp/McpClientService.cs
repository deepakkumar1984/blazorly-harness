using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Blazorly.Harness.Core.Credentials;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Core.Tools;
using Blazorly.Harness.Kernel;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ContentBlock = Blazorly.Harness.Llm.ContentBlock;
using TextBlock = Blazorly.Harness.Llm.TextBlock;

namespace Blazorly.Harness.Core.Mcp;

public sealed record McpOptions
{
    public required string ConfigPath { get; init; }
    public int ControlTimeoutMs { get; init; } = 30_000;
    public int CallTimeoutMs { get; init; } = 120_000;
    public int MaxRestartAttempts { get; init; } = 5;

    /// <summary>Harness home directory (~/.blazorly) for OAuth token storage.</summary>
    public string? HomeDirectory { get; init; }

    /// <summary>Resolves ${NAME} secret placeholders: environment first, then CredentialsService.</summary>
    public Func<string, string?>? ResolveSecret { get; init; }

    /// <summary>
    /// Host hook for interactive OAuth (browser + redirect capture). Null falls back to opening a
    /// loopback listener without auto-opening a browser (caller receives the authorization URL via
    /// <see cref="McpClientService.OAuthPrompted"/>).
    /// </summary>
    public Func<McpOAuthContext, CancellationToken, Task<AuthorizationResult?>>? OAuthAuthorizeAsync { get; init; }

    /// <summary>Default sandbox preset from settings.json when a session has not set one explicitly.</summary>
    public string? DefaultSandboxMode { get; set; }

    /// <summary>Whether MCP connects configured servers at startup (global enableMcp setting).</summary>
    public bool StartEnabled { get; init; } = true;

    /// <summary>Whether background connections may run interactive OAuth prompts (false for headless runs).</summary>
    public bool AllowInteractiveOAuth { get; init; } = true;

    /// <summary>
    /// How long an interactive OAuth sign-in may wait for the browser round-trip (or a manually
    /// pasted redirect URL). This is intentionally much longer than the RPC timeout: a person has
    /// to open the authorization page, approve access, and copy the redirect back.
    /// </summary>
    public int OAuthInteractiveTimeoutMs { get; init; } = 300_000;
}

public sealed record McpOAuthContext(string ServerName, string Scope, string? ProjectRoot, Uri AuthorizationUri, Uri RedirectUri);

public sealed record McpPendingOAuth(string Key, string Server, string Scope, string? ProjectRoot, string AuthorizationUrl, string RedirectUri, long StartedAtUnixMs);

public sealed record McpToolInfo(string Name, string Description);

public sealed record McpServerStatus(
    string Name,
    string Scope,
    string? ProjectRoot,
    bool Enabled,
    string Transport,
    string State,
    string? Command,
    IReadOnlyList<string> Args,
    string? WorkingDirectory,
    string? Url,
    string? AuthType,
    string? BearerTokenEnv,
    bool HasBearerToken,
    IReadOnlyList<string> EnvKeys,
    IReadOnlyDictionary<string, string> EnvHints,
    IReadOnlyList<string> HeaderKeys,
    IReadOnlyDictionary<string, string> HeaderHints,
    string Approval,
    int? CallTimeoutMs,
    bool? DeferLoading,
    bool HasOAuthToken,
    bool NeedsOAuth,
    int ToolCount,
    IReadOnlyList<string> Tools,
    string? LastError,
    IReadOnlyList<string> RecentLogs,
    string ConfigFile,
    string ConfigPath);

public sealed record McpProbeResult(bool Ok, string? Error, IReadOnlyList<McpToolInfo> Tools, bool NeedsOAuth)
{
    public static McpProbeResult Fail(string error, bool needsOAuth = false) => new(false, error, [], needsOAuth);
}

/// <summary>
/// Bridges MCP servers (stdio commands and remote HTTP/SSE endpoints) over the official C# SDK into
/// native tools named <c>mcp__&lt;server&gt;__&lt;tool&gt;</c>. Supports global (~/.blazorly/mcp.json) and
/// per-project (&lt;workspace&gt;/.blazorly/mcp.json) scopes, live add/edit/enable/disable/remove without
/// restart, reconnect supervision on transport close, and debounced tools/list_changed re-sync.
/// </summary>
public sealed partial class McpClientService : IAsyncDisposable
{
    public const string ServiceKey = "mcp";
    public const string ToolsListChangedMethod = "notifications/tools/list_changed";

    private readonly ToolRuntime _tools;
    private readonly McpOptions _options;
    private readonly ILogger _log;
    private readonly HarnessContext? _ctx;
    private readonly ConcurrentDictionary<string, ServerConnection> _connections = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _extraProjectRoots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (McpPendingOAuth Info, McpOAuthLoopback Loopback, Uri AuthUri)> _pendingOAuth = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _interactiveProbeGates = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly Lock _slotGate = new();
    private readonly Dictionary<string, McpToolSlot> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IDisposable> _slotRegistrations = new(StringComparer.Ordinal);
    private CancellationTokenSource _watcherCts = new();
    private int _started;
    private int _disposed;
    private int _globalEnabled = 1;

    /// <summary>Fired when the registered MCP tool set changes (topology or tool list sync).</summary>
    public event Action? TopologyChanged;

    /// <summary>Fired when a server begins an OAuth flow so front ends can show/open the URL.</summary>
    public event Func<McpOAuthContext, Task>? OAuthPrompted;

    public interface ILogger { void Write(string message); }

    public McpClientService(ToolRuntime tools, McpOptions options, ILogger? log = null)
    {
        _tools = tools;
        _options = options;
        _log = log ?? ConsoleLogger.Instance;
    }

    private McpClientService(HarnessContext ctx, ToolRuntime tools, McpOptions options, ILogger? log)
        : this(tools, options, log)
    {
        _ctx = ctx;
        var policySubscription = ctx.OnWaterfall<ToolExecution, PreToolDecision, PreToolDecision>(
            "tools/pre-execute", (execution, decision, next, ct) => HandlePreExecuteAsync(execution, decision, next, ct));
        ctx.Effect(policySubscription.Dispose);
    }

    public IReadOnlyList<ServerConnection> Servers =>
        _connections.Values.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();

    public bool IsGloballyEnabled => Volatile.Read(ref _globalEnabled) == 1;

    public string? DefaultSandboxMode { get => _options.DefaultSandboxMode; set => _options.DefaultSandboxMode = value; }

    public IReadOnlyList<McpPendingOAuth> PendingOAuthPrompts
        => _pendingOAuth.Values.Select(v => v.Info).OrderBy(p => p.StartedAtUnixMs).ToList();

    public bool SubmitOAuthInput(string server, string scope, string? projectRoot, string input)
    {
        foreach (var (key, entry) in _pendingOAuth.ToArray())
        {
            if (!string.Equals(entry.Info.Server, server, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(entry.Info.Scope, scope, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.Equals(NormalizePath(entry.Info.ProjectRoot), NormalizePath(projectRoot), StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.Loopback.TrySubmitInput(input, entry.AuthUri)) return true;
        }
        return false;
    }

    public bool CancelOAuthPrompt(string key)
    {
        if (_pendingOAuth.TryRemove(key, out var entry))
        {
            try { entry.Loopback.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
            return true;
        }
        return false;
    }

    internal void TrackPendingOAuth(string key, McpPendingOAuth info, McpOAuthLoopback loopback, Uri authUri)
        => _pendingOAuth[key] = (info, loopback, authUri);

    internal void UntrackPendingOAuth(string key)
        => _pendingOAuth.TryRemove(key, out _);

    public string OAuthTokenDirectory =>
        Path.Combine(_options.HomeDirectory ?? Path.GetDirectoryName(Path.GetFullPath(_options.ConfigPath)) ?? ".", "mcp-oauth");

    public static McpClientService Mount(HarnessContext ctx, McpOptions options, ILogger? log = null)
    {
        var service = new McpClientService(ctx, ctx.Get<ToolRuntime>(ToolRuntime.ServiceKey), options, log)
        {
            _globalEnabled = options.StartEnabled ? 1 : 0,
        };
        ctx.Provide(ServiceKey, service);
        ctx.Effect(() => service.DisposeAsync());
        service.Start();
        return service;
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        var globalStore = new McpConfigStore(_options.ConfigPath);
        IReadOnlyList<McpServerConfig> globalServers = [];
        try { globalServers = globalStore.Load(); }
        catch (Exception ex)
        {
            _log.Write($"[mcp] failed to read {_options.ConfigPath}: {ex.Message}");
        }
        foreach (var server in globalServers)
        {
            if (!server.IsEnabled || !IsGloballyEnabled) continue;
            var connection = CreateAndTrack(server, McpServerScope.Global, null, registerTools: true);
            connection.StartBackground();
        }
        SyncSlotsFromAllConnections();
        _ = RunConfigWatchLoopAsync(_watcherCts.Token);
    }

    public async Task SetGlobalEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        Volatile.Write(ref _globalEnabled, enabled ? 1 : 0);
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!enabled)
            {
                var all = _connections.Values.ToList();
                _connections.Clear();
                foreach (var conn in all) await StopAndDisposeAsync(conn).ConfigureAwait(false);
            }
            else
            {
                await ReconcileCoreAsync(ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
        SyncSlotsFromAllConnections();
        TopologyChanged?.Invoke();
    }

    public async Task<IReadOnlyList<McpServerStatus>> ListStatusesAsync(string? cwd = null, CancellationToken ct = default)
    {
        var desired = CollectDesiredConfigs();
        var list = new List<McpServerStatus>();
        var cwdNorm = NormalizePath(cwd);

        foreach (var item in desired)
        {
            var key = MakeKey(item.Scope, item.ProjectRoot, item.Config.Name);
            _connections.TryGetValue(key, out var conn);
            var status = BuildStatus(item.Config, item.Scope, item.ProjectRoot, conn, item.ConfigPath);
            // Hide a global server from a project view when a project server of the same name overrides it.
            if (item.Scope == McpServerScope.Global && cwdNorm is not null && conn is null)
            {
                var overridden = desired.Any(d => d.Scope == McpServerScope.Project
                    && string.Equals(d.Config.Name, item.Config.Name, StringComparison.Ordinal)
                    && cwdNorm.StartsWith(NormalizePath(d.ProjectRoot) ?? "\0", StringComparison.OrdinalIgnoreCase));
                if (overridden) continue;
            }
            // Filter out project servers for unrelated workspaces only when the caller is a concrete workspace.
            if (item.Scope == McpServerScope.Project && cwdNorm is not null)
            {
                var projNorm = NormalizePath(item.ProjectRoot);
                if (projNorm is null || !(cwdNorm.Equals(projNorm, StringComparison.OrdinalIgnoreCase)
                    || cwdNorm.StartsWith(projNorm.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }
            list.Add(status);
        }

        // Surface live transient connections (e.g. Test/probe or ACP mounts not in desired list).
        foreach (var conn in Servers)
        {
            if (list.Any(s => s.Name == conn.Name && s.Scope == conn.Scope && s.ProjectRoot == conn.ProjectRoot)) continue;
            if (conn.Persisted) continue;
            list.Add(BuildStatus(conn.Config, conn.Scope, conn.ProjectRoot, conn, string.Empty));
        }
        return list;
    }

    public async Task<McpServerStatus> UpsertAsync(
        McpServerConfig config, string scope, string? projectRoot, string? previousName = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        var normScope = McpServerScope.Normalize(scope);
        if (normScope == McpServerScope.Project)
        {
            if (string.IsNullOrWhiteSpace(projectRoot))
                throw new ArgumentException("projectRoot is required for a project-scoped MCP server.");
            projectRoot = Path.GetFullPath(projectRoot.Trim());
        }
        else
        {
            projectRoot = null;
        }

        if (normScope == McpServerScope.Project) _extraProjectRoots[projectRoot!] = 0;
        var store = StoreFor(normScope, projectRoot);
        var saved = store.Upsert(config, previousName);

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Stop previous name (if renamed) and any live instance of the saved name.
            if (!string.IsNullOrWhiteSpace(previousName) && !string.Equals(previousName.Trim(), saved.Name, StringComparison.Ordinal))
            {
                await StopMatchingAsync(normScope, projectRoot, previousName.Trim()).ConfigureAwait(false);
            }
            await StopMatchingAsync(normScope, projectRoot, saved.Name).ConfigureAwait(false);

            // When enabling a project server that shadows a global one, global stays registered globally;
            // project tools carry their own names so WorkspaceAgentService scopes visibility by workspace.
            if (saved.IsEnabled && IsGloballyEnabled)
            {
                var conn = CreateAndTrack(saved, normScope, projectRoot, registerTools: true, store.FilePath);
                conn.StartBackground();
                TopologyChanged?.Invoke();
                return BuildStatus(saved, normScope, projectRoot, conn, store.FilePath);
            }

            SyncSlotsFromAllConnections();
            TopologyChanged?.Invoke();
            return BuildStatus(saved, normScope, projectRoot, null, store.FilePath);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<bool> SetEnabledAsync(string name, bool enabled, string scope, string? projectRoot = null, CancellationToken ct = default)
    {
        var normScope = McpServerScope.Normalize(scope);
        if (normScope == McpServerScope.Project) projectRoot = Path.GetFullPath(projectRoot ?? "");
        else projectRoot = null;

        var store = StoreFor(normScope, projectRoot);
        var found = store.SetEnabled(name, enabled);
        if (!found) return false;

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopMatchingAsync(normScope, projectRoot, name).ConfigureAwait(false);
            if (enabled && IsGloballyEnabled)
            {
                var cfg = store.Load().First(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                var conn = CreateAndTrack(cfg, normScope, projectRoot, registerTools: true, store.FilePath);
                conn.StartBackground();
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
        SyncSlotsFromAllConnections();
        TopologyChanged?.Invoke();
        return true;
    }

    public async Task<bool> RemoveAsync(string name, string scope, string? projectRoot = null, CancellationToken ct = default)
    {
        var normScope = McpServerScope.Normalize(scope);
        if (normScope == McpServerScope.Project) projectRoot = Path.GetFullPath(projectRoot ?? "");
        else projectRoot = null;

        var store = StoreFor(normScope, projectRoot);
        var removed = store.Remove(name);

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopMatchingAsync(normScope, projectRoot, name).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
        McpFileTokenCache.Clear(OAuthTokenDirectory, OAuthKey(name, normScope, projectRoot));
        TopologyChanged?.Invoke();
        return removed;
    }

    public async Task<bool> RestartAsync(string name, string scope, string? projectRoot = null, CancellationToken ct = default)
    {
        var normScope = McpServerScope.Normalize(scope);
        if (normScope == McpServerScope.Project) projectRoot = Path.GetFullPath(projectRoot ?? "");
        else projectRoot = null;

        var store = StoreFor(normScope, projectRoot);
        var cfg = store.Load().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
        if (cfg is null || !cfg.IsEnabled) return false;

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await StopMatchingAsync(normScope, projectRoot, name).ConfigureAwait(false);
            if (IsGloballyEnabled)
            {
                var conn = CreateAndTrack(cfg, normScope, projectRoot, registerTools: true, store.FilePath);
                conn.StartBackground();
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
        SyncSlotsFromAllConnections();
        TopologyChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Connects to a draft server configuration without saving it or registering its tools into
    /// ToolRuntime. Used by the "Test connection" button before saving.
    /// </summary>
    public async Task<McpProbeResult> ProbeAsync(
        McpServerConfig draft,
        bool allowOAuth = false,
        CancellationToken ct = default,
        string? scope = null,
        string? projectRoot = null)
    {
        McpServerConfig norm;
        try
        {
            norm = draft.NormalizedCopy();
            norm.Validate();
        }
        catch (Exception ex)
        {
            return McpProbeResult.Fail(ex.Message);
        }

        var normScope = McpServerScope.Normalize(scope);
        var normRoot = normScope == McpServerScope.Project && !string.IsNullOrWhiteSpace(projectRoot)
            ? Path.GetFullPath(projectRoot.Trim())
            : null;
        var interactive = allowOAuth && _options.AllowInteractiveOAuth;

        // Only one interactive sign-in per server/scope may own a loopback listener at a time.
        // A second Sign in click joins the queue and will connect from the token cache once the
        // first flow finishes instead of spawning a competing authorization request.
        SemaphoreSlim? gate = null;
        if (interactive)
        {
            gate = _interactiveProbeGates.GetOrAdd(OAuthKey(norm.Name, normScope, normRoot), _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct).ConfigureAwait(false);
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(TimeSpan.FromMilliseconds(interactive
                ? Math.Max(_options.OAuthInteractiveTimeoutMs, _options.ControlTimeoutMs) + 90_000
                : 20_000));

            var probe = new ServerConnection(norm, _tools, _options, _log, registerTools: false, null)
            {
                Scope = normScope,
                ProjectRoot = normRoot,
                OwnerManager = this,
                OAuthPromptSink = async (prompt, token) => await HandleOAuthPromptAsync(prompt, token).ConfigureAwait(false),
                AllowInteractiveOAuth = interactive,
            };
            try
            {
                return await probe.ProbeAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return McpProbeResult.Fail("Cancelled.");
            }
            catch (OperationCanceledException)
            {
                return McpProbeResult.Fail(interactive
                    ? "Sign-in timed out. Start sign-in again and finish authorizing in your browser (or paste the redirect URL)."
                    : "Connection timed out after 20 seconds. Check command, arguments, or URL.");
            }
            catch (Exception ex)
            {
                return McpProbeResult.Fail(FormatError(ex));
            }
            finally
            {
                await probe.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            gate?.Release();
        }
    }

    /// <summary>Re-reads mcp.json files and reconciles running connections with config on disk.</summary>
    public async Task ReconcileAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ReconcileCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task ReconcileCoreAsync(CancellationToken ct)
    {
        var desired = CollectDesiredConfigs();
        var desiredKeys = new HashSet<string>(StringComparer.Ordinal);

        // Stop removed or disabled connections.
        foreach (var (key, conn) in _connections.ToList())
        {
            if (!conn.Persisted) continue;
            desiredKeys.Add(key);
            var foundMatch = false;
            var matchEnabled = false;
            foreach (var d in desired)
            {
                if (MakeKey(d.Scope, d.ProjectRoot, d.Config.Name) != key) continue;
                foundMatch = true;
                matchEnabled = d.Config.IsEnabled;
                break;
            }
            if (!foundMatch || !matchEnabled || !IsGloballyEnabled)
            {
                if (_connections.TryRemove(key, out var removed))
                {
                    await StopAndDisposeAsync(removed).ConfigureAwait(false);
                    _log.Write($"[mcp:{removed.Name}] stopped (removed or disabled)");
                }
            }
        }

        // Start or restart changed connections.
        var changed = false;
        foreach (var item in desired)
        {
            ct.ThrowIfCancellationRequested();
            var key = MakeKey(item.Scope, item.ProjectRoot, item.Config.Name);
            if (!item.Config.IsEnabled || !IsGloballyEnabled) continue;
            if (_connections.TryGetValue(key, out var existing))
            {
                if (existing.ConfigFingerprint == item.Config.Fingerprint()) continue;
                if (_connections.TryRemove(key, out var old)) await StopAndDisposeAsync(old).ConfigureAwait(false);
            }
            var created = CreateAndTrack(item.Config, item.Scope, item.ProjectRoot, registerTools: true, item.ConfigPath);
            created.StartBackground();
            changed = true;
        }
        SyncSlotsFromAllConnections();
        if (changed) TopologyChanged?.Invoke();
    }

    private List<(McpServerConfig Config, string Scope, string? ProjectRoot, string ConfigPath)> CollectDesiredConfigs()
    {
        var result = new List<(McpServerConfig, string, string?, string)>();
        try
        {
            foreach (var cfg in new McpConfigStore(_options.ConfigPath).Load())
                result.Add((cfg, McpServerScope.Global, null, _options.ConfigPath));
        }
        catch (Exception ex)
        {
            _log.Write($"[mcp] global config load error: {ex.Message}");
        }

        // Discover project mcp.json files from sibling/parent scan of running project connections and
        // explicit project roots registered by the host via KnownProjectRoots.
        var roots = new HashSet<string>(KnownProjectRoots(), StringComparer.OrdinalIgnoreCase);
        foreach (var extra in _extraProjectRoots.Keys) roots.Add(extra);
        foreach (var root in roots)
        {
            var file = McpConfigStore.ProjectConfigPath(root);
            if (!File.Exists(file)) continue;
            try
            {
                foreach (var cfg in new McpConfigStore(file).Load())
                {
                    var fullRoot = Path.GetFullPath(root);
                    // Same-named global servers are shadowed by a project server only within that project;
                    // we keep both connections keyed by scope+root so non-overlapping names both work.
                    result.Add((cfg, McpServerScope.Project, fullRoot, file));
                }
            }
            catch (Exception ex)
            {
                _log.Write($"[mcp] project config load error ({file}): {ex.Message}");
            }
        }
        return result;
    }

    private Func<IReadOnlyList<string>> _knownProjectRoots = () => [];
    public Func<IReadOnlyList<string>> KnownProjectRoots
    {
        get => _knownProjectRoots;
        set => _knownProjectRoots = value ?? (() => []);
    }

    /// <summary>Returns tool names belonging to project-scoped servers that do NOT belong to cwd.</summary>
    public HashSet<string> GetForeignProjectToolNames(string? cwd)
    {
        var foreign = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, slot) in SnapshotSlots())
            if (!slot.IsVisibleForWorkspace(cwd)) foreign.Add(name);
        return foreign;
    }

    internal ServerConnection? ResolveConnection(string name, string? cwd)
    {
        var candidates = Servers.Where(c => c.Persisted && string.Equals(c.Name, name, StringComparison.Ordinal) && c.IsEnabled).ToList();
        if (cwd is not null)
        {
            var cwdNorm = NormalizePath(cwd)!;
            var projectMatch = candidates.FirstOrDefault(c => c.Scope == McpServerScope.Project && c.ProjectRoot is { } pr
                && IsWithinWorkspace(cwdNorm, NormalizePath(pr)));
            if (projectMatch is not null) return projectMatch;
        }
        return candidates.FirstOrDefault(c => c.Scope == McpServerScope.Global) ?? candidates.FirstOrDefault();
    }

    internal List<ServerConnection> ConnectionsFor(string name)
        => Servers.Where(c => c.Persisted && string.Equals(c.Name, name, StringComparison.Ordinal)).ToList();

    private KeyValuePair<string, McpToolSlot>[] SnapshotSlots()
    {
        lock (_slotGate) return _slots.ToArray();
    }

    private void SyncSlotsFromAllConnections()
    {
        var byTool = new Dictionary<string, List<McpSlotBinding>>(StringComparer.Ordinal);
        foreach (var conn in Servers)
        {
            if (!conn.Persisted) continue;
            var scopeKey = conn.Scope == McpServerScope.Project && conn.ProjectRoot is { } pr
                ? "project:" + NormalizePath(pr)
                : "global";
            foreach (var def in conn.CurrentDefinitions())
            {
                if (!byTool.TryGetValue(def.Name, out var list)) byTool[def.Name] = list = new List<McpSlotBinding>();
                list.Add(new McpSlotBinding(scopeKey, conn.ProjectRoot, def, conn.Config.DeferLoading ?? true, conn.Config.Approval));
            }
        }
        ApplySlotMap(byTool);
    }

    internal void OnConnectionToolsChanged(ServerConnection conn)
    {
        if (!conn.Persisted || !ReferenceEquals(conn.OwnerManager, this)) return;
        var defs = conn.CurrentDefinitions();
        var scopeKey = conn.Scope == McpServerScope.Project && conn.ProjectRoot is { } pr
            ? "project:" + NormalizePath(pr)
            : "global";

        Dictionary<string, List<McpSlotBinding>> byTool = new(StringComparer.Ordinal);
        foreach (var (toolName, slot) in SnapshotSlots())
            byTool[toolName] = slot.BindingsWithoutScope(scopeKey).ToList();
        foreach (var def in defs)
        {
            if (!byTool.TryGetValue(def.Name, out var list)) byTool[def.Name] = list = new List<McpSlotBinding>();
            list.Add(new McpSlotBinding(scopeKey, conn.ProjectRoot, def, conn.Config.DeferLoading ?? true, conn.Config.Approval));
        }
        // Include tool names not previously in _slots (brand new tools from another connection).
        foreach (var def in defs)
            byTool.TryAdd(def.Name, new List<McpSlotBinding>());

        ApplySlotMap(byTool);
    }

    private void ApplySlotMap(Dictionary<string, List<McpSlotBinding>> byTool)
    {
        var desiredNames = new HashSet<string>(byTool.Where(kv => kv.Value.Count > 0).Select(kv => kv.Key), StringComparer.Ordinal);
        lock (_slotGate)
        {
            foreach (var existing in _slots.Keys.ToList())
            {
                if (desiredNames.Contains(existing)) continue;
                if (_slotRegistrations.Remove(existing, out var reg)) reg.Dispose();
                _slots.Remove(existing);
            }
            foreach (var (toolName, bindings) in byTool)
            {
                if (bindings.Count == 0) continue;
                if (!_slots.TryGetValue(toolName, out var slot))
                {
                    slot = new McpToolSlot(toolName);
                    _slots[toolName] = slot;
                }
                if (!_slotRegistrations.ContainsKey(toolName))
                    _slotRegistrations[toolName] = _tools.Register(slot);
                slot.SetBindings(bindings);
            }
        }
    }

    private static bool IsWithinWorkspace(string cwdNorm, string? rootNorm)
        => rootNorm is not null && (cwdNorm.Equals(rootNorm, StringComparison.OrdinalIgnoreCase)
            || cwdNorm.StartsWith(rootNorm.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private McpConfigStore StoreFor(string scope, string? projectRoot) => scope == McpServerScope.Project
        ? new McpConfigStore(McpConfigStore.ProjectConfigPath(projectRoot!))
        : new McpConfigStore(_options.ConfigPath);

    private static string MakeKey(string scope, string? projectRoot, string name)
        => $"{scope}|{NormalizePath(projectRoot) ?? ""}|{name}";

    private ServerConnection CreateAndTrack(McpServerConfig config, string scope, string? projectRoot, bool registerTools, string? configPath = null)
    {
        var normRoot = scope == McpServerScope.Project && projectRoot is not null ? Path.GetFullPath(projectRoot) : null;
        var key = MakeKey(scope, normRoot, config.Name);
        var conn = new ServerConnection(config, _tools, _options, _log, registerTools, _ctx)
        {
            Scope = scope,
            ProjectRoot = normRoot,
            ConfigFilePath = configPath ?? _options.ConfigPath,
            Persisted = true,
            OwnerManager = this,
            OAuthPromptSink = HandleOAuthPromptAsync,
            // Persisted connections never start browser auth on their own: a failed token must
            // surface as "sign-in needed" instead of opening a new flow (and a new prompt card)
            // every time the reconnect loop runs. The explicit /api/mcp.signin probe owns OAuth.
            AllowInteractiveOAuth = false,
        };
        conn.ToolsChanged += () => OnConnectionToolsChanged(conn);
        _connections[key] = conn;
        return conn;
    }

    private async Task StopMatchingAsync(string scope, string? projectRoot, string name)
    {
        foreach (var (key, conn) in _connections.ToList())
        {
            var sameScope = conn.Scope == scope
                && string.Equals(NormalizePath(conn.ProjectRoot), NormalizePath(projectRoot), StringComparison.OrdinalIgnoreCase);
            if (!sameScope || !string.Equals(conn.Name, name, StringComparison.Ordinal)) continue;
            if (_connections.TryRemove(key, out var removed))
                await StopAndDisposeAsync(removed).ConfigureAwait(false);
        }
    }

    private static async Task StopAndDisposeAsync(ServerConnection conn)
    {
        try { await conn.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    private async Task<AuthorizationResult?> HandleOAuthPromptAsync(McpOAuthContext prompt, CancellationToken ct)
    {
        if (OAuthPrompted is not null)
        {
            try { await OAuthPrompted.Invoke(prompt).ConfigureAwait(false); } catch { }
        }
        if (_options.OAuthAuthorizeAsync is null) return null;
        return await _options.OAuthAuthorizeAsync(prompt, ct).ConfigureAwait(false);
    }

    private async Task<PreToolDecision> HandlePreExecuteAsync(
        ToolExecution execution, PreToolDecision decision,
        Func<PreToolDecision, Task<PreToolDecision>> next, CancellationToken ct)
    {
        if (decision.Kind != PreToolDecision.Allow) return await next(decision).ConfigureAwait(false);
        McpToolDefinition? mcp = execution.Definition as McpToolDefinition;
        if (mcp is null && execution.Definition is McpToolSlot slotTool)
            mcp = slotTool.ResolveForPublic(execution.Input.Agent?.Session.Header.Cwd)?.Definition;
        if (mcp is null) return await next(decision).ConfigureAwait(false);

        var session = execution.Input.Agent?.Session;
        var sandbox = session?.LatestSandboxMode() ?? _options.DefaultSandboxMode;

        // Plan mode blocks non-read-only MCP tools regardless of approval answerer availability.
        if (session is not null && IsPlanModeActive(session) && !mcp.ReadOnly)
        {
            return await next(PreToolDecision.Denied(
                $"plan mode is active — MCP tool '{execution.Input.Name}' is not marked read-only; " +
                "present your plan with exit_plan_mode before mutating")).ConfigureAwait(false);
        }

        var approval = _ctx?.TryGet<ApprovalService>(ApprovalService.ServiceKey);
        if (approval is not { CanAsk: true }) return await next(decision).ConfigureAwait(false);

        if (mcp.ApprovalMode == McpApprovalMode.Always)
            return await next(PreToolDecision.Asked($"MCP server '{mcp.Server}' requires approval for each tool call")).ConfigureAwait(false);

        if (mcp.ApprovalMode == McpApprovalMode.Default && sandbox == "read-only" && !mcp.ReadOnly)
            return await next(PreToolDecision.Asked($"read-only permission preset: MCP tool '{execution.Input.Name}' may change external state")).ConfigureAwait(false);

        return await next(decision).ConfigureAwait(false);
    }

    private static bool IsPlanModeActive(Sessions.Session session)
    {
        var latest = session.LatestEvent(e => e.Type == SessionEventTypes.PlanMode);
        if (latest is null) return false;
        try
        {
            var el = latest.Data;
            return el.ValueKind == JsonValueKind.Object
                && el.TryGetProperty("active", out var active)
                && active.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    private async Task RunConfigWatchLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                await ReconcileAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { _log.Write($"[mcp] config watch stopped: {ex.Message}"); }
    }

    private static string? NormalizePath(string? path)
        => string.IsNullOrWhiteSpace(path) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private McpServerStatus BuildStatus(McpServerConfig cfg, string scope, string? projectRoot, ServerConnection? conn, string configPath)
    {
        var state = conn?.State ?? (cfg.IsEnabled && IsGloballyEnabled ? "starting" : "disabled");
        var tools = conn?.RegisteredToolNames.ToList() ?? cfgToolNames(conn);
        return new McpServerStatus(
            cfg.Name, scope, projectRoot, cfg.IsEnabled, cfg.Transport, state,
            cfg.Command, cfg.Args?.ToList() ?? [], cfg.WorkingDirectory, cfg.Url,
            cfg.AuthType, cfg.BearerTokenEnv,
            !string.IsNullOrWhiteSpace(cfg.BearerToken) || !string.IsNullOrWhiteSpace(cfg.BearerTokenEnv),
            cfg.Env?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList() ?? [],
            cfg.Env?.ToDictionary(kv => kv.Key, kv => MaskValue(kv.Value), StringComparer.Ordinal) ?? new Dictionary<string, string>(),
            cfg.Headers?.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList() ?? [],
            cfg.Headers?.ToDictionary(kv => kv.Key, kv => MaskValue(kv.Value), StringComparer.Ordinal) ?? new Dictionary<string, string>(),
            cfg.Approval, cfg.CallTimeoutMs, cfg.DeferLoading,
            HasOAuthToken(cfg.Name, scope, projectRoot),
            conn?.NeedsOAuth ?? false,
            tools.Count, tools,
            conn?.LastError,
            conn?.RecentLogs ?? [],
            scope == McpServerScope.Project ? "project" : "global",
            configPath);
    }

    private bool HasOAuthToken(string name, string scope, string? projectRoot)
        => McpFileTokenCache.HasTokens(OAuthTokenDirectory, OAuthKey(name, scope, projectRoot));

    public static string OAuthKey(string name, string scope, string? projectRoot)
        => $"{scope}_{NormalizePath(projectRoot) ?? "home"}_{name}";

    private static List<string> cfgToolNames(ServerConnection? conn) => conn?.ToolNames?.ToList() ?? [];

    private static string MaskValue(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "(empty)";
        if (value.Contains("${", StringComparison.Ordinal)) return value; // env reference, not a secret
        if (value.Length <= 4) return "••••";
        return $"••••{value[^4..]}";
    }

    internal static string FormatError(Exception ex)
    {
        var msg = ex.GetBaseException()?.Message ?? ex.Message;
        if (msg.Contains("OAuth bearer token required", StringComparison.OrdinalIgnoreCase))
            return $"This server requires OAuth sign-in; its hosted MCP endpoint does not accept API keys or static Bearer tokens. Change Authentication to OAuth, save, then click Sign in. ({msg})";
        if (ex.Message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("401", StringComparison.Ordinal))
            return $"Authentication required (HTTP 401). Set an API key / Bearer token or use OAuth sign-in. ({msg})";
        return msg.Length > 600 ? msg[..600] + "…" : msg;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _watcherCts.Cancel();
        try { _watcherCts.Dispose(); } catch { }
        foreach (var key in _pendingOAuth.Keys.ToList()) CancelOAuthPrompt(key);
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var all = _connections.Values.ToList();
            _connections.Clear();
            await Task.WhenAll(all.Select(StopAndDisposeAsync)).ConfigureAwait(false);
            lock (_slotGate)
            {
                foreach (var reg in _slotRegistrations.Values) reg.Dispose();
                _slotRegistrations.Clear();
                _slots.Clear();
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>One MCP server connection: transport, client lifetime, reconnect loop, and tool registrations.</summary>
    public sealed partial class ServerConnection : IAsyncDisposable
    {
        private readonly McpServerConfig _config;
        private readonly ToolRuntime _tools;
        private readonly McpOptions _options;
        private readonly ILogger _log;
        private readonly bool _registerTools;
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly Lock _syncGate = new();
        private readonly List<IDisposable> _registrations = [];
        private volatile string[] _toolNames = [];
        private List<McpToolDefinition> _definitions = new();
        public McpClientService? OwnerManager { get; set; }
        public McpClient? ClientForTools => _client;
        private readonly List<string> _logLines = new(32);
        private readonly Lock _logGate = new();
        private McpClient? _client;
        private CancellationTokenSource? _sessionCts;
        private Task? _runTask;
        private int _disposed;
        private int _restartAttempts;
        private bool _manualReconnectRequested;

        public ServerConnection(McpServerConfig config, ToolRuntime tools, McpOptions options, ILogger log)
            : this(config, tools, options, log, registerTools: true, null)
        {
        }

        internal ServerConnection(McpServerConfig config, ToolRuntime tools, McpOptions options, ILogger log, bool registerTools, HarnessContext? ctx)
        {
            _config = config.NormalizedCopy();
            _tools = tools;
            _options = options;
            _log = log;
            _registerTools = registerTools;
        }

        public string Name => _config.Name;
        public McpServerConfig Config => _config.Clone();
        public bool IsEnabled => _config.IsEnabled;
        public string ConfigFingerprint => _config.Fingerprint();
        public string State { get; private set; } = "starting"; // starting | ready | reconnecting | failed | authorizing | disabled
        public string? LastError { get; private set; }
        public bool NeedsOAuth { get; private set; }
        public string Scope { get; set; } = McpServerScope.Global;
        public string? ProjectRoot { get; set; }
        public string? ConfigFilePath { get; set; }
        public bool Persisted { get; set; }
        public bool AllowInteractiveOAuth { get; set; } = true;
        internal Func<McpOAuthContext, CancellationToken, Task<AuthorizationResult?>>? OAuthPromptSink { get; set; }

        public event Action? ToolsChanged;

        public IReadOnlyList<string> ToolNames => _toolNames;
        public IReadOnlyList<McpToolDefinition> CurrentDefinitions() { lock (_syncGate) return _definitions.ToList(); }
        public IReadOnlyList<string> RegisteredToolNames => _toolNames;
        private readonly List<string> _registeredToolNamesList = new();

        public IReadOnlyList<string> RecentLogs
        {
            get { lock (_logGate) return _logLines.ToArray(); }
        }

        public void StartBackground() => _ = RunAsync();

        public Task RunAsync()
        {
            lock (_syncGate)
            {
                if (Volatile.Read(ref _disposed) != 0) return Task.CompletedTask;
                return _runTask ??= SuperviseLoopAsync(_lifetimeCts.Token);
            }
        }

        private async Task SuperviseLoopAsync(CancellationToken lifetimeToken)
        {
            while (!lifetimeToken.IsCancellationRequested)
            {
                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
                lock (_syncGate) _sessionCts = sessionCts;
                McpClient? client = null;
                try
                {
                    LastError = null;
                    State = "starting";
                    client = await ConnectClientAsync(sessionCts.Token, interactive: AllowInteractiveOAuth).ConfigureAwait(false);
                    if (lifetimeToken.IsCancellationRequested)
                    {
                        await client.DisposeAsync().ConfigureAwait(false);
                        return;
                    }
                    _client = client;
                    State = "ready";
                    _restartAttempts = 0;
                    NeedsOAuth = false;
                    await SyncToolsAsync(client, sessionCts.Token).ConfigureAwait(false);

                    // Stay parked while connected: Completion finishes on transport close/exit.
                    var closed = await Task.WhenAny(client.Completion, Task.Delay(Timeout.Infinite, sessionCts.Token)).ConfigureAwait(false);
                    if (closed == client.Completion && !lifetimeToken.IsCancellationRequested)
                    {
                        try { await closed.ConfigureAwait(false); }
                        catch (Exception ex) { LastError = FormatError(ex); }
                        if (string.IsNullOrEmpty(LastError)) LastError = "Server connection closed.";
                    }
                }
                catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested || sessionCts.IsCancellationRequested)
                {
                    // intentional stop/restart — exit or reconnect immediately
                }
                catch (Exception ex)
                {
                    LastError = FormatError(ex);
                    _log.Write($"[mcp:{Name}] {LastError}");
                    AppendLog($"error: {LastError}");
                    if (IsAuthError(ex))
                    {
                        NeedsOAuth = true;
                        State = "failed";
                        await CleanupSessionAsync(client).ConfigureAwait(false);
                        client = null;
                        if (!AllowInteractiveOAuth)
                        {
                            // Stay failed until the user signs in or restarts manually.
                            try { await Task.Delay(Timeout.Infinite, lifetimeToken).ConfigureAwait(false); }
                            catch (OperationCanceledException) { }
                            return;
                        }
                    }
                }
                finally
                {
                    await CleanupSessionAsync(client).ConfigureAwait(false);
                    client = null;
                    _client = null;
                }

                if (lifetimeToken.IsCancellationRequested || Volatile.Read(ref _disposed) != 0) return;

                bool restartNow;
                lock (_syncGate) { restartNow = _manualReconnectRequested; _manualReconnectRequested = false; }
                if (restartNow)
                {
                    State = "starting";
                    continue;
                }

                if (_restartAttempts >= _options.MaxRestartAttempts)
                {
                    State = "failed";
                    _log.Write($"[mcp:{Name}] giving up after {_options.MaxRestartAttempts} attempts");
                    AppendLog("stopped reconnecting after maximum attempts");
                    try { await Task.Delay(Timeout.Infinite, lifetimeToken).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    return;
                }

                State = "reconnecting";
                var delay = TimeSpan.FromMilliseconds(Math.Min(1_000 * Math.Pow(2, _restartAttempts), 30_000));
                _restartAttempts++;
                try { await Task.Delay(delay, lifetimeToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Non-registering connectivity probe for the UI/CLI "Test connection" action.</summary>
        public async Task<McpProbeResult> ProbeAsync(CancellationToken ct)
        {
            McpClient? client = null;
            try
            {
                State = "starting";
                client = await ConnectClientAsync(ct, interactive: AllowInteractiveOAuth).ConfigureAwait(false);
                var tools = await client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
                var infos = tools.Select(t => new McpToolInfo(t.Name, t.Description ?? t.Title ?? "")).ToList();
                State = "ready";
                return new McpProbeResult(true, null, infos, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var msg = FormatError(ex);
                return McpProbeResult.Fail(msg, NeedsOAuth || IsAuthError(ex));
            }
            finally
            {
                if (client is not null) { try { await client.DisposeAsync().ConfigureAwait(false); } catch { } }
            }
        }

        public void RequestReconnect()
        {
            CancellationTokenSource? session;
            lock (_syncGate)
            {
                _manualReconnectRequested = true;
                session = _sessionCts;
            }
            try { session?.Cancel(); } catch (ObjectDisposedException) { }
        }

        private async Task<McpClient> ConnectClientAsync(CancellationToken ct, bool interactive)
        {
            var transport = CreateTransport(out var oauthPrompts);
            // InitializationTimeout also governs OAuth token acquisition. For an interactive
            // sign-in that timeout must cover the human browser round-trip; for background
            // connections (which never prompt) keep the short RPC timeout.
            var initTimeoutMs = interactive && _config.AuthType == "oauth"
                ? Math.Max(_options.OAuthInteractiveTimeoutMs, _options.ControlTimeoutMs) + 60_000
                : _options.ControlTimeoutMs;
            var clientOptions = new McpClientOptions
            {
                InitializationTimeout = TimeSpan.FromMilliseconds(initTimeoutMs),
                // SDK 2.x probes server/discover first; keep that probe short so classic stdio
                // servers that ignore unknown methods fall back to initialize quickly.
                DiscoverProbeTimeout = TimeSpan.FromMilliseconds(
                    Math.Clamp(Math.Min(1_500, _options.ControlTimeoutMs / 4), 400, 5_000)),
                Handlers = new McpClientHandlers
                {
                    NotificationHandlers =
                    [
                        new KeyValuePair<string, Func<JsonRpcNotification, CancellationToken, ValueTask>>(
                            ToolsListChangedMethod, OnToolsListChangedAsync),
                    ],
                },
            };

            using var initCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (_config.AuthType != "oauth") initCts.CancelAfter(TimeSpan.FromMilliseconds(_options.ControlTimeoutMs * 2L));
            try
            {
                var client = await McpClient.CreateAsync(transport, clientOptions, loggerFactory: null, cancellationToken: initCts.Token)
                    .ConfigureAwait(false);
                return client;
            }
            catch (Exception ex) when (ShouldRetryLegacyInitialize(ex, ct, clientOptions))
            {
                // Non-compliant servers sometimes answer server/discover with malformed JSON or HTTP 405
                // instead of a JSON-RPC method-not-found error. Retry directly via initialize (2024-11-05).
                try { await clientOptionsSafeDisposeAsync(transport).ConfigureAwait(false); } catch { }
                transport = CreateTransport(out _);
                clientOptions = new McpClientOptions
                {
                    ProtocolVersion = "2024-11-05",
                    InitializationTimeout = TimeSpan.FromMilliseconds(initTimeoutMs),
                    DiscoverProbeTimeout = TimeSpan.FromMilliseconds(1000),
                    Handlers = clientOptions.Handlers,
                };
                try
                {
                    return await McpClient.CreateAsync(transport, clientOptions, loggerFactory: null, cancellationToken: initCts.Token)
                        .ConfigureAwait(false);
                }
                catch
                {
                    await DisposeTransportAsync(transport).ConfigureAwait(false);
                    throw;
                }
            }
            catch
            {
                await DisposeTransportAsync(transport).ConfigureAwait(false);
                throw;
            }
        }

        private bool ShouldRetryLegacyInitialize(Exception ex, CancellationToken ct, McpClientOptions usedOptions)
        {
            if (ct.IsCancellationRequested || usedOptions.ProtocolVersion is not null) return false;
            if (IsAuthError(ex)) return false;
            // A pure transport timeout or unreachable host won't succeed by skipping discover.
            if (ex is TimeoutException) return false;
            var text = ex.ToString();
            return ex is JsonException or InvalidOperationException or NotSupportedException or ModelContextProtocol.McpProtocolException
                || text.Contains("405", StringComparison.Ordinal)
                || text.Contains("Method Not Allowed", StringComparison.Ordinal)
                || text.Contains("discover", StringComparison.OrdinalIgnoreCase)
                || text.Contains("supportedVersions", StringComparison.Ordinal);
        }

        private static async ValueTask DisposeTransportAsync(IClientTransport transport)
        {
            if (transport is IAsyncDisposable ad) await ad.DisposeAsync().ConfigureAwait(false);
            else if (transport is IDisposable d) d.Dispose();
        }

        private static async ValueTask clientOptionsSafeDisposeAsync(IClientTransport transport)
            => await DisposeTransportAsync(transport).ConfigureAwait(false);

        private IClientTransport CreateTransport(out bool usesOAuth)
        {
            usesOAuth = _config.Transport != "stdio" && _config.AuthType == "oauth";
            if (_config.Transport == "stdio")
            {
                var env = new Dictionary<string, string?>(StringComparer.Ordinal);
                if (_config.Env is not null)
                    foreach (var (k, v) in _config.Env) env[k] = ExpandSecret(v);

                return new StdioClientTransport(new StdioClientTransportOptions
                {
                    Name = _config.Name,
                    Command = _config.Command!,
                    Arguments = _config.Args?.ToList() ?? [],
                    WorkingDirectory = ResolveWorkingDirectory(),
                    InheritEnvironmentVariables = true,
                    EnvironmentVariables = env.Count > 0 ? env : null,
                    ShutdownTimeout = TimeSpan.FromSeconds(5),
                    StandardErrorLines = line =>
                    {
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var clean = SanitizeLine(line);
                        AppendLog(clean);
                        _log.Write($"[mcp:{Name}] stderr: {clean}");
                    },
                });
            }

            var headers = new Dictionary<string, string>(StringComparer.Ordinal);
            if (_config.Headers is not null)
                foreach (var (k, v) in _config.Headers)
                {
                    var expanded = ExpandSecret(v);
                    if (!string.IsNullOrEmpty(expanded)) headers[k] = expanded;
                }

            if (_config.AuthType == "bearer")
            {
                var token = !string.IsNullOrWhiteSpace(_config.BearerTokenEnv)
                    ? ExpandSecret("${" + _config.BearerTokenEnv + "}") ?? Environment.GetEnvironmentVariable(_config.BearerTokenEnv)
                    : ExpandSecret(_config.BearerToken);
                if (!string.IsNullOrWhiteSpace(token)) headers["Authorization"] = "Bearer " + token;
            }

            var httpOptions = new HttpClientTransportOptions
            {
                Name = _config.Name,
                Endpoint = new Uri(_config.Url!, UriKind.Absolute),
                TransportMode = _config.Transport == "sse" ? HttpTransportMode.Sse : HttpTransportMode.AutoDetect,
                ConnectionTimeout = TimeSpan.FromMilliseconds(_options.ControlTimeoutMs),
                AdditionalHeaders = headers.Count > 0 ? headers : null,
                MaxReconnectionAttempts = 5,
                DefaultReconnectionInterval = TimeSpan.FromSeconds(2),
            };

            if (usesOAuth)
            {
                var cache = new McpFileTokenCache(GetOAuthDir(), OAuthKey(Name, Scope, ProjectRoot));
                var redirectUri = ResolveRedirectUri();
                httpOptions.OAuth = new ClientOAuthOptions
                {
                    RedirectUri = redirectUri,
                    TokenCache = cache,
                    // Providers such as ElevenLabs publish CIMD support and no DCR endpoint.
                    // The SDK uses this HTTPS document as client_id when the authorization server
                    // advertises client_id_metadata_document_supported, and falls back to DCR
                    // for servers that only support dynamic registration.
                    ClientMetadataDocumentUri = new Uri(McpOAuthClient.MetadataDocumentUrl),
                    DynamicClientRegistration = new DynamicClientRegistrationOptions { ClientName = "Blazorly Harness" },
                    AuthorizationCallbackHandler = async (context, token) =>
                    {
                        if (!AllowInteractiveOAuth)
                        {
                            // A saved server reconnecting in the background must not pop up a
                            // browser or create a second pending prompt. Surface it as needing
                            // sign-in; the explicit Sign in action owns the interactive flow.
                            NeedsOAuth = true;
                            State = "failed";
                            throw new UnauthorizedAccessException(
                                $"OAuth sign-in is required for MCP server '{Name}'. Open Settings → MCP servers and click Sign in.");
                        }

                        State = "authorizing";
                        AppendLog("waiting for OAuth sign-in…");
                        NeedsOAuth = true;
                        using var flowCts = CancellationTokenSource.CreateLinkedTokenSource(token);

                        var loopback = new McpOAuthLoopback(context.RedirectUri);
                        var flowKey = OAuthKey(Name, Scope, ProjectRoot) + "_" + Guid.NewGuid().ToString("N")[..6];
                        var flowInfo = new McpPendingOAuth(flowKey, Name, Scope, ProjectRoot, context.AuthorizationUri.ToString(),
                            context.RedirectUri.ToString(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                        OwnerManager?.TrackPendingOAuth(flowKey, flowInfo, loopback, context.AuthorizationUri);
                        try
                        {
                            var listenTask = loopback.RunAsync(flowCts.Token);
                            var authPrompt = new McpOAuthContext(Name, Scope, ProjectRoot, context.AuthorizationUri, context.RedirectUri);
                            Task<AuthorizationResult?>? hostTask = OAuthPromptSink is not null
                                ? OAuthPromptSink(authPrompt, flowCts.Token)
                                : null;

                            Task[] waits = hostTask is null ? [loopback.Result] : [loopback.Result, hostTask];
                            var finished = await Task.WhenAny(waits).ConfigureAwait(false);
                            if (finished == hostTask && hostTask is not null)
                            {
                                try
                                {
                                    var hostResult = await hostTask.ConfigureAwait(false);
                                    if (hostResult is not null) loopback.TrySubmitResult(hostResult);
                                }
                                catch { /* fall back to loopback wait */ }
                            }

                            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(flowCts.Token);
                            waitCts.CancelAfter(TimeSpan.FromMilliseconds(
                                Math.Max(_options.OAuthInteractiveTimeoutMs, _options.ControlTimeoutMs)));
                            var result = await loopback.Result.WaitAsync(waitCts.Token).ConfigureAwait(false);
                            NeedsOAuth = false;
                            State = "starting";
                            return result;
                        }
                        catch
                        {
                            NeedsOAuth = true;
                            State = "failed";
                            throw;
                        }
                        finally
                        {
                            OwnerManager?.UntrackPendingOAuth(flowKey);
                            await loopback.DisposeAsync().ConfigureAwait(false);
                            try { flowCts.Cancel(); } catch { }
                        }
                    },
                };
            }

            var httpClient = new HttpClient(new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                AutomaticDecompression = System.Net.DecompressionMethods.All,
            }, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            return new HttpClientTransport(httpOptions, httpClient, loggerFactory: null, ownsHttpClient: true);
        }

        private static Uri ResolveRedirectUri()
        {
            // CIMD authorization servers validate redirect_uri exactly against the public
            // metadata document, so prefer the stable loopback ports listed there. Keep a
            // random-port fallback for DCR-only servers if every fixed port is occupied.
            foreach (var candidate in McpOAuthClient.CallbackPorts)
            {
                try
                {
                    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, candidate);
                    listener.Start();
                    listener.Stop();
                    return new Uri($"http://127.0.0.1:{candidate}{McpOAuthClient.CallbackPath}");
                }
                catch (System.Net.Sockets.SocketException)
                {
                    // occupied — try the next documented port
                }
            }
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return new Uri($"http://127.0.0.1:{port}{McpOAuthClient.CallbackPath}");
        }

        private string GetOAuthDir()
        {
            var home = _options.HomeDirectory
                ?? (string.IsNullOrWhiteSpace(_options.ConfigPath) ? null : Path.GetDirectoryName(Path.GetFullPath(_options.ConfigPath)))
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".blazorly");
            return Path.Combine(home, "mcp-oauth");
        }

        private string? ResolveWorkingDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_config.WorkingDirectory))
            {
                if (Directory.Exists(_config.WorkingDirectory)) return _config.WorkingDirectory;
                throw new DirectoryNotFoundException($"Working directory '{_config.WorkingDirectory}' does not exist.");
            }
            if (Scope == McpServerScope.Project && ProjectRoot is { Length: > 0 }) return ProjectRoot;
            if (!string.IsNullOrWhiteSpace(_options.ConfigPath))
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(_options.ConfigPath));
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
            return null;
        }

        private string? ExpandSecret(string? value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            return SecretPattern().Replace(value, match =>
            {
                var key = match.Groups[1].Value;
                var fromEnv = Environment.GetEnvironmentVariable(key);
                if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;
                var fromStore = _options.ResolveSecret?.Invoke(key);
                return fromStore ?? "";
            });
        }

        [GeneratedRegex(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
        private static partial Regex SecretPattern();

        private string SanitizeLine(string line)
        {
            var trimmed = line.TrimEnd();
            if (trimmed.Length > 500) trimmed = trimmed[..500] + "…";
            foreach (var secret in (_config.Env?.Values ?? Enumerable.Empty<string>())
                         .Concat(_config.Headers?.Values ?? Enumerable.Empty<string>())
                         .Concat(new[] { _config.BearerToken })
                         .Where(v => !string.IsNullOrWhiteSpace(v) && v.Length >= 6 && !v.Contains("${", StringComparison.Ordinal)))
            {
                trimmed = trimmed.Replace(secret!, "***", StringComparison.Ordinal);
            }
            return trimmed;
        }

        private void AppendLog(string line)
        {
            lock (_logGate)
            {
                _logLines.Add($"{DateTimeOffset.Now:HH:mm:ss} {line}");
                while (_logLines.Count > 30) _logLines.RemoveAt(0);
            }
        }

        private ValueTask OnToolsListChangedAsync(JsonRpcNotification notification, CancellationToken ct)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                    var client = _client;
                    if (client is null || Volatile.Read(ref _disposed) != 0 || State != "ready") return;
                    await SyncToolsAsync(client, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppendLog($"tools/list_changed re-sync failed: {FormatError(ex)}");
                }
            }, CancellationToken.None);
            return ValueTask.CompletedTask;
        }

        private async Task SyncToolsAsync(McpClient client, CancellationToken ct)
        {
            var remoteTools = await client.ListToolsAsync(cancellationToken: ct).ConfigureAwait(false);
            var definitions = new List<McpToolDefinition>(remoteTools.Count);
            foreach (var tool in remoteTools)
            {
                var schema = tool.JsonSchema.ValueKind is JsonValueKind.Object
                    ? tool.JsonSchema
                    : JsonSerializer.SerializeToElement(new { type = "object", properties = new { } }, SessionJson.Options);
                var description = tool.Description
                    ?? tool.Title
                    ?? tool.ProtocolTool?.Title
                    ?? $"MCP tool {tool.Name} on server {Name}";
                var readOnly = tool.ProtocolTool?.Annotations?.ReadOnlyHint == true;
                var timeout = _config.CallTimeoutMs is > 0 ? _config.CallTimeoutMs : _options.CallTimeoutMs;
                definitions.Add(new McpToolDefinition(
                    Name, tool.Name, McpToolDefinition.BuildToolName(Name, tool.Name), description, schema,
                    (rawName, args, token) => CallToolOnServerAsync(client, rawName, args, token),
                    readOnly: readOnly,
                    deferLoading: _config.DeferLoading ?? true,
                    callTimeoutMs: timeout,
                    approvalMode: McpServerConfig.NormalizeApproval(_config.Approval),
                    ownerConnection: this));
            }

            lock (_syncGate)
            {
                // Dispose direct registrations BEFORE adding new ones (NamedEntries throws on duplicates).
                foreach (var reg in _registrations) reg.Dispose();
                _registrations.Clear();
                _registeredToolNamesList.Clear();
                _definitions = definitions;

                var active = Volatile.Read(ref _disposed) == 0;
                if (OwnerManager is null || !Persisted)
                {
                    if (_registerTools && active)
                    {
                        foreach (var def in definitions)
                        {
                            _registrations.Add(_tools.Register(def));
                            _registeredToolNamesList.Add(def.Name);
                        }
                    }
                    _toolNames = _registeredToolNamesList.Count > 0
                        ? _registeredToolNamesList.ToArray()
                        : definitions.Select(d => d.Name).ToArray();
                }
                else
                {
                    _toolNames = definitions.Select(d => d.Name).ToArray();
                }
            }
            AppendLog($"{definitions.Count} tool(s) registered");
            _log.Write($"[mcp:{Name}] {definitions.Count} tools registered");
            ToolsChanged?.Invoke();
        }

        internal async Task<string> CallToolForSlotAsync(string rawName, JsonElement args, CancellationToken ct)
        {
            var client = _client;
            if (client is null || State != "ready")
                throw new ToolException("MCP_SERVER_UNAVAILABLE", $"MCP server '{Name}' is not connected (state: {State}).");
            var timeoutMs = _config.CallTimeoutMs is > 0 ? _config.CallTimeoutMs.Value : _options.CallTimeoutMs;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(timeoutMs));
            try
            {
                return await CallToolOnServerAsync(client, rawName, args, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                throw new ToolException(ToolErrorCodes.ToolTimeout, $"MCP tool '{rawName}' timed out after {timeoutMs / 1000}s.");
            }
        }

        private async Task<string> CallToolOnServerAsync(McpClient client, string rawName, JsonElement args, CancellationToken ct)
        {
            if (State != "ready" || client != _client)
                throw new ToolException("MCP_SERVER_UNAVAILABLE", $"MCP server '{Name}' is not connected (state: {State}).");

            var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (args.ValueKind == JsonValueKind.Object)
                foreach (var p in args.EnumerateObject()) dict[p.Name] = p.Value.Clone();

            CallToolResult result;
            try
            {
                result = await client.CallToolAsync(new CallToolRequestParams { Name = rawName, Arguments = dict }, cancellationToken: ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ToolException("MCP_CALL_FAILED", FormatError(ex));
            }

            var rendered = RenderResultText(result);
            if (result.IsError == true)
                throw new ToolException("MCP_TOOL_ERROR", string.IsNullOrWhiteSpace(rendered) ? "MCP tool reported an error" : rendered);
            return string.IsNullOrWhiteSpace(rendered) ? "(ok — no text output)" : rendered;
        }

        private static string RenderResultText(CallToolResult result)
        {
            var parts = new List<string>();
            if (result.Content is not null)
            {
                foreach (var block in result.Content)
                {
                    switch (block)
                    {
                        case TextContentBlock text:
                            if (!string.IsNullOrEmpty(text.Text)) parts.Add(text.Text);
                            break;
                        case EmbeddedResourceBlock { Resource: TextResourceContents txtRes }:
                            parts.Add($"[resource: {txtRes.Uri}]\n{Truncate(txtRes.Text, 16_384)}");
                            break;
                        case EmbeddedResourceBlock { Resource: BlobResourceContents blobRes }:
                            parts.Add($"[binary resource: {blobRes.Uri} ({blobRes.MimeType ?? "application/octet-stream"})]");
                            break;
                        case ResourceLinkBlock link:
                            parts.Add($"[resource link: {link.Title ?? link.Name} — {link.Uri}]");
                            break;
                        case ImageContentBlock img:
                            parts.Add($"[image content ({img.MimeType}) returned by MCP server; binary image display is not supported in tool results]");
                            break;
                        case AudioContentBlock aud:
                            parts.Add($"[audio content ({aud.MimeType}) returned by MCP server]");
                            break;
                        default:
                            parts.Add($"[{block.GetType().Name} not bridged]");
                            break;
                    }
                }
            }

            var textOut = string.Join("\n", parts).TrimEnd();
            if (result.StructuredContent is { } structured && structured.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
            {
                var json = JsonSerializer.Serialize(structured, new JsonSerializerOptions { WriteIndented = true });
                json = Truncate(json, 32_768);
                // Avoid duplicating text already serialized into structuredContent.
                if (textOut.Length == 0) return json;
                if (!textOut.Contains(json.Length > 80 ? json[..80] : json, StringComparison.Ordinal))
                    textOut += "\n\nStructured content:\n" + json;
            }
            return textOut;
        }

        private static string Truncate(string s, int max)
            => s.Length <= max ? s : s[..max] + $"\n… [truncated, {s.Length} chars total]";

        private static bool IsAuthError(Exception ex)
        {
            var msg = ex.ToString();
            return msg.Contains("401", StringComparison.Ordinal)
                || msg.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("OAuth", StringComparison.Ordinal);
        }

        private async Task CleanupSessionAsync(McpClient? client)
        {
            lock (_syncGate)
            {
                foreach (var reg in _registrations) reg.Dispose();
                _registrations.Clear();
                _registeredToolNamesList.Clear();
                _toolNames = [];
            }
            _sessionCts?.Dispose();
            _sessionCts = null;
            lock (_syncGate) _definitions = new List<McpToolDefinition>();
            if (client is not null)
            {
                try { await client.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                catch { }
            }
            ToolsChanged?.Invoke();
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _lifetimeCts.Cancel(); } catch { }
            var loop = _runTask;
            if (loop is not null)
            {
                try { await loop.WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false); } catch { }
            }
            var client = _client;
            _client = null;
            await CleanupSessionAsync(client).ConfigureAwait(false);
            try { _lifetimeCts.Dispose(); } catch { }
        }
    }

    public sealed class ConsoleLogger : ILogger
    {
        public static readonly ConsoleLogger Instance = new();
        public void Write(string message) => Console.Error.WriteLine(message);
    }
}

internal sealed record McpSlotBinding(
    string ScopeKey, string? ProjectRoot, McpToolDefinition Definition, bool DeferLoading, string ApprovalMode);

/// <summary>
/// One stable registered ToolDefinition per MCP tool name. Holds bindings contributed by global and
/// project server connections and dispatches each call to the binding for the calling workspace:
/// a project binding wins inside its project; global binding is the fallback everywhere else.
/// </summary>
internal sealed class McpToolSlot(string fullName) : ToolDefinition, IWorkspaceScopedTool
{
    private readonly Lock _gate = new();
    private List<McpSlotBinding> _bindings = [];
    private string? _lastDescription;

    public override string Name => fullName;
    public override bool DeferLoading => true;
    public override int? TimeoutMs => null;

    public override string Description
    {
        get
        {
            lock (_gate)
            {
                var global = _bindings.FirstOrDefault(b => b.ProjectRoot is null) ?? _bindings.FirstOrDefault();
                return global?.Definition.Description ?? _lastDescription ?? fullName;
            }
        }
    }

    public override JsonSchema.Schema Parameters
    {
        get { lock (_gate) return (_bindings.FirstOrDefault(b => b.ProjectRoot is null) ?? _bindings.FirstOrDefault())?.Definition.Parameters ?? JsonSchema.Object(); }
    }

    public override JsonSchema.Schema Output
        => JsonSchema.Object(new Dictionary<string, JsonSchema.Schema> { ["text"] = JsonSchema.String() }, ["text"], additionalProperties: false);

    public void SetBindings(List<McpSlotBinding> bindings)
    {
        lock (_gate)
        {
            _bindings = bindings.ToList();
            _lastDescription = (_bindings.FirstOrDefault(b => b.ProjectRoot is null) ?? _bindings.FirstOrDefault())?.Definition.Description;
        }
    }

    public IEnumerable<McpSlotBinding> BindingsWithoutScope(string scopeKey)
    {
        lock (_gate) return _bindings.Where(b => !string.Equals(b.ScopeKey, scopeKey, StringComparison.Ordinal)).ToList();
    }

    private static bool Within(string cwd, string? root)
        => root is not null && (cwd.Equals(root, StringComparison.OrdinalIgnoreCase)
            || cwd.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    private static string? NormPath(string? p)
        => string.IsNullOrWhiteSpace(p) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    private McpSlotBinding? ResolveFor(string? cwd)
    {
        var cwdNorm = NormPath(cwd);
        lock (_gate)
        {
            if (cwdNorm is not null)
            {
                var proj = _bindings.FirstOrDefault(b => b.ProjectRoot is { } pr && Within(cwdNorm, NormPath(pr)));
                if (proj is not null) return proj;
            }
            return _bindings.FirstOrDefault(b => b.ProjectRoot is null);
        }
    }

    public bool IsVisibleForWorkspace(string? cwd) => ResolveFor(cwd) is not null;

    internal McpSlotBinding? ResolveForPublic(string? cwd) => ResolveFor(cwd);

    public override bool IsConcurrencySafe(JsonElement args)
        => ResolveFor(null) is { } b && b.Definition.IsConcurrencySafe(args);

    public override async Task<JsonElement> Execute(JsonElement args, ToolRunContext exec)
    {
        var binding = ResolveFor(exec.Agent?.Session.Header.Cwd);
        if (binding is null)
            throw new ToolException(ToolErrorCodes.UnknownTool, $"MCP tool '{fullName}' is not enabled for this workspace.");
        return await binding.Definition.Execute(args, exec).ConfigureAwait(false);
    }

    public override IReadOnlyList<ContentBlock> Render(JsonElement args, JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() ?? ""
            : value.GetRawText();
        return [new TextBlock(text)];
    }
}

/// <summary>Bridges one remote MCP tool into a harness ToolDefinition (mcp__&lt;server&gt;__&lt;tool&gt;).</summary>
public sealed class McpToolDefinition : ToolDefinition
{
    private readonly Func<string, JsonElement, CancellationToken, Task<string>> _call;
    private readonly int? _callTimeoutMs;
    private readonly McpClientService.ServerConnection? _ownerConnection;

    public McpToolDefinition(
        string server,
        string rawName,
        string description,
        JsonElement inputSchema,
        Func<string, JsonElement, Task<string>> call,
        bool readOnly = false)
        : this(server, rawName, BuildToolName(server, rawName), description, inputSchema, (n, a, _) => call(n, a), readOnly, true, 120_000, McpApprovalMode.Default, null)
    {
    }

    internal McpToolDefinition(
        string server,
        string rawName,
        string fullToolName,
        string description,
        JsonElement inputSchema,
        Func<string, JsonElement, CancellationToken, Task<string>> call,
        bool readOnly,
        bool deferLoading,
        int? callTimeoutMs,
        string approvalMode,
        McpClientService.ServerConnection? ownerConnection)
    {
        Server = server;
        RawName = rawName;
        Name = fullToolName;
        Description = description;
        Parameters = JsonSchema.Raw(NormalizeInputSchema(inputSchema));
        ReadOnly = readOnly;
        _deferLoading = deferLoading;
        _callTimeoutMs = callTimeoutMs ?? 120_000;
        ApprovalMode = approvalMode;
        _call = call;
        _ownerConnection = ownerConnection;
    }

    private readonly bool _deferLoading;

    public string Server { get; }
    public string RawName { get; }
    public bool ReadOnly { get; }
    public string ApprovalMode { get; }
    public override string Name { get; }
    public override string Description { get; }
    public override JsonSchema.Schema Parameters { get; }

    public override JsonSchema.Schema Output { get; } = JsonSchema.Object(
        properties: new Dictionary<string, JsonSchema.Schema> { ["text"] = JsonSchema.String() },
        required: ["text"], additionalProperties: false);

    public override bool DeferLoading => _deferLoading;
    public override int? TimeoutMs => _callTimeoutMs > 0 ? _callTimeoutMs : null;

    public override bool IsConcurrencySafe(JsonElement args) => ReadOnly;

    public override async Task<JsonElement> Execute(JsonElement args, ToolRunContext exec)
    {
        var text = _ownerConnection is not null
            ? await _ownerConnection.CallToolForSlotAsync(RawName, args, exec.Signal).ConfigureAwait(false)
            : await _call(RawName, args, exec.Signal).ConfigureAwait(false);
        return JsonSerializer.SerializeToElement(new { text }, SessionJson.Options);
    }

    public override IReadOnlyList<ContentBlock> Render(JsonElement args, JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.Object && value.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString() ?? ""
            : value.GetRawText();
        return [new TextBlock(text)];
    }

    public static string BuildToolName(string server, string rawTool)
    {
        var full = $"mcp__{server}__{rawTool}";
        var safe = new string(full.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray());
        if (safe.Length <= 64) return safe;
        // Deterministic short suffix keeps colliding long names distinct.
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(safe));
        var suffix = Convert.ToHexString(hash)[..8].ToLowerInvariant();
        return safe[..55] + "_" + suffix;
    }

    private static JsonElement NormalizeInputSchema(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return JsonSchema.Object().ToJson();
        if (input.TryGetProperty("type", out _)) return input.Clone();
        var map = new Dictionary<string, object?> { ["type"] = "object" };
        foreach (var prop in input.EnumerateObject()) map[prop.Name] = prop.Value.Clone();
        return JsonSerializer.SerializeToElement(map, SessionJson.Options);
    }
}
