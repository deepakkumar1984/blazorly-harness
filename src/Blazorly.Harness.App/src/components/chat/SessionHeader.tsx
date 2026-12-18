import { useMemo, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Activity,
  BarChart3,
  Check,
  ChevronDown,
  Code2,
  Copy,
  Cpu,
  Download,
  FileText,
  Gauge,
  GitFork,
  ListChecks,
  MessageSquare,
  MoreHorizontal,
  PanelRight,
  Play,
  RefreshCw,
  Shield,
  Sparkles,
  Terminal as TerminalIcon,
  Zap,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { ProjectCommand, SessionSnapshot } from '@/api/types';
import {
  CopyButton,
  DepthOutlineButton,
  ProgressRingCard,
  SearchInput,
  SegmentedToggleButton,
} from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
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
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
import { cn, formatDurationMs, formatTokens, formatTokenSpeed } from '@/lib/utils';
import { useWorkspaceStore, type SessionViewMode } from '@/stores/workspace';

interface SessionHeaderProps {
  snapshot: SessionSnapshot;
  onRefresh: () => void;
}

const SANDBOX_MODES = [
  { id: 'full-access', label: 'Full access', desc: 'Tools run directly on your machine with full access.' },
  { id: 'workspace-write', label: 'Workspace write', desc: 'Writes are confined to the workspace folder.' },
  { id: 'read-only', label: 'Read only', desc: 'Denies all file writes and mutating shell commands.' },
];

export function SessionHeader({ snapshot, onRefresh }: SessionHeaderProps) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const sessionView = useWorkspaceStore((s) => s.sessionView);
  const setSessionView = useWorkspaceStore((s) => s.setSessionView);
  const activeFile = useWorkspaceStore((s) => s.activeFile);
  const openChatTab = useWorkspaceStore((s) => s.openChatTab);
  const openFileTab = useWorkspaceStore((s) => s.openFileTab);
  const rightRailOpen = useWorkspaceStore((s) => s.rightRailOpen);
  const setRightRailOpen = useWorkspaceStore((s) => s.setRightRailOpen);
  const dockOpen = useWorkspaceStore((s) => s.dockOpen);
  const dockTab = useWorkspaceStore((s) => s.dockTab);
  const setDockOpen = useWorkspaceStore((s) => s.setDockOpen);
  const openDockTab = useWorkspaceStore((s) => s.openDockTab);
  const setSelectedRunId = useWorkspaceStore((s) => s.setSelectedRunId);

  const [editingTitle, setEditingTitle] = useState(false);
  const [titleDraft, setTitleDraft] = useState(snapshot.title);

  const [modelOpen, setModelOpen] = useState(false);
  const [modelSearch, setModelSearch] = useState('');
  const [permOpen, setPermOpen] = useState(false);
  const [ctxOpen, setCtxOpen] = useState(false);
  const [speedOpen, setSpeedOpen] = useState(false);
  const [runOpen, setRunOpen] = useState(false);
  const [startingCmdId, setStartingCmdId] = useState<string | null>(null);
  const [statsOpen, setStatsOpen] = useState(false);
  const [docsOpen, setDocsOpen] = useState(false);
  const [docsGenerating, setDocsGenerating] = useState(false);
  const [compacting, setCompacting] = useState(false);

  const hasWorkspace = Boolean(snapshot.workspaceId && snapshot.workspaceId !== 'unfiled');

  const { data: settings } = useQuery({
    queryKey: ['settings'],
    queryFn: api.getSettings,
    staleTime: 30_000,
  });

  const {
    data: runCommandsData,
    isFetching: fetchingRunCommands,
    refetch: refetchRunCommands,
  } = useQuery({
    queryKey: ['run-commands', snapshot.workspaceId],
    queryFn: () => api.listRunCommands(snapshot.workspaceId),
    enabled: hasWorkspace && runOpen,
    staleTime: 15_000,
  });

  const { data: runsData } = useQuery({
    queryKey: ['workspace-runs', snapshot.workspaceId],
    queryFn: () => api.listRuns(snapshot.workspaceId),
    enabled: hasWorkspace,
    refetchInterval: (q) => ((q.state.data?.runs ?? []).some((r) => r.running) ? 1500 : 10_000),
  });

  const runningRunsCount = useMemo(
    () => (runsData?.runs ?? []).filter((r) => r.running).length,
    [runsData?.runs],
  );

  const groupedRunCommands = useMemo(() => {
    const map = new Map<string, ProjectCommand[]>();
    for (const cmd of runCommandsData?.commands ?? []) {
      const g = cmd.group || 'Commands';
      const arr = map.get(g) ?? [];
      arr.push(cmd);
      map.set(g, arr);
    }
    return Array.from(map.entries());
  }, [runCommandsData?.commands]);

  const { data: docsPreview, refetch: refetchDocs } = useQuery({
    queryKey: ['docs-preview', snapshot.id],
    queryFn: () => api.previewDocs(snapshot.id, 0),
    enabled: docsOpen,
  });

  const configuredProviders = useMemo(
    () => (settings?.providers ?? []).filter((p) => p.models.length > 0),
    [settings?.providers],
  );

  const filteredProviders = useMemo(() => {
    const q = modelSearch.trim().toLowerCase();
    if (!q) return configuredProviders;
    return configuredProviders
      .map((p) => ({
        ...p,
        models: p.models.filter(
          (m) =>
            m.id.toLowerCase().includes(q) ||
            m.name.toLowerCase().includes(q) ||
            p.displayName.toLowerCase().includes(q),
        ),
      }))
      .filter((p) => p.models.length > 0);
  }, [configuredProviders, modelSearch]);

  const handleSaveTitle = async () => {
    setEditingTitle(false);
    const trimmed = titleDraft.trim();
    if (!trimmed || trimmed === snapshot.title) return;
    try {
      await api.renameSession(snapshot.id, trimmed);
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      onRefresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Rename failed');
    }
  };

  const handleSelectModel = async (provider: string, model: string, effort?: string | null) => {
    try {
      const updated = await api.setSessionModel(snapshot.id, provider, model, effort);
      onRefresh();
      const effectiveEffort = updated.reasoningEffort;
      toast.success(`Switched to ${provider}/${model}${effectiveEffort ? ` (${effectiveEffort})` : ''}`);
      setModelOpen(false);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not switch model');
    }
  };

  const handleSelectEffort = async (effort: string) => {
    try {
      await api.setSessionModel(
        snapshot.id,
        snapshot.route.provider,
        snapshot.route.model,
        effort === 'default' ? '' : effort,
      );
      void queryClient.invalidateQueries({ queryKey: ['settings'] });
      onRefresh();
      toast.success(`Reasoning effort set to ${effort}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not change effort');
    }
  };

  const handleSelectSandbox = async (mode: string) => {
    try {
      await api.setSessionSandbox(snapshot.id, mode);
      setPermOpen(false);
      onRefresh();
      toast.success(`Permission preset: ${mode}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not change permission preset');
    }
  };

  const handleCompact = async () => {
    setCompacting(true);
    try {
      const outcome = await api.runCommand(snapshot.id, '/compact');
      if (outcome.ok) toast.success(outcome.text);
      else toast.error(outcome.text);
      onRefresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Compaction failed');
    } finally {
      setCompacting(false);
    }
  };

  const handleFork = async () => {
    if (!snapshot.canFork || snapshot.latestTurnEndSeq == null) return;
    try {
      const child = await api.forkSession(snapshot.id, snapshot.latestTurnEndSeq);
      await queryClient.invalidateQueries({ queryKey: ['sessions'] });
      toast.success('Forked chat from last completed turn');
      navigate(`/session/${child.id}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not fork chat');
    }
  };

  const handleGenerateDocs = async () => {
    setDocsGenerating(true);
    try {
      const res = await api.generateDocs(snapshot.id, 0);
      await refetchDocs();
      toast.success(
        res.written.length > 0 ? `Updated ${res.written.length} file(s)` : 'Workspace docs are already up to date',
      );
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Doc generation failed');
    } finally {
      setDocsGenerating(false);
    }
  };

  const handleStartRunCommand = async (cmd: ProjectCommand) => {
    setStartingCmdId(cmd.id);
    setRunOpen(false);
    try {
      const started = await api.startRun(snapshot.workspaceId, cmd.id);
      setSelectedRunId(started.id);
      openDockTab('run');
      await queryClient.invalidateQueries({ queryKey: ['workspace-runs', snapshot.workspaceId] });
      toast.success(`Started ${cmd.label}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `Could not start ${cmd.label}`);
    } finally {
      setStartingCmdId(null);
    }
  };

  const handleToggleTerminal = () => {
    if (dockOpen && dockTab === 'terminal') {
      setDockOpen(false);
    } else {
      openDockTab('terminal');
    }
  };

  const viewOptions = useMemo(
    () => [
      { value: 'chat', label: 'Chat', icon: <MessageSquare className="h-3 w-3" /> },
      { value: 'trajectory', label: 'Trajectory', icon: <Activity className="h-3 w-3" /> },
      { value: 'code', label: 'Code', icon: <Code2 className="h-3 w-3" /> },
    ],
    [],
  );

  const railBadgeCount = snapshot.todos.length + snapshot.delegations.length;
  const ctxPercent = snapshot.context?.occupancyPercent ?? 0;
  const ctxWindow = snapshot.context?.contextWindowTokens ?? 0;
  const modelCtxWindow = snapshot.route.modelContextWindowTokens ?? null;
  const configuredCtxWindow = snapshot.route.configuredContextWindowTokens ?? null;
  const ctxSysTools = (snapshot.context?.systemTokens ?? 0) + (snapshot.context?.toolsTokens ?? 0);
  const ctxMessages = snapshot.context?.messageTokens ?? 0;
  const ctxSysPct = ctxWindow > 0 ? Math.min(100, Math.round((ctxSysTools / ctxWindow) * 100)) : 0;
  const ctxMsgPct = ctxWindow > 0 ? Math.min(100, Math.round((ctxMessages / ctxWindow) * 100)) : 0;
  const ctxRingColors =
    ctxPercent >= 85
      ? { start: '#f43f5e', end: '#e11d48' }
      : ctxPercent >= 65
        ? { start: '#f59e0b', end: '#d97706' }
        : { start: 'var(--primary-ring-start)', end: 'var(--primary-ring-end)' };

  const speed = snapshot.speed ?? null;
  const currentSpeed = speed?.currentTokensPerSecond ?? null;
  const averageSpeed = speed?.averageTokensPerSecond ?? null;
  const speedStreaming = Boolean(speed?.isStreaming);
  const hasSpeed = currentSpeed != null || averageSpeed != null;
  const speedTitle = hasSpeed
    ? `Current: ${formatTokenSpeed(currentSpeed)} tok/s · Session avg: ${formatTokenSpeed(averageSpeed)} tok/s`
    : 'Token generation speed (current · session average)';

  return (
    <header className="flex h-12 shrink-0 items-center justify-between gap-3 border-b border-neutral-200 bg-white px-4">
      {/* Left: inline editable session title + view switcher */}
      <div className="flex min-w-0 items-center gap-3">
        {editingTitle ? (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              void handleSaveTitle();
            }}
            className="flex items-center gap-1"
          >
            <Input
              value={titleDraft}
              onChange={(e) => setTitleDraft(e.target.value)}
              onBlur={() => void handleSaveTitle()}
              onKeyDown={(e) => e.key === 'Escape' && setEditingTitle(false)}
              className="h-7 w-56 text-sm font-medium"
              autoFocus
            />
          </form>
        ) : (
          <h1 className="min-w-0 truncate text-sm font-semibold tracking-tight text-neutral-900">
            <button
              type="button"
              onClick={() => {
                setTitleDraft(snapshot.title);
                setEditingTitle(true);
              }}
              title="Click to rename chat"
              className="max-w-[260px] cursor-pointer truncate rounded px-1 py-0.5 text-left transition-colors hover:bg-neutral-100"
            >
              {snapshot.title}
            </button>
          </h1>
        )}

        <div className="hidden md:block">
          <SegmentedToggleButton
            aria-label="Session view"
            size="xs"
            options={viewOptions}
            value={sessionView}
            onValueChange={(val) => {
              const next = val as SessionViewMode;
              setSessionView(next);
              if (next === 'chat' || next === 'trajectory') {
                openChatTab(snapshot.id, snapshot.title, snapshot.workspaceId);
              } else if (next === 'code' && activeFile) {
                openFileTab(activeFile.workspaceId, activeFile.path);
              }
            }}
          />
        </div>

        {snapshot.planMode && (
          <Badge variant="default" className="hidden md:inline-flex">
            Plan {snapshot.planMode === 'auto' ? '(auto)' : 'on'}
          </Badge>
        )}
      </div>

      {/* Right: compound Model·effort, Permission, Context, Rail toggle, More */}
      <div className="flex shrink-0 items-center gap-1.5">
        {/* Compound Model · effort popover */}
        <Popover open={modelOpen} onOpenChange={setModelOpen}>
          <PopoverTrigger asChild>
            <Button
              size="xs"
              variant="outline"
              className="max-w-[220px] gap-1.5 font-normal"
              title="Switch model or reasoning effort"
            >
              <Cpu className="h-3.5 w-3.5 shrink-0 text-neutral-400" />
              <span className="truncate font-medium text-neutral-900">
                {snapshot.route.hasModelRoute ? snapshot.route.modelName || snapshot.route.model : 'Pick model'}
              </span>
              {snapshot.route.reasoningEffort && (
                <span className="shrink-0 text-neutral-400">· {snapshot.route.reasoningEffort}</span>
              )}
              <ChevronDown className="h-3 w-3 shrink-0 text-neutral-400" />
            </Button>
          </PopoverTrigger>
          <PopoverContent align="end" className="w-80 p-2.5">
            <div className="space-y-2.5">
              <SearchInput
                compact
                value={modelSearch}
                onChange={(val) => setModelSearch(val)}
                onClear={() => setModelSearch('')}
                placeholder="Filter models…"
                label="Filter models"
              />

              {snapshot.route.supportedEfforts.length > 0 && snapshot.route.hasModelRoute && (
                <div className="rounded-lg border border-neutral-200 bg-neutral-50 p-2">
                  <div className="mb-1.5 flex items-center justify-between text-[0.6875rem] text-neutral-500">
                    <span>Reasoning effort</span>
                    <span className="font-mono text-neutral-700">
                      {snapshot.route.reasoningEffort ?? snapshot.route.defaultReasoningEffort ?? 'default'}
                    </span>
                  </div>
                  <div className="flex flex-wrap gap-1">
                    {['default', ...snapshot.route.supportedEfforts].map((eff) => {
                      const active =
                        eff === 'default'
                          ? !snapshot.route.reasoningEffort
                          : snapshot.route.reasoningEffort === eff;
                      return (
                        <button
                          key={eff}
                          type="button"
                          onClick={() => void handleSelectEffort(eff)}
                          className={cn(
                            'cursor-pointer rounded-md border px-2 py-0.5 text-[0.6875rem] font-medium transition-colors',
                            active
                              ? 'border-primary bg-primary text-primary-foreground'
                              : 'border-neutral-200 bg-white text-neutral-700 hover:border-neutral-300 hover:bg-neutral-50',
                          )}
                        >
                          {eff}
                        </button>
                      );
                    })}
                  </div>
                </div>
              )}

              <div className="max-h-64 space-y-2 overflow-y-auto pr-0.5">
                {filteredProviders.length === 0 ? (
                  <div className="px-2 py-4 text-center text-xs text-neutral-400">
                    <p>No configured models match.</p>
                    <Button size="xs" variant="link" onClick={() => navigate('/settings')}>
                      Configure providers in Settings
                    </Button>
                  </div>
                ) : (
                  filteredProviders.map((prov) => (
                    <div key={prov.id} className="space-y-0.5">
                      <div className="px-2 py-1 font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
                        {prov.displayName}
                      </div>
                      {prov.models.map((m) => {
                        const isSelected = prov.id === snapshot.route.provider && m.id === snapshot.route.model;
                        return (
                          <button
                            key={`${prov.id}/${m.id}`}
                            type="button"
                            onClick={() => void handleSelectModel(prov.id, m.id)}
                            className={cn(
                              'flex w-full cursor-pointer items-center justify-between gap-2 rounded-lg px-2 py-1.5 text-left text-xs transition-colors',
                              isSelected
                                ? 'bg-neutral-100 font-medium text-neutral-900'
                                : 'text-neutral-700 hover:bg-neutral-50 hover:text-neutral-900',
                            )}
                          >
                            <span className="min-w-0 truncate">{m.name || m.id}</span>
                            <span className="flex shrink-0 items-center gap-1.5">
                              {m.contextWindowTokens && (
                                <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-400">
                                  {formatTokens(m.contextWindowTokens)}
                                </span>
                              )}
                              {isSelected && <Check className="h-3.5 w-3.5 text-primary-text" />}
                            </span>
                          </button>
                        );
                      })}
                    </div>
                  ))
                )}
              </div>
            </div>
          </PopoverContent>
        </Popover>

        {/* Permission popover */}
        <Popover open={permOpen} onOpenChange={setPermOpen}>
          <PopoverTrigger asChild>
            <Button
              size="xs"
              variant="outline"
              className="hidden gap-1.5 font-normal md:inline-flex"
              title="Switch session permission preset"
            >
              <Shield className="h-3.5 w-3.5 text-neutral-400" />
              <span>{snapshot.effectiveSandboxMode}</span>
              <ChevronDown className="h-3 w-3 text-neutral-400" />
            </Button>
          </PopoverTrigger>
          <PopoverContent align="end" className="w-72 space-y-1.5 p-2">
            <p className="px-2 py-1 font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
              Permission preset
            </p>
            {SANDBOX_MODES.map((m) => {
              const active = snapshot.effectiveSandboxMode === m.id;
              return (
                <button
                  key={m.id}
                  type="button"
                  onClick={() => void handleSelectSandbox(m.id)}
                  className={cn(
                    'flex w-full cursor-pointer items-start justify-between gap-2 rounded-lg border-l-2 p-2 text-left transition-colors',
                    active
                      ? 'border-primary bg-neutral-50'
                      : 'border-transparent hover:border-neutral-200 hover:bg-neutral-50',
                  )}
                >
                  <span>
                    <span className="block text-xs font-medium text-neutral-900">{m.label}</span>
                    <span className="block text-[0.6875rem] text-neutral-500">{m.desc}</span>
                  </span>
                  {active && <Check className="mt-0.5 h-3.5 w-3.5 shrink-0 text-primary-text" />}
                </button>
              );
            })}
            {snapshot.sandboxDegraded && (
              <p className="rounded-lg border border-[var(--warning-border)] bg-[var(--warning-soft)] px-2.5 py-2 text-[0.6875rem] text-[var(--warning-text)]">
                Host has no Linux Landlock confinement; shell commands run directly unless explicitly restricted.
              </p>
            )}
          </PopoverContent>
        </Popover>

        {/* Context meter popover with Opensource UI ProgressRingCard */}
        {snapshot.context && (
          <Popover open={ctxOpen} onOpenChange={setCtxOpen}>
            <PopoverTrigger asChild>
              <Button size="xs" variant="outline" className="hidden gap-1.5 font-normal tabular-nums md:inline-flex">
                <Gauge className="h-3.5 w-3.5 text-neutral-400" />
                <span>{ctxPercent}%</span>
              </Button>
            </PopoverTrigger>
            <PopoverContent align="end" className="w-72 space-y-3 p-3">
              <ProgressRingCard
                compact
                className="border-0 p-0"
                title={`Context · ${formatTokens(ctxWindow)}`}
                progress={ctxPercent}
                progressLabel="occupied"
                ringStartColor={ctxRingColors.start}
                ringEndColor={ctxRingColors.end}
                stages={[
                  {
                    label: 'System',
                    value: ctxSysPct,
                    meta: formatTokens(ctxSysTools),
                    color: 'bg-primary',
                  },
                  {
                    label: 'Messages',
                    value: ctxMsgPct,
                    meta: formatTokens(ctxMessages),
                    color: 'bg-neutral-500',
                  },
                ]}
              />

              <div className="flex items-center justify-between border-t border-neutral-100 pt-2 text-[0.6875rem] tabular-nums text-neutral-500">
                <span>Total in / out</span>
                <span className="font-mono text-neutral-700">
                  {formatTokens(snapshot.context.totalInputTokens)} / {formatTokens(snapshot.context.totalOutputTokens)}
                </span>
              </div>

              {modelCtxWindow != null &&
                configuredCtxWindow != null &&
                modelCtxWindow > 0 &&
                configuredCtxWindow > 0 &&
                modelCtxWindow < configuredCtxWindow && (
                  <div className="flex items-center justify-between gap-2 rounded-lg border border-[var(--warning-border)] bg-[var(--warning-soft)] px-2.5 py-1.5 text-[0.6875rem] text-[var(--warning-text)]">
                    <span className="min-w-0">
                      Model limit <strong className="font-mono">{formatTokens(modelCtxWindow)}</strong> (setting{' '}
                      <span className="font-mono">{formatTokens(configuredCtxWindow)}</span>)
                    </span>
                    <button
                      type="button"
                      onClick={() => {
                        setCtxOpen(false);
                        navigate('/settings?tab=providers');
                      }}
                      className="shrink-0 cursor-pointer font-medium underline underline-offset-2 hover:opacity-80"
                    >
                      Edit
                    </button>
                  </div>
                )}

              {modelCtxWindow != null &&
                configuredCtxWindow != null &&
                modelCtxWindow > configuredCtxWindow && (
                  <div className="flex items-center justify-between gap-2 text-[0.6875rem] tabular-nums text-neutral-500">
                    <span>Model max</span>
                    <span className="font-mono text-neutral-700">
                      {formatTokens(modelCtxWindow)} · cap {formatTokens(configuredCtxWindow)}
                    </span>
                  </div>
                )}

              <DepthOutlineButton
                size="xs"
                className="w-full"
                disabled={snapshot.running || compacting}
                onClick={() => void handleCompact()}
              >
                <Sparkles className="h-3.5 w-3.5" />
                {compacting ? 'Compacting…' : 'Compact older context'}
              </DepthOutlineButton>
            </PopoverContent>
          </Popover>
        )}

        {/* Token speed popover (current live/latest speed + session average) */}
        <Popover open={speedOpen} onOpenChange={setSpeedOpen}>
          <PopoverTrigger asChild>
            <Button
              size="xs"
              variant="outline"
              className="hidden gap-1.5 font-normal tabular-nums sm:inline-flex"
              title={speedTitle}
              aria-label={speedTitle}
            >
              <Zap
                className={cn(
                  'h-3.5 w-3.5 shrink-0',
                  speedStreaming ? 'animate-pulse text-primary-text' : 'text-neutral-400',
                )}
              />
              {hasSpeed ? (
                <span className="inline-flex items-center gap-1 font-mono text-[0.6875rem]">
                  <span className="font-medium text-neutral-900">{formatTokenSpeed(currentSpeed)}</span>
                  <span className="text-neutral-400">t/s</span>
                  <span className="hidden text-neutral-400 lg:inline">
                    · avg <span className="font-medium text-neutral-700">{formatTokenSpeed(averageSpeed)}</span>
                  </span>
                </span>
              ) : (
                <span className="font-mono text-[0.6875rem] text-neutral-400">
                  {speedStreaming ? '… t/s' : '— t/s'}
                </span>
              )}
            </Button>
          </PopoverTrigger>
          <PopoverContent align="end" className="w-72 space-y-3 p-3">
            <div className="flex items-center justify-between gap-2">
              <span className="text-xs font-semibold text-foreground">Token speed</span>
              {speedStreaming ? (
                <Badge variant="default" className="gap-1 text-[0.625rem]">
                  <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-current" />
                  Live
                </Badge>
              ) : (speed?.measuredSteps ?? 0) > 0 ? (
                <span className="font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                  {speed!.measuredSteps} {speed!.measuredSteps === 1 ? 'step' : 'steps'}
                </span>
              ) : null}
            </div>

            <div className="grid grid-cols-2 gap-2">
              <div className="rounded-lg border border-border bg-muted/30 px-2.5 py-2">
                <div className="text-[0.6875rem] text-muted-foreground">
                  {speedStreaming ? 'Current (live)' : 'Current (latest)'}
                </div>
                <div className="mt-0.5 flex items-baseline gap-1 font-mono tabular-nums">
                  <span className="text-base font-semibold text-foreground">{formatTokenSpeed(currentSpeed)}</span>
                  <span className="text-[0.6875rem] text-muted-foreground">tok/s</span>
                </div>
              </div>
              <div className="rounded-lg border border-border bg-muted/30 px-2.5 py-2">
                <div className="text-[0.6875rem] text-muted-foreground">Session avg</div>
                <div className="mt-0.5 flex items-baseline gap-1 font-mono tabular-nums">
                  <span className="text-base font-semibold text-foreground">{formatTokenSpeed(averageSpeed)}</span>
                  <span className="text-[0.6875rem] text-muted-foreground">tok/s</span>
                </div>
              </div>
            </div>

            {hasSpeed ? (
              <div className="space-y-1.5 border-t border-neutral-100 pt-2 text-[0.6875rem] tabular-nums text-neutral-500">
                {speed?.lastStepOutputTokens != null && speed?.lastStepDurationMs != null && (
                  <div className="flex items-center justify-between gap-2">
                    <span>Last step</span>
                    <span className="font-mono text-neutral-700">
                      {formatTokens(speed.lastStepOutputTokens)} tok · {formatDurationMs(speed.lastStepDurationMs)}
                    </span>
                  </div>
                )}
                {speed?.lastStepTimeToFirstTokenMs != null && (
                  <div className="flex items-center justify-between gap-2">
                    <span>First token (TTFT)</span>
                    <span className="font-mono text-neutral-700">
                      {formatDurationMs(speed.lastStepTimeToFirstTokenMs)}
                    </span>
                  </div>
                )}
                {(speed?.measuredSteps ?? 0) > 0 && (
                  <div className="flex items-center justify-between gap-2">
                    <span>Session output</span>
                    <span className="font-mono text-neutral-700">
                      {formatTokens(speed!.totalOutputTokens)} tok · {formatDurationMs(speed!.totalGenerationMs)}
                    </span>
                  </div>
                )}
              </div>
            ) : (
              <p className="border-t border-neutral-100 pt-2 text-[0.6875rem] text-muted-foreground">
                Live and session-average output speed will appear as the model generates tokens.
              </p>
            )}
          </PopoverContent>
        </Popover>

        {/* Run project command popover */}
        {hasWorkspace && (
          <Popover open={runOpen} onOpenChange={setRunOpen}>
            <PopoverTrigger asChild>
              <Button
                size="xs"
                variant={dockOpen && dockTab === 'run' ? 'secondary' : 'outline'}
                className="hidden gap-1.5 font-normal md:inline-flex"
                title="Run workspace command"
              >
                <Play className="h-3.5 w-3.5 text-muted-foreground" />
                <span className="hidden xl:inline">Run</span>
                {runningRunsCount > 0 && (
                  <span className="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 text-[0.625rem] font-semibold tabular-nums text-primary-foreground">
                    {runningRunsCount}
                  </span>
                )}
                <ChevronDown className="h-3 w-3 text-muted-foreground" />
              </Button>
            </PopoverTrigger>
            <PopoverContent align="end" className="w-80 p-2">
              <div className="mb-1.5 flex items-center justify-between px-1.5">
                <span className="text-xs font-semibold text-foreground">Run project command</span>
                <Button
                  size="icon-sm"
                  variant="ghost"
                  aria-label="Refresh commands"
                  onClick={() => void refetchRunCommands()}
                >
                  <RefreshCw className={cn('h-3 w-3 text-muted-foreground', fetchingRunCommands && 'animate-spin')} />
                </Button>
              </div>
              {groupedRunCommands.length === 0 ? (
                <p className="px-2 py-4 text-center text-xs text-muted-foreground">
                  {fetchingRunCommands ? 'Discovering scripts…' : 'No runnable scripts found in this workspace.'}
                </p>
              ) : (
                <div className="max-h-64 space-y-2 overflow-y-auto pr-0.5">
                  {groupedRunCommands.map(([group, cmds]) => (
                    <div key={group} className="space-y-0.5">
                      <div className="px-2 py-0.5 text-[0.6875rem] font-medium text-muted-foreground">{group}</div>
                      {cmds.map((cmd) => (
                        <button
                          key={cmd.id}
                          type="button"
                          disabled={startingCmdId === cmd.id}
                          onClick={() => void handleStartRunCommand(cmd)}
                          className="flex w-full items-start justify-between gap-2 rounded-md px-2 py-1.5 text-left transition-colors hover:bg-accent cursor-pointer disabled:opacity-50"
                        >
                          <span className="min-w-0">
                            <span className="block truncate text-xs font-medium text-foreground">{cmd.label}</span>
                            <span className="block truncate font-mono text-[0.6875rem] text-muted-foreground">
                              {cmd.commandLine}
                            </span>
                          </span>
                          <Play className="mt-0.5 h-3 w-3 shrink-0 text-muted-foreground" />
                        </button>
                      ))}
                    </div>
                  ))}
                </div>
              )}
              <div className="mt-2 border-t border-border pt-1.5">
                <Button
                  size="xs"
                  variant="ghost"
                  className="w-full justify-start text-muted-foreground"
                  onClick={() => {
                    setRunOpen(false);
                    openDockTab('run');
                  }}
                >
                  Open Run output panel{(runsData?.runs.length ?? 0) > 0 ? ` (${runsData!.runs.length})` : ''}
                </Button>
              </div>
            </PopoverContent>
          </Popover>
        )}

        {/* Terminal dock toggle */}
        <Button
          size="xs"
          variant={dockOpen && dockTab === 'terminal' ? 'secondary' : 'outline'}
          onClick={handleToggleTerminal}
          aria-label="Toggle interactive terminal"
          title="Toggle terminal (Ctrl+`)"
          className="hidden gap-1.5 font-normal md:inline-flex"
        >
          <TerminalIcon className="h-3.5 w-3.5 text-muted-foreground" />
          <span className="hidden xl:inline">Terminal</span>
        </Button>

        {/* Right rail toggle (Tasks & Agents) */}
        {railBadgeCount > 0 && (
          <Button
            size="xs"
            variant={rightRailOpen ? 'secondary' : 'ghost'}
            onClick={() => setRightRailOpen(!rightRailOpen)}
            aria-label="Toggle tasks and agents panel"
            className="hidden gap-1.5 lg:inline-flex"
          >
            <ListChecks className="h-3.5 w-3.5" />
            <span className="tabular-nums">{railBadgeCount}</span>
          </Button>
        )}

        {/* Overflow menu for secondary utilities */}
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button size="icon-sm" variant="ghost" aria-label="More session actions">
              <MoreHorizontal className="h-4 w-4 text-muted-foreground" />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end">
            <DropdownMenuItem onSelect={handleToggleTerminal}>
              <TerminalIcon className="h-4 w-4 text-muted-foreground" />
              <span>{dockOpen && dockTab === 'terminal' ? 'Hide terminal' : 'Open terminal'}</span>
            </DropdownMenuItem>
            {hasWorkspace && (
              <DropdownMenuItem onSelect={() => openDockTab('run')}>
                <Play className="h-4 w-4 text-muted-foreground" />
                <span>Open Run panel</span>
              </DropdownMenuItem>
            )}
            <DropdownMenuSeparator />
            <DropdownMenuItem disabled={!snapshot.canFork} onSelect={() => void handleFork()}>
              <GitFork className="h-4 w-4 text-muted-foreground" />
              <span>Fork from last turn</span>
            </DropdownMenuItem>
            <DropdownMenuItem onSelect={() => setDocsOpen(true)} disabled={!snapshot.cwd}>
              <FileText className="h-4 w-4 text-muted-foreground" />
              <span>Workspace docs (AGENTS.md)</span>
            </DropdownMenuItem>
            <DropdownMenuItem onSelect={() => setStatsOpen(true)}>
              <BarChart3 className="h-4 w-4 text-muted-foreground" />
              <span>Session stats</span>
            </DropdownMenuItem>
            <DropdownMenuItem
              onSelect={() => {
                window.location.href = `/api/session.export?id=${encodeURIComponent(snapshot.id)}`;
              }}
            >
              <Download className="h-4 w-4 text-muted-foreground" />
              <span>Export session ZIP</span>
            </DropdownMenuItem>
            <DropdownMenuSeparator />
            <DropdownMenuItem
              onSelect={() => {
                void navigator.clipboard.writeText(snapshot.id);
                toast.success('Copied session ID');
              }}
            >
              <Copy className="h-4 w-4 text-muted-foreground" />
              <span>Copy session ID</span>
            </DropdownMenuItem>
            {railBadgeCount > 0 && (
              <DropdownMenuItem onSelect={() => setRightRailOpen(!rightRailOpen)}>
                <PanelRight className="h-4 w-4 text-muted-foreground" />
                <span>{rightRailOpen ? 'Hide' : 'Show'} tasks & agents</span>
              </DropdownMenuItem>
            )}
          </DropdownMenuContent>
        </DropdownMenu>
      </div>

      {/* Session Stats Dialog */}
      <Dialog open={statsOpen} onOpenChange={setStatsOpen}>
        <DialogContent className="max-w-md">
          <DialogHeader>
            <DialogTitle>Session stats</DialogTitle>
            <DialogDescription className="flex items-center justify-between gap-2 font-mono text-xs">
              <span className="truncate">{snapshot.id}</span>
              <CopyButton value={snapshot.id} label="Copy ID" copiedLabel="Copied" size="xs" />
            </DialogDescription>
          </DialogHeader>
          <dl className="grid grid-cols-2 gap-y-2 text-sm tabular-nums">
            <dt className="text-muted-foreground">Turns</dt>
            <dd className="text-right font-medium">
              {snapshot.stats.turns} ({snapshot.stats.completed} ok
              {snapshot.stats.errored > 0 ? `, ${snapshot.stats.errored} err` : ''}
              {snapshot.stats.cancelled > 0 ? `, ${snapshot.stats.cancelled} stopped` : ''})
            </dd>
            <dt className="text-muted-foreground">Active time</dt>
            <dd className="text-right font-mono">{formatDurationMs(snapshot.stats.conversationMs)}</dd>
            <dt className="text-muted-foreground">Token speed (cur / avg)</dt>
            <dd className="text-right font-mono">
              {hasSpeed
                ? `${formatTokenSpeed(currentSpeed)} / ${formatTokenSpeed(averageSpeed)} tok/s`
                : '—'}
            </dd>
            <dt className="text-muted-foreground">Logged events</dt>
            <dd className="text-right font-mono">{snapshot.stats.events.toLocaleString()}</dd>
            <dt className="text-muted-foreground">Compactions / Retries</dt>
            <dd className="text-right font-mono">
              {snapshot.stats.compactions} / {snapshot.stats.retries}
            </dd>
          </dl>
          {snapshot.stats.tools.length > 0 && (
            <div className="space-y-1.5 border-t border-border pt-3">
              <p className="text-xs font-medium text-muted-foreground">Tool usage</p>
              <div className="flex flex-wrap gap-1.5">
                {snapshot.stats.tools.map((t) => (
                  <Badge key={t.name} variant="secondary" className="font-mono tabular-nums">
                    {t.name} ×{t.count}
                  </Badge>
                ))}
              </div>
            </div>
          )}
          <DialogFooter>
            <Button variant="outline" onClick={() => setStatsOpen(false)}>
              Close
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Workspace Docs Dialog */}
      <Dialog open={docsOpen} onOpenChange={setDocsOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>Workspace docs</DialogTitle>
            <DialogDescription>
              Draft or refresh <code className="font-mono">AGENTS.md</code> for this workspace using the current model.
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-2">
            {docsPreview ? (
              docsPreview.files.length === 0 ? (
                <p className="text-sm text-muted-foreground">No doc targets detected in this folder.</p>
              ) : (
                <div className="divide-y divide-border rounded-lg border border-border">
                  {docsPreview.files.map((f) => (
                    <div key={f.path} className="flex items-center justify-between px-3 py-2 text-xs">
                      <code className="font-mono text-foreground">{f.path}</code>
                      <Badge variant={f.exists ? 'secondary' : 'default'}>{f.exists ? 'exists' : 'new'}</Badge>
                    </div>
                  ))}
                </div>
              )
            ) : (
              <p className="text-xs text-muted-foreground">Scanning workspace…</p>
            )}
          </div>
          <DialogFooter>
            <Button variant="outline" onClick={() => setDocsOpen(false)}>
              Close
            </Button>
            <Button disabled={docsGenerating || !snapshot.route.hasModelRoute} onClick={() => void handleGenerateDocs()}>
              {docsGenerating ? 'Drafting…' : 'Generate with AI'}
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </header>
  );
}
