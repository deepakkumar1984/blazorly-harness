import type {
  DocsGenerateResponse,
  DocsPreviewResponse,
  FileCandidate,
  GitDiffResponse,
  GitStatusResponse,
  HeadroomCheckResponse,
  HostBrowseResponse,
  ModelInfoDto,
  PendingInteraction,
  ProjectCommand,
  RawTrajectoryResponse,
  RunSnapshot,
  SearchHit,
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
  UpdateStatus,
  UploadedFile,
  Workspace,
  WorkspaceDeletePreview,
  WorkspaceFileDocument,
  WorkspaceFileListResponse,
  WorkspaceFileStat,
  WorkspaceListResponse,
} from './types';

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

async function requestJson<T>(url: string, init?: RequestInit): Promise<T> {
  const res = await fetch(url, {
    credentials: 'same-origin',
    ...init,
    headers: {
      ...(init?.body && !(init.body instanceof FormData) ? { 'Content-Type': 'application/json' } : {}),
      ...init?.headers,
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
    const message =
      (typeof obj?.error === 'string' && obj.error) ||
      (typeof obj?.detail === 'string' && obj.detail) ||
      `Request failed (${res.status})`;
    throw new ApiError(message, res.status, {
      code: typeof obj?.code === 'string' ? obj.code : undefined,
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
      { sessionId, provider, model, reasoningEffort: reasoningEffort ?? '' },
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
  clearTodos: (sessionId: string) => postJson<{ ok: boolean }>('/api/session.todos.clear', { sessionId }),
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
    models: { id: string; contextWindowTokens?: number | null; maxOutputTokens?: number | null }[];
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
};
