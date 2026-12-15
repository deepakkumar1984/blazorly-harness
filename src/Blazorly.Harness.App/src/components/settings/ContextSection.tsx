import { useEffect, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ChevronDown, ChevronRight, Database, FileText, SlidersHorizontal } from 'lucide-react';
import { api } from '@/api/client';
import { Input } from '@/components/ui/input';
import { Switch } from '@/components/ui/switch';
import { cn, formatTokens, parseTokenCount } from '@/lib/utils';

export interface ContextDraft {
  persistence: string;
  contextWindowTokens: number;
  maxOutputTokens: number;
  compactionThreshold: number;
  compactionPrunerChars: number;
  spillThresholdChars: number;
  firstByteTimeoutSeconds: number;
  telemetryEnabled: boolean;
}

interface ContextSectionProps {
  draft: ContextDraft;
  onChange: (patch: Partial<ContextDraft>) => void;
  activeProvider?: string;
  activeModel?: string;
  activeModelContextWindowTokens?: number | null;
  onJumpToProviders?: () => void;
}

const WINDOW_PRESETS = [
  { label: '32K', value: 32_768 },
  { label: '128K', value: 131_072 },
  { label: '200K', value: 200_000 },
  { label: '256K', value: 262_144 },
  { label: '500K', value: 500_000 },
  { label: '1M', value: 1_000_000 },
];

const OUTPUT_PRESETS = [
  { label: '4K', value: 4_096 },
  { label: '8K', value: 8_192 },
  { label: '16K', value: 16_384 },
  { label: '64K', value: 65_536 },
  { label: '128K', value: 131_072 },
];

// Server-side bounds (SettingsEndpoints): window ≤ 100M, output ≤ 10M.
const WINDOW_MIN = 1_024;
const WINDOW_MAX = 100_000_000;
const OUTPUT_MIN = 256;
const OUTPUT_MAX = 10_000_000;

interface TokenInputProps {
  id: string;
  value: number;
  min: number;
  max: number;
  onCommit: (value: number) => void;
}

/**
 * Free-typing token field. The text is kept as typed while editing and only parsed and clamped
 * on blur or Enter. Clamping on every keystroke made the field unusable: clearing it reset the
 * value and the first digit snapped up to the minimum, so only the preset buttons worked.
 */
function TokenInput({ id, value, min, max, onCommit }: TokenInputProps) {
  const [text, setText] = useState(String(value));
  const [editing, setEditing] = useState(false);

  // Follow outside changes (preset buttons, loaded settings) while the user is not typing.
  useEffect(() => {
    if (!editing) setText(String(value));
  }, [value, editing]);

  const parsed = parseTokenCount(text);
  const invalid = text.trim() !== '' && parsed === null;

  const commit = () => {
    setEditing(false);
    if (parsed === null) {
      setText(String(value));
      return;
    }
    const clamped = Math.min(max, Math.max(min, parsed));
    setText(String(clamped));
    if (clamped !== value) onCommit(clamped);
  };

  return (
    <Input
      id={id}
      type="text"
      inputMode="numeric"
      autoComplete="off"
      spellCheck={false}
      value={text}
      aria-invalid={invalid || undefined}
      title="Type a number, or use K / M (e.g. 500K, 1M)"
      onFocus={() => setEditing(true)}
      onChange={(e) => {
        setEditing(true);
        setText(e.target.value);
      }}
      onBlur={commit}
      onKeyDown={(e) => {
        if (e.key === 'Enter') {
          e.preventDefault();
          commit();
          (e.target as HTMLInputElement).blur();
        } else if (e.key === 'Escape') {
          setEditing(false);
          setText(String(value));
          (e.target as HTMLInputElement).blur();
        }
      }}
      className={cn('h-8 font-mono text-xs tabular-nums', invalid && 'border-destructive')}
    />
  );
}

function toInt(raw: string, fallback: number): number {
  const n = Number.parseInt(raw, 10);
  return Number.isFinite(n) ? n : fallback;
}

function sumToolCalls(toolCalls: Record<string, number> | number | null | undefined): number {
  if (typeof toolCalls === 'number') return Number.isFinite(toolCalls) ? toolCalls : 0;
  if (!toolCalls || typeof toolCalls !== 'object') return 0;
  let total = 0;
  for (const val of Object.values(toolCalls)) {
    if (typeof val === 'number' && Number.isFinite(val)) total += val;
  }
  return total;
}

export function ContextSection({
  draft,
  onChange,
  activeProvider,
  activeModel,
  activeModelContextWindowTokens,
  onJumpToProviders,
}: ContextSectionProps) {
  const [advancedOpen, setAdvancedOpen] = useState(false);

  const { data: telemetry } = useQuery({
    queryKey: ['telemetry'],
    queryFn: api.getTelemetry,
    enabled: draft.telemetryEnabled,
    staleTime: 30_000,
  });

  const stats = useMemo(() => {
    const days = telemetry?.days ?? [];
    let turns = 0;
    let inputTokens = 0;
    let outputTokens = 0;
    let cacheReadTokens = 0;
    let totalToolCalls = 0;
    const byTool = new Map<string, number>();

    for (const d of days) {
      turns += Number(d.turns) || 0;
      inputTokens += Number(d.inputTokens) || 0;
      outputTokens += Number(d.outputTokens) || 0;
      cacheReadTokens += Number(d.cacheReadTokens) || 0;
      totalToolCalls += sumToolCalls(d.toolCalls);

      if (d.toolCalls && typeof d.toolCalls === 'object') {
        for (const [name, count] of Object.entries(d.toolCalls)) {
          if (typeof count === 'number' && Number.isFinite(count) && count > 0) {
            byTool.set(name, (byTool.get(name) ?? 0) + count);
          }
        }
      }
    }

    const topTools = Array.from(byTool.entries())
      .sort((a, b) => b[1] - a[1])
      .slice(0, 6);

    const recentDays = days.slice(-14).map((d) => ({
      date: d.date,
      turns: Number(d.turns) || 0,
      tokens: (Number(d.inputTokens) || 0) + (Number(d.outputTokens) || 0),
      toolCalls: sumToolCalls(d.toolCalls),
    }));

    const maxDayTokens = Math.max(1, ...recentDays.map((d) => d.tokens));
    const totalInputAndCache = inputTokens + cacheReadTokens;
    const cacheHitPct = totalInputAndCache > 0 ? Math.round((cacheReadTokens / totalInputAndCache) * 100) : null;

    return {
      dayCount: days.length,
      turns,
      inputTokens,
      outputTokens,
      cacheReadTokens,
      cacheHitPct,
      totalToolCalls,
      topTools,
      recentDays,
      maxDayTokens,
    };
  }, [telemetry?.days]);

  const thresholdPct = Math.round(draft.compactionThreshold * 100);
  const headroomPct = Math.max(0, 100 - thresholdPct);

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-base font-semibold tracking-tight text-foreground">Sessions &amp; context</h2>
        <p className="mt-0.5 text-xs text-muted-foreground">
          Storage format, token budget, compaction trigger, and local usage analytics.
        </p>
      </div>

      {/* Row 1: Storage backend + Streaming timeout */}
      <div className="grid gap-4 rounded-xl border border-border bg-card p-4 sm:grid-cols-[1fr_13rem]">
        <div className="space-y-2">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-medium text-foreground">Session storage</span>
            <span className="text-[0.6875rem] text-muted-foreground">Applies after restart</span>
          </div>
          <div role="radiogroup" aria-label="Session storage backend" className="grid grid-cols-2 gap-1.5">
            {(
              [
                { id: 'sqlite', label: 'SQLite', sub: 'Single database', icon: Database },
                { id: 'jsonl', label: 'JSONL', sub: 'File per session', icon: FileText },
              ] as const
            ).map((opt) => {
              const Icon = opt.icon;
              const active = draft.persistence === opt.id;
              return (
                <button
                  key={opt.id}
                  type="button"
                  role="radio"
                  aria-checked={active}
                  onClick={() => onChange({ persistence: opt.id })}
                  className={cn(
                    'flex cursor-pointer items-center gap-2.5 rounded-lg border px-3 py-2 text-left transition-colors',
                    active
                      ? 'border-primary bg-neutral-50 text-neutral-900'
                      : 'border-neutral-200 bg-white text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                  )}
                >
                  <Icon className={cn('h-4 w-4 shrink-0', active ? 'text-primary-text' : 'text-muted-foreground')} />
                  <span className="min-w-0">
                    <span className="block text-xs font-medium text-foreground">{opt.label}</span>
                    <span className="block truncate text-[0.6875rem] text-muted-foreground">{opt.sub}</span>
                  </span>
                </button>
              );
            })}
          </div>
        </div>

        <label className="flex flex-col justify-between gap-1.5">
          <span className="text-xs font-medium text-foreground">First-byte timeout</span>
          <div className="relative">
            <Input
              type="number"
              min={0}
              max={600}
              value={draft.firstByteTimeoutSeconds}
              onChange={(e) => onChange({ firstByteTimeoutSeconds: Math.max(0, toInt(e.target.value, 0)) })}
              className="h-10 pr-10 font-mono text-sm tabular-nums"
            />
            <span className="pointer-events-none absolute right-3 top-1/2 -translate-y-1/2 text-[0.6875rem] text-muted-foreground">
              sec
            </span>
          </div>
          <span className="text-[0.6875rem] text-muted-foreground">0 disables timeout</span>
        </label>
      </div>

      {/* Row 2: Visual Context Budget & Compaction */}
      <section className="space-y-4 rounded-xl border border-border bg-card p-4">
        <div className="space-y-2.5">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <label htmlFor="compaction-threshold" className="text-xs font-medium text-foreground">
              Auto-compaction trigger
            </label>
            <div className="flex items-center gap-2">
              <span className="font-mono text-xs tabular-nums text-muted-foreground">
                Compact at <strong className="text-primary-text">{thresholdPct}%</strong> · {headroomPct}% headroom
              </span>
            </div>
          </div>

          <input
            id="compaction-threshold"
            type="range"
            min={0.2}
            max={0.95}
            step={0.05}
            value={draft.compactionThreshold}
            onChange={(e) => onChange({ compactionThreshold: Number.parseFloat(e.target.value) })}
            className="w-full accent-[var(--primary)] cursor-pointer"
          />

          <div className="flex items-center justify-between text-[0.625rem] font-mono tabular-nums text-muted-foreground">
            <span>20% (early)</span>
            <div className="flex items-center gap-1">
              {[0.6, 0.75, 0.85, 0.9].map((v) => {
                const active = Math.abs(draft.compactionThreshold - v) < 0.01;
                return (
                  <button
                    key={v}
                    type="button"
                    onClick={() => onChange({ compactionThreshold: v })}
                    className={cn(
                      'cursor-pointer rounded-md border px-1.5 py-0.5 transition-colors',
                      active
                        ? 'border-primary bg-primary text-primary-foreground'
                        : 'border-neutral-200 bg-white text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                    )}
                  >
                    {Math.round(v * 100)}%
                  </button>
                );
              })}
            </div>
            <span>95% (late)</span>
          </div>
        </div>

        <div className="grid gap-4 border-t border-border/70 pt-4 sm:grid-cols-2">
          {/* Context Window cap / fallback with quick presets */}
          <div className="space-y-2">
            <div className="flex items-center justify-between gap-2">
              <label htmlFor="ctx-window-input" className="text-xs font-medium text-foreground">
                Context window limit
              </label>
              <span className="font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                {formatTokens(draft.contextWindowTokens)}
              </span>
            </div>
            <TokenInput
              id="ctx-window-input"
              value={draft.contextWindowTokens}
              min={WINDOW_MIN}
              max={WINDOW_MAX}
              onCommit={(v) => onChange({ contextWindowTokens: v })}
            />
            <div className="flex flex-wrap gap-1">
              {WINDOW_PRESETS.map((p) => (
                <button
                  key={p.label}
                  type="button"
                  onClick={() => onChange({ contextWindowTokens: p.value })}
                  className={cn(
                    'cursor-pointer rounded-md border px-1.5 py-0.5 font-mono text-[0.6875rem] transition-colors',
                    draft.contextWindowTokens === p.value
                      ? 'border-primary bg-primary text-primary-foreground'
                      : 'border-neutral-200 bg-white text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                  )}
                >
                  {p.label}
                </button>
              ))}
            </div>
            <p className="text-[0.6875rem] leading-relaxed text-muted-foreground">
              Caps large models and acts as fallback when a model reports no window.
            </p>
            {activeModel &&
              activeModelContextWindowTokens != null &&
              activeModelContextWindowTokens > 0 &&
              activeModelContextWindowTokens < draft.contextWindowTokens && (
                <div className="rounded-lg border border-[var(--warning-border)] bg-[var(--warning-soft)] px-2.5 py-2 text-[0.6875rem] leading-relaxed text-[var(--warning-text)]">
                  <span>
                    Active model <code className="font-mono font-medium">{activeModel}</code> reports{' '}
                    <strong className="font-mono">{formatTokens(activeModelContextWindowTokens)}</strong>
                    {activeProvider ? ` from ${activeProvider}` : ''}, which limits its effective window below{' '}
                    <span className="font-mono">{formatTokens(draft.contextWindowTokens)}</span>.
                  </span>{' '}
                  {onJumpToProviders && (
                    <button
                      type="button"
                      onClick={onJumpToProviders}
                      className="cursor-pointer font-medium underline underline-offset-2 hover:opacity-80"
                    >
                      Edit model limit in Providers
                    </button>
                  )}
                </div>
              )}
            {activeModel &&
              activeModelContextWindowTokens != null &&
              activeModelContextWindowTokens > draft.contextWindowTokens && (
                <p className="text-[0.6875rem] text-muted-foreground">
                  Active model <code className="font-mono text-foreground">{activeModel}</code> supports{' '}
                  <span className="font-mono">{formatTokens(activeModelContextWindowTokens)}</span> — capped at{' '}
                  <span className="font-mono">{formatTokens(draft.contextWindowTokens)}</span>.
                </p>
              )}
          </div>

          {/* Max Output Tokens with quick presets */}
          <div className="space-y-2">
            <div className="flex items-center justify-between gap-2">
              <label htmlFor="max-output-input" className="text-xs font-medium text-foreground">
                Max output per turn
              </label>
              <span className="font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                {formatTokens(draft.maxOutputTokens)}
              </span>
            </div>
            <TokenInput
              id="max-output-input"
              value={draft.maxOutputTokens}
              min={OUTPUT_MIN}
              max={OUTPUT_MAX}
              onCommit={(v) => onChange({ maxOutputTokens: v })}
            />
            <div className="flex flex-wrap gap-1">
              {OUTPUT_PRESETS.map((p) => (
                <button
                  key={p.label}
                  type="button"
                  onClick={() => onChange({ maxOutputTokens: p.value })}
                  className={cn(
                    'cursor-pointer rounded-md border px-1.5 py-0.5 font-mono text-[0.6875rem] transition-colors',
                    draft.maxOutputTokens === p.value
                      ? 'border-primary bg-primary text-primary-foreground'
                      : 'border-neutral-200 bg-white text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                  )}
                >
                  {p.label}
                </button>
              ))}
            </div>
          </div>
        </div>

        {/* Collapsible Advanced pruning / spill limits */}
        <div className="border-t border-border/70 pt-3">
          <button
            type="button"
            aria-expanded={advancedOpen}
            onClick={() => setAdvancedOpen((v) => !v)}
            className="inline-flex items-center gap-1.5 text-xs font-medium text-muted-foreground transition-colors hover:text-foreground cursor-pointer"
          >
            {advancedOpen ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
            <SlidersHorizontal className="h-3 w-3" />
            <span>Advanced spill &amp; pruning limits</span>
            <span className="font-mono text-[0.6875rem] tabular-nums text-muted-foreground/80">
              ({draft.spillThresholdChars.toLocaleString()} / {draft.compactionPrunerChars.toLocaleString()} chars)
            </span>
          </button>

          {advancedOpen && (
            <div className="mt-3 grid gap-4 sm:grid-cols-2">
              <label className="flex flex-col gap-1.5">
                <span className="text-xs font-medium text-foreground">Tool-output spill threshold (chars)</span>
                <TokenInput
                  id="spill-threshold-input"
                  value={draft.spillThresholdChars}
                  min={1000}
                  max={10_000_000}
                  onCommit={(v) => onChange({ spillThresholdChars: v })}
                />
                <span className="text-[0.6875rem] text-muted-foreground">
                  Longer tool outputs spill to disk with a preview.
                </span>
              </label>

              <label className="flex flex-col gap-1.5">
                <span className="text-xs font-medium text-foreground">Compaction pruner limit (chars)</span>
                <TokenInput
                  id="pruner-limit-input"
                  value={draft.compactionPrunerChars}
                  min={256}
                  max={10_000_000}
                  onCommit={(v) => onChange({ compactionPrunerChars: v })}
                />
                <span className="text-[0.6875rem] text-muted-foreground">
                  Older tool outputs trim past this length on compact.
                </span>
              </label>
            </div>
          )}
        </div>
      </section>

      {/* Row 3: Local Usage Telemetry Dashboard */}
      <section className="overflow-hidden rounded-xl border border-border bg-card">
        <div className="flex items-center justify-between gap-4 px-4 py-3.5">
          <div className="min-w-0">
            <p className="text-sm font-medium text-foreground">Local usage telemetry</p>
            <p className="text-xs text-muted-foreground">
              Daily turns, tokens, cache hits, and tool counts stored locally. Never leaves this machine.
            </p>
          </div>
          <Switch
            aria-label="Local usage telemetry"
            checked={draft.telemetryEnabled}
            onCheckedChange={(v) => onChange({ telemetryEnabled: v })}
          />
        </div>

        {draft.telemetryEnabled && (
          <div className="border-t border-border/70">
            {stats.dayCount === 0 ? (
              <p className="px-4 py-5 text-center text-xs text-muted-foreground">
                No local usage recorded yet — activity appears here as you run sessions.
              </p>
            ) : (
              <div className="divide-y divide-border/70">
                {/* 4-metric hairline KPI strip */}
                <dl className="grid grid-cols-2 divide-y divide-border/70 bg-background/40 sm:grid-cols-4 sm:divide-x sm:divide-y-0">
                  <div className="px-4 py-3">
                    <dt className="text-[0.6875rem] text-muted-foreground">Turns</dt>
                    <dd className="mt-0.5 font-mono text-base font-semibold tabular-nums text-foreground">
                      {stats.turns.toLocaleString()}
                    </dd>
                  </div>
                  <div className="px-4 py-3">
                    <dt className="text-[0.6875rem] text-muted-foreground">Tool calls</dt>
                    <dd className="mt-0.5 font-mono text-base font-semibold tabular-nums text-foreground">
                      {stats.totalToolCalls.toLocaleString()}
                    </dd>
                  </div>
                  <div className="px-4 py-3">
                    <dt className="text-[0.6875rem] text-muted-foreground">Tokens (in / out)</dt>
                    <dd className="mt-0.5 font-mono text-sm font-semibold tabular-nums text-foreground">
                      {formatTokens(stats.inputTokens)} / {formatTokens(stats.outputTokens)}
                    </dd>
                  </div>
                  <div className="px-4 py-3">
                    <dt className="text-[0.6875rem] text-muted-foreground">Cache hit</dt>
                    <dd className="mt-0.5 font-mono text-base font-semibold tabular-nums text-foreground">
                      {stats.cacheHitPct !== null ? `${stats.cacheHitPct}%` : '—'}
                    </dd>
                  </div>
                </dl>

                {/* Daily sparkline + Top Tools side-by-side */}
                <div className="grid divide-y divide-border/70 bg-background/25 md:grid-cols-2 md:divide-x md:divide-y-0">
                  {/* Daily token activity */}
                  <div className="space-y-2 p-4">
                    <div className="flex items-center justify-between text-[0.6875rem] text-muted-foreground">
                      <span className="font-medium text-foreground">Recent activity</span>
                      <span className="tabular-nums">
                        {stats.recentDays.length} day{stats.recentDays.length === 1 ? '' : 's'}
                      </span>
                    </div>
                    <div className="flex h-16 items-end gap-1.5 pt-2">
                      {stats.recentDays.map((d) => {
                        const pct = Math.max(8, Math.round((d.tokens / stats.maxDayTokens) * 100));
                        return (
                          <div
                            key={d.date}
                            title={`${d.date}: ${d.turns} turns · ${formatTokens(d.tokens)} tokens · ${d.toolCalls} tool calls`}
                            className="group relative flex h-full flex-1 flex-col items-center justify-end"
                          >
                            <div
                              className="w-full max-w-[20px] rounded-t bg-primary/75 transition-colors group-hover:bg-primary"
                              style={{ height: `${pct}%` }}
                            />
                          </div>
                        );
                      })}
                    </div>
                    <div className="flex items-center justify-between font-mono text-[0.625rem] tabular-nums text-muted-foreground">
                      <span>{stats.recentDays[0]?.date}</span>
                      <span>{stats.recentDays[stats.recentDays.length - 1]?.date}</span>
                    </div>
                  </div>

                  {/* Top Tools breakdown */}
                  <div className="space-y-2 p-4">
                    <div className="flex items-center justify-between text-[0.6875rem] text-muted-foreground">
                      <span className="font-medium text-foreground">Top tools</span>
                      <span className="tabular-nums">{stats.totalToolCalls.toLocaleString()} total</span>
                    </div>
                    {stats.topTools.length === 0 ? (
                      <p className="py-4 text-center text-xs text-muted-foreground">No tool calls recorded yet.</p>
                    ) : (
                      <div className="space-y-1.5">
                        {stats.topTools.map(([name, count]) => {
                          const maxCount = stats.topTools[0][1] || 1;
                          const pct = Math.max(6, Math.round((count / maxCount) * 100));
                          return (
                            <div key={name} className="grid grid-cols-[100px_1fr_40px] items-center gap-2 text-xs">
                              <code className="truncate font-mono text-[0.6875rem] text-foreground" title={name}>
                                {name}
                              </code>
                              <div className="h-1.5 overflow-hidden rounded-full bg-muted">
                                <div className="h-full rounded-full bg-primary/80" style={{ width: `${pct}%` }} />
                              </div>
                              <span className="text-right font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                                {count.toLocaleString()}
                              </span>
                            </div>
                          );
                        })}
                      </div>
                    )}
                  </div>
                </div>
              </div>
            )}
          </div>
        )}
      </section>
    </div>
  );
}
