import { useEffect } from 'react';
import { useNavigate, useOutletContext } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { ArrowRight, Check, FolderPlus, Globe, MessageSquarePlus, Settings } from 'lucide-react';
import { api } from '@/api/client';
import type { AppShellContext } from '@/components/layout/AppShell';
import {
  DepthOutlineButton,
  DotGridPattern,
  KeyboardShortcutsCard,
  SpinLoader,
  SystemAlertBanner,
  ThreeDButton,
} from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { BrandMark } from '@/components/ui/brand-mark';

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
      <DotGridPattern className="flex flex-1 items-center justify-center p-8">
        <div className="flex items-center gap-3 rounded-xl border border-neutral-200 bg-white px-5 py-3.5">
          <SpinLoader size="sm" label="Loading workbench" />
          <span className="text-sm text-neutral-600">Loading workbench…</span>
        </div>
      </DotGridPattern>
    );
  }

  const hasProviders = sysInfo?.hasConfiguredProviders ?? false;
  const hasWorkspaces = workspaces.length > 0;
  const preferredWorkspace = workspaces.find((w) => w.id === preferredWsId) ?? workspaces[0];

  return (
    <DotGridPattern className="flex flex-1 items-center justify-center overflow-y-auto p-6">
      <div className="w-full max-w-3xl space-y-6">
        {/* Editorial header — Instrument Serif display + Geist subtitle */}
        <div className="flex items-center gap-3.5">
          <BrandMark size={34} />
          <div>
            <h1 className="font-serif text-3xl leading-tight font-normal text-neutral-900">
              Blazorly Harness
            </h1>
            <p className="text-sm text-neutral-500">
              Local agentic coding workbench — clean, quiet, copy-ready craft.
            </p>
          </div>
        </div>

        {sysInfo?.settingsLoadError && (
          <SystemAlertBanner
            tone="danger"
            appName="Settings"
            title="Settings file could not be loaded"
            description={
              <div className="space-y-0.5">
                <p>{sysInfo.settingsLoadError}</p>
                <p className="font-mono text-[0.6875rem] text-neutral-500">{sysInfo.settingsFilePath}</p>
              </div>
            }
          />
        )}

        <div className="grid items-start gap-5 md:grid-cols-[1fr_17.5rem]">
          {/* Setup checklist card */}
          <div className="divide-y divide-neutral-100 overflow-hidden rounded-2xl border border-neutral-200 bg-white">
            {/* Step 1: Provider */}
            <div className="flex items-center justify-between gap-4 p-4">
              <div className="min-w-0">
                <div className="flex items-center gap-2">
                  <span className="flex size-5 shrink-0 items-center justify-center rounded-md border border-neutral-200 bg-neutral-50 font-mono text-[0.6875rem] text-neutral-600">
                    {hasProviders ? <Check className="h-3 w-3 text-emerald-600" strokeWidth={2.5} /> : '1'}
                  </span>
                  <p className="text-sm font-medium text-neutral-900">Model provider</p>
                  {hasProviders && <Badge variant="success">Configured</Badge>}
                </div>
                <p className="mt-1 pl-7 text-xs text-neutral-500">
                  Connect OpenAI, Anthropic, DeepSeek, Ollama, LM Studio, or any custom gateway.
                </p>
              </div>
              {hasProviders ? (
                <DepthOutlineButton size="sm" onClick={() => navigate('/settings')} className="shrink-0">
                  <Settings className="h-3.5 w-3.5" />
                  Manage
                </DepthOutlineButton>
              ) : (
                <ThreeDButton size="sm" onClick={() => navigate('/settings')} className="shrink-0">
                  <Settings className="h-3.5 w-3.5" />
                  Configure
                </ThreeDButton>
              )}
            </div>

            {/* Step 2: Workspace */}
            <div className="flex items-center justify-between gap-4 p-4">
              <div className="min-w-0">
                <div className="flex items-center gap-2">
                  <span className="flex size-5 shrink-0 items-center justify-center rounded-md border border-neutral-200 bg-neutral-50 font-mono text-[0.6875rem] text-neutral-600">
                    {hasWorkspaces ? <Check className="h-3 w-3 text-emerald-600" strokeWidth={2.5} /> : '2'}
                  </span>
                  <p className="text-sm font-medium text-neutral-900">Project workspace</p>
                  {hasWorkspaces && (
                    <Badge variant="success">{workspaces.length} registered</Badge>
                  )}
                </div>
                <p className="mt-1 pl-7 text-xs text-neutral-500">
                  Pick a local folder the agent can read, edit, and run commands inside.
                </p>
              </div>
              {hasWorkspaces ? (
                <DepthOutlineButton size="sm" onClick={openAddWorkspace} className="shrink-0">
                  <FolderPlus className="h-3.5 w-3.5" />
                  Add workspace
                </DepthOutlineButton>
              ) : (
                <ThreeDButton size="sm" onClick={openAddWorkspace} className="shrink-0">
                  <FolderPlus className="h-3.5 w-3.5" />
                  Add workspace
                </ThreeDButton>
              )}
            </div>

            {/* Step 3: Background Service & Domain */}
            <div className="flex items-center justify-between gap-4 p-4">
              <div className="min-w-0">
                <div className="flex items-center gap-2">
                  <span className="flex size-5 shrink-0 items-center justify-center rounded-md border border-neutral-200 bg-neutral-50 font-mono text-[0.6875rem] text-neutral-600">
                    3
                  </span>
                  <p className="text-sm font-medium text-neutral-900">Background service &amp; domain</p>
                </div>
                <p className="mt-1 pl-7 text-xs text-neutral-500">
                  Run Blazorly always-on in the background, connect a custom HTTPS domain, and pair Mobile.
                </p>
              </div>
              <DepthOutlineButton
                size="sm"
                onClick={() => navigate('/settings?tab=remote')}
                className="shrink-0"
              >
                <Globe className="h-3.5 w-3.5" />
                Setup server
              </DepthOutlineButton>
            </div>

            {/* Step 4: Start chatting */}
            {hasWorkspaces && preferredWorkspace && (
              <div className="flex items-center justify-between gap-4 bg-neutral-50/80 p-4">
                <div className="min-w-0">
                  <p className="text-sm font-medium text-neutral-900">Ready to work</p>
                  <p
                    className="mt-0.5 truncate font-mono text-[0.6875rem] text-neutral-500"
                    title={preferredWorkspace.root}
                  >
                    {preferredWorkspace.name} · {preferredWorkspace.root}
                  </p>
                </div>
                <ThreeDButton
                  size="sm"
                  onClick={() => void createNewChat(preferredWsId ?? undefined)}
                  className="shrink-0"
                >
                  <MessageSquarePlus className="h-3.5 w-3.5" />
                  New chat
                  <ArrowRight className="h-3.5 w-3.5" />
                </ThreeDButton>
              </div>
            )}
          </div>

          {/* Opensource UI KeyboardShortcutsCard */}
          <KeyboardShortcutsCard
            title="Workbench keys"
            hint="Press ⌘K anywhere"
            shortcuts={[
              { keys: ['⌘', 'K'], label: 'Command palette' },
              { keys: ['Ctrl', '`'], label: 'Terminal dock' },
              { keys: ['@'], label: 'Mention file' },
              { keys: ['/'], label: 'Slash commands' },
              { keys: ['⌘', 'S'], label: 'Save changes' },
            ]}
          />
        </div>
      </div>
    </DotGridPattern>
  );
}
