import { getActiveEnvironmentTarget, useEnvironmentStore } from '@/stores/environments';
import type {
  AuthStatusResponse,
  ChangeReceipt,
  CheckpointPreview,
  CheckpointSummary,
  EarnedPlaybook,
  PlaybookGate,
  PortfolioSnapshot,
  CliToolStatusDto,
  DaemonStatusDto,
  DeviceApprovalPollResponse,
  DeviceApprovalStartResponse,
  DomainStatusDto,
  DocsGenerateResponse,
  DocsPreviewResponse,
  FileCandidate,
  GitDiffResponse,
  GitStatusResponse,
  HeadroomCheckResponse,
  HostBrowseResponse,
  HostServiceItemDto,
  ManagedServiceConfigDto,
  InboxResponse,
  MissionGetResponse,
  MissionState,
  ModelInfoDto,
  PairingInviteResponse,
  PendingInteraction,
  ProjectCommand,
  RawTrajectoryResponse,
  ReceiptVerifyResult,
  RelayAccountAuthResponse,
  RelayEnvironmentsResponse,
  RemoteStatusResponse,
  RunSnapshot,
  SearchHit,
  ServicesListResponse,
  SessionSnapshot,
  SessionSummary,
  SettingsSnapshot,
  SlashCommand,
  StructuredTrajectoryResponse,
  SystemInfo,
  TelemetrySnapshot,
  TerminalSnapshot,
  TerminalStatusResponse,
  ToolsListResponse,
  UnlockResponse,
  UpdateStatus,
  UploadedFile,
  Workspace,
  WorkspaceDeletePreview,
  WorkspaceFileDocument,
  WorkspaceFileListResponse,
  WorkspaceFileStat,
  WorkspaceListResponse,
} from './types';

type ReceiptVerifyResultPayload = { passed: boolean; error?: string | null; results: ReceiptVerifyResult[] };

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly conflict?: boolean;

  constructor(message: string, status: number, extras?: { code?: string; conflict?: boolean }) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.code = extras?.code;
    this.conflict = extras?.conflict;
  }
}

export function resolveApiTarget(path: string, explicitBaseUrl?: string, explicitToken?: string | null): {
  fullUrl: string;
  credentials: RequestCredentials;
  authHeader: Record<string, string>;
  isPublicAuth: boolean;
} {
  const isPublicAuth = path.startsWith('/api/auth.');
  if (explicitBaseUrl !== undefined) {
    const clean = explicitBaseUrl.replace(/\/+$/, '');
    return {
      fullUrl: `${clean}${path}`,
      credentials: clean === '' ? 'same-origin' : 'omit',
      authHeader: explicitToken ? { Authorization: `Bearer ${explicitToken}` } : {},
      isPublicAuth,
    };
  }

  const target = getActiveEnvironmentTarget();
  return {
    fullUrl: target.isRemote ? `${target.baseUrl}${path}` : path,
    credentials: target.isRemote ? 'omit' : 'same-origin',
    authHeader: target.token ? { Authorization: `Bearer ${target.token}` } : {},
    isPublicAuth,
  };
}

/**
 * URL for media loaded directly by the browser (`<img>`, anchors). Those requests cannot
 * carry the Authorization header used by JSON API calls, so a remote environment gets the
 * same token the unlock flow already accepts through `?token=`.
 */
export function resolveMediaUrl(path: string): string {
  const target = getActiveEnvironmentTarget();
  if (!target.isRemote) return path;
  const withToken = target.token
    ? `${path}${path.includes('?') ? '&' : '?'}token=${encodeURIComponent(target.token)}`
    : path;
  return `${target.baseUrl}${withToken}`;
}

async function requestJson<T>(
  url: string,
  init?: RequestInit & { explicitBaseUrl?: string; explicitToken?: string | null },
): Promise<T> {
  const { explicitBaseUrl, explicitToken, ...fetchInit } = init ?? {};
  const resolved = resolveApiTarget(url, explicitBaseUrl, explicitToken);

  const res = await fetch(resolved.fullUrl, {
    credentials: resolved.credentials,
    ...fetchInit,
    headers: {
      ...(fetchInit.body && !(fetchInit.body instanceof FormData) ? { 'Content-Type': 'application/json' } : {}),
      ...resolved.authHeader,
      ...fetchInit.headers,
    },
  });

  const text = await res.text();
  let parsed: unknown = null;
  if (text.length > 0) {
    try {
      parsed = JSON.parse(text);
    } catch {
      parsed = null;
    }
  }

  if (!res.ok) {
    const obj = parsed && typeof parsed === 'object' ? (parsed as Record<string, unknown>) : null;
    const code = typeof obj?.code === 'string' ? obj.code : undefined;
    if (res.status === 401 && !resolved.isPublicAuth && explicitBaseUrl === undefined) {
      useEnvironmentStore.getState().setAuthRequired(true);
    }
    const message =
      (typeof obj?.error === 'string' && obj.error) ||
      (typeof obj?.detail === 'string' && obj.detail) ||
      `Request failed (${res.status})`;
    throw new ApiError(message, res.status, {
      code,
      conflict: obj?.conflict === true,
    });
  }

  return parsed as T;
}

function postJson<T>(url: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  return requestJson<T>(url, {
    method: 'POST',
    body: body === undefined ? undefined : JSON.stringify(body),
    signal,
  });
}

function putJson<T>(url: string, body: unknown, signal?: AbortSignal): Promise<T> {
  return requestJson<T>(url, {
    method: 'PUT',
    body: JSON.stringify(body),
    signal,
  });
}

export const api = {
  // ---- System & Updates ----
  getSystemInfo: () => requestJson<SystemInfo>('/api/system.info'),
  getUpdateStatus: () => requestJson<UpdateStatus>('/api/update.status'),
  checkUpdates: () => postJson<UpdateStatus>('/api/update.check'),
  installUpdate: () => postJson<UpdateStatus>('/api/update.install'),
  restartApp: () => postJson<{ ok: boolean; error?: string }>('/api/app.restart'),

  // ---- Workspaces ----
  listWorkspaces: () => requestJson<WorkspaceListResponse>('/api/workspace.list'),
  addWorkspace: (name: string, root: string) =>
    postJson<{ id: string; name: string; root: string }>('/api/workspace.add', { name, root }),
  renameWorkspace: (id: string, name: string) =>
    postJson<{ ok: boolean; workspace: Workspace }>('/api/workspace.rename', { id, name }),
  setDefaultWorkspace: (id: string) =>
    postJson<{ ok: boolean; defaultWorkspaceId: string }>('/api/workspace.setDefault', { id }),
  unlinkWorkspace: (id: string) => postJson<{ ok: boolean }>('/api/workspace.remove', { id }),
  previewWorkspaceDelete: (id: string) =>
    requestJson<WorkspaceDeletePreview>(`/api/workspace.deletePreview?id=${encodeURIComponent(id)}`),
  deleteWorkspace: (id: string, root: string) =>
    postJson<{ ok: boolean }>('/api/workspace.delete', { id, root }),
  updateWorkspaceAgentConfig: (id: string, systemPrompt: string | null, enabledTools: string[] | null) =>
    postJson<{ ok: boolean; workspace: Workspace }>('/api/workspace.agentConfig', {
      id,
      systemPrompt,
      enabledTools,
    }),
  browseHost: (path?: string) =>
    requestJson<HostBrowseResponse>(
      path ? `/api/host.browse?path=${encodeURIComponent(path)}` : '/api/host.browse',
    ),
  listTools: () => requestJson<ToolsListResponse>('/api/tools.list'),

  // ---- Sessions ----
  listSessionSummaries: (workspaceId?: string) =>
    requestJson<{ sessions: SessionSummary[] }>(
      workspaceId
        ? `/api/session.summaries?workspaceId=${encodeURIComponent(workspaceId)}`
        : '/api/session.summaries',
    ),
  createSession: (workspaceId?: string) =>
    postJson<{ id: string; workspaceId: string; cwd?: string | null }>(
      '/api/session.create',
      workspaceId ? { workspaceId } : undefined,
    ),
  getSessionSnapshot: (id: string, take = 200) =>
    requestJson<SessionSnapshot>(
      `/api/session.snapshot?id=${encodeURIComponent(id)}&take=${encodeURIComponent(take)}`,
    ),
  promptSession: (sessionId: string, content: string, mode: 'queue' | 'steer' = 'queue', attachmentIds?: string[]) =>
    postJson<{ ok: boolean }>('/api/session.prompt', {
      sessionId,
      content,
      mode,
      attachmentIds: attachmentIds && attachmentIds.length > 0 ? attachmentIds : undefined,
    }),
  runCommand: (sessionId: string, content: string) =>
    postJson<{ name: string; ok: boolean; text: string }>('/api/session.command', { sessionId, content }),
  cancelSession: (sessionId: string) => postJson<{ ok: boolean }>('/api/session.cancel', { sessionId }),
  renameSession: (sessionId: string, content: string) =>
    postJson<{ ok: boolean }>('/api/session.rename', { sessionId, content }),
  archiveSession: (sessionId: string, archived: boolean) =>
    postJson<{ ok: boolean }>('/api/session.archive', { sessionId, archived }),
  deleteSession: (sessionId: string) => postJson<{ ok: boolean }>('/api/session.delete', { sessionId }),
  forkSession: (sessionId: string, atSeq?: number) =>
    postJson<{ id: string }>('/api/session.fork', { sessionId, atSeq }),
  setSessionModel: (sessionId: string, provider: string, model: string, reasoningEffort?: string | null) =>
    postJson<{ ok: boolean; provider: string; model: string; reasoningEffort?: string | null; maxTokens: number }>(
      '/api/session.setModel',
      reasoningEffort === undefined
        ? { sessionId, provider, model }
        : { sessionId, provider, model, reasoningEffort },
    ),
  setSessionSandbox: (sessionId: string, mode: string) =>
    postJson<{ ok: boolean; mode: string }>('/api/session.setSandbox', { sessionId, mode }),
  searchSessions: (q: string) =>
    requestJson<{ hits: SearchHit[] }>(`/api/session.search?q=${encodeURIComponent(q)}`),
  listSessionCommands: () => requestJson<{ commands: SlashCommand[] }>('/api/session.commands'),
  listFileCandidates: (sessionId: string, q?: string, signal?: AbortSignal) =>
    requestJson<{ files: FileCandidate[] }>(
      `/api/session.files?sessionId=${encodeURIComponent(sessionId)}${q ? `&q=${encodeURIComponent(q)}` : ''}`,
      { signal },
    ),
  uploadFile: async (sessionId: string, file: File): Promise<UploadedFile> => {
    const form = new FormData();
    form.append('sessionId', sessionId);
    form.append('file', file, file.name || 'pasted-file');
    return requestJson<UploadedFile>('/api/session.uploadFile', { method: 'POST', body: form });
  },
  clearTodos: (sessionId: string, mode: 'completed' | 'all' = 'completed') =>
    postJson<{ ok: boolean; cleared: number }>('/api/session.todos.clear', { sessionId, mode }),
  dismissDelegation: (sessionId: string, childSessionId: string) =>
    postJson<{ ok: boolean }>('/api/session.delegations.dismiss', { sessionId, childSessionId }),
  clearDelegations: (sessionId: string, mode: 'settled' | 'all' = 'settled') =>
    postJson<{ ok: boolean; dismissed: number }>('/api/session.delegations.clear', { sessionId, mode }),
  removeQueuedMessage: (sessionId: string, messageId: string) =>
    postJson<{ ok: boolean }>('/api/session.queue.remove', { sessionId, messageId }),
  steerQueuedMessage: (sessionId: string, messageId: string) =>
    postJson<{ ok: boolean }>('/api/session.queue.steer', { sessionId, messageId }),
  editQueuedMessage: (sessionId: string, messageId: string, content: string) =>
    postJson<{ ok: boolean }>('/api/session.queue.edit', { sessionId, messageId, content }),
  previewDocs: (sessionId: string, depth = 0) =>
    postJson<DocsPreviewResponse>('/api/session.docs-preview', { sessionId, depth }),
  generateDocs: (sessionId: string, depth = 0) =>
    postJson<DocsGenerateResponse>('/api/session.docs-generate', { sessionId, depth }),
  getPendingInteractions: (sessionId?: string) =>
    requestJson<{ interactions: PendingInteraction[] }>(
      sessionId ? `/api/interaction.pending?sessionId=${encodeURIComponent(sessionId)}` : '/api/interaction.pending',
    ),
  answerInteraction: (id: string, answer: string) =>
    postJson<{ ok: boolean }>('/api/interaction.answer', { id, answer }),

  // ---- Change Receipts ----
  getReceipt: (sessionId: string) =>
    requestJson<ChangeReceipt>(`/api/receipt.get?sessionId=${encodeURIComponent(sessionId)}`),
  saveReceiptContract: (
    sessionId: string,
    criteria: string[],
    assumptions?: string[],
    nonGoals?: string[],
  ) =>
    postJson<ChangeReceipt>('/api/receipt.contract', { sessionId, criteria, assumptions, nonGoals }),
  verifyReceipt: (sessionId: string) =>
    postJson<{ result: ReceiptVerifyResultPayload; receipt: ChangeReceipt }>('/api/receipt.verify', {
      sessionId,
    }),
  getReceiptMarkdown: (sessionId: string) =>
    requestJson<{ markdown: string }>(
      `/api/receipt.markdown?sessionId=${encodeURIComponent(sessionId)}`,
    ),

  // ---- Workspace checkpoints ----
  listCheckpoints: (sessionId: string) =>
    requestJson<{ checkpoints: CheckpointSummary[] }>(
      `/api/checkpoint.list?sessionId=${encodeURIComponent(sessionId)}`,
    ),
  createCheckpoint: (sessionId: string, label?: string) =>
    postJson<{ checkpoint: { id: string; label: string } | null }>('/api/checkpoint.create', {
      sessionId,
      label,
    }),
  previewCheckpoint: (sessionId: string, id: string) =>
    requestJson<CheckpointPreview>(
      `/api/checkpoint.preview?sessionId=${encodeURIComponent(sessionId)}&id=${encodeURIComponent(id)}`,
    ),
  restoreCheckpoint: (sessionId: string, id: string) =>
    postJson<{ ok: boolean; checkpointId: string; safetyCheckpointId: string; preview: CheckpointPreview }>(
      '/api/checkpoint.restore',
      { sessionId, id },
    ),
  forkCheckpoint: (sessionId: string, id: string) =>
    postJson<{ id: string }>('/api/checkpoint.fork', { sessionId, id }),

  // ---- Earned playbooks ----
  listPlaybooks: (sessionId: string) =>
    requestJson<{ playbooks: EarnedPlaybook[]; treeHash: string }>(
      `/api/playbooks.list?sessionId=${encodeURIComponent(sessionId)}`,
    ),
  gatePlaybook: (sessionId: string, id: string) =>
    postJson<{ gate: PlaybookGate; playbook: EarnedPlaybook | null }>('/api/playbooks.gate', {
      sessionId,
      id,
    }),
  adoptPlaybook: (sessionId: string, id: string) =>
    postJson<{ playbook: EarnedPlaybook; gate: PlaybookGate }>('/api/playbooks.adopt', {
      sessionId,
      id,
    }),
  rejectPlaybook: (sessionId: string, id: string) =>
    postJson<{ playbook: EarnedPlaybook }>('/api/playbooks.reject', { sessionId, id }),

  // ---- Missions & inbox ----
  getMission: (sessionId: string) =>
    requestJson<MissionGetResponse>(`/api/mission.get?sessionId=${encodeURIComponent(sessionId)}`),
  setMission: (payload: {
    sessionId: string;
    title?: string;
    objective: string;
    maxTokens?: number | null;
    maxMinutes?: number | null;
    maxCostUsd?: number | null;
  }) => postJson<{ mission: MissionState }>('/api/mission.set', payload),
  getInbox: () => requestJson<InboxResponse>('/api/inbox.list'),

  // ---- Model portfolio & cost ----
  getPortfolio: () => requestJson<PortfolioSnapshot>('/api/portfolio.get'),
  updatePortfolio: (payload: {
    enabled: boolean;
    roles: Record<string, { provider: string; model: string }>;
    pricing: {
      provider: string;
      model: string;
      inputUsdPerMillion: number;
      outputUsdPerMillion: number;
      cacheReadUsdPerMillion?: number | null;
      cacheWriteUsdPerMillion?: number | null;
    }[];
  }) => putJson<PortfolioSnapshot>('/api/portfolio.set', payload),

  // ---- Settings & Providers ----
  getSettings: () => requestJson<SettingsSnapshot>('/api/settings'),
  updateSettings: (patch: Record<string, unknown>) => putJson<SettingsSnapshot>('/api/settings', patch),
  saveProvider: (payload: {
    isCustom: boolean;
    originalName?: string;
    id: string;
    baseUrl: string;
    apiType: string;
    apiKey?: string | null;
    clearApiKey?: boolean;
    apiKeyEnv?: string | null;
    models: {
      id: string;
      contextWindowTokens?: number | null;
      maxOutputTokens?: number | null;
      manualLimits?: boolean;
    }[];
    makeDefault?: boolean;
  }) => postJson<SettingsSnapshot>('/api/settings.provider.save', payload),
  removeProvider: (id: string) => postJson<SettingsSnapshot>('/api/settings.provider.remove', { id }),
  previewModels: (
    payload: {
      providerId?: string;
      isCustom?: boolean;
      baseUrl: string;
      apiKey?: string;
      apiKeyEnv?: string;
      apiType?: string;
    },
    signal?: AbortSignal,
  ) => postJson<{ count: number; models: ModelInfoDto[] }>('/api/llm.preview', payload, signal),
  discoverProviderModels: (provider: string) =>
    postJson<{ provider: string; models: ModelInfoDto[] }>('/api/llm.discover', { provider }),
  checkHeadroom: (url?: string) =>
    postJson<HeadroomCheckResponse>('/api/settings.headroom.check', url ? { url } : {}),
  getTelemetry: () => requestJson<TelemetrySnapshot>('/api/telemetry'),

  // ---- Workspace Files & Editor ----
  listWorkspaceFiles: (workspaceId: string, path?: string) =>
    requestJson<WorkspaceFileListResponse>(
      `/api/workspace.files.list?workspaceId=${encodeURIComponent(workspaceId)}${path ? `&path=${encodeURIComponent(path)}` : ''}`,
    ),
  readWorkspaceFile: (workspaceId: string, path: string) =>
    requestJson<WorkspaceFileDocument>(
      `/api/workspace.files.read?workspaceId=${encodeURIComponent(workspaceId)}&path=${encodeURIComponent(path)}`,
    ),
  statWorkspaceFile: (workspaceId: string, path: string) =>
    requestJson<WorkspaceFileStat>(
      `/api/workspace.files.stat?workspaceId=${encodeURIComponent(workspaceId)}&path=${encodeURIComponent(path)}`,
    ),
  writeWorkspaceFile: (workspaceId: string, path: string, content: string, expectedVersion?: string) =>
    postJson<{ ok: boolean; relativePath: string; bytes: number; version: string; utf8Bom: boolean }>(
      '/api/workspace.files.write',
      { workspaceId, path, content, expectedVersion },
    ),
  createWorkspaceFile: (workspaceId: string, path: string) =>
    postJson<{ ok: boolean; relativePath: string }>('/api/workspace.files.create', { workspaceId, path }),
  createWorkspaceDirectory: (workspaceId: string, path: string) =>
    postJson<{ ok: boolean; relativePath: string }>('/api/workspace.files.mkdir', { workspaceId, path }),
  renameWorkspaceFile: (workspaceId: string, path: string, newName: string) =>
    postJson<{ ok: boolean; oldPath: string; newPath: string }>('/api/workspace.files.rename', {
      workspaceId,
      path,
      newName,
    }),
  deleteWorkspaceFile: (workspaceId: string, path: string) =>
    postJson<{ ok: boolean }>('/api/workspace.files.delete', { workspaceId, path }),

  // ---- Source Control / Git ----
  getGitStatus: (workspaceId: string) =>
    requestJson<GitStatusResponse>(`/api/git.status?workspaceId=${encodeURIComponent(workspaceId)}`),
  getGitDiff: (workspaceId: string, path: string, opts?: { staged?: boolean; untracked?: boolean }) =>
    requestJson<GitDiffResponse>(
      `/api/git.diff?workspaceId=${encodeURIComponent(workspaceId)}&path=${encodeURIComponent(path)}&staged=${opts?.staged ? 'true' : 'false'}&untracked=${opts?.untracked ? 'true' : 'false'}`,
    ),
  gitStage: (workspaceId: string, paths?: string[], all?: boolean) =>
    postJson<{ ok: boolean; status: GitStatusResponse }>('/api/git.stage', { workspaceId, paths, all }),
  gitUnstage: (workspaceId: string, paths?: string[], all?: boolean) =>
    postJson<{ ok: boolean; status: GitStatusResponse }>('/api/git.unstage', { workspaceId, paths, all }),
  gitCommit: (workspaceId: string, message: string) =>
    postJson<{ ok: boolean; summary: string; status: GitStatusResponse }>('/api/git.commit', { workspaceId, message }),
  gitPush: (workspaceId: string) =>
    postJson<{ ok: boolean; summary: string; status: GitStatusResponse }>('/api/git.push', { workspaceId }),
  gitPull: (workspaceId: string) =>
    postJson<{ ok: boolean; summary: string; status: GitStatusResponse }>('/api/git.pull', { workspaceId }),
  gitSync: (workspaceId: string) =>
    postJson<{ ok: boolean; summary: string; status: GitStatusResponse }>('/api/git.sync', { workspaceId }),

  // ---- Trajectory ----
  getStructuredTrajectory: (id: string) =>
    requestJson<StructuredTrajectoryResponse>(
      `/api/session.trajectory?id=${encodeURIComponent(id)}&mode=structured`,
    ),
  getRawTrajectory: (id: string, page = 0) =>
    requestJson<RawTrajectoryResponse>(
      `/api/session.trajectory?id=${encodeURIComponent(id)}&mode=raw&page=${page}`,
    ),

  // ---- Run Supervisor ----
  listRunCommands: (workspaceId: string) =>
    requestJson<{ root: string; commands: ProjectCommand[] }>(
      `/api/run.commands?workspaceId=${encodeURIComponent(workspaceId)}`,
    ),
  listRuns: (workspaceId: string) =>
    requestJson<{ runs: RunSnapshot[] }>(`/api/run.list?workspaceId=${encodeURIComponent(workspaceId)}`),
  getRun: (id: string) => requestJson<RunSnapshot>(`/api/run.get?id=${encodeURIComponent(id)}`),
  startRun: (workspaceId: string, commandId: string) =>
    postJson<RunSnapshot>('/api/run.start', { workspaceId, commandId }),
  stopRun: (id: string) => postJson<{ ok: boolean; run?: RunSnapshot | null }>('/api/run.stop', { id }),

  // ---- Interactive Terminal ----
  getTerminalStatus: (sessionId: string) =>
    requestJson<TerminalStatusResponse>(`/api/terminal.status?sessionId=${encodeURIComponent(sessionId)}`),
  openTerminal: (sessionId: string) => postJson<TerminalSnapshot>('/api/terminal.open', { sessionId }),
  sendTerminal: (sessionId: string, text: string, terminalId?: string) =>
    postJson<TerminalSnapshot>('/api/terminal.send', { sessionId, text, terminalId }),
  readTerminal: (sessionId: string, terminalId?: string) =>
    requestJson<TerminalSnapshot>(
      `/api/terminal.read?sessionId=${encodeURIComponent(sessionId)}${terminalId ? `&terminalId=${encodeURIComponent(terminalId)}` : ''}`,
    ),
  signalTerminal: (sessionId: string, signal = 'SIGINT', terminalId?: string) =>
    postJson<{ ok: boolean }>('/api/terminal.signal', { sessionId, signal, terminalId }),
  clearTerminal: (sessionId: string, terminalId?: string) =>
    postJson<{ ok: boolean }>('/api/terminal.clear', { sessionId, terminalId }),
  closeTerminal: (sessionId: string, terminalId?: string) =>
    postJson<{ ok: boolean }>('/api/terminal.close', { sessionId, terminalId }),

  // ---- Auth, Pairing, Relay & Remote Management ----
  getAuthStatus: (explicitBaseUrl?: string, explicitToken?: string | null) =>
    requestJson<AuthStatusResponse>('/api/auth.status', { explicitBaseUrl, explicitToken }),
  unlockHost: (
    payload: { token?: string; pairingCode?: string; deviceName?: string; platform?: string },
    explicitBaseUrl?: string,
  ) =>
    requestJson<UnlockResponse>('/api/auth.unlock', {
      method: 'POST',
      body: JSON.stringify(payload),
      explicitBaseUrl,
    }),
  requestDeviceApproval: (payload: { deviceName?: string; platform?: string }, explicitBaseUrl?: string) =>
    requestJson<DeviceApprovalStartResponse>('/api/auth.device.request', {
      method: 'POST',
      body: JSON.stringify(payload),
      explicitBaseUrl,
    }),
  pollDeviceApproval: (payload: { requestId: string; pollSecret: string }, explicitBaseUrl?: string) =>
    requestJson<DeviceApprovalPollResponse>('/api/auth.device.poll', {
      method: 'POST',
      body: JSON.stringify(payload),
      explicitBaseUrl,
    }),
  getRemoteStatus: () => requestJson<RemoteStatusResponse>('/api/remote.status'),
  updateRemoteSettings: (payload: { machineName?: string; requireApproval?: boolean }) =>
    postJson<{ ok: boolean; machineName: string; requireApproval: boolean }>('/api/remote.settings', payload),
  createPairingInvite: (baseUrl?: string) =>
    postJson<PairingInviteResponse>('/api/remote.pair.create', baseUrl ? { baseUrl } : {}),
  showHostToken: () => postJson<{ token: string }>('/api/remote.token.show'),
  rotateHostToken: () =>
    postJson<{ ok: boolean; token: string; hostTokenPreview: string }>('/api/remote.token.rotate'),
  approvePendingDevice: (code: string) => postJson<{ ok: boolean }>('/api/remote.devices.approve', { code }),
  denyPendingDevice: (code: string) => postJson<{ ok: boolean }>('/api/remote.devices.deny', { code }),
  revokePairedDevice: (id: string) => postJson<{ ok: boolean }>('/api/remote.devices.revoke', { id }),
  loginHostToRelay: (payload: {
    relayUrl: string;
    email: string;
    password: string;
    mode?: 'login' | 'register';
    displayName?: string;
  }) =>
    postJson<{ ok: boolean; relayUrl: string; accountLabel: string; accountToken: string }>(
      '/api/remote.relay.login',
      payload,
    ),
  configureHostRelay: (payload: {
    relayUrl?: string;
    accountToken?: string;
    accountLabel?: string;
    enabled?: boolean;
    disconnect?: boolean;
  }) => postJson<{ ok: boolean }>('/api/remote.relay.configure', payload),

  // ---- Direct Client -> Relay Sync ----
  relayAuthenticate: async (
    relayUrl: string,
    payload: { email: string; password: string; displayName?: string; mode?: 'login' | 'register' },
  ): Promise<RelayAccountAuthResponse> => {
    const clean = relayUrl.replace(/\/+$/, '');
    const path = payload.mode === 'register' ? '/relay/v1/auth/register' : '/relay/v1/auth/login';
    return requestJson<RelayAccountAuthResponse>(path, {
      method: 'POST',
      body: JSON.stringify({
        email: payload.email,
        password: payload.password,
        displayName: payload.displayName,
      }),
      explicitBaseUrl: clean,
    });
  },
  relayListEnvironments: async (relayUrl: string, accountToken: string): Promise<RelayEnvironmentsResponse> => {
    const clean = relayUrl.replace(/\/+$/, '');
    return requestJson<RelayEnvironmentsResponse>('/relay/v1/environments', {
      explicitBaseUrl: clean,
      explicitToken: accountToken,
    });
  },

  // ---- Remote Machine Services & CLI Updater ----
  listServices: (refreshTools = false) =>
    requestJson<ServicesListResponse>(`/api/services.list?refreshTools=${refreshTools ? 'true' : 'false'}`),
  controlDaemon: (payload: { action: string; host?: string; port?: number; lines?: number }) =>
    postJson<{ ok: boolean; output: string; daemon: DaemonStatusDto }>('/api/services.daemon', payload),
  executeServiceAction: (id: string, action: 'start' | 'stop' | 'restart' | 'update' | 'logs') =>
    postJson<{ ok: boolean; output: string; services: HostServiceItemDto[] }>('/api/services.action', { id, action }),
  saveService: (config: ManagedServiceConfigDto) =>
    postJson<{ ok: boolean; service: ManagedServiceConfigDto; services: HostServiceItemDto[] }>(
      '/api/services.save',
      config,
    ),
  removeService: (id: string) =>
    postJson<{ ok: boolean; services: HostServiceItemDto[] }>('/api/services.remove', { id }),
  updateCliTool: (toolId: string) =>
    postJson<{ ok: boolean; output: string; cliTools: CliToolStatusDto[] }>('/api/services.tool.update', { toolId }),

  // ---- Server Domain, HTTPS Tunnel & Self-Hosted Relay Service ----
  getDomainStatus: () => requestJson<DomainStatusDto>('/api/domain.status'),
  installCloudflared: () =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.cloudflared.install'),
  startCloudflareTunnel: (payload: {
    cloudflareMode: 'token' | 'quick';
    publicUrl?: string;
    tunnelToken?: string;
  }) => postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.cloudflare.start', payload),
  stopCloudflareTunnel: (clearConfig = false) =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.cloudflare.stop', { clearConfig }),
  configureCaddyDomain: (payload: { domain: string; email?: string; startManagedCaddy?: boolean }) =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.caddy.configure', payload),
  configureTailscaleDomain: (payload: { action: 'enable' | 'disable'; funnel?: boolean }) =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.tailscale', payload),
  saveCustomDomain: (publicUrl: string) =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.custom.save', { publicUrl }),
  verifyDomain: () =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.verify'),
  getDomainTunnelLogs: () => requestJson<{ output: string }>('/api/domain.logs'),
  controlRelayDaemon: (action: 'install' | 'uninstall' | 'start' | 'stop', port = 5090) =>
    postJson<{ ok: boolean; message: string; domain: DomainStatusDto }>('/api/domain.relay.daemon', { action, port }),
};
