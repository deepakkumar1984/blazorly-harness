using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Core.Attachments;
using Blazorly.Harness.Core.Subagents;
using Blazorly.Harness.Core.Sessions;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Tools;
using PlanModeService = Blazorly.Harness.Tools.PlanModeService;

namespace Blazorly.Harness.Services;

/// <summary>The UI/REST facade over the harness: workspaces, sessions, prompts, commands, events.</summary>
public sealed class SessionFacade(HarnessBootstrapper harness, UiEventBroker broker)
{
    public HarnessBootstrapper Harness => harness;

    // ---- workspaces ----

    public IReadOnlyList<Workspace> Workspaces() => harness.Workspaces.List();

    public Workspace AddWorkspace(string name, string root) => harness.Workspaces.Add(name, root);

    public void RemoveWorkspace(string id) => harness.Workspaces.Remove(id);

    public void RenameWorkspace(string id, string name) => harness.Workspaces.Rename(id, name);

    public Workspace? WorkspaceOf(Core.Sessions.Session session)
        => WorkspaceOfCwd(session.Header.Cwd);

    public Workspace? WorkspaceOfCwd(string? cwd)
        => harness.Workspaces.ForRoot(cwd ?? "");

    // ---- workspace agent config (per-workspace instructions + tools; never global) ----

    /// <summary>The default for the editable instruction body (the static identity header that
    /// always precedes it is not configurable and never shown in the editor).</summary>
    public string DefaultSystemInstructions => AgentLoopService.DefaultIdentityBody;

    /// <summary>One row of the workspace tool picker: the tool plus the family it is shown under.</summary>
    public sealed record ToolOption(string Name, string Description, Core.Tools.ToolGroup Group);

    /// <summary>Catalog description of a tool provided by an optional engine feature module.</summary>
    public sealed record FeatureToolDescriptor(string Name, string Description);

    /// <summary>Links a Settings capability toggle to the tool family and tools it mounts at boot.</summary>
    public sealed record FeatureToolModule(
        string FeatureKey,
        string PluginName,
        string Label,
        string Hint,
        Core.Tools.ToolGroup Group,
        IReadOnlyList<FeatureToolDescriptor> Tools,
        string? ToolPrefix = null);

    /// <summary>
    /// Authoritative mapping between optional engine feature toggles (Enable*) and the tools they
    /// register at boot, so Settings can present one unified Capabilities &amp; tools view.
    /// </summary>
    public static IReadOnlyList<FeatureToolModule> FeatureToolModules { get; } =
    [
        new("lsp", "lsp", "LSP bridge", "Language server diagnostics & symbols (requires BLAZORLY_LSP)",
            Core.Tools.ToolGroups.Files,
            [new("lsp", "Query a configured Language Server (definitions, references, diagnostics).")]),
        new("codeGraph", "code-graph", "Code graph", "Multi-language symbol & call graph (TypeScript, Python, PHP, C#, Go, Rust, etc.; local index)",
            Core.Tools.ToolGroups.Files,
            [new("code_graph", "Query a local multi-language code graph (explore, callers, callees, impact, node, files).")]),
        new("codeMode", "code-mode", "C# scripting", "Run local C# snippets with access to workspace tools",
            Core.Tools.ToolGroups.Commands,
            [new("run_code", "Execute a C# script with tool bindings inside the workspace.")]),
        new("terminals", "terminals", "Interactive terminals", "Persistent session PTY shell",
            Core.Tools.ToolGroups.Commands,
            [new("terminal", "Open, read, write, signal, and close persistent interactive PTY shells.")]),
        new("planMode", "plan-mode", "Plan mode", "Draft plans via /plan before mutating files",
            Core.Tools.ToolGroups.Planning,
            [new("exit_plan_mode", "Present the completed plan for approval and leave plan mode.")]),
        new("goals", "goals", "Goals", "Multi-round persistent /goal loop",
            Core.Tools.ToolGroups.Planning,
            [new("goal", "Create, inspect, and update a persistent multi-round goal.")]),
        new("schedule", "schedule", "Reminders", "Timed follow-up reminders",
            Core.Tools.ToolGroups.Reminders,
            [new("schedule", "Schedule, list, or cancel follow-up turns after a delay or on a repeat.")]),
        new("teams", "agent-teams", "Agent teams", "Experimental parallel teammates with shared tasks",
            Core.Tools.ToolGroups.Helpers,
            [
                new("team", "Spawn, message, wait for, and coordinate parallel teammates."),
                new("team_task", "Create, list, and update shared team tasks."),
            ]),
        new("workflows", "workflows", "Workflows", "Multi-step routines (loop, swarm, pipeline)",
            Core.Tools.ToolGroups.Workflows,
            [
                new("workflow", "Run a multi-step structured workflow pipeline."),
                new("ralph", "Run an iterative build-verify refinement loop."),
                new("swarm", "Fan out parallel worker agents over independent tasks."),
            ]),
        new("web", "web", "Web tools", "Search the web and fetch pages",
            Core.Tools.ToolGroups.Web,
            [
                new("web_search", "Search the web using the configured search backend."),
                new("web_fetch", "Fetch and read the contents of a web page."),
            ]),
        new("sessionQuery", "session-query", "Session query", "Search prior chat sessions and event traces",
            Core.Tools.ToolGroups.History,
            [new("session_history", "Search earlier chats and inspect their event logs.")]),
        new("skills", "skills", "Skills", "Discover and load SKILL.md modules",
            Core.Tools.ToolGroups.Skills,
            [new("skill", "Load a saved skill's instructions before starting the task it covers.")]),
        new("askUser", "ask-user", "Ask user tool", "Pause and ask structured inline questions",
            Core.Tools.ToolGroups.Questions,
            [new("ask_user_question", "Pause and ask the user a structured question with suggested options or a typed answer.")]),
        new("mcp", "mcp", "MCP servers", "External tool servers configured in Settings → MCP servers",
            Core.Tools.ToolGroups.Extensions,
            [],
            ToolPrefix: "mcp__"),
    ];

    /// <summary>Every globally registered tool (including deferred and conditionally hidden tools),
    /// grouped into capability families for the picker.</summary>
    public IReadOnlyList<ToolOption> AvailableTools()
        => [.. harness.Tools.AllSchemas().Select(s => new ToolOption(s.Name, s.Description, Core.Tools.ToolGroups.Of(s.Name)))];

    /// <summary>The global default tool selection (Settings → Capabilities); null = every tool.</summary>
    public IReadOnlyCollection<string>? DefaultEnabledTools => harness.Settings.DefaultEnabledTools;

    /// <summary>null when the selection covers every registered tool ("every tool, including ones
    /// added later") with no extra pending-module filters; otherwise exactly these names.</summary>
    public List<string>? NormalizeToolSelection(IReadOnlyCollection<string>? selected)
    {
        if (selected is null) return null;
        var available = AvailableTools();
        var set = new HashSet<string>(selected, StringComparer.Ordinal);
        if (available.Count > 0 && set.Count == available.Count && available.All(t => set.Contains(t.Name)))
            return null;
        return [.. set];
    }

    /// <summary>Saves the global default tool selection and re-applies it to live agents, so open
    /// chats pick it up on their next request.</summary>
    public void UpdateDefaultToolSelection(IReadOnlyCollection<string>? selected)
    {
        harness.Settings.DefaultEnabledTools = NormalizeToolSelection(selected);
        harness.SaveSettings();
        harness.WorkspaceAgents?.RefreshAll();
    }

    /// <summary>Saves a workspace's agent configuration and re-applies it to live agents, so
    /// running chats pick it up on their next request.</summary>
    public Workspace UpdateWorkspaceAgentConfig(string workspaceId, string? systemPrompt, IReadOnlyList<string>? enabledTools)
    {
        var updated = harness.Workspaces.UpdateAgentConfig(workspaceId, systemPrompt, enabledTools);
        harness.WorkspaceAgents?.RefreshAll();
        return updated;
    }

    /// <summary>Server user profile folder — the "home" quick link in the folder browser.</summary>
    public string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public sealed record FolderListing(string Path, string? Parent, IReadOnlyList<DirectoryEntry> Entries);

    /// <summary>In-process directory listing for the add-workspace browser (no HTTP round-trip).</summary>
    public FolderListing BrowseFolders(string? path)
    {
        var full = Path.GetFullPath(string.IsNullOrWhiteSpace(path) ? "/" : path);
        return new(full, Directory.GetParent(full)?.FullName, DirectoryBrowser.List(path ?? "/"));
    }

    // ---- sessions ----

    public Core.Sessions.Session CreateSession(string? workspaceId = null)
    {
        var workspace = workspaceId is null ? harness.Workspaces.Default() : harness.Workspaces.Get(workspaceId)
            ?? throw new InvalidOperationException($"unknown workspace '{workspaceId}'");
        harness.Workspaces.ThrowIfDeleting(workspace.Root);
        var session = harness.Sessions.Create(meta: new SessionMeta(Cwd: workspace.Root));
        AttachAgent(session);
        return session;
    }

    public async Task<Core.Sessions.Session> OpenSessionAsync(string id)
    {
        var existing = harness.Sessions.Get(id);
        if (existing is not null)
        {
            await ReconcileDelegationsAsync(existing.Id).ConfigureAwait(false);
            return existing;
        }
        var session = await harness.Sessions.OpenAsync(id);
        AttachAgent(session);
        await ReconcileDelegationsAsync(session.Id).ConfigureAwait(false);
        return session;
    }

    /// <summary>
    /// Best-effort healing of orphaned "running" delegation rows whenever a session is
    /// opened for viewing: a child that settled while nobody was watching (restart,
    /// abandoned await, dead monitor) flips to its real outcome instead of claiming to
    /// run forever. Never breaks the open itself.
    /// </summary>
    private async Task ReconcileDelegationsAsync(string sessionId)
    {
        try
        {
            var subagents = harness.Subagents;
            if (subagents is not null) await subagents.ReconcileAsync(sessionId).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Healing is advisory; the session view must open regardless.
        }
    }

    public Agent EnsureAgent(Core.Sessions.Session session)
    {
        var agent = harness.Agents.Get(session.Id);
        if (agent is null) AttachAgent(session);
        return harness.Agents.Get(session.Id)!;
    }

    private void AttachAgent(Core.Sessions.Session session)
    {
        // The agent's model selection: deployment default, with a per-session override stamped
        // at creation when the session carries a durable header mismatch.
        var agent = new Agent(
            harness.Context,
            harness.Llm,
            harness.Tools,
            harness.Context.Get<Core.SystemPrompt.SystemPromptService>("systemPrompt"),
            session,
            new AgentOptions(harness.Settings.Provider, harness.Settings.Model,
                HarnessBootstrapper.ResolveMaxOutputTokens(harness.Settings,
                    harness.RuntimeModels(harness.Settings.Provider), harness.Settings.Model),
                harness.ResolveDefaultReasoningEffort(harness.Settings.Provider, harness.Settings.Model)));
        agent.RetryLimit = harness.Loop.RetryLimit;
        agent.Driver.MaxParallelToolCalls = harness.Loop.MaxParallelToolCalls;
        var savedRoute = session.LatestRoute();
        if (savedRoute is not null)
        {
            agent.Options = new AgentOptions(savedRoute.Provider, savedRoute.Model,
                savedRoute.MaxTokens ?? HarnessBootstrapper.ResolveMaxOutputTokens(harness.Settings,
                    harness.RuntimeModels(savedRoute.Provider), savedRoute.Model),
                savedRoute.ReasoningEffort);
        }
        harness.Agents.Publish(agent);
        _ = harness.Context.Events.EmitAsync("agent/session-start", new SessionStartEvent(agent, "startup"), agent);
        session.Subscribe(e => _ = broker.PublishAsync(new UiEventBroker.Frame(session.Id, e)));
    }

    /// <summary>Uploads any file to the attachment store and returns its id, classified kind,
    /// and text content for text files (capped at 256 KB, the same limit as @file references).
    /// The promise that this store is local-only and never leaves the harness home.</summary>
    public sealed record FileUploadResult(string Id, string FileName, string MimeType, string Kind, string? TextContent);

    private static string Classify(string mime, string fileName)
    {
        if (mime.StartsWith("image/", StringComparison.Ordinal)) return "image";
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".txt" or ".md" or ".json" or ".xml" or ".csv" or ".log" or ".yaml" or ".yml"
                or ".html" or ".css" or ".js" or ".ts" or ".py" or ".cs" or ".java" or ".go"
                or ".rs" or ".toml" or ".ini" or ".cfg" or ".sh" or ".bash" or ".zsh"
                or ".sql" or ".rb" or ".php" or ".swift" or ".kt" => "text",
            ".pdf" or ".docx" or ".doc" or ".xlsx" or ".xls" or ".pptx" or ".ppt" => "document",
            _ => "binary",
        };
    }

    private static bool ContainsNullBytes(string text, int snip)
    {
        for (var i = 0; i < Math.Min(text.Length, snip); i++)
            if (text[i] == '\0') return true;
        return false;
    }

    /// <summary>Decodes UTF-8 text for fallback attachment classification (REST callers
    /// that reference ids this process never uploaded).</summary>
    private static string? DecodeText(byte[] data)
    {
        if (data.Length == 0 || data.Length > Core.Context.FileReferences.MaxTextBytes) return null;
        var text = System.Text.Encoding.UTF8.GetString(data);
        return ContainsNullBytes(text, Math.Min(data.Length, 8192)) ? null : text;
    }

    /// <summary>Drops a copy of a binary attachment under the session workspace, keeping
    /// the original extension so shell tools recognize the format.</summary>
    private static async Task<string> SaveToWorkspaceAsync(string? cwd, AttachmentContent content, string fileName)
    {
        var root = string.IsNullOrWhiteSpace(cwd) ? Directory.GetCurrentDirectory() : cwd;
        var dir = Path.Combine(root, ".blazorly-uploads");
        Directory.CreateDirectory(dir);
        var ext = Path.GetExtension(fileName);
        var safe = Path.GetFileName(fileName.Trim());
        if (safe.Length == 0 || safe == ".") safe = "attached" + ext;
        else if (!safe.EndsWith(ext, StringComparison.OrdinalIgnoreCase) && ext.Length > 0) safe += ext;
        // De-dupe collisions from repeated pastes of the same name.
        var path = Path.Combine(dir, safe);
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(safe)}-{i}{ext}");
        await File.WriteAllBytesAsync(path, content.Data);
        return path;
    }

    public async Task PromptAsync(string sessionId, string text, string mode, string[]? attachmentIds = null)
    {
        var agent = harness.Agents.Get(sessionId) ?? throw new InvalidOperationException("unknown session");
        harness.Workspaces.ThrowIfDeleting(agent.Session.Header.Cwd);
        var message = await BuildUserMessageAsync(sessionId, agent, text, attachmentIds);
        if (mode == "steer") agent.Steer(message);
        else agent.Followup(message);
    }

    /// <summary>Upload classification remembered per attachment id: browsers paste text
    /// files with an empty or octet-stream MIME, so the filename-based kind decided at
    /// upload time is the one that matters at send time.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FileUploadResult> _uploads = new();

    public async Task<FileUploadResult> UploadFileAsync(string sessionId, byte[] data, string mimeType, string fileName)
    {
        if (harness.Attachments is null)
            throw new InvalidOperationException("attachments are not mounted");
        var id = await harness.Attachments.SaveAsync(sessionId, data, mimeType);
        var kind = Classify(mimeType, fileName);
        string? textContent = null;
        if (kind == "text" && data.Length <= Core.Context.FileReferences.MaxTextBytes)
        {
            textContent = System.Text.Encoding.UTF8.GetString(data);
            if (ContainsNullBytes(textContent, Math.Min(data.Length, 8192)))
            {
                textContent = null;
                kind = "binary";
            }
        }
        var result = new FileUploadResult(id, fileName, mimeType, kind, textContent);
        _uploads[id] = result;
        return result;
    }

    /// <summary>Builds the user message, expanding "@path" references into content blocks
    /// (file bodies, images via the attachment store, or notices). Expansion failures fall
    /// back to the plain text — a bad reference must never block sending.</summary>
    private async Task<Llm.Message> BuildUserMessageAsync(string sessionId, Agent agent, string text, string[]? attachmentIds = null)
    {
        try
        {
            var cwd = agent.Session.Header.Cwd ?? Directory.GetCurrentDirectory();
            var expanded = await Core.Context.FileReferences.ExpandAsync(text, cwd, sessionId, harness.Attachments);
            if (attachmentIds is { Length: > 0 })
            {
                var blocks = new List<Llm.ContentBlock>(expanded.Blocks.Count + attachmentIds.Length);
                blocks.AddRange(expanded.Blocks);
                foreach (var id in attachmentIds)
                {
                    // One bad attachment degrades to a notice; it must never take the
                    // other attachments or the whole message down with it.
                    try
                    {
                        if (harness.Attachments is null) continue;
                        var uploaded = _uploads.GetValueOrDefault(id);
                        var content = await harness.Attachments.ReadAsync(id);
                        if (content is null)
                        {
                            blocks.Add(new Llm.TextBlock($"\n[Attachment {id} is no longer readable — it was not included.]\n"));
                            continue;
                        }
                        var name = uploaded?.FileName is { Length: > 0 } n ? n : "attached file";
                        var sizeLabel = $"{content.Data.Length / 1024.0:0.#} KB";
                        // Prefer the upload-time classification (filename-aware); REST
                        // callers that never uploaded fall back to the stored MIME type.
                        var kind = uploaded?.Kind
                            ?? (content.MimeType.StartsWith("image/", StringComparison.Ordinal) ? "image"
                                : content.MimeType.StartsWith("text/", StringComparison.Ordinal) ? "text" : "binary");
                        if (kind == "image")
                        {
                            blocks.Add(new Llm.ImageBlock(id, content.MimeType));
                        }
                        else if (kind == "text" && (uploaded?.TextContent ?? DecodeText(content.Data)) is { Length: > 0 } body)
                        {
                            blocks.Add(new Llm.TextBlock($"\n[Attached file: {name} ({sizeLabel})]\n{body}\n[End of {name}]\n"));
                        }
                        else
                        {
                            // Binary/document (PDF, DOCX, XLSX…) — drop a copy into the
                            // workspace so the agent's tools can open it.
                            var savedPath = await SaveToWorkspaceAsync(agent.Session.Header.Cwd, content, name);
                            blocks.Add(new Llm.TextBlock(
                                $"\n[Attached file: {name} ({sizeLabel}) — binary format]\n"
                                + $"Saved to: {savedPath}\n"
                                + $"Use bash tools to inspect it (e.g. pdftotext, python, unzip -p, libreoffice --headless).\n"));
                        }
                    }
                    catch (Exception ex)
                    {
                        blocks.Add(new Llm.TextBlock($"\n[Attachment {id} failed to attach: {ex.Message}]\n"));
                    }
                }
                return Llm.Message.CreateUser(blocks);
            }
            return expanded.Attached.Count == 0
                ? Llm.Message.CreateUserText(text)
                : Llm.Message.CreateUser(expanded.Blocks);
        }
        catch
        {
            return Llm.Message.CreateUserText(text);
        }
    }

    /// <summary>@-mention autocomplete candidates under the session cwd (bounded, best-first).</summary>
    public IReadOnlyList<Core.Context.FileCandidate> FileCandidates(string sessionId, string? query)
    {
        var session = harness.Sessions.Get(sessionId);
        if (session is null) return [];
        return Core.Context.FileReferences.ListCandidates(session.Header.Cwd ?? "", query ?? "");
    }

    public void Cancel(string sessionId)
    {
        // Stop means the whole tree: cancelling a chat also cancels its live sub-agents,
        // instead of leaving delegated work running invisibly in the background.
        if (harness.Context.TryGet<SubagentService>(SubagentService.ServiceKey) is { } subagents)
            subagents.CancelTree(sessionId);
        else
            harness.Agents.Get(sessionId)?.Cancel(AgentCancelCause.User());
    }

    // ---- ui terminal (a persistent shell the user drives; scoped to the session's
    // agent so the model can also inspect it with terminal_read/terminal_list) ----

    private const string UiTerminalName = "ui";

    public Tools.TerminalService? Terminals
        => harness.Context.TryGet<Tools.TerminalService>(Tools.TerminalService.ServiceKey);

    private Agent TerminalAgent(string sessionId)
        => harness.Agents.Get(sessionId) ?? throw new InvalidOperationException("unknown session");

    /// <summary>The session's ui shell id, or null when none was opened yet.</summary>
    public string? UiTerminalId(string sessionId)
        => Terminals?.List(TerminalAgent(sessionId)).FirstOrDefault(t => t.Name == UiTerminalName)?.SessionId;

    /// <summary>Opens (or revives) the session's ui shell; returns the terminal id.</summary>
    public string UiTerminalOpen(string sessionId)
    {
        var service = Terminals ?? throw new InvalidOperationException("terminals are not enabled in settings");
        var agent = TerminalAgent(sessionId);
        var existing = service.List(agent).FirstOrDefault(t => t.Name == UiTerminalName)?.SessionId;
        if (existing is not null)
        {
            if (service.Info(agent, existing).Running) return existing;
            service.Close(agent, existing); // dead shell: replace it
        }
        return service.Open(agent, UiTerminalName, GetSession(sessionId).Header.Cwd);
    }

    /// <summary>Runs one command line; returns the output it produced (sentinel-waited).</summary>
    public async Task<string> UiTerminalSendAsync(string sessionId, string terminalId, string text)
        => await Terminals!.SendAsync(TerminalAgent(sessionId), terminalId, text, waitMs: 400);

    /// <summary>Full buffer snapshot (stdout+stderr since the shell opened), with the
    /// command-completion sentinel lines stripped — the UI displays this raw.</summary>
    public string UiTerminalRead(string sessionId, string terminalId)
        => FilterSentinels(Terminals!.Read(TerminalAgent(sessionId), terminalId));

    /// <summary>Clears the server-side buffer too, so the 400ms poll doesn't refill the view.</summary>
    public void UiTerminalClear(string sessionId, string terminalId)
        => Terminals!.Clear(TerminalAgent(sessionId), terminalId);

    internal static string FilterSentinels(string buffer)
    {
        if (!buffer.Contains(Tools.TerminalService.SentinelPrefix, StringComparison.Ordinal)) return buffer;
        var kept = buffer.Split('\n')
            .Where(line => !line.Contains(Tools.TerminalService.SentinelPrefix, StringComparison.Ordinal));
        return string.Join('\n', kept);
    }

    public bool UiTerminalRunning(string sessionId, string terminalId)
        => Terminals!.Info(TerminalAgent(sessionId), terminalId).Running;

    public void UiTerminalSignal(string sessionId, string terminalId, string signal)
        => Terminals!.Signal(TerminalAgent(sessionId), terminalId, signal);

    /// <summary>Kills the shell (the drawer itself just closes and can reopen a fresh one).</summary>
    public void UiTerminalClose(string sessionId, string terminalId)
        => Terminals!.Close(TerminalAgent(sessionId), terminalId);

    public Core.Sessions.Session Fork(string sessionId, int? atSeq)
        => harness.Sessions.Fork(sessionId, atSeq);

    // ---- workspace docs (blazorly init) ----

    public Core.Instructions.DocsInitService.InitPreview PreviewSessionDocs(string sessionId, int depth)
        => Core.Instructions.DocsInitService.Preview(SessionRoot(sessionId), depth);

    public Core.Instructions.DocsInitService.InitApplyResult ApplySessionDocs(string sessionId, int depth, bool force)
        => Core.Instructions.DocsInitService.Apply(SessionRoot(sessionId), depth, force);

    /// <summary>AI-drafted docs with the session's route: draft, verify, correct, write.</summary>
    public async Task<Core.Instructions.AiDocsDrafter.AiApplyResult> GenerateSessionDocsAsync(
        string sessionId, int depth, string provider, string model, string? reasoningEffort,
        CancellationToken ct = default)
    {
        var complete = Core.Instructions.AiDocsDrafter.CompleteWith(harness.Llm, provider, model, reasoningEffort);
        return await Core.Instructions.AiDocsDrafter.DraftAndApplyAsync(
            SessionRoot(sessionId), depth, $"{provider}/{model}", complete, force: false, ct).ConfigureAwait(false);
    }

    private string SessionRoot(string sessionId)
    {
        var cwd = harness.Sessions.Get(sessionId)?.Header.Cwd;
        if (string.IsNullOrWhiteSpace(cwd))
            throw new Kernel.HarnessException("NO_WORKSPACE", $"session '{sessionId}' has no workspace directory");
        return cwd;
    }

    public IReadOnlyList<Core.Sessions.Session> LiveSessions() => harness.Sessions.LiveSessions();

    public async Task<IReadOnlyList<SessionHeader>> ListPersistedAsync()
        => await harness.Sessions.ListPersistedAsync();

    /// <summary>Lightweight rows for sessions that are not loaded in memory yet.</summary>
    public Task<IReadOnlyList<PersistedSessionSummary>> ListPersistedSummariesAsync(CancellationToken ct = default)
        => harness.Sessions.ListPersistedSummariesAsync(ct);

    public async Task FlushAsync(string sessionId)
    {
        if (harness.Sessions.Persistence is not null) await harness.Sessions.Persistence.FlushAsync(sessionId);
    }

    // ---- per-session controls (durable) ----

    public void RenameSession(string sessionId, string title)
    {
        var session = GetSession(sessionId);
        session.Append(SessionEventTypes.SessionTitle, new SessionPayloads.SessionTitlePayload(title.Trim(), [], "user"));
    }

    public void SetSessionSandboxMode(string sessionId, string mode)
    {
        var canonical = SandboxPolicy.Normalize(mode)
            ?? throw new InvalidOperationException($"unknown permission preset '{mode}'");
        if (canonical is not (SandboxPolicy.ReadOnly or SandboxPolicy.WorkspaceWrite or SandboxPolicy.FullAccess))
            throw new InvalidOperationException($"unknown permission preset '{mode}'");
        var session = GetSession(sessionId);
        session.Append(SessionEventTypes.SandboxMode, new SessionPayloads.SandboxModePayload(canonical));
    }

    /// <summary>Persists a session's model/effort choice immediately so restarts restore it even before a turn runs.</summary>
    public void RecordSessionRoute(Core.Sessions.Session session, AgentOptions options, string source = "user")
    {
        if (string.IsNullOrWhiteSpace(options.Provider) || string.IsNullOrWhiteSpace(options.Model)) return;
        var route = new LlmCallConfig
        {
            Provider = options.Provider,
            Model = options.Model,
            MaxTokens = options.MaxTokens,
            ReasoningEffort = options.ReasoningEffort,
        };
        if (session.LatestRoute() is { } existing && existing.ValueEquals(route)) return;
        session.Append(SessionEventTypes.SessionRoute, new SessionPayloads.SessionRoutePayload(route, source));
    }

    public void SetSessionModel(string sessionId, string provider, string model)
    {
        var agent = harness.Agents.Get(sessionId) ?? throw new InvalidOperationException("unknown session");
        var models = harness.RuntimeModels(provider);
        var modelInfo = models.FirstOrDefault(m => m.Id == model);
        var preservedEffort = agent.Options.ReasoningEffort is { Length: > 0 } current
            && (modelInfo is null || modelInfo.EffectiveReasoningEfforts.Contains(current, StringComparer.Ordinal))
            ? current
            : null;
        agent.Options = new AgentOptions(provider, model,
            HarnessBootstrapper.ResolveMaxOutputTokens(harness.Settings, models, model),
            preservedEffort);
        RecordSessionRoute(agent.Session, agent.Options, "user");
    }

    public bool IsArchived(string sessionId) => harness.Workspaces.IsArchived(sessionId);

    public void Archive(string sessionId, bool archived) => harness.Workspaces.Archive(sessionId, archived);

    /// <summary>Permanently deletes a chat. Returns an error message, or null on success.</summary>
    public async Task<string?> DeleteSession(string sessionId)
    {
        var agent = harness.Agents.Get(sessionId);
        if (agent is { Status: Core.Agent.AgentStatus.Running })
            return "this chat is still running — stop it before deleting";
        if (agent is not null && harness.Compaction?.IsCompacting(agent) == true)
            return "context compaction is still running — wait for it to finish before deleting";
        await harness.Sessions.Delete(sessionId);
        await harness.SearchIndex.PruneSessionAsync(sessionId);
        return null;
    }

    // ---- the human command plane ----

    public sealed record CommandOutcome(string Name, bool Ok, string Text);

    /// <summary>Adjudicates slash commands locally; null means the input is not a command.</summary>
    public async Task<CommandOutcome?> TryCommandAsync(string sessionId, string input)
    {
        if (!input.StartsWith('/')) return null;
        var trimmed = input.Trim();
        var space = trimmed.IndexOf(' ');
        var name = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
        var args = space < 0 ? "" : trimmed[(space + 1)..].Trim();
        var session = GetSession(sessionId);
        // Installed skills are user-invocable slash commands too: `/impeccable audit the crew
        // interface` is the skill name plus its request. The built-in switch below still wins on
        // a name collision, so a skill can never shadow /compact, /review, etc.
        var skill = FindInstalledSkill(name, session.Header.Cwd);

        session.Append(SessionEventTypes.CommandRun, new SessionPayloads.CommandRunPayload(name, args.Length > 0 ? args : null));
        try
        {
            var result = name switch
            {
                "/permission" => CommandPermission(sessionId, args),
                "/model" => CommandModel(sessionId, args),
                "/effort" => CommandEffort(sessionId, args),
                "/title" => CommandTitle(sessionId, args),
                "/help" => ("/help — show commands\n/permission <read-only|workspace-write|full-access> — switch this session's sandbox preset\n/model <provider>/<model> — switch the model route\n/effort <off|low|high|max|…> — set reasoning effort for this session's model\n/title <text> — rename this session\n/plan — toggle plan mode (restricts mutations until a plan is approved)\n/goal <objective> — set a persistent goal that auto-continues across turns\n/compact — summarize older context now, keeping the recent tail verbatim\n/mcp — show configured MCP servers and their status\n/review [focus] — review the work done in this session (read-only)\n/security-audit [scope] — run a full read-only security audit\n/<skill> [request] — invoke an installed skill (for example /impeccable audit this screen)", true),
                "/plan" => CommandPlan(sessionId),
                "/goal" => CommandGoal(sessionId, args),
                "/compact" => await CommandCompactAsync(sessionId).ConfigureAwait(false),
                "/review" => CommandReview(sessionId, args),
                "/security-audit" => CommandSecurityAudit(sessionId, args),
                "/mcp" => await CommandMcpAsync(sessionId, args).ConfigureAwait(false),
                _ => skill is null
                    ? ($"unknown command '{name}' — try /help", false)
                    : PrepareSkillCommand(sessionId, skill, args),
            };
            var outcome = new CommandOutcome(name, result.Item2, result.Item1);
            session.Append(SessionEventTypes.CommandDone, new SessionPayloads.CommandDonePayload(outcome.Ok ? "success" : "error", outcome.Text));
            // Queue the agent's review turn only after the command card is recorded, so the
            // transcript order is /review → command result → assistant turn (no interleaved nodes).
            if (outcome.Ok && name is "/review" or "/security-audit")
                QueueCommandPrompt(sessionId, name[1..], name == "/review" ? ReviewPrompt(args) : SecurityAuditPrompt(args));
            // Send the literal `/skill ...` line as a normal user message after the command card
            // is logged. SkillPlugin's pre-step listener sees the direct-user gesture and injects
            // that skill's instructions deterministically, without relying on the model to call
            // the skill tool itself.
            if (outcome.Ok && skill is not null)
                await PromptAsync(sessionId, trimmed, "queue").ConfigureAwait(false);
            return outcome;
        }
        catch (Exception ex)
        {
            session.Append(SessionEventTypes.CommandDone, new SessionPayloads.CommandDonePayload("error", ex.Message));
            return new CommandOutcome(name, false, ex.Message);
        }
    }

    /// <summary>Synchronous compatibility entry point. Commands that wait for durable work
    /// (currently <c>/compact</c>) block until it finishes; async request paths should call
    /// <see cref="TryCommandAsync"/>.</summary>
    public CommandOutcome? TryCommand(string sessionId, string input)
        => TryCommandAsync(sessionId, input).GetAwaiter().GetResult();

    /// <summary>/mcp — shows MCP server status, or toggles one (/mcp enable|disable &lt;name&gt;).</summary>
    private async Task<(string, bool)> CommandMcpAsync(string sessionId, string args)
    {
        var session = GetSession(sessionId);
        var mcp = harness.Mcp;
        if (mcp is null) return ("MCP service is not available", false);

        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        if (verb is "enable" or "disable" or "restart" && parts.Length >= 2)
        {
            var name = parts[1];
            var statuses = await mcp.ListStatusesAsync(session.Header.Cwd).ConfigureAwait(false);
            var target = statuses.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (target is null) return ($"unknown MCP server '{name}' — run /mcp to see configured servers", false);
            if (verb == "restart")
            {
                await mcp.RestartAsync(target.Name, target.Scope, target.ProjectRoot).ConfigureAwait(false);
                return ($"reconnecting MCP server '{target.Name}'…", true);
            }
            await mcp.SetEnabledAsync(target.Name, verb == "enable", target.Scope, target.ProjectRoot).ConfigureAwait(false);
            if (string.Equals(target.Scope, Core.Mcp.McpServerScope.Global, StringComparison.Ordinal))
            {
                harness.Settings.EnableMcp = true;
                harness.SaveSettings();
            }
            WorkspaceRefresh();
            return ($"{(verb == "enable" ? "enabled" : "disabled")} MCP server '{target.Name}'", true);
        }

        var list = await mcp.ListStatusesAsync(session.Header.Cwd).ConfigureAwait(false);
        if (list.Count == 0)
            return ("no MCP servers configured — add them in Settings → MCP servers or with `blazorly mcp add`.", true);

        var sb = new System.Text.StringBuilder();
        sb.Append("MCP servers (").Append(harness.Settings.EnableMcp ? "enabled" : "paused globally").AppendLine("):");
        foreach (var s in list.OrderBy(x => x.Scope).ThenBy(x => x.Name, StringComparer.Ordinal))
        {
            var detail = s.Transport == "stdio"
                ? string.Join(' ', new[] { s.Command ?? "" }.Concat(s.Args).Where(x => !string.IsNullOrEmpty(x)))
                : s.Url ?? "";
            var stateText = !s.Enabled ? "disabled" : s.State;
            sb.Append("  ").Append(s.Name).Append(" [").Append(s.Scope).Append("] — ")
              .Append(stateText);
            if (s.State == "ready") sb.Append(" (").Append(s.ToolCount).Append(" tools)");
            if (s.LastError is { Length: > 0 } err && s.Enabled) sb.Append(" — ").Append(err);
            sb.Append("\n    ").Append(detail.Length > 120 ? detail[..120] + "…" : detail).Append('\n');
        }
        sb.Append("Manage: Settings → MCP servers, `/mcp enable|disable|restart <name>`, or `blazorly mcp --help`.");
        return (sb.ToString(), true);
    }

    private void WorkspaceRefresh() => harness.WorkspaceAgents?.RefreshAll();

    /// <summary>/review — queues a read-only review of the work done in this session on demand.
    /// Reviews are user-triggered via slash command instead of being exposed to the model as a
    /// tool, so agents cannot spend time and tokens spawning reviewers on their own.</summary>
    private (string, bool) CommandReview(string sessionId, string args)
        => PrepareCommandTask(sessionId, args, "review", "inspecting the work done in this session (read-only)");

    private SkillSummary? FindInstalledSkill(string commandName, string? workspaceRoot = null)
    {
        if (commandName.Length < 2 || !commandName.StartsWith('/')) return null;
        return harness.Context.TryGet<SkillsService>("skills")?.List(workspaceRoot)
            .FirstOrDefault(skill => string.Equals(skill.Name, commandName[1..], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Validate a skill slash command; Queueing is done after the command card is
    /// recorded via PromptAsync, exactly like the built-in review commands.</summary>
    private (string, bool) PrepareSkillCommand(string sessionId, SkillSummary skill, string args)
    {
        var session = GetSession(sessionId);
        var agent = harness.Agents.Get(sessionId) ?? EnsureAgent(session);
        harness.Workspaces.ThrowIfDeleting(session.Header.Cwd);
        if (string.IsNullOrWhiteSpace(agent.Options.Provider) || string.IsNullOrWhiteSpace(agent.Options.Model))
            return ("no model route configured — select a provider and model first", false);
        var state = agent.Status == AgentStatus.Running ? "queued" : "started";
        var request = args.Length > 0 ? $" — {args}" : "";
        return ($"{skill.Name} skill {state}{request}", true);
    }

    /// <summary>/security-audit — queues a full read-only security audit of the project/scope.</summary>
    private (string, bool) CommandSecurityAudit(string sessionId, string args)
        => PrepareCommandTask(sessionId, args, "security audit", "auditing the project for security issues (read-only)");

    private (string, bool) PrepareCommandTask(string sessionId, string args, string label, string description)
    {
        var session = GetSession(sessionId);
        var agent = harness.Agents.Get(sessionId) ?? EnsureAgent(session);
        harness.Workspaces.ThrowIfDeleting(session.Header.Cwd);
        if (string.IsNullOrWhiteSpace(agent.Options.Provider) || string.IsNullOrWhiteSpace(agent.Options.Model))
            return ("no model route configured — select a provider and model first", false);
        var state = agent.Status == AgentStatus.Running ? "queued" : "started";
        var scope = args.Length > 0 ? $" — scope: {args}" : "";
        return ($"{label} {state} — {description}{scope}", true);
    }

    private void QueueCommandPrompt(string sessionId, string plugin, string prompt)
    {
        var session = GetSession(sessionId);
        var agent = harness.Agents.Get(sessionId) ?? EnsureAgent(session);
        // Plugin provenance keeps the long instruction out of the visible transcript; the command
        // card and the agent's response are what the reader sees.
        var message = new Message(Ids.NewMessageId(), "user", [new TextBlock(prompt)], MessageSource.FromPlugin(plugin, "prompt"));
        agent.Followup(message);
    }

    internal static string ReviewPrompt(string focus)
    {
        var prompt = """
            Review the work done so far in this session.

            Use the conversation history to identify what the user asked for and what changed. Inspect the actual workspace — git status/diff and the relevant files — rather than trusting earlier summaries. Run targeted tests, type checks, or builds when practical.

            This is a read-only review: do not modify files.

            Report:
            1. Verdict: pass | concerns | fail.
            2. Findings ordered by severity (critical, major, minor), each with file:line, concrete evidence, and user-visible impact.
            3. What you actually checked and any gaps or unverified areas.

            If no issues were found, say so explicitly.
            """;
        return string.IsNullOrWhiteSpace(focus) ? prompt : prompt + "\n\nFocus especially on: " + focus.Trim();
    }

    internal static string SecurityAuditPrompt(string scope)
    {
        var prompt = """
            Perform a full security audit of this project and report findings only.

            This is a read-only audit: do not modify files or run destructive commands. Inspect the actual code, configuration, dependency manifests, and trust boundaries in the workspace; verify claims against files rather than assumptions.

            Cover at least:
            - Authentication, session management, authorization, and access control
            - Input validation and injection (SQL/NoSQL, command, template, path traversal, deserialization)
            - Output encoding and client-side risks (XSS, CSRF, open redirects)
            - Secrets and credential handling, sensitive data in logs, and security-sensitive configuration
            - Cryptography, randomness, and token generation
            - File upload/handling, network calls/SSRF, and sandboxing
            - Dependency and supply-chain risks and insecure defaults
            - Business-logic flaws and privilege escalation paths

            For each finding include: severity (critical, high, medium, low), location (file:line), concrete evidence and realistic impact, and recommended remediation. Separate confirmed findings from suspected risks. List the areas you reviewed with no findings and any gaps you could not verify.
            """;
        return string.IsNullOrWhiteSpace(scope) ? prompt : prompt + "\n\nFocus this audit on: " + scope.Trim();
    }

    /// <summary>Reasoning effort for this session (dsh agentOptions.reasoningEffort): catalog-validated.</summary>
    private (string, bool) CommandEffort(string sessionId, string args)
    {
        var agent = harness.Agents.Get(sessionId);
        if (agent is null) return ("no active agent for this session", false);
        var model = harness.RuntimeModels(agent.Options.Provider ?? "")
            .FirstOrDefault(m => m.Id == agent.Options.Model);
        if (model is null)
            return ($"model '{agent.Options.Model}' is unknown on route '{agent.Options.Provider}'", false);
        var efforts = model.EffectiveReasoningEfforts;

        if (args.Length == 0)
        {
            var current = agent.Options.ReasoningEffort ?? model.EffectiveDefaultEffort ?? "model default";
            return ($"reasoning effort: {current} — choose one of: {string.Join(", ", efforts)} (or 'default')", true);
        }
        var requested = args.Trim().ToLowerInvariant();
        if (requested is "default" or "reset")
        {
            agent.Options = agent.Options with { ReasoningEffort = null };
            RecordSessionRoute(agent.Session, agent.Options, "user");
            harness.RememberReasoningEffort(null);
            return ($"reasoning effort reset to the model default ({model.EffectiveDefaultEffort ?? "provider default"})", true);
        }
        if (!efforts.Contains(requested, StringComparer.Ordinal))
            return ($"unknown effort '{requested}' for {agent.Options.Model} — choose one of: {string.Join(", ", efforts)}", false);
        agent.Options = agent.Options with { ReasoningEffort = requested };
        RecordSessionRoute(agent.Session, agent.Options, "user");
        harness.RememberReasoningEffort(requested);
        return ($"reasoning effort set to {requested}", true);
    }

    /// <summary>Manual compaction (dsh command-compact): typed failures, awaited to completion
    /// before the command returns. A turn sent while it is in flight stays queued.</summary>
    private async Task<(string, bool)> CommandCompactAsync(string sessionId)
    {
        var agent = harness.Agents.Get(sessionId);
        if (agent is null) return ("nothing to compact: no active agent for this session", false);
        if (agent.Status != AgentStatus.Idle) return ("busy: the agent is running; /compact again once it is idle", false);
        if (agent.Session.SurfaceSeqs.Count < 3) return ("nothing to compact: the context is already small", false);
        var compaction = harness.Compaction;
        if (compaction is null) return ("compaction is not mounted", false);

        try
        {
            // Keep the newest quarter of the live surface verbatim; only the older history is
            // summarized. Try... takes the shared context gate immediately: a second command
            // is refused rather than summarizing an already-shadowed surface.
            var shadowed = await compaction.TryCompactKeepingRecentAsync(agent).ConfigureAwait(false);
            if (shadowed is null)
                return ("compaction already running — the context card updates when it finishes", false);
            if (shadowed == 0)
                return ("nothing to compact: the context is already small", false);
            Console.Error.WriteLine($"[compaction] /compact shadowed {shadowed} nodes for session {sessionId}");
            return ($"context compacted — {shadowed} older node(s) summarized; the recent tail stays verbatim", true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[compaction] /compact failed for session {sessionId}: {ex.Message}");
            return ($"compaction failed: {ex.Message}", false);
        }
    }

    private (string, bool) CommandPermission(string sessionId, string args)    {
        if (args.Length == 0)
        {
            var current = GetSession(sessionId).LatestSandboxMode() ?? Harness.Settings.SandboxMode;
            return ($"current permission preset: {current}\nusage: /permission <read-only|workspace-write|full-access>", true);
        }
        SetSessionSandboxMode(sessionId, args);
        return ($"permission preset switched to {args}", true);
    }

    private (string, bool) CommandModel(string sessionId, string args)
    {
        if (args.Length == 0 || !args.Contains('/'))
        {
            var providers = string.Join(", ", harness.Llm.ListProviders());
            var agent = harness.Agents.Get(sessionId);
            return ($"current model: {agent?.Options.Provider}/{agent?.Options.Model}\navailable providers: {providers}\nusage: /model <provider>/<model>", true);
        }
        var split = args.Split('/', 2);
        SetSessionModel(sessionId, split[0].Trim(), split[1].Trim());
        return ($"model route switched to {split[0].Trim()}/{split[1].Trim()}", true);
    }

    private (string, bool) CommandPlan(string sessionId)
    {
        var session = GetSession(sessionId);
        var service = harness.Context.TryGet<PlanModeService>("planMode");
        if (service is null) return ("plan mode is not enabled in settings", false);
        var active = !service.IsActive(session);
        service.SetActive(session, active);
        return (active
            ? "plan mode ON: the session is restricted to read-only work until a plan is approved via exit_plan_mode"
            : "plan mode OFF", true);
    }

    private (string, bool) CommandGoal(string sessionId, string args)
    {
        var session = GetSession(sessionId);
        if (harness.Context.TryGet<GoalService>("goals") is null) return ("goals are not enabled in settings", false);
        if (args.Length == 0)
        {
            var goal = Tools.GoalService.Active(session);
            return goal is null
                ? ("no active goal — usage: /goal <objective>", true)
                : ($"active goal (round {goal.RoundsStarted}/{goal.MaxRounds}): {goal.Objective}", true);
        }
        Tools.GoalService.Create(session, args, maxRounds: 8);
        return ($"goal set: \"{args}\" — the session will continue across turns until it is completed or blocked", true);
    }

    private (string, bool) CommandTitle(string sessionId, string args)
    {
        if (args.Length == 0) return ("usage: /title <text>", false);
        RenameSession(sessionId, args);
        return ($"session renamed to \"{args}\"", true);
    }

    // ---- search ----

    public sealed record SearchHit(string SessionId, string Title, string Kind, string Snippet);

    /// <summary>Searches live sessions' titles and message text; bounded results.</summary>
    public IReadOnlyList<SearchHit> Search(string query, int limit = 20)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var hits = new List<SearchHit>();
        var needle = query.Trim();
        foreach (var session in harness.Sessions.LiveSessions())
        {
            var title = session.LatestTitle();
            if (title is not null && title.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                hits.Add(new SearchHit(session.Id, title, "title", title));
                continue;
            }
            foreach (var e in session.Events)
            {
                string? text = e.Type switch
                {
                    SessionEventTypes.UserMessage => SessionEventRead.MessageOf(e).FlattenText(),
                    SessionEventTypes.AssistantMessage => SessionEventRead.AssistantMessageOf(e).Message.FlattenText(),
                    _ => null,
                };
                if (text is not null && text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    var index = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                    var start = Math.Max(0, index - 40);
                    var snippet = text[start..Math.Min(text.Length, index + needle.Length + 60)];
                    hits.Add(new SearchHit(session.Id, DeriveTitle(session), e.Type == SessionEventTypes.UserMessage ? "user" : "assistant",
                        (start > 0 ? "…" : "") + snippet.Replace("\n", " ")));
                    break;
                }
            }
            if (hits.Count >= limit) break;
        }
        return [.. hits.Take(limit)];
    }

    public static string DeriveTitle(Core.Sessions.Session session)
    {
        var title = session.LatestTitle();
        if (title is { Length: > 0 }) return title.Length > 44 ? title[..44] + "…" : title;
        // Snapshot polling calls this several times a second while a turn streams; taking a
        // full copy of the append-only log here allocated hundreds of MB of LOH garbage.
        var first = session.WithEvents(events =>
        {
            for (var i = 0; i < events.Count; i++)
            {
                if (events[i].Type != SessionEventTypes.UserMessage) continue;
                var text = SessionEventRead.MessageOf(events[i]).FlattenText().Replace("\n", " ");
                return (Found: true, Text: text.Length > 44 ? text[..44] + "…" : text);
            }
            return (Found: false, Text: string.Empty);
        });
        if (first.Found) return first.Text;
        return $"Session {session.Id[^8..]}";
    }

    private Core.Sessions.Session GetSession(string sessionId)
        => harness.Sessions.Get(sessionId) ?? throw new InvalidOperationException($"unknown session '{sessionId}'");

    // ---- right-pane clearing (durable, log-only) ----

    /// <summary>Clears only completed tasks from the list, preserving pending and in-progress tasks.
    /// Returns the number of completed tasks removed. History stays in the log.</summary>
    public int ClearCompletedTodos(string sessionId)
    {
        var session = GetSession(sessionId);
        var current = session.LatestTodos();
        if (current is null || current.Count == 0) return 0;

        var clearedContents = new List<string>();
        var remaining = new List<TodoItem>(current.Count);
        foreach (var item in current)
        {
            if (item.Status == TodoItem.Completed)
                clearedContents.Add(item.Content);
            else
                remaining.Add(item);
        }

        if (clearedContents.Count == 0) return 0;

        session.Append(SessionEventTypes.TodoClear, new SessionPayloads.TodoClearPayload(
            Cleared: true,
            Mode: SessionPayloads.TodoClearModeCompleted,
            Todos: remaining,
            ClearedContents: clearedContents));
        return clearedContents.Count;
    }

    /// <summary>Clears the entire task list (todo/clear): the panel hides until the agent's next
    /// snapshot. History stays in the log — only the latest-wins fold resets.</summary>
    public int ClearAllTodos(string sessionId)
    {
        var session = GetSession(sessionId);
        var count = session.LatestTodos()?.Count ?? 0;
        session.Append(SessionEventTypes.TodoClear, new SessionPayloads.TodoClearPayload(
            Cleared: true,
            Mode: SessionPayloads.TodoClearModeAll));
        return count;
    }

    /// <summary>Clears tasks from the list. Defaults to clearing completed tasks only.</summary>
    public int ClearTodos(string sessionId, string? mode = null)
        => string.Equals(mode, SessionPayloads.TodoClearModeAll, StringComparison.OrdinalIgnoreCase)
            ? ClearAllTodos(sessionId)
            : ClearCompletedTodos(sessionId);

    /// <summary>Hides one delegation row from the agents panel; the child's session is untouched.</summary>
    public void DismissDelegation(string sessionId, string childSessionId)
        => (harness.Subagents ?? throw new InvalidOperationException("subagents are not mounted"))
            .DismissDelegation(GetSession(sessionId).Id, childSessionId);

    /// <summary>Hides every settled delegation row; running rows stay. Returns rows dismissed.</summary>
    public int ClearSettledDelegations(string sessionId)
        => (harness.Subagents ?? throw new InvalidOperationException("subagents are not mounted"))
            .DismissSettledDelegations(GetSession(sessionId).Id);

    /// <summary>Hides every visible delegation row (running and settled); child sessions stay untouched. Returns rows dismissed.</summary>
    public int ClearAllDelegations(string sessionId)
        => (harness.Subagents ?? throw new InvalidOperationException("subagents are not mounted"))
            .DismissAllDelegations(GetSession(sessionId).Id);
}
