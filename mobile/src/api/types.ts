export interface MobileEnvironment {
  id: string;
  name: string;
  baseUrl: string;
  token: string;
  via: 'direct' | 'relay';
  platform?: string;
  version?: string;
  online?: boolean;
  lanUrl?: string;
  lastSeenAtMs?: number;
}

export interface RelayAccount {
  relayUrl: string;
  token: string;
  email: string;
  displayName?: string;
}

export type ContentBlock =
  | { type: 'text'; text: string }
  | { type: 'reasoning'; text: string }
  | { type: 'image'; attachmentId: string; mimeType: string }
  | { type: 'tool-call'; id: string; name: string; arguments: string }
  | { type: 'tool-result'; toolCallId: string; content: ContentBlock[]; isError?: boolean | null };

export interface ConversationNode {
  key: string;
  kind: 'user' | 'assistant' | 'tool' | 'turn-ok' | 'turn-end' | 'command' | string;
  message?: { id: string; role: string; content: ContentBlock[] } | null;
  blocks?: ContentBlock[] | null;
  stepStatus?: string;
  toolName?: string | null;
  toolStatus?: 'running' | 'done' | 'error' | string;
  resultText?: string | null;
  callView?: {
    card: string;
    kind: string;
    title: string;
    description?: string | null;
    path?: string | null;
  } | null;
  commandName?: string | null;
  commandText?: string | null;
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

export interface PendingInteraction {
  id: string;
  sessionId: string;
  kind: 'approval' | 'question' | string;
  toolName?: string | null;
  reason?: string | null;
  questions?: AskQuestion[] | null;
}

export interface SessionSummary {
  id: string;
  title: string;
  updatedAt: number;
  workspaceId: string;
  workspaceName?: string | null;
  running: boolean;
  archived: boolean;
}

export interface SessionSnapshot {
  id: string;
  title: string;
  workspaceId: string;
  workspaceName: string;
  running: boolean;
  status: string;
  nodes: ConversationNode[];
  pendingInteractions: PendingInteraction[];
  route: {
    provider: string;
    model: string;
    modelName: string;
  };
}

export interface Workspace {
  id: string;
  name: string;
  root: string;
}

export interface HostBrowseResponse {
  path: string;
  parent?: string | null;
  entries: {
    name: string;
    fullPath: string;
    isDirectory: boolean;
    empty: boolean;
  }[];
}

export interface WorkspaceFileEntry {
  name: string;
  relativePath: string;
  isDirectory: boolean;
}

export interface WorkspaceFileDocument {
  relativePath: string;
  text: string;
  binary: boolean;
  tooLarge: boolean;
  bytes: number;
  version: string;
}

export interface GitStatusResponse {
  isRepository: boolean;
  branch: string;
  ahead: number;
  behind: number;
  total: number;
  staged: { path: string; display: string }[];
  unstaged: { path: string; display: string }[];
  untracked: { path: string; display: string }[];
}

export interface TerminalSnapshot {
  terminalId?: string | null;
  running: boolean;
  output: string;
}

export interface ProjectCommand {
  id: string;
  label: string;
  detail: string;
  group: string;
  commandLine: string;
}

export interface RunSnapshot {
  id: string;
  label: string;
  commandLine: string;
  running: boolean;
  exitCode?: number | null;
  output: string;
}

export interface UpdateStatus {
  state: string;
  currentVersion: string;
  displayVersion: string;
  isInstalled: boolean;
  latestVersion?: string | null;
  message?: string | null;
  updateLog: string;
  updateBlockedReason?: string | null;
  restartBlockedReason?: string | null;
}

export interface DaemonStatus {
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

export interface ManagedServiceConfig {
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

export interface HostServiceItem {
  id: string;
  name: string;
  source: string;
  status: string;
  workingDirectory: string;
  description?: string | null;
  canStart: boolean;
  canStop: boolean;
  canRestart: boolean;
  canUpdate: boolean;
  canLogs: boolean;
  editable: boolean;
  config?: ManagedServiceConfig | null;
}

export interface CliToolStatus {
  id: string;
  name: string;
  binary: string;
  installed: boolean;
  version?: string | null;
  canUpdate: boolean;
  updateHint?: string | null;
}

export interface ServicesListResponse {
  daemon: DaemonStatus;
  services: HostServiceItem[];
  cliTools: CliToolStatus[];
}
