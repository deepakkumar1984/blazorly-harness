import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ChevronDown,
  ChevronRight,
  FileCode2,
  FilePlus,
  Folder,
  FolderOpen,
  FolderPlus,
  MoreHorizontal,
  Pencil,
  RefreshCw,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { Workspace, WorkspaceFileEntry } from '@/api/types';
import { HoldToDeleteButton } from '@/components/opensource-ui';
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { cn } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';

interface WorkspaceExplorerProps {
  workspace: Workspace | null;
  onFileOpened?: () => void;
}

type CreateKind = 'file' | 'folder';

export function WorkspaceExplorer({ workspace, onFileOpened }: WorkspaceExplorerProps) {
  const queryClient = useQueryClient();
  const activeFile = useWorkspaceStore((s) => s.activeFile);
  const openFileTab = useWorkspaceStore((s) => s.openFileTab);
  const renameFileTab = useWorkspaceStore((s) => s.renameFileTab);
  const closeFileTabByPath = useWorkspaceStore((s) => s.closeFileTabByPath);

  const [expanded, setExpanded] = useState<Set<string>>(() => new Set());
  const [createState, setCreateState] = useState<{ kind: CreateKind; parentDir: string } | null>(null);
  const [createName, setCreateName] = useState('');
  const [renameTarget, setRenameTarget] = useState<WorkspaceFileEntry | null>(null);
  const [renameName, setRenameName] = useState('');
  const [deleteTarget, setDeleteTarget] = useState<WorkspaceFileEntry | null>(null);
  const [busy, setBusy] = useState(false);

  const wsId = workspace?.id ?? '';

  const { data: rootList, isLoading, error, refetch, isFetching } = useQuery({
    queryKey: ['workspace-files', wsId, ''],
    queryFn: () => api.listWorkspaceFiles(wsId, ''),
    enabled: Boolean(wsId),
  });

  if (!workspace) {
    return (
      <div className="flex flex-1 flex-col items-center justify-center px-5 text-center">
        <Folder className="mb-2 h-6 w-6 text-muted-foreground" />
        <p className="text-xs text-muted-foreground">Select or add a workspace to browse files.</p>
      </div>
    );
  }

  const toggleDir = (relPath: string) => {
    setExpanded((prev) => {
      const next = new Set(prev);
      if (next.has(relPath)) next.delete(relPath);
      else next.add(relPath);
      return next;
    });
  };

  const invalidateTree = () => {
    void queryClient.invalidateQueries({ queryKey: ['workspace-files', wsId] });
    void queryClient.invalidateQueries({ queryKey: ['git-status', wsId] });
  };

  const handleOpenFile = (relPath: string) => {
    openFileTab(wsId, relPath);
    onFileOpened?.();
  };

  const handleCreate = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!createState || !createName.trim()) return;
    const raw = createName.trim().replace(/^\/+/, '');
    const fullRel = createState.parentDir ? `${createState.parentDir}/${raw}` : raw;
    setBusy(true);
    try {
      if (createState.kind === 'file') {
        const res = await api.createWorkspaceFile(wsId, fullRel);
        toast.success(`Created ${res.relativePath}`);
        if (createState.parentDir) setExpanded((prev) => new Set(prev).add(createState.parentDir));
        invalidateTree();
        handleOpenFile(res.relativePath);
      } else {
        const res = await api.createWorkspaceDirectory(wsId, fullRel);
        toast.success(`Created folder ${res.relativePath}`);
        setExpanded((prev) => {
          const next = new Set(prev);
          if (createState.parentDir) next.add(createState.parentDir);
          next.add(res.relativePath);
          return next;
        });
        invalidateTree();
      }
      setCreateState(null);
      setCreateName('');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not create item');
    } finally {
      setBusy(false);
    }
  };

  const handleRename = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!renameTarget || !renameName.trim()) return;
    setBusy(true);
    try {
      const res = await api.renameWorkspaceFile(wsId, renameTarget.relativePath, renameName.trim());
      renameFileTab(wsId, res.oldPath, res.newPath);
      invalidateTree();
      toast.success(`Renamed to ${res.newPath}`);
      setRenameTarget(null);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Rename failed');
    } finally {
      setBusy(false);
    }
  };

  const handleDelete = async () => {
    if (!deleteTarget) return;
    setBusy(true);
    try {
      await api.deleteWorkspaceFile(wsId, deleteTarget.relativePath);
      closeFileTabByPath(wsId, deleteTarget.relativePath);
      invalidateTree();
      toast.success(`Deleted ${deleteTarget.name}`);
      setDeleteTarget(null);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Delete failed');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col">
      {/* Toolbar */}
      <div className="flex items-center justify-between gap-1 px-2.5 pb-1.5">
        <span className="truncate text-[0.6875rem] font-medium text-muted-foreground">Files</span>
        <div className="flex items-center gap-0.5">
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label="New file"
            title="New file"
            onClick={() => {
              setCreateName('');
              setCreateState({ kind: 'file', parentDir: '' });
            }}
          >
            <FilePlus className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label="New folder"
            title="New folder"
            onClick={() => {
              setCreateName('');
              setCreateState({ kind: 'folder', parentDir: '' });
            }}
          >
            <FolderPlus className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            aria-label="Refresh files"
            title="Refresh files"
            onClick={() => void refetch()}
          >
            <RefreshCw className={cn('h-3.5 w-3.5 text-muted-foreground', isFetching && 'animate-spin')} />
          </Button>
        </div>
      </div>

      {/* Tree */}
      <div className="min-h-0 flex-1 overflow-y-auto px-1.5 pb-2" role="tree" aria-label="Workspace files">
        {isLoading && (
          <div className="space-y-1.5 px-2 py-1">
            <Skeleton className="h-6 w-4/5" />
            <Skeleton className="h-6 w-3/4" />
            <Skeleton className="h-6 w-5/6" />
          </div>
        )}
        {error && (
          <div className="px-2.5 py-3 text-xs text-destructive-text">
            {error instanceof Error ? error.message : 'Could not load folder.'}
          </div>
        )}
        {!isLoading && !error && (rootList?.entries.length ?? 0) === 0 && (
          <p className="px-3 py-6 text-center text-xs text-muted-foreground">Empty workspace folder.</p>
        )}
        {(rootList?.entries ?? []).map((entry) => (
          <TreeNode
            key={entry.relativePath}
            wsId={wsId}
            entry={entry}
            depth={0}
            expanded={expanded}
            activePath={activeFile?.workspaceId === wsId ? activeFile.path : null}
            onToggleDir={toggleDir}
            onOpenFile={handleOpenFile}
            onNewInDir={(dir, kind) => {
              setCreateName('');
              setCreateState({ kind, parentDir: dir });
            }}
            onRename={(e) => {
              setRenameTarget(e);
              setRenameName(e.name);
            }}
            onDelete={setDeleteTarget}
          />
        ))}
      </div>

      {/* New file / folder modal */}
      <Dialog open={Boolean(createState)} onOpenChange={(o) => !o && setCreateState(null)}>
        <DialogContent className="max-w-sm">
          <DialogHeader>
            <DialogTitle>{createState?.kind === 'file' ? 'New file' : 'New folder'}</DialogTitle>
            {createState?.parentDir && (
              <DialogDescription className="font-mono text-xs">Inside {createState.parentDir}/</DialogDescription>
            )}
          </DialogHeader>
          <form onSubmit={handleCreate} className="space-y-4">
            <Input
              value={createName}
              onChange={(e) => setCreateName(e.target.value)}
              placeholder={createState?.kind === 'file' ? 'path/to/file.ts' : 'folder-name'}
              className="font-mono text-xs"
              autoFocus
            />
            <DialogFooter>
              <Button variant="outline" onClick={() => setCreateState(null)} disabled={busy}>
                Cancel
              </Button>
              <Button type="submit" disabled={busy || !createName.trim()}>
                {busy ? 'Creating…' : 'Create'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* Rename modal */}
      <Dialog open={Boolean(renameTarget)} onOpenChange={(o) => !o && setRenameTarget(null)}>
        <DialogContent className="max-w-sm">
          <DialogHeader>
            <DialogTitle>Rename {renameTarget?.isDirectory ? 'folder' : 'file'}</DialogTitle>
            <DialogDescription className="font-mono text-xs">{renameTarget?.relativePath}</DialogDescription>
          </DialogHeader>
          <form onSubmit={handleRename} className="space-y-4">
            <Input
              value={renameName}
              onChange={(e) => setRenameName(e.target.value)}
              className="font-mono text-xs"
              autoFocus
            />
            <DialogFooter>
              <Button variant="outline" onClick={() => setRenameTarget(null)} disabled={busy}>
                Cancel
              </Button>
              <Button type="submit" disabled={busy || !renameName.trim() || renameName.trim() === renameTarget?.name}>
                {busy ? 'Renaming…' : 'Rename'}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* Delete confirm */}
      <AlertDialog open={Boolean(deleteTarget)} onOpenChange={(o) => !o && setDeleteTarget(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete “{deleteTarget?.name}”?</AlertDialogTitle>
            <AlertDialogDescription>
              This permanently removes <code className="font-mono text-xs">{deleteTarget?.relativePath}</code>
              {deleteTarget?.isDirectory ? ' and everything inside it' : ''} from disk.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={busy}>Cancel</AlertDialogCancel>
            <HoldToDeleteButton
              key={deleteTarget?.relativePath ?? 'none'}
              size="sm"
              holdMs={700}
              label={busy ? 'Deleting…' : 'Hold to delete'}
              doneLabel="Deleting…"
              disabled={busy}
              onHoldComplete={() => void handleDelete()}
            />
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}

function TreeNode({
  wsId,
  entry,
  depth,
  expanded,
  activePath,
  onToggleDir,
  onOpenFile,
  onNewInDir,
  onRename,
  onDelete,
}: {
  wsId: string;
  entry: WorkspaceFileEntry;
  depth: number;
  expanded: Set<string>;
  activePath: string | null;
  onToggleDir: (path: string) => void;
  onOpenFile: (path: string) => void;
  onNewInDir: (dir: string, kind: CreateKind) => void;
  onRename: (entry: WorkspaceFileEntry) => void;
  onDelete: (entry: WorkspaceFileEntry) => void;
}) {
  const isOpen = entry.isDirectory && expanded.has(entry.relativePath);
  const isActive = !entry.isDirectory && activePath === entry.relativePath;

  const { data: children, isLoading } = useQuery({
    queryKey: ['workspace-files', wsId, entry.relativePath],
    queryFn: () => api.listWorkspaceFiles(wsId, entry.relativePath),
    enabled: isOpen,
  });

  return (
    <div role="treeitem" aria-expanded={entry.isDirectory ? isOpen : undefined} aria-selected={isActive}>
      <div
        className={cn(
          'group flex items-center gap-1 rounded-md pr-1 text-xs transition-colors',
          isActive
            ? 'border border-neutral-200 bg-white font-medium text-neutral-900'
            : 'text-foreground/85 hover:bg-accent/70 hover:text-foreground',
        )}
        style={{ paddingLeft: 6 + depth * 12 }}
      >
        <button
          type="button"
          onClick={() => (entry.isDirectory ? onToggleDir(entry.relativePath) : onOpenFile(entry.relativePath))}
          className="flex min-w-0 flex-1 items-center gap-1.5 py-1.5 text-left cursor-pointer"
        >
          {entry.isDirectory ? (
            <>
              {isOpen ? (
                <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
              ) : (
                <ChevronRight className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
              )}
              {isOpen ? (
                <FolderOpen className="h-3.5 w-3.5 shrink-0 text-primary-text" />
              ) : (
                <Folder className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
              )}
            </>
          ) : (
            <>
              <span className="w-3.5 shrink-0" />
              <FileCode2 className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
            </>
          )}
          <span className="truncate">{entry.name}</span>
        </button>

        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <button
              type="button"
              aria-label={`Actions for ${entry.name}`}
              className="flex h-6 w-6 shrink-0 items-center justify-center rounded text-muted-foreground opacity-0 transition-opacity hover:bg-muted hover:text-foreground group-hover:opacity-100 focus:opacity-100 cursor-pointer"
            >
              <MoreHorizontal className="h-3.5 w-3.5" />
            </button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end">
            {entry.isDirectory && (
              <>
                <DropdownMenuItem onSelect={() => onNewInDir(entry.relativePath, 'file')}>
                  <FilePlus className="h-3.5 w-3.5 text-muted-foreground" />
                  <span>New file here</span>
                </DropdownMenuItem>
                <DropdownMenuItem onSelect={() => onNewInDir(entry.relativePath, 'folder')}>
                  <FolderPlus className="h-3.5 w-3.5 text-muted-foreground" />
                  <span>New folder here</span>
                </DropdownMenuItem>
                <DropdownMenuSeparator />
              </>
            )}
            <DropdownMenuItem onSelect={() => onRename(entry)}>
              <Pencil className="h-3.5 w-3.5 text-muted-foreground" />
              <span>Rename</span>
            </DropdownMenuItem>
            <DropdownMenuItem destructive onSelect={() => onDelete(entry)}>
              <Trash2 className="h-3.5 w-3.5" />
              <span>Delete</span>
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </div>

      {isOpen && (
        <div role="group">
          {isLoading && (
            <div className="py-1 text-[0.6875rem] text-muted-foreground" style={{ paddingLeft: 26 + depth * 12 }}>
              Loading…
            </div>
          )}
          {(children?.entries ?? []).map((child) => (
            <TreeNode
              key={child.relativePath}
              wsId={wsId}
              entry={child}
              depth={depth + 1}
              expanded={expanded}
              activePath={activePath}
              onToggleDir={onToggleDir}
              onOpenFile={onOpenFile}
              onNewInDir={onNewInDir}
              onRename={onRename}
              onDelete={onDelete}
            />
          ))}
        </div>
      )}
    </div>
  );
}
