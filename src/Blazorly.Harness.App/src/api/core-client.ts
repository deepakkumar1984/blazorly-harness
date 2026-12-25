import type {
  InboxResponse,
  MissionGetResponse,
  PendingInteraction,
  SettingsSnapshot,
  SessionSnapshot,
  SessionSummary,
  SlashCommand,
  SystemInfo,
  WorkspaceListResponse,
} from './types';

/**
 * Transport contract used by the browser client and the Ink terminal client.
 * The browser supplies the environment-aware fetch wrapper; Ink supplies one bound to
 * its embedded host URL and token. The endpoint methods below are shared verbatim.
 */
export interface HarnessCoreTransport {
  request<T>(url: string, init?: RequestInit): Promise<T>;
  post<T>(url: string, body?: unknown, signal?: AbortSignal): Promise<T>;
}

/**
 * Session-scoped API shared by the React web UI and the Ink TUI. Keeping these methods
 * here means both clients use the same URLs, payloads and TypeScript response types.
 */
export function createHarnessCoreClient({ request, post }: HarnessCoreTransport) {
  return {
    // ---- System & workspace ----
    getSystemInfo: () => request<SystemInfo>('/api/system.info'),
    listWorkspaces: () => request<WorkspaceListResponse>('/api/workspace.list'),
    addWorkspace: (name: string, root: string) =>
      post<{ id: string; name: string; root: string }>('/api/workspace.add', { name, root }),
    setDefaultWorkspace: (id: string) =>
      post<{ ok: boolean; defaultWorkspaceId: string }>('/api/workspace.setDefault', { id }),

    // ---- Sessions ----
    listSessionSummaries: (workspaceId?: string) =>
      request<{ sessions: SessionSummary[] }>(
        workspaceId
          ? `/api/session.summaries?workspaceId=${encodeURIComponent(workspaceId)}`
          : '/api/session.summaries',
      ),
    createSession: (workspaceId?: string) =>
      post<{ id: string; workspaceId: string; cwd?: string | null }>(
        '/api/session.create',
        workspaceId ? { workspaceId } : undefined,
      ),
    getSessionSnapshot: (id: string, take = 200) =>
      request<SessionSnapshot>(
        `/api/session.snapshot?id=${encodeURIComponent(id)}&take=${encodeURIComponent(take)}`,
      ),
    promptSession: (
      sessionId: string,
      content: string,
      mode: 'queue' | 'steer' = 'queue',
      attachmentIds?: string[],
    ) =>
      post<{ ok: boolean }>('/api/session.prompt', {
        sessionId,
        content,
        mode,
        attachmentIds: attachmentIds && attachmentIds.length > 0 ? attachmentIds : undefined,
      }),
    runCommand: (sessionId: string, content: string) =>
      post<{ name: string; ok: boolean; text: string }>('/api/session.command', { sessionId, content }),
    cancelSession: (sessionId: string) => post<{ ok: boolean }>('/api/session.cancel', { sessionId }),
    renameSession: (sessionId: string, content: string) =>
      post<{ ok: boolean }>('/api/session.rename', { sessionId, content }),
    setSessionModel: (sessionId: string, provider: string, model: string, reasoningEffort?: string | null) =>
      post<{ ok: boolean; provider: string; model: string; reasoningEffort?: string | null; maxTokens: number }>(
        '/api/session.setModel',
        reasoningEffort === undefined
          ? { sessionId, provider, model }
          : { sessionId, provider, model, reasoningEffort },
      ),
    setSessionSandbox: (sessionId: string, mode: string) =>
      post<{ ok: boolean; mode: string }>('/api/session.setSandbox', { sessionId, mode }),
    listSessionCommands: (sessionId?: string) =>
      request<{ commands: SlashCommand[] }>(
        sessionId ? `/api/session.commands?sessionId=${encodeURIComponent(sessionId)}` : '/api/session.commands',
      ),
    clearTodos: (sessionId: string, mode: 'completed' | 'all' = 'completed') =>
      post<{ ok: boolean; cleared: number }>('/api/session.todos.clear', { sessionId, mode }),
    archiveSession: (sessionId: string, archived: boolean) =>
      post<{ ok: boolean }>('/api/session.archive', { sessionId, archived }),
    searchSessions: (q: string) =>
      request<{ hits: { sessionId: string; title: string; kind: string; snippet: string }[] }>(
        `/api/session.search?q=${encodeURIComponent(q)}`,
      ),

    // ---- Pending approvals & questions ----
    getPendingInteractions: (sessionId?: string) =>
      request<{ interactions: PendingInteraction[] }>(
        sessionId ? `/api/interaction.pending?sessionId=${encodeURIComponent(sessionId)}` : '/api/interaction.pending',
      ),
    answerInteraction: (id: string, answer: string) =>
      post<{ ok: boolean }>('/api/interaction.answer', { id, answer }),

    // ---- Settings & mission read models used by session chrome ----
    getSettings: () => request<SettingsSnapshot>('/api/settings'),
    getInbox: () => request<InboxResponse>('/api/inbox.list'),
    getMission: (sessionId: string) =>
      request<MissionGetResponse>(`/api/mission.get?sessionId=${encodeURIComponent(sessionId)}`),
  };
}

export type HarnessCoreClient = ReturnType<typeof createHarnessCoreClient>;
