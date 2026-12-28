import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Check, Globe, Plug, RotateCcw, RotateCw, SlidersHorizontal, Wrench } from 'lucide-react';
import { api } from '@/api/client';
import type { FeatureToolModuleDto, SettingsSnapshot } from '@/api/types';
import {
  PasswordFieldInput,
  SearchInput,
  SegmentedToggleButton,
} from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';

export interface CapabilitiesDraft {
  /** `null` means all tools from enabled modules are allowed. */
  defaultEnabledTools: Set<string> | null;
  toggles: Record<string, boolean | number>;
  webSearchBackend: string;
  /** `undefined` = untouched; `""` = clear saved key; non-empty = set new key. */
  tavilyApiKey?: string;
  braveApiKey?: string;
}

interface CapabilitiesSectionProps {
  settings: SettingsSnapshot;
  draft: CapabilitiesDraft;
  onChange: (patch: Partial<CapabilitiesDraft>) => void;
}

type CapSubTab = 'capabilities' | 'search';

/** Non-tool engine behaviors & prompt context injectors (no tools registered in ToolRuntime). */
const RUNTIME_BEHAVIORS: { key: string; label: string; hint: string; requiresFeature?: string }[] = [
  {
    key: 'autoPlan',
    label: 'Auto plan',
    hint: 'Draft a plan automatically for complex tasks',
    requiresFeature: 'planMode',
  },
  { key: 'autoTitles', label: 'Auto titles', hint: 'Summarize new chat titles automatically' },
  { key: 'spill', label: 'Tool-output spill', hint: 'Spill oversized tool outputs to disk instead of truncating' },
  { key: 'projectInstructions', label: 'Project rules', hint: 'Load AGENTS.md / CLAUDE.md into prompt context' },
  { key: 'hooks', label: 'Hooks', hint: 'Run lifecycle hooks from ~/.blazorly/hooks.json' },
  { key: 'harnessExperience', label: 'Experience memory', hint: 'Retrieve cross-session workspace learnings' },
  { key: 'time', label: 'Clock context', hint: 'Inject current local and UTC time into prompt context' },
  { key: 'tmux', label: 'Tmux context', hint: 'Share active local tmux panes in prompt context' },
];

const SEARCH_BACKENDS = [
  { id: 'duckduckgo', label: 'DuckDuckGo', badge: 'Keyless', desc: 'Works out of the box with no API key.' },
  { id: 'tavily', label: 'Tavily', badge: 'API key', desc: 'AI-tuned search with full page snippets.' },
  { id: 'brave', label: 'Brave Search', badge: 'API key', desc: 'Independent web index via Brave API.' },
] as const;

interface UnifiedToolItem {
  name: string;
  description: string;
  module: FeatureToolModuleDto | null;
  loaded: boolean;
}

interface UnifiedGroup {
  id: string;
  label: string;
  hint: string;
  order: number;
  tools: UnifiedToolItem[];
}

export function CapabilitiesSection({ settings, draft, onChange }: CapabilitiesSectionProps) {
  const [subTab, setSubTab] = useState<CapSubTab>('capabilities');
  const [filter, setFilter] = useState('');

  const { data: toolsData } = useQuery({
    queryKey: ['tools-list'],
    queryFn: api.listTools,
    staleTime: 60_000,
  });

  const featureModules = toolsData?.featureModules ?? [];
  const loadedToolNames = useMemo(
    () => new Set((toolsData?.tools ?? []).map((t) => t.name)),
    [toolsData?.tools],
  );

  const moduleByTool = useMemo(() => {
    const map = new Map<string, FeatureToolModuleDto>();
    for (const mod of featureModules) {
      for (const tool of mod.tools) {
        map.set(tool.name, mod);
      }
      if (mod.toolPrefix) {
        for (const name of loadedToolNames) {
          if (name.startsWith(mod.toolPrefix)) {
            map.set(name, mod);
          }
        }
      }
    }
    return map;
  }, [featureModules, loadedToolNames]);

  const toolsForModule = useMemo(() => {
    const map = new Map<string, string[]>();
    for (const mod of featureModules) {
      const names = new Set(mod.tools.map((t) => t.name));
      if (mod.toolPrefix) {
        for (const name of loadedToolNames) {
          if (name.startsWith(mod.toolPrefix)) names.add(name);
        }
      }
      map.set(mod.featureKey, Array.from(names));
    }
    return map;
  }, [featureModules, loadedToolNames]);

  const unifiedGroups = useMemo<UnifiedGroup[]>(() => {
    const byId = new Map<string, UnifiedGroup>();

    for (const group of toolsData?.groups ?? []) {
      byId.set(group.id, {
        id: group.id,
        label: group.label,
        hint: group.hint,
        order: group.order,
        tools: group.tools.map((t) => ({
          name: t.name,
          description: t.description,
          module: moduleByTool.get(t.name) ?? null,
          loaded: true,
        })),
      });
    }

    for (const mod of featureModules) {
      if (mod.tools.length === 0) continue;
      let target = byId.get(mod.groupId);
      if (!target) {
        target = {
          id: mod.groupId,
          label: mod.groupLabel,
          hint: mod.groupHint,
          order: mod.groupOrder,
          tools: [],
        };
        byId.set(mod.groupId, target);
      }
      const existingNames = new Set(target.tools.map((t) => t.name));
      for (const t of mod.tools) {
        if (!existingNames.has(t.name)) {
          target.tools.push({
            name: t.name,
            description: t.description,
            module: mod,
            loaded: loadedToolNames.has(t.name),
          });
          existingNames.add(t.name);
        }
      }
    }

    return Array.from(byId.values()).sort(
      (a, b) => a.order - b.order || a.label.localeCompare(b.label, undefined, { sensitivity: 'base' }),
    );
  }, [toolsData?.groups, featureModules, moduleByTool, loadedToolNames]);

  const allCatalogToolNames = useMemo(
    () => unifiedGroups.flatMap((g) => g.tools.map((t) => t.name)),
    [unifiedGroups],
  );

  const enabledToolSet = useMemo(() => {
    const enabled = new Set<string>();
    for (const name of allCatalogToolNames) {
      const mod = moduleByTool.get(name);
      if (mod && !Boolean(draft.toggles[mod.featureKey])) continue;
      if (draft.defaultEnabledTools === null || draft.defaultEnabledTools.has(name)) {
        enabled.add(name);
      }
    }
    return enabled;
  }, [allCatalogToolNames, moduleByTool, draft.toggles, draft.defaultEnabledTools]);

  const commitToolSelection = (nextEnabled: Set<string>) => {
    const nextToggles: Record<string, boolean | number> = { ...draft.toggles };

    for (const mod of featureModules) {
      const modTools = toolsForModule.get(mod.featureKey) ?? [];
      if (modTools.length === 0) continue;
      nextToggles[mod.featureKey] = modTools.some((n) => nextEnabled.has(n));
    }

    const allLoadedEnabled = Array.from(loadedToolNames).every((n) => nextEnabled.has(n));
    const allExpectedPendingEnabled = allCatalogToolNames.every((name) => {
      const mod = moduleByTool.get(name);
      if (mod && !Boolean(nextToggles[mod.featureKey])) return true;
      return nextEnabled.has(name);
    });

    onChange({
      toggles: nextToggles,
      defaultEnabledTools: allLoadedEnabled && allExpectedPendingEnabled ? null : new Set(nextEnabled),
    });
  };

  const toggleTools = (names: string[], enable: boolean) => {
    const next = new Set(enabledToolSet);
    for (const name of names) {
      if (enable) next.add(name);
      else next.delete(name);
    }
    commitToolSelection(next);
  };

  const toggleFeatureModule = (featureKey: string, enable: boolean) => {
    const modTools = toolsForModule.get(featureKey) ?? [];
    if (modTools.length > 0) {
      toggleTools(modTools, enable);
      return;
    }
    onChange({
      toggles: {
        ...draft.toggles,
        [featureKey]: enable,
      },
    });
  };

  const enableAllLoaded = () => {
    const next = new Set(enabledToolSet);
    for (const name of loadedToolNames) {
      next.add(name);
    }
    commitToolSelection(next);
  };

  const setToggle = (key: string, val: boolean | number) => {
    onChange({
      toggles: {
        ...draft.toggles,
        [key]: val,
      },
    });
  };

  const mcpModule = useMemo(() => featureModules.find((m) => m.featureKey === 'mcp') ?? null, [featureModules]);
  const mcpServerTools = toolsForModule.get('mcp') ?? [];
  const mcpEnabled = Boolean(draft.toggles.mcp);
  const planModeEnabled = enabledToolSet.has('exit_plan_mode') || Boolean(draft.toggles.planMode);

  const webTools = toolsForModule.get('web') ?? ['web_search', 'web_fetch'];
  const webEnabled = webTools.some((n) => enabledToolSet.has(n));

  const autoPlanThreshold =
    typeof draft.toggles.autoPlanThreshold === 'number' ? draft.toggles.autoPlanThreshold : 60;

  const missingLoadedCount = useMemo(
    () => Array.from(loadedToolNames).filter((n) => !enabledToolSet.has(n)).length,
    [loadedToolNames, enabledToolSet],
  );

  const pendingRestartModuleCount = useMemo(() => {
    let count = 0;
    for (const mod of featureModules) {
      if (!mod.loaded && Boolean(draft.toggles[mod.featureKey])) {
        count++;
      }
    }
    return count;
  }, [featureModules, draft.toggles]);

  const activeBehaviorCount = useMemo(
    () =>
      RUNTIME_BEHAVIORS.filter((b) => {
        if (b.requiresFeature === 'planMode' && !planModeEnabled) return false;
        return Boolean(draft.toggles[b.key]);
      }).length,
    [draft.toggles, planModeEnabled],
  );

  const q = filter.trim().toLowerCase();

  const visibleGroups = useMemo(() => {
    if (!q) return unifiedGroups;
    return unifiedGroups
      .map((g) => {
        const groupMatch = g.label.toLowerCase().includes(q) || g.hint.toLowerCase().includes(q);
        if (groupMatch) return g;
        return {
          ...g,
          tools: g.tools.filter(
            (t) =>
              t.name.toLowerCase().includes(q) ||
              t.description.toLowerCase().includes(q) ||
              (t.module?.label.toLowerCase().includes(q) ?? false) ||
              (t.module?.hint.toLowerCase().includes(q) ?? false),
          ),
        };
      })
      .filter((g) => g.tools.length > 0);
  }, [unifiedGroups, q]);

  const showStandaloneMcpCard = useMemo(() => {
    if (!mcpModule || mcpServerTools.length > 0) return false;
    if (!q) return true;
    return (
      'mcp'.includes(q) ||
      mcpModule.label.toLowerCase().includes(q) ||
      mcpModule.hint.toLowerCase().includes(q)
    );
  }, [mcpModule, mcpServerTools.length, q]);

  const visibleBehaviors = useMemo(() => {
    if (!q) return RUNTIME_BEHAVIORS;
    return RUNTIME_BEHAVIORS.filter(
      (b) => b.label.toLowerCase().includes(q) || b.hint.toLowerCase().includes(q),
    );
  }, [q]);

  return (
    <div className="space-y-5">
      {/* Header + 2-tab segmented switcher */}
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 className="text-base font-semibold tracking-tight text-foreground">Capabilities &amp; tools</h2>
          <p className="mt-0.5 text-xs text-muted-foreground">
            One place to enable tools, optional engine modules, runtime context, and web search.
          </p>
        </div>

        <SegmentedToggleButton
          aria-label="Capabilities sections"
          size="xs"
          value={subTab}
          onValueChange={(val) => setSubTab(val as CapSubTab)}
          options={[
            {
              value: 'capabilities',
              label: 'Tools & behaviors',
              icon: <Wrench className="h-3.5 w-3.5" />,
              badge: (
                <span className="font-mono text-[0.625rem] tabular-nums text-neutral-400">
                  {enabledToolSet.size}/{allCatalogToolNames.length}
                </span>
              ),
            },
            {
              value: 'search',
              label: 'Web & plugins',
              icon: <Globe className="h-3.5 w-3.5" />,
            },
          ]}
        />
      </div>

      {/* Sub-tab 1: Unified Tools & Behaviors */}
      {subTab === 'capabilities' && (
        <div className="space-y-5">
          {/* Shared search + summary bar */}
          <div className="flex flex-wrap items-center justify-between gap-2">
            <SearchInput
              compact
              containerClassName="min-w-[200px] max-w-xs flex-1"
              value={filter}
              onChange={(val) => setFilter(val)}
              onClear={() => setFilter('')}
              placeholder="Filter tools or behaviors (e.g. web, terminal, mcp)…"
              label="Filter tools and behaviors"
            />

            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono text-xs tabular-nums text-muted-foreground">
                {enabledToolSet.size} / {allCatalogToolNames.length} tools
              </span>
              {missingLoadedCount > 0 && (
                <Button size="xs" variant="outline" onClick={enableAllLoaded}>
                  <RotateCcw className="h-3 w-3" />
                  Enable all loaded
                </Button>
              )}
            </div>
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2 text-[0.6875rem] text-muted-foreground">
            <span>
              Toggling loaded tools applies immediately on save (per-workspace Agent setup can still override).
              Optional modules that aren&apos;t loaded yet apply after restart.
            </span>
            {pendingRestartModuleCount > 0 && (
              <Badge variant="warning" className="gap-1 font-normal">
                <RotateCw className="h-2.5 w-2.5" />
                {pendingRestartModuleCount} module{pendingRestartModuleCount === 1 ? '' : 's'} need restart to load
              </Badge>
            )}
          </div>

          {/* Unified Tools & tool-backed capability families */}
          <div className="space-y-2.5">
            <div className="flex items-center justify-between gap-2">
              <span className="flex items-center gap-1.5 text-xs font-semibold text-foreground">
                <Wrench className="h-3.5 w-3.5 text-muted-foreground" />
                Tools &amp; capability modules
              </span>
              {mcpModule && mcpServerTools.length > 0 && (
                <label className="inline-flex cursor-pointer items-center gap-2 text-[0.6875rem] text-muted-foreground">
                  <span>MCP servers</span>
                  <Switch
                    aria-label="Enable MCP servers"
                    checked={mcpEnabled && mcpServerTools.some((n) => enabledToolSet.has(n))}
                    onCheckedChange={(v) => toggleFeatureModule('mcp', v)}
                  />
                </label>
              )}
            </div>

            {visibleGroups.length === 0 && !showStandaloneMcpCard ? (
              <p className="rounded-xl border border-dashed border-border px-4 py-6 text-center text-xs text-muted-foreground">
                No tools match “{filter}”.
              </p>
            ) : (
              <div className="grid grid-cols-1 gap-2.5 md:grid-cols-2">
                {visibleGroups.map((group) => {
                  const names = group.tools.map((t) => t.name);
                  const checkedCount = names.filter((n) => enabledToolSet.has(n)).length;
                  const allChecked = checkedCount === names.length;
                  const someChecked = checkedCount > 0 && !allChecked;
                  const hasPendingRestart = group.tools.some(
                    (t) => t.module && !t.loaded && enabledToolSet.has(t.name),
                  );

                  return (
                    <div
                      key={group.id}
                      className="flex flex-col justify-between rounded-xl border border-border bg-card p-3"
                    >
                      <div className="flex items-start justify-between gap-2">
                        <label className="flex min-w-0 cursor-pointer items-start gap-2 select-none">
                          <Checkbox
                            className="mt-0.5"
                            checked={allChecked ? true : someChecked ? 'indeterminate' : false}
                            onCheckedChange={(v) => toggleTools(names, v === true)}
                          />
                          <span className="min-w-0">
                            <span className="flex items-center gap-1.5">
                              <span className="truncate text-xs font-semibold text-foreground">{group.label}</span>
                              {hasPendingRestart && (
                                <Badge variant="warning" className="text-[0.625rem] font-normal">
                                  Restart
                                </Badge>
                              )}
                            </span>
                            {group.hint && (
                              <span
                                className="block line-clamp-1 text-[0.6875rem] text-muted-foreground"
                                title={group.hint}
                              >
                                {group.hint}
                              </span>
                            )}
                          </span>
                        </label>
                        <span className="shrink-0 font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                          {checkedCount}/{names.length}
                        </span>
                      </div>

                      <div className="mt-2.5 flex flex-wrap gap-1.5 pl-6">
                        {group.tools.map((tool) => {
                          const on = enabledToolSet.has(tool.name);
                          const pendingLoad = Boolean(tool.module && !tool.loaded && on);
                          const optionalOff = Boolean(tool.module && !tool.loaded && !on);
                          const titleParts = [tool.description];
                          if (tool.module) {
                            titleParts.push(`${tool.module.label}: ${tool.module.hint}`);
                            if (!tool.loaded) {
                              titleParts.push(
                                on
                                  ? 'Queued — save & restart to load this module.'
                                  : 'Optional module (not loaded at startup; save & restart to load).',
                              );
                            }
                          }

                          return (
                            <button
                              key={tool.name}
                              type="button"
                              onClick={() => toggleTools([tool.name], !on)}
                              title={titleParts.join('\n')}
                              aria-pressed={on}
                              className={cn(
                                'inline-flex cursor-pointer items-center gap-1 rounded-md border px-1.5 py-0.5 font-mono text-[0.6875rem] transition-colors',
                                on
                                  ? pendingLoad
                                    ? 'border-[var(--warning-border)] bg-primary text-primary-foreground'
                                    : 'border-primary bg-primary text-primary-foreground'
                                  : optionalOff
                                    ? 'border-dashed border-neutral-300 bg-neutral-50/70 text-neutral-500 hover:border-neutral-400 hover:text-neutral-900'
                                    : 'border-neutral-200 bg-neutral-50 text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                              )}
                            >
                              <span>{tool.name}</span>
                              {pendingLoad && <RotateCw className="h-2.5 w-2.5 shrink-0 opacity-85" />}
                            </button>
                          );
                        })}
                      </div>
                    </div>
                  );
                })}

                {/* Standalone MCP card when no MCP server tools are currently loaded */}
                {showStandaloneMcpCard && mcpModule && (
                  <div className="flex flex-col justify-between rounded-xl border border-border bg-card p-3">
                    <div className="flex items-start justify-between gap-2">
                      <div className="min-w-0">
                        <div className="flex items-center gap-1.5">
                          <span className="truncate text-xs font-semibold text-foreground">{mcpModule.label}</span>
                          {mcpEnabled && !mcpModule.loaded && (
                            <Badge variant="warning" className="text-[0.625rem] font-normal">
                              Restart
                            </Badge>
                          )}
                        </div>
                        <span className="block text-[0.6875rem] text-muted-foreground">{mcpModule.hint}</span>
                      </div>
                      <Switch
                        aria-label="Enable MCP servers"
                        checked={mcpEnabled}
                        onCheckedChange={(v) => toggleFeatureModule('mcp', v)}
                      />
                    </div>
                    <p className="mt-2.5 text-[0.6875rem] text-muted-foreground">
                      {mcpEnabled
                        ? mcpModule.loaded
                          ? 'Enabled — no MCP tools are connected yet. Add servers in Settings → MCP servers.'
                          : 'Enabled — manage servers in Settings → MCP servers.'
                        : 'Disabled — turn MCP on to connect servers from Settings → MCP servers.'}
                    </p>
                  </div>
                )}
              </div>
            )}
          </div>

          {/* Non-tool context & background behaviors */}
          {(visibleBehaviors.length > 0 || !q) && (
            <section className="overflow-hidden rounded-xl border border-border bg-card">
              <div className="flex flex-wrap items-center justify-between gap-2 border-b border-border bg-muted/35 px-3.5 py-2">
                <span className="flex items-center gap-1.5 text-xs font-semibold text-foreground">
                  <SlidersHorizontal className="h-3.5 w-3.5 text-muted-foreground" />
                  Context &amp; background behaviors
                </span>
                <span className="text-[0.6875rem] text-muted-foreground">
                  {activeBehaviorCount}/{RUNTIME_BEHAVIORS.length} active · no tools added · apply after restart
                </span>
              </div>
              <div className="grid grid-cols-1 divide-y divide-border/60 sm:grid-cols-2 sm:divide-y-0">
                {visibleBehaviors.map((item, idx) => {
                  const gatedOff = item.requiresFeature === 'planMode' && !planModeEnabled;
                  const checked = !gatedOff && Boolean(draft.toggles[item.key]);
                  const changed = settings.capabilities.toggles[item.key] !== draft.toggles[item.key];
                  const isRightCol = idx % 2 === 1;
                  const hasTopBorder = idx >= 2;

                  return (
                    <div
                      key={item.key}
                      className={cn(
                        'flex items-center justify-between gap-3 px-3.5 py-2.5',
                        isRightCol && 'sm:border-l sm:border-border/60',
                        hasTopBorder && 'sm:border-t sm:border-border/60',
                        gatedOff && 'opacity-60',
                      )}
                    >
                      <div className="min-w-0">
                        <div className="flex items-center gap-2">
                          <span className="truncate text-xs font-medium text-foreground">{item.label}</span>
                          {item.key === 'autoPlan' && checked && (
                            <label className="inline-flex items-center gap-1 text-[0.6875rem] text-muted-foreground">
                              <span>≥</span>
                              <input
                                type="number"
                                min={0}
                                max={100}
                                aria-label="Auto-plan complexity threshold"
                                value={autoPlanThreshold}
                                onChange={(e) => {
                                  const n = Number.parseInt(e.target.value, 10);
                                  setToggle(
                                    'autoPlanThreshold',
                                    Number.isFinite(n) ? Math.min(100, Math.max(0, n)) : 60,
                                  );
                                }}
                                className="h-5 w-11 rounded border border-input bg-background px-1 text-center font-mono text-[0.6875rem] tabular-nums text-foreground"
                              />
                            </label>
                          )}
                          {changed && (
                            <span className="font-mono text-[0.625rem] text-[var(--warning-text)]">restart</span>
                          )}
                        </div>
                        <p className="truncate text-[0.6875rem] text-muted-foreground" title={item.hint}>
                          {gatedOff ? 'Requires exit_plan_mode (Plan mode) above' : item.hint}
                        </p>
                      </div>
                      <Switch
                        aria-label={item.label}
                        disabled={gatedOff}
                        checked={checked}
                        onCheckedChange={(v) => setToggle(item.key, v)}
                      />
                    </div>
                  );
                })}
              </div>
            </section>
          )}
        </div>
      )}

      {/* Sub-tab 2: Web search backend & plugins */}
      {subTab === 'search' && (
        <div className="space-y-4">
          <section className="space-y-4 rounded-xl border border-border bg-card p-4">
            <div className="flex items-center justify-between gap-3">
              <div>
                <h3 className="text-sm font-semibold text-foreground">Web search backend</h3>
                <p className="text-xs text-muted-foreground">
                  Powers <code className="font-mono text-foreground">web_search</code> and{' '}
                  <code className="font-mono text-foreground">web_fetch</code>. Backend changes apply after restart.
                </p>
              </div>
              <div className="flex items-center gap-2">
                <span className="text-xs text-muted-foreground">{webEnabled ? 'Enabled' : 'Disabled'}</span>
                <Switch
                  aria-label="Enable web tools"
                  checked={webEnabled}
                  onCheckedChange={(v) => toggleFeatureModule('web', v)}
                />
              </div>
            </div>

            {webEnabled && (
              <>
                <div role="radiogroup" aria-label="Web search provider" className="grid gap-2 sm:grid-cols-3">
                  {SEARCH_BACKENDS.map((opt) => {
                    const active = draft.webSearchBackend === opt.id;
                    return (
                      <button
                        key={opt.id}
                        type="button"
                        role="radio"
                        aria-checked={active}
                        onClick={() => onChange({ webSearchBackend: opt.id })}
                        className={cn(
                          'flex cursor-pointer flex-col items-start gap-1 rounded-lg border p-3 text-left transition-colors',
                          active
                            ? 'border-primary bg-neutral-50 text-neutral-900'
                            : 'border-neutral-200 bg-white text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                        )}
                      >
                        <span className="flex w-full items-center justify-between gap-2">
                          <span className="text-xs font-semibold text-foreground">{opt.label}</span>
                          {active ? (
                            <Check className="h-3.5 w-3.5 text-primary-text" />
                          ) : (
                            <Badge variant="outline" className="text-[0.625rem]">
                              {opt.badge}
                            </Badge>
                          )}
                        </span>
                        <span className="text-[0.6875rem] leading-snug text-muted-foreground">{opt.desc}</span>
                      </button>
                    );
                  })}
                </div>

                {draft.webSearchBackend === 'tavily' && (
                  <SecretKeyField
                    id="tavily-api-key"
                    label="Tavily API key"
                    placeholder="tvly-…"
                    hasSavedKey={settings.capabilities.hasTavilyApiKey}
                    keyHint={settings.capabilities.tavilyKeyHint}
                    envName={settings.capabilities.tavilyApiKeyEnv}
                    value={draft.tavilyApiKey}
                    onChange={(val) => onChange({ tavilyApiKey: val })}
                  />
                )}

                {draft.webSearchBackend === 'brave' && (
                  <SecretKeyField
                    id="brave-api-key"
                    label="Brave API key"
                    placeholder="BSA…"
                    hasSavedKey={settings.capabilities.hasBraveApiKey}
                    keyHint={settings.capabilities.braveKeyHint}
                    envName={settings.capabilities.braveApiKeyEnv}
                    value={draft.braveApiKey}
                    onChange={(val) => onChange({ braveApiKey: val })}
                  />
                )}
              </>
            )}
          </section>

          {/* Plugins summary */}
          <section className="space-y-2.5 rounded-xl border border-border bg-card p-4">
            <div className="flex items-center justify-between gap-2">
              <span className="flex items-center gap-2 text-sm font-semibold text-foreground">
                <Plug className="h-4 w-4 text-muted-foreground" />
                Plugins
              </span>
              <span className="font-mono text-xs tabular-nums text-muted-foreground">
                {settings.capabilities.appliedPlugins.length} loaded
              </span>
            </div>

            {settings.capabilities.appliedPlugins.length === 0 ? (
              <p className="text-xs text-muted-foreground">No external plugins loaded in this session.</p>
            ) : (
              <div className="flex flex-wrap gap-1.5">
                {settings.capabilities.appliedPlugins.map((p) => (
                  <Badge key={p} variant="secondary" className="font-mono">
                    {p}
                  </Badge>
                ))}
              </div>
            )}

            {settings.capabilities.disabledPlugins.length > 0 && (
              <p className="text-xs text-muted-foreground">
                Disabled:{' '}
                <code className="font-mono text-foreground">{settings.capabilities.disabledPlugins.join(', ')}</code>
              </p>
            )}
          </section>
        </div>
      )}
    </div>
  );
}

export function SecretKeyField({
  id,
  label,
  placeholder,
  hasSavedKey,
  keyHint,
  envName,
  value,
  onChange,
}: {
  id: string;
  label: string;
  placeholder: string;
  hasSavedKey: boolean;
  keyHint: string;
  envName: string;
  value: string | undefined;
  onChange: (next: string | undefined) => void;
}) {
  const clearing = value === '';

  return (
    <div className="max-w-md space-y-1.5">
      <div className="flex items-center justify-between gap-2">
        <label htmlFor={id} className="flex items-center gap-2 text-xs font-medium text-foreground">
          <span>{label}</span>
          {hasSavedKey && !clearing && <Badge variant="success">saved</Badge>}
          {clearing && <Badge variant="warning">will clear</Badge>}
        </label>
        {hasSavedKey && (
          <label className="flex cursor-pointer items-center gap-1.5 text-[0.6875rem] text-muted-foreground">
            <Checkbox checked={clearing} onCheckedChange={(v) => onChange(v === true ? '' : undefined)} />
            <span>Clear saved key</span>
          </label>
        )}
      </div>
      <PasswordFieldInput
        id={id}
        disabled={clearing}
        value={clearing ? '' : value ?? ''}
        onChange={(e) => onChange(e.target.value.length > 0 ? e.target.value : undefined)}
        placeholder={hasSavedKey ? `${keyHint} (leave blank to keep)` : placeholder}
        showLabel={`Show ${label}`}
        hideLabel={`Hide ${label}`}
        autoComplete="off"
      />
      {envName && (
        <p className="text-[0.6875rem] text-muted-foreground">
          Or env <code className="font-mono text-foreground">{envName}</code>
        </p>
      )}
    </div>
  );
}
