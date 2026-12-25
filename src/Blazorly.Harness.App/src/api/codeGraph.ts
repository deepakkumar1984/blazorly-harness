import { ApiError, resolveApiTarget } from './client';

export interface CodeGraphCounts {
  projects: number;
  symbols: number;
  edges: number;
  routes: number;
  partialProjects: number;
}

export interface CodeGraphStatus {
  repoRoot: string;
  solutionPath: string | null;
  workerAvailable: boolean;
  workerSource?: string | null;
  status: 'missing' | 'building' | 'ready' | 'error' | 'interrupted' | 'schema_outdated' | string;
  running: boolean;
  hasIndex: boolean;
  schemaVersion?: string;
  indexVersion: number;
  phase: string;
  done: number | null;
  total: number | null;
  currentProject: string;
  mode: string;
  commitSha: string | null;
  currentCommitSha: string | null;
  branch: string | null;
  headChanged: boolean;
  startedAt?: string | null;
  completedAt?: string | null;
  counts: CodeGraphCounts;
  partialProjects: { name: string; diagnostic: string }[];
  restoreNote?: string | null;
  error: string | null;
  logs: string[];
  stderrTail: string[];
}

export interface GraphSearchItem {
  id: string;
  name: string;
  fqn: string;
  kind: string;
  project: string;
  file: string;
  line: number;
  inCalls: number;
  outCalls: number;
  inAll: number;
  outAll: number;
}

export interface GraphRouteItem {
  method: string;
  pattern: string;
  symbolId: string;
  symbolName: string;
  kind: string;
  line: number;
  file: string;
}

export interface GraphArchNode {
  id: string;
  label: string;
  kind: string;
  sublabel: string;
  symbolCount: number;
  projectCount: number;
  partial?: boolean;
  diagnostic?: string;
  file?: string;
  line?: number;
  inWeight: number;
  outWeight: number;
  layer: number;
  x: number;
  y: number;
}

export interface GraphSubgraphNode {
  id: string;
  name: string;
  fqn: string;
  kind: string;
  containerId: string;
  project: string;
  file: string;
  line: number;
  signature: string;
  mods: string;
  inCalls: number;
  outCalls: number;
  inAll: number;
  outAll: number;
  isSeed: boolean;
  savedX: number | null;
  savedY: number | null;
}

export interface GraphEdge {
  src: string;
  dst: string;
  kind: string;
  weight?: number;
}

export interface GraphSubgraphResponse {
  nodes: GraphSubgraphNode[];
  edges: GraphEdge[];
  missingIds: string[];
  truncated: boolean;
  truncatedIds: string[];
  meta: { indexVersion: number; nodeCount: number; edgeCount: number };
}

export interface GraphArchResponse {
  level: string;
  moduleFilter?: string | null;
  scope: string;
  nodes: GraphArchNode[];
  edges: GraphEdge[];
  meta: { indexVersion: number; nodeCount: number; edgeCount: number };
}

export interface GraphSymbolDetail {
  symbol: {
    id: string;
    name: string;
    fqn: string;
    kind: string;
    containerId: string;
    project: string;
    file: string;
    line: number;
    signature: string;
    mods: string;
    inCalls: number;
    outCalls: number;
    inAll: number;
    outAll: number;
  };
  callers: { id: string; name: string; kind: string; file: string; line: number; weight: number }[];
  callees: { id: string; name: string; kind: string; file: string; line: number; weight: number }[];
  memberCount: number;
  routes: { method: string; pattern: string }[];
}

export interface GraphSourceResponse {
  file: string;
  found: boolean;
  startLine: number;
  endLine: number;
  symbolLine: number;
  lines: string[];
  message?: string;
}

async function cgRequest<T>(path: string, init?: RequestInit): Promise<T> {
  const target = resolveApiTarget(path);
  const res = await fetch(target.fullUrl, {
    credentials: target.credentials,
    ...init,
    headers: {
      ...(init?.body ? { 'Content-Type': 'application/json' } : {}),
      ...target.authHeader,
      ...init?.headers,
    },
  });
  const text = await res.text();
  let body: unknown = null;
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = null;
    }
  }
  if (!res.ok) {
    const msg =
      body && typeof body === 'object' && 'error' in body && typeof (body as { error?: unknown }).error === 'string'
        ? ((body as { error: string }).error)
        : `Request failed (${res.status})`;
    throw new ApiError(msg, res.status);
  }
  return body as T;
}

function qs(params: Record<string, string | number | undefined>): string {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== '') sp.set(k, String(v));
  }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

export const codeGraphApi = {
  status: (p: { workspaceId?: string; repoPath?: string }) =>
    cgRequest<CodeGraphStatus>(`/api/codegraph.status${qs(p)}`),
  index: (body: { workspaceId?: string; repoPath?: string; solutionPath?: string | null; mode: 'incremental' | 'full'; restore?: boolean }) =>
    cgRequest<CodeGraphStatus>('/api/codegraph.index', { method: 'POST', body: JSON.stringify(body) }),
  cancel: (body: { workspaceId?: string; repoPath?: string }) =>
    cgRequest<CodeGraphStatus>('/api/codegraph.cancel', { method: 'POST', body: JSON.stringify(body) }),
  search: (p: { workspaceId?: string; q?: string; kinds?: string; limit?: number }) =>
    cgRequest<{ items: GraphSearchItem[] }>(`/api/codegraph.search${qs(p)}`),
  routes: (p: { workspaceId?: string; q?: string; limit?: number }) =>
    cgRequest<{ items: GraphRouteItem[] }>(`/api/codegraph.routes${qs(p)}`),
  architecture: (p: { workspaceId?: string; level: 'project' | 'module' | 'types'; moduleFilter?: string }) =>
    cgRequest<GraphArchResponse>(`/api/codegraph.architecture${qs(p)}`),
  subgraph: (body: {
    workspaceId?: string;
    ids: string[];
    mode?: 'symbol' | 'members';
    direction?: 'both' | 'callers' | 'callees';
    depth?: number;
    edgeKinds?: string[];
    maxNodes?: number;
    perNodeLimit?: number;
    excludeIds?: string[];
    scope?: string;
  }) => cgRequest<GraphSubgraphResponse>('/api/codegraph.subgraph', { method: 'POST', body: JSON.stringify(body) }),
  symbol: (workspaceId: string, id: string) =>
    cgRequest<GraphSymbolDetail>(`/api/codegraph.symbol${qs({ workspaceId, id })}`),
  source: (workspaceId: string, id: string, lines = 120) =>
    cgRequest<GraphSourceResponse>(`/api/codegraph.source${qs({ workspaceId, id, lines })}`),
  savePositions: (workspaceId: string, scope: string, positions: { id: string; x: number; y: number }[]) =>
    cgRequest<{ saved: number }>('/api/codegraph.positions', {
      method: 'POST',
      body: JSON.stringify({ workspaceId, scope, positions }),
    }),
  resetPositions: (workspaceId: string, scope: string) =>
    cgRequest<{ cleared: number }>(`/api/codegraph.resetPositions?scope=${encodeURIComponent(scope)}`, {
      method: 'POST',
      body: JSON.stringify({ workspaceId, scope }),
    }),
};
