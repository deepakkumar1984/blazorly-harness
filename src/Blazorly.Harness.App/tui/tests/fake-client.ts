import type {HarnessCoreClient} from '../../src/api/core-client';
import type {
  SessionSnapshot,
  SessionSummary,
  SettingsSnapshot,
  SlashCommand,
} from '../../src/api/types';

export const WORKSPACE_ROOT = '/tmp';

const MODEL_SETTINGS = [
  {
    provider: 'openai',
    displayName: 'OpenAI',
    models: [
      {id: 'gpt-5', name: 'GPT-5', contextWindowTokens: 128_000, reasoningEfforts: ['low', 'high'], defaultReasoningEffort: 'low'},
      {id: 'o3-mini', name: 'o3-mini', contextWindowTokens: 200_000, reasoningEfforts: ['low', 'high']},
    ],
  },
  {
    provider: 'anthropic',
    displayName: 'Anthropic',
    models: [
      {id: 'claude-sonnet-4', name: 'Claude Sonnet 4', contextWindowTokens: 200_000, reasoningEfforts: ['low', 'high', 'max']},
      {id: 'claude-opus-4', name: 'Claude Opus 4', contextWindowTokens: 200_000, reasoningEfforts: ['low', 'high', 'max']},
    ],
  },
];

export function makeSettings(): SettingsSnapshot {
  return {
    settingsFilePath: '/tmp/settings.json',
    activeProvider: 'openai',
    activeModel: 'gpt-5',
    activeReasoningEffort: null,
    activeModels: [],
    providers: MODEL_SETTINGS.map(provider => ({
      id: provider.provider,
      displayName: provider.displayName,
      isCustom: false,
      isActive: provider.provider === 'openai',
      apiType: 'openai',
      apiTypeLabel: 'OpenAI',
      baseUrl: 'https://example.test',
      apiKeyEnv: '',
      hasSavedKey: true,
      keyHint: 'test',
      keyStatus: 'configured',
      keyClass: 'success',
      keyOptional: false,
      models: provider.models.map(model => ({
        ...model,
        provider: provider.provider,
        maxOutputTokens: 8192,
        reasoningEfforts: [...model.reasoningEfforts],
        defaultReasoningEffort: model.defaultReasoningEffort ?? null,
      })),
    })),
    catalog: {categories: [], providers: []},
    answers: {answerStyle: 'layered', tersePaused: false},
    tokenSaver: {
      toolOutput: false,
      terseOutput: false,
      minimalCode: false,
      headroom: false,
      headroomUrl: '',
      compressionStats: {callsCompressed: 0, estimatedTokensSaved: 0},
    },
    context: {
      persistence: 'sqlite',
      contextWindowTokens: 262_144,
      maxOutputTokens: 65_536,
      compactionThreshold: 0.9,
      compactionPrunerChars: 4000,
      spillThresholdChars: 4000,
      firstByteTimeoutSeconds: 60,
      telemetryEnabled: false,
    },
    capabilities: {
      toggles: {},
      webSearchBackend: '',
      hasTavilyApiKey: false,
      tavilyKeyHint: '',
      tavilyApiKeyEnv: '',
      hasBraveApiKey: false,
      braveKeyHint: '',
      braveApiKeyEnv: '',
      disabledPlugins: [],
      pluginDirs: [],
      appliedPlugins: [],
    },
    sandbox: {
      mode: 'full-access',
      failClosedWhenUnsupported: false,
      confinementSupported: false,
      enableE2b: false,
      hasE2bApiKey: false,
      e2bKeyHint: '',
      e2bApiKeyEnv: '',
      e2bTemplate: '',
      e2bBaseUrl: '',
    },
  };
}

export function makeSnapshot(id: string, overrides: Partial<SessionSnapshot> = {}): SessionSnapshot {
  return {
    id,
    title: 'New session',
    createdAt: Date.now(),
    cwd: WORKSPACE_ROOT,
    workspaceId: 'w1',
    workspaceName: 'workspace',
    archived: false,
    status: 'idle',
    running: false,
    compacting: false,
    lastSeq: 0,
    totalNodes: 0,
    hiddenCount: 0,
    hasMoreNodes: false,
    nodes: [],
    todos: [],
    delegations: [],
    sandboxMode: 'full-access',
    effectiveSandboxMode: 'full-access',
    sandboxDegraded: false,
    confinementSupported: false,
    context: null,
    speed: null,
    activeGoal: null,
    route: {
      provider: 'openai',
      model: 'gpt-5',
      modelName: 'GPT-5',
      reasoningEffort: null,
      defaultReasoningEffort: 'low',
      supportedEfforts: ['low', 'high'],
      maxTokens: 8192,
      modelContextWindowTokens: 128_000,
      hasModelRoute: true,
    },
    queue: {nextTurn: [], nextStep: []},
    pendingInteractions: [],
    canFork: false,
    stats: {
      turns: 0,
      completed: 0,
      errored: 0,
      cancelled: 0,
      conversationMs: 0,
      events: 0,
      compactions: 0,
      retries: 0,
      tools: [],
    },
    ...overrides,
  };
}

export interface FakeHarness {
  client: HarnessCoreClient;
  snapshots: Map<string, SessionSnapshot>;
  settings: SettingsSnapshot;
  commands: SlashCommand[];
  modelCalls: Array<{sessionId: string; provider: string; model: string; effort: string | null | undefined}>;
  sandboxCalls: Array<{sessionId: string; mode: string}>;
  commandCalls: string[];
  promptCalls: string[];
  answers: string[];
  cancelCalls: string[];
  createCalls: string[];
  commandGate: {promise: Promise<void>; resolve: () => void} | null;
  addSnapshot(snapshot: SessionSnapshot): void;
  summaryFor(id: string): SessionSummary;
}

export function createFakeHarness(): FakeHarness {
  const settings = makeSettings();
  const snapshots = new Map<string, SessionSnapshot>([['s1', makeSnapshot('s1')]]);
  const updatedAt = new Map<string, number>([['s1', Date.now()]]);
  const commands: SlashCommand[] = [
    {name: '/title', args: '<text>', description: 'rename this session'},
    {name: '/plan', args: '', description: 'toggle plan mode'},
    {name: '/goal', args: '<objective>', description: 'set a persistent goal'},
    {name: '/compact', args: '', description: 'summarize older context'},
    {name: '/review', args: '[focus]', description: 'review work in this session'},
    {name: '/security-audit', args: '[scope]', description: 'run a read-only security audit'},
    {name: '/deploy', args: '<env>', description: 'installed skill for deployment'},
  ];
  let nextSession = 1;
  const modelCalls: FakeHarness['modelCalls'] = [];
  const sandboxCalls: FakeHarness['sandboxCalls'] = [];
  const commandCalls: string[] = [];
  const promptCalls: string[] = [];
  const answers: string[] = [];
  const cancelCalls: string[] = [];
  const createCalls: string[] = [];
  const clone = <T,>(value: T): T => structuredClone(value);

  const harness: FakeHarness = {
    client: null as unknown as HarnessCoreClient,
    snapshots,
    settings,
    commands,
    modelCalls,
    sandboxCalls,
    commandCalls,
    promptCalls,
    answers,
    cancelCalls,
    createCalls,
    commandGate: null,
    addSnapshot(snapshot) {
      snapshots.set(snapshot.id, snapshot);
      updatedAt.set(snapshot.id, Date.now());
    },
    summaryFor(id) {
      const snapshot = snapshots.get(id)!;
      return {
        id: snapshot.id,
        title: snapshot.title,
        createdAt: snapshot.createdAt,
        updatedAt: updatedAt.get(id) ?? snapshot.createdAt,
        cwd: snapshot.cwd,
        workspaceId: snapshot.workspaceId,
        workspaceName: snapshot.workspaceName,
        parentSession: snapshot.parentSession,
        running: snapshot.running,
        status: snapshot.status,
        archived: snapshot.archived,
        eventCount: snapshot.nodes.length,
      };
    },
  };

  const client = {
    getSystemInfo: async () => ({
      version: 'test',
      displayVersion: 'test',
      isInstalled: false,
      platform: 'test',
      homeDirectory: WORKSPACE_ROOT,
      dataDirectory: WORKSPACE_ROOT,
      settingsFilePath: '/tmp/settings.json',
      confinementSupported: false,
      terminalSupported: true,
      hasConfiguredProviders: true,
    }),
    getSettings: async () => clone(settings),
    listWorkspaces: async () => ({
      defaultWorkspaceId: 'w1',
      workspaces: [{id: 'w1', name: 'workspace', root: WORKSPACE_ROOT, order: 0}],
    }),
    listSessionCommands: async () => ({commands: clone(commands)}),
    getSessionSnapshot: async (id: string) => clone(snapshots.get(id) ?? makeSnapshot(id)),
    createSession: async (workspaceId = 'w1') => {
      const id = `s${++nextSession}`;
      createCalls.push(workspaceId);
      const created = makeSnapshot(id, {workspaceId, title: 'New session', totalNodes: 0});
      created.route = clone((snapshots.get('s1') ?? created).route);
      snapshots.set(id, created);
      updatedAt.set(id, Date.now());
      return {id, workspaceId, cwd: WORKSPACE_ROOT};
    },
    listSessionSummaries: async () => ({
      sessions: [...snapshots.keys()]
        .filter(id => !snapshots.get(id)?.parentSession)
        .map(id => harness.summaryFor(id)),
    }),
    setSessionModel: async (sessionId: string, provider: string, model: string, reasoningEffort?: string | null) => {
      modelCalls.push({sessionId, provider, model, effort: reasoningEffort});
      const target = snapshots.get(sessionId);
      if (target) {
        const modelInfo = settings.providers.flatMap(p => p.models.map(m => ({...m, provider: p.id})))
          .find(m => m.provider === provider && m.id === model);
        target.route.provider = provider;
        target.route.model = model;
        target.route.modelName = modelInfo?.name ?? model;
        target.route.supportedEfforts = [...(modelInfo?.reasoningEfforts ?? [])];
        target.route.defaultReasoningEffort = modelInfo?.defaultReasoningEffort ?? null;
        target.route.modelContextWindowTokens = modelInfo?.contextWindowTokens ?? null;
        target.route.hasModelRoute = Boolean(modelInfo);
        if (reasoningEffort !== undefined) target.route.reasoningEffort = reasoningEffort || null;
      }
      settings.activeProvider = provider;
      settings.activeModel = model;
      return {ok: true, provider, model, reasoningEffort: null, maxTokens: 8192};
    },
    setSessionSandbox: async (sessionId: string, mode: string) => {
      sandboxCalls.push({sessionId, mode});
      const target = snapshots.get(sessionId);
      if (target) {
        target.sandboxMode = mode;
        target.effectiveSandboxMode = mode;
      }
      return {ok: true, mode};
    },
    cancelSession: async (sessionId: string) => {
      cancelCalls.push(sessionId);
      const target = snapshots.get(sessionId);
      if (target) {
        target.running = false;
        target.status = 'idle';
      }
      return {ok: true};
    },
    clearTodos: async (sessionId: string, mode: 'completed' | 'all' = 'completed') => {
      const target = snapshots.get(sessionId);
      const before = target?.todos.length ?? 0;
      if (target) target.todos = target.todos.filter(todo => mode === 'all' ? false : todo.status !== 'completed');
      return {ok: true, cleared: before - (target?.todos.length ?? 0)};
    },
    runCommand: async (sessionId: string, content: string) => {
      commandCalls.push(content);
      if (harness.commandGate) await harness.commandGate.promise;
      const name = content.split(/\s/)[0] ?? content;
      const target = snapshots.get(sessionId);
      const text = name === '/compact'
        ? 'context compacted — 2 older node(s) summarized; the recent tail stays verbatim'
        : 'command ok';
      if (target) {
        target.nodes.push({
          key: `cmd-${target.nodes.length}`,
          kind: 'command',
          commandName: name,
          commandArgs: content.includes(' ') ? content.slice(content.indexOf(' ') + 1) : null,
          commandText: text,
          commandOk: true,
        });
      }
      return {name, ok: true, text};
    },
    promptSession: async (sessionId: string, content: string) => {
      promptCalls.push(content);
      const target = snapshots.get(sessionId);
      if (target) {
        target.nodes.push({
          key: `u-${target.nodes.length}`,
          kind: 'user',
          message: {id: 'u', role: 'user', content: [{type: 'text', text: content}], source: {kind: 'user'}},
        });
        target.totalNodes = target.nodes.length;
        target.stats.turns++;
        target.running = true;
        target.status = 'running';
      }
      return {ok: true};
    },
    answerInteraction: async (_id: string, answer: string) => {
      answers.push(answer);
      for (const snapshot of snapshots.values()) snapshot.pendingInteractions = [];
      return {ok: true};
    },
  } as unknown as HarnessCoreClient;
  harness.client = client;

  return harness;
}
