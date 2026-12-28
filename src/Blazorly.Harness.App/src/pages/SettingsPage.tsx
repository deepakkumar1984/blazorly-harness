import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowLeft,
  Cpu,
  CircleDollarSign,
  Database,
  Download,
  Globe,
  Loader2,
  MessageSquareText,
  Palette,
  RotateCcw,
  Save,
  Server,
  Shield,
  Wrench,
  Plug,
  Zap,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { SettingsSnapshot } from '@/api/types';
import { useUpdateStatus } from '@/api/useUpdateStatus';
import { AnswersSection } from '@/components/settings/AnswersSection';
import { AppearanceSection } from '@/components/settings/AppearanceSection';
import { CapabilitiesSection, type CapabilitiesDraft } from '@/components/settings/CapabilitiesSection';
import { ContextSection, type ContextDraft } from '@/components/settings/ContextSection';
import { ProvidersSection } from '@/components/settings/ProvidersSection';
import { RemoteSection } from '@/components/settings/RemoteSection';
import { SandboxSection, type SandboxDraft } from '@/components/settings/SandboxSection';
import { ServicesSection } from '@/components/settings/ServicesSection';
import { McpSection } from '@/components/settings/McpSection';
import { TokenSaverSection, type TokenSaverDraft } from '@/components/settings/TokenSaverSection';
import { UpdatesSection } from '@/components/settings/UpdatesSection';
import { PortfolioSection } from '@/components/settings/PortfolioSection';
import { SystemAlertBanner, ThreeDButton } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { cn } from '@/lib/utils';

type SettingsTabId =
  | 'providers'
  | 'remote'
  | 'services'
  | 'answers'
  | 'tokensaver'
  | 'context'
  | 'capabilities'
  | 'mcp'
  | 'sandbox'
  | 'appearance'
  | 'portfolio'
  | 'updates';

const SETTINGS_TABS: { id: SettingsTabId; label: string; icon: typeof Cpu }[] = [
  { id: 'providers', label: 'Providers', icon: Cpu },
  { id: 'remote', label: 'Remote access', icon: Globe },
  { id: 'services', label: 'Remote services', icon: Server },
  { id: 'answers', label: 'Answers', icon: MessageSquareText },
  { id: 'tokensaver', label: 'Token saver', icon: Zap },
  { id: 'context', label: 'Sessions & context', icon: Database },
  { id: 'capabilities', label: 'Capabilities', icon: Wrench },
  { id: 'mcp', label: 'MCP servers', icon: Plug },
  { id: 'sandbox', label: 'Permissions & sandbox', icon: Shield },
  { id: 'appearance', label: 'Appearance', icon: Palette },
  { id: 'portfolio', label: 'Portfolio & cost', icon: CircleDollarSign },
  { id: 'updates', label: 'Updates', icon: Download },
];

interface SettingsDraft {
  answerStyle: string;
  tokenSaver: TokenSaverDraft;
  context: ContextDraft;
  capabilities: CapabilitiesDraft;
  sandbox: SandboxDraft;
}

function buildDraftFromSnapshot(s: SettingsSnapshot): SettingsDraft {
  return {
    answerStyle: s.answers.answerStyle,
    tokenSaver: {
      toolOutput: s.tokenSaver.toolOutput,
      terseOutput: s.tokenSaver.terseOutput,
      minimalCode: s.tokenSaver.minimalCode,
      headroom: s.tokenSaver.headroom,
      headroomUrl: s.tokenSaver.headroomUrl,
    },
    context: {
      persistence: s.context.persistence,
      contextWindowTokens: s.context.contextWindowTokens,
      maxOutputTokens: s.context.maxOutputTokens,
      compactionThreshold: s.context.compactionThreshold,
      compactionPrunerChars: s.context.compactionPrunerChars,
      spillThresholdChars: s.context.spillThresholdChars,
      firstByteTimeoutSeconds: s.context.firstByteTimeoutSeconds,
      telemetryEnabled: s.context.telemetryEnabled,
    },
    capabilities: {
      defaultEnabledTools: s.capabilities.defaultEnabledTools ? new Set(s.capabilities.defaultEnabledTools) : null,
      toggles: { ...s.capabilities.toggles },
      webSearchBackend: s.capabilities.webSearchBackend,
      tavilyApiKey: undefined,
      braveApiKey: undefined,
    },
    sandbox: {
      mode: s.sandbox.mode,
      failClosedWhenUnsupported: s.sandbox.failClosedWhenUnsupported,
      enableE2b: s.sandbox.enableE2b,
      e2bApiKey: undefined,
      e2bTemplate: s.sandbox.e2bTemplate,
      e2bBaseUrl: s.sandbox.e2bBaseUrl,
    },
  };
}

function setsEqual(a: Set<string> | null, b: string[] | null | undefined): boolean {
  const bSet = b ? new Set(b) : null;
  if (a === null && bSet === null) return true;
  if (a === null || bSet === null) return false;
  if (a.size !== bSet.size) return false;
  for (const item of a) {
    if (!bSet.has(item)) return false;
  }
  return true;
}

function normalizeTab(raw: string | null): SettingsTabId {
  if (!raw) return 'providers';
  const lower = raw.toLowerCase();
  if (lower === 'provider' || lower === 'custom') return 'providers';
  if (lower === 'domain' || lower === 'server') return 'remote';
  if (SETTINGS_TABS.some((t) => t.id === lower)) return lower as SettingsTabId;
  return 'providers';
}

export function SettingsPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();

  const activeTab = normalizeTab(searchParams.get('tab'));

  const selectTab = (id: SettingsTabId) => {
    setSearchParams({ tab: id }, { replace: true });
  };

  const { data: settings, isLoading, error, refetch } = useQuery({
    queryKey: ['settings'],
    queryFn: api.getSettings,
  });

  const { hasUpdate, isReadyToRestart: updateReadyToRestart } = useUpdateStatus();

  const [draft, setDraft] = useState<SettingsDraft | null>(null);
  const [saving, setSaving] = useState(false);

  // Track per-section unsaved edits so the nav rail highlights exactly which tabs have changes
  const dirtyTabs = useMemo(() => {
    const dirty = new Set<SettingsTabId>();
    if (!settings || !draft) return dirty;
    if (draft.answerStyle !== settings.answers.answerStyle) dirty.add('answers');

    const ts = draft.tokenSaver;
    if (
      ts.toolOutput !== settings.tokenSaver.toolOutput ||
      ts.terseOutput !== settings.tokenSaver.terseOutput ||
      ts.minimalCode !== settings.tokenSaver.minimalCode ||
      ts.headroom !== settings.tokenSaver.headroom ||
      ts.headroomUrl.trim() !== settings.tokenSaver.headroomUrl.trim()
    ) {
      dirty.add('tokensaver');
    }

    const ctx = draft.context;
    if (
      ctx.persistence !== settings.context.persistence ||
      ctx.contextWindowTokens !== settings.context.contextWindowTokens ||
      ctx.maxOutputTokens !== settings.context.maxOutputTokens ||
      Math.abs(ctx.compactionThreshold - settings.context.compactionThreshold) > 0.001 ||
      ctx.compactionPrunerChars !== settings.context.compactionPrunerChars ||
      ctx.spillThresholdChars !== settings.context.spillThresholdChars ||
      ctx.firstByteTimeoutSeconds !== settings.context.firstByteTimeoutSeconds ||
      ctx.telemetryEnabled !== settings.context.telemetryEnabled
    ) {
      dirty.add('context');
    }

    const cap = draft.capabilities;
    if (
      !setsEqual(cap.defaultEnabledTools, settings.capabilities.defaultEnabledTools) ||
      cap.webSearchBackend !== settings.capabilities.webSearchBackend ||
      cap.tavilyApiKey !== undefined ||
      cap.braveApiKey !== undefined ||
      Object.entries(cap.toggles).some(([k, v]) => settings.capabilities.toggles[k] !== v)
    ) {
      dirty.add('capabilities');
    }

    const sb = draft.sandbox;
    if (
      sb.mode !== settings.sandbox.mode ||
      sb.failClosedWhenUnsupported !== settings.sandbox.failClosedWhenUnsupported ||
      sb.enableE2b !== settings.sandbox.enableE2b ||
      sb.e2bApiKey !== undefined ||
      sb.e2bTemplate.trim() !== settings.sandbox.e2bTemplate.trim() ||
      sb.e2bBaseUrl.trim() !== settings.sandbox.e2bBaseUrl.trim()
    ) {
      dirty.add('sandbox');
    }

    return dirty;
  }, [settings, draft]);

  const isDirty = dirtyTabs.size > 0;

  const isDirtyRef = useRef(false);
  isDirtyRef.current = isDirty;

  useEffect(() => {
    if (!settings) return;
    if (!draft || !isDirtyRef.current) {
      setDraft(buildDraftFromSnapshot(settings));
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [settings]);

  useEffect(() => {
    document.title = 'Settings · Blazorly Harness';
  }, []);

  const handleDiscard = () => {
    if (!settings) return;
    setDraft(buildDraftFromSnapshot(settings));
    toast.info('Reverted unsaved changes');
  };

  const handleSave = useCallback(async () => {
    if (!settings || !draft || !isDirty) return;
    setSaving(true);
    try {
      const togglesChanged = Object.entries(draft.capabilities.toggles).some(
        ([k, v]) => settings.capabilities.toggles[k] !== v,
      );
      const needsRestart =
        togglesChanged ||
        draft.context.persistence !== settings.context.persistence ||
        draft.capabilities.webSearchBackend !== settings.capabilities.webSearchBackend ||
        draft.capabilities.tavilyApiKey !== undefined ||
        draft.capabilities.braveApiKey !== undefined ||
        draft.sandbox.enableE2b !== settings.sandbox.enableE2b ||
        draft.sandbox.e2bApiKey !== undefined ||
        draft.sandbox.e2bTemplate.trim() !== settings.sandbox.e2bTemplate.trim() ||
        draft.sandbox.e2bBaseUrl.trim() !== settings.sandbox.e2bBaseUrl.trim();

      const updated = await api.updateSettings({
        answerStyle: draft.answerStyle,
        tokenSaver: {
          toolOutput: draft.tokenSaver.toolOutput,
          terseOutput: draft.tokenSaver.terseOutput,
          minimalCode: draft.tokenSaver.minimalCode,
          headroom: draft.tokenSaver.headroom,
          headroomUrl: draft.tokenSaver.headroomUrl.trim(),
        },
        context: {
          persistence: draft.context.persistence,
          contextWindowTokens: draft.context.contextWindowTokens,
          maxOutputTokens: draft.context.maxOutputTokens,
          compactionThreshold: draft.context.compactionThreshold,
          compactionPrunerChars: draft.context.compactionPrunerChars,
          spillThresholdChars: draft.context.spillThresholdChars,
          firstByteTimeoutSeconds: draft.context.firstByteTimeoutSeconds,
          telemetryEnabled: draft.context.telemetryEnabled,
        },
        capabilities: {
          resetDefaultEnabledTools: draft.capabilities.defaultEnabledTools === null,
          defaultEnabledTools: draft.capabilities.defaultEnabledTools
            ? Array.from(draft.capabilities.defaultEnabledTools)
            : undefined,
          toggles: draft.capabilities.toggles,
          webSearchBackend: draft.capabilities.webSearchBackend,
          tavilyApiKey: draft.capabilities.tavilyApiKey,
          braveApiKey: draft.capabilities.braveApiKey,
        },
        sandbox: {
          mode: draft.sandbox.mode,
          failClosedWhenUnsupported: draft.sandbox.failClosedWhenUnsupported,
          enableE2b: draft.sandbox.enableE2b,
          e2bApiKey: draft.sandbox.e2bApiKey,
          e2bTemplate: draft.sandbox.e2bTemplate.trim(),
          e2bBaseUrl: draft.sandbox.e2bBaseUrl.trim(),
        },
      });

      queryClient.setQueryData(['settings'], updated);
      setDraft(buildDraftFromSnapshot(updated));
      void queryClient.invalidateQueries({ queryKey: ['tools-list'] });
      void queryClient.invalidateQueries({ queryKey: ['session'] });

      if (needsRestart) {
        toast.success('Settings saved — restart in Updates to apply engine changes');
      } else {
        toast.success('Settings saved');
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to save settings');
    } finally {
      setSaving(false);
    }
  }, [settings, draft, isDirty, queryClient]);

  // Mod+S shortcut to save unsaved settings changes
  useEffect(() => {
    const onKeyDown = (e: KeyboardEvent) => {
      if ((e.metaKey || e.ctrlKey) && e.key.toLowerCase() === 's' && isDirty) {
        e.preventDefault();
        void handleSave();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [isDirty, handleSave]);

  const loadError = settings?.settingsLoadError ?? null;

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden bg-background">
      {/* Top settings bar */}
      <header className="flex h-12 shrink-0 items-center justify-between gap-3 border-b border-neutral-200 bg-white px-4">
        <div className="flex min-w-0 items-center gap-2">
          <Button size="icon-sm" variant="ghost" onClick={() => navigate(-1)} aria-label="Back">
            <ArrowLeft className="h-4 w-4 text-neutral-600" />
          </Button>
          <h1 className="text-sm font-semibold tracking-tight text-neutral-900">Settings</h1>
          {isDirty && <Badge variant="warning">Unsaved changes</Badge>}
        </div>

        <div className="flex shrink-0 items-center gap-2">
          {isDirty ? (
            <>
              <Button size="xs" variant="ghost" disabled={saving} onClick={handleDiscard}>
                <RotateCcw className="h-3.5 w-3.5" />
                Discard
              </Button>
              <ThreeDButton size="xs" disabled={saving || Boolean(loadError)} onClick={() => void handleSave()}>
                {saving ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Save className="h-3.5 w-3.5" />}
                {saving ? 'Saving…' : 'Save changes'}
              </ThreeDButton>
            </>
          ) : (
            settings?.settingsFilePath && (
              <span
                className="hidden max-w-[320px] truncate font-mono text-xs text-neutral-400 lg:inline"
                title={settings.settingsFilePath}
              >
                {settings.settingsFilePath}
              </span>
            )
          )}
        </div>
      </header>

      {/* Mobile horizontal category strip */}
      <nav
        aria-label="Settings categories"
        className="flex shrink-0 items-center gap-1 overflow-x-auto border-b border-neutral-200 bg-neutral-50 px-3 py-2 md:hidden"
      >
        {SETTINGS_TABS.map((tab) => {
          const Icon = tab.icon;
          const active = activeTab === tab.id;
          return (
            <button
              key={tab.id}
              type="button"
              aria-current={active ? 'page' : undefined}
              onClick={() => selectTab(tab.id)}
              className={cn(
                'inline-flex shrink-0 cursor-pointer items-center gap-1.5 rounded-lg border px-2.5 py-1.5 text-xs font-medium transition-colors',
                active
                  ? 'border-neutral-200 bg-white text-neutral-900'
                  : 'border-transparent text-neutral-500 hover:bg-neutral-100 hover:text-neutral-900',
              )}
            >
              <Icon className="h-3.5 w-3.5" />
              <span>{tab.label}</span>
              {tab.id === 'updates' && hasUpdate && (
                <span className={cn('h-1.5 w-1.5 rounded-full', updateReadyToRestart ? 'bg-amber-500' : 'bg-emerald-500')} />
              )}
            </button>
          );
        })}
      </nav>

      {/* Main two-column workspace */}
      <div className="flex min-h-0 flex-1 overflow-hidden">
        {/* Desktop left category rail — Opensource UI 2px left ink active indicator */}
        <nav
          aria-label="Settings categories"
          className="hidden w-56 shrink-0 flex-col gap-0.5 overflow-y-auto border-r border-neutral-200 bg-neutral-50 p-3 md:flex"
        >
          {SETTINGS_TABS.map((tab) => {
            const Icon = tab.icon;
            const active = activeTab === tab.id;
            return (
              <button
                key={tab.id}
                type="button"
                aria-current={active ? 'page' : undefined}
                onClick={() => selectTab(tab.id)}
                className={cn(
                  'flex w-full cursor-pointer items-center gap-2.5 rounded-r-lg border-l-2 px-2.5 py-2 text-left text-xs font-medium transition-colors',
                  active
                    ? 'border-primary bg-white text-neutral-900'
                    : 'border-transparent text-neutral-500 hover:border-neutral-300 hover:bg-neutral-100/70 hover:text-neutral-900',
                )}
              >
                <Icon className={cn('h-4 w-4 shrink-0', active ? 'text-primary-text' : 'text-neutral-400')} />
                <span className="truncate">{tab.label}</span>
                {dirtyTabs.has(tab.id) && (
                  <span className="ml-auto h-1.5 w-1.5 rounded-full bg-amber-500" title="Unsaved changes" />
                )}
                {!dirtyTabs.has(tab.id) && tab.id === 'updates' && hasUpdate && (
                  <span
                    className={cn('ml-auto h-1.5 w-1.5 rounded-full', updateReadyToRestart ? 'bg-amber-500' : 'bg-emerald-500')}
                    title={updateReadyToRestart ? 'Restart required' : 'Update available'}
                  />
                )}
              </button>
            );
          })}
        </nav>

        {/* Active section scroll pane */}
        <div className="min-h-0 flex-1 overflow-y-auto bg-background px-5 py-5 md:px-7">
          <div className="w-full space-y-5 pb-10">
            {loadError && (
              <SystemAlertBanner
                tone="danger"
                appName="Settings"
                title="Configuration error"
                description={loadError}
              />
            )}

            {activeTab === 'appearance' ? (
              <AppearanceSection />
            ) : activeTab === 'portfolio' ? (
              settings ? <PortfolioSection settings={settings} /> : <Skeleton className="h-32 w-full" />
            ) : activeTab === 'remote' ? (
              <RemoteSection />
            ) : activeTab === 'services' ? (
              <ServicesSection />
            ) : activeTab === 'updates' ? (
              <UpdatesSection />
            ) : isLoading || !settings || !draft ? (
              <div className="space-y-4">
                <Skeleton className="h-6 w-48" />
                <Skeleton className="h-24 w-full" />
                <Skeleton className="h-32 w-full" />
              </div>
            ) : error ? (
              <div className="rounded-xl border border-destructive/30 bg-card p-6 text-center space-y-3">
                <p className="text-sm text-destructive-text">
                  {error instanceof Error ? error.message : 'Unable to load settings.'}
                </p>
                <Button size="sm" variant="outline" onClick={() => void refetch()}>
                  Retry
                </Button>
              </div>
            ) : activeTab === 'providers' ? (
              <ProvidersSection settings={settings} disabled={Boolean(loadError)} />
            ) : activeTab === 'answers' ? (
              <AnswersSection
                value={draft.answerStyle}
                onChange={(answerStyle) => setDraft((cur) => (cur ? { ...cur, answerStyle } : cur))}
                terseOutputOn={draft.tokenSaver.terseOutput}
                settingsFilePath={settings.settingsFilePath}
                onJumpToTokenSaver={() => selectTab('tokensaver')}
              />
            ) : activeTab === 'tokensaver' ? (
              <TokenSaverSection
                draft={draft.tokenSaver}
                onChange={(patch) =>
                  setDraft((cur) => (cur ? { ...cur, tokenSaver: { ...cur.tokenSaver, ...patch } } : cur))
                }
                compressionStats={settings.tokenSaver.compressionStats}
              />
            ) : activeTab === 'context' ? (
              <ContextSection
                draft={draft.context}
                onChange={(patch) =>
                  setDraft((cur) => (cur ? { ...cur, context: { ...cur.context, ...patch } } : cur))
                }
                activeProvider={settings.activeProvider}
                activeModel={settings.activeModel}
                activeModelContextWindowTokens={
                  settings.activeModels.find((m) => m.id === settings.activeModel)?.contextWindowTokens ?? null
                }
                onJumpToProviders={() => selectTab('providers')}
              />
            ) : activeTab === 'mcp' ? (
              <McpSection />
            ) : activeTab === 'capabilities' ? (
              <CapabilitiesSection
                settings={settings}
                draft={draft.capabilities}
                onChange={(patch) =>
                  setDraft((cur) => (cur ? { ...cur, capabilities: { ...cur.capabilities, ...patch } } : cur))
                }
              />
            ) : (
              <SandboxSection
                settings={settings}
                draft={draft.sandbox}
                onChange={(patch) =>
                  setDraft((cur) => (cur ? { ...cur, sandbox: { ...cur.sandbox, ...patch } } : cur))
                }
              />
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
