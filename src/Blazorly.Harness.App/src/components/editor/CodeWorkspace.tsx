import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { indentWithTab } from '@codemirror/commands';
import { EditorState } from '@codemirror/state';
import { EditorView, keymap } from '@codemirror/view';
import { basicSetup } from 'codemirror';
import { AlertTriangle, Code2, FolderOpen, RefreshCw, Save } from 'lucide-react';
import { toast } from 'sonner';
import { api, ApiError } from '@/api/client';
import { ThreeDButton } from '@/components/opensource-ui';
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { Badge } from '@/components/ui/badge';
import { Button, buttonVariants } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { formatFileSize } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';
import { harnessEditorTheme, harnessSyntaxHighlighting, languageForPath } from './codemirrorTheme';
import { GitDiffView } from './GitDiffView';

export function CodeWorkspace() {
  const queryClient = useQueryClient();
  const activeFile = useWorkspaceStore((s) => s.activeFile);
  const activeGitDiff = useWorkspaceStore((s) => s.activeGitDiff);
  const setFileTabDirty = useWorkspaceStore((s) => s.setFileTabDirty);
  const setSidebarSection = useWorkspaceStore((s) => s.setSidebarSection);
  const setSidebarOpen = useWorkspaceStore((s) => s.setSidebarOpen);

  if (activeGitDiff) {
    return <GitDiffView diff={activeGitDiff} />;
  }

  if (!activeFile) {
    return (
      <div className="flex flex-1 flex-col items-center justify-center p-8 text-center">
        <Code2 className="mb-3 h-8 w-8 text-muted-foreground" />
        <h2 className="text-base font-semibold text-foreground">Workspace editor</h2>
        <p className="mt-1 max-w-sm text-sm text-muted-foreground">
          Choose a file from the Files tab to edit with syntax highlighting, search, and conflict protection.
        </p>
        <Button
          size="sm"
          variant="outline"
          className="mt-4"
          onClick={() => {
            setSidebarOpen(true);
            setSidebarSection('files');
          }}
        >
          <FolderOpen className="h-4 w-4" />
          Browse workspace files
        </Button>
        <p className="mt-3 text-xs text-muted-foreground">⌘S / Ctrl+S to save · ⌘F to find</p>
      </div>
    );
  }

  return (
    <FileEditorSurface
      key={`${activeFile.workspaceId}:${activeFile.path}`}
      workspaceId={activeFile.workspaceId}
      relativePath={activeFile.path}
      onDirtyChange={(dirty) => setFileTabDirty(activeFile.workspaceId, activeFile.path, dirty)}
      onSaved={() => {
        void queryClient.invalidateQueries({ queryKey: ['git-status', activeFile.workspaceId] });
      }}
    />
  );
}

function FileEditorSurface({
  workspaceId,
  relativePath,
  onDirtyChange,
  onSaved,
}: {
  workspaceId: string;
  relativePath: string;
  onDirtyChange: (dirty: boolean) => void;
  onSaved: () => void;
}) {
  const containerRef = useRef<HTMLDivElement>(null);
  const viewRef = useRef<EditorView | null>(null);
  const savedTextRef = useRef<string>('');
  const versionRef = useRef<string>('');
  const dirtyRef = useRef(false);

  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [conflict, setConflict] = useState(false);
  const [statusNote, setStatusNote] = useState<string>('');
  const [confirmReload, setConfirmReload] = useState(false);
  const [bytes, setBytes] = useState(0);

  const lang = useMemo(() => languageForPath(relativePath), [relativePath]);

  const { data: doc, isLoading, error, refetch } = useQuery({
    queryKey: ['workspace-file', workspaceId, relativePath],
    queryFn: () => api.readWorkspaceFile(workspaceId, relativePath),
    staleTime: 0,
  });

  const updateDirty = useCallback(
    (next: boolean) => {
      if (dirtyRef.current !== next) {
        dirtyRef.current = next;
        setDirty(next);
        onDirtyChange(next);
      }
    },
    [onDirtyChange],
  );

  const saveNow = useCallback(
    async (forceOverwrite = false) => {
      const view = viewRef.current;
      if (!view) return;
      const content = view.state.doc.toString();
      setSaving(true);
      setStatusNote('Saving…');
      try {
        const res = await api.writeWorkspaceFile(
          workspaceId,
          relativePath,
          content,
          forceOverwrite ? undefined : versionRef.current || undefined,
        );
        savedTextRef.current = content;
        versionRef.current = res.version;
        setBytes(res.bytes);
        setConflict(false);
        updateDirty(false);
        setStatusNote('Saved');
        onSaved();
      } catch (err) {
        if (err instanceof ApiError && err.conflict) {
          setConflict(true);
          setStatusNote('Changed on disk');
          toast.error('This file changed on disk. Reload or overwrite explicitly.');
        } else {
          const msg = err instanceof Error ? err.message : 'Save failed';
          setStatusNote(msg);
          toast.error(msg);
        }
      } finally {
        setSaving(false);
      }
    },
    [workspaceId, relativePath, updateDirty, onSaved],
  );

  const saveRef = useRef(saveNow);
  saveRef.current = saveNow;

  // Mount / sync CodeMirror 6 instance when document loads
  useEffect(() => {
    if (!doc || doc.binary || doc.tooLarge) return;
    const host = containerRef.current;
    if (!host) return;

    savedTextRef.current = doc.text;
    versionRef.current = doc.version;
    setBytes(doc.bytes);
    setConflict(false);
    updateDirty(false);
    setStatusNote('');

    const extensions = [
      basicSetup,
      harnessEditorTheme,
      harnessSyntaxHighlighting,
      keymap.of([
        indentWithTab,
        {
          key: 'Mod-s',
          preventDefault: true,
          run: () => {
            void saveRef.current(false);
            return true;
          },
        },
      ]),
      EditorView.updateListener.of((update) => {
        if (update.docChanged) {
          const cur = update.state.doc.toString();
          const isDirty = cur !== savedTextRef.current;
          updateDirty(isDirty);
          if (isDirty) setStatusNote('Unsaved changes');
        }
      }),
      ...(lang.extension ? [lang.extension] : []),
    ];

    const state = EditorState.create({ doc: doc.text, extensions });
    const view = new EditorView({ state, parent: host });
    viewRef.current = view;

    return () => {
      view.destroy();
      viewRef.current = null;
    };
  }, [doc, lang.extension, updateDirty]);

  // Lightweight external-change check every 2.5s (auto-reloads clean files, warns if dirty)
  useEffect(() => {
    if (!doc || doc.binary || doc.tooLarge) return;
    const id = window.setInterval(async () => {
      try {
        const st = await api.statWorkspaceFile(workspaceId, relativePath);
        if (!st.exists || !st.version) return;
        if (st.version !== versionRef.current) {
          if (dirtyRef.current) {
            setConflict(true);
            setStatusNote('Changed on disk');
          } else {
            await refetch();
            setStatusNote('Reloaded external change');
          }
        }
      } catch {
        // ignore transient poll failures
      }
    }, 2500);
    return () => window.clearInterval(id);
  }, [doc, workspaceId, relativePath, refetch]);

  const handleReloadRequest = () => {
    if (dirty) {
      setConfirmReload(true);
    } else {
      void refetch();
    }
  };

  if (isLoading) {
    return (
      <div className="flex-1 space-y-2 p-5">
        <Skeleton className="h-5 w-1/3" />
        <Skeleton className="h-5 w-full" />
        <Skeleton className="h-5 w-5/6" />
        <Skeleton className="h-5 w-2/3" />
      </div>
    );
  }

  if (error) {
    return (
      <div className="flex flex-1 flex-col items-center justify-center p-8 text-center">
        <p className="text-sm text-destructive-text">
          {error instanceof Error ? error.message : 'Unable to open file.'}
        </p>
        <Button size="sm" variant="outline" className="mt-3" onClick={() => void refetch()}>
          Retry
        </Button>
      </div>
    );
  }

  if (doc?.binary || doc?.tooLarge) {
    return (
      <div className="flex flex-1 flex-col items-center justify-center p-8 text-center">
        <Code2 className="mb-2 h-7 w-7 text-muted-foreground" />
        <p className="text-sm font-medium text-foreground">{relativePath}</p>
        <p className="mt-1 text-xs text-muted-foreground">
          {doc.binary
            ? 'Binary file or unsupported encoding — cannot be edited as UTF-8 text.'
            : `This file (${formatFileSize(doc.bytes)}) exceeds the 512 KB editor limit.`}
        </p>
      </div>
    );
  }

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      {conflict && (
        <div
          role="alert"
          className="flex items-center justify-between gap-3 border-b border-warning/40 bg-[var(--warning-soft)] px-3.5 py-2 text-xs text-warning"
        >
          <span className="flex items-center gap-2 font-medium">
            <AlertTriangle className="h-4 w-4 shrink-0" />
            This file changed on disk while you had unsaved edits.
          </span>
          <div className="flex items-center gap-1.5">
            <Button size="xs" variant="outline" onClick={() => void refetch()}>
              Reload from disk
            </Button>
            <Button size="xs" variant="destructive" onClick={() => void saveNow(true)}>
              Overwrite disk
            </Button>
          </div>
        </div>
      )}

      <div ref={containerRef} className="min-h-0 flex-1 overflow-hidden" />

      {/* Editor status bar */}
      <div className="flex h-9 shrink-0 items-center justify-between gap-2 border-t border-border bg-sidebar/50 px-3 text-xs">
        <div className="flex min-w-0 items-center gap-2.5">
          <code className="truncate font-mono text-foreground" title={relativePath}>
            {relativePath}
          </code>
          <Badge variant="outline" className="hidden sm:inline-flex">
            {lang.label}
          </Badge>
          <span className="hidden tabular-nums text-muted-foreground md:inline">{formatFileSize(bytes)}</span>
          {statusNote && (
            <span className={conflict ? 'font-medium text-warning' : 'text-muted-foreground'}>{statusNote}</span>
          )}
        </div>

        <div className="flex shrink-0 items-center gap-1.5">
          <Button size="xs" variant="ghost" onClick={handleReloadRequest}>
            <RefreshCw className="h-3.5 w-3.5" />
            Reload
          </Button>
          <ThreeDButton size="xs" disabled={!dirty || saving} onClick={() => void saveNow(false)}>
            <Save className="h-3.5 w-3.5" />
            {saving ? 'Saving…' : 'Save'}
          </ThreeDButton>
        </div>
      </div>

      <AlertDialog open={confirmReload} onOpenChange={setConfirmReload}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Discard unsaved edits?</AlertDialogTitle>
            <AlertDialogDescription>
              Reloading <code className="font-mono text-xs">{relativePath}</code> replaces your unsaved changes with
              the version currently on disk.
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel>Cancel</AlertDialogCancel>
            <AlertDialogAction
              onClick={() => {
                setConfirmReload(false);
                void refetch();
              }}
              className={buttonVariants({ variant: 'destructive' })}
            >
              Discard and reload
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </div>
  );
}
