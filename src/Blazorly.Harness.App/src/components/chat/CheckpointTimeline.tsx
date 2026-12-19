import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Camera, ChevronDown, GitFork, History, RotateCcw } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { CheckpointPreview, CheckpointSummary } from '@/api/types';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';

const KIND_LABEL: Record<string, string> = {
  'before-turn': 'before turn',
  'after-turn': 'after turn',
  manual: 'manual',
  'pre-restore': 'safety',
};

export function CheckpointTimeline({ sessionId, running }: { sessionId: string; running: boolean }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [expanded, setExpanded] = useState<string | null>(null);
  const [previews, setPreviews] = useState<Record<string, CheckpointPreview>>({});
  const [loadingId, setLoadingId] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);

  const { data, isLoading, refetch } = useQuery({
    queryKey: ['session', sessionId, 'checkpoints'],
    queryFn: () => api.listCheckpoints(sessionId),
    enabled: sessionId.length > 0,
    refetchInterval: running ? 4000 : false,
  });
  const checkpoints = data?.checkpoints ?? [];

  const refresh = () => {
    void refetch();
    void queryClient.invalidateQueries({ queryKey: ['session', sessionId] });
  };

  const togglePreview = async (checkpoint: CheckpointSummary) => {
    if (expanded === checkpoint.id) {
      setExpanded(null);
      return;
    }
    setExpanded(checkpoint.id);
    if (previews[checkpoint.id]) return;
    setLoadingId(checkpoint.id);
    try {
      const preview = await api.previewCheckpoint(sessionId, checkpoint.id);
      setPreviews((current) => ({ ...current, [checkpoint.id]: preview }));
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not compare this checkpoint');
      setExpanded(null);
    } finally {
      setLoadingId(null);
    }
  };

  const handleCreate = async () => {
    if (creating) return;
    setCreating(true);
    try {
      const result = await api.createCheckpoint(sessionId);
      toast.success(result.checkpoint ? 'Workspace checkpoint saved' : 'Workspace is not available to snapshot');
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not create checkpoint');
    } finally {
      setCreating(false);
    }
  };

  const handleRestore = async (checkpoint: CheckpointSummary) => {
    const preview = await api.previewCheckpoint(sessionId, checkpoint.id).catch(() => null);
    if (!preview) return;
    const removed = preview.removed.length;
    const modified = preview.modified.length;
    const added = preview.added.length;
    const ok = window.confirm(
      `Restore the workspace to “${checkpoint.label}”?\n\n`
        + `${modified} file${modified === 1 ? '' : 's'} will be overwritten, ${removed} deleted, and ${added} added back.\n\n`
        + 'A safety checkpoint of the current workspace is created first. Chat history is not changed.',
    );
    if (!ok) return;
    setLoadingId(checkpoint.id);
    try {
      const result = await api.restoreCheckpoint(sessionId, checkpoint.id);
      toast.success(`Workspace restored. Safety checkpoint: ${result.safetyCheckpointId.slice(0, 12)}`);
      setPreviews({});
      setExpanded(null);
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not restore checkpoint');
    } finally {
      setLoadingId(null);
    }
  };

  const handleFork = async (checkpoint: CheckpointSummary) => {
    setLoadingId(checkpoint.id);
    try {
      const child = await api.forkCheckpoint(sessionId, checkpoint.id);
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      toast.success('Forked chat from this checkpoint');
      navigate(`/session/${child.id}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not fork the chat');
    } finally {
      setLoadingId(null);
    }
  };

  return (
    <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2">
            <History className="h-4 w-4 text-neutral-600" />
            <h3 className="text-sm font-semibold text-neutral-900">Workspace history</h3>
          </div>
          <p className="mt-1 max-w-2xl text-xs leading-relaxed text-neutral-500">
            Full-workspace snapshots at turn boundaries — not just Git. Roll the files back or fork the chat from a checkpoint. Restoring always creates a safety checkpoint first.
          </p>
        </div>
        <Button size="sm" variant="outline" disabled={creating} onClick={() => void handleCreate()}>
          <Camera className="h-3.5 w-3.5" /> {creating ? 'Saving…' : 'Save checkpoint'}
        </Button>
      </div>

      {isLoading && checkpoints.length === 0 ? (
        <p className="mt-4 text-xs text-neutral-500">Loading workspace history…</p>
      ) : checkpoints.length === 0 ? (
        <div className="mt-4 rounded-xl border border-dashed border-neutral-300 p-4 text-xs text-neutral-500">
          No checkpoints yet. They are created automatically before and after agent turns.
        </div>
      ) : (
        <div className="mt-4 space-y-1.5">
          {checkpoints.map((checkpoint) => {
            const open = expanded === checkpoint.id;
            const preview = previews[checkpoint.id];
            const busy = loadingId === checkpoint.id;
            return (
              <div key={checkpoint.id} className="rounded-xl border border-neutral-200 bg-neutral-50/50">
                <div className="flex flex-wrap items-center gap-2 px-3 py-2">
                  <button
                    type="button"
                    className="flex min-w-0 flex-1 items-center gap-2 text-left"
                    onClick={() => void togglePreview(checkpoint)}
                    aria-expanded={open}
                  >
                    <ChevronDown className={cn('h-3.5 w-3.5 shrink-0 text-neutral-400 transition-transform', !open && '-rotate-90')} />
                    <span className="min-w-0 truncate text-xs font-medium text-neutral-900">{checkpoint.label}</span>
                    <span className="shrink-0 rounded-full border border-neutral-200 bg-white px-1.5 py-0.5 text-[0.625rem] text-neutral-500">
                      {KIND_LABEL[checkpoint.kind] ?? checkpoint.kind}
                    </span>
                    {checkpoint.kind === 'pre-restore' && <span className="shrink-0 text-[0.625rem] text-amber-600">undo this restore</span>}
                  </button>
                  <span className="shrink-0 text-[0.625rem] text-neutral-400">
                    {checkpoint.fileCount} files · {formatBytes(checkpoint.totalBytes)} · {new Date(checkpoint.createdAt).toLocaleTimeString()}
                  </span>
                  <div className="flex shrink-0 gap-1">
                    <Button size="icon-sm" variant="ghost" title="Restore workspace to this checkpoint" disabled={busy} onClick={() => void handleRestore(checkpoint)}>
                      <RotateCcw className="h-3.5 w-3.5" />
                    </Button>
                    <Button size="icon-sm" variant="ghost" title={checkpoint.canFork ? 'Fork chat from this checkpoint' : 'Checkpoint belongs to another chat or is before a completed turn'} disabled={busy || !checkpoint.canFork} onClick={() => void handleFork(checkpoint)}>
                      <GitFork className="h-3.5 w-3.5" />
                    </Button>
                  </div>
                </div>
                {open && (
                  <div className="border-t border-neutral-200 px-3 py-2.5 text-xs">
                    {!preview ? (
                      <span className="text-neutral-500">Comparing with the current workspace…</span>
                    ) : (
                      <div className="grid gap-2 sm:grid-cols-3">
                        <DeltaColumn title="Added since" count={preview.added.length} items={preview.added.map((e) => e.path)} tone="emerald" />
                        <DeltaColumn title="Changed since" count={preview.modified.length} items={preview.modified.map((e) => e.path)} tone="amber" />
                        <DeltaColumn title="Deleted since" count={preview.removed.length} items={preview.removed.map((e) => e.path)} tone="rose" />
                      </div>
                    )}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </section>
  );
}

function DeltaColumn({ title, count, items, tone }: { title: string; count: number; items: string[]; tone: 'emerald' | 'amber' | 'rose' }) {
  return (
    <div>
      <p className="font-semibold text-neutral-700">{title} <span className="font-normal text-neutral-400">{count}</span></p>
      {count === 0 ? (
        <p className="mt-0.5 text-neutral-400">None</p>
      ) : (
        <ul className="mt-0.5 space-y-0.5">
          {items.slice(0, 8).map((path) => (
            <li key={path} className={cn('truncate font-mono text-[0.625rem]', tone === 'emerald' ? 'text-emerald-700' : tone === 'amber' ? 'text-amber-700' : 'text-rose-700')} title={path}>
              {path}
            </li>
          ))}
          {items.length > 8 && <li className="text-[0.625rem] text-neutral-400">+{items.length - 8} more</li>}
        </ul>
      )}
    </div>
  );
}

function formatBytes(bytes: number) {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}
