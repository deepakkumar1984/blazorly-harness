import { useCallback, useState } from 'react';
import { Outlet, useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowUpCircle, Loader2, PanelLeftOpen, RotateCw, X } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { useEventStream } from '@/api/useEventStream';
import { useUpdateStatus } from '@/api/useUpdateStatus';
import { Button } from '@/components/ui/button';
import { EnvironmentSwitcherDialog } from '@/components/remote/EnvironmentSwitcherDialog';
import { AddWorkspaceDialog } from '@/components/workspace/AddWorkspaceDialog';
import { isDesktopApp } from '@/lib/desktop';
import { cn } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';
import { CommandPalette } from './CommandPalette';
import { Sidebar } from './Sidebar';
import { WorkspaceTabs } from './WorkspaceTabs';

export interface AppShellContext {
  openAddWorkspace: () => void;
  createNewChat: (workspaceId?: string) => Promise<void>;
}

export function AppShell() {
  const { sessionId } = useParams<{ sessionId?: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const sidebarOpen = useWorkspaceStore((s) => s.sidebarOpen);
  const setSidebarOpen = useWorkspaceStore((s) => s.setSidebarOpen);
  const activeWorkspaceId = useWorkspaceStore((s) => s.activeWorkspaceId);
  const setActiveWorkspaceId = useWorkspaceStore((s) => s.setActiveWorkspaceId);

  const [mobileMenuOpen, setMobileMenuOpen] = useState(false);
  const [addWorkspaceOpen, setAddWorkspaceOpen] = useState(false);
  const [paletteOpen, setPaletteOpen] = useState(false);
  const [envDialogOpen, setEnvDialogOpen] = useState(false);

  const connectionState = useEventStream(sessionId);
  const {
    hasUpdate,
    isReadyToRestart: updateReadyToRestart,
    isUpdating,
    latestVersion: latestUpdateVersion,
  } = useUpdateStatus();

  const { data: wsData } = useQuery({
    queryKey: ['workspaces'],
    queryFn: api.listWorkspaces,
  });

  const { data: sessionsData } = useQuery({
    queryKey: ['sessions'],
    queryFn: () => api.listSessionSummaries(),
  });

  const createNewChat = useCallback(
    async (explicitWorkspaceId?: string) => {
      const targetWsId =
        explicitWorkspaceId ??
        (activeWorkspaceId && activeWorkspaceId !== 'unfiled' ? activeWorkspaceId : undefined) ??
        wsData?.defaultWorkspaceId ??
        wsData?.workspaces[0]?.id;

      if (!targetWsId) {
        setAddWorkspaceOpen(true);
        return;
      }

      try {
        await api.setDefaultWorkspace(targetWsId);
        const created = await api.createSession(targetWsId);
        setActiveWorkspaceId(targetWsId);
        await queryClient.invalidateQueries({ queryKey: ['sessions'] });
        navigate(`/session/${created.id}`);
        setMobileMenuOpen(false);
      } catch (err) {
        toast.error(err instanceof Error ? err.message : 'Could not start a new chat.');
      }
    },
    [activeWorkspaceId, navigate, queryClient, setActiveWorkspaceId, wsData],
  );

  const handleSwitchWorkspace = useCallback(
    async (workspaceId: string) => {
      setActiveWorkspaceId(workspaceId);
      const sessions = sessionsData?.sessions ?? [];
      const latest = sessions
        .filter((s) => s.workspaceId === workspaceId && !s.archived)
        .sort((a, b) => b.updatedAt - a.updatedAt)[0];

      if (workspaceId !== 'unfiled') {
        try {
          await api.setDefaultWorkspace(workspaceId);
        } catch {
          // non-fatal
        }
      }

      if (latest) {
        navigate(`/session/${latest.id}`);
      } else if (workspaceId !== 'unfiled') {
        await createNewChat(workspaceId);
      }
    },
    [createNewChat, navigate, sessionsData?.sessions, setActiveWorkspaceId],
  );

  const handleWorkspaceAdded = useCallback(
    async (ws: { id: string }, startChat: boolean) => {
      setActiveWorkspaceId(ws.id);
      if (startChat) {
        await createNewChat(ws.id);
      }
    },
    [createNewChat, setActiveWorkspaceId],
  );

  return (
    <div
      className="app-shell flex h-[100dvh] w-screen overflow-hidden bg-background text-foreground"
      data-desktop={isDesktopApp() ? 'true' : undefined}
    >
      {/* Desktop sidebar */}
      {sidebarOpen && (
        <div className="hidden h-full w-[17rem] shrink-0 md:block">
          <Sidebar
            activeSessionId={sessionId}
            connectionState={connectionState}
            onNewChat={() => void createNewChat()}
            onAddWorkspace={() => setAddWorkspaceOpen(true)}
            onSwitchWorkspace={(id) => void handleSwitchWorkspace(id)}
            onOpenCommandPalette={() => setPaletteOpen(true)}
            onOpenEnvironments={() => setEnvDialogOpen(true)}
            onCollapse={() => setSidebarOpen(false)}
          />
        </div>
      )}

      {/* Mobile slide-over drawer */}
      {mobileMenuOpen && (
        <div className="fixed inset-0 z-40 flex md:hidden">
          <div
            className="fixed inset-0 bg-black/35 backdrop-blur-[2px] dark:bg-black/60"
            onClick={() => setMobileMenuOpen(false)}
          />
          <div className="relative z-10 h-full w-[18rem] max-w-[85vw] shadow-[var(--shadow-lg)]">
            <Sidebar
              activeSessionId={sessionId}
              connectionState={connectionState}
              onNewChat={() => void createNewChat()}
              onAddWorkspace={() => {
                setMobileMenuOpen(false);
                setAddWorkspaceOpen(true);
              }}
              onSwitchWorkspace={(id) => void handleSwitchWorkspace(id)}
              onOpenCommandPalette={() => {
                setMobileMenuOpen(false);
                setPaletteOpen(true);
              }}
              onOpenEnvironments={() => {
                setMobileMenuOpen(false);
                setEnvDialogOpen(true);
              }}
              onCollapse={() => setMobileMenuOpen(false)}
              onNavigateMobile={() => setMobileMenuOpen(false)}
            />
            <button
              type="button"
              aria-label="Close navigation menu"
              onClick={() => setMobileMenuOpen(false)}
              className="absolute -right-10 top-2.5 flex h-8 w-8 items-center justify-center rounded-lg border border-neutral-200 bg-white text-neutral-700 shadow-sm"
            >
              <X className="h-4 w-4" />
            </button>
          </div>
        </div>
      )}

      {/* Main canvas */}
      <div className="flex min-w-0 flex-1 flex-col overflow-hidden bg-background">
        <div className="flex items-center">
          {!sidebarOpen && (
            <div className="hidden h-9 items-center gap-1 border-b border-r border-neutral-200 bg-neutral-50 px-1.5 md:flex">
              <Button
                size="icon-sm"
                variant="ghost"
                onClick={() => setSidebarOpen(true)}
                aria-label="Show sidebar"
                title="Show sidebar"
              >
                <PanelLeftOpen className="h-4 w-4 text-neutral-500" />
              </Button>
              {(hasUpdate || isUpdating) && (
                <button
                  type="button"
                  onClick={() => navigate('/settings?tab=updates')}
                  title={
                    updateReadyToRestart
                      ? 'Update installed — open Updates to restart'
                      : isUpdating
                        ? 'Update installing — view progress in Updates'
                        : `Update ${latestUpdateVersion ?? ''} available — open Updates`.trim()
                  }
                  className={cn(
                    'inline-flex h-6 cursor-pointer items-center gap-1 rounded-md border px-2 text-[0.6875rem] font-medium transition-opacity hover:opacity-85',
                    updateReadyToRestart
                      ? 'border-[var(--warning-border)] bg-[var(--warning-soft)] text-[var(--warning-text)]'
                      : 'border-[var(--success-border)] bg-[var(--success-soft)] text-[var(--success-text)]',
                  )}
                >
                  {isUpdating ? (
                    <Loader2 className="h-3 w-3 animate-spin" />
                  ) : updateReadyToRestart ? (
                    <RotateCw className="h-3 w-3" />
                  ) : (
                    <ArrowUpCircle className="h-3 w-3" />
                  )}
                  <span>
                    {updateReadyToRestart
                      ? 'Restart'
                      : isUpdating
                        ? 'Updating…'
                        : latestUpdateVersion
                          ? `Update ${latestUpdateVersion}`
                          : 'Update'}
                  </span>
                </button>
              )}
            </div>
          )}
          <div className="flex h-9 items-center border-b border-r border-neutral-200 bg-neutral-50 px-1.5 md:hidden">
            <Button
              size="icon-sm"
              variant="ghost"
              onClick={() => setMobileMenuOpen(true)}
              aria-label="Open navigation menu"
              className="relative"
            >
              <PanelLeftOpen className="h-4 w-4 text-neutral-500" />
              {hasUpdate && (
                <span
                  className={cn(
                    'absolute top-1.5 right-1.5 h-1.5 w-1.5 rounded-full',
                    updateReadyToRestart ? 'bg-amber-500' : 'bg-emerald-500',
                  )}
                />
              )}
            </Button>
          </div>
          <div className="min-w-0 flex-1">
            <WorkspaceTabs onNewChat={() => void createNewChat()} />
          </div>
        </div>

        <main className="relative flex min-h-0 flex-1 flex-col overflow-hidden">
          <Outlet
            context={
              {
                openAddWorkspace: () => setAddWorkspaceOpen(true),
                createNewChat,
              } satisfies AppShellContext
            }
          />
        </main>
      </div>

      <AddWorkspaceDialog
        open={addWorkspaceOpen}
        onOpenChange={setAddWorkspaceOpen}
        onAdded={(ws, startChat) => void handleWorkspaceAdded(ws, startChat)}
      />

      <CommandPalette
        open={paletteOpen}
        onOpenChange={setPaletteOpen}
        onNewChat={() => void createNewChat()}
        onAddWorkspace={() => setAddWorkspaceOpen(true)}
        onSwitchWorkspace={(id) => void handleSwitchWorkspace(id)}
        onOpenEnvironments={() => setEnvDialogOpen(true)}
      />

      <EnvironmentSwitcherDialog open={envDialogOpen} onOpenChange={setEnvDialogOpen} />
    </div>
  );
}
