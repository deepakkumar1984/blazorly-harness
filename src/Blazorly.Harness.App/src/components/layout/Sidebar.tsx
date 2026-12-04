import { useEffect, useMemo, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Archive,
  ArchiveRestore,
  Check,
  ChevronDown,
  ChevronRight,
  Command as CommandIcon,
  FolderCode,
  FolderPlus,
  GitBranch,
  MessageSquare,
  Monitor,
  Moon,
  MoreHorizontal,
  PanelLeftClose,
  Pencil,
  Plus,
  Search,
  Settings,
  SlidersHorizontal,
  Sun,
  Trash2,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { SessionSummary, Workspace } from '@/api/types';
import type { ConnectionState } from '@/api/useEventStream';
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
import { BrandMark } from '@/components/ui/brand-mark';
import { Button, buttonVariants } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { SourceControlPanel } from '@/components/editor/SourceControlPanel';
import { WorkspaceExplorer } from '@/components/editor/WorkspaceExplorer';
import { RemoveWorkspaceDialog } from '@/components/workspace/RemoveWorkspaceDialog';
import { WorkspaceAgentDialog } from '@/components/workspace/WorkspaceAgentDialog';
import { cn, formatRelativeTime } from '@/lib/utils';
import { useAppearanceStore } from '@/stores/appearance';
import { chatTabKey, useWorkspaceStore, type SidebarSection } from '@/stores/workspace';

interface SidebarProps {
  activeSessionId?: string;
  connectionState: ConnectionState;
  onNewChat: () => void;
  onAddWorkspace: () => void;
  onSwitchWorkspace: (workspaceId: string) => void;
  onOpenCommandPalette: () => void;
  onCollapse: () => void;
  onNavigateMobile?: () => void;
}

export function Sidebar({
  activeSessionId,
  connectionState,
  onNewChat,
  onAddWorkspace,
  onSwitchWorkspace,
  onOpenCommandPalette,
  onCollapse,
  onNavigateMobile,
}: SidebarProps) {
  const navigate = useNavigate();
  const location = useLocation();
  const queryClient = useQueryClient();

  const sidebarSection = useWorkspaceStore((s) => s.sidebarSection);
  const setSidebarSection = useWorkspaceStore((s) => s.setSidebarSection);
  const activeWorkspaceId = useWorkspaceStore((s) => s.activeWorkspaceId);
  const closeTab = useWorkspaceStore((s) => s.closeTab);

  const theme = useAppearanceStore((s) => s.theme);
  const setTheme = useAppearanceStore((s) => s.setTheme);

  const [search, setSearch] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [archivedOpen, setArchivedOpen] = useState(false);

  const [renameTarget, setRenameTarget] = useState<Workspace | null>(null);
  const [renameValue, setRenameValue] = useState('');
  const [agentTarget, setAgentTarget] = useState<Workspace | null>(null);
  const [removeTarget, setRemoveTarget] = useState<Workspace | null>(null);
  const [deleteSessionTarget, setDeleteSessionTarget] = useState<SessionSummary | null>(null);
  const [deletingSession, setDeletingSession] = useState(false);

  useEffect(() => {
    const t = window.setTimeout(() => setDebouncedSearch(search.trim()), 180);
    return () => window.clearTimeout(t);
  }, [search]);

  const { data: wsData, isLoading: loadingWs } = useQuery({
    queryKey: ['workspaces'],
    queryFn: api.listWorkspaces,
  });

  const { data: sessionsData, isLoading: loadingSessions } = useQuery({
    queryKey: ['sessions'],
    queryFn: () => api.listSessionSummaries(),
    refetchInterval: 4000,
  });

  const { data: updateData } = useQuery({
    queryKey: ['update-status'],
    queryFn: api.getUpdateStatus,
    staleTime: 60_000,
  });

  const { data: searchHits } = useQuery({
    queryKey: ['session-search', debouncedSearch],
    queryFn: () => api.searchSessions(debouncedSearch),
    enabled: debouncedSearch.length >= 2,
  });

  const workspaces = wsData?.workspaces ?? [];
  const allSessions = sessionsData?.sessions ?? [];

  const resolvedWorkspaceId = useMemo(() => {
    if (activeSessionId) {
      const match = allSessions.find((s) => s.id === activeSessionId);
      if (match) return match.workspaceId;
    }
    if (activeWorkspaceId && (activeWorkspaceId === 'unfiled' || workspaces.some((w) => w.id === activeWorkspaceId))) {
      return activeWorkspaceId;
    }
    return wsData?.defaultWorkspaceId ?? workspaces[0]?.id ?? 'unfiled';
  }, [activeSessionId, allSessions, activeWorkspaceId, workspaces, wsData?.defaultWorkspaceId]);

  const currentWorkspace = workspaces.find((w) => w.id === resolvedWorkspaceId) ?? null;

  const scopedSessions = useMemo(
    () =>
      allSessions
        .filter((s) => s.workspaceId === resolvedWorkspaceId)
        .sort((a, b) => b.updatedAt - a.updatedAt),
    [allSessions, resolvedWorkspaceId],
  );

  const liveSessions = useMemo(() => scopedSessions.filter((s) => !s.archived), [scopedSessions]);
  const archivedSessions = useMemo(() => scopedSessions.filter((s) => s.archived), [scopedSessions]);
  const unfiledCount = useMemo(() => allSessions.filter((s) => s.workspaceId === 'unfiled').length, [allSessions]);

  const filteredHits = useMemo(() => {
    if (debouncedSearch.length === 0) return null;
    const q = debouncedSearch.toLowerCase();
    const scopedIds = new Set(scopedSessions.map((s) => s.id));
    const remote = (searchHits?.hits ?? []).filter((h) => scopedIds.has(h.sessionId));
    if (remote.length > 0) return remote;
    return scopedSessions
      .filter((s) => s.title.toLowerCase().includes(q))
      .map((s) => ({ sessionId: s.id, title: s.title, kind: 'title', snippet: s.title }));
  }, [debouncedSearch, scopedSessions, searchHits]);

  const handleRenameSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!renameTarget || !renameValue.trim()) return;
    try {
      await api.renameWorkspace(renameTarget.id, renameValue.trim());
      await queryClient.invalidateQueries({ queryKey: ['workspaces'] });
      toast.success('Workspace renamed');
      setRenameTarget(null);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Rename failed');
    }
  };

  const handleArchive = async (session: SessionSummary, archived: boolean) => {
    try {
      await api.archiveSession(session.id, archived);
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      toast.success(archived ? 'Chat archived' : 'Chat restored');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not update chat');
    }
  };

  const handleDeleteSession = async () => {
    if (!deleteSessionTarget) return;
    setDeletingSession(true);
    try {
      await api.deleteSession(deleteSessionTarget.id);
      const nextTab = closeTab(chatTabKey(deleteSessionTarget.id));
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      toast.success('Chat deleted');
      if (deleteSessionTarget.id === activeSessionId) {
        if (nextTab?.sessionId) navigate(`/session/${nextTab.sessionId}`);
        else navigate('/');
      }
      setDeleteSessionTarget(null);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not delete chat');
    } finally {
      setDeletingSession(false);
    }
  };

  const cycleTheme = () => {
    const order = ['system', 'light', 'dark'] as const;
    const next = order[(order.indexOf(theme) + 1) % order.length];
    setTheme(next);
    toast.success(`Theme: ${next === 'system' ? 'Match system' : next === 'dark' ? 'Dark' : 'Light'}`);
  };

  const ThemeIcon = theme === 'dark' ? Moon : theme === 'light' ? Sun : Monitor;
  const hasUpdate = updateData?.state === 'available' || updateData?.state === 'ready_to_restart' || updateData?.state === 'readytorestart';
  const isSettings = location.pathname.startsWith('/settings');

  const sectionTabs: { id: SidebarSection; label: string; icon: typeof MessageSquare }[] = [
    { id: 'chats', label: 'Chats', icon: MessageSquare },
    { id: 'files', label: 'Files', icon: FolderCode },
    { id: 'changes', label: 'Changes', icon: GitBranch },
  ];

  return (
    <aside className="flex h-full w-full flex-col border-r border-border bg-sidebar text-foreground select-none">
      {/* Top brand & collapse bar */}
      <div className="flex h-12 shrink-0 items-center justify-between gap-2 px-3">
        <button
          type="button"
          onClick={() => {
            navigate('/');
            onNavigateMobile?.();
          }}
          className="flex items-center gap-2 rounded-md px-1 py-1 text-left transition-colors hover:bg-accent cursor-pointer"
        >
          <BrandMark size={20} />
          <span className="text-sm font-semibold tracking-tight text-foreground">Blazorly</span>
        </button>

        <div className="flex items-center gap-1">
          {connectionState === 'reconnecting' && (
            <span
              className="flex items-center gap-1 rounded-md bg-[var(--warning-soft)] px-1.5 py-0.5 text-[11px] font-medium text-warning"
              title="Reconnecting to local engine"
            >
              <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-warning" />
              Syncing
            </span>
          )}
          <Button
            size="icon-sm"
            variant="ghost"
            onClick={onCollapse}
            aria-label="Hide sidebar"
            title="Hide sidebar"
          >
            <PanelLeftClose className="h-4 w-4 text-muted-foreground" />
          </Button>
        </div>
      </div>

      {/* Workspace selector */}
      <div className="px-2.5 pb-2">
        <div className="flex items-center gap-1">
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <button
                type="button"
                title={currentWorkspace?.root}
                className="flex h-9 min-w-0 flex-1 items-center justify-between gap-2 rounded-lg border border-border bg-card px-2.5 text-left transition-colors hover:border-border-strong cursor-pointer"
              >
                <span className="truncate text-xs font-semibold text-foreground">
                  {loadingWs
                    ? 'Loading…'
                    : currentWorkspace?.name ?? (unfiledCount > 0 ? 'Unfiled' : 'No workspace')}
                </span>
                <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
              </button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="start" className="w-64">
              <DropdownMenuLabel>Workspaces</DropdownMenuLabel>
              {workspaces.length === 0 && (
                <div className="px-2.5 py-2 text-xs text-muted-foreground">No workspaces added yet.</div>
              )}
              {workspaces.map((ws) => (
                <DropdownMenuItem
                  key={ws.id}
                  onSelect={() => {
                    onSwitchWorkspace(ws.id);
                    onNavigateMobile?.();
                  }}
                  className="justify-between"
                >
                  <span className="min-w-0 truncate">
                    <span className="block truncate font-medium">{ws.name}</span>
                    <span className="block truncate font-mono text-[11px] text-muted-foreground">{ws.root}</span>
                  </span>
                  {ws.id === resolvedWorkspaceId && <Check className="h-3.5 w-3.5 shrink-0 text-primary-text" />}
                </DropdownMenuItem>
              ))}
              {unfiledCount > 0 && (
                <DropdownMenuItem
                  onSelect={() => {
                    onSwitchWorkspace('unfiled');
                    onNavigateMobile?.();
                  }}
                  className="justify-between"
                >
                  <span>Unfiled chats ({unfiledCount})</span>
                  {resolvedWorkspaceId === 'unfiled' && <Check className="h-3.5 w-3.5 text-primary-text" />}
                </DropdownMenuItem>
              )}
              <DropdownMenuSeparator />
              <DropdownMenuItem onSelect={onAddWorkspace}>
                <FolderPlus className="h-4 w-4 text-muted-foreground" />
                <span>Add workspace…</span>
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu>

          {currentWorkspace && (
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button
                  size="icon"
                  variant="ghost"
                  className="h-9 w-8 shrink-0 rounded-lg border border-transparent hover:border-border hover:bg-card"
                  aria-label="Workspace options"
                  title="Workspace options"
                >
                  <MoreHorizontal className="h-4 w-4 text-muted-foreground" />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                <DropdownMenuItem
                  onSelect={() => {
                    setRenameTarget(currentWorkspace);
                    setRenameValue(currentWorkspace.name);
                  }}
                >
                  <Pencil className="h-3.5 w-3.5 text-muted-foreground" />
                  <span>Rename workspace</span>
                </DropdownMenuItem>
                <DropdownMenuItem onSelect={() => setAgentTarget(currentWorkspace)}>
                  <SlidersHorizontal className="h-3.5 w-3.5 text-muted-foreground" />
                  <span>Agent setup</span>
                </DropdownMenuItem>
                <DropdownMenuSeparator />
                <DropdownMenuItem destructive onSelect={() => setRemoveTarget(currentWorkspace)}>
                  <Trash2 className="h-3.5 w-3.5" />
                  <span>Remove workspace…</span>
                </DropdownMenuItem>
              </DropdownMenuContent>
            </DropdownMenu>
          )}
        </div>
      </div>

      {/* Chats / Files / Changes switcher */}
      <div className="px-2.5 pb-2">
        <div
          role="tablist"
          aria-label="Workspace panels"
          className="grid grid-cols-3 gap-0.5 rounded-lg border border-border bg-muted/60 p-0.5"
        >
          {sectionTabs.map((tab) => {
            const Icon = tab.icon;
            const active = sidebarSection === tab.id;
            return (
              <button
                key={tab.id}
                type="button"
                role="tab"
                aria-selected={active}
                onClick={() => setSidebarSection(tab.id)}
                className={cn(
                  'flex items-center justify-center gap-1.5 rounded-md py-1.5 text-xs font-medium transition-colors cursor-pointer',
                  active
                    ? 'bg-card text-foreground shadow-[var(--shadow-sm)]'
                    : 'text-muted-foreground hover:text-foreground',
                )}
              >
                <Icon className="h-3.5 w-3.5" />
                <span>{tab.label}</span>
              </button>
            );
          })}
        </div>
      </div>

      {/* Section body */}
      {sidebarSection === 'chats' ? (
        <div className="flex min-h-0 flex-1 flex-col">
          <div className="space-y-2 px-2.5 pb-2">
            <Button size="sm" className="w-full justify-start" onClick={onNewChat}>
              <Plus className="h-4 w-4" />
              New chat
            </Button>

            <div className="relative">
              <Search className="pointer-events-none absolute left-2.5 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-muted-foreground" />
              <Input
                value={search}
                onChange={(e) => setSearch(e.target.value)}
                placeholder="Search chats…"
                aria-label="Search chats in workspace"
                className="h-8 pl-8 pr-7 text-xs"
              />
              {search && (
                <button
                  type="button"
                  aria-label="Clear search"
                  onClick={() => setSearch('')}
                  className="absolute right-1.5 top-1/2 flex h-5 w-5 -translate-y-1/2 items-center justify-center rounded text-muted-foreground hover:text-foreground cursor-pointer"
                >
                  <X className="h-3 w-3" />
                </button>
              )}
            </div>
          </div>

          <div className="min-h-0 flex-1 overflow-y-auto px-2 pb-2">
            {loadingSessions && (
              <div className="space-y-1.5 px-1 py-1">
                <Skeleton className="h-8 w-full" />
                <Skeleton className="h-8 w-full" />
                <Skeleton className="h-8 w-4/5" />
              </div>
            )}

            {!loadingSessions && filteredHits !== null ? (
              <div className="space-y-0.5">
                {filteredHits.length === 0 ? (
                  <p className="px-2.5 py-6 text-center text-xs text-muted-foreground">
                    No matches for “{debouncedSearch}”
                  </p>
                ) : (
                  filteredHits.map((hit, idx) => (
                    <button
                      key={`${hit.sessionId}-${idx}`}
                      type="button"
                      onClick={() => {
                        setSearch('');
                        navigate(`/session/${hit.sessionId}`);
                        onNavigateMobile?.();
                      }}
                      className="block w-full rounded-lg px-2.5 py-2 text-left transition-colors hover:bg-accent cursor-pointer"
                    >
                      <span className="block truncate text-xs font-medium text-foreground">{hit.title}</span>
                      <span className="mt-0.5 block truncate text-[11px] text-muted-foreground">{hit.snippet}</span>
                    </button>
                  ))
                )}
              </div>
            ) : (
              !loadingSessions && (
                <>
                  {liveSessions.length === 0 ? (
                    <div className="px-3 py-8 text-center">
                      <p className="text-xs text-muted-foreground">
                        {currentWorkspace
                          ? 'No chats in this workspace yet.'
                          : 'Add a workspace folder to start chatting.'}
                      </p>
                    </div>
                  ) : (
                    <div className="space-y-0.5">
                      {liveSessions.map((session) => {
                        const isActive = session.id === activeSessionId;
                        return (
                          <div
                            key={session.id}
                            className={cn(
                              'group flex items-center gap-1 rounded-lg px-2 py-1.5 transition-colors',
                              isActive
                                ? 'bg-card text-foreground shadow-[var(--shadow-sm)] ring-1 ring-border'
                                : 'text-foreground/85 hover:bg-accent/70 hover:text-foreground',
                            )}
                          >
                            <button
                              type="button"
                              onClick={() => {
                                navigate(`/session/${session.id}`);
                                onNavigateMobile?.();
                              }}
                              className="flex min-w-0 flex-1 items-center gap-2 text-left cursor-pointer"
                            >
                              {session.running ? (
                                <span
                                  className="h-2 w-2 shrink-0 animate-pulse rounded-full bg-primary"
                                  title="Running"
                                />
                              ) : (
                                <MessageSquare className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
                              )}
                              <span className="min-w-0 flex-1">
                                <span className="block truncate text-xs font-medium">{session.title}</span>
                                <span className="block text-[11px] text-muted-foreground tabular-nums">
                                  {formatRelativeTime(session.updatedAt)}
                                </span>
                              </span>
                            </button>

                            <div className="flex shrink-0 items-center opacity-0 transition-opacity group-hover:opacity-100 focus-within:opacity-100">
                              <button
                                type="button"
                                aria-label={`Archive ${session.title}`}
                                title="Archive chat"
                                onClick={() => handleArchive(session, true)}
                                className="flex h-6 w-6 items-center justify-center rounded text-muted-foreground hover:bg-muted hover:text-foreground cursor-pointer"
                              >
                                <Archive className="h-3.5 w-3.5" />
                              </button>
                              <button
                                type="button"
                                aria-label={`Delete ${session.title}`}
                                title="Delete chat"
                                onClick={() => setDeleteSessionTarget(session)}
                                className="flex h-6 w-6 items-center justify-center rounded text-muted-foreground hover:bg-destructive/10 hover:text-destructive-text cursor-pointer"
                              >
                                <Trash2 className="h-3.5 w-3.5" />
                              </button>
                            </div>
                          </div>
                        );
                      })}
                    </div>
                  )}

                  {archivedSessions.length > 0 && (
                    <div className="mt-4">
                      <button
                        type="button"
                        onClick={() => setArchivedOpen((v) => !v)}
                        className="flex w-full items-center gap-1.5 rounded-md px-2 py-1 text-xs font-medium text-muted-foreground hover:text-foreground cursor-pointer"
                      >
                        {archivedOpen ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
                        <span>Archived</span>
                        <span className="ml-auto tabular-nums">{archivedSessions.length}</span>
                      </button>

                      {archivedOpen && (
                        <div className="mt-1 space-y-0.5">
                          {archivedSessions.map((session) => (
                            <div
                              key={session.id}
                              className="group flex items-center gap-1 rounded-lg px-2 py-1.5 text-muted-foreground hover:bg-accent/70 hover:text-foreground"
                            >
                              <button
                                type="button"
                                onClick={() => {
                                  navigate(`/session/${session.id}`);
                                  onNavigateMobile?.();
                                }}
                                className="min-w-0 flex-1 truncate text-left text-xs cursor-pointer"
                              >
                                {session.title}
                              </button>
                              <button
                                type="button"
                                aria-label={`Restore ${session.title}`}
                                title="Restore chat"
                                onClick={() => handleArchive(session, false)}
                                className="flex h-6 w-6 items-center justify-center rounded opacity-0 group-hover:opacity-100 hover:bg-muted hover:text-foreground cursor-pointer"
                              >
                                <ArchiveRestore className="h-3.5 w-3.5" />
                              </button>
                              <button
                                type="button"
                                aria-label={`Delete ${session.title}`}
                                title="Delete chat"
                                onClick={() => setDeleteSessionTarget(session)}
                                className="flex h-6 w-6 items-center justify-center rounded opacity-0 group-hover:opacity-100 hover:bg-destructive/10 hover:text-destructive-text cursor-pointer"
                              >
                                <Trash2 className="h-3.5 w-3.5" />
                              </button>
                            </div>
                          ))}
                        </div>
                      )}
                    </div>
                  )}
                </>
              )
            )}
          </div>
        </div>
      ) : sidebarSection === 'files' ? (
        <WorkspaceExplorer
          workspace={currentWorkspace}
          onFileOpened={() => {
            if (!location.pathname.startsWith('/session/')) {
              navigate('/code');
            }
            onNavigateMobile?.();
          }}
        />
      ) : (
        <SourceControlPanel
          workspace={currentWorkspace}
          onSelectChange={() => {
            if (!location.pathname.startsWith('/session/')) {
              navigate('/code');
            }
            onNavigateMobile?.();
          }}
        />
      )}

      {/* Compact bottom footer */}
      <div className="flex shrink-0 items-center justify-between gap-1 border-t border-border px-2.5 py-2">
        <button
          type="button"
          onClick={() => {
            navigate('/settings');
            onNavigateMobile?.();
          }}
          className={cn(
            'relative flex items-center gap-2 rounded-md px-2.5 py-1.5 text-xs font-medium transition-colors cursor-pointer',
            isSettings ? 'bg-card text-foreground ring-1 ring-border' : 'text-muted-foreground hover:bg-accent hover:text-foreground',
          )}
        >
          <Settings className="h-3.5 w-3.5" />
          <span>Settings</span>
          {hasUpdate && <span className="h-1.5 w-1.5 rounded-full bg-primary" title="Update available" />}
        </button>

        <div className="flex items-center gap-0.5">
          <Button
            size="xs"
            variant="ghost"
            onClick={onOpenCommandPalette}
            title="Command palette (⌘K)"
            className="gap-1 text-muted-foreground"
          >
            <CommandIcon className="h-3 w-3" />
            <span className="text-[11px]">K</span>
          </Button>
          <Button
            size="icon-sm"
            variant="ghost"
            onClick={cycleTheme}
            aria-label={`Theme: ${theme}`}
            title={`Theme: ${theme} (click to switch)`}
          >
            <ThemeIcon className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
        </div>
      </div>

      {/* Rename workspace modal */}
      <Dialog open={Boolean(renameTarget)} onOpenChange={(o) => !o && setRenameTarget(null)}>
        <DialogContent className="max-w-sm">
          <DialogHeader>
            <DialogTitle>Rename workspace</DialogTitle>
          </DialogHeader>
          <form onSubmit={handleRenameSubmit} className="space-y-4">
            <Input
              value={renameValue}
              onChange={(e) => setRenameValue(e.target.value)}
              placeholder="Workspace name"
              autoFocus
            />
            <DialogFooter>
              <Button variant="outline" onClick={() => setRenameTarget(null)}>
                Cancel
              </Button>
              <Button type="submit" disabled={!renameValue.trim()}>
                Save name
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* Safe workspace removal / optional disk deletion */}
      <RemoveWorkspaceDialog
        workspace={removeTarget}
        onOpenChange={(o) => !o && setRemoveTarget(null)}
        onRemoved={() => navigate('/')}
      />

      {/* Per-workspace agent setup */}
      <WorkspaceAgentDialog workspace={agentTarget} onOpenChange={(o) => !o && setAgentTarget(null)} />

      {/* Delete session confirm */}
      <AlertDialog open={Boolean(deleteSessionTarget)} onOpenChange={(o) => !o && setDeleteSessionTarget(null)}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>Delete chat?</AlertDialogTitle>
            <AlertDialogDescription>
              Permanently delete “{deleteSessionTarget?.title}”? Its transcript and saved attachments will be removed.
              {deleteSessionTarget?.running && ' Stop this chat first before deleting.'}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={deletingSession}>Cancel</AlertDialogCancel>
            <AlertDialogAction
              disabled={deletingSession || deleteSessionTarget?.running}
              onClick={(e) => {
                e.preventDefault();
                void handleDeleteSession();
              }}
              className={buttonVariants({ variant: 'destructive' })}
            >
              {deletingSession ? 'Deleting…' : 'Delete chat'}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </aside>
  );
}
