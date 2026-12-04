import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Check, Globe, Plug, Search, SlidersHorizontal, Wrench } from 'lucide-react';
import { api } from '@/api/client';
import type { SettingsSnapshot } from '@/api/types';
import { ToolGroupPicker } from '@/components/settings/ToolGroupPicker';
import { Badge } from '@/components/ui/badge';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';

export interface CapabilitiesDraft {
  /** `null` means all tools enabled. */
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

type CapSubTab = 'features' | 'tools' | 'search';

const CAPABILITY_GROUPS: { title: string; items: { key: string; label: string; hint: string }[] }[] = [
  {
    title: 'Workflow',
    items: [
      { key: 'planMode', label: 'Plan mode', hint: 'Draft plans before mutating files' },
      { key: 'autoPlan', label: 'Auto plan', hint: 'Plan complex tasks automatically' },
      { key: 'goals', label: 'Goals', hint: 'Multi-round persistent /goal loop' },
      { key: 'askUser', label: 'Ask user tool', hint: 'Structured inline choices' },
      { key: 'autoTitles', label: 'Auto titles', hint: 'Summarize new chat titles' },
      { key: 'sessionQuery', label: 'Session query', hint: 'Search prior chat history' },
    ],
  },
  {
    title: 'Developer tools',
    items: [
      { key: 'web', label: 'Web tools', hint: 'web_search and web_fetch' },
      { key: 'codeMode', label: 'C# scripting', hint: 'run_code local execution' },
      { key: 'terminals', label: 'Interactive terminals', hint: 'Persistent session PTY shell' },
      { key: 'lsp', label: 'LSP bridge', hint: 'Requires BLAZORLY_LSP' },
      { key: 'spill', label: 'Tool-output spill', hint: 'Spill huge outputs to disk' },
      { key: 'tmux', label: 'Tmux', hint: 'Attach to local tmux panes' },
    ],
  },
  {
    title: 'Multi-agent & automation',
    items: [
      { key: 'workflows', label: 'Workflows', hint: 'Multi-step workflow runner' },
      { key: 'teams', label: 'Agent teams', hint: 'Experimental parallel agents' },
      { key: 'schedule', label: 'Reminders', hint: 'Timed follow-up reminders' },
    ],
  },
  {
    title: 'Integrations',
    items: [
      { key: 'skills', label: 'Skills', hint: 'Discover SKILL.md modules' },
      { key: 'projectInstructions', label: 'Project rules', hint: 'Load AGENTS.md / CLAUDE.md' },
      { key: 'hooks', label: 'Hooks', hint: '~/.blazorly/hooks.json' },
      { key: 'mcp', label: 'MCP servers', hint: '~/.blazorly/mcp.json' },
      { key: 'harnessExperience', label: 'Experience memory', hint: 'Cross-session learnings' },
      { key: 'time', label: 'Time tools', hint: 'Clock & timezone lookup' },
    ],
  },
];

const SEARCH_BACKENDS = [
  { id: 'duckduckgo', label: 'DuckDuckGo', badge: 'Keyless', desc: 'Works out of the box with no API key.' },
  { id: 'tavily', label: 'Tavily', badge: 'API key', desc: 'AI-tuned search with full page snippets.' },
  { id: 'brave', label: 'Brave Search', badge: 'API key', desc: 'Independent web index via Brave API.' },
] as const;

export function CapabilitiesSection({ settings, draft, onChange }: CapabilitiesSectionProps) {
  const [subTab, setSubTab] = useState<CapSubTab>('features');
  const [featureFilter, setFeatureFilter] = useState('');

  const { data: toolsData } = useQuery({
    queryKey: ['tools-list'],
    queryFn: api.listTools,
    staleTime: 60_000,
  });

  const allToolNames = useMemo(() => toolsData?.tools.map((t) => t.name) ?? [], [toolsData?.tools]);
  const enabledToolCount = draft.defaultEnabledTools ? draft.defaultEnabledTools.size : allToolNames.length;

  const totalFeatureCount = useMemo(
    () => CAPABILITY_GROUPS.reduce((sum, g) => sum + g.items.length, 0),
    [],
  );
  const activeFeatureCount = useMemo(
    () => CAPABILITY_GROUPS.reduce((sum, g) => sum + g.items.filter((i) => Boolean(draft.toggles[i.key])).length, 0),
    [draft.toggles],
  );

  const fq = featureFilter.trim().toLowerCase();
  const visibleFeatureGroups = useMemo(() => {
    if (!fq) return CAPABILITY_GROUPS;
    return CAPABILITY_GROUPS.map((g) => ({
      ...g,
      items: g.items.filter(
        (i) =>
          i.label.toLowerCase().includes(fq) ||
          i.hint.toLowerCase().includes(fq) ||
          g.title.toLowerCase().includes(fq),
      ),
    })).filter((g) => g.items.length > 0);
  }, [fq]);

  const setToggle = (key: string, val: boolean | number) => {
    onChange({
      toggles: {
        ...draft.toggles,
        [key]: val,
      },
    });
  };

  const webEnabled = Boolean(draft.toggles.web);
  const autoPlanThreshold =
    typeof draft.toggles.autoPlanThreshold === 'number' ? draft.toggles.autoPlanThreshold : 60;

  return (
    <div className="space-y-5">
      {/* Header + compact segmented sub-navigation */}
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div>
          <h2 className="text-base font-semibold tracking-tight text-foreground">Capabilities &amp; tools</h2>
          <p className="mt-0.5 text-xs text-muted-foreground">
            Toggle engine features, default workspace tools, and web search backends.
          </p>
        </div>

        <div
          role="tablist"
          aria-label="Capabilities sections"
          className="inline-flex items-center gap-0.5 rounded-lg border border-border bg-muted/60 p-0.5 text-xs"
        >
          {(
            [
              { id: 'features', label: 'Features', count: `${activeFeatureCount}/${totalFeatureCount}`, icon: SlidersHorizontal },
              { id: 'tools', label: 'Default tools', count: `${enabledToolCount}/${allToolNames.length}`, icon: Wrench },
              { id: 'search', label: 'Web & plugins', count: null, icon: Globe },
            ] as const
          ).map((tab) => {
            const Icon = tab.icon;
            const active = subTab === tab.id;
            return (
              <button
                key={tab.id}
                type="button"
                role="tab"
                aria-selected={active}
                onClick={() => setSubTab(tab.id)}
                className={cn(
                  'inline-flex items-center gap-1.5 rounded-md px-2.5 py-1 font-medium transition-colors cursor-pointer',
                  active
                    ? 'bg-card text-foreground shadow-[var(--shadow-sm)]'
                    : 'text-muted-foreground hover:text-foreground',
                )}
              >
                <Icon className="h-3.5 w-3.5" />
                <span>{tab.label}</span>
                {tab.count && (
                  <span className="font-mono text-[10px] tabular-nums text-muted-foreground">{tab.count}</span>
                )}
              </button>
            );
          })}
        </div>
      </div>

      {/* Sub-tab 1: Compact 2-column Features matrix */}
      {subTab === 'features' && (
        <div className="space-y-3.5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="relative min-w-[200px] max-w-xs flex-1">
              <Search className="pointer-events-none absolute left-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                value={featureFilter}
                onChange={(e) => setFeatureFilter(e.target.value)}
                placeholder="Filter features (e.g. terminals, mcp)…"
                aria-label="Filter capability features"
                className="h-8 pl-8 text-xs"
              />
            </div>
            <span className="text-[11px] text-muted-foreground">
              Feature switches apply after you save &amp; restart.
            </span>
          </div>

          {visibleFeatureGroups.length === 0 ? (
            <p className="rounded-xl border border-dashed border-border py-8 text-center text-xs text-muted-foreground">
              No features match “{featureFilter}”.
            </p>
          ) : (
            <div className="space-y-3">
              {visibleFeatureGroups.map((group) => (
                <section key={group.title} className="overflow-hidden rounded-xl border border-border bg-card">
                  <div className="border-b border-border bg-muted/35 px-3.5 py-1.5 text-[11px] font-semibold text-muted-foreground">
                    {group.title}
                  </div>
                  <div className="grid grid-cols-1 divide-y divide-border/60 sm:grid-cols-2 sm:divide-y-0">
                    {group.items.map((item, idx) => {
                      const checked = Boolean(draft.toggles[item.key]);
                      const isRightCol = idx % 2 === 1;
                      const hasTopBorder = idx >= 2;
                      return (
                        <div
                          key={item.key}
                          className={cn(
                            'flex items-center justify-between gap-3 px-3.5 py-2.5',
                            isRightCol && 'sm:border-l sm:border-border/60',
                            hasTopBorder && 'sm:border-t sm:border-border/60',
                          )}
                        >
                          <div className="min-w-0">
                            <div className="flex items-center gap-2">
                              <span className="truncate text-xs font-medium text-foreground">{item.label}</span>
                              {item.key === 'autoPlan' && checked && (
                                <label className="inline-flex items-center gap-1 text-[11px] text-muted-foreground">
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
                                    className="h-5 w-11 rounded border border-input bg-background px-1 text-center font-mono text-[11px] tabular-nums text-foreground"
                                  />
                                </label>
                              )}
                            </div>
                            <p className="truncate text-[11px] text-muted-foreground" title={item.hint}>
                              {item.hint}
                            </p>
                          </div>
                          <Switch
                            aria-label={item.label}
                            checked={checked}
                            onCheckedChange={(v) => setToggle(item.key, v)}
                          />
                        </div>
                      );
                    })}
                  </div>
                </section>
              ))}
            </div>
          )}
        </div>
      )}

      {/* Sub-tab 2: Default tools 2-column grid */}
      {subTab === 'tools' && (
        <ToolGroupPicker
          groups={toolsData?.groups ?? []}
          allToolNames={allToolNames}
          selected={draft.defaultEnabledTools}
          onChange={(next) => onChange({ defaultEnabledTools: next })}
          hint="Applies immediately when saved. Workspace-level Agent setup overrides this list; keeping all enabled automatically includes new MCP/plugin tools."
          columns={2}
        />
      )}

      {/* Sub-tab 3: Web search backend & plugins */}
      {subTab === 'search' && (
        <div className="space-y-4">
          <section className="space-y-4 rounded-xl border border-border bg-card p-4">
            <div className="flex items-center justify-between gap-3">
              <div>
                <h3 className="text-sm font-semibold text-foreground">Web search backend</h3>
                <p className="text-xs text-muted-foreground">
                  Powers <code className="font-mono text-foreground">web_search</code>. Changes apply after restart.
                </p>
              </div>
              <div className="flex items-center gap-2">
                <span className="text-xs text-muted-foreground">{webEnabled ? 'Enabled' : 'Disabled'}</span>
                <Switch
                  aria-label="Enable web tools"
                  checked={webEnabled}
                  onCheckedChange={(v) => setToggle('web', v)}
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
                          'flex flex-col items-start gap-1 rounded-lg border p-3 text-left transition-colors cursor-pointer',
                          active
                            ? 'border-primary bg-primary/10 text-foreground'
                            : 'border-border bg-background/60 text-muted-foreground hover:border-border-strong hover:text-foreground',
                        )}
                      >
                        <span className="flex w-full items-center justify-between gap-2">
                          <span className="text-xs font-semibold text-foreground">{opt.label}</span>
                          {active ? (
                            <Check className="h-3.5 w-3.5 text-primary-text" />
                          ) : (
                            <Badge variant="outline" className="text-[10px]">
                              {opt.badge}
                            </Badge>
                          )}
                        </span>
                        <span className="text-[11px] leading-snug text-muted-foreground">{opt.desc}</span>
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
                Disabled: <code className="font-mono text-foreground">{settings.capabilities.disabledPlugins.join(', ')}</code>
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
          <label className="flex items-center gap-1.5 text-[11px] text-muted-foreground cursor-pointer">
            <Checkbox checked={clearing} onCheckedChange={(v) => onChange(v === true ? '' : undefined)} />
            <span>Clear saved key</span>
          </label>
        )}
      </div>
      <Input
        id={id}
        type="password"
        disabled={clearing}
        value={clearing ? '' : value ?? ''}
        onChange={(e) => onChange(e.target.value.length > 0 ? e.target.value : undefined)}
        placeholder={hasSavedKey ? `${keyHint} (leave blank to keep)` : placeholder}
        autoComplete="off"
      />
      {envName && (
        <p className="text-[11px] text-muted-foreground">
          Or env <code className="font-mono text-foreground">{envName}</code>
        </p>
      )}
    </div>
  );
}
