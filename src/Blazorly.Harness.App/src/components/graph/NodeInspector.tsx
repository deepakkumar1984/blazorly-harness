import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import {
  AlertTriangle,
  ArrowDownLeft,
  ArrowRightFromLine,
  ArrowUpRight,
  Crosshair,
  FileCode2,
  Layers,
  Maximize2,
  X,
} from 'lucide-react';
import { codeGraphApi, type GraphArchNode } from '@/api/codeGraph';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';
import { kindStyle } from '@/lib/graph-colors';

interface Props {
  workspaceId: string;
  selectedSymbolId: string | null;
  selectedArchNode: GraphArchNode | null;
  archLevel: 'project' | 'module' | 'types';
  onClose: () => void;
  onCenterSymbol: (id: string) => void;
  onExpandSymbol: (id: string, direction: 'both' | 'callers' | 'callees') => void;
  onExpandMembers: (id: string) => void;
  onTraceFromSymbol: (id: string) => void;
  onInspectSymbolId: (id: string) => void;
  onOpenArchModuleTypes: (moduleId: string) => void;
  onOpenTypeInExplorer: (typeId: string) => void;
  onOpenInEditor: (relativeFile: string) => void;
}

const TYPE_KINDS = new Set(['class', 'record', 'interface', 'struct', 'trait', 'enum', 'component']);

export function NodeInspector({
  workspaceId,
  selectedSymbolId,
  selectedArchNode,
  archLevel,
  onClose,
  onCenterSymbol,
  onExpandSymbol,
  onExpandMembers,
  onTraceFromSymbol,
  onInspectSymbolId,
  onOpenArchModuleTypes,
  onOpenTypeInExplorer,
  onOpenInEditor,
}: Props) {
  const [tab, setTab] = useState<'source' | 'neighbors'>('source');

  const symbolQuery = useQuery({
    queryKey: ['codegraph-symbol', workspaceId, selectedSymbolId],
    queryFn: () => codeGraphApi.symbol(workspaceId, selectedSymbolId!),
    enabled: Boolean(workspaceId && selectedSymbolId),
  });

  const sourceQuery = useQuery({
    queryKey: ['codegraph-source', workspaceId, selectedSymbolId],
    queryFn: () => codeGraphApi.source(workspaceId, selectedSymbolId!, 160),
    enabled: Boolean(workspaceId && selectedSymbolId && tab === 'source'),
  });

  if (selectedArchNode && !selectedSymbolId) {
    return (
      <aside className="flex h-full w-full shrink-0 flex-col border-l border-border bg-background text-foreground md:w-[330px]">
        <div className="flex items-start justify-between gap-2 border-b border-border px-3.5 py-3">
          <div className="min-w-0">
            <div className="flex items-center gap-1.5 text-[11px] font-medium text-muted-foreground">
              <Layers className="h-3 w-3" />
              {selectedArchNode.kind === 'project' ? 'Package / project' : selectedArchNode.kind === 'module' ? 'Module (directory)' : kindStyle(selectedArchNode.kind).label}
            </div>
            <h3 className="mt-1 break-words text-sm font-semibold leading-snug">{selectedArchNode.label}</h3>
          </div>
          <Button size="icon-sm" variant="ghost" onClick={onClose} aria-label="Close inspector">
            <X className="h-4 w-4" />
          </Button>
        </div>

        <div className="flex-1 space-y-4 overflow-y-auto p-3.5 text-xs">
          {selectedArchNode.partial && (
            <div className="flex items-start gap-2 rounded-md border p-2.5" style={{ background: 'var(--warning-soft)', borderColor: 'var(--warning-border)', color: 'var(--warning-text)' }}>
              <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
              <div className="min-w-0">
                <div className="font-medium">This project has compiler diagnostics</div>
                {selectedArchNode.diagnostic && <p className="mt-1 break-words font-mono text-[10.5px] leading-relaxed opacity-90">{selectedArchNode.diagnostic}</p>}
              </div>
            </div>
          )}

          <dl className="grid grid-cols-2 gap-2 tabular-nums">
            <div className="rounded-md border border-border bg-secondary/40 p-2">
              <dt className="text-[10.5px] text-muted-foreground">Symbols in group</dt>
              <dd className="mt-0.5 text-base font-semibold">{selectedArchNode.symbolCount.toLocaleString()}</dd>
            </div>
            <div className="rounded-md border border-border bg-secondary/40 p-2">
              <dt className="text-[10.5px] text-muted-foreground">Coupling (in / out)</dt>
              <dd className="mt-0.5 text-base font-semibold">{selectedArchNode.inWeight} / {selectedArchNode.outWeight}</dd>
            </div>
          </dl>

          <div className="space-y-1.5">
            {selectedArchNode.kind === 'module' && (
              <Button variant="outline" size="sm" className="w-full justify-start" onClick={() => onOpenArchModuleTypes(selectedArchNode.id)}>
                <Layers className="h-3.5 w-3.5" />
                Open symbol graph for this module
              </Button>
            )}
            {selectedArchNode.file && (
              <Button variant="outline" size="sm" className="w-full justify-start" onClick={() => onOpenInEditor(selectedArchNode.file!)}>
                <FileCode2 className="h-3.5 w-3.5" />
                Open {selectedArchNode.file.split('/').pop()}
              </Button>
            )}
            {archLevel === 'types' && (
              <Button variant="default" size="sm" className="w-full justify-start" onClick={() => onOpenTypeInExplorer(selectedArchNode.id)}>
                <Crosshair className="h-3.5 w-3.5" />
                Open type in Explorer
              </Button>
            )}
          </div>
          <p className="text-[11px] leading-relaxed text-muted-foreground">
            Tip: double-click a package to drill into its modules, double-click a module to open its symbol graph, and double-click a symbol to explore its neighbors. Drag nodes to arrange and they stay where you put them.
          </p>
        </div>
      </aside>
    );
  }

  if (!selectedSymbolId) return null;

  const detail = symbolQuery.data;
  const s = detail?.symbol;

  return (
    <aside className="flex h-full w-full shrink-0 flex-col border-l border-border bg-background text-foreground md:w-[340px]">
      <div className="flex items-start justify-between gap-2 border-b border-border px-3.5 py-3">
        <div className="min-w-0">
          {s ? (
            <>
              <div className="flex items-center gap-1.5 text-[11px] text-muted-foreground">
                <span className="h-2 w-2 rounded-full" style={{ backgroundColor: kindStyle(s.kind).hex }} />
                <span>{kindStyle(s.kind).label}</span>
                <span className="text-muted-foreground/60">·</span>
                <span className="truncate">{s.project}</span>
              </div>
              <h3 className="mt-1 truncate font-mono text-sm font-semibold text-foreground" title={s.fqn}>{s.name}</h3>
            </>
          ) : (
            <div className="h-8 w-40 animate-pulse rounded bg-muted" />
          )}
        </div>
        <Button size="icon-sm" variant="ghost" onClick={onClose} aria-label="Close inspector">
          <X className="h-4 w-4" />
        </Button>
      </div>

      {s && (
        <div className="border-b border-border px-3.5 py-2.5 space-y-2">
          <div className="break-all rounded bg-secondary/60 px-2 py-1.5 font-mono text-[10.5px] leading-snug text-muted-foreground">
            {s.signature || s.fqn}
          </div>
          <div className="grid grid-cols-3 gap-1.5">
            <Button variant="outline" size="sm" className="h-7 px-1.5 text-[11px]" onClick={() => onCenterSymbol(s.id)} title="Focus Explorer around this symbol">
              <Crosshair className="h-3 w-3" />
              Center
            </Button>
            <Button variant="outline" size="sm" className="h-7 px-1.5 text-[11px]" onClick={() => onExpandSymbol(s.id, 'both')} title="Merge one hop of callers and callees onto canvas">
              <Maximize2 className="h-3 w-3" />
              Expand
            </Button>
            <Button
              variant="outline"
              size="sm"
              className="h-7 px-1.5 text-[11px]"
              onClick={() => (TYPE_KINDS.has(s.kind) ? onExpandMembers(s.id) : onTraceFromSymbol(s.id))}
              title={TYPE_KINDS.has(s.kind) ? 'Fan out declared members around this type' : 'Trace callees depth 3 from this symbol'}
            >
              {TYPE_KINDS.has(s.kind) ? <Layers className="h-3 w-3" /> : <ArrowRightFromLine className="h-3 w-3" />}
              {TYPE_KINDS.has(s.kind) ? 'Members' : 'Trace'}
            </Button>
          </div>
          <div className="flex flex-wrap items-center gap-1.5 text-[10.5px] tabular-nums">
            <button
              type="button"
              onClick={() => onExpandSymbol(s.id, 'callers')}
              className="inline-flex items-center gap-1 rounded bg-secondary px-2 py-1 font-medium text-foreground hover:bg-accent"
              title="Merge callers into canvas"
            >
              <ArrowDownLeft className="h-3 w-3" />
              {s.inCalls} callers
            </button>
            <button
              type="button"
              onClick={() => onExpandSymbol(s.id, 'callees')}
              className="inline-flex items-center gap-1 rounded bg-secondary px-2 py-1 font-medium text-foreground hover:bg-accent"
              title="Merge callees into canvas"
            >
              <ArrowUpRight className="h-3 w-3" />
              {s.outCalls} callees
            </button>
            {detail.memberCount > 0 && <span className="text-muted-foreground">{detail.memberCount} members</span>}
          </div>
        </div>
      )}

      <div className="flex items-center justify-between gap-2 border-b border-border px-3.5 py-1.5">
        <div className="flex gap-1">
          <button
            type="button"
            onClick={() => setTab('source')}
            className={cn('rounded px-2 py-1 text-[11px] font-medium', tab === 'source' ? 'bg-secondary text-foreground' : 'text-muted-foreground hover:text-foreground')}
          >
            Source
          </button>
          <button
            type="button"
            onClick={() => setTab('neighbors')}
            className={cn('rounded px-2 py-1 text-[11px] font-medium', tab === 'neighbors' ? 'bg-secondary text-foreground' : 'text-muted-foreground hover:text-foreground')}
          >
            Neighbors
          </button>
        </div>
        {s && s.file && (
          <button
            type="button"
            onClick={() => onOpenInEditor(s.file)}
            className="inline-flex items-center gap-1 text-[10.5px] text-primary-text hover:underline"
            title={s.file}
          >
            <FileCode2 className="h-3 w-3" />
            Open file
          </button>
        )}
      </div>

      <div className="min-h-0 flex-1 overflow-auto">
        {tab === 'source' ? (
          sourceQuery.isLoading ? (
            <div className="space-y-1.5 p-3">
              {Array.from({ length: 12 }).map((_, i) => (
                <div key={i} className="h-3 animate-pulse rounded bg-muted" style={{ width: `${45 + ((i * 17) % 50)}%` }} />
              ))}
            </div>
          ) : sourceQuery.data?.found ? (
            <div className="py-1 font-mono text-[11px] leading-[1.55]">
              {sourceQuery.data.lines.map((lineText, idx) => {
                const lineNo = sourceQuery.data!.startLine + idx;
                const isTarget = lineNo === sourceQuery.data!.symbolLine;
                return (
                  <div
                    key={lineNo}
                    className={cn('flex px-2', isTarget && 'font-medium')}
                    style={isTarget ? { backgroundColor: 'rgba(59, 130, 246, 0.16)' } : undefined}
                  >
                    <span className="w-10 shrink-0 select-none pr-2 text-right text-[10px] text-muted-foreground tabular-nums">{lineNo}</span>
                    <span className="whitespace-pre text-foreground/90">{lineText}</span>
                  </div>
                );
              })}
            </div>
          ) : (
            <p className="p-3.5 text-xs text-muted-foreground">{sourceQuery.data?.message ?? 'Source unavailable for this symbol (it may live in a generated file).'}</p>
          )
        ) : detail ? (
          <div className="space-y-4 p-3">
            {detail.routes.length > 0 && (
              <div>
                <h4 className="mb-1.5 text-[10.5px] font-semibold uppercase tracking-wide text-muted-foreground">Entry routes</h4>
                <div className="space-y-1">
                  {detail.routes.map((r) => (
                    <div key={`${r.method}:${r.pattern}`} className="flex items-center gap-2 rounded bg-secondary/50 px-2 py-1 font-mono text-[10.5px]">
                      <span className="rounded bg-primary/10 px-1 font-semibold text-primary-text">{r.method}</span>
                      <span className="truncate">{r.pattern}</span>
                    </div>
                  ))}
                </div>
              </div>
            )}
            <NeighborList title="Top callers" items={detail.callers} onInspect={onInspectSymbolId} onExpand={(id) => onExpandSymbol(id, 'both')} />
            <NeighborList title="Top callees" items={detail.callees} onInspect={onInspectSymbolId} onExpand={(id) => onExpandSymbol(id, 'both')} />
          </div>
        ) : null}
      </div>
    </aside>
  );
}

function NeighborList({
  title,
  items,
  onInspect,
  onExpand,
}: {
  title: string;
  items: { id: string; name: string; kind: string; file: string; line: number; weight: number }[];
  onInspect: (id: string) => void;
  onExpand: (id: string) => void;
}) {
  if (items.length === 0) return null;
  return (
    <div>
      <h4 className="mb-1.5 text-[10.5px] font-semibold uppercase tracking-wide text-muted-foreground">{title} ({items.length})</h4>
      <div className="space-y-0.5">
        {items.map((it) => (
          <div key={it.id} className="group flex items-center gap-1.5 rounded px-1.5 py-1 hover:bg-secondary/70">
            <span className="h-2 w-2 shrink-0 rounded-full" style={{ backgroundColor: kindStyle(it.kind).hex }} />
            <button
              type="button"
              onClick={() => onInspect(it.id)}
              className="min-w-0 flex-1 truncate text-left font-mono text-[11px] text-foreground hover:underline"
              title={`${it.file}:${it.line} — click to inspect, or use → to open on canvas`}
            >
              {it.name}
            </button>
            <button
              type="button"
              onClick={() => onExpand(it.id)}
              className="rounded px-1 text-[10px] text-muted-foreground hover:bg-accent hover:text-foreground"
              title="Add to canvas and inspect"
            >
              <Crosshair className="h-3 w-3" />
            </button>
          </div>
        ))}
      </div>
    </div>
  );
}
