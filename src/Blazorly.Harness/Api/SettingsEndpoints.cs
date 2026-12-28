using Blazorly.Harness.Core.Agent;
using Blazorly.Harness.Llm;
using Blazorly.Harness.Tools;
using Blazorly.Harness.Services;

namespace Blazorly.Harness.Api;

internal static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this WebApplication app)
    {
        // ---- Existing telemetry / LLM / credentials / jobs endpoints (preserved) ----

        app.MapGet("/api/telemetry", (HarnessBootstrapper harness) => Results.Json(
            harness.Telemetry is { } telemetry ? telemetry.Snapshot() : new { generatedAt = 0L, enabled = false, days = Array.Empty<object>() }));

        app.MapGet("/api/llm.providers", (HarnessBootstrapper harness) => Results.Json(new
        {
            providers = harness.Llm.ListProviders().Select(p => new { id = p, models = harness.Llm.ListModels(p) }),
            catalog = ProviderCatalog.Providers,
        }));

        app.MapPost("/api/llm.discover", async (HttpContext http, HarnessBootstrapper harness, SessionSnapshotCache cache) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<DiscoverRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Provider))
                return Results.BadRequest(new { error = "provider is required" });

            var knownRoute = body.Provider == harness.Settings.Provider
                || harness.Settings.CustomProviders.Any(c => c.Name == body.Provider)
                || harness.Settings.ProviderKeys.ContainsKey(body.Provider)
                || harness.Settings.ProviderBaseUrls.ContainsKey(body.Provider)
                || harness.Settings.DiscoveredModels.ContainsKey(body.Provider)
                || harness.Settings.ProviderApiTypes.ContainsKey(body.Provider);
            if (!knownRoute) return Results.BadRequest(new { error = "unknown provider route" });

            var (_, discoverError) = await harness.DiscoverModelsAsync(body.Provider, body.BaseUrl, body.ApiKey, ct: http.RequestAborted);
            if (discoverError is not null) return Results.BadRequest(new { error = discoverError });
            cache.InvalidateContext();
            return Results.Json(new { provider = body.Provider, models = harness.RuntimeModels(body.Provider) });
        });

        app.MapPost("/api/llm.preview", async (HttpContext http, HarnessBootstrapper harness) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<PreviewModelsRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.BaseUrl))
                return Results.BadRequest(new { error = "baseUrl is required" });

            var probeId = !string.IsNullOrWhiteSpace(body.ProviderId) ? body.ProviderId.Trim() : "custom";
            var isCustom = body.IsCustom == true || ProviderCatalog.Info(probeId) is null;
            var apiKey = !string.IsNullOrWhiteSpace(body.ApiKey) ? body.ApiKey.Trim()
                : isCustom
                    ? (!string.IsNullOrWhiteSpace(body.ApiKeyEnv)
                        ? Environment.GetEnvironmentVariable(body.ApiKeyEnv.Trim())
                        : harness.Settings.ApiKeyFor(probeId))
                    : harness.Settings.ApiKeyFor(probeId);
            var apiType = ProviderCatalog.NormalizeApiType(body.ApiType);

            var (models, previewError) = await harness.PreviewModelsAsync(
                probeId, body.BaseUrl.Trim(), apiKey ?? "", apiType, ct: http.RequestAborted);
            if (previewError is not null) return Results.BadRequest(new { error = previewError });
            var list = models ?? [];
            return Results.Json(new
            {
                count = list.Count,
                models = list.Select(m => new
                {
                    m.Id,
                    m.Name,
                    m.ContextWindowTokens,
                    m.MaxOutputTokens,
                    reasoningEfforts = m.EffectiveReasoningEfforts,
                    defaultReasoningEffort = m.EffectiveDefaultEffort,
                }),
            });
        });

        app.MapGet("/api/credentials.describe", (HarnessBootstrapper harness) => Results.Json(new
        {
            names = harness.Credentials.Describe().Select(c => new { c.Name, c.Source }),
        }));

        app.MapPost("/api/credentials.set", async (HttpContext http, HarnessBootstrapper harness) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CredentialRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "name is required" });
            await harness.Credentials.SetAsync(body.Name, body.Value ?? "");
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/credentials.unset", async (HttpContext http, HarnessBootstrapper harness) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<CredentialRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "name is required" });
            await harness.Credentials.UnsetAsync(body.Name);
            return Results.Json(new { ok = true });
        });

        app.MapGet("/api/jobs.list", (HarnessBootstrapper harness) => Results.Json(new
        {
            jobs = harness.Jobs.List().Select(j => new { j.Id, j.Kind, j.Description, j.Status, j.ExitCode, StartedAt = j.StartedAt.ToUnixTimeMilliseconds() }),
        }));

        // ---- Settings surface (mirrors Settings.razor without exposing plaintext API keys) ----

        app.MapGet("/api/settings", (SessionFacade facade) => Results.Json(BuildSettingsSnapshot(facade)));

        app.MapPut("/api/settings", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var harness = facade.Harness;
            if (harness.SettingsLoadError is not null)
                return Results.Conflict(new { error = $"settings file could not be loaded: {harness.SettingsLoadError}" });

            var (body, error) = await ApiHelpers.ReadJsonAsync<UpdateSettingsRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "request body is required" });

            var s = harness.Settings;

            if (body.ActiveProvider is not null)
            {
                var nextProvider = body.ActiveProvider.Trim();
                s.SelectProvider(s.Provider, nextProvider, body.ActiveModel?.Trim());
            }
            else if (body.ActiveModel is not null)
            {
                s.Model = body.ActiveModel.Trim();
            }

            if (body.ActiveReasoningEffort is not null)
                s.ReasoningEffort = HarnessBootstrapper.NormalizeReasoningEffort(body.ActiveReasoningEffort);

            if (body.AnswerStyle is { Length: > 0 } style)
                s.AnswerStyle = AnswerStyle.Normalize(style);

            if (body.TokenSaver is { } ts)
            {
                if (ts.ToolOutput is { } toolOutput) s.TokenSaverToolOutput = toolOutput;
                if (ts.TerseOutput is { } terse) s.TokenSaverTerseOutput = terse;
                if (ts.MinimalCode is { } minCode) s.TokenSaverMinimalCode = minCode;
                if (ts.Headroom is { } headroom) s.TokenSaverHeadroom = headroom;
                if (ts.HeadroomUrl is not null) s.TokenSaverHeadroomUrl = ts.HeadroomUrl.Trim();
            }

            if (body.Context is { } ctx)
            {
                if (ctx.Persistence is "sqlite" or "jsonl") s.Persistence = ctx.Persistence;
                if (ctx.ContextWindowTokens is > 0 and <= 100_000_000) s.ContextWindowTokens = ctx.ContextWindowTokens.Value;
                if (ctx.MaxOutputTokens is > 0 and <= 10_000_000) s.MaxOutputTokens = ctx.MaxOutputTokens.Value;
                if (ctx.CompactionThreshold is >= 0.2 and <= 0.95) s.CompactionThreshold = ctx.CompactionThreshold.Value;
                if (ctx.CompactionPrunerChars is >= 256) s.CompactionPrunerChars = ctx.CompactionPrunerChars.Value;
                if (ctx.SpillThresholdChars is >= 1000) s.SpillThresholdChars = ctx.SpillThresholdChars.Value;
                if (ctx.FirstByteTimeoutSeconds is >= 0) s.FirstByteTimeoutSeconds = ctx.FirstByteTimeoutSeconds.Value;
                if (ctx.TelemetryEnabled is { } tel) s.TelemetryEnabled = tel;
            }

            if (body.Capabilities is { } cap)
            {
                if (cap.ResetDefaultEnabledTools == true)
                    s.DefaultEnabledTools = null;
                else if (cap.DefaultEnabledTools is not null)
                    s.DefaultEnabledTools = facade.NormalizeToolSelection(cap.DefaultEnabledTools);

                if (cap.Toggles is { } t)
                {
                    if (t.Web is { } v1) s.EnableWeb = v1;
                    if (t.Skills is { } v2) s.EnableSkills = v2;
                    if (t.AskUser is { } v3) s.EnableAskUser = v3;
                    if (t.SessionQuery is { } v4) s.EnableSessionQuery = v4;
                    if (t.Goals is { } v5) s.EnableGoals = v5;
                    if (t.PlanMode is { } v6) s.EnablePlanMode = v6;
                    if (t.AutoPlan is { } v7) s.EnableAutoPlan = v7;
                    if (t.AutoPlanThreshold is >= 0 and <= 100) s.AutoPlanThreshold = t.AutoPlanThreshold.Value;
                    if (t.CodeMode is { } v8) s.EnableCodeMode = v8;
                    if (t.Terminals is { } v9) s.EnableTerminals = v9;
                    if (t.Workflows is { } v10) s.EnableWorkflows = v10;
                    if (t.Teams is { } v11) s.EnableTeams = v11;
                    if (t.Lsp is { } v12) s.EnableLsp = v12;
                    if (t.CodeGraph is { } vCg) s.EnableCodeGraph = vCg;
                    if (t.Hooks is { } v13) s.EnableHooks = v13;
                    if (t.ProjectInstructions is { } v14) s.EnableProjectInstructions = v14;
                    if (t.AutoTitles is { } v15) s.EnableAutoTitles = v15;
                    if (t.Spill is { } v16) s.EnableSpill = v16;
                    if (t.Schedule is { } v17) s.EnableSchedule = v17;
                    if (t.Mcp is { } v18) s.EnableMcp = v18;
                    if (t.HarnessExperience is { } v19) s.EnableHarnessExperience = v19;
                    if (t.Time is { } v20) s.EnableTime = v20;
                    if (t.Tmux is { } v21) s.EnableTmux = v21;
                }

                if (cap.WebSearchBackend is "duckduckgo" or "tavily" or "brave")
                    s.WebSearchBackend = cap.WebSearchBackend;
                if (cap.TavilyApiKey is not null)
                    s.TavilyApiKey = cap.TavilyApiKey.Trim().Length > 0 ? cap.TavilyApiKey.Trim() : null;
                if (cap.TavilyApiKeyEnv is { Length: > 0 } tEnv)
                    s.TavilyApiKeyEnv = tEnv.Trim();
                if (cap.BraveApiKey is not null)
                    s.BraveApiKey = cap.BraveApiKey.Trim().Length > 0 ? cap.BraveApiKey.Trim() : null;
                if (cap.BraveApiKeyEnv is { Length: > 0 } bEnv)
                    s.BraveApiKeyEnv = bEnv.Trim();
            }

            if (body.Sandbox is { } sb)
            {
                if (sb.Mode is { Length: > 0 } rawMode)
                {
                    var normalized = SandboxPolicy.Normalize(rawMode);
                    if (normalized is null)
                        return Results.BadRequest(new { error = $"unknown sandbox mode '{rawMode}'" });
                    s.SandboxMode = normalized;
                    harness.Sandbox.DefaultMode = normalized;
                }
                if (sb.FailClosedWhenUnsupported is { } fc)
                {
                    s.SandboxFailClosedWhenUnsupported = fc;
                    harness.Sandbox.AllowUnconfinedFallback = !fc;
                }
                if (sb.EnableE2b is { } e2b) s.EnableE2b = e2b;
                if (sb.E2bApiKey is not null)
                    s.E2bApiKey = sb.E2bApiKey.Trim().Length > 0 ? sb.E2bApiKey.Trim() : null;
                if (sb.E2bApiKeyEnv is { Length: > 0 } eEnv) s.E2bApiKeyEnv = eEnv.Trim();
                if (sb.E2bTemplate is { Length: > 0 } tmpl) s.E2bTemplate = tmpl.Trim();
                if (sb.E2bBaseUrl is { Length: > 0 } eUrl) s.E2bBaseUrl = eUrl.Trim();
            }

            if (s.ApiKey is { Length: > 0 } activeKey && !string.IsNullOrWhiteSpace(s.Provider))
                s.ProviderKeys[s.Provider] = activeKey;

            harness.ApplyProviderSelection();
            if (!string.IsNullOrWhiteSpace(s.Provider))
            {
                var availableModels = harness.RuntimeModels(s.Provider);
                if (availableModels.All(m => m.Id != s.Model))
                    s.Model = availableModels.FirstOrDefault()?.Id ?? "";
            }
            harness.ApplyDefaultSelection();
            harness.ApplyTokenSaver();
            if (body.Capabilities?.Toggles?.Mcp is not null || body.Sandbox?.Mode is not null)
            {
                try { await harness.ApplyMcpSettingsAsync(http.RequestAborted); }
                catch (Exception ex) { Console.Error.WriteLine($"[mcp] apply settings failed: {ex.Message}"); }
            }
            harness.SaveSettings();
            harness.WorkspaceAgents?.RefreshAll();
            cache.InvalidateContext();

            return Results.Json(BuildSettingsSnapshot(facade));
        });

        app.MapPost("/api/settings.provider.save", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var harness = facade.Harness;
            if (harness.SettingsLoadError is not null)
                return Results.Conflict(new { error = $"settings file could not be loaded: {harness.SettingsLoadError}" });

            var (body, error) = await ApiHelpers.ReadJsonAsync<SaveProviderRequest>(http);
            if (error is not null) return error;
            if (body is null) return Results.BadRequest(new { error = "request body is required" });

            var s = harness.Settings;
            var id = (body.Id ?? "").Trim();
            if (body.IsCustom && id.Length == 0)
                return Results.BadRequest(new { error = "provider name is required" });
            if (!body.IsCustom && ProviderCatalog.Info(id) is null)
                return Results.BadRequest(new { error = $"unknown built-in provider '{id}'" });

            var baseUrl = (body.BaseUrl ?? "").Trim();
            if (baseUrl.Length == 0)
                return Results.BadRequest(new { error = "base URL is required" });
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Results.BadRequest(new { error = $"'{baseUrl}' is not an absolute http(s) URL — include the scheme, e.g. https://host/v1" });

            var existingCustom = body.IsCustom && !string.IsNullOrWhiteSpace(body.OriginalName)
                ? s.CustomProviders.FirstOrDefault(c => c.Name.Equals(body.OriginalName.Trim(), StringComparison.Ordinal))
                : body.IsCustom
                    ? s.CustomProviders.FirstOrDefault(c => c.Name.Equals(id, StringComparison.Ordinal))
                    : null;

            var renaming = existingCustom is null || !existingCustom.Name.Equals(id, StringComparison.OrdinalIgnoreCase);
            if (body.IsCustom && renaming
                && (ProviderCatalog.Info(id) is not null
                    || s.CustomProviders.Any(c => c != existingCustom && c.Name.Equals(id, StringComparison.OrdinalIgnoreCase))))
            {
                return Results.BadRequest(new { error = $"'{id}' is already a provider name" });
            }

            var apiType = ProviderCatalog.NormalizeApiType(body.ApiType);
            var metadata = (body.Models ?? [])
                .Where(m => !string.IsNullOrWhiteSpace(m.Id))
                .DistinctBy(m => m.Id.Trim(), StringComparer.Ordinal)
                .Select(m => new DiscoveredModelInfo(
                    m.Id.Trim(),
                    m.ContextWindowTokens is > 0 and <= 100_000_000 ? m.ContextWindowTokens : null,
                    m.MaxOutputTokens is > 0 and <= 10_000_000 ? m.MaxOutputTokens : null,
                    ManualLimits: m.ManualLimits == true))
                .ToList();
            var finalIds = metadata.Select(m => m.Id).ToList();

            var makeDefault = body.MakeDefault == true
                || string.IsNullOrWhiteSpace(s.Provider)
                || (existingCustom is not null && s.Provider == existingCustom.Name);
            var selectedModel = finalIds.Contains(s.Model, StringComparer.Ordinal) ? s.Model : null;

            if (body.IsCustom)
            {
                string? nextKey = body.ClearApiKey == true
                    ? null
                    : body.ApiKey is not null
                        ? (body.ApiKey.Trim().Length > 0 ? body.ApiKey.Trim() : null)
                        : existingCustom?.ApiKey;
                string? nextEnv = body.ApiKeyEnv is not null
                    ? (body.ApiKeyEnv.Trim().Length > 0 ? body.ApiKeyEnv.Trim() : null)
                    : existingCustom?.ApiKeyEnv;

                if (existingCustom is not null) s.RemoveProvider(existingCustom.Name);
                s.CustomProviders.Add(new CustomProviderConfig
                {
                    Name = id,
                    BaseUrl = baseUrl,
                    ApiKey = nextKey,
                    ApiKeyEnv = nextEnv,
                    ApiType = apiType,
                    Models = finalIds,
                    ModelMetadata = metadata,
                });
            }
            else
            {
                if (body.ClearApiKey == true)
                {
                    s.ProviderKeys.Remove(id);
                    if (id == s.Provider) s.ApiKey = null;
                }
                else if (body.ApiKey is not null)
                {
                    var trimmedKey = body.ApiKey.Trim();
                    if (trimmedKey.Length > 0)
                    {
                        s.ProviderKeys[id] = trimmedKey;
                        if (id == s.Provider) s.ApiKey = trimmedKey;
                    }
                    else
                    {
                        s.ProviderKeys.Remove(id);
                        if (id == s.Provider) s.ApiKey = null;
                    }
                }
                s.ProviderBaseUrls[id] = baseUrl;
                if (id == s.Provider)
                {
                    s.BaseUrl = baseUrl;
                    s.BaseUrlProvider = id;
                }
                s.ProviderApiTypes[id] = apiType;
                s.DiscoveredModels[id] = metadata;
            }

            if (makeDefault) s.SelectProvider(s.Provider, id, selectedModel);

            harness.ApplyProviderSelection();
            var activeModels = harness.RuntimeModels(s.Provider);
            if (activeModels.All(m => m.Id != s.Model))
                s.Model = activeModels.FirstOrDefault()?.Id ?? "";
            harness.ApplyDefaultSelection();
            harness.SaveSettings();
            cache.InvalidateContext();

            return Results.Json(BuildSettingsSnapshot(facade));
        });

        app.MapPost("/api/settings.provider.remove", async (HttpContext http, SessionFacade facade, SessionSnapshotCache cache) =>
        {
            var harness = facade.Harness;
            if (harness.SettingsLoadError is not null)
                return Results.Conflict(new { error = $"settings file could not be loaded: {harness.SettingsLoadError}" });

            var (body, error) = await ApiHelpers.ReadJsonAsync<RemoveProviderRequest>(http);
            if (error is not null) return error;
            if (body is null || string.IsNullOrWhiteSpace(body.Id))
                return Results.BadRequest(new { error = "id is required" });

            var s = harness.Settings;
            s.RemoveProvider(body.Id.Trim());
            harness.ApplyProviderSelection();
            var activeModels = harness.RuntimeModels(s.Provider);
            if (activeModels.All(m => m.Id != s.Model))
                s.Model = activeModels.FirstOrDefault()?.Id ?? "";
            harness.ApplyDefaultSelection();
            harness.SaveSettings();
            cache.InvalidateContext();

            return Results.Json(BuildSettingsSnapshot(facade));
        });

        app.MapPost("/api/settings.headroom.check", async (HttpContext http, HarnessBootstrapper harness) =>
        {
            var (body, error) = await ApiHelpers.ReadJsonAsync<HeadroomCheckRequest>(http, optional: true);
            if (error is not null) return error;
            var url = !string.IsNullOrWhiteSpace(body?.Url) ? body.Url.Trim() : harness.Settings.TokenSaverHeadroomUrl;
            var (reachable, detail) = await HarnessBootstrapper.CheckHeadroomAsync(url, http.RequestAborted);
            return Results.Json(new { reachable, detail, url });
        });
    }

    internal static object BuildSettingsSnapshot(SessionFacade facade)
    {
        var harness = facade.Harness;
        var s = harness.Settings;
        var activeModels = string.IsNullOrWhiteSpace(s.Provider) ? [] : harness.RuntimeModels(s.Provider);
        var activeManual = ManualModelIdsFor(s, s.Provider);

        var rows = new List<ProviderSummaryRow>();
        var builtinIds = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(s.Provider)) builtinIds.Add(s.Provider);
        foreach (var k in s.ProviderKeys.Keys) builtinIds.Add(k);
        foreach (var k in s.ProviderBaseUrls.Keys) builtinIds.Add(k);
        foreach (var k in s.DiscoveredModels.Keys) builtinIds.Add(k);
        foreach (var k in s.ProviderApiTypes.Keys) builtinIds.Add(k);

        foreach (var id in builtinIds)
        {
            if (s.CustomProviders.Any(c => c.Name.Equals(id, StringComparison.Ordinal))) continue;
            var info = ProviderCatalog.Info(id);
            if (info is null) continue;
            var models = harness.RuntimeModels(id);
            var manualIds = ManualModelIdsFor(s, id);
            var savedKey = id == s.Provider
                ? (!string.IsNullOrWhiteSpace(s.ApiKey) ? s.ApiKey : s.ProviderKeys.GetValueOrDefault(id))
                : s.ProviderKeys.GetValueOrDefault(id);
            var (keyStatus, keyClass) = BuiltinKeyBadge(s, id, info);
            var apiType = HarnessBootstrapper.ResolveApiType(s, id);
            rows.Add(new ProviderSummaryRow(
                id,
                info.Name,
                IsCustom: false,
                IsActive: id == s.Provider,
                apiType,
                ProviderCatalog.ApiTypeLabel(apiType),
                s.BaseUrlFor(id),
                info.DefaultBaseUrl,
                info.ApiKeyEnv,
                !string.IsNullOrWhiteSpace(savedKey),
                ApiHelpers.MaskSecret(savedKey),
                keyStatus,
                keyClass,
                !ProviderCatalog.RequiresApiKey(id),
                models.Select(m => MapModel(m, manualIds.Contains(m.Id))).ToList()));
        }

        foreach (var custom in s.CustomProviders)
        {
            var models = HarnessBootstrapper.CustomRouteModels(custom);
            var manualIds = custom.ModelMetadata.Where(m => m.ManualLimits).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            var (keyStatus, keyClass) = CustomKeyBadge(custom);
            var apiType = ProviderCatalog.NormalizeApiType(custom.ApiType);
            rows.Add(new ProviderSummaryRow(
                custom.Name,
                custom.Name,
                IsCustom: true,
                IsActive: custom.Name == s.Provider,
                apiType,
                ProviderCatalog.ApiTypeLabel(apiType),
                custom.BaseUrl,
                DefaultBaseUrl: null,
                custom.ApiKeyEnv,
                !string.IsNullOrWhiteSpace(custom.ApiKey),
                ApiHelpers.MaskSecret(custom.ApiKey),
                keyStatus,
                keyClass,
                apiType != "anthropic",
                models.Select(m => MapModel(m, manualIds.Contains(m.Id))).ToList()));
        }

        var orderedProviders = rows
            .OrderByDescending(r => r.IsActive)
            .ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new
        {
            settingsFilePath = harness.SettingsFilePath,
            settingsLoadError = harness.SettingsLoadError,
            activeProvider = s.Provider,
            activeModel = s.Model,
            activeReasoningEffort = s.ReasoningEffort,
            activeModels = activeModels.Select(m => MapModel(m, activeManual.Contains(m.Id))).ToList(),
            providers = orderedProviders,
            catalog = new
            {
                categories = ProviderCatalog.Categories,
                providers = ProviderCatalog.All.Select(p => new
                {
                    p.Id,
                    p.Name,
                    p.Category,
                    p.Local,
                    p.DefaultBaseUrl,
                    p.ApiKeyEnv,
                    requiresApiKey = ProviderCatalog.RequiresApiKey(p.Id),
                }),
            },
            answers = new
            {
                answerStyle = s.AnswerStyle,
                tersePaused = s.TokenSaverTerseOutput,
            },
            tokenSaver = new
            {
                toolOutput = s.TokenSaverToolOutput,
                terseOutput = s.TokenSaverTerseOutput,
                minimalCode = s.TokenSaverMinimalCode,
                headroom = s.TokenSaverHeadroom,
                headroomUrl = s.TokenSaverHeadroomUrl,
                compressionStats = harness.ToolOutputCompression is { } c
                    ? new { callsCompressed = c.CallsCompressed, estimatedTokensSaved = c.EstimatedTokensSaved }
                    : new { callsCompressed = 0L, estimatedTokensSaved = 0L },
            },
            context = new
            {
                persistence = s.Persistence,
                contextWindowTokens = s.ContextWindowTokens,
                maxOutputTokens = s.MaxOutputTokens,
                compactionThreshold = s.CompactionThreshold,
                compactionPrunerChars = s.CompactionPrunerChars,
                spillThresholdChars = s.SpillThresholdChars,
                firstByteTimeoutSeconds = s.FirstByteTimeoutSeconds,
                telemetryEnabled = s.TelemetryEnabled,
            },
            capabilities = new
            {
                defaultEnabledTools = s.DefaultEnabledTools,
                toggles = new
                {
                    web = s.EnableWeb,
                    skills = s.EnableSkills,
                    askUser = s.EnableAskUser,
                    sessionQuery = s.EnableSessionQuery,
                    goals = s.EnableGoals,
                    planMode = s.EnablePlanMode,
                    autoPlan = s.EnableAutoPlan,
                    autoPlanThreshold = s.AutoPlanThreshold,
                    codeMode = s.EnableCodeMode,
                    terminals = s.EnableTerminals,
                    workflows = s.EnableWorkflows,
                    teams = s.EnableTeams,
                    lsp = s.EnableLsp,
                    codeGraph = s.EnableCodeGraph,
                    hooks = s.EnableHooks,
                    projectInstructions = s.EnableProjectInstructions,
                    autoTitles = s.EnableAutoTitles,
                    spill = s.EnableSpill,
                    schedule = s.EnableSchedule,
                    mcp = s.EnableMcp,
                    harnessExperience = s.EnableHarnessExperience,
                    time = s.EnableTime,
                    tmux = s.EnableTmux,
                },
                webSearchBackend = s.WebSearchBackend,
                hasTavilyApiKey = !string.IsNullOrWhiteSpace(s.TavilyApiKey),
                tavilyKeyHint = ApiHelpers.MaskSecret(s.TavilyApiKey),
                tavilyApiKeyEnv = s.TavilyApiKeyEnv,
                hasBraveApiKey = !string.IsNullOrWhiteSpace(s.BraveApiKey),
                braveKeyHint = ApiHelpers.MaskSecret(s.BraveApiKey),
                braveApiKeyEnv = s.BraveApiKeyEnv,
                disabledPlugins = s.DisabledPlugins,
                pluginDirs = s.PluginDirs,
                appliedPlugins = harness.AppliedPlugins,
            },
            sandbox = new
            {
                mode = s.SandboxMode,
                failClosedWhenUnsupported = s.SandboxFailClosedWhenUnsupported,
                confinementSupported = SandboxPolicy.ConfinementSupported,
                enableE2b = s.EnableE2b,
                hasE2bApiKey = !string.IsNullOrWhiteSpace(s.E2bApiKey),
                e2bKeyHint = ApiHelpers.MaskSecret(s.E2bApiKey),
                e2bApiKeyEnv = s.E2bApiKeyEnv,
                e2bTemplate = s.E2bTemplate,
                e2bBaseUrl = s.E2bBaseUrl,
            },
        };
    }

    private static HashSet<string> ManualModelIdsFor(HarnessSettings s, string provider)
    {
        if (string.IsNullOrWhiteSpace(provider)) return [];
        if (s.CustomProviders.FirstOrDefault(c => c.Name == provider) is { } custom)
            return custom.ModelMetadata.Where(m => m.ManualLimits).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        return s.DiscoveredModels.TryGetValue(provider, out var discovered)
            ? discovered.Where(m => m.ManualLimits).Select(m => m.Id).ToHashSet(StringComparer.Ordinal)
            : [];
    }

    private static object MapModel(LlmModelInfo m, bool manualLimits = false) => new
    {
        m.Id,
        m.Name,
        m.Provider,
        m.ContextWindowTokens,
        m.MaxOutputTokens,
        manualLimits,
        reasoningEfforts = m.EffectiveReasoningEfforts,
        defaultReasoningEffort = m.EffectiveDefaultEffort,
    };

    private static (string Status, string Class) BuiltinKeyBadge(HarnessSettings s, string id, ProviderInfo info)
    {
        var saved = !string.IsNullOrWhiteSpace(s.ProviderKeys.GetValueOrDefault(id))
            || (id == s.Provider && !string.IsNullOrWhiteSpace(s.ApiKey));
        if (saved) return ("saved", "ok");
        if (!string.IsNullOrWhiteSpace(s.ApiKeyFor(id))) return ("env", "env");
        if (info.Local) return ("not required", "optional");
        return ("missing", "missing");
    }

    private static (string Status, string Class) CustomKeyBadge(CustomProviderConfig custom)
    {
        if (!string.IsNullOrWhiteSpace(custom.ApiKey)) return ("saved", "ok");
        if (custom.ApiKeyEnv is { Length: > 0 } env && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(env)))
            return ("env", "env");
        return ("none", "optional");
    }

    private sealed record ProviderSummaryRow(
        string Id,
        string DisplayName,
        bool IsCustom,
        bool IsActive,
        string ApiType,
        string ApiTypeLabel,
        string BaseUrl,
        string? DefaultBaseUrl,
        string? ApiKeyEnv,
        bool HasSavedKey,
        string KeyHint,
        string KeyStatus,
        string KeyClass,
        bool KeyOptional,
        List<object> Models);

    public sealed record PreviewModelsRequest(
        string? ProviderId, bool? IsCustom, string? BaseUrl, string? ApiKey, string? ApiKeyEnv, string? ApiType);

    public sealed record ProviderModelEntry(string Id, long? ContextWindowTokens = null, int? MaxOutputTokens = null, bool? ManualLimits = null);

    public sealed record SaveProviderRequest(
        bool IsCustom,
        string? OriginalName,
        string? Id,
        string? BaseUrl,
        string? ApiType,
        string? ApiKey,
        bool? ClearApiKey,
        string? ApiKeyEnv,
        List<ProviderModelEntry>? Models,
        bool? MakeDefault);

    public sealed record RemoveProviderRequest(string? Id);
    public sealed record HeadroomCheckRequest(string? Url);

    public sealed record TokenSaverUpdate(bool? ToolOutput, bool? TerseOutput, bool? MinimalCode, bool? Headroom, string? HeadroomUrl);

    public sealed record ContextUpdate(
        string? Persistence, long? ContextWindowTokens, int? MaxOutputTokens,
        double? CompactionThreshold, int? CompactionPrunerChars, int? SpillThresholdChars,
        int? FirstByteTimeoutSeconds, bool? TelemetryEnabled);

    public sealed record CapabilityTogglesUpdate(
        bool? Web, bool? Skills, bool? AskUser, bool? SessionQuery, bool? Goals,
        bool? PlanMode, bool? AutoPlan, int? AutoPlanThreshold, bool? CodeMode,
        bool? Terminals, bool? Workflows, bool? Teams, bool? Lsp, bool? Hooks,
        bool? ProjectInstructions, bool? AutoTitles, bool? Spill, bool? Schedule,
        bool? Mcp, bool? HarnessExperience, bool? Time, bool? Tmux, bool? CodeGraph);

    public sealed record CapabilitiesUpdate(
        List<string>? DefaultEnabledTools,
        bool? ResetDefaultEnabledTools,
        CapabilityTogglesUpdate? Toggles,
        string? WebSearchBackend,
        string? TavilyApiKey,
        string? TavilyApiKeyEnv,
        string? BraveApiKey,
        string? BraveApiKeyEnv);

    public sealed record SandboxUpdate(
        string? Mode, bool? FailClosedWhenUnsupported, bool? EnableE2b,
        string? E2bApiKey, string? E2bApiKeyEnv, string? E2bTemplate, string? E2bBaseUrl);

    public sealed record UpdateSettingsRequest(
        string? ActiveProvider,
        string? ActiveModel,
        string? ActiveReasoningEffort,
        string? AnswerStyle,
        TokenSaverUpdate? TokenSaver,
        ContextUpdate? Context,
        CapabilitiesUpdate? Capabilities,
        SandboxUpdate? Sandbox);
}
