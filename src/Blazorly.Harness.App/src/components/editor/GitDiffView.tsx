import { useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { FileCode2, Minus, Plus, RefreshCw, WrapText, X } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { cn } from '@/lib/utils';
import { useWorkspaceStore, type ActiveGitDiff } from '@/stores/workspace';

interface DiffLine {
  kind: 'meta' | 'hunk' | 'add' | 'del' | 'context';
  oldNum: number | null;
  newNum: number | null;
  text: string;
}

function parseUnifiedDiff(raw: string): DiffLine[] {
  const result: DiffLine[] = [];
  let oldLine = 0;
  let newLine = 0;

  for (const line of raw.split('\n')) {
    if (line.startsWith('@@')) {
      const m = /^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@/.exec(line);
      if (m) {
        oldLine = Number(m[1]);
        newLine = Number(m[2]);
      }
      result.push({ kind: 'hunk', oldNum: null, newNum: null, text: line });
    } else if (
      line.startsWith('diff --git ') ||
      line.startsWith('index ') ||
      line.startsWith('--- ') ||
      line.startsWith('+++ ') ||
      line.startsWith('new file mode') ||
      line.startsWith('deleted file mode')
    ) {
      result.push({ kind: 'meta', oldNum: null, newNum: null, text: line });
    } else if (line.startsWith('+')) {
      result.push({ kind: 'add', oldNum: null, newNum: newLine++, text: line.slice(1) });
    } else if (line.startsWith('-')) {
      result.push({ kind: 'del', oldNum: oldLine++, newNum: null, text: line.slice(1) });
    } else if (line.startsWith(' ') || line.length > 0) {
      const content = line.startsWith(' ') ? line.slice(1) : line;
      result.push({ kind: 'context', oldNum: oldLine > 0 ? oldLine++ : null, newNum: newLine > 0 ? newLine++ : null, text: content });
    }
  }
  return result;
}

export function GitDiffView({ diff }: { diff: ActiveGitDiff }) {
  const queryClient = useQueryClient();
  const openFileTab = useWorkspaceStore((s) => s.openFileTab);
  const closeGitDiff = useWorkspaceStore((s) => s.closeGitDiff);
  const openGitDiff = useWorkspaceStore((s) => s.openGitDiff);

  const [wrap, setWrap] = useState(false);
  const [busy, setBusy] = useState(false);

  const { data, isLoading, error, refetch, isFetching } = useQuery({
    queryKey: ['git-diff', diff.workspaceId, diff.path, diff.staged, diff.untracked],
    queryFn: () =>
      api.getGitDiff(diff.workspaceId, diff.path, {
        staged: diff.staged,
        untracked: diff.untracked,
      }),
  });

  const lines = useMemo(() => (data?.diff ? parseUnifiedDiff(data.diff) : []), [data?.diff]);

  const handleToggleStage = async () => {
    setBusy(true);
    try {
      if (diff.staged) {
        await api.gitUnstage(diff.workspaceId, [diff.path]);
        toast.success(`Unstaged ${diff.path}`);
        openGitDiff({ workspaceId: diff.workspaceId, path: diff.path, staged: false, untracked: false });
      } else {
        await api.gitStage(diff.workspaceId, [diff.path]);
        toast.success(`Staged ${diff.path}`);
        openGitDiff({ workspaceId: diff.workspaceId, path: diff.path, staged: true, untracked: false });
      }
      await queryClient.invalidateQueries({ queryKey: ['git-status', diff.workspaceId] });
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Git action failed');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden bg-background">
      {/* Diff header */}
      <div className="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-border bg-sidebar/50 px-3">
        <div className="flex min-w-0 items-center gap-2">
          <code className="truncate font-mono text-xs font-medium text-foreground">{diff.path}</code>
          <Badge variant={diff.staged ? 'success' : diff.untracked ? 'secondary' : 'warning'}>
            {diff.staged ? 'Staged' : diff.untracked ? 'Untracked' : 'Modified'}
          </Badge>
          {data?.truncated && <Badge variant="outline">Truncated at 512 KB</Badge>}
        </div>

        <div className="flex shrink-0 items-center gap-1">
          <Button size="xs" variant="outline" disabled={busy} onClick={() => void handleToggleStage()}>
            {diff.staged ? <Minus className="h-3.5 w-3.5" /> : <Plus className="h-3.5 w-3.5" />}
            {diff.staged ? 'Unstage' : 'Stage'}
          </Button>
          <Button size="xs" variant="outline" onClick={() => openFileTab(diff.workspaceId, diff.path)}>
            <FileCode2 className="h-3.5 w-3.5" />
            Edit file
          </Button>
          <Button
            size="icon-sm"
            variant={wrap ? 'secondary' : 'ghost'}
            aria-label="Toggle word wrap"
            title="Toggle word wrap"
            onClick={() => setWrap((v) => !v)}
          >
            <WrapText className="h-3.5 w-3.5" />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label="Refresh diff"
            onClick={() => void refetch()}
          >
            <RefreshCw className={cn('h-3.5 w-3.5 text-muted-foreground', isFetching && 'animate-spin')} />
          </Button>
          <Button size="icon-sm" variant="ghost" aria-label="Close diff" onClick={closeGitDiff}>
            <X className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
        </div>
      </div>

      {/* Diff body */}
      <div className="min-h-0 flex-1 overflow-auto font-mono text-xs leading-5">
        {isLoading && (
          <div className="space-y-2 p-4">
            <Skeleton className="h-5 w-1/2" />
            <Skeleton className="h-5 w-full" />
            <Skeleton className="h-5 w-4/5" />
          </div>
        )}

        {error && (
          <div className="p-4 text-sm text-destructive-text">
            {error instanceof Error ? error.message : 'Unable to load diff.'}
          </div>
        )}

        {!isLoading && !error && data?.binary && (
          <div className="p-8 text-center text-sm text-muted-foreground">Binary file — diff preview unavailable.</div>
        )}

        {!isLoading && !error && data && !data.binary && lines.length === 0 && (
          <div className="p-8 text-center text-sm text-muted-foreground">No textual changes to display.</div>
        )}

        {!isLoading && !error && lines.length > 0 && (
          <table className="w-full border-collapse">
            <tbody>
              {lines.map((line, idx) => (
                <tr
                  key={idx}
                  className={cn(
                    line.kind === 'add' && 'bg-[var(--success-soft)] text-foreground',
                    line.kind === 'del' && 'bg-destructive/12 text-foreground',
                    line.kind === 'hunk' && 'bg-primary/[0.09] font-medium text-primary-text',
                    line.kind === 'meta' && 'bg-muted/40 text-muted-foreground',
                  )}
                >
                  <td className="w-11 select-none border-r border-border/60 px-2 text-right tabular-nums text-[0.6875rem] text-muted-foreground">
                    {line.oldNum ?? ''}
                  </td>
                  <td className="w-11 select-none border-r border-border/60 px-2 text-right tabular-nums text-[0.6875rem] text-muted-foreground">
                    {line.newNum ?? ''}
                  </td>
                  <td className="w-5 select-none px-1 text-center font-semibold">
                    {line.kind === 'add' ? (
                      <span className="text-success">+</span>
                    ) : line.kind === 'del' ? (
                      <span className="text-destructive-text">−</span>
                    ) : (
                      ''
                    )}
                  </td>
                  <td className={cn('pr-4', wrap ? 'whitespace-pre-wrap break-all' : 'whitespace-pre')}>
                    {line.text}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </div>
  );
}
