import {useCallback, useEffect, useMemo, useRef, useState} from 'react';
import {Box, useApp, useInput, usePaste, useStdout, useWindowSize, type Key} from 'ink';
import type {HarnessCoreClient} from '../src/api/core-client';
import type {
  SessionSnapshot,
  SettingsSnapshot,
  SlashCommand,
  SystemInfo,
} from '../src/api/types';
import type {TuiRunOptions} from './lib/args';
import {
  commandSuggestions,
  effortChoices,
  filterSessions,
  findConfiguredModel,
  isExactCommandInput,
  modelChoices,
  orderedDelegations,
  parseModelRoute,
  PERMISSION_CHOICES,
  splitCommand,
  mergeCommands,
} from './lib/commands';
import {
  describeError,
  resolveWorkspaceRoot,
  samePath,
  workspaceExists,
} from './lib/format';
import {interactionModal, type ModalState} from './lib/modals';
import type {UITone} from './lib/theme';
import {listDetailItems} from './lib/transcript';
import {type FlashState} from './components/Composer';
import {BootScreen, Footer, Header, type Screen} from './components/Chrome';
import {Composer} from './components/Composer';
import {ModalView} from './components/Modals';
import {RightRail} from './components/RightRail';
import {Transcript} from './components/Transcript';
import {AgentsView, TasksView} from './components/Views';

export interface TuiAppProps {
  client: HarnessCoreClient;
  options: TuiRunOptions;
  onSessionMeta?: (meta: {id: string; title: string} | null) => void;
}

interface WorkspaceItem {
  id: string;
  name: string;
  root: string;
}

interface CommandBusy {
  sessionId: string;
  name: string;
  content: string;
}

type QuestionModal = Extract<ModalState, {type: 'interaction'}>;

function prevRuneIndex(text: string, index: number): number {
  if (index <= 0) return 0;
  index--;
  if (index > 0 && /[\uDC00-\uDFFF]/.test(text[index]!) && /[\uD800-\uDBFF]/.test(text[index - 1]!)) index--;
  return index;
}

function nextRuneIndex(text: string, index: number): number {
  if (index >= text.length) return text.length;
  index++;
  if (index < text.length && /[\uDC00-\uDFFF]/.test(text[index]!) && /[\uD800-\uDBFF]/.test(text[index - 1]!)) index++;
  return index;
}

const PRINTABLE_CONTROL = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g;

export function TuiApp({client, options, onSessionMeta}: TuiAppProps) {
  const {exit} = useApp();
  const {columns, rows} = useWindowSize();
  const {stdout} = useStdout();
  const [booting, setBooting] = useState(true);
  const [bootError, setBootError] = useState<string | null>(null);
  const [systemInfo, setSystemInfo] = useState<SystemInfo | null>(null);
  const [settings, setSettings] = useState<SettingsSnapshot | null>(null);
  const [workspace, setWorkspace] = useState<WorkspaceItem | null>(null);
  const [workspaceRoot, setWorkspaceRoot] = useState(() => resolveWorkspaceRoot(options.workspace));
  const [snapshot, setSnapshotState] = useState<SessionSnapshot | null>(null);
  const [serverCommands, setServerCommands] = useState<SlashCommand[]>([]);
  const [screen, setScreen] = useState<Screen>('chat');
  const [modal, setModal] = useState<ModalState | null>(null);
  const [input, setInput] = useState('');
  const [cursor, setCursor] = useState(0);
  const [menuIndex, setMenuIndex] = useState(0);
  const [menuDismissedFor, setMenuDismissedFor] = useState<string | null>(null);
  const [agentIndex, setAgentIndex] = useState(0);
  const [followVersion, setFollowVersion] = useState(0);
  const [expandedDetails, setExpandedDetails] = useState<Set<string>>(() => new Set());
  const [selectedDetail, setSelectedDetail] = useState<string | null>(null);
  const [transcriptScroll, setTranscriptScroll] = useState(0);
  const [flash, setFlash] = useState<FlashState | null>(null);
  const [commandBusy, setCommandBusy] = useState<CommandBusy | null>(null);
  const [pollBoost, setPollBoost] = useState(false);
  const [spin, setSpin] = useState(0);

  const snapshotRef = useRef<SessionSnapshot | null>(null);
  const sessionIdRef = useRef<string | null>(null);
  const takeRef = useRef(1000);
  const workspacesRef = useRef<WorkspaceItem[]>([]);
  const dismissedPendingRef = useRef(new Set<string>());
  const refreshSeqRef = useRef(0);
  const lastRefreshErrorRef = useRef<string | null>(null);
  const edgeJumpRef = useRef(true);
  const historyRef = useRef<string[]>([]);
  const historyIndexRef = useRef(-1);
  const historyDraftRef = useRef('');
  const lastCtrlCRef = useRef(0);
  const flashTimerRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const boostTimerRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  const allCommands = useMemo(() => mergeCommands(serverCommands), [serverCommands]);
  const suggestions = useMemo(() => commandSuggestions(input, allCommands), [input, allCommands]);
  const menuVisible =
    !modal && screen === 'chat' && menuDismissedFor !== input && suggestions.length > 0 && !/\s/.test(input);
  const clampedMenuIndex = Math.min(menuIndex, Math.max(0, suggestions.length - 1));
  const isRunning = Boolean(
    snapshot?.running ||
      snapshot?.compacting ||
      snapshot?.delegations.some(delegation => delegation.isInProgress),
  );
  const pendingHidden =
    !modal && snapshot ? snapshot.pendingInteractions.length : 0;
  const queueCount = (snapshot?.queue.nextTurn.length ?? 0) + (snapshot?.queue.nextStep.length ?? 0);
  const queueFirst = snapshot?.queue.nextTurn[0] ?? snapshot?.queue.nextStep[0] ?? null;
  const detailItems = useMemo(() => (snapshot ? listDetailItems(snapshot) : []), [snapshot]);
  const detailKeys = useMemo(() => detailItems.map(item => item.key), [detailItems]);

  const showFlash = useCallback((text: string, tone: UITone = 'default', ms = 4000) => {
    if (flashTimerRef.current) clearTimeout(flashTimerRef.current);
    setFlash({text: text.replace(/\s+/g, ' ').trim(), tone});
    flashTimerRef.current = setTimeout(() => setFlash(null), ms);
  }, []);

  const pulseFastPoll = useCallback(() => {
    setPollBoost(true);
    if (boostTimerRef.current) clearTimeout(boostTimerRef.current);
    boostTimerRef.current = setTimeout(() => setPollBoost(false), 3000);
  }, []);

  const moveDetailSelection = useCallback(
    (direction: -1 | 1) => {
      setSelectedDetail(current => {
        if (detailKeys.length === 0) return null;
        if (!current) return detailKeys[detailKeys.length - 1] ?? null;
        const index = detailKeys.indexOf(current);
        if (index < 0) return detailKeys[detailKeys.length - 1] ?? null;
        return detailKeys[Math.max(0, Math.min(detailKeys.length - 1, index + direction))] ?? current;
      });
    },
    [detailKeys],
  );

  const toggleDetail = useCallback((key: string) => {
    setExpandedDetails(current => {
      const next = new Set(current);
      if (next.has(key)) next.delete(key);
      else next.add(key);
      return next;
    });
  }, []);

  const toggleAllThinking = useCallback(() => {
    const reasoningKeys = detailItems.filter(item => item.kind === 'reasoning').map(item => item.key);
    if (reasoningKeys.length === 0) {
      showFlash('No thought-process blocks in this session.', 'dim');
      return;
    }
    const expand = reasoningKeys.some(key => !expandedDetails.has(key));
    setExpandedDetails(current => {
      const next = new Set(current);
      for (const key of reasoningKeys) {
        if (expand) next.add(key);
        else next.delete(key);
      }
      return next;
    });
    showFlash('Thought-process blocks are now ' + (expand ? 'expanded' : 'collapsed') + '.', 'success');
  }, [detailItems, expandedDetails, showFlash]);

  const adoptSnapshot = useCallback((next: SessionSnapshot | null, adoptWorkspace: boolean) => {
    sessionIdRef.current = next?.id ?? null;
    snapshotRef.current = next;
    setSnapshotState(next);
    if (!next) return;
    setAgentIndex(current => Math.min(current, Math.max(0, orderedDelegations(next).length - 1)));
    if (adoptWorkspace) {
      const matched = workspacesRef.current.find(item => item.id === next.workspaceId);
      if (matched) setWorkspace(matched);
      if (next.cwd) setWorkspaceRoot(next.cwd);
    }
  }, []);

  const refreshSnapshot = useCallback(async (): Promise<SessionSnapshot | null> => {
    const id = sessionIdRef.current;
    if (!id) return null;
    const sequence = ++refreshSeqRef.current;
    try {
      const next = await client.getSessionSnapshot(id, takeRef.current);
      if (sequence !== refreshSeqRef.current || sessionIdRef.current !== id) return null;
      lastRefreshErrorRef.current = null;
      const previous = snapshotRef.current;
      if (
        previous &&
        !previous.running &&
        !previous.compacting &&
        !previous.delegations.some(delegation => delegation.isInProgress) &&
        previous.id === next.id &&
        previous.lastSeq === next.lastSeq &&
        previous.running === next.running &&
        previous.compacting === next.compacting &&
        previous.status === next.status &&
        JSON.stringify(previous.pendingInteractions) === JSON.stringify(next.pendingInteractions) &&
        JSON.stringify(previous.queue) === JSON.stringify(next.queue) &&
        JSON.stringify(previous.todos) === JSON.stringify(next.todos) &&
        JSON.stringify(previous.delegations) === JSON.stringify(next.delegations)
      ) {
        return previous;
      }
      adoptSnapshot(next, false);
      return next;
    } catch (error) {
      if (sequence !== refreshSeqRef.current || sessionIdRef.current !== id) return null;
      const message = describeError(error);
      if (lastRefreshErrorRef.current !== message) {
        lastRefreshErrorRef.current = message;
        showFlash(`Refresh failed: ${message}`, 'danger', 7000);
      }
      return null;
    }
  }, [adoptSnapshot, client, showFlash]);

  // ---- boot -----------------------------------------------------------------

  useEffect(() => {
    let cancelled = false;
    void (async () => {
      try {
        const root = resolveWorkspaceRoot(options.workspace);
        if (!workspaceExists(root)) throw new Error(`workspace folder does not exist: ${root}`);
        if (cancelled) return;
        const [sys, loadedSettings, workspaceList, commandResponse] = await Promise.all([
          client.getSystemInfo(),
          client.getSettings(),
          client.listWorkspaces(),
          client.listSessionCommands(),
        ]);
        if (cancelled) return;
        setSystemInfo(sys);
        setSettings(loadedSettings);
        setServerCommands(commandResponse.commands);

        let available = workspaceList.workspaces;
        let matched = available.find(item => samePath(item.root, root));
        if (!matched) {
          const added = await client.addWorkspace(root.split(/[\\/]/).filter(Boolean).at(-1) ?? root, root);
          matched = {...added, order: available.length};
          available = [...available, matched];
        }
        if (cancelled) return;
        workspacesRef.current = available;
        setWorkspace(matched);
        setWorkspaceRoot(matched.root);

        let snap: SessionSnapshot | null = null;
        if (options.resume) {
          snap = await client.getSessionSnapshot(options.resume, takeRef.current);
        } else if (options.continue) {
          const summaries = await client.listSessionSummaries();
          const candidate = summaries.sessions
            .filter(session => session.workspaceId === matched!.id && !session.archived && !session.parentSession && session.eventCount > 0)
            .sort((a, b) => b.updatedAt - a.updatedAt)[0];
          if (candidate) snap = await client.getSessionSnapshot(candidate.id, takeRef.current);
        }
        if (!snap) {
          const created = await client.createSession(matched.id);
          snap = await client.getSessionSnapshot(created.id, takeRef.current);
        }
        if (cancelled) return;

        if (options.model) {
          const route = parseModelRoute(options.model);
          if (!route || !findConfiguredModel(loadedSettings, route.provider, route.model)) {
            throw new Error(
              `unknown model route '${options.model}' — use a configured provider/model, or run \`blazorly\` to add one`,
            );
          }
          await client.setSessionModel(snap.id, route.provider, route.model);
          snap = await client.getSessionSnapshot(snap.id, takeRef.current);
        }
        if (options.permission) {
          const permission = options.permission.trim().toLowerCase();
          if (!PERMISSION_CHOICES.some(choice => choice.id === permission)) {
            throw new Error('permission must be read-only, workspace-write or full-access');
          }
          await client.setSessionSandbox(snap.id, permission);
          snap = await client.getSessionSnapshot(snap.id, takeRef.current);
        }
        if (options.effort) {
          const effort = options.effort.trim();
          await client.setSessionModel(
            snap.id,
            snap.route.provider,
            snap.route.model,
            effort.toLowerCase() === 'default' ? '' : effort,
          );
          snap = await client.getSessionSnapshot(snap.id, takeRef.current);
        }
        if (options.model || options.permission || options.effort) {
          setSettings(await client.getSettings());
        }
        if (cancelled) return;

        const resumedWorkspace = available.find(item => item.id === snap!.workspaceId);
        if (resumedWorkspace) {
          setWorkspace(resumedWorkspace);
          setWorkspaceRoot(resumedWorkspace.root);
        }
        if (snap.cwd) setWorkspaceRoot(snap.cwd);
        adoptSnapshot(snap, false);
        setBooting(false);
      } catch (error) {
        if (!cancelled) {
          setBootError(describeError(error));
          setBooting(false);
        }
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [
    adoptSnapshot,
    client,
    options.continue,
    options.effort,
    options.model,
    options.permission,
    options.resume,
    options.workspace,
  ]);

  useEffect(() => {
    onSessionMeta?.(snapshot ? {id: snapshot.id, title: snapshot.title} : null);
  }, [onSessionMeta, snapshot?.id, snapshot?.title]);

  useEffect(
    () => () => {
      if (flashTimerRef.current) clearTimeout(flashTimerRef.current);
      if (boostTimerRef.current) clearTimeout(boostTimerRef.current);
    },
    [],
  );

  useEffect(() => {
    // Ink 8 does not expose wheel events, so enable SGR mouse reporting for the alternate screen
    // and let the active ScrollView parse wheel-up/down records from stdin. Skip non-TTY test streams.
    if ((stdout as unknown as {isTTY?: boolean}).isTTY !== true) return;
    stdout.write('\x1b[?1000h\x1b[?1006h');
    return () => {
      stdout.write('\x1b[?1006l\x1b[?1000l');
    };
  }, [stdout]);

  // ---- polling and animation ------------------------------------------------

  const runningDelegation = snapshot?.delegations.some(delegation => delegation.isInProgress) ?? false;
  const pollDelay =
    pollBoost || commandBusy || snapshot?.running || snapshot?.compacting || runningDelegation
      ? 250
      : (snapshot?.pendingInteractions.length ?? 0) > 0
        ? 1000
        : 4000;

  useEffect(() => {
    if (!snapshot) return;
    const timer = setInterval(() => void refreshSnapshot(), pollDelay);
    return () => clearInterval(timer);
  }, [pollDelay, refreshSnapshot, snapshot?.id]);

  useEffect(() => {
    if (!(commandBusy || isRunning || flash)) return;
    const timer = setInterval(() => setSpin(value => value + 1), 100);
    return () => clearInterval(timer);
  }, [commandBusy, flash, isRunning]);

  // ---- pending interactions auto-open ---------------------------------------

  useEffect(() => {
    if (booting || bootError || modal || !snapshot) return;
    const pending = snapshot.pendingInteractions.find(item => !dismissedPendingRef.current.has(item.id));
    if (pending) setModal(interactionModal(pending));
  }, [bootError, booting, modal, snapshot]);

  // A selection only ever points at a detail card in the chat transcript. Drop it when
  // the card disappears (session switch, history replacement) or another view opens.
  useEffect(() => {
    if (selectedDetail && !detailKeys.includes(selectedDetail)) setSelectedDetail(null);
  }, [detailKeys, selectedDetail]);

  useEffect(() => {
    if (screen !== 'chat' || modal) setSelectedDetail(null);
  }, [screen, modal]);

  // ---- session helpers -------------------------------------------------------

  const clearInputState = useCallback(() => {
    setInput('');
    setCursor(0);
    setMenuIndex(0);
    setMenuDismissedFor(null);
    historyIndexRef.current = -1;
    historyDraftRef.current = '';
  }, []);

  const resetInputWith = useCallback((value: string, nextCursor = value.length) => {
    setInput(value);
    setCursor(nextCursor);
    setMenuIndex(0);
    setMenuDismissedFor(null);
    historyIndexRef.current = -1;
  }, []);

  const addHistory = useCallback((content: string) => {
    if (!content) return;
    const items = historyRef.current;
    if (items.at(-1) !== content) items.push(content);
    if (items.length > 200) items.shift();
    historyIndexRef.current = -1;
    historyDraftRef.current = '';
  }, []);

  const historyStep = useCallback((direction: -1 | 1) => {
    const items = historyRef.current;
    if (items.length === 0) return;
    if (direction < 0) {
      if (historyIndexRef.current === -1) {
        if (input.length > 0) return;
        historyDraftRef.current = input;
        historyIndexRef.current = items.length - 1;
      } else if (historyIndexRef.current > 0) {
        historyIndexRef.current--;
      }
    } else if (historyIndexRef.current === -1) {
      return;
    } else if (historyIndexRef.current < items.length - 1) {
      historyIndexRef.current++;
    } else {
      historyIndexRef.current = -1;
      resetInputWith(historyDraftRef.current);
      return;
    }
    const value = items[historyIndexRef.current] ?? '';
    setInput(value);
    setCursor(value.length);
    setMenuIndex(0);
    setMenuDismissedFor(null);
  }, [input, resetInputWith]);

  const applySession = useCallback(
    (next: SessionSnapshot, message: string) => {
      dismissedPendingRef.current.clear();
      takeRef.current = 1000;
      setScreen('chat');
      setModal(null);
      setInput('');
      setCursor(0);
      setMenuIndex(0);
      setMenuDismissedFor(null);
      historyIndexRef.current = -1;
      historyDraftRef.current = '';
      setAgentIndex(0);
      setExpandedDetails(new Set());
      setSelectedDetail(null);
      setFollowVersion(value => value + 1);
      adoptSnapshot(next, true);
      showFlash(message, 'success');
    },
    [adoptSnapshot, showFlash],
  );

  const switchSession = useCallback(
    async (id: string, message: string) => {
      if (commandBusy) {
        showFlash('A command is still running — wait for it to finish before switching sessions.', 'warning');
        return;
      }
      try {
        const next = await client.getSessionSnapshot(id, takeRef.current);
        applySession(next, message);
      } catch (error) {
        showFlash(`Could not open session: ${describeError(error)}`, 'danger', 7000);
      }
    },
    [applySession, client, commandBusy, showFlash],
  );

  const newSession = useCallback(async () => {
    if (!snapshotRef.current || !workspace) return;
    if (commandBusy || isRunning) {
      showFlash('Still running — wait for the current turn or command to finish before switching sessions.', 'warning');
      return;
    }
    if (snapshotRef.current.totalNodes === 0 && snapshotRef.current.stats.turns === 0) {
      setScreen('chat');
      setModal(null);
      showFlash('Already in a new session.', 'dim');
      return;
    }
    try {
      const created = await client.createSession(workspace.id);
      const next = await client.getSessionSnapshot(created.id, takeRef.current);
      applySession(next, 'New session');
    } catch (error) {
      showFlash(`Could not start a new session: ${describeError(error)}`, 'danger', 8000);
    }
  }, [applySession, client, commandBusy, isRunning, showFlash, workspace]);

  const openSessions = useCallback(async () => {
    if (commandBusy || isRunning) {
      showFlash('Still running — wait for the current turn or command to finish before switching sessions.', 'warning');
      return;
    }
    try {
      const response = await client.listSessionSummaries();
      const current = snapshotRef.current;
      const scoped = response.sessions
        .filter(
          session =>
            !session.archived &&
            !session.parentSession &&
            (session.workspaceId === workspace?.id || session.id === current?.id) &&
            (session.eventCount > 0 || session.id === current?.id),
        )
        .sort((a, b) => b.updatedAt - a.updatedAt);
      const currentIndex = scoped.findIndex(session => session.id === current?.id);
      setModal({type: 'sessions', filter: '', index: Math.max(0, currentIndex), sessions: scoped});
    } catch (error) {
      showFlash(describeError(error), 'danger', 7000);
    }
  }, [client, commandBusy, isRunning, showFlash, workspace?.id]);

  const resumeById = useCallback(
    async (arg: string) => {
      if (commandBusy || isRunning) {
        showFlash('Still running — wait for the current turn or command to finish before switching sessions.', 'warning');
        return;
      }
      const value = arg.trim();
      if (!value) return;
      try {
        if (value.length >= 12) {
          await switchSession(value, 'Resumed session');
          return;
        }
        const response = await client.listSessionSummaries();
        const matches = response.sessions.filter(
          session => !session.archived && session.id.toLowerCase().startsWith(value.toLowerCase()),
        );
        if (matches.length === 1) await switchSession(matches[0]!.id, 'Resumed session');
        else showFlash(
          matches.length === 0 ? `No resumable session matches '${value}'.` : `'${value}' is ambiguous — type more of the session id.`,
          'warning',
          6000,
        );
      } catch (error) {
        showFlash(`Could not resume session: ${describeError(error)}`, 'danger', 7000);
      }
    },
    [client, commandBusy, isRunning, showFlash, switchSession],
  );

  const stopTurn = useCallback(async () => {
    if (commandBusy) {
      showFlash('A command is still running — wait for it to finish.', 'warning');
      return;
    }
    if (!snapshotRef.current || !isRunning) {
      showFlash('No turn is running.', 'dim');
      return;
    }
    try {
      await client.cancelSession(snapshotRef.current.id);
      showFlash('Stopping the running turn…', 'warning');
      pulseFastPoll();
      await refreshSnapshot();
    } catch (error) {
      showFlash(describeError(error), 'danger', 7000);
    }
  }, [client, commandBusy, isRunning, pulseFastPoll, refreshSnapshot, showFlash]);

  const openPending = useCallback(async () => {
    let current = snapshotRef.current;
    if (!current) return;
    if (current.pendingInteractions.length === 0) current = (await refreshSnapshot()) ?? current;
    const pending = current.pendingInteractions[0];
    if (!pending) {
      showFlash('No pending questions or approvals.', 'dim');
      return;
    }
    dismissedPendingRef.current.delete(pending.id);
    setModal(interactionModal(pending));
  }, [refreshSnapshot, showFlash]);

  const loadEarlier = useCallback(async () => {
    const current = snapshotRef.current;
    if (!current) return;
    if (!current.hasMoreNodes) {
      showFlash('The full transcript is already loaded.', 'dim');
      return;
    }
    takeRef.current += 1000;
    await refreshSnapshot();
    showFlash('Loaded earlier transcript entries.', 'success');
  }, [refreshSnapshot, showFlash]);

  const clearCompletedTodos = useCallback(async () => {
    const current = snapshotRef.current;
    if (!current) return;
    if (!current.todos.some(todo => todo.status === 'completed')) {
      showFlash('No completed tasks to clear.', 'dim');
      return;
    }
    try {
      await client.clearTodos(current.id, 'completed');
      await refreshSnapshot();
      showFlash('Cleared completed tasks.', 'success');
    } catch (error) {
      showFlash(describeError(error), 'danger', 7000);
    }
  }, [client, refreshSnapshot, showFlash]);

  const setPermission = useCallback(
    async (mode: string) => {
      const current = snapshotRef.current;
      if (!current) return;
      const permission = mode.trim().toLowerCase();
      if (!PERMISSION_CHOICES.some(choice => choice.id === permission)) {
        showFlash('usage: /permission <read-only|workspace-write|full-access>', 'warning');
        return;
      }
      try {
        await client.setSessionSandbox(current.id, permission);
        setModal(null);
        await refreshSnapshot();
        showFlash(`Permission preset switched to ${permission}.`, 'success');
      } catch (error) {
        showFlash(describeError(error), 'danger', 7000);
      }
    },
    [client, refreshSnapshot, showFlash],
  );

  const setEffort = useCallback(
    async (value: string) => {
      const current = snapshotRef.current;
      if (!current) return;
      if (!current.route.hasModelRoute) {
        showFlash('Pick a model before changing reasoning effort.', 'warning');
        return;
      }
      const effort = value.trim().toLowerCase();
      try {
        await client.setSessionModel(
          current.id,
          current.route.provider,
          current.route.model,
          effort === 'default' || effort === 'reset' ? '' : effort,
        );
        setModal(null);
        await refreshSnapshot();
        showFlash(`Reasoning effort set to ${effort}.`, 'success');
      } catch (error) {
        showFlash(describeError(error), 'danger', 7000);
      }
    },
    [client, refreshSnapshot, showFlash],
  );

  const setModelRoute = useCallback(
    async (value: string) => {
      const current = snapshotRef.current;
      if (!current) return;
      const route = parseModelRoute(value);
      if (!route) {
        showFlash('usage: /model <provider>/<model> — or /model to pick', 'warning');
        return;
      }
      let freshSettings = settings;
      try {
        freshSettings = await client.getSettings();
        setSettings(freshSettings);
      } catch {
        // keep existing settings for validation/display
      }
      if (!findConfiguredModel(freshSettings, route.provider, route.model)) {
        showFlash(
          `Model route '${route.provider}/${route.model}' is not configured. Run \`blazorly\` → Settings → Providers.`,
          'warning',
          7000,
        );
        return;
      }
      try {
        await client.setSessionModel(current.id, route.provider, route.model);
        setModal(null);
        await refreshSnapshot();
        showFlash(`Model switched to ${route.provider}/${route.model}.`, 'success');
      } catch (error) {
        showFlash(describeError(error), 'danger', 7000);
      }
    },
    [client, refreshSnapshot, settings, showFlash],
  );

  const openModelPicker = useCallback(async () => {
    let freshSettings = settings;
    try {
      freshSettings = await client.getSettings();
      setSettings(freshSettings);
    } catch {
      // keep stale settings usable
    }
    const items = modelChoices(freshSettings);
    const route = snapshotRef.current?.route;
    const currentIndex = route
      ? items.findIndex(choice => choice.provider === route.provider && choice.model.id === route.model)
      : -1;
    setModal({type: 'model', filter: '', index: Math.max(0, currentIndex)});
  }, [client, settings]);

  const chooseModel = useCallback(
    async (picker: Extract<ModalState, {type: 'model'}>) => {
      const current = snapshotRef.current;
      if (!current) return;
      const items = modelChoices(settings, picker.filter);
      if (items.length === 0) {
        setModal({...picker, error: 'No configured models match. Run `blazorly` to add a provider in Settings.'});
        return;
      }
      const choice = items[Math.max(0, Math.min(picker.index, items.length - 1))]!;
      try {
        await client.setSessionModel(current.id, choice.provider, choice.model.id);
        setModal(null);
        await refreshSnapshot();
        showFlash(`Model switched to ${choice.provider}/${choice.model.id}.`, 'success');
      } catch (error) {
        setModal({...picker, error: describeError(error)});
      }
    },
    [client, refreshSnapshot, settings, showFlash],
  );

  const chooseSession = useCallback(
    async (picker: Extract<ModalState, {type: 'sessions'}>) => {
      const items = filterSessions(picker.sessions, picker.filter);
      if (items.length === 0) {
        setModal({...picker, error: 'No saved sessions match.'});
        return;
      }
      const choice = items[Math.max(0, Math.min(picker.index, items.length - 1))]!;
      setModal(null);
      clearInputState();
      await switchSession(choice.id, `Resumed ${choice.title}`);
    },
    [clearInputState, switchSession],
  );

  const answerInteraction = useCallback(
    async (target: QuestionModal, answer: string) => {
      const id = target.interaction.id;
      dismissedPendingRef.current.add(id);
      setModal(null);
      setSnapshotState(previous => {
        const updated = previous
          ? {...previous, pendingInteractions: previous.pendingInteractions.filter(item => item.id !== id)}
          : previous;
        snapshotRef.current = updated;
        return updated;
      });
      try {
        await client.answerInteraction(id, answer);
        const next = await refreshSnapshot();
        if (!next?.pendingInteractions.some(item => item.id === id)) dismissedPendingRef.current.delete(id);
      } catch (error) {
        showFlash(describeError(error), 'danger', 7000);
        await refreshSnapshot();
      }
    },
    [client, refreshSnapshot, showFlash],
  );

  const advanceQuestion = useCallback(
    (target: QuestionModal, changes: Partial<QuestionModal>): QuestionModal => {
      const questions = target.interaction.questions ?? [];
      if (target.questionIndex >= questions.length - 1) return {...target, ...changes};
      const nextQuestion = target.questionIndex + 1;
      return {
        ...target,
        ...changes,
        questionIndex: nextQuestion,
        index: 0,
        editingOther: (questions[nextQuestion]?.options?.length ?? 0) === 0,
        otherText: '',
        error: undefined,
      };
    },
    [],
  );

  const submitQuestion = useCallback(
    (target: QuestionModal) => {
      const parts: string[] = [];
      for (const question of target.interaction.questions ?? []) {
        for (const value of target.answers[question.id] ?? []) {
          if (value.trim()) parts.push(`${question.id}=${value}`);
        }
      }
      if (parts.length === 0) {
        setModal({...target, error: 'Answer at least one question.'});
        return;
      }
      void answerInteraction(target, parts.join('\u0001'));
    },
    [answerInteraction],
  );

  const dismissModal = useCallback(() => {
    if (modal?.type === 'interaction') {
      dismissedPendingRef.current.add(modal.interaction.id);
      showFlash('Pending request hidden. Use /pending to reopen it.', 'dim', 5000);
    }
    setModal(null);
  }, [modal, showFlash]);

  const runServerCommand = useCallback(
    (content: string) => {
      const current = snapshotRef.current;
      if (!current) return;
      const name = splitCommand(content).name;
      const busy: CommandBusy = {sessionId: current.id, name, content};
      setCommandBusy(busy);
      pulseFastPoll();
      addHistory(content);
      clearInputState();
      void client
        .runCommand(current.id, content)
        .then(async outcome => {
          if (sessionIdRef.current === current.id) await refreshSnapshot();
          if (!outcome.ok) showFlash(outcome.text, 'danger', 7000);
          else if (outcome.name === '/compact' || outcome.name === '/title' || outcome.name === '/plan' || outcome.name === '/mcp') {
            showFlash(outcome.text, 'success');
          }
        })
        .catch(error => {
          showFlash(describeError(error), 'danger', 8000);
        })
        .finally(() => {
          setCommandBusy(currentBusy =>
            currentBusy && currentBusy.sessionId === busy.sessionId && currentBusy.content === busy.content
              ? null
              : currentBusy,
          );
        });
    },
    [addHistory, clearInputState, client, pulseFastPoll, refreshSnapshot, showFlash],
  );

  const executeSlash = useCallback(
    async (content: string): Promise<boolean> => {
      const {name, args} = splitCommand(content);
      switch (name) {
        case '/help':
          setModal({type: 'help'});
          return true;
        case '/status':
        case '/stats':
          setModal({type: 'status'});
          return true;
        case '/thinking':
          toggleAllThinking();
          return true;
        case '/tasks':
          setScreen('tasks');
          return true;
        case '/agents':
          setScreen('agents');
          setAgentIndex(0);
          return true;
        case '/new':
          await newSession();
          return true;
        case '/sessions':
        case '/resume':
          if (args) await resumeById(args);
          else await openSessions();
          return true;
        case '/model':
          if (args) await setModelRoute(args);
          else await openModelPicker();
          return true;
        case '/permission':
          if (args) await setPermission(args);
          else {
            const mode = snapshotRef.current?.effectiveSandboxMode;
            setModal({
              type: 'permission',
              index: Math.max(0, PERMISSION_CHOICES.findIndex(choice => choice.id === mode)),
            });
          }
          return true;
        case '/effort': {
          if (args) await setEffort(args);
          else {
            const choices = effortChoices(snapshotRef.current);
            const activeEffort = snapshotRef.current?.route.reasoningEffort;
            setModal({
              type: 'effort',
              index: activeEffort
                ? Math.max(0, choices.findIndex(choice => choice.toLowerCase() === activeEffort.toLowerCase()))
                : 0,
            });
          }
          return true;
        }
        case '/pending':
          await openPending();
          return true;
        case '/stop':
          await stopTurn();
          return true;
        case '/earlier':
          await loadEarlier();
          return true;
        case '/quit':
        case '/exit':
          if (isRunning || commandBusy) {
            showFlash('Still running — wait for the current turn or command to finish before exiting.', 'warning');
            return false;
          }
          exit();
          return false;
        default:
          runServerCommand(content);
          return false;
      }
    },
    [
      commandBusy,
      exit,
      isRunning,
      loadEarlier,
      newSession,
      openModelPicker,
      openPending,
      openSessions,
      resumeById,
      runServerCommand,
      setEffort,
      setModelRoute,
      setPermission,
      showFlash,
      stopTurn,
      toggleAllThinking,
    ],
  );

  const submitContent = useCallback(async (rawContent: string) => {
    const content = rawContent.trim();
    if (!content) return;
    if (commandBusy) {
      const {name} = splitCommand(content);
      if (name === '/quit' || name === '/exit') {
        exit();
        return;
      }
      if (name === '/help') setModal({type: 'help'});
      else if (name === '/status' || name === '/stats') setModal({type: 'status'});
      else if (name === '/tasks') setScreen('tasks');
      else if (name === '/agents') setScreen('agents');
      else showFlash('A command is still running — wait for it to finish. (Scroll and local views remain available.)', 'warning', 5000);
      if (['/help', '/status', '/stats', '/tasks', '/agents'].includes(name)) {
        addHistory(content);
        clearInputState();
      }
      return;
    }
    if (content.startsWith('/')) {
      const handled = await executeSlash(content);
      if (handled) {
        addHistory(content);
        clearInputState();
      }
      return;
    }
    const current = snapshotRef.current;
    if (!current) return;
    if (!current.route.hasModelRoute) {
      showFlash(
        'No model route is configured. Run `blazorly`, add a provider in Settings, then use /model.',
        'warning',
        8000,
      );
      return;
    }
    try {
      await client.promptSession(current.id, content);
      addHistory(content);
      clearInputState();
      setScreen('chat');
      setFollowVersion(value => value + 1);
      pulseFastPoll();
      await refreshSnapshot();
    } catch (error) {
      showFlash(describeError(error), 'danger', 8000);
    }
  }, [
    addHistory,
    clearInputState,
    client,
    commandBusy,
    executeSlash,
    exit,
    pulseFastPoll,
    refreshSnapshot,
    showFlash,
  ]);

  const acceptSuggestion = useCallback(() => {
    if (suggestions.length === 0) return;
    const chosen = suggestions[Math.max(0, Math.min(clampedMenuIndex, suggestions.length - 1))]!;
    const value = chosen.name + (chosen.args ? ' ' : '');
    setInput(value);
    setCursor(value.length);
    setMenuIndex(0);
    setMenuDismissedFor(value);
    historyIndexRef.current = -1;
  }, [clampedMenuIndex, suggestions]);

  const insertAtCursor = useCallback(
    (text: string) => {
      const clean = text.replace(PRINTABLE_CONTROL, '');
      if (!clean) return;
      const next = input.slice(0, cursor) + clean + input.slice(cursor);
      resetInputWith(next, cursor + clean.length);
    },
    [cursor, input, resetInputWith],
  );

  const handleCtrlC = useCallback(() => {
    if (commandBusy) {
      const now = Date.now();
      if (now - lastCtrlCRef.current < 1500) {
        exit();
        return;
      }
      lastCtrlCRef.current = now;
      showFlash('A command is still running — press Ctrl+C again to exit, or wait for it to finish.', 'warning', 3000);
      return;
    }
    if (isRunning) {
      void stopTurn();
      return;
    }
    if (input.length > 0) {
      clearInputState();
      return;
    }
    const now = Date.now();
    if (now - lastCtrlCRef.current < 1500) {
      exit();
    } else {
      lastCtrlCRef.current = now;
      showFlash('Press Ctrl+C again to exit, or Ctrl+D.', 'dim', 3000);
    }
  }, [clearInputState, commandBusy, exit, input.length, isRunning, showFlash, stopTurn]);

  // ---- modal key handling ----------------------------------------------------

  const handleModalKey = (raw: string, key: Key): void => {
    if (!modal) return;
    if (key.ctrl && raw.toLowerCase() === 'c') {
      dismissModal();
      return;
    }
    if (modal.type === 'help' || modal.type === 'status') {
      if (key.escape || key.return) setModal(null);
      return;
    }
    if (key.escape) {
      dismissModal();
      return;
    }
    if (modal.type === 'model' || modal.type === 'sessions') {
      const chunkHasEnter = !key.ctrl && !key.meta && raw.includes('\r');
      const typedRaw = chunkHasEnter ? raw.slice(0, raw.lastIndexOf('\r')) : raw;
      const typedText = !key.ctrl && !key.meta
        ? typedRaw.replace(PRINTABLE_CONTROL, '').replace(/[\r\n\t]/g, ' ')
        : '';
      const nextFilter = modal.filter + typedText;
      const items =
        modal.type === 'model'
          ? modelChoices(settings, nextFilter)
          : filterSessions(modal.sessions, nextFilter);
      const clampIndex = (index: number): number => Math.max(0, Math.min(index, Math.max(0, items.length - 1)));
      if (key.return || chunkHasEnter) {
        if (items.length === 0) {
          setModal({...modal, filter: nextFilter, error: 'No matches.'});
        } else if (modal.type === 'model') {
          void chooseModel({...modal, filter: nextFilter, index: clampIndex(modal.index)});
        } else {
          void chooseSession({...modal, filter: nextFilter, index: clampIndex(modal.index)});
        }
        return;
      }
      if (key.upArrow) { setModal({...modal, index: clampIndex(modal.index - 1), error: undefined}); return; }
      if (key.downArrow) { setModal({...modal, index: clampIndex(modal.index + 1), error: undefined}); return; }
      if (key.pageUp) { setModal({...modal, index: clampIndex(modal.index - 6), error: undefined}); return; }
      if (key.pageDown) { setModal({...modal, index: clampIndex(modal.index + 6), error: undefined}); return; }
      if (key.home) { setModal({...modal, index: 0, error: undefined}); return; }
      if (key.end) { setModal({...modal, index: clampIndex(items.length - 1), error: undefined}); return; }
      if (key.backspace || key.delete) {
        const chars = Array.from(modal.filter);
        chars.pop();
        setModal({...modal, filter: chars.join(''), index: 0, error: undefined});
        return;
      }
      if (key.ctrl && raw.toLowerCase() === 'u') {
        setModal({...modal, filter: '', index: 0, error: undefined});
        return;
      }
      if (!key.ctrl && !key.meta && raw) {
        const text = raw.replace(PRINTABLE_CONTROL, '').replace(/[\r\n\t]/g, ' ');
        if (text) setModal({...modal, filter: modal.filter + text, index: 0, error: undefined});
      }
      return;
    }
    if (modal.type === 'permission') {
      if (key.upArrow) { setModal({...modal, index: Math.max(0, modal.index - 1), error: undefined}); return; }
      if (key.downArrow) {
        setModal({...modal, index: Math.min(PERMISSION_CHOICES.length - 1, modal.index + 1), error: undefined});
        return;
      }
      if (key.return) {
        const choice = PERMISSION_CHOICES[Math.max(0, Math.min(modal.index, PERMISSION_CHOICES.length - 1))]!;
        void setPermission(choice.id);
      }
      return;
    }
    if (modal.type === 'effort') {
      const choices = effortChoices(snapshotRef.current);
      if (key.upArrow) { setModal({...modal, index: Math.max(0, modal.index - 1), error: undefined}); return; }
      if (key.downArrow) {
        setModal({...modal, index: Math.min(choices.length - 1, modal.index + 1), error: undefined});
        return;
      }
      if (key.return) {
        const effort = choices[Math.max(0, Math.min(modal.index, choices.length - 1))] ?? 'default';
        void setEffort(effort);
      }
      return;
    }

    // Interaction approval/question wizard.
    const interaction = modal.interaction;
    if (interaction.kind === 'approval') {
      if (key.upArrow) { setModal({...modal, index: Math.max(0, modal.index - 1), error: undefined}); return; }
      if (key.downArrow) { setModal({...modal, index: Math.min(2, modal.index + 1), error: undefined}); return; }
      let decision: string | null = null;
      const lower = raw.toLowerCase();
      if (key.return) decision = modal.index === 0 ? 'allowed' : modal.index === 1 ? 'rejected' : 'cancelled';
      else if (lower === 'a' || lower === 'y') decision = 'allowed';
      else if (lower === 'r' || lower === 'n') decision = 'rejected';
      else if (lower === 'x' || lower === 'c') decision = 'cancelled';
      if (decision) void answerInteraction(modal, decision);
      return;
    }

    const questions = interaction.questions ?? [];
    if (questions.length === 0) return;
    const qi = Math.max(0, Math.min(modal.questionIndex, questions.length - 1));
    const question = questions[qi]!;
    const options = question.options ?? [];
    const optionCount = options.length;

    if (modal.editingOther) {
      if (key.escape) { setModal({...modal, editingOther: false, otherText: '', error: undefined}); return; }
      const chunkHasEnter = !key.ctrl && !key.meta && raw.includes('\r');
      const typedRaw = chunkHasEnter ? raw.slice(0, raw.lastIndexOf('\r')) : raw;
      const chunkText = !key.ctrl && !key.meta
        ? typedRaw.replace(PRINTABLE_CONTROL, '').replace(/[\r\n\t]/g, ' ')
        : '';
      const saveText = chunkHasEnter ? chunkText : '';
      if (key.return || chunkHasEnter) {
        const typed = (modal.otherText + saveText).trim();
        if (!typed) {
          setModal({...modal, otherText: modal.otherText + saveText, error: 'Type an answer, or press Esc to go back.'});
          return;
        }
        const current = modal.answers[question.id] ?? [];
        const answers = {...modal.answers, [question.id]: question.multiSelect ? [...current, typed] : [typed]};
        const updated = {...modal, answers, editingOther: false, otherText: '', error: undefined};
        if (question.multiSelect) setModal(updated);
        else advanceOrSubmit(updated);
        return;
      }
      if (key.backspace || key.delete) {
        const chars = Array.from(modal.otherText);
        chars.pop();
        setModal({...modal, otherText: chars.join(''), error: undefined});
        return;
      }
      if (key.ctrl && raw.toLowerCase() === 'u') { setModal({...modal, otherText: '', error: undefined}); return; }
      if (!key.ctrl && !key.meta && raw) {
        const text = raw.replace(PRINTABLE_CONTROL, '').replace(/[\r\n\t]/g, ' ');
        if (text) setModal({...modal, otherText: modal.otherText + text, error: undefined});
      }
      return;
    }

    const itemCount = optionCount + 1 + (question.multiSelect ? 1 : 0);
    const clampItem = (index: number): number => Math.max(0, Math.min(index, itemCount - 1));
    if (key.upArrow) { setModal({...modal, index: clampItem(modal.index - 1), error: undefined}); return; }
    if (key.downArrow) { setModal({...modal, index: clampItem(modal.index + 1), error: undefined}); return; }
    if (key.leftArrow && modal.questionIndex > 0) {
      const prevQuestion = questions[qi - 1]!;
      setModal({
        ...modal,
        questionIndex: qi - 1,
        index: 0,
        editingOther: (prevQuestion.options?.length ?? 0) === 0,
        otherText: '',
        error: undefined,
      });
      return;
    }
    if (key.return) {
      if (modal.index === optionCount) {
        setModal({...modal, editingOther: true, otherText: '', error: undefined});
        return;
      }
      if (question.multiSelect && modal.index === optionCount + 1) {
        if ((modal.answers[question.id] ?? []).length === 0) {
          setModal({...modal, error: 'Choose at least one answer before continuing.'});
          return;
        }
        advanceOrSubmit(modal);
        return;
      }
      if (modal.index < optionCount) {
        const label = options[modal.index]!.label;
        if (question.multiSelect) {
          const current = modal.answers[question.id] ?? [];
          const next = current.includes(label) ? current.filter(value => value !== label) : [...current, label];
          setModal({...modal, answers: {...modal.answers, [question.id]: next}, error: undefined});
        } else {
          const updated = {...modal, answers: {...modal.answers, [question.id]: [label]}, error: undefined};
          advanceOrSubmit(updated);
        }
      }
      return;
    }
    if (question.multiSelect && raw === ' ') {
      if (modal.index < optionCount) {
        const label = options[modal.index]!.label;
        const current = modal.answers[question.id] ?? [];
        const next = current.includes(label) ? current.filter(value => value !== label) : [...current, label];
        setModal({...modal, answers: {...modal.answers, [question.id]: next}, error: undefined});
      }
    }
  };

  const advanceOrSubmit = (target: QuestionModal): void => {
    const updated = advanceQuestion(target, {});
    if (updated.questionIndex === target.questionIndex) submitQuestion({...target});
    else setModal(updated);
  };

  // ---- paste and keyboard ----------------------------------------------------

  usePaste(
    text => {
      if (booting || bootError) return;
      if (modal) {
        const clean = text.replace(/\r?\n/g, ' ');
        if (modal.type === 'model' || modal.type === 'sessions') {
          setModal({...modal, filter: modal.filter + clean, index: 0, error: undefined});
        } else if (modal.type === 'interaction' && modal.editingOther && modal.interaction.kind === 'question') {
          setModal({...modal, otherText: modal.otherText + clean, error: undefined});
        }
        return;
      }
      if (screen !== 'chat') setScreen('chat');
      insertAtCursor(text);
    },
    {isActive: !booting && !bootError},
  );

  useInput((raw, key) => {
    if (booting || bootError) return;
    if (modal) {
      handleModalKey(raw, key);
      return;
    }

    if (key.ctrl && raw.toLowerCase() === 'c') {
      handleCtrlC();
      return;
    }
    if (key.ctrl && raw.toLowerCase() === 'o') {
      toggleAllThinking();
      return;
    }
    if (key.ctrl && raw.toLowerCase() === 'd') {
      if (input.length === 0 && screen === 'chat' && !isRunning && !commandBusy) exit();
      else if (isRunning || commandBusy) {
        showFlash('Still running — wait for the current turn or command to finish before exiting.', 'warning');
      }
      return;
    }

    if (screen === 'chat' && selectedDetail !== null) {
      if (key.escape) { setSelectedDetail(null); return; }
      if (key.shift && (key.upArrow || key.downArrow)) return; // transcript scroll
      if (key.upArrow) { moveDetailSelection(-1); return; }
      if (key.downArrow) { moveDetailSelection(1); return; }
      if (key.tab) { moveDetailSelection(key.shift ? -1 : 1); return; }
      if (key.return) { toggleDetail(selectedDetail); return; }
      if (key.pageUp || key.pageDown || key.home || key.end) return;
      return; // While a transcript item is selected, typing must not edit the composer.
    }

    if (screen === 'agents') {
      if (key.escape) { setScreen('chat'); return; }
      if (key.upArrow) { setAgentIndex(value => Math.max(0, value - 1)); return; }
      if (key.downArrow) {
        setAgentIndex(value => Math.min(Math.max(0, (snapshotRef.current?.delegations.length ?? 1) - 1), value + 1));
        return;
      }
      if (key.return) {
        const current = snapshotRef.current;
        if (current) {
          const ordered = orderedDelegations(current).map(index => current.delegations[index]!);
          const agent = ordered[Math.max(0, Math.min(agentIndex, ordered.length - 1))];
          if (agent) void switchSession(agent.childSessionId, `Opened ${agent.description || 'agent session'}`);
        }
        return;
      }
      if (key.pageUp || key.pageDown || key.tab) return;
      if (!key.ctrl && !key.meta && raw && raw !== '\r' && raw !== '\n') setScreen('chat');
      else return;
    }

    if (screen === 'tasks') {
      if (key.escape) { setScreen('chat'); return; }
      if (!key.ctrl && !key.meta && raw.toLowerCase() === 'c') { void clearCompletedTodos(); return; }
      if (key.pageUp || key.pageDown || key.upArrow || key.downArrow || key.home || key.end || key.leftArrow || key.rightArrow || key.tab) return;
      if (key.return) { setScreen('chat'); return; }
      if (!key.ctrl && !key.meta && raw) setScreen('chat');
      else return;
    }

    if (key.escape) {
      if (menuVisible) {
        setMenuDismissedFor(input);
      }
      return;
    }

    if (menuVisible) {
      if (key.upArrow) { setMenuIndex(Math.max(0, clampedMenuIndex - 1)); return; }
      if (key.downArrow) { setMenuIndex(Math.min(suggestions.length - 1, clampedMenuIndex + 1)); return; }
      if (key.tab) { acceptSuggestion(); return; }
      if (key.return && !isExactCommandInput(input, allCommands)) { acceptSuggestion(); return; }
    }

    if (key.pageUp || key.pageDown) return; // Transcript ScrollView owns these.
    if ((key.home || key.end) && input.length === 0) return; // ScrollView owns jump-to-top/latest.
    if ((key.upArrow || key.downArrow) && !menuVisible) {
      if (key.shift) return; // Shift+↑/↓ scrolls the transcript instead of changing history/cursor.
      historyStep(key.upArrow ? -1 : 1);
      return;
    }
    if (key.tab) {
      if (screen === 'chat' && input.length === 0 && detailKeys.length > 0) {
        moveDetailSelection(1);
      }
      return;
    }

    if (key.return) {
      if (key.shift) {
        insertAtCursor('\n');
        return;
      }
      void submitContent(input);
      return;
    }
    if (!key.ctrl && !key.meta && raw.includes('\r')) {
      const marker = raw.lastIndexOf('\r');
      const prefix = raw.slice(0, marker).replace(PRINTABLE_CONTROL, '').replace(/[\r\n]/g, '');
      const combined = input.slice(0, cursor) + prefix + input.slice(cursor);
      if (prefix) resetInputWith(combined, combined.length);
      void submitContent(combined);
      return;
    }
    if (key.ctrl && raw.toLowerCase() === 'j') { insertAtCursor('\n'); return; }
    if (key.ctrl && raw.toLowerCase() === 'u') {
      const next = input.slice(cursor);
      resetInputWith(next, 0);
      return;
    }
    if (key.ctrl && raw.toLowerCase() === 'k') {
      resetInputWith(input.slice(0, cursor), cursor);
      return;
    }
    if (key.backspace || key.delete) {
      if (key.delete) {
        if (cursor < input.length) resetInputWith(input.slice(0, cursor) + input.slice(nextRuneIndex(input, cursor)), cursor);
      } else if (cursor > 0) {
        const previous = prevRuneIndex(input, cursor);
        resetInputWith(input.slice(0, previous) + input.slice(cursor), previous);
      }
      return;
    }
    if (key.leftArrow) { setCursor(prevRuneIndex(input, cursor)); return; }
    if (key.rightArrow) { setCursor(nextRuneIndex(input, cursor)); return; }
    if (key.home) { setCursor(0); return; }
    if (key.end) { setCursor(input.length); return; }

    if (!key.ctrl && !key.meta && raw) {
      insertAtCursor(raw);
    }
  });

  // A ref keeps scroll edge-jump eligibility live without changing Transcript props on typing.
  edgeJumpRef.current = input.length === 0 && !menuVisible;

  // ---- render ----------------------------------------------------------------

  if (booting || bootError) {
    return (
      <Box flexDirection="column" width={columns} height={rows}>
        <BootScreen error={bootError} rows={rows} />
      </Box>
    );
  }

  if (!snapshot) return <BootScreen error="No session loaded." rows={rows} />;

  const main = (
    <Box flexDirection="column" flexGrow={1} flexShrink={1} minHeight={0}>
      <Box flexDirection="row" flexGrow={1} flexShrink={1} minHeight={0}>
        <Box flexDirection="column" flexGrow={1} flexShrink={1} minWidth={0} minHeight={0}>
          <Transcript
            snapshot={snapshot}
            workspaceRoot={workspaceRoot}
            systemInfo={systemInfo}
            isActive={!modal && screen === 'chat'}
            follow={followVersion}
            allowEdgeJumpRef={edgeJumpRef}
            expandedKeys={expandedDetails}
            selectedKey={selectedDetail}
            onScrollBackChange={setTranscriptScroll}
          />
          <Composer
            input={input}
            cursor={cursor}
            suggestions={suggestions}
            menuIndex={clampedMenuIndex}
            menuVisible={menuVisible}
            busyText={commandBusy ? `Running ${commandBusy.name}…` : null}
            flash={flash}
            queueCount={queueCount}
            queueText={queueFirst?.text ?? null}
            pendingHidden={pendingHidden}
          />
        </Box>
        {columns >= 118 ? <RightRail snapshot={snapshot} /> : null}
      </Box>
    </Box>
  );

  const body = modal ? (
    <ModalView
      modal={modal}
      snapshot={snapshot}
      workspaceRoot={workspaceRoot}
      settings={settings}
      commands={allCommands}
      columns={columns}
      rows={rows}
    />
  ) : screen === 'tasks' ? (
    <TasksView snapshot={snapshot} isActive={!modal} />
  ) : screen === 'agents' ? (
    <AgentsView snapshot={snapshot} selectedIndex={agentIndex} isActive={!modal} />
  ) : (
    main
  );

  return (
    <Box flexDirection="column" width={columns} height={rows}>
      <Header
        snapshot={snapshot}
        workspaceRoot={workspaceRoot}
        screen={screen}
        columns={columns}
        spinnerFrame={spin}
        busyText={commandBusy ? `Running ${commandBusy.name}…` : null}
        compactingUi={Boolean(snapshot.compacting)}
      />
      <Box flexGrow={1} flexShrink={1} minHeight={0} flexDirection="column">
        {body}
      </Box>
      <Footer
        columns={columns}
        screen={screen}
        menuVisible={menuVisible}
        modalKind={modal?.type ?? null}
        interactionKind={modal?.type === 'interaction' ? modal.interaction.kind : null}
        editingOther={modal?.type === 'interaction' && modal.editingOther}
        questionMulti={
          modal?.type === 'interaction'
            ? modal.interaction.questions?.[modal.questionIndex]?.multiSelect === true
            : false
        }
        scrollBack={transcriptScroll}
        detailSelected={selectedDetail !== null}
      />
    </Box>
  );
}
