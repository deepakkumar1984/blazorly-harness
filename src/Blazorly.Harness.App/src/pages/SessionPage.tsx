import { useEffect, useState } from 'react';
import { useNavigate, useOutletContext, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertCircle, MessageSquarePlus, RefreshCw } from 'lucide-react';
import { toast } from 'sonner';
import { api, ApiError } from '@/api/client';
import { ChatStatusBar } from '@/components/chat/ChatStatusBar';
import { ChangeReceiptView } from '@/components/chat/ChangeReceiptView';
import { Composer } from '@/components/chat/Composer';
import { InteractionPanel } from '@/components/chat/InteractionPanel';
import { MessageList } from '@/components/chat/MessageList';
import { MarkdownWorkspaceScope } from '@/components/chat/MarkdownView';
import { QueueBar } from '@/components/chat/QueueBar';
import { SessionHeader } from '@/components/chat/SessionHeader';
import { SessionRightRail } from '@/components/chat/SessionRightRail';
import { BottomDock } from '@/components/dock/BottomDock';
import { CodeWorkspace } from '@/components/editor/CodeWorkspace';
import type { AppShellContext } from '@/components/layout/AppShell';
import { TrajectoryView } from '@/components/trajectory/TrajectoryView';
import { DepthOutlineButton, SpinLoader, ThreeDButton } from '@/components/opensource-ui';
import { Skeleton } from '@/components/ui/skeleton';
import { useWorkspaceStore } from '@/stores/workspace';

export function SessionPage() {
  const { sessionId = '' } = useParams<{ sessionId: string }>();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { createNewChat } = useOutletContext<AppShellContext>();

  const sessionView = useWorkspaceStore((s) => s.sessionView);
  const rightRailOpen = useWorkspaceStore((s) => s.rightRailOpen);
  const dockOpen = useWorkspaceStore((s) => s.dockOpen);
  const setDockOpen = useWorkspaceStore((s) => s.setDockOpen);
  const openDockTab = useWorkspaceStore((s) => s.openDockTab);
  const openChatTab = useWorkspaceStore((s) => s.openChatTab);
  const setActiveWorkspaceId = useWorkspaceStore((s) => s.setActiveWorkspaceId);

  const [take, setTake] = useState(200);

  useEffect(() => {
    setTake(200);
  }, [sessionId]);

  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.ctrlKey && !e.metaKey && !e.altKey && e.key === '`') {
        e.preventDefault();
        if (useWorkspaceStore.getState().dockOpen) {
          setDockOpen(false);
        } else {
          openDockTab('terminal');
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [setDockOpen, openDockTab]);

  const {
    data: snapshot,
    isLoading,
    error,
    refetch,
  } = useQuery({
    queryKey: ['session', sessionId, take],
    queryFn: () => api.getSessionSnapshot(sessionId, take),
    enabled: sessionId.length > 0,
    retry: (count, err) => !(err instanceof ApiError && err.status === 404) && count < 2,
    refetchInterval: (query) => {
      const data = query.state.data;
      if (!data) return false;
      return data.running || data.compacting || data.delegations.some((d) => d.isInProgress) ? 1500 : false;
    },
  });

  useEffect(() => {
    if (!snapshot) return;
    openChatTab(snapshot.id, snapshot.title, snapshot.workspaceId);
    if (snapshot.workspaceId) setActiveWorkspaceId(snapshot.workspaceId);
    document.title = `${snapshot.title} · Blazorly Harness`;
  }, [snapshot?.id, snapshot?.title, snapshot?.workspaceId, openChatTab, setActiveWorkspaceId]);

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ['session', sessionId] });
    void queryClient.invalidateQueries({ queryKey: ['sessions'] });
  };

  const handleStop = async () => {
    try {
      await api.cancelSession(sessionId);
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not stop active turn');
    }
  };

  const handleForkAt = async (seq: number) => {
    try {
      const child = await api.forkSession(sessionId, seq);
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      toast.success('Forked chat from turn');
      navigate(`/session/${child.id}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Fork failed');
    }
  };

  if (isLoading) {
    return (
      <div className="flex flex-1 flex-col bg-background">
        <div className="flex h-12 items-center justify-between border-b border-neutral-200 px-4">
          <div className="flex items-center gap-2.5">
            <SpinLoader size="xs" label="Loading session" />
            <Skeleton className="h-4 w-44" />
          </div>
          <div className="flex gap-2">
            <Skeleton className="h-7 w-28" />
            <Skeleton className="h-7 w-20" />
          </div>
        </div>
        <div className="mx-auto w-full max-w-[76ch] flex-1 space-y-4 p-6">
          <Skeleton className="ml-auto h-12 w-2/3 rounded-2xl" />
          <Skeleton className="h-24 w-full rounded-xl" />
          <Skeleton className="h-10 w-3/4 rounded-xl" />
        </div>
      </div>
    );
  }

  if (error || !snapshot) {
    const isNotFound = error instanceof ApiError && error.status === 404;
    return (
      <div className="flex flex-1 items-center justify-center bg-neutral-50 p-6">
        <div className="max-w-md space-y-4 rounded-2xl border border-neutral-200 bg-white p-6 text-center">
          <AlertCircle className="mx-auto h-7 w-7 text-neutral-400" />
          <div className="space-y-1">
            <h1 className="font-serif text-2xl font-normal text-neutral-900">
              {isNotFound ? 'Session not found' : 'Could not load session'}
            </h1>
            <p className="text-sm text-neutral-500">
              {isNotFound
                ? `Session ${sessionId} no longer exists on this machine.`
                : error instanceof Error
                  ? error.message
                  : 'An unexpected error occurred.'}
            </p>
          </div>
          <div className="flex items-center justify-center gap-2">
            {!isNotFound && (
              <DepthOutlineButton size="sm" onClick={() => void refetch()}>
                <RefreshCw className="h-3.5 w-3.5" />
                Retry
              </DepthOutlineButton>
            )}
            <ThreeDButton size="sm" onClick={() => void createNewChat()}>
              <MessageSquarePlus className="h-3.5 w-3.5" />
              New chat
            </ThreeDButton>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      <SessionHeader snapshot={snapshot} onRefresh={refresh} />

      {sessionView === 'chat' ? (
        <div className="flex min-h-0 flex-1 overflow-hidden">
          <div className="flex min-w-0 flex-1 flex-col overflow-hidden">
            <MarkdownWorkspaceScope sessionId={snapshot.id} workspaceId={snapshot.workspaceId}>
              <MessageList
                key={snapshot.id}
                nodes={snapshot.nodes}
                hiddenCount={snapshot.hiddenCount}
                running={snapshot.running}
                workspaceName={snapshot.workspaceName}
                onLoadEarlier={() => setTake((t) => t + 150)}
                onForkAt={snapshot.running ? undefined : (seq) => void handleForkAt(seq)}
              />
              <ChatStatusBar snapshot={snapshot} onRefresh={refresh} />

              <InteractionPanel interactions={snapshot.pendingInteractions} onAnswered={refresh} />
            </MarkdownWorkspaceScope>

            <QueueBar
              sessionId={snapshot.id}
              nextTurn={snapshot.queue.nextTurn}
              nextStep={snapshot.queue.nextStep}
              onMutated={refresh}
            />

            <Composer
              sessionId={snapshot.id}
              running={snapshot.running}
              compacting={snapshot.compacting}
              hasModelRoute={snapshot.route.hasModelRoute}
              onSent={refresh}
              onStop={() => void handleStop()}
            />
          </div>

          {rightRailOpen && (
            <SessionRightRail
              sessionId={snapshot.id}
              todos={snapshot.todos}
              delegations={snapshot.delegations}
              onMutated={refresh}
            />
          )}
        </div>
      ) : sessionView === 'trajectory' ? (
        <TrajectoryView sessionId={snapshot.id} running={snapshot.running} />
      ) : sessionView === 'receipt' ? (
        <ChangeReceiptView sessionId={snapshot.id} running={snapshot.running} />
      ) : (
        <CodeWorkspace />
      )}

      {dockOpen && <BottomDock sessionId={snapshot.id} workspaceId={snapshot.workspaceId} />}
    </div>
  );
}
