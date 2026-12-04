import { useEffect } from 'react';
import { useNavigate, useOutletContext } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { AlertCircle, ArrowRight, FolderPlus, MessageSquarePlus, Settings } from 'lucide-react';
import { api } from '@/api/client';
import type { AppShellContext } from '@/components/layout/AppShell';
import { BrandMark } from '@/components/ui/brand-mark';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';

export function HomePage() {
  const navigate = useNavigate();
  const { openAddWorkspace, createNewChat } = useOutletContext<AppShellContext>();

  const { data: sysInfo, isLoading: loadingInfo } = useQuery({
    queryKey: ['system-info'],
    queryFn: api.getSystemInfo,
  });

  const { data: wsData, isLoading: loadingWs } = useQuery({
    queryKey: ['workspaces'],
    queryFn: api.listWorkspaces,
  });

  const { data: sessionsData, isLoading: loadingSessions } = useQuery({
    queryKey: ['sessions'],
    queryFn: () => api.listSessionSummaries(),
  });

  const workspaces = wsData?.workspaces ?? [];
  const liveSessions = (sessionsData?.sessions ?? []).filter((s) => !s.archived);
  const preferredWsId = wsData?.defaultWorkspaceId ?? workspaces[0]?.id ?? null;

  // Auto-open the newest chat in the active workspace when ready
  useEffect(() => {
    if (loadingInfo || loadingWs || loadingSessions) return;
    if (sysInfo?.settingsLoadError) return;
    if (liveSessions.length === 0) return;

    const scoped = preferredWsId
      ? liveSessions.filter((s) => s.workspaceId === preferredWsId)
      : liveSessions;
    const target = (scoped.length > 0 ? scoped : liveSessions).sort((a, b) => b.updatedAt - a.updatedAt)[0];
    if (target) {
      navigate(`/session/${target.id}`, { replace: true });
    }
  }, [loadingInfo, loadingWs, loadingSessions, sysInfo?.settingsLoadError, liveSessions, preferredWsId, navigate]);

  if (loadingInfo || loadingWs || loadingSessions) {
    return (
      <div className="flex flex-1 items-center justify-center p-8">
        <div className="w-full max-w-md space-y-3">
          <Skeleton className="h-7 w-48" />
          <Skeleton className="h-4 w-full" />
          <Skeleton className="h-10 w-40" />
        </div>
      </div>
    );
  }

  const hasProviders = sysInfo?.hasConfiguredProviders ?? false;
  const hasWorkspaces = workspaces.length > 0;

  return (
    <div className="flex flex-1 items-center justify-center overflow-y-auto p-6">
      <div className="w-full max-w-lg space-y-6">
        <div className="flex items-center gap-3">
          <BrandMark size={32} />
          <div>
            <h1 className="text-xl font-semibold tracking-tight text-foreground">Blazorly Harness</h1>
            <p className="text-sm text-muted-foreground">Local agentic coding workbench</p>
          </div>
        </div>

        {sysInfo?.settingsLoadError && (
          <div
            role="alert"
            className="flex items-start gap-2.5 rounded-xl border border-destructive/35 bg-destructive/8 p-4 text-sm text-destructive-text"
          >
            <AlertCircle className="mt-0.5 h-4 w-4 shrink-0" />
            <div className="space-y-1">
              <p className="font-medium">Settings file could not be loaded</p>
              <p className="text-xs opacity-90">{sysInfo.settingsLoadError}</p>
              <p className="font-mono text-xs opacity-80">{sysInfo.settingsFilePath}</p>
            </div>
          </div>
        )}

        <div className="divide-y divide-border overflow-hidden rounded-xl border border-border bg-card">
          {/* Step 1: Provider */}
          <div className="flex items-center justify-between gap-4 p-4">
            <div className="min-w-0">
              <p className="text-sm font-medium text-foreground">
                1. Model provider {hasProviders && <span className="ml-1.5 text-xs font-normal text-success">Configured</span>}
              </p>
              <p className="mt-0.5 text-xs text-muted-foreground">
                Connect OpenAI, Anthropic, DeepSeek, Ollama, LM Studio, or any custom gateway.
              </p>
            </div>
            <Button
              size="sm"
              variant={hasProviders ? 'outline' : 'default'}
              onClick={() => navigate('/settings')}
              className="shrink-0"
            >
              <Settings className="h-3.5 w-3.5" />
              {hasProviders ? 'Manage' : 'Configure'}
            </Button>
          </div>

          {/* Step 2: Workspace */}
          <div className="flex items-center justify-between gap-4 p-4">
            <div className="min-w-0">
              <p className="text-sm font-medium text-foreground">
                2. Project workspace{' '}
                {hasWorkspaces && (
                  <span className="ml-1.5 text-xs font-normal text-success">
                    {workspaces.length} registered
                  </span>
                )}
              </p>
              <p className="mt-0.5 text-xs text-muted-foreground">
                Pick a local folder the agent can read, edit, and run commands inside.
              </p>
            </div>
            <Button
              size="sm"
              variant={hasWorkspaces ? 'outline' : 'default'}
              onClick={openAddWorkspace}
              className="shrink-0"
            >
              <FolderPlus className="h-3.5 w-3.5" />
              Add workspace
            </Button>
          </div>

          {/* Step 3: Start chatting */}
          {hasWorkspaces && (
            <div className="flex items-center justify-between gap-4 bg-muted/25 p-4">
              <div className="min-w-0">
                <p className="text-sm font-medium text-foreground">Ready to work</p>
                <p
                  className="mt-0.5 truncate text-xs text-muted-foreground"
                  title={workspaces.find((w) => w.id === preferredWsId)?.root ?? workspaces[0].root}
                >
                  {workspaces.find((w) => w.id === preferredWsId)?.name ?? workspaces[0].name}
                </p>
              </div>
              <Button size="sm" onClick={() => void createNewChat(preferredWsId ?? undefined)} className="shrink-0">
                <MessageSquarePlus className="h-3.5 w-3.5" />
                New chat
                <ArrowRight className="h-3.5 w-3.5" />
              </Button>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
