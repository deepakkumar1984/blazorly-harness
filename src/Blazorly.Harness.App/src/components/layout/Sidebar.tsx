import { useEffect, useMemo, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Archive,
  ArchiveRestore,
  ArrowUpCircle,
  ChevronDown,
  ChevronRight,
  Command as CommandIcon,
  Folder,
  FolderCode,
  GitBranch,
  Globe,
  Inbox,
  Laptop,
  Loader2,
  MessageSquare,
  Moon,
  MoreHorizontal,
  PanelLeftClose,
  Pencil,
  Plus,
  RotateCw,
  Settings,
  SlidersHorizontal,
  Sun,
  Trash2,
  Waypoints,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { SessionSummary, Workspace } from '@/api/types';
import type { ConnectionState } from '@/api/useEventStream';
import { useUpdateStatus } from '@/api/useUpdateStatus';
import { SourceControlPanel } from '@/components/editor/SourceControlPanel';
import { WorkspaceExplorer } from '@/components/editor/WorkspaceExplorer';
import {
  HoldToDeleteButton,
  SearchInput,
  SegmentedToggleButton,
  ThreeDButton,
  WorkspaceSwitcherDropdown,
  type WorkspaceSwitcherItem,
} from '@/components/opensource-ui';
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from '@/components/ui/alert-dialog';
import { BrandMark } from '@/components/ui/brand-mark';
import { Button } from '@/components/ui/button';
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
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { RemoveWorkspaceDialog } from '@/components/workspace/RemoveWorkspaceDialog';
import { WorkspaceAgentDialog } from '@/components/workspace/WorkspaceAgentDialog';
import { cn, formatRelativeTime } from '@/lib/utils';
import { isDarkSurface, useAppearanceStore } from '@/stores/appearance';
import { useEnvironmentStore } from '@/stores/environments';
import { chatTabKey, useWorkspaceStore, type SidebarSection } from '@/stores/workspace';

interface SidebarProps {
  activeSessionId?: string;
  connectionState: ConnectionState;
  onNewChat: () => void;
  onAddWorkspace: () => void;
  onSwitchWorkspace: (workspaceId: string) => void;
  onOpenCommandPalette: () => void;
  onOpenEnvironments?: () => void;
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
  onOpenEnvironments,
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
  const surface = useAppearanceStore((s) => s.surface);
  const toggleDarkLight = useAppearanceStore((s) => s.toggleDarkLight);
  const darkSurface = isDarkSurface(surface);
  const activeEnvironmentId = useEnvironmentStore((s) => s.activeEnvironmentId);
  const savedEnvironments = useEnvironmentStore((s) => s.environments);
  const activeRemoteEnv = useMemo(
    () =>
      activeEnvironmentId === 'local'
        ? null
        : savedEnvironments.find((e) => e.id === activeEnvironmentId) ?? null,
    [activeEnvironmentId, savedEnvironments],
  );

  const [search, setSearch] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [archivedOpen, setArchivedOpen] = useState(false);

  const [renameTarget, setRenameTarget] = useState<Workspace | null>(null);
  const [renameValue, setRenameValue] = useState('');
  const [agentTarget, setAgentTarget] = useState<Workspace | null>(null);
  const [removeTarget, setRemoveTarget] = useState<Workspace | null>(null);
  const [deleteSessionTarget, setDeleteSessionTarget] = useState<SessionSummary | null>(null);
  const [deletingSession, setDeletingSession] = useState(false);
  const [dismissedUpdateVersion, setDismissedUpdateVersion] = useState<string | null>(() => {
    try {
      return window.sessionStorage.getItem('blazorly:dismissed-update');
    } catch {
      return null;
    }
  });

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

  const {
    isAvailable: updateAvailable,
    isReadyToRestart: updateReadyToRestart,
    isUpdating,
    hasUpdate,
    latestVersion: latestUpdateVersion,
  } = useUpdateStatus();

  const { data: searchHits } = useQuery({
    queryKey: ['session-search', debouncedSearch],
    queryFn: () => api.searchSessions(debouncedSearch),
    enabled: debouncedSearch.length >= 2,
  });

  const { data: inboxData } = useQuery({
    queryKey: ['inbox'],
    queryFn: () => api.getInbox(),
    refetchInterval: 5000,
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

  const workspaceItems = useMemo<WorkspaceSwitcherItem[]>(() => {
    const items: WorkspaceSwitcherItem[] = workspaces.map((ws) => ({
      id: ws.id,
      name: ws.name,
      subtitle: ws.root,
      icon: <Folder />,
      active: ws.id === resolvedWorkspaceId,
    }));

    if (unfiledCount > 0) {
      items.push({
        id: 'unfiled',
        name: 'Unfiled chats',
        badge: String(unfiledCount),
        icon: <Inbox />,
        active: resolvedWorkspaceId === 'unfiled',
      });
    }

    if (items.length > 0) {
      items.push({ id: 'separator-create', separator: true });
    }
    items.push({ id: 'create', name: 'Add workspace…' });
    return items;
  }, [workspaces, resolvedWorkspaceId, unfiledCount]);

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

  const isSettings = location.pathname.startsWith('/settings');
  const isInbox = location.pathname.startsWith('/inbox');
  const isGraph = location.pathname.startsWith('/graph');
  const inboxCount = inboxData?.count ?? 0;
  const updateVersionKey = latestUpdateVersion ?? 'available';
  const showUpdateBanner =
    isUpdating ||
    updateReadyToRestart ||
    (updateAvailable && dismissedUpdateVersion !== updateVersionKey);

  const handleDismissUpdate = () => {
    setDismissedUpdateVersion(updateVersionKey);
    try {
      window.sessionStorage.setItem('blazorly:dismissed-update', updateVersionKey);
    } catch {
      // ignore storage errors
    }
  };

  const sectionOptions = useMemo(
    () => [
      { value: 'chats', label: 'Chats', icon: <MessageSquare className="h-3 w-3" /> },
      { value: 'files', label: 'Files', icon: <FolderCode className="h-3 w-3" /> },
      { value: 'changes', label: 'Changes', icon: <GitBranch className="h-3 w-3" /> },
    ],
    [],
  );

  return (
    <aside className="flex h-full w-full flex-col border-r border-neutral-200 bg-neutral-50 text-neutral-900 select-none">
      {/* Top brand & collapse bar */}
      <div className="flex h-12 shrink-0 items-center justify-between gap-2 px-3">
        <button
          type="button"
          onClick={() => {
            navigate('/');
            onNavigateMobile?.();
          }}
          className="flex cursor-pointer items-center gap-2 rounded-md px-1 py-1 text-left transition-colors hover:bg-neutral-100"
        >
          <BrandMark size={20} />
          <span className="text-sm font-semibold tracking-tight text-neutral-900">Blazorly</span>
        </button>

        <div className="flex items-center gap-1">
          {onOpenEnvironments && (
            <button
              type="button"
              onClick={onOpenEnvironments}
              title={activeRemoteEnv ? `Connected to ${activeRemoteEnv.name} (click to switch)` : 'Switch or connect remote machine'}
              className="inline-flex max-w-[122px] cursor-pointer items-center gap-1.5 rounded-md border border-neutral-200 bg-white px-2 py-1 text-[0.6875rem] font-medium text-neutral-700 transition-colors hover:border-neutral-300 hover:text-neutral-900"
            >
              <span
                className={cn(
                  'h-1.5 w-1.5 shrink-0 rounded-full',
                  connectionState === 'connected' ? 'bg-emerald-500' : 'animate-pulse bg-amber-500',
                )}
              />
              {activeRemoteEnv ? (
                <Globe className="h-3 w-3 shrink-0 text-neutral-500" />
              ) : (
                <Laptop className="h-3 w-3 shrink-0 text-neutral-500" />
              )}
              <span className="truncate">{activeRemoteEnv ? activeRemoteEnv.name : 'Local'}</span>
            </button>
          )}
          <Button
            size="icon-sm"
            variant="ghost"
            onClick={onCollapse}
            aria-label="Hide sidebar"
            title="Hide sidebar"
          >
            <PanelLeftClose className="h-4 w-4 text-neutral-500" />
          </Button>
        </div>
      </div>

      {/* Opensource UI WorkspaceSwitcherDropdown + options menu */}
      <div className="px-2.5 pb-2.5">
        <div className="flex items-start gap-1">
          <WorkspaceSwitcherDropdown
            loading={loadingWs}
            emptyLabel={unfiledCount > 0 ? 'Unfiled' : 'No workspace'}
            createLabel="Add workspace…"
            workspaces={workspaceItems}
            onWorkspaceChange={(ws) => {
              onSwitchWorkspace(ws.id);
              onNavigateMobile?.();
            }}
            onCreateWorkspace={onAddWorkspace}
          />

          {currentWorkspace && (
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button
                  size="icon"
                  variant="ghost"
                  className="mt-0.5 h-9 w-8 shrink-0 rounded-lg border border-transparent hover:border-neutral-200 hover:bg-white"
                  aria-label="Workspace options"
                  title="Workspace options"
                >
                  <MoreHorizontal className="h-4 w-4 text-neutral-500" />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                <DropdownMenuItem
                  onSelect={() => {
                    setRenameTarget(currentWorkspace);
                    setRenameValue(currentWorkspace.name);
                  }}
                >
                  <Pencil className="h-3.5 w-3.5 text-neutral-400" />
                  <span>Rename workspace</span>
                </DropdownMenuItem>
                <DropdownMenuItem onSelect={() => setAgentTarget(currentWorkspace)}>
                  <SlidersHorizontal className="h-3.5 w-3.5 text-neutral-400" />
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

      {/* Opensource UI SegmentedToggleButton: Chats / Files / Changes */}
      <div className="px-2.5 pb-2.5">
        <SegmentedToggleButton
          aria-label="Workspace panels"
          size="xs"
          fullWidth
          options={sectionOptions}
          value={sidebarSection}
          onValueChange={(val) => setSidebarSection(val as SidebarSection)}
        />
      </div>

      {/* Section body */}
      {sidebarSection === 'chats' ? (
        <div className="flex min-h-0 flex-1 flex-col">
          <div className="space-y-2 px-2.5 pb-2.5">
            <ThreeDButton
              variant="solid"
              size="sm"
              className="w-full"
              onClick={onNewChat}
            >
              <Plus className="h-3.5 w-3.5" />
              New chat
            </ThreeDButton>

            <SearchInput
              compact
              value={search}
              onChange={(val) => setSearch(val)}
              onClear={() => setSearch('')}
              placeholder="Search chats…"
              label="Search chats in workspace"
            />
          </div>

          <div className="min-h-0 flex-1 overflow-y-auto px-2 pb-2">
            {loadingSessions && (
              <div className="space-y-1.5 px-1 py-1">
                <Skeleton className="h-9 w-full" />
                <Skeleton className="h-9 w-full" />
                <Skeleton className="h-9 w-4/5" />
              </div>
            )}

            {!loadingSessions && filteredHits !== null ? (
              <div className="space-y-0.5">
                {filteredHits.length === 0 ? (
                  <p className="px-2.5 py-6 text-center text-xs text-neutral-400">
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
                      className="block w-full cursor-pointer rounded-lg px-2.5 py-2 text-left transition-colors hover:bg-neutral-100"
                    >
                      <span className="block truncate text-xs font-medium text-neutral-900">{hit.title}</span>
                      <span className="mt-0.5 block truncate text-[0.6875rem] text-neutral-500">{hit.snippet}</span>
                    </button>
                  ))
                )}
              </div>
            ) : (
              !loadingSessions && (
                <>
                  {liveSessions.length === 0 ? (
                    <div className="px-3 py-8 text-center">
                      <p className="text-xs text-neutral-400">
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
                              'group flex items-center gap-1 rounded-lg border px-2 py-1.5 transition-colors',
                              isActive
                                ? 'border-neutral-200 bg-white text-neutral-900'
                                : 'border-transparent text-neutral-700 hover:bg-neutral-100/80 hover:text-neutral-900',
                            )}
                          >
                            <button
                              type="button"
                              onClick={() => {
                                navigate(`/session/${session.id}`);
                                onNavigateMobile?.();
                              }}
                              className="flex min-w-0 flex-1 cursor-pointer items-center gap-2 text-left"
                            >
                              {session.running ? (
                                <span
                                  className="h-2 w-2 shrink-0 animate-pulse rounded-full bg-primary"
                                  title="Running"
                                />
                              ) : (
                                <MessageSquare
                                  className={cn(
                                    'h-3.5 w-3.5 shrink-0',
                                    isActive ? 'text-neutral-900' : 'text-neutral-400',
                                  )}
                                />
                              )}
                              <span className="min-w-0 flex-1">
                                <span className="block truncate text-xs font-medium">{session.title}</span>
                                <span className="block text-[0.6875rem] tabular-nums text-neutral-400">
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
                                className="flex h-6 w-6 cursor-pointer items-center justify-center rounded text-neutral-400 hover:bg-neutral-100 hover:text-neutral-900"
                              >
                                <Archive className="h-3.5 w-3.5" />
                              </button>
                              <button
                                type="button"
                                aria-label={`Delete ${session.title}`}
                                title="Delete chat"
                                onClick={() => setDeleteSessionTarget(session)}
                                className="flex h-6 w-6 cursor-pointer items-center justify-center rounded text-neutral-400 hover:bg-[var(--danger-soft)] hover:text-[var(--danger-text)]"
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
                        className="flex w-full cursor-pointer items-center gap-1.5 rounded-md px-2 py-1 text-xs font-medium text-neutral-500 hover:text-neutral-900"
                      >
                        {archivedOpen ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
                        <span>Archived</span>
                        <span className="ml-auto font-mono text-[0.6875rem] tabular-nums text-neutral-400">
                          {archivedSessions.length}
                        </span>
                      </button>

                      {archivedOpen && (
                        <div className="mt-1 space-y-0.5">
                          {archivedSessions.map((session) => (
                            <div
                              key={session.id}
                              className="group flex items-center gap-1 rounded-lg px-2 py-1.5 text-neutral-500 hover:bg-neutral-100 hover:text-neutral-900"
                            >
                              <button
                                type="button"
                                onClick={() => {
                                  navigate(`/session/${session.id}`);
                                  onNavigateMobile?.();
                                }}
                                className="min-w-0 flex-1 cursor-pointer truncate text-left text-xs"
                              >
                                {session.title}
                              </button>
                              <button
                                type="button"
                                aria-label={`Restore ${session.title}`}
                                title="Restore chat"
                                onClick={() => handleArchive(session, false)}
                                className="flex h-6 w-6 cursor-pointer items-center justify-center rounded opacity-0 group-hover:opacity-100 hover:bg-neutral-200/70 hover:text-neutral-900"
                              >
                                <ArchiveRestore className="h-3.5 w-3.5" />
                              </button>
                              <button
                                type="button"
                                aria-label={`Delete ${session.title}`}
                                title="Delete chat"
                                onClick={() => setDeleteSessionTarget(session)}
                                className="flex h-6 w-6 cursor-pointer items-center justify-center rounded opacity-0 group-hover:opacity-100 hover:bg-[var(--danger-soft)] hover:text-[var(--danger-text)]"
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

      {/* Inbox leads; settings and display controls share a compact utility row. */}
      <div className="shrink-0 border-t border-neutral-200 px-2.5 py-2">
        {showUpdateBanner && (
          <div
            role="status"
            className={cn(
              'mb-1.5 flex items-center gap-1 rounded-lg border transition-colors',
              updateReadyToRestart
                ? 'border-[var(--warning-border)] bg-[var(--warning-soft)] text-[var(--warning-text)]'
                : 'border-[var(--success-border)] bg-[var(--success-soft)] text-[var(--success-text)]',
            )}
          >
            <button
              type="button"
              onClick={() => {
                navigate('/settings?tab=updates');
                onNavigateMobile?.();
              }}
              title={
                updateReadyToRestart
                  ? 'Update installed — open Updates to restart'
                  : isUpdating
                    ? 'Update installing — view progress in Updates'
                    : `Update ${latestUpdateVersion ?? 'available'} — click to open Updates`
              }
              className="flex min-w-0 flex-1 cursor-pointer items-center gap-2 rounded-lg px-2 py-1.5 text-left transition-opacity hover:opacity-85"
            >
              {isUpdating ? (
                <Loader2 className="h-3.5 w-3.5 shrink-0 animate-spin" />
              ) : updateReadyToRestart ? (
                <RotateCw className="h-3.5 w-3.5 shrink-0" />
              ) : (
                <ArrowUpCircle className="h-3.5 w-3.5 shrink-0" />
              )}
              <span className="min-w-0 flex-1">
                <span className="block truncate text-xs font-semibold leading-tight">
                  {isUpdating
                    ? 'Installing update…'
                    : updateReadyToRestart
                      ? 'Restart to update'
                      : latestUpdateVersion
                        ? `Update ${latestUpdateVersion}`
                        : 'Update available'}
                </span>
                <span className="mt-0.5 block truncate text-[0.6875rem] leading-tight opacity-80">
                  {isUpdating
                    ? 'View progress in Updates'
                    : updateReadyToRestart
                      ? `${latestUpdateVersion ?? 'New version'} ready to apply`
                      : 'Click to view & install'}
                </span>
              </span>
              <ChevronRight className="h-3.5 w-3.5 shrink-0 opacity-75" />
            </button>
            {updateAvailable && (
              <button
                type="button"
                onClick={handleDismissUpdate}
                aria-label="Dismiss update notification"
                title="Dismiss"
                className="mr-1 flex h-6 w-6 shrink-0 cursor-pointer items-center justify-center rounded-md opacity-65 transition-opacity hover:bg-black/5 hover:opacity-100 dark:hover:bg-white/10"
              >
                <X className="h-3 w-3" />
              </button>
            )}
          </div>
        )}

        <div className="space-y-1.5">
          <Button
            type="button"
            onClick={() => {
              navigate('/graph');
              onNavigateMobile?.();
            }}
            variant={isGraph ? 'outline' : 'ghost'}
            size="sm"
            aria-current={isGraph ? 'page' : undefined}
            title="Open multi-language code graph explorer"
            className="h-9 w-full justify-start gap-2 rounded-lg px-2.5 text-xs font-medium"
          >
            <span className="flex min-w-0 flex-1 items-center gap-2">
              <Waypoints className="h-4 w-4 shrink-0" />
              <span className="truncate">Code graph</span>
            </span>
          </Button>

          <Button
            type="button"
            onClick={() => {
              navigate('/inbox');
              onNavigateMobile?.();
            }}
            variant={isInbox ? 'outline' : 'ghost'}
            size="sm"
            aria-current={isInbox ? 'page' : undefined}
            title={inboxCount > 0 ? `${inboxCount} waiting in Needs you` : 'Open Needs you'}
            className="h-9 w-full justify-start gap-2 rounded-lg px-2.5 text-xs font-medium"
          >
            <span className="flex min-w-0 flex-1 items-center gap-2">
              <Inbox className="h-4 w-4 shrink-0" />
              <span className="truncate">Needs you</span>
            </span>
            {inboxCount > 0 && (
              <>
                <span
                  className="inline-flex h-5 min-w-5 shrink-0 items-center justify-center rounded-full bg-amber-500 px-1.5 text-[0.625rem] font-semibold leading-none tabular-nums text-white"
                  aria-hidden="true"
                >
                  {inboxCount > 99 ? '99+' : inboxCount}
                </span>
                <span className="sr-only">{inboxCount} waiting</span>
              </>
            )}
          </Button>

          <div className="flex items-center gap-1">
            <Button
              type="button"
              onClick={() => {
                navigate('/settings');
                onNavigateMobile?.();
              }}
              variant={isSettings ? 'outline' : 'ghost'}
              size="sm"
              aria-current={isSettings ? 'page' : undefined}
              className="h-8 min-w-0 flex-1 justify-start gap-2 rounded-lg px-2.5 text-xs font-medium"
            >
              <Settings className="h-4 w-4 shrink-0" />
              <span className="truncate">Settings</span>
              {hasUpdate && (
                <>
                  <span
                    className={cn(
                      'ml-auto h-1.5 w-1.5 shrink-0 rounded-full',
                      updateReadyToRestart ? 'bg-amber-500' : 'bg-emerald-500',
                    )}
                    aria-hidden="true"
                    title={
                      updateReadyToRestart
                        ? 'Restart required to apply update'
                        : latestUpdateVersion
                          ? `Update ${latestUpdateVersion} available`
                          : 'Update available'
                    }
                  />
                  <span className="sr-only">
                    {updateReadyToRestart
                      ? 'Restart required to apply update'
                      : latestUpdateVersion
                        ? `Update ${latestUpdateVersion} available`
                        : 'Update available'}
                  </span>
                </>
              )}
            </Button>

            <div className="flex shrink-0 items-center gap-1">
              <Button
                type="button"
                onClick={toggleDarkLight}
                variant="outline"
                size="icon"
                title={darkSurface ? 'Switch to light theme' : 'Switch to dark theme'}
                aria-label={darkSurface ? 'Switch to light theme' : 'Switch to dark theme'}
                className="h-8 w-8 rounded-lg"
              >
                {darkSurface ? <Sun className="h-3.5 w-3.5" /> : <Moon className="h-3.5 w-3.5" />}
              </Button>
              <Button
                type="button"
                onClick={onOpenCommandPalette}
                variant="outline"
                size="sm"
                title="Command palette (⌘K)"
                aria-label="Open command palette"
                className="h-8 rounded-lg px-2 font-mono text-[0.6875rem] font-medium"
              >
                <CommandIcon className="h-3 w-3" />
                <span aria-hidden="true">K</span>
              </Button>
            </div>
          </div>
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
              <ThreeDButton type="submit" size="sm" disabled={!renameValue.trim()}>
                Save name
              </ThreeDButton>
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

      {/* Delete session confirm with Opensource UI HoldToDeleteButton */}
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
            <HoldToDeleteButton
              key={deleteSessionTarget?.id ?? 'none'}
              size="sm"
              holdMs={700}
              label={deletingSession ? 'Deleting…' : 'Hold to delete'}
              doneLabel="Deleting…"
              disabled={deletingSession || Boolean(deleteSessionTarget?.running)}
              onHoldComplete={() => void handleDeleteSession()}
            />
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </aside>
  );
}
