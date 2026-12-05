import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { Workspace } from '@/api/types';
import { HoldToDeleteButton, ThreeDButton } from '@/components/opensource-ui';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';

interface RemoveWorkspaceDialogProps {
  workspace: Workspace | null;
  onOpenChange: (open: boolean) => void;
  onRemoved?: (workspaceId: string, deletedFromDisk: boolean) => void;
}

export function RemoveWorkspaceDialog({ workspace, onOpenChange, onRemoved }: RemoveWorkspaceDialogProps) {
  const queryClient = useQueryClient();
  const [deleteFiles, setDeleteFiles] = useState(false);
  const [confirmName, setConfirmName] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (workspace) {
      setDeleteFiles(false);
      setConfirmName('');
      setError(null);
    }
  }, [workspace?.id]);

  const { data: preview, isLoading: loadingPreview, error: previewError } = useQuery({
    queryKey: ['workspace-delete-preview', workspace?.id],
    queryFn: () => api.previewWorkspaceDelete(workspace!.id),
    enabled: Boolean(workspace && deleteFiles),
  });

  if (!workspace) return null;

  const confirmMatches = confirmName.trim() === workspace.name.trim();
  const canSubmit = !busy && (!deleteFiles || (Boolean(preview) && confirmMatches && !previewError));

  const handleConfirm = async () => {
    setBusy(true);
    setError(null);
    try {
      if (deleteFiles) {
        await api.deleteWorkspace(workspace.id, workspace.root);
        toast.success(`Deleted “${workspace.name}” and its local files`);
      } else {
        await api.unlinkWorkspace(workspace.id);
        toast.success(`Removed “${workspace.name}” from Blazorly (files kept on disk)`);
      }
      await queryClient.invalidateQueries({ queryKey: ['workspaces'] });
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      onOpenChange(false);
      onRemoved?.(workspace.id, deleteFiles);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Operation failed.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open={Boolean(workspace)} onOpenChange={(next) => !busy && onOpenChange(next)}>
      <DialogContent className="max-w-md" onPointerDownOutside={(e) => e.preventDefault()}>
        <DialogHeader>
          <DialogTitle>Remove “{workspace.name}”?</DialogTitle>
          <DialogDescription>
            By default, this only unlinks the workspace from Blazorly and leaves every file on disk untouched.
          </DialogDescription>
        </DialogHeader>

        <div className="space-y-4">
          <div className="rounded-lg border border-border bg-muted/40 px-3 py-2 font-mono text-xs text-muted-foreground break-all">
            {workspace.root}
          </div>

          <label className="flex items-start gap-2.5 rounded-lg border border-border p-3 text-sm cursor-pointer select-none hover:bg-accent/50">
            <Checkbox
              className="mt-0.5"
              checked={deleteFiles}
              onCheckedChange={(v) => {
                setDeleteFiles(v === true);
                setConfirmName('');
                setError(null);
              }}
            />
            <span className="space-y-0.5">
              <span className="block font-medium text-foreground">Permanently delete local folder and chat history</span>
              <span className="block text-xs text-muted-foreground">
                Stops running processes, removes the folder from disk, and deletes all sessions and attachments.
              </span>
            </span>
          </label>

          {deleteFiles && (
            <div className="space-y-3 rounded-lg border border-destructive/35 bg-destructive/8 p-3">
              <div className="flex items-start gap-2 text-xs text-destructive-text">
                <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
                <div>
                  {loadingPreview && <span>Checking folder and sessions…</span>}
                  {previewError && (
                    <span>{previewError instanceof Error ? previewError.message : 'This folder cannot be deleted.'}</span>
                  )}
                  {preview && (
                    <span>
                      This will permanently erase <strong className="font-mono">{preview.workspace.root}</strong> and{' '}
                      <strong className="tabular-nums">{preview.totalSessions}</strong> saved session
                      {preview.totalSessions === 1 ? '' : 's'}. This cannot be undone.
                    </span>
                  )}
                </div>
              </div>

              {preview && (
                <label className="flex flex-col gap-1.5">
                  <span className="text-xs font-medium text-foreground">
                    Type <code className="rounded bg-card px-1.5 py-0.5">{workspace.name}</code> to confirm
                  </span>
                  <Input
                    value={confirmName}
                    onChange={(e) => setConfirmName(e.target.value)}
                    placeholder={workspace.name}
                    autoComplete="off"
                  />
                </label>
              )}
            </div>
          )}

          {error && (
            <div role="alert" className="rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive-text">
              {error}
            </div>
          )}
        </div>

        <DialogFooter className="md:items-center">
          <Button variant="outline" onClick={() => onOpenChange(false)} disabled={busy}>
            Cancel
          </Button>
          {deleteFiles ? (
            <HoldToDeleteButton
              key={workspace.id}
              size="sm"
              holdMs={900}
              label={busy ? 'Deleting…' : 'Hold to delete permanently'}
              doneLabel="Deleting…"
              disabled={!canSubmit}
              onHoldComplete={() => void handleConfirm()}
            />
          ) : (
            <ThreeDButton size="sm" disabled={!canSubmit} onClick={handleConfirm}>
              {busy ? 'Working…' : 'Remove from Blazorly'}
            </ThreeDButton>
          )}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}
