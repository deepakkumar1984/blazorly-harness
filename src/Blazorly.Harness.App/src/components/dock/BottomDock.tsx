import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  ArrowDown,
  Ban,
  ChevronDown,
  CornerDownLeft,
  Eraser,
  Play,
  RefreshCw,
  RotateCw,
  Settings,
  Square,
  Terminal as TerminalIcon,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { ProjectCommand, RunSnapshot } from '@/api/types';
import {
  CopyButton,
  SegmentedToggleButton,
  SoftPillButton,
} from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
import { Skeleton } from '@/components/ui/skeleton';
import { cn } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';

interface BottomDockProps {
  sessionId: string;
  workspaceId: string;
}

// Strip ANSI CSI / OSC control sequences so raw shell colors stay legible in plain monospace output.
// eslint-disable-next-line no-control-regex
const ANSI_REGEX = /\u001b(?:\[[0-?]*[ -/]*[@-~]|\][^\u0007\u001b]*(?:\u0007|\u001b\\)|[@-Z\\-_])/g;

function cleanOutput(raw: string): string {
  return raw.replace(ANSI_REGEX, '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
}

export function BottomDock({ sessionId, workspaceId }: BottomDockProps) {
  const dockTab = useWorkspaceStore((s) => s.dockTab);
  const dockHeight = useWorkspaceStore((s) => s.dockHeight);
  const openDockTab = useWorkspaceStore((s) => s.openDockTab);
  const setDockOpen = useWorkspaceStore((s) => s.setDockOpen);
  const setDockHeight = useWorkspaceStore((s) => s.setDockHeight);
  const selectedRunId = useWorkspaceStore((s) => s.selectedRunId);
  const setSelectedRunId = useWorkspaceStore((s) => s.setSelectedRunId);

  const hasWorkspace = Boolean(workspaceId && workspaceId !== 'unfiled');

  const [dragging, setDragging] = useState(false);
  const dragStateRef = useRef<{ startY: number; startHeight: number } | null>(null);

  const handleResizePointerDown = (e: React.PointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    e.currentTarget.setPointerCapture(e.pointerId);
    dragStateRef.current = { startY: e.clientY, startHeight: dockHeight };
    setDragging(true);
  };

  const handleResizePointerMove = (e: React.PointerEvent<HTMLDivElement>) => {
    if (!dragStateRef.current) return;
    const maxAllowed = Math.min(560, Math.floor(window.innerHeight * 0.7));
    const delta = dragStateRef.current.startY - e.clientY;
    setDockHeight(Math.min(maxAllowed, Math.max(160, dragStateRef.current.startHeight + delta)));
  };

  const handleResizePointerUp = (e: React.PointerEvent<HTMLDivElement>) => {
    if (!dragStateRef.current) return;
    dragStateRef.current = null;
    setDragging(false);
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
  };

  const handleResizeKeyDown = (e: React.KeyboardEvent<HTMLDivElement>) => {
    if (e.key === 'ArrowUp') {
      e.preventDefault();
      setDockHeight(dockHeight + 24);
    } else if (e.key === 'ArrowDown') {
      e.preventDefault();
      setDockHeight(dockHeight - 24);
    }
  };

  // Query active runs so the Run tab badge stays accurate even while viewing Terminal
  const { data: runsData } = useQuery({
    queryKey: ['workspace-runs', workspaceId],
    queryFn: () => api.listRuns(workspaceId),
    enabled: hasWorkspace,
    refetchInterval: (query) => {
      const list = query.state.data?.runs ?? [];
      if (dockTab === 'run' || list.some((r) => r.running)) return 750;
      return 3000;
    },
  });

  const runs = runsData?.runs ?? [];
  const runningCount = useMemo(() => runs.filter((r) => r.running).length, [runs]);

  return (
    <section
      aria-label="Session bottom dock"
      style={{ height: `${dockHeight}px` }}
      className="flex shrink-0 flex-col border-t border-neutral-200 bg-neutral-50"
    >
      {/* Top pointer-drag resize handle */}
      <div
        role="separator"
        aria-orientation="horizontal"
        aria-label="Resize bottom dock"
        aria-valuemin={160}
        aria-valuemax={560}
        aria-valuenow={dockHeight}
        tabIndex={0}
        onPointerDown={handleResizePointerDown}
        onPointerMove={handleResizePointerMove}
        onPointerUp={handleResizePointerUp}
        onPointerCancel={handleResizePointerUp}
        onKeyDown={handleResizeKeyDown}
        className={cn(
          'group flex h-2 shrink-0 cursor-row-resize items-center justify-center transition-colors focus-visible:outline-none',
          dragging ? 'bg-neutral-200/80' : 'hover:bg-neutral-200/50',
        )}
      >
        <span
          className={cn(
            'h-0.5 w-10 rounded-full transition-colors',
            dragging ? 'bg-primary' : 'bg-neutral-300 group-hover:bg-neutral-500',
          )}
        />
      </div>

      {/* Tabbed dock content */}
      {dockTab === 'terminal' ? (
        <TerminalPane
          sessionId={sessionId}
          runningRunCount={runningCount}
          onSwitchTab={openDockTab}
          onClose={() => setDockOpen(false)}
        />
      ) : (
        <RunPane
          workspaceId={workspaceId}
          hasWorkspace={hasWorkspace}
          runs={runs}
          runningRunCount={runningCount}
          selectedRunId={selectedRunId}
          onSelectRun={setSelectedRunId}
          onSwitchTab={openDockTab}
          onClose={() => setDockOpen(false)}
        />
      )}
    </section>
  );
}

function DockTabSwitcher({
  active,
  runningRunCount,
  onSwitchTab,
}: {
  active: 'terminal' | 'run';
  runningRunCount: number;
  onSwitchTab: (tab: 'terminal' | 'run') => void;
}) {
  return (
    <div className="flex items-center gap-2.5">
      <div className="hidden items-center gap-1.5 md:flex" aria-hidden>
        <span className="h-2.5 w-2.5 rounded-full bg-[#ff5f57]" />
        <span className="h-2.5 w-2.5 rounded-full bg-[#febc2e]" />
        <span className="h-2.5 w-2.5 rounded-full bg-[#28c840]" />
      </div>
      <SegmentedToggleButton
        aria-label="Dock panels"
        size="xs"
        options={[
          { value: 'terminal', label: 'Terminal', icon: <TerminalIcon className="h-3 w-3" /> },
          {
            value: 'run',
            label: 'Run',
            icon: <Play className="h-3 w-3" />,
            badge:
              runningRunCount > 0 ? (
                <span className="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 font-mono text-[0.625rem] font-semibold tabular-nums text-primary-foreground">
                  {runningRunCount}
                </span>
              ) : undefined,
          },
        ]}
        value={active}
        onValueChange={(v) => onSwitchTab(v as 'terminal' | 'run')}
      />
    </div>
  );
}

/* ============================================================================
 * Interactive Terminal Pane
 * ============================================================================ */

function TerminalPane({
  sessionId,
  runningRunCount,
  onSwitchTab,
  onClose,
}: {
  sessionId: string;
  runningRunCount: number;
  onSwitchTab: (tab: 'terminal' | 'run') => void;
  onClose: () => void;
}) {
  const navigate = useNavigate();
  const outputRef = useRef<HTMLPreElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const autoOpenedForRef = useRef<string | null>(null);

  const [terminalId, setTerminalId] = useState<string | null>(null);
  const [running, setRunning] = useState(false);
  const [output, setOutput] = useState('');
  const [opening, setOpening] = useState(false);
  const [sending, setSending] = useState(false);
  const [command, setCommand] = useState('');
  const [history, setHistory] = useState<string[]>([]);
  const [historyIdx, setHistoryIdx] = useState<number>(-1);
  const [draftBeforeHistory, setDraftBeforeHistory] = useState('');
  const [followBottom, setFollowBottom] = useState(true);

  const {
    data: status,
    isLoading: loadingStatus,
    error: statusError,
    refetch: refetchStatus,
  } = useQuery({
    queryKey: ['terminal-status', sessionId],
    queryFn: () => api.getTerminalStatus(sessionId),
    staleTime: 5_000,
  });

  // Reset local state when switching sessions
  useEffect(() => {
    setTerminalId(null);
    setRunning(false);
    setOutput('');
    autoOpenedForRef.current = null;
  }, [sessionId]);

  const openShell = useCallback(async () => {
    setOpening(true);
    try {
      const snap = await api.openTerminal(sessionId);
      setTerminalId(snap.terminalId ?? null);
      setRunning(snap.running);
      setOutput(snap.output ?? '');
      window.setTimeout(() => inputRef.current?.focus(), 40);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not open terminal');
    } finally {
      setOpening(false);
    }
  }, [sessionId]);

  // Auto-attach or auto-open once status confirms supported + enabled
  useEffect(() => {
    if (!status || !status.supported || !status.enabled) return;
    if (status.terminalId) {
      setTerminalId(status.terminalId);
      setRunning(status.running);
      return;
    }
    if (autoOpenedForRef.current !== sessionId) {
      autoOpenedForRef.current = sessionId;
      void openShell();
    }
  }, [status, sessionId, openShell]);

  // Poll terminal output every 500ms while active
  useEffect(() => {
    if (!status?.supported || !status?.enabled || !terminalId) return;
    let active = true;
    const poll = async () => {
      try {
        const snap = await api.readTerminal(sessionId, terminalId);
        if (!active) return;
        setRunning(snap.running);
        setOutput(snap.output ?? '');
      } catch {
        // transient poll error ignored
      }
    };
    void poll();
    const id = window.setInterval(() => void poll(), 500);
    return () => {
      active = false;
      window.clearInterval(id);
    };
  }, [sessionId, terminalId, status?.supported, status?.enabled]);

  // Sticky auto-scroll
  const cleaned = useMemo(() => cleanOutput(output), [output]);
  useEffect(() => {
    if (!followBottom || !outputRef.current) return;
    outputRef.current.scrollTop = outputRef.current.scrollHeight;
  }, [cleaned, followBottom]);

  const handleScroll = () => {
    const el = outputRef.current;
    if (!el) return;
    const atBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 40;
    setFollowBottom(atBottom);
  };

  const handleSend = async (e?: React.FormEvent) => {
    e?.preventDefault();
    if (sending) return;
    const text = command;
    setSending(true);
    try {
      if (text.trim()) {
        setHistory((prev) => {
          const filtered = prev[prev.length - 1] === text ? prev : [...prev, text];
          return filtered.slice(-50);
        });
      }
      setCommand('');
      setHistoryIdx(-1);
      setDraftBeforeHistory('');
      setFollowBottom(true);
      const snap = await api.sendTerminal(sessionId, text, terminalId ?? undefined);
      if (snap.terminalId) setTerminalId(snap.terminalId);
      setRunning(snap.running);
      setOutput(snap.output ?? '');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to send command');
    } finally {
      setSending(false);
      inputRef.current?.focus();
    }
  };

  const handleSignal = async () => {
    if (!terminalId) return;
    try {
      await api.signalTerminal(sessionId, 'SIGINT', terminalId);
      toast.success('Sent Ctrl+C (SIGINT)');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to send signal');
    }
  };

  const handleClear = async () => {
    if (!terminalId) return;
    try {
      await api.clearTerminal(sessionId, terminalId);
      setOutput('');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not clear terminal');
    }
  };

  const handleRestart = async () => {
    try {
      if (terminalId) {
        await api.closeTerminal(sessionId, terminalId);
      }
      setTerminalId(null);
      setOutput('');
      await openShell();
      toast.success('Restarted shell');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not restart shell');
    }
  };

  const handleInputKeyDown = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowUp') {
      if (history.length === 0) return;
      e.preventDefault();
      if (historyIdx === -1) {
        setDraftBeforeHistory(command);
        const nextIdx = history.length - 1;
        setHistoryIdx(nextIdx);
        setCommand(history[nextIdx]);
      } else if (historyIdx > 0) {
        const nextIdx = historyIdx - 1;
        setHistoryIdx(nextIdx);
        setCommand(history[nextIdx]);
      }
    } else if (e.key === 'ArrowDown') {
      if (historyIdx === -1) return;
      e.preventDefault();
      if (historyIdx < history.length - 1) {
        const nextIdx = historyIdx + 1;
        setHistoryIdx(nextIdx);
        setCommand(history[nextIdx]);
      } else {
        setHistoryIdx(-1);
        setCommand(draftBeforeHistory);
      }
    } else if (e.key === 'c' && e.ctrlKey && !e.metaKey && command.length === 0 && terminalId) {
      e.preventDefault();
      void handleSignal();
    }
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      {/* Header bar */}
      <div className="flex h-9 shrink-0 items-center justify-between gap-2 border-b border-border px-3">
        <div className="flex items-center gap-2.5">
          <DockTabSwitcher active="terminal" runningRunCount={runningRunCount} onSwitchTab={onSwitchTab} />
          {status?.supported && status?.enabled && terminalId && (
            <span
              className="hidden items-center gap-1.5 text-[0.6875rem] text-muted-foreground sm:inline-flex"
              title={`Terminal ${terminalId}`}
            >
              <span className={cn('h-1.5 w-1.5 rounded-full', running ? 'bg-success' : 'bg-muted-foreground/50')} />
              <span>{running ? 'Shell active' : 'Exited'}</span>
            </span>
          )}
        </div>

        <div className="flex items-center gap-1">
          {status?.supported && status?.enabled && terminalId && (
            <>
              <Button
                size="xs"
                variant="ghost"
                onClick={() => void handleSignal()}
                disabled={!running}
                title="Send Ctrl+C (SIGINT)"
              >
                <Ban className="h-3 w-3" />
                <span className="hidden sm:inline">Ctrl+C</span>
              </Button>
              <Button size="xs" variant="ghost" onClick={() => void handleClear()} title="Clear output">
                <Eraser className="h-3 w-3" />
                <span className="hidden md:inline">Clear</span>
              </Button>
              <Button size="xs" variant="ghost" onClick={() => void handleRestart()} disabled={opening} title="Restart shell">
                <RotateCw className={cn('h-3 w-3', opening && 'animate-spin')} />
                <span className="hidden md:inline">Restart</span>
              </Button>
              <CopyButton value={cleaned} label="Copy" copiedLabel="Copied" size="xs" iconOnly aria-label="Copy terminal output" />
            </>
          )}
          <Button size="icon-sm" variant="ghost" onClick={onClose} aria-label="Close dock" title="Close dock">
            <X className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
        </div>
      </div>

      {/* Body */}
      {loadingStatus ? (
        <div className="flex-1 space-y-2 p-4">
          <Skeleton className="h-4 w-48" />
          <Skeleton className="h-4 w-3/4" />
        </div>
      ) : statusError ? (
        <div className="flex flex-1 flex-col items-center justify-center gap-2 p-4 text-center">
          <p className="text-xs text-destructive-text">
            {statusError instanceof Error ? statusError.message : 'Unable to check terminal status.'}
          </p>
          <Button size="xs" variant="outline" onClick={() => void refetchStatus()}>
            Retry
          </Button>
        </div>
      ) : !status?.supported ? (
        <div className="flex flex-1 flex-col items-center justify-center gap-2 p-6 text-center">
          <p className="text-xs font-medium text-foreground">Interactive terminal is unavailable on Windows</p>
          <p className="max-w-md text-xs text-muted-foreground">
            Use the Run tab to execute discovered build, test, and dev commands in this workspace.
          </p>
          <Button size="xs" variant="outline" onClick={() => onSwitchTab('run')}>
            <Play className="h-3 w-3" />
            Switch to Run
          </Button>
        </div>
      ) : !status?.enabled ? (
        <div className="flex flex-1 flex-col items-center justify-center gap-2.5 p-6 text-center">
          <p className="text-xs font-medium text-foreground">Interactive terminals are disabled</p>
          <p className="max-w-md text-xs text-muted-foreground">
            Enable <code className="font-mono">enableTerminals</code> in Settings → Capabilities to run a persistent shell
            inside sessions.
          </p>
          <div className="flex items-center gap-2">
            <Button size="xs" variant="outline" onClick={() => navigate('/settings?tab=capabilities')}>
              <Settings className="h-3 w-3" />
              Open Capabilities settings
            </Button>
            <Button size="xs" variant="ghost" onClick={() => onSwitchTab('run')}>
              Use Run tab
            </Button>
          </div>
        </div>
      ) : (
        <>
          <div className="relative min-h-0 flex-1 overflow-hidden bg-[#0d0d0d]">
            <pre
              ref={outputRef}
              onScroll={handleScroll}
              className="h-full w-full overflow-auto px-3.5 py-2.5 font-mono text-xs leading-relaxed text-[#e5e5e5] whitespace-pre-wrap break-words"
            >
              {cleaned || (opening ? 'Starting shell…' : 'Shell ready. Type a command below and press Enter.')}
            </pre>

            {!followBottom && (
              <SoftPillButton
                size="xs"
                variant="light"
                onClick={() => {
                  setFollowBottom(true);
                  if (outputRef.current) outputRef.current.scrollTop = outputRef.current.scrollHeight;
                }}
                className="absolute bottom-2.5 right-3.5"
              >
                <ArrowDown className="h-3 w-3" />
                Bottom
              </SoftPillButton>
            )}
          </div>

          {/* Touch-friendly mobile terminal quick-keys */}
          <div className="flex shrink-0 items-center gap-1.5 overflow-x-auto border-t border-white/10 bg-[#121212] px-2.5 py-1 md:hidden">
            <button
              type="button"
              disabled={!terminalId}
              onClick={() => void handleSignal()}
              className="rounded border border-white/15 bg-white/5 px-2 py-0.5 font-mono text-[0.6875rem] text-[#e5e5e5] active:bg-white/20"
            >
              Ctrl+C
            </button>
            <button
              type="button"
              disabled={!terminalId}
              onClick={() => setCommand((c) => c + '\t')}
              className="rounded border border-white/15 bg-white/5 px-2 py-0.5 font-mono text-[0.6875rem] text-[#e5e5e5] active:bg-white/20"
            >
              Tab
            </button>
            <button
              type="button"
              disabled={!terminalId}
              onClick={() => void api.sendTerminal(sessionId, '\u0004', terminalId ?? undefined)}
              className="rounded border border-white/15 bg-white/5 px-2 py-0.5 font-mono text-[0.6875rem] text-[#e5e5e5] active:bg-white/20"
            >
              Ctrl+D
            </button>
            <button
              type="button"
              disabled={history.length === 0}
              onClick={() => {
                if (history.length === 0) return;
                const next = historyIdx === -1 ? history.length - 1 : Math.max(0, historyIdx - 1);
                setHistoryIdx(next);
                setCommand(history[next]);
              }}
              className="rounded border border-white/15 bg-white/5 px-2 py-0.5 font-mono text-[0.6875rem] text-[#e5e5e5] active:bg-white/20"
            >
              ↑ Prev
            </button>
            <button
              type="button"
              disabled={!terminalId}
              onClick={() => void handleClear()}
              className="ml-auto rounded border border-white/15 bg-white/5 px-2 py-0.5 font-mono text-[0.6875rem] text-[#a3a3a3] active:bg-white/20"
            >
              Clear
            </button>
          </div>

          <form
            onSubmit={(e) => void handleSend(e)}
            className="flex shrink-0 items-center gap-2 border-t border-white/10 bg-[#0d0d0d] px-3 py-1.5"
          >
            <span className="select-none font-mono text-xs font-semibold text-emerald-400" aria-hidden="true">
              $
            </span>
            <Input
              ref={inputRef}
              value={command}
              onChange={(e) => setCommand(e.target.value)}
              onKeyDown={handleInputKeyDown}
              disabled={opening || !terminalId}
              placeholder="Run a shell command… (↑/↓ history, Enter to send)"
              aria-label="Terminal command input"
              className="h-7 flex-1 border-0 bg-transparent px-1 font-mono text-xs text-[#f5f5f5] placeholder:text-[#737373] shadow-none focus:border-0 focus-visible:border-0"
            />
            <Button
              size="xs"
              type="submit"
              variant="secondary"
              disabled={sending || opening || !terminalId}
              className="border-white/15 bg-white/10 text-[#f5f5f5] hover:bg-white/20 hover:text-white"
            >
              <CornerDownLeft className="h-3 w-3" />
              Send
            </Button>
          </form>
        </>
      )}
    </div>
  );
}

/* ============================================================================
 * Project Run Supervisor Pane
 * ============================================================================ */

function RunPane({
  workspaceId,
  hasWorkspace,
  runs,
  runningRunCount,
  selectedRunId,
  onSelectRun,
  onSwitchTab,
  onClose,
}: {
  workspaceId: string;
  hasWorkspace: boolean;
  runs: RunSnapshot[];
  runningRunCount: number;
  selectedRunId: string | null;
  onSelectRun: (id: string | null) => void;
  onSwitchTab: (tab: 'terminal' | 'run') => void;
  onClose: () => void;
}) {
  const queryClient = useQueryClient();
  const outputRef = useRef<HTMLPreElement>(null);

  const [menuOpen, setMenuOpen] = useState(false);
  const [startingId, setStartingId] = useState<string | null>(null);
  const [stoppingId, setStoppingId] = useState<string | null>(null);
  const [followBottom, setFollowBottom] = useState(true);

  const {
    data: commandsData,
    isFetching: fetchingCommands,
    refetch: refetchCommands,
  } = useQuery({
    queryKey: ['run-commands', workspaceId],
    queryFn: () => api.listRunCommands(workspaceId),
    enabled: hasWorkspace,
    staleTime: 15_000,
  });

  const commands = commandsData?.commands ?? [];
  const groupedCommands = useMemo(() => {
    const map = new Map<string, ProjectCommand[]>();
    for (const cmd of commands) {
      const g = cmd.group || 'Commands';
      const arr = map.get(g) ?? [];
      arr.push(cmd);
      map.set(g, arr);
    }
    return Array.from(map.entries());
  }, [commands]);

  const sortedRuns = useMemo(
    () => [...runs].sort((a, b) => new Date(b.startedAt).getTime() - new Date(a.startedAt).getTime()),
    [runs],
  );

  const activeRun = useMemo(
    () => sortedRuns.find((r) => r.id === selectedRunId) ?? sortedRuns[0] ?? null,
    [sortedRuns, selectedRunId],
  );

  const cleaned = useMemo(() => cleanOutput(activeRun?.output ?? ''), [activeRun?.output]);

  useEffect(() => {
    if (!followBottom || !outputRef.current) return;
    outputRef.current.scrollTop = outputRef.current.scrollHeight;
  }, [cleaned, followBottom, activeRun?.id]);

  const handleStartCommand = async (cmd: ProjectCommand) => {
    setStartingId(cmd.id);
    setMenuOpen(false);
    try {
      const started = await api.startRun(workspaceId, cmd.id);
      onSelectRun(started.id);
      setFollowBottom(true);
      await queryClient.invalidateQueries({ queryKey: ['workspace-runs', workspaceId] });
      toast.success(`Started ${cmd.label}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `Could not start ${cmd.label}`);
    } finally {
      setStartingId(null);
    }
  };

  const handleStopRun = async (runId: string) => {
    setStoppingId(runId);
    try {
      await api.stopRun(runId);
      await queryClient.invalidateQueries({ queryKey: ['workspace-runs', workspaceId] });
      toast.success('Stop requested');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not stop process');
    } finally {
      setStoppingId(null);
    }
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      {/* Header bar */}
      <div className="flex h-9 shrink-0 items-center justify-between gap-2 border-b border-border px-3">
        <div className="flex min-w-0 items-center gap-2.5">
          <DockTabSwitcher active="run" runningRunCount={runningRunCount} onSwitchTab={onSwitchTab} />
          {hasWorkspace && (
            <Popover open={menuOpen} onOpenChange={setMenuOpen}>
              <PopoverTrigger asChild>
                <Button size="xs" variant="outline" className="gap-1">
                  <Play className="h-3 w-3" />
                  <span>Start command</span>
                  <ChevronDown className="h-3 w-3 text-muted-foreground" />
                </Button>
              </PopoverTrigger>
              <PopoverContent align="start" className="w-80 p-2">
                <div className="mb-1.5 flex items-center justify-between px-1.5">
                  <span className="text-xs font-semibold text-foreground">Project commands</span>
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    aria-label="Refresh commands"
                    onClick={() => void refetchCommands()}
                  >
                    <RefreshCw className={cn('h-3 w-3 text-muted-foreground', fetchingCommands && 'animate-spin')} />
                  </Button>
                </div>
                {commands.length === 0 ? (
                  <p className="px-2 py-4 text-center text-xs text-muted-foreground">
                    No runnable scripts detected in this workspace.
                  </p>
                ) : (
                  <div className="max-h-64 space-y-2 overflow-y-auto pr-0.5">
                    {groupedCommands.map(([group, items]) => (
                      <div key={group} className="space-y-0.5">
                        <div className="px-2 py-0.5 text-[0.6875rem] font-medium text-muted-foreground">{group}</div>
                        {items.map((cmd) => (
                          <button
                            key={cmd.id}
                            type="button"
                            disabled={startingId === cmd.id}
                            onClick={() => void handleStartCommand(cmd)}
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
              </PopoverContent>
            </Popover>
          )}
        </div>

        <div className="flex items-center gap-1">
          {activeRun?.running && (
            <Button
              size="xs"
              variant="destructive"
              disabled={stoppingId === activeRun.id || activeRun.stopRequested}
              onClick={() => void handleStopRun(activeRun.id)}
            >
              <Square className="h-3 w-3 fill-current" />
              {activeRun.stopRequested ? 'Stopping…' : 'Stop'}
            </Button>
          )}
          {activeRun && (
            <CopyButton value={cleaned} label="Copy" copiedLabel="Copied" size="xs" iconOnly aria-label="Copy run output" />
          )}
          <Button size="icon-sm" variant="ghost" onClick={onClose} aria-label="Close dock" title="Close dock">
            <X className="h-3.5 w-3.5 text-muted-foreground" />
          </Button>
        </div>
      </div>

      {/* Body */}
      {!hasWorkspace ? (
        <div className="flex flex-1 flex-col items-center justify-center p-6 text-center text-xs text-muted-foreground">
          Attach this session to a workspace folder to discover and run project commands.
        </div>
      ) : sortedRuns.length === 0 ? (
        <div className="flex flex-1 flex-col items-center justify-center gap-3 p-6 text-center">
          <div className="space-y-1">
            <p className="text-xs font-medium text-foreground">No commands running</p>
            <p className="text-xs text-muted-foreground">
              {commands.length > 0
                ? 'Pick a discovered project command below to run and stream its output here.'
                : 'No build, dev, or test commands were detected in this workspace folder.'}
            </p>
          </div>
          {commands.length > 0 && (
            <div className="flex max-w-2xl flex-wrap items-center justify-center gap-1.5">
              {commands.slice(0, 6).map((cmd) => (
                <Button
                  key={cmd.id}
                  size="xs"
                  variant="outline"
                  disabled={startingId === cmd.id}
                  onClick={() => void handleStartCommand(cmd)}
                  className="font-mono text-[0.6875rem]"
                >
                  <Play className="h-3 w-3" />
                  {cmd.label}
                </Button>
              ))}
            </div>
          )}
        </div>
      ) : (
        <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
          {/* Run history pills */}
          <div className="flex shrink-0 items-center gap-1.5 overflow-x-auto border-b border-border bg-card/60 px-3 py-1.5">
            {sortedRuns.map((run) => {
              const selected = activeRun?.id === run.id;
              const ok = !run.running && run.exitCode === 0;
              const failed = !run.running && run.exitCode !== 0 && run.exitCode != null;
              return (
                <button
                  key={run.id}
                  type="button"
                  onClick={() => {
                    onSelectRun(run.id);
                    setFollowBottom(true);
                  }}
                  className={cn(
                    'inline-flex shrink-0 items-center gap-1.5 rounded-md border px-2 py-0.5 text-xs transition-colors cursor-pointer',
                    selected
                      ? 'border-border-strong bg-card font-medium text-foreground shadow-[var(--shadow-sm)]'
                      : 'border-transparent text-muted-foreground hover:bg-accent/70 hover:text-foreground',
                  )}
                >
                  <span
                    className={cn(
                      'h-1.5 w-1.5 rounded-full',
                      run.running
                        ? 'animate-pulse bg-primary'
                        : ok
                          ? 'bg-success'
                          : failed
                            ? 'bg-destructive'
                            : 'bg-muted-foreground',
                    )}
                  />
                  <span className="max-w-[180px] truncate">{run.label}</span>
                  {!run.running && run.exitCode != null && (
                    <span className="font-mono text-[0.625rem] tabular-nums text-muted-foreground">
                      ({run.exitCode})
                    </span>
                  )}
                </button>
              );
            })}
          </div>

          {/* Selected run metadata + output */}
          {activeRun && (
            <>
              <div className="flex shrink-0 items-center justify-between gap-2 border-b border-border/60 bg-background/60 px-3.5 py-1 text-[0.6875rem] text-muted-foreground">
                <code className="min-w-0 truncate font-mono text-foreground/85" title={activeRun.commandLine}>
                  $ {activeRun.commandLine}
                </code>
                <div className="flex shrink-0 items-center gap-2 tabular-nums">
                  {activeRun.running ? (
                    <Badge variant="default">Running · PID {activeRun.processId}</Badge>
                  ) : (
                    <Badge variant={activeRun.exitCode === 0 ? 'success' : 'destructive'}>
                      Exit {activeRun.exitCode ?? 'stopped'}
                    </Badge>
                  )}
                </div>
              </div>

              <div className="relative min-h-0 flex-1 overflow-hidden bg-[#0d0d0d]">
                <pre
                  ref={outputRef}
                  onScroll={() => {
                    const el = outputRef.current;
                    if (!el) return;
                    setFollowBottom(el.scrollHeight - el.scrollTop - el.clientHeight < 40);
                  }}
                  className="h-full w-full overflow-auto px-3.5 py-2.5 font-mono text-xs leading-relaxed text-[#e5e5e5] whitespace-pre-wrap break-words"
                >
                  {cleaned || (activeRun.running ? 'Waiting for output…' : '(No output)')}
                </pre>

                {!followBottom && (
                  <SoftPillButton
                    size="xs"
                    variant="light"
                    onClick={() => {
                      setFollowBottom(true);
                      if (outputRef.current) outputRef.current.scrollTop = outputRef.current.scrollHeight;
                    }}
                    className="absolute bottom-2.5 right-3.5"
                  >
                    <ArrowDown className="h-3 w-3" />
                    Bottom
                  </SoftPillButton>
                )}
              </div>
            </>
          )}
        </div>
      )}
    </div>
  );
}
