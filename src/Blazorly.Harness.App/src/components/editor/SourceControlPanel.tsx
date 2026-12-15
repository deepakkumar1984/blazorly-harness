import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowDown,
  ArrowUp,
  ArrowUpDown,
  Check,
  FileCode2,
  GitBranch,
  Minus,
  Plus,
  RefreshCw,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { GitChange, Workspace } from '@/api/types';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';

interface SourceControlPanelProps {
  workspace: Workspace | null;
  onSelectChange?: () => void;
}

export function SourceControlPanel({ workspace, onSelectChange }: SourceControlPanelProps) {
  const queryClient = useQueryClient();
  const activeGitDiff = useWorkspaceStore((s) => s.activeGitDiff);
  const openGitDiff = useWorkspaceStore((s) => s.openGitDiff);
  const openFileTab = useWorkspaceStore((s) => s.openFileTab);

  const [commitMessage, setCommitMessage] = useState('');
  const [busyAction, setBusyAction] = useState<string | null>(null);

  const wsId = workspace?.id ?? '';

  const { data: status, isLoading, error, refetch, isFetching } = useQuery({
    queryKey: ['git-status', wsId],
    queryFn: () => api.getGitStatus(wsId),
    enabled: Boolean(wsId),
    refetchInterval: 6000,
  });

  if (!workspace) {
    return (
      <div className="flex flex-1 flex-col items-center justify-center px-5 text-center">
        <GitBranch className="mb-2 h-6 w-6 text-muted-foreground" />
        <p className="text-xs text-muted-foreground">Select a workspace to inspect Git changes.</p>
      </div>
    );
  }

  const refreshGit = () => {
    void queryClient.invalidateQueries({ queryKey: ['git-status', wsId] });
    void queryClient.invalidateQueries({ queryKey: ['git-diff', wsId] });
  };

  const runAction = async (label: string, fn: () => Promise<string | void>) => {
    setBusyAction(label);
    try {
      const msg = await fn();
      refreshGit();
      if (msg) toast.success(msg);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `${label} failed`);
    } finally {
      setBusyAction(null);
    }
  };

  const handleCommit = () => {
    if (!commitMessage.trim()) return;
    void runAction('Commit', async () => {
      const res = await api.gitCommit(wsId, commitMessage.trim());
      setCommitMessage('');
      return res.summary || 'Committed changes';
    });
  };

  const openDiff = (path: string, staged: boolean, untracked: boolean) => {
    openGitDiff({ workspaceId: wsId, path, staged, untracked });
    onSelectChange?.();
  };

  if (isLoading) {
    return (
      <div className="space-y-2 p-3">
        <Skeleton className="h-7 w-full" />
        <Skeleton className="h-16 w-full" />
        <Skeleton className="h-6 w-3/4" />
      </div>
    );
  }

  if (error) {
    return (
      <div className="p-3 text-xs text-destructive-text">
        {error instanceof Error ? error.message : 'Unable to read Git status.'}
      </div>
    );
  }

  if (!status?.isRepository) {
    return (
      <div className="flex flex-1 flex-col items-center justify-center px-5 text-center">
        <GitBranch className="mb-2 h-6 w-6 text-muted-foreground" />
        <p className="text-xs font-medium text-foreground">Not a Git repository</p>
        <p className="mt-1 text-xs text-muted-foreground">
          Initialize Git in this folder to stage, diff, commit, and sync changes here.
        </p>
      </div>
    );
  }

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      {/* Branch + remote sync bar */}
      <div className="flex items-center justify-between gap-1 px-2.5 pb-2">
        <div className="flex min-w-0 items-center gap-1.5">
          <GitBranch className="h-3.5 w-3.5 shrink-0 text-primary-text" />
          <span className="truncate font-mono text-xs font-medium text-foreground">{status.branch || 'HEAD'}</span>
          {(status.ahead > 0 || status.behind > 0) && (
            <span className="shrink-0 font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
              {status.ahead > 0 ? `↑${status.ahead}` : ''}
              {status.behind > 0 ? ` ↓${status.behind}` : ''}
            </span>
          )}
        </div>

        <div className="flex shrink-0 items-center gap-0.5">
          <Button
            size="icon-sm"
            variant="ghost"
            disabled={busyAction !== null}
            aria-label="Pull"
            title="Pull (--ff-only)"
            onClick={() => void runAction('Pull', async () => (await api.gitPull(wsId)).summary)}
          >
            <ArrowDown className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            disabled={busyAction !== null}
            aria-label="Push"
            title="Push"
            onClick={() => void runAction('Push', async () => (await api.gitPush(wsId)).summary)}
          >
            <ArrowUp className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            disabled={busyAction !== null}
            aria-label="Sync"
            title="Sync (pull then push)"
            onClick={() => void runAction('Sync', async () => (await api.gitSync(wsId)).summary)}
          >
            <ArrowUpDown className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label="Refresh Git status"
            title="Refresh"
            onClick={() => void refetch()}
          >
            <RefreshCw className={cn('h-3.5 w-3.5 text-muted-foreground', isFetching && 'animate-spin')} />
          </Button>
        </div>
      </div>

      {/* Commit box */}
      <div className="space-y-1.5 border-b border-border px-2.5 pb-2.5">
        <Textarea
          rows={2}
          value={commitMessage}
          onChange={(e) => setCommitMessage(e.target.value)}
          onKeyDown={(e) => {
            if ((e.metaKey || e.ctrlKey) && e.key === 'Enter' && commitMessage.trim() && status.staged.length > 0) {
              e.preventDefault();
              handleCommit();
            }
          }}
          placeholder="Commit message (⌘Enter)…"
          className="min-h-[54px] resize-none text-xs"
        />
        <Button
          size="xs"
          className="w-full"
          disabled={busyAction !== null || !commitMessage.trim() || status.staged.length === 0}
          onClick={handleCommit}
        >
          <Check className="h-3.5 w-3.5" />
          {busyAction === 'Commit'
            ? 'Committing…'
            : `Commit${status.staged.length > 0 ? ` (${status.staged.length} staged)` : ''}`}
        </Button>
      </div>

      {/* Change lists */}
      <div className="min-h-0 flex-1 space-y-3 overflow-y-auto px-2 py-2.5">
        {status.total === 0 ? (
          <p className="py-6 text-center text-xs text-muted-foreground">Working tree clean.</p>
        ) : (
          <>
            {status.staged.length > 0 && (
              <ChangeGroup
                title="Staged"
                badgeVariant="success"
                items={status.staged}
                activePath={activeGitDiff?.workspaceId === wsId && activeGitDiff.staged ? activeGitDiff.path : null}
                onClickItem={(p) => openDiff(p, true, false)}
                onOpenFile={(p) => {
                  openFileTab(wsId, p);
                  onSelectChange?.();
                }}
                groupActionLabel="Unstage all"
                onGroupAction={() => void runAction('Unstage all', async () => { await api.gitUnstage(wsId, undefined, true); })}
                itemActionTitle="Unstage file"
                itemActionIcon="minus"
                onItemAction={(p) => void runAction('Unstage', async () => { await api.gitUnstage(wsId, [p]); })}
              />
            )}

            {status.unstaged.length > 0 && (
              <ChangeGroup
                title="Modified"
                badgeVariant="warning"
                items={status.unstaged}
                activePath={
                  activeGitDiff?.workspaceId === wsId && !activeGitDiff.staged && !activeGitDiff.untracked
                    ? activeGitDiff.path
                    : null
                }
                onClickItem={(p) => openDiff(p, false, false)}
                onOpenFile={(p) => {
                  openFileTab(wsId, p);
                  onSelectChange?.();
                }}
                groupActionLabel="Stage all"
                onGroupAction={() => void runAction('Stage all', async () => { await api.gitStage(wsId, undefined, true); })}
                itemActionTitle="Stage file"
                itemActionIcon="plus"
                onItemAction={(p) => void runAction('Stage', async () => { await api.gitStage(wsId, [p]); })}
              />
            )}

            {status.untracked.length > 0 && (
              <ChangeGroup
                title="Untracked"
                badgeVariant="secondary"
                items={status.untracked}
                activePath={activeGitDiff?.workspaceId === wsId && activeGitDiff.untracked ? activeGitDiff.path : null}
                onClickItem={(p) => openDiff(p, false, true)}
                onOpenFile={(p) => {
                  openFileTab(wsId, p);
                  onSelectChange?.();
                }}
                groupActionLabel="Stage all"
                onGroupAction={() =>
                  void runAction('Stage untracked', async () => {
                    await api.gitStage(wsId, status.untracked.map((u) => u.path));
                  })
                }
                itemActionTitle="Stage file"
                itemActionIcon="plus"
                onItemAction={(p) => void runAction('Stage', async () => { await api.gitStage(wsId, [p]); })}
              />
            )}
          </>
        )}
      </div>
    </div>
  );
}

function ChangeGroup({
  title,
  badgeVariant,
  items,
  activePath,
  onClickItem,
  onOpenFile,
  groupActionLabel,
  onGroupAction,
  itemActionTitle,
  itemActionIcon,
  onItemAction,
}: {
  title: string;
  badgeVariant: 'success' | 'warning' | 'secondary';
  items: GitChange[];
  activePath: string | null;
  onClickItem: (path: string) => void;
  onOpenFile: (path: string) => void;
  groupActionLabel: string;
  onGroupAction: () => void;
  itemActionTitle: string;
  itemActionIcon: 'plus' | 'minus';
  onItemAction: (path: string) => void;
}) {
  return (
    <div className="space-y-1">
      <div className="flex items-center justify-between px-1">
        <div className="flex items-center gap-1.5">
          <span className="text-[0.6875rem] font-semibold text-muted-foreground">{title}</span>
          <Badge variant={badgeVariant} className="h-4 px-1.5 text-[0.625rem] tabular-nums">
            {items.length}
          </Badge>
        </div>
        <button
          type="button"
          onClick={onGroupAction}
          className="text-[0.6875rem] text-muted-foreground hover:text-foreground cursor-pointer"
        >
          {groupActionLabel}
        </button>
      </div>

      <div className="space-y-0.5">
        {items.map((item) => {
          const isActive = activePath === item.path;
          return (
            <div
              key={item.path}
              className={cn(
                'group flex items-center gap-1 rounded-md px-2 py-1 text-xs transition-colors',
                isActive
                  ? 'border border-neutral-200 bg-white font-medium text-neutral-900'
                  : 'text-foreground/85 hover:bg-accent/70 hover:text-foreground',
              )}
            >
              <button
                type="button"
                onClick={() => onClickItem(item.path)}
                title={`View diff for ${item.display}`}
                className="min-w-0 flex-1 truncate text-left font-mono text-[0.6875rem] cursor-pointer"
              >
                {item.display}
              </button>

              <div className="flex shrink-0 items-center opacity-0 transition-opacity group-hover:opacity-100 focus-within:opacity-100">
                <button
                  type="button"
                  title="Open in editor"
                  aria-label={`Open ${item.path} in editor`}
                  onClick={() => onOpenFile(item.path)}
                  className="flex h-5 w-5 items-center justify-center rounded text-muted-foreground hover:bg-muted hover:text-foreground cursor-pointer"
                >
                  <FileCode2 className="h-3 w-3" />
                </button>
                <button
                  type="button"
                  title={itemActionTitle}
                  aria-label={`${itemActionTitle} ${item.path}`}
                  onClick={() => onItemAction(item.path)}
                  className="flex h-5 w-5 items-center justify-center rounded text-muted-foreground hover:bg-muted hover:text-foreground cursor-pointer"
                >
                  {itemActionIcon === 'plus' ? <Plus className="h-3 w-3" /> : <Minus className="h-3 w-3" />}
                </button>
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
