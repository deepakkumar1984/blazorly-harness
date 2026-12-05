import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowUp, Folder, FolderOpen, Home } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { ThreeDButton } from '@/components/opensource-ui';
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

interface AddWorkspaceDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onAdded?: (workspace: { id: string; name: string; root: string }, startChat: boolean) => void;
}

export function AddWorkspaceDialog({ open, onOpenChange, onAdded }: AddWorkspaceDialogProps) {
  const queryClient = useQueryClient();
  const { data: sysInfo } = useQuery({
    queryKey: ['system-info'],
    queryFn: api.getSystemInfo,
    staleTime: 60_000,
  });

  const [browsePath, setBrowsePath] = useState<string>('');
  const [rootInput, setRootInput] = useState<string>('');
  const [nameInput, setNameInput] = useState<string>('');
  const [startChat, setStartChat] = useState(true);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (open) {
      const initial = sysInfo?.homeDirectory || '/';
      setBrowsePath(initial);
      setRootInput('');
      setNameInput('');
      setError(null);
    }
  }, [open, sysInfo?.homeDirectory]);

  const { data: listing, isLoading, error: browseError } = useQuery({
    queryKey: ['host-browse', browsePath],
    queryFn: () => api.browseHost(browsePath || '/'),
    enabled: open && browsePath.length > 0,
  });

  const folders = (listing?.entries ?? []).filter((e) => e.isDirectory);

  const handleSelectFolder = (fullPath: string) => {
    setBrowsePath(fullPath);
    setRootInput(fullPath);
    setError(null);
  };

  const handleUseCurrentFolder = () => {
    if (listing?.path) {
      setRootInput(listing.path);
      setError(null);
    }
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    const targetRoot = (rootInput.trim() || listing?.path || '').trim();
    if (!targetRoot) {
      setError('Choose or enter a folder path.');
      return;
    }
    setSubmitting(true);
    setError(null);
    try {
      const ws = await api.addWorkspace(nameInput.trim(), targetRoot);
      await queryClient.invalidateQueries({ queryKey: ['workspaces'] });
      toast.success(`Added workspace “${ws.name}”`);
      onOpenChange(false);
      onAdded?.(ws, startChat);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not add workspace.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-xl" onPointerDownOutside={(e) => e.preventDefault()}>
        <DialogHeader>
          <DialogTitle>Add workspace</DialogTitle>
          <DialogDescription>
            Register a local project folder. Blazorly never scans or modifies folders until you open a chat in them.
          </DialogDescription>
        </DialogHeader>

        <form onSubmit={handleSubmit} className="space-y-4">
          <div className="space-y-2">
            <div className="flex items-center justify-between gap-2">
              <span className="text-xs font-medium text-muted-foreground">Browse folders</span>
              <div className="flex items-center gap-1">
                {sysInfo?.homeDirectory && (
                  <Button
                    size="xs"
                    variant="ghost"
                    onClick={() => setBrowsePath(sysInfo.homeDirectory)}
                    title="Jump to home directory"
                  >
                    <Home className="h-3.5 w-3.5" />
                    Home
                  </Button>
                )}
                <Button
                  size="xs"
                  variant="ghost"
                  disabled={!listing?.parent}
                  onClick={() => listing?.parent && setBrowsePath(listing.parent)}
                >
                  <ArrowUp className="h-3.5 w-3.5" />
                  Up
                </Button>
                <Button size="xs" variant="outline" onClick={handleUseCurrentFolder} disabled={!listing?.path}>
                  Use this folder
                </Button>
              </div>
            </div>

            <div className="rounded-lg border border-border bg-background">
              <div className="flex items-center gap-2 border-b border-border bg-muted/40 px-3 py-1.5 font-mono text-xs text-muted-foreground">
                <FolderOpen className="h-3.5 w-3.5 shrink-0 text-primary-text" />
                <span className="truncate" title={listing?.path ?? browsePath}>
                  {listing?.path ?? browsePath}
                </span>
              </div>
              <div className="max-h-48 overflow-y-auto p-1">
                {isLoading && <div className="px-3 py-4 text-xs text-muted-foreground">Loading folders…</div>}
                {browseError && (
                  <div className="px-3 py-3 text-xs text-destructive-text">
                    {browseError instanceof Error ? browseError.message : 'Unable to browse path.'}
                  </div>
                )}
                {!isLoading && !browseError && folders.length === 0 && (
                  <div className="px-3 py-4 text-xs text-muted-foreground">No subfolders inside this directory.</div>
                )}
                {folders.map((entry) => (
                  <button
                    key={entry.fullPath}
                    type="button"
                    onClick={() => handleSelectFolder(entry.fullPath)}
                    className="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-sm text-foreground transition-colors hover:bg-accent cursor-pointer"
                  >
                    <Folder className="h-4 w-4 shrink-0 text-muted-foreground" />
                    <span className="truncate">{entry.name}</span>
                  </button>
                ))}
              </div>
            </div>
          </div>

          <div className="grid gap-3 sm:grid-cols-2">
            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-foreground">Folder path</span>
              <Input
                value={rootInput}
                onChange={(e) => setRootInput(e.target.value)}
                placeholder={listing?.path || '/path/to/project'}
                className="font-mono text-xs"
              />
            </label>
            <label className="flex flex-col gap-1.5">
              <span className="text-xs font-medium text-foreground">Display name (optional)</span>
              <Input
                value={nameInput}
                onChange={(e) => setNameInput(e.target.value)}
                placeholder="Defaults to folder name"
              />
            </label>
          </div>

          <label className="flex items-center gap-2.5 text-sm text-foreground cursor-pointer select-none">
            <Checkbox checked={startChat} onCheckedChange={(v) => setStartChat(v === true)} />
            <span>Start a new chat in this workspace right away</span>
          </label>

          {error && (
            <div role="alert" className="rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive-text">
              {error}
            </div>
          )}

          <DialogFooter>
            <Button variant="outline" onClick={() => onOpenChange(false)} disabled={submitting}>
              Cancel
            </Button>
            <ThreeDButton type="submit" size="sm" disabled={submitting}>
              {submitting ? 'Adding…' : 'Add workspace'}
            </ThreeDButton>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
