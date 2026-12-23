import type {
  DaemonStatus,
  GitStatusResponse,
  HostBrowseResponse,
  HostServiceItem,
  ManagedServiceConfig,
  MobileEnvironment,
  ProjectCommand,
  RunSnapshot,
  ServicesListResponse,
  SessionSnapshot,
  SessionSummary,
  TerminalSnapshot,
  UpdateStatus,
  Workspace,
  WorkspaceFileDocument,
  WorkspaceFileEntry,
} from './types';

export async function requestEnvJson<T>(
  env: Pick<MobileEnvironment, 'baseUrl' | 'token'>,
  path: string,
  init?: RequestInit,
): Promise<T> {
  const cleanBase = env.baseUrl.replace(/\/+$/, '');
  const res = await fetch(`${cleanBase}${path}`, {
    ...init,
    headers: {
      ...(init?.body ? { 'Content-Type': 'application/json' } : {}),
      ...(env.token ? { Authorization: `Bearer ${env.token}` } : {}),
      ...init?.headers,
    },
  });

  const text = await res.text();
  let parsed: Record<string, unknown> | null = null;
  if (text.length > 0) {
    try {
      parsed = JSON.parse(text) as Record<string, unknown>;
    } catch {
      parsed = null;
    }
  }

  if (!res.ok) {
    const errMsg =
      (parsed && typeof parsed.error === 'string' && parsed.error) ||
      (parsed && typeof parsed.detail === 'string' && parsed.detail) ||
      `HTTP ${res.status}`;
    throw new Error(errMsg);
  }
  return parsed as unknown as T;
}

export function buildEventsWsUrl(env: Pick<MobileEnvironment, 'baseUrl' | 'token'>, sessionId?: string): string {
  let wsBase = env.baseUrl.replace(/\/+$/, '');
  if (wsBase.startsWith('https://')) wsBase = 'wss://' + wsBase.slice('https://'.length);
  else if (wsBase.startsWith('http://')) wsBase = 'ws://' + wsBase.slice('http://'.length);
  const sidParam = sessionId ? `&sessionId=${encodeURIComponent(sessionId)}` : '';
  return `${wsBase}/api/events?replay=false${sidParam}&token=${encodeURIComponent(env.token)}`;
}

export function parseScannedQrPayload(raw: string): {
  baseUrl: string;
  pairingCode?: string;
  token?: string;
  name?: string;
} | null {
  try {
    const trimmed = raw.trim();
    if (!trimmed) return null;

    if (/^blazorly:\/\//i.test(trimmed)) {
      const parsed = new URL(trimmed);
      if (parsed.hostname.toLowerCase() !== 'pair') return null;
      const url = parsed.searchParams.get('url');
      if (!url) return null;
      return {
        baseUrl: normalizeHttpBase(url),
        pairingCode: parsed.searchParams.get('code') ?? undefined,
        token: parsed.searchParams.get('token') ?? undefined,
        name: parsed.searchParams.get('name') ?? undefined,
      };
    }

    const parsed = new URL(/^[a-z][a-z0-9+.-]*:\/\//i.test(trimmed) ? trimmed : `http://${trimmed}`);
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;

    const nested = parsed.searchParams.get('pair_deeplink');
    if (nested) {
      const fromDeepLink = parseScannedQrPayload(nested);
      if (fromDeepLink) return fromDeepLink;
    }

    return {
      baseUrl: normalizeHttpBase(trimmed),
      pairingCode: parsed.searchParams.get('pair') ?? undefined,
      token: parsed.searchParams.get('token') ?? undefined,
    };
  } catch {
    return null;
  }
}

function normalizeHttpBase(raw: string): string {
  const withScheme = /^[a-z][a-z0-9+.-]*:\/\//i.test(raw) ? raw : `http://${raw}`;
  const parsed = new URL(withScheme);
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
    throw new Error('Pairing links must use http:// or https://');
  }
  const path = parsed.pathname.replace(/\/+$/, '');
  return `${parsed.protocol}//${parsed.host}${path === '/' ? '' : path}`;
}

export const mobileApi = {
  // ---- Relay Auth & Sync ----
  relayAuth: async (
    relayUrl: string,
    payload: { email: string; password: string; displayName?: string; mode: 'login' | 'register' },
  ) => {
    const clean = relayUrl.replace(/\/+$/, '');
    const route = payload.mode === 'register' ? '/relay/v1/auth/register' : '/relay/v1/auth/login';
    return requestEnvJson<{ token: string; account: { id: string; email: string; displayName: string } }>(
      { baseUrl: clean, token: '' },
      route,
      { method: 'POST', body: JSON.stringify(payload) },
    );
  },

  relayEnvironments: (relayUrl: string, accountToken: string) =>
    requestEnvJson<{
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
    }>({ baseUrl: relayUrl.replace(/\/+$/, ''), token: accountToken }, '/relay/v1/environments'),

  // ---- Direct Pairing & Device Approval ----
  unlockHost: (
    baseUrl: string,
    payload: { pairingCode?: string; token?: string; deviceName: string; platform: string },
  ) =>
    requestEnvJson<{
      ok: boolean;
      token: string;
      environmentId: string;
      machineName: string;
      version: string;
      platform: string;
    }>({ baseUrl, token: '' }, '/api/auth.unlock', { method: 'POST', body: JSON.stringify(payload) }),

  requestApproval: (baseUrl: string, payload: { deviceName: string; platform: string }) =>
    requestEnvJson<{
      requestId: string;
      userCode: string;
      pollSecret: string;
      expiresAtMs: number;
      environmentId: string;
      machineName: string;
    }>({ baseUrl, token: '' }, '/api/auth.device.request', { method: 'POST', body: JSON.stringify(payload) }),

  pollApproval: (baseUrl: string, payload: { requestId: string; pollSecret: string }) =>
    requestEnvJson<{
      status: 'pending' | 'approved' | 'denied' | 'expired';
      token?: string;
      environmentId: string;
      machineName: string;
      version: string;
      platform: string;
    }>({ baseUrl, token: '' }, '/api/auth.device.poll', { method: 'POST', body: JSON.stringify(payload) }),

  // ---- System & Remote Self-Update ----
  systemInfo: (env: MobileEnvironment) =>
    requestEnvJson<{
      environmentId: string;
      machineName: string;
      version: string;
      displayVersion: string;
      platform: string;
      terminalSupported: boolean;
    }>(env, '/api/system.info'),

  updateStatus: (env: MobileEnvironment) => requestEnvJson<UpdateStatus>(env, '/api/update.status'),
  checkUpdate: (env: MobileEnvironment) =>
    requestEnvJson<UpdateStatus>(env, '/api/update.check', { method: 'POST' }),
  installUpdate: (env: MobileEnvironment) =>
    requestEnvJson<UpdateStatus>(env, '/api/update.install', { method: 'POST' }),
  restartEngine: (env: MobileEnvironment) =>
    requestEnvJson<{ ok: boolean; error?: string }>(env, '/api/app.restart', { method: 'POST' }),

  // ---- Workspaces, Folders, Files & Git ----
  listWorkspaces: (env: MobileEnvironment) =>
    requestEnvJson<{ defaultWorkspaceId?: string | null; workspaces: Workspace[] }>(env, '/api/workspace.list'),
  addWorkspace: (env: MobileEnvironment, name: string, root: string) =>
    requestEnvJson<{ id: string; name: string; root: string }>(env, '/api/workspace.add', {
      method: 'POST',
      body: JSON.stringify({ name, root }),
    }),
  browseHost: (env: MobileEnvironment, path?: string) =>
    requestEnvJson<HostBrowseResponse>(
      env,
      path ? `/api/host.browse?path=${encodeURIComponent(path)}` : '/api/host.browse',
    ),
  listFiles: (env: MobileEnvironment, workspaceId: string, path?: string) =>
    requestEnvJson<{ root: string; path: string; entries: WorkspaceFileEntry[] }>(
      env,
      `/api/workspace.files.list?workspaceId=${encodeURIComponent(workspaceId)}${path ? `&path=${encodeURIComponent(path)}` : ''}`,
    ),
  readFile: (env: MobileEnvironment, workspaceId: string, path: string) =>
    requestEnvJson<WorkspaceFileDocument>(
      env,
      `/api/workspace.files.read?workspaceId=${encodeURIComponent(workspaceId)}&path=${encodeURIComponent(path)}`,
    ),
  writeFile: (env: MobileEnvironment, workspaceId: string, path: string, content: string, expectedVersion?: string) =>
    requestEnvJson<{ ok: boolean; version: string }>(env, '/api/workspace.files.write', {
      method: 'POST',
      body: JSON.stringify({ workspaceId, path, content, expectedVersion }),
    }),
  gitStatus: (env: MobileEnvironment, workspaceId: string) =>
    requestEnvJson<GitStatusResponse>(env, `/api/git.status?workspaceId=${encodeURIComponent(workspaceId)}`),
  gitDiff: (env: MobileEnvironment, workspaceId: string, path: string, staged = false, untracked = false) =>
    requestEnvJson<{ path: string; diff: string; binary: boolean }>(
      env,
      `/api/git.diff?workspaceId=${encodeURIComponent(workspaceId)}&path=${encodeURIComponent(path)}&staged=${staged}&untracked=${untracked}`,
    ),

  // ---- Sessions & Approvals ----
  listSessions: (env: MobileEnvironment, workspaceId?: string) =>
    requestEnvJson<{ sessions: SessionSummary[] }>(
      env,
      workspaceId
        ? `/api/session.summaries?workspaceId=${encodeURIComponent(workspaceId)}`
        : '/api/session.summaries',
    ),
  createSession: (env: MobileEnvironment, workspaceId: string) =>
    requestEnvJson<{ id: string; workspaceId: string }>(env, '/api/session.create', {
      method: 'POST',
      body: JSON.stringify({ workspaceId }),
    }),
  getSession: (env: MobileEnvironment, id: string) =>
    requestEnvJson<SessionSnapshot>(env, `/api/session.snapshot?id=${encodeURIComponent(id)}&take=150`),
  promptSession: (env: MobileEnvironment, sessionId: string, content: string) =>
    requestEnvJson<{ ok: boolean }>(env, '/api/session.prompt', {
      method: 'POST',
      body: JSON.stringify({ sessionId, content, mode: 'queue' }),
    }),
  cancelSession: (env: MobileEnvironment, sessionId: string) =>
    requestEnvJson<{ ok: boolean }>(env, '/api/session.cancel', {
      method: 'POST',
      body: JSON.stringify({ sessionId }),
    }),
  answerInteraction: (env: MobileEnvironment, id: string, answer: string) =>
    requestEnvJson<{ ok: boolean }>(env, '/api/interaction.answer', {
      method: 'POST',
      body: JSON.stringify({ id, answer }),
    }),

  // ---- Terminal & Project Runs ----
  openTerminal: (env: MobileEnvironment, sessionId: string) =>
    requestEnvJson<TerminalSnapshot>(env, '/api/terminal.open', {
      method: 'POST',
      body: JSON.stringify({ sessionId }),
    }),
  readTerminal: (env: MobileEnvironment, sessionId: string, terminalId?: string | null) =>
    requestEnvJson<TerminalSnapshot>(
      env,
      `/api/terminal.read?sessionId=${encodeURIComponent(sessionId)}${terminalId ? `&terminalId=${encodeURIComponent(terminalId)}` : ''}`,
    ),
  sendTerminal: (env: MobileEnvironment, sessionId: string, text: string, terminalId?: string | null) =>
    requestEnvJson<TerminalSnapshot>(env, '/api/terminal.send', {
      method: 'POST',
      body: JSON.stringify({ sessionId, text, terminalId }),
    }),
  signalTerminal: (env: MobileEnvironment, sessionId: string, signal = 'SIGINT', terminalId?: string | null) =>
    requestEnvJson<{ ok: boolean }>(env, '/api/terminal.signal', {
      method: 'POST',
      body: JSON.stringify({ sessionId, signal, terminalId }),
    }),
  clearTerminal: (env: MobileEnvironment, sessionId: string, terminalId?: string | null) =>
    requestEnvJson<{ ok: boolean }>(env, '/api/terminal.clear', {
      method: 'POST',
      body: JSON.stringify({ sessionId, terminalId }),
    }),
  listRunCommands: (env: MobileEnvironment, workspaceId: string) =>
    requestEnvJson<{ root: string; commands: ProjectCommand[] }>(
      env,
      `/api/run.commands?workspaceId=${encodeURIComponent(workspaceId)}`,
    ),
  listRuns: (env: MobileEnvironment, workspaceId: string) =>
    requestEnvJson<{ runs: RunSnapshot[] }>(env, `/api/run.list?workspaceId=${encodeURIComponent(workspaceId)}`),
  startRun: (env: MobileEnvironment, workspaceId: string, commandId: string) =>
    requestEnvJson<RunSnapshot>(env, '/api/run.start', {
      method: 'POST',
      body: JSON.stringify({ workspaceId, commandId }),
    }),
  stopRun: (env: MobileEnvironment, id: string) =>
    requestEnvJson<{ ok: boolean }>(env, '/api/run.stop', {
      method: 'POST',
      body: JSON.stringify({ id }),
    }),

  // ---- Remote Machine Services & CLI Updater ----
  listServices: (env: MobileEnvironment, refreshTools = false) =>
    requestEnvJson<ServicesListResponse>(env, `/api/services.list?refreshTools=${refreshTools}`),
  controlDaemon: (env: MobileEnvironment, action: string) =>
    requestEnvJson<{ ok: boolean; output: string; daemon: DaemonStatus }>(env, '/api/services.daemon', {
      method: 'POST',
      body: JSON.stringify({ action }),
    }),
  serviceAction: (env: MobileEnvironment, id: string, action: 'start' | 'stop' | 'restart' | 'update' | 'logs') =>
    requestEnvJson<{ ok: boolean; output: string; services: HostServiceItem[] }>(env, '/api/services.action', {
      method: 'POST',
      body: JSON.stringify({ id, action }),
    }),
  saveService: (env: MobileEnvironment, config: ManagedServiceConfig) =>
    requestEnvJson<{ ok: boolean; services: HostServiceItem[] }>(env, '/api/services.save', {
      method: 'POST',
      body: JSON.stringify(config),
    }),
  removeService: (env: MobileEnvironment, id: string) =>
    requestEnvJson<{ ok: boolean; services: HostServiceItem[] }>(env, '/api/services.remove', {
      method: 'POST',
      body: JSON.stringify({ id }),
    }),
  updateCliTool: (env: MobileEnvironment, toolId: string) =>
    requestEnvJson<{ ok: boolean; output: string }>(env, '/api/services.tool.update', {
      method: 'POST',
      body: JSON.stringify({ toolId }),
    }),
};
