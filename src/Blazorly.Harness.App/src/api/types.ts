export type ContentBlock =
  | { type: 'text'; text: string }
  | { type: 'reasoning'; text: string; signature?: string | null; encryptedContent?: string | null; providerItemId?: string | null }
  | { type: 'image'; attachmentId: string; mimeType: string }
  | { type: 'tool-call'; id: string; name: string; arguments: string }
  | { type: 'tool-result'; toolCallId: string; content: ContentBlock[]; isError?: boolean | null };

export interface MessageSource {
  kind: string;
  provider?: string | null;
  model?: string | null;
  plugin?: string | null;
  callId?: string | null;
  form?: string | null;
  fold?: string | null;
  foldCount?: number | null;
}

export interface ChatMessage {
  id: string;
  role: string;
  content: ContentBlock[];
  source: MessageSource;
}

export interface TokenUsage {
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens?: number | null;
  cacheWriteTokens?: number | null;
  reasoningTokens?: number | null;
}

export interface FileDiff {
  path: string;
  oldText?: string | null;
  newText: string;
}

export interface ToolCallView {
  card: 'generic' | 'terminal' | 'diff' | string;
  kind: string;
  title: string;
  description?: string | null;
  path?: string | null;
  line?: number | null;
  diff?: FileDiff | null;
}

export type TurnEndReason =
  | { kind: 'completed' }
  | { kind: 'aborted'; cause: string }
  | { kind: 'blocked' }
  | { kind: 'error'; message: string; code: string }
  | { kind: 'max-tokens' }
  | { kind: 'interrupted' };

export interface ConversationNode {
  key: string;
  kind: 'user' | 'assistant' | 'tool' | 'turn-ok' | 'turn-end' | 'command' | string;
  message?: ChatMessage | null;
  source?: string;
  turn?: number;
  step?: number;
  blocks?: ContentBlock[] | null;
  stepStatus?: 'streaming' | 'thinking' | 'settled' | 'interrupted' | string;
  usage?: TokenUsage | null;
  toolName?: string | null;
  callId?: string | null;
  argsJson?: string | null;
  toolStatus?: 'running' | 'done' | 'error' | string;
  resultText?: string | null;
  callView?: ToolCallView | null;
  isError?: boolean;
  startedAt?: number | null;
  reason?: TurnEndReason | null;
  durationMs?: number | null;
  tokensPerSecond?: number | null;
  reasoningDurationMs?: number | null;
  commandName?: string | null;
  commandArgs?: string | null;
  commandText?: string | null;
  commandOk?: boolean;
}

export interface TodoItem {
  content: string;
  status: 'pending' | 'in_progress' | 'completed' | string;
}

export interface DelegationView {
  childSessionId: string;
  description?: string | null;
  status: 'running' | 'finished' | 'error' | 'aborted' | string;
  summary?: string | null;
  startedAt: number;
  startedSeq: number;
  isInProgress: boolean;
  activity?: string | null;
}

export interface ContextMeterReading {
  pressureTokens: number;
  systemTokens: number;
  toolsTokens: number;
  messageTokens: number;
  providerPressureTokens?: number | null;
  contextWindowTokens?: number | null;
  totalInputTokens: number;
  totalOutputTokens: number;
  totalCacheReadTokens: number;
  totalCacheWriteTokens: number;
  occupancyPercent: number;
}

export interface TokenSpeedReading {
  currentTokensPerSecond?: number | null;
  averageTokensPerSecond?: number | null;
  isStreaming: boolean;
  lastStepOutputTokens?: number | null;
  lastStepDurationMs?: number | null;
  lastStepTimeToFirstTokenMs?: number | null;
  totalOutputTokens: number;
  totalGenerationMs: number;
  measuredSteps: number;
}

export interface AskOption {
  label: string;
  description?: string | null;
}

export interface AskQuestion {
  id: string;
  question: string;
  header?: string | null;
  options?: AskOption[] | null;
  multiSelect: boolean;
}

export interface OutlineItem {
  level: number;
  text: string;
}

export interface AskDocumentDto {
  title: string;
  markdown: string;
  preview: string;
  outline: OutlineItem[];
}

export interface PendingInteraction {
  id: string;
  sessionId: string;
  kind: 'approval' | 'question' | string;
  toolName?: string | null;
  reason?: string | null;
  questions?: AskQuestion[] | null;
  document?: AskDocumentDto | null;
}

export interface QueueItem {
  id: string;
  text: string;
  source: string;
  fold?: string | null;
  foldCount?: number | null;
  editable: boolean;
}

export interface SessionRoute {
  provider: string;
  model: string;
  modelName: string;
  reasoningEffort?: string | null;
  defaultReasoningEffort?: string | null;
  supportedEfforts: string[];
  maxTokens: number;
  modelContextWindowTokens?: number | null;
  configuredContextWindowTokens?: number | null;
  hasModelRoute: boolean;
}

export interface SessionStats {
  turns: number;
  completed: number;
  errored: number;
  cancelled: number;
  conversationMs: number;
  events: number;
  compactions: number;
  retries: number;
  tools: { name: string; count: number }[];
}

export interface SessionSnapshot {
  id: string;
  title: string;
  createdAt: number;
  cwd?: string | null;
  parentSession?: string | null;
  workspaceId: string;
  workspaceName: string;
  archived: boolean;
  status: string;
  running: boolean;
  compacting: boolean;
  lastSeq: number;
  totalNodes: number;
  hiddenCount: number;
  hasMoreNodes: boolean;
  nodes: ConversationNode[];
  todos: TodoItem[];
  delegations: DelegationView[];
  planMode?: string | null;
  sandboxMode?: string | null;
  effectiveSandboxMode: string;
  sandboxDegraded: boolean;
  confinementSupported: boolean;
  context?: ContextMeterReading | null;
  speed?: TokenSpeedReading | null;
  activeGoal?: { objective: string; roundsStarted: number; maxRounds: number } | null;
  route: SessionRoute;
  queue: {
    nextTurn: QueueItem[];
    nextStep: QueueItem[];
  };
  pendingInteractions: PendingInteraction[];
  canFork: boolean;
  latestTurnEndSeq?: number | null;
  stats: SessionStats;
}

export interface SessionSummary {
  id: string;
  title: string;
  createdAt: number;
  updatedAt: number;
  cwd?: string | null;
  workspaceId: string;
  workspaceName?: string | null;
  parentSession?: string | null;
  running: boolean;
  status: string;
  archived: boolean;
  eventCount: number;
}

export interface Workspace {
  id: string;
  name: string;
  root: string;
  order: number;
  systemPrompt?: string | null;
  enabledTools?: string[] | null;
}

export interface WorkspaceListResponse {
  defaultWorkspaceId?: string | null;
  workspaces: Workspace[];
}

export interface WorkspaceDeletePreview {
  workspace: { id: string; name: string; root: string };
  sessionCount: number;
  childSessionCount: number;
  totalSessions: number;
}

export interface DirectoryEntry {
  name: string;
  fullPath: string;
  isDirectory: boolean;
  empty: boolean;
}

export interface HostBrowseResponse {
  path: string;
  parent?: string | null;
  entries: DirectoryEntry[];
}

export interface SlashCommand {
  name: string;
  args: string;
  description: string;
}

export interface FileCandidate {
  path: string;
  isDir: boolean;
  size: number;
}

export interface SearchHit {
  sessionId: string;
  title: string;
  kind: string;
  snippet: string;
}

export interface UploadedFile {
  id: string;
  fileName: string;
  mimeType: string;
  kind: 'image' | 'text' | 'document' | string;
  textIncluded: boolean;
}

export interface ToolOption {
  name: string;
  description: string;
  groupId: string;
  groupLabel: string;
  groupHint: string;
  groupOrder: number;
}

export interface ToolGroupDto {
  id: string;
  label: string;
  hint: string;
  order: number;
  tools: { name: string; description: string }[];
}

export interface FeatureToolModuleDto {
  featureKey: string;
  pluginName: string;
  label: string;
  hint: string;
  groupId: string;
  groupLabel: string;
  groupHint: string;
  groupOrder: number;
  toolPrefix?: string | null;
  loaded: boolean;
  tools: { name: string; description: string }[];
}

export interface ToolsListResponse {
  tools: ToolOption[];
  groups: ToolGroupDto[];
  featureModules?: FeatureToolModuleDto[];
  defaultEnabledTools?: string[] | null;
  defaultSystemInstructions: string;
}

export interface ModelInfoDto {
  id: string;
  name: string;
  provider?: string;
  contextWindowTokens?: number | null;
  maxOutputTokens?: number | null;
  manualLimits?: boolean;
  reasoningEfforts: string[];
  defaultReasoningEffort?: string | null;
}

export interface ProviderSummaryDto {
  id: string;
  displayName: string;
  isCustom: boolean;
  isActive: boolean;
  apiType: string;
  apiTypeLabel: string;
  baseUrl: string;
  defaultBaseUrl?: string | null;
  apiKeyEnv?: string | null;
  hasSavedKey: boolean;
  keyHint: string;
  keyStatus: string;
  keyClass: string;
  keyOptional: boolean;
  models: ModelInfoDto[];
}

export interface CatalogProviderDto {
  id: string;
  name: string;
  category: string;
  local: boolean;
  defaultBaseUrl: string;
  apiKeyEnv?: string | null;
  requiresApiKey: boolean;
}

export interface SettingsSnapshot {
  settingsFilePath: string;
  settingsLoadError?: string | null;
  activeProvider: string;
  activeModel: string;
  activeReasoningEffort?: string | null;
  activeModels: ModelInfoDto[];
  providers: ProviderSummaryDto[];
  catalog: {
    categories: string[];
    providers: CatalogProviderDto[];
  };
  answers: {
    answerStyle: string;
    tersePaused: boolean;
  };
  tokenSaver: {
    toolOutput: boolean;
    terseOutput: boolean;
    minimalCode: boolean;
    headroom: boolean;
    headroomUrl: string;
    compressionStats: { callsCompressed: number; estimatedTokensSaved: number };
  };
  context: {
    persistence: string;
    contextWindowTokens: number;
    maxOutputTokens: number;
    compactionThreshold: number;
    compactionPrunerChars: number;
    spillThresholdChars: number;
    firstByteTimeoutSeconds: number;
    telemetryEnabled: boolean;
  };
  capabilities: {
    defaultEnabledTools?: string[] | null;
    toggles: Record<string, boolean | number>;
    webSearchBackend: string;
    hasTavilyApiKey: boolean;
    tavilyKeyHint: string;
    tavilyApiKeyEnv: string;
    hasBraveApiKey: boolean;
    braveKeyHint: string;
    braveApiKeyEnv: string;
    disabledPlugins: string[];
    pluginDirs: string[];
    appliedPlugins: string[];
  };
  sandbox: {
    mode: string;
    failClosedWhenUnsupported: boolean;
    confinementSupported: boolean;
    enableE2b: boolean;
    hasE2bApiKey: boolean;
    e2bKeyHint: string;
    e2bApiKeyEnv: string;
    e2bTemplate: string;
    e2bBaseUrl: string;
  };
}

export interface SystemInfo {
  environmentId?: string;
  machineName?: string;
  version: string;
  displayVersion: string;
  isInstalled: boolean;
  platform: 'darwin' | 'win32' | 'linux' | string;
  homeDirectory: string;
  dataDirectory: string;
  settingsFilePath: string;
  settingsLoadError?: string | null;
  confinementSupported: boolean;
  terminalSupported: boolean;
  hasConfiguredProviders: boolean;
}

export interface UpdateStatus {
  state: string;
  currentVersion: string;
  displayVersion: string;
  isInstalled: boolean;
  latestVersion?: string | null;
  message?: string | null;
  checkedAt?: number | null;
  updateLog: string;
  updateBlockedReason?: string | null;
  restartBlockedReason?: string | null;
}

export interface DocsPreviewResponse {
  root: string;
  files: { path: string; chars: number; exists: boolean; changed: boolean }[];
  stale: { doc: string; line: number; reference: string }[];
}

export interface DocsGenerateResponse {
  root: string;
  model: string;
  written: string[];
  unchanged: string[];
  unresolved: { doc: string; line: number; reference: string }[];
}

// ---- Phase 2: Workspace Files, Git, Trajectory, Run, Terminal ----

export interface WorkspaceFileEntry {
  name: string;
  relativePath: string;
  isDirectory: boolean;
}

export interface WorkspaceFileListResponse {
  root: string;
  path: string;
  entries: WorkspaceFileEntry[];
}

export interface WorkspaceFileDocument {
  relativePath: string;
  text: string;
  binary: boolean;
  tooLarge: boolean;
  bytes: number;
  version: string;
  utf8Bom: boolean;
  maxBytes: number;
}

export interface WorkspaceFileStat {
  exists: boolean;
  relativePath: string;
  binary?: boolean;
  tooLarge?: boolean;
  bytes?: number;
  version?: string;
  utf8Bom?: boolean;
}

export interface GitChange {
  path: string;
  display: string;
}

export interface GitStatusResponse {
  isRepository: boolean;
  branch: string;
  ahead: number;
  behind: number;
  total: number;
  staged: GitChange[];
  unstaged: GitChange[];
  untracked: GitChange[];
}

export interface GitDiffResponse {
  path: string;
  diff: string;
  binary: boolean;
  truncated: boolean;
  staged: boolean;
  untracked: boolean;
}

export interface TrajectoryRow {
  kind: string;
  glyph: string;
  label: string;
  detail?: string | null;
  status?: string | null;
  durationMs?: number | null;
  argsJson?: string | null;
  resultText?: string | null;
  meta?: string | null;
}

export interface TrajectoryStepRow {
  turn: number;
  step: number;
  rows: TrajectoryRow[];
}

export interface TrajectoryTurnRow {
  turn: number;
  status: string;
  durationMs: number;
  steps: TrajectoryStepRow[];
}

export interface StructuredTrajectoryResponse {
  id: string;
  mode: 'structured';
  totalEvents: number;
  preamble: TrajectoryRow[];
  turns: TrajectoryTurnRow[];
}

export interface RawTrajectoryRow {
  seq: number;
  type: string;
  time: number;
  preview: string;
  deltaMs?: number | null;
  summary?: string | null;
  localTime: string;
  elapsed: string;
}

export interface RawTrajectoryResponse {
  id: string;
  mode: 'raw';
  page: number;
  pageSize: number;
  totalEvents: number;
  totalPages: number;
  rows: RawTrajectoryRow[];
}

export interface ProjectCommand {
  id: string;
  label: string;
  detail: string;
  group: string;
  commandLine: string;
  workingDirectory: string;
}

export interface RunSnapshot {
  id: string;
  label: string;
  commandLine: string;
  workingDirectory: string;
  running: boolean;
  exitCode?: number | null;
  output: string;
  startedAt: string;
  processId: number;
  stopRequested: boolean;
}

export interface TerminalStatusResponse {
  supported: boolean;
  enabled: boolean;
  terminalId?: string | null;
  running: boolean;
}

export interface TerminalSnapshot {
  terminalId?: string | null;
  running: boolean;
  output: string;
}

export interface HeadroomCheckResponse {
  reachable: boolean;
  detail: string;
  url: string;
}

export interface TelemetryDay {
  date: string;
  turns: number;
  assistantMessages?: number;
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens?: number;
  cacheWriteTokens?: number;
  toolCalls: Record<string, number>;
}

export interface TelemetrySnapshot {
  generatedAt: number;
  enabled: boolean;
  days: TelemetryDay[];
}

// ---- Remote Connect, Auth, Relay, OS Daemon & Host Services ----

export interface AuthStatusResponse {
  authorized: boolean;
  environmentId: string;
  machineName: string;
  version: string;
  platform: string;
  requireApproval: boolean;
}

export interface UnlockResponse {
  ok: boolean;
  token: string;
  deviceId?: string | null;
  environmentId: string;
  machineName: string;
  version: string;
  platform: string;
  error?: string;
}

export interface DeviceApprovalStartResponse {
  requestId: string;
  userCode: string;
  pollSecret: string;
  expiresAtMs: number;
  environmentId: string;
  machineName: string;
}

export interface DeviceApprovalPollResponse {
  status: 'pending' | 'approved' | 'denied' | 'expired' | 'invalid';
  token?: string | null;
  deviceId?: string | null;
  environmentId: string;
  machineName: string;
  version: string;
  platform: string;
}

export interface DiscoveredEndpointDto {
  kind: 'tailscale' | 'lan' | 'local' | string;
  label: string;
  url: string;
  host: string;
}

export interface PairedDeviceDto {
  id: string;
  name: string;
  platform: string;
  createdAtMs: number;
  lastSeenAtMs: number;
}

export interface PendingDeviceApprovalDto {
  requestId: string;
  userCode: string;
  deviceName: string;
  platform: string;
  createdAtMs: number;
  expiresAtMs: number;
}

export interface DaemonStatusDto {
  platform: string;
  kind: string;
  supported: boolean;
  installed: boolean;
  running: boolean;
  lingerEnabled: boolean;
  unitPath: string;
  executablePath: string;
  host: string;
  port: number;
  message?: string | null;
}

export interface DomainStatusDto {
  mode: 'none' | 'cloudflare' | 'caddy' | 'tailscale' | 'custom' | string;
  publicUrl: string;
  cloudflareMode: 'token' | 'quick' | string;
  hasCloudflareToken: boolean;
  caddyEmail?: string | null;
  tailscaleFunnel: boolean;
  verified: boolean;
  verifiedAtMs?: number | null;
  verificationMessage?: string | null;
  cloudflaredInstalled: boolean;
  cloudflaredVersion?: string | null;
  tunnelRunning: boolean;
  caddyInstalled: boolean;
  tailscaleInstalled: boolean;
  tailscaleDnsName?: string | null;
  caddyfilePreview: string;
  nginxConfigPreview: string;
  relayDaemonInstalled: boolean;
  relayDaemonRunning: boolean;
  relayDaemonPort: number;
}

export interface RemoteStatusResponse {
  environmentId: string;
  machineName: string;
  requireApproval: boolean;
  isLoopbackOnly: boolean;
  listenUrl: string;
  boundPort: number;
  hostTokenPreview: string;
  endpoints: DiscoveredEndpointDto[];
  pairedDevices: PairedDeviceDto[];
  pendingApprovals: PendingDeviceApprovalDto[];
  daemon: DaemonStatusDto;
  domain: DomainStatusDto;
  relay: {
    configured: boolean;
    enabled: boolean;
    relayUrl: string;
    accountLabel: string;
    linkedAtMs?: number | null;
    state: 'disconnected' | 'connecting' | 'connected' | 'error' | string;
    lastError?: string | null;
    connectedSince?: number | null;
  };
}

export interface PairingInviteResponse {
  code: string;
  baseUrl: string;
  webPairUrl: string;
  deepLink: string;
  qrSvg: string;
  expiresAtMs: number;
}

export interface ManagedServiceConfigDto {
  id?: string;
  name: string;
  description?: string | null;
  workingDirectory: string;
  statusCommand?: string | null;
  startCommand?: string | null;
  stopCommand?: string | null;
  restartCommand?: string | null;
  updateCommand?: string | null;
  logsCommand?: string | null;
}

export interface HostServiceItemDto {
  id: string;
  name: string;
  source: 'custom' | 'docker-compose' | 'systemd-user' | string;
  status: 'running' | 'stopped' | 'unknown' | string;
  workingDirectory: string;
  description?: string | null;
  canStart: boolean;
  canStop: boolean;
  canRestart: boolean;
  canUpdate: boolean;
  canLogs: boolean;
  editable: boolean;
  config?: ManagedServiceConfigDto | null;
}

export interface CliToolStatusDto {
  id: string;
  name: string;
  binary: string;
  installed: boolean;
  version?: string | null;
  canUpdate: boolean;
  updateHint?: string | null;
}

export interface ServicesListResponse {
  daemon: DaemonStatusDto;
  services: HostServiceItemDto[];
  cliTools: CliToolStatusDto[];
}

export interface RelayAccountAuthResponse {
  token: string;
  account: {
    id: string;
    email: string;
    displayName: string;
  };
}

export interface RelayEnvironmentsResponse {
  environments: {
    id: string;
    name: string;
    platform: string;
    version: string;
    lanUrl?: string;
    online: boolean;
    lastSeenAtMs: number;
    proxyBaseUrl: string;
  }[];
}


// ---- Change Receipts ----
export interface ReceiptCriterion {
  id: string;
  text: string;
  status: 'proven' | 'failed' | 'unverified' | string;
  claimedStatus?: string | null;
  note?: string | null;
  evidenceSeqs: number[];
  invalidation?: string | null;
}

export interface ReceiptEvidence {
  seq: number;
  id: string;
  kind: 'check' | 'change' | 'command' | 'tool' | string;
  title: string;
  command?: string | null;
  exitCode?: number | null;
  passed: boolean;
  summary: string;
  detail?: string | null;
  sourceSeq: number;
  turn: number;
  step: number;
  capturedAt: number;
  stale: boolean;
  files: string[];
}

export interface ReceiptVerifyResult {
  command: string;
  exitCode?: number | null;
  passed: boolean;
  output: string;
  durationMs: number;
}

export interface ReceiptCleanVerification {
  id: string;
  passed: boolean;
  results: ReceiptVerifyResult[];
  startedAt: number;
  durationMs: number;
  commit?: string | null;
  error?: string | null;
  stale: boolean;
}

export interface ChangeReceipt {
  sessionId: string;
  status: 'proven' | 'partial' | 'failed' | 'unverified' | string;
  contractSource: string;
  criteria: ReceiptCriterion[];
  assumptions: string[];
  nonGoals: string[];
  evidence: ReceiptEvidence[];
  cleanVerification?: ReceiptCleanVerification | null;
  treeHash: string;
  generatedAt: number;
  contractSeq: number;
  prompt?: string | null;
  summary?: string | null;
}

// ---- Workspace checkpoints ----
export interface CheckpointSummary {
  id: string;
  sessionId: string;
  turn: number;
  kind: 'before-turn' | 'after-turn' | 'manual' | 'pre-restore' | string;
  label: string;
  createdAt: number;
  fileCount: number;
  totalBytes: number;
  anchorSeq: number;
  canFork: boolean;
}

export interface CheckpointDeltaEntry {
  path: string;
  kind: 'added' | 'modified' | 'removed' | string;
  currentBytes?: number | null;
  snapshotBytes?: number | null;
}

export interface CheckpointPreview {
  id: string;
  sessionId: string;
  added: CheckpointDeltaEntry[];
  modified: CheckpointDeltaEntry[];
  removed: CheckpointDeltaEntry[];
  unchanged: number;
}

// ---- Earned playbooks ----
export interface PlaybookEvidenceRef {
  sessionId: string;
  evidenceSeq: number;
  title: string;
  command?: string | null;
  passed: boolean;
  capturedAt: number;
  turn: number;
}

export interface PlaybookGate {
  passed: boolean;
  exitCode?: number | null;
  output: string;
  durationMs: number;
  ranAt: number;
  treeHash: string;
}

export interface EarnedPlaybook {
  id: string;
  workspaceRoot: string;
  title: string;
  rule: string;
  command?: string | null;
  kind: string;
  status: 'proposed' | 'adopted' | 'rejected' | string;
  source: string;
  createdAt: number;
  updatedAt: number;
  adoptedAt?: number | null;
  evidence: PlaybookEvidenceRef[];
  gate?: PlaybookGate | null;
  useCount: number;
}

// ---- Missions & inbox ----
export interface MissionState {
  missionId: string;
  title: string;
  objective: string;
  maxTokens?: number | null;
  maxMinutes?: number | null;
  maxCostUsd?: number | null;
  createdAt: number;
  paused: boolean;
  pausedReason?: string | null;
  pausedAt?: number | null;
  tokensUsed: number;
  elapsedMs: number;
  costUsdMicros?: number | null;
  costUsd?: number | null;
  tokenBudgetReached: boolean;
  timeBudgetReached: boolean;
}

export interface MissionGetResponse {
  mission: MissionState | null;
  receiptStatus: string;
}

export interface InboxItem {
  id: string;
  type: 'interaction' | 'mission' | string;
  kind: string;
  sessionId: string;
  sessionTitle: string;
  workspaceName: string;
  title: string;
  detail: string;
  interactionId?: string | null;
  interaction?: PendingInteraction | null;
  updatedAt?: number | null;
}

export interface InboxResponse {
  items: InboxItem[];
  count: number;
}

// ---- Model portfolio & cost ----
export interface ModelRoleRoute {
  provider: string;
  model: string;
}

export interface ModelPrice {
  provider: string;
  model: string;
  inputUsdPerMillion: number;
  outputUsdPerMillion: number;
  cacheReadUsdPerMillion?: number | null;
  cacheWriteUsdPerMillion?: number | null;
}

export interface PortfolioUsageRow {
  provider: string;
  model: string;
  inputTokens: number;
  outputTokens: number;
  cacheReadTokens: number;
  cacheWriteTokens: number;
  requests: number;
  estimatedCostUsd?: number | null;
  priced: boolean;
}

export interface PortfolioRoleDefinition {
  id: string;
  label: string;
  description: string;
}

export interface PortfolioSnapshot {
  enabled: boolean;
  roles: Record<string, ModelRoleRoute>;
  roleDefinitions: PortfolioRoleDefinition[];
  pricing: ModelPrice[];
  usage: PortfolioUsageRow[];
  sessionsScanned: number;
  verifiedChanges: number;
  costComplete: boolean;
  verifiedCostUsd?: number | null;
  knownVerifiedCostUsd?: number | null;
  costPerVerifiedChangeUsd?: number | null;
  unpricedModels: string[];
  generatedAt: number;
}

export type McpTransportType = 'stdio' | 'http' | 'sse';
export type McpAuthType = 'none' | 'bearer' | 'oauth';
export type McpApprovalMode = 'default' | 'always' | 'never';
export type McpScope = 'global' | 'project';

export interface McpServerConfigDto {
  name: string;
  enabled?: boolean | null;
  transport: McpTransportType | string;
  command?: string | null;
  args: string[];
  env?: Record<string, string> | null;
  workingDirectory?: string | null;
  url?: string | null;
  headers?: Record<string, string> | null;
  authType?: McpAuthType | string;
  bearerToken?: string | null;
  bearerTokenEnv?: string | null;
  approval?: McpApprovalMode | string;
  callTimeoutMs?: number | null;
  deferLoading?: boolean | null;
}

export interface McpServerStatusDto {
  name: string;
  scope: McpScope | string;
  projectRoot?: string | null;
  enabled: boolean;
  transport: string;
  state: 'starting' | 'ready' | 'reconnecting' | 'failed' | 'authorizing' | 'disabled' | string;
  command?: string | null;
  args: string[];
  workingDirectory?: string | null;
  url?: string | null;
  authType?: string | null;
  bearerTokenEnv?: string | null;
  hasBearerToken: boolean;
  envKeys: string[];
  envHints: Record<string, string>;
  headerKeys: string[];
  headerHints: Record<string, string>;
  approval: string;
  callTimeoutMs?: number | null;
  deferLoading?: boolean | null;
  hasOAuthToken: boolean;
  needsOAuth: boolean;
  toolCount: number;
  tools: string[];
  lastError?: string | null;
  recentLogs: string[];
  configFile: string;
  configPath: string;
}

export interface McpPendingOAuthDto {
  key: string;
  server: string;
  scope: string;
  projectRoot?: string | null;
  authorizationUrl: string;
  redirectUri: string;
  startedAtUnixMs: number;
}

export interface McpSnapshotDto {
  enableMcp: boolean;
  globalConfigPath: string;
  workspaces: { id: string; name: string; root: string }[];
  servers: McpServerStatusDto[];
  pendingOAuth: McpPendingOAuthDto[];
}

export interface McpProbeResponseDto {
  ok: boolean;
  error?: string | null;
  needsOAuth?: boolean;
  tools?: { name: string; description: string }[];
  pendingOAuth?: McpPendingOAuthDto[];
}
