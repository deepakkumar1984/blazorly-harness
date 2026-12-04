import { useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  Activity,
  AlertCircle,
  Bot,
  Brain,
  Check,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  Clock,
  Layers,
  Loader2,
  RefreshCw,
  Search,
  Terminal,
  User,
  Wrench,
} from 'lucide-react';
import { api } from '@/api/client';
import type { RawTrajectoryRow, TrajectoryRow, TrajectoryTurnRow } from '@/api/types';
import { JsonTree } from '@/components/chat/JsonTree';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { cn, formatDurationMs } from '@/lib/utils';

interface TrajectoryViewProps {
  sessionId: string;
  running: boolean;
}

export function TrajectoryView({ sessionId, running }: TrajectoryViewProps) {
  const [mode, setMode] = useState<'structured' | 'raw'>('structured');
  const [page, setPage] = useState(0);
  const [filter, setFilter] = useState('');

  const {
    data: structured,
    isLoading: loadingStructured,
    isFetching: fetchingStructured,
    refetch: refetchStructured,
  } = useQuery({
    queryKey: ['trajectory-structured', sessionId],
    queryFn: () => api.getStructuredTrajectory(sessionId),
    enabled: mode === 'structured',
    refetchInterval: running ? 2000 : false,
  });

  const {
    data: raw,
    isLoading: loadingRaw,
    isFetching: fetchingRaw,
    refetch: refetchRaw,
  } = useQuery({
    queryKey: ['trajectory-raw', sessionId, page],
    queryFn: () => api.getRawTrajectory(sessionId, page),
    enabled: mode === 'raw',
    refetchInterval: running ? 2000 : false,
  });

  const q = filter.trim().toLowerCase();

  const filteredTurns = useMemo(() => {
    if (!structured) return [];
    if (!q) return structured.turns;
    return structured.turns
      .map((turn) => ({
        ...turn,
        steps: turn.steps
          .map((step) => ({
            ...step,
            rows: step.rows.filter(
              (r) =>
                r.label.toLowerCase().includes(q) ||
                (r.detail ?? '').toLowerCase().includes(q) ||
                (r.kind ?? '').toLowerCase().includes(q),
            ),
          }))
          .filter((s) => s.rows.length > 0),
      }))
      .filter((t) => t.steps.length > 0);
  }, [structured, q]);

  const filteredRawRows = useMemo(() => {
    if (!raw) return [];
    if (!q) return raw.rows;
    return raw.rows.filter(
      (r) =>
        r.type.toLowerCase().includes(q) ||
        (r.summary ?? '').toLowerCase().includes(q) ||
        r.preview.toLowerCase().includes(q),
    );
  }, [raw, q]);

  const totalEvents = mode === 'structured' ? structured?.totalEvents ?? 0 : raw?.totalEvents ?? 0;

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden bg-background">
      {/* Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-border bg-sidebar/40 px-4 py-2">
        <div className="flex items-center gap-2">
          <div className="inline-flex rounded-lg border border-border bg-muted/60 p-0.5 text-xs">
            <button
              type="button"
              onClick={() => setMode('structured')}
              className={cn(
                'rounded-md px-2.5 py-1 font-medium transition-colors cursor-pointer',
                mode === 'structured'
                  ? 'bg-card text-foreground shadow-[var(--shadow-sm)]'
                  : 'text-muted-foreground hover:text-foreground',
              )}
            >
              Timeline
            </button>
            <button
              type="button"
              onClick={() => setMode('raw')}
              className={cn(
                'rounded-md px-2.5 py-1 font-medium transition-colors cursor-pointer',
                mode === 'raw'
                  ? 'bg-card text-foreground shadow-[var(--shadow-sm)]'
                  : 'text-muted-foreground hover:text-foreground',
              )}
            >
              Raw events
            </button>
          </div>

          <span className="text-xs tabular-nums text-muted-foreground">
            {totalEvents.toLocaleString()} event{totalEvents === 1 ? '' : 's'}
          </span>
        </div>

        <div className="flex items-center gap-2">
          <div className="relative w-52">
            <Search className="pointer-events-none absolute left-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              value={filter}
              onChange={(e) => setFilter(e.target.value)}
              placeholder="Filter events…"
              className="h-7 pl-8 text-xs"
            />
          </div>
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label="Refresh trajectory"
            onClick={() => (mode === 'structured' ? void refetchStructured() : void refetchRaw())}
          >
            <RefreshCw
              className={cn('h-3.5 w-3.5 text-muted-foreground', (fetchingStructured || fetchingRaw) && 'animate-spin')}
            />
          </Button>
        </div>
      </div>

      {/* Content */}
      <div className="min-h-0 flex-1 overflow-y-auto px-4 py-4">
        <div className="mx-auto w-full max-w-4xl">
          {mode === 'structured' ? (
            loadingStructured ? (
              <div className="space-y-3">
                <Skeleton className="h-12 w-full" />
                <Skeleton className="h-24 w-full" />
              </div>
            ) : !structured || (structured.preamble.length === 0 && filteredTurns.length === 0) ? (
              <div className="py-16 text-center text-sm text-muted-foreground">
                {q ? `No trajectory rows match “${filter}”.` : 'No events recorded in this session yet.'}
              </div>
            ) : (
              <div className="space-y-4">
                {!q && structured.preamble.length > 0 && (
                  <section className="rounded-xl border border-border bg-card">
                    <div className="border-b border-border bg-muted/35 px-3.5 py-2 text-xs font-semibold text-muted-foreground">
                      Session preamble
                    </div>
                    <div className="divide-y divide-border/60">
                      {structured.preamble.map((row, idx) => (
                        <StructuredRowView key={idx} row={row} />
                      ))}
                    </div>
                  </section>
                )}

                {filteredTurns.map((turn) => (
                  <TurnBlock key={turn.turn} turn={turn} />
                ))}
              </div>
            )
          ) : loadingRaw ? (
            <div className="space-y-2">
              <Skeleton className="h-8 w-full" />
              <Skeleton className="h-8 w-full" />
              <Skeleton className="h-8 w-full" />
            </div>
          ) : !raw || raw.totalEvents === 0 ? (
            <div className="py-16 text-center text-sm text-muted-foreground">No raw events logged yet.</div>
          ) : (
            <div className="space-y-3">
              <div className="overflow-x-auto rounded-xl border border-border bg-card">
                <table className="w-full text-left text-xs">
                  <thead>
                    <tr className="border-b border-border bg-muted/40 font-medium text-muted-foreground">
                      <th className="w-14 px-3 py-2">#</th>
                      <th className="w-40 px-3 py-2">Time</th>
                      <th className="w-20 px-3 py-2">Delta</th>
                      <th className="w-44 px-3 py-2">Type</th>
                      <th className="px-3 py-2">Payload</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-border/70">
                    {filteredRawRows.map((row) => (
                      <RawRowItem key={row.seq} row={row} />
                    ))}
                  </tbody>
                </table>
              </div>

              {raw.totalPages > 1 && (
                <div className="flex items-center justify-between text-xs text-muted-foreground">
                  <span className="tabular-nums">
                    Page {raw.page + 1} of {raw.totalPages}
                  </span>
                  <div className="flex items-center gap-1">
                    <Button size="xs" variant="outline" disabled={page <= 0} onClick={() => setPage((p) => Math.max(0, p - 1))}>
                      <ChevronLeft className="h-3.5 w-3.5" />
                      Prev
                    </Button>
                    <Button
                      size="xs"
                      variant="outline"
                      disabled={page + 1 >= raw.totalPages}
                      onClick={() => setPage((p) => p + 1)}
                    >
                      Next
                      <ChevronRight className="h-3.5 w-3.5" />
                    </Button>
                  </div>
                </div>
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function TurnBlock({ turn }: { turn: TrajectoryTurnRow }) {
  const [open, setOpen] = useState(true);
  const isError = turn.status === 'error';
  const isRunning = turn.status === 'running';

  return (
    <section className="overflow-hidden rounded-xl border border-border bg-card">
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        aria-expanded={open}
        className="flex w-full items-center justify-between gap-3 bg-muted/35 px-3.5 py-2 text-left text-xs transition-colors hover:bg-muted/55 cursor-pointer"
      >
        <div className="flex items-center gap-2">
          {open ? (
            <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
          ) : (
            <ChevronRight className="h-3.5 w-3.5 text-muted-foreground" />
          )}
          <span className="font-semibold text-foreground tabular-nums">Turn {turn.turn}</span>
          <Badge variant={isError ? 'destructive' : isRunning ? 'default' : 'success'}>{turn.status}</Badge>
          <span className="tabular-nums text-muted-foreground">
            {turn.steps.length} step{turn.steps.length === 1 ? '' : 's'}
          </span>
        </div>
        <span className="flex items-center gap-1 font-mono text-[11px] tabular-nums text-muted-foreground">
          <Clock className="h-3 w-3" />
          {formatDurationMs(turn.durationMs)}
        </span>
      </button>

      {open && (
        <div className="divide-y divide-border">
          {turn.steps.map((step) => (
            <div key={`${turn.turn}-${step.step}`}>
              {turn.steps.length > 1 && (
                <div className="bg-sidebar/40 px-4 py-1 text-[11px] font-medium tabular-nums text-muted-foreground">
                  Step {step.step}
                </div>
              )}
              <div className="divide-y divide-border/50">
                {step.rows.map((row, idx) => (
                  <StructuredRowView key={idx} row={row} />
                ))}
              </div>
            </div>
          ))}
        </div>
      )}
    </section>
  );
}

function StructuredRowView({ row }: { row: TrajectoryRow }) {
  const [expanded, setExpanded] = useState(false);
  const hasInspectable = Boolean(row.argsJson || row.resultText);

  const parsedArgs = useMemo(() => {
    if (!row.argsJson) return null;
    try {
      return JSON.parse(row.argsJson);
    } catch {
      return null;
    }
  }, [row.argsJson]);

  const Icon = iconForKind(row.kind, row.status);

  return (
    <div>
      <button
        type="button"
        disabled={!hasInspectable}
        onClick={() => hasInspectable && setExpanded((v) => !v)}
        className={cn(
          'flex w-full items-center gap-2.5 px-3.5 py-2 text-left text-xs',
          hasInspectable ? 'hover:bg-accent/45 cursor-pointer' : 'cursor-default',
        )}
      >
        <span className="w-3.5 shrink-0">
          {hasInspectable ? (
            expanded ? (
              <ChevronDown className="h-3.5 w-3.5 text-muted-foreground" />
            ) : (
              <ChevronRight className="h-3.5 w-3.5 text-muted-foreground" />
            )
          ) : null}
        </span>

        <Icon
          className={cn(
            'h-3.5 w-3.5 shrink-0',
            row.status === 'error'
              ? 'text-destructive-text'
              : row.status === 'running'
                ? 'animate-spin text-primary-text'
                : row.kind === 'tool'
                  ? 'text-success'
                  : 'text-muted-foreground',
          )}
        />

        <span className="shrink-0 font-medium text-foreground">{row.label}</span>
        {row.detail && <span className="min-w-0 flex-1 truncate font-mono text-[11px] text-muted-foreground">{row.detail}</span>}
        {row.meta && <span className="hidden shrink-0 font-mono text-[11px] tabular-nums text-muted-foreground sm:inline">{row.meta}</span>}
        {row.durationMs != null && (
          <span className="shrink-0 font-mono text-[11px] tabular-nums text-muted-foreground">
            {formatDurationMs(row.durationMs)}
          </span>
        )}
      </button>

      {expanded && hasInspectable && (
        <div className="space-y-2 border-t border-border/60 bg-background/70 px-10 py-3">
          {row.argsJson && (
            <div className="space-y-1">
              <p className="text-[11px] font-medium text-muted-foreground">Arguments</p>
              <div className="max-h-56 overflow-auto rounded-md border border-border bg-card p-2">
                {parsedArgs && typeof parsedArgs === 'object' ? (
                  <JsonTree value={parsedArgs} />
                ) : (
                  <pre className="font-mono text-xs whitespace-pre-wrap">{row.argsJson}</pre>
                )}
              </div>
            </div>
          )}
          {row.resultText && (
            <div className="space-y-1">
              <p className="text-[11px] font-medium text-muted-foreground">Result</p>
              <pre className="max-h-56 overflow-auto rounded-md border border-border bg-card p-2 font-mono text-xs whitespace-pre-wrap break-words">
                {row.resultText.length > 6000 ? `${row.resultText.slice(0, 6000)}\n… (truncated)` : row.resultText}
              </pre>
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function RawRowItem({ row }: { row: RawTrajectoryRow }) {
  const [expanded, setExpanded] = useState(false);

  return (
    <tr className="align-top hover:bg-accent/35">
      <td className="px-3 py-2 font-mono tabular-nums text-muted-foreground">{row.seq}</td>
      <td className="px-3 py-2 font-mono text-[11px] tabular-nums text-muted-foreground">{row.localTime}</td>
      <td className="px-3 py-2 font-mono text-[11px] tabular-nums text-muted-foreground">{row.elapsed}</td>
      <td className="px-3 py-2">
        <Badge variant="outline" className="font-mono text-[11px]">
          {row.type}
        </Badge>
      </td>
      <td className="px-3 py-2">
        <button
          type="button"
          onClick={() => setExpanded((v) => !v)}
          className="block w-full text-left font-mono text-[11px] text-foreground cursor-pointer"
        >
          {row.summary ? (
            <span className="font-sans text-xs text-foreground">{row.summary}</span>
          ) : (
            <span className={cn(!expanded && 'line-clamp-1', 'break-all text-muted-foreground')}>{row.preview}</span>
          )}
          {expanded && row.summary && (
            <div className="mt-1.5 rounded border border-border bg-muted/40 p-2 font-mono text-[11px] text-muted-foreground break-all">
              {row.preview}
            </div>
          )}
        </button>
      </td>
    </tr>
  );
}

function iconForKind(kind: string, status?: string | null) {
  if (status === 'running') return Loader2;
  if (status === 'error' || kind === 'error') return AlertCircle;
  switch (kind) {
    case 'user':
      return User;
    case 'assistant':
      return Bot;
    case 'reasoning':
      return Brain;
    case 'tool':
      return Wrench;
    case 'command':
      return Terminal;
    case 'compaction':
      return Layers;
    case 'turn-ok':
      return Check;
    default:
      return Activity;
  }
}
