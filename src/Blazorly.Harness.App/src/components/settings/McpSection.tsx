import { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircle2,
  ExternalLink,
  FolderGit2,
  Globe,
  KeyRound,
  Loader2,
  Pencil,
  Plug,
  Plus,
  RotateCw,
  Server,
  Sparkles,
  Terminal,
  Trash2,
  Upload,
  Wrench,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type {
  McpProbeResponseDto,
  McpServerConfigDto,
  McpServerStatusDto,
  McpSnapshotDto,
} from '@/api/types';
import { DepthOutlineButton, ThreeDButton } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { cn } from '@/lib/utils';

const KEEP_SECRET = '__BLAZORLY_KEEP__';

interface Preset {
  id: string;
  label: string;
  tagline: string;
  transport: 'stdio' | 'http';
  command?: string;
  args?: string[];
  url?: string;
  authType?: 'none' | 'bearer' | 'oauth';
  envHint?: { key: string; placeholder: string; label: string };
  tokenHint?: string;
  needsEnv?: boolean;
}

const PRESETS: Preset[] = [
  {
    id: 'filesystem',
    label: 'Filesystem',
    tagline: 'Read and write files in folders you choose.',
    transport: 'stdio',
    command: 'npx',
    args: ['-y', '@modelcontextprotocol/server-filesystem', '/path/to/folder'],
  },
  {
    id: 'fetch',
    label: 'Fetch web pages',
    tagline: 'Fetch and convert web pages to markdown.',
    transport: 'stdio',
    command: 'uvx',
    args: ['mcp-server-fetch'],
  },
  {
    id: 'github',
    label: 'GitHub',
    tagline: 'Repos, issues, and pull requests (needs a GitHub token).',
    transport: 'stdio',
    command: 'npx',
    args: ['-y', '@modelcontextprotocol/server-github'],
    envHint: { key: 'GITHUB_PERSONAL_ACCESS_TOKEN', placeholder: 'ghp_…', label: 'GitHub token' },
    needsEnv: true,
  },
  {
    id: 'playwright',
    label: 'Browser (Playwright)',
    tagline: 'Drive a real browser: click, type, and screenshot pages.',
    transport: 'stdio',
    command: 'npx',
    args: ['@playwright/mcp@latest'],
  },
  {
    id: 'postgres',
    label: 'Postgres (read-only)',
    tagline: 'Inspect schemas and run read-only SQL queries.',
    transport: 'stdio',
    command: 'npx',
    args: ['-y', '@modelcontextprotocol/server-postgres', 'postgresql://user:password@localhost:5432/dbname'],
  },
  {
    id: 'context7',
    label: 'Context7',
    tagline: 'Up-to-date library docs and code examples.',
    transport: 'http',
    url: 'https://mcp.context7.com/mcp',
    authType: 'none',
  },
  {
    id: 'linear',
    label: 'Linear',
    tagline: 'Issues, projects, and cycles (sign in with browser OAuth).',
    transport: 'http',
    url: 'https://mcp.linear.app/mcp',
    authType: 'oauth',
  },
  {
    id: 'sentry',
    label: 'Sentry',
    tagline: 'Inspect production errors and stack traces (browser OAuth).',
    transport: 'http',
    url: 'https://mcp.sentry.dev/mcp',
    authType: 'oauth',
  },
  {
    id: 'elevenlabs',
    label: 'ElevenLabs',
    tagline: 'Agents and voices via hosted MCP (OAuth only — API keys are rejected).',
    transport: 'http',
    url: 'https://api.elevenlabs.io/v1/mcp',
    authType: 'oauth',
  },
];

function oauthOnlyProviderHint(url: string): string | null {
  try {
    const host = new URL(url).hostname.toLowerCase();
    if (host === 'elevenlabs.io' || host.endsWith('.elevenlabs.io')) {
      return 'ElevenLabs hosted MCP accepts only OAuth sign-in. Its endpoint rejects API keys and static Bearer tokens.';
    }
  } catch {
    // not a complete URL yet
  }
  return null;
}

interface EditorState {
  previousName?: string | null;
  name: string;
  scope: 'global' | 'project';
  projectRoot: string;
  transport: 'stdio' | 'http' | 'sse';
  command: string;
  argsText: string;
  workingDirectory: string;
  url: string;
  authType: 'none' | 'bearer' | 'oauth';
  bearerToken: string;
  bearerTokenEnv: string;
  envRows: { key: string; value: string; isSet?: boolean; hint?: string }[];
  headerRows: { key: string; value: string; isSet?: boolean; hint?: string }[];
  approval: 'default' | 'always' | 'never';
  deferLoading: boolean;
  enabled: boolean;
}

function emptyEditor(projectRoot = '', scope: 'global' | 'project' = 'global'): EditorState {
  return {
    name: '',
    scope,
    projectRoot,
    transport: 'stdio',
    command: '',
    argsText: '',
    workingDirectory: '',
    url: '',
    authType: 'none',
    bearerToken: '',
    bearerTokenEnv: '',
    envRows: [],
    headerRows: [],
    approval: 'default',
    deferLoading: true,
    enabled: true,
  };
}

function shellSplit(input: string): string[] {
  const out: string[] = [];
  const re = /"([^"]*)"|'([^']*)'|([^\s]+)/g;
  let m: RegExpExecArray | null;
  while ((m = re.exec(input)) !== null) {
    out.push(m[1] ?? m[2] ?? m[3] ?? '');
  }
  return out;
}

function editorToConfig(ed: EditorState): McpServerConfigDto {
  const env: Record<string, string> = {};
  for (const row of ed.envRows) {
    if (!row.key.trim()) continue;
    if (row.isSet && row.value === '') {
      env[row.key.trim()] = KEEP_SECRET;
    } else {
      env[row.key.trim()] = row.value;
    }
  }
  const headers: Record<string, string> = {};
  for (const row of ed.headerRows) {
    if (!row.key.trim()) continue;
    if (row.isSet && row.value === '') {
      headers[row.key.trim()] = KEEP_SECRET;
    } else {
      headers[row.key.trim()] = row.value;
    }
  }
  return {
    name: ed.name.trim(),
    enabled: ed.enabled,
    transport: ed.transport,
    command: ed.transport === 'stdio' ? ed.command.trim() : null,
    args: ed.transport === 'stdio' ? shellSplit(ed.argsText) : [],
    workingDirectory: ed.transport === 'stdio' ? ed.workingDirectory.trim() || null : null,
    env: ed.transport === 'stdio' && Object.keys(env).length > 0 ? env : null,
    url: ed.transport !== 'stdio' ? ed.url.trim() : null,
    headers: ed.transport !== 'stdio' && Object.keys(headers).length > 0 ? headers : null,
    authType: ed.transport !== 'stdio' ? ed.authType : 'none',
    bearerToken: ed.transport !== 'stdio' && ed.authType === 'bearer' ? ed.bearerToken || null : null,
    bearerTokenEnv: ed.transport !== 'stdio' && ed.authType === 'bearer' ? ed.bearerTokenEnv.trim() || null : null,
    approval: ed.approval,
    deferLoading: ed.deferLoading,
  };
}

function statusToEditor(s: McpServerStatusDto, fallbackProjectRoot: string): EditorState {
  return {
    previousName: s.name,
    name: s.name,
    scope: s.scope === 'project' ? 'project' : 'global',
    projectRoot: s.projectRoot || fallbackProjectRoot,
    transport: (s.transport === 'sse' ? 'sse' : s.transport === 'http' ? 'http' : 'stdio'),
    command: s.command ?? '',
    argsText: (s.args ?? []).map((a) => (/\s/.test(a) ? `"${a}"` : a)).join(' '),
    workingDirectory: s.workingDirectory ?? '',
    url: s.url ?? '',
    authType: (s.authType === 'bearer' ? 'bearer' : s.authType === 'oauth' ? 'oauth' : 'none'),
    bearerToken: '',
    bearerTokenEnv: s.bearerTokenEnv ?? '',
    envRows: Object.entries(s.envHints ?? {}).map(([key, hint]) => ({
      key,
      value: '',
      isSet: true,
      hint,
    })),
    headerRows: Object.entries(s.headerHints ?? {}).map(([key, hint]) => ({
      key,
      value: '',
      isSet: true,
      hint,
    })),
    approval: (s.approval === 'always' ? 'always' : s.approval === 'never' ? 'never' : 'default'),
    deferLoading: s.deferLoading ?? true,
    enabled: s.enabled,
  };
}

const inputClass =
  'h-9 w-full rounded-lg border border-neutral-300 bg-white px-2.5 text-xs text-neutral-900 outline-none placeholder:text-neutral-400 focus:border-neutral-500 disabled:opacity-60';
const selectClass = inputClass;

export function McpSection() {
  const queryClient = useQueryClient();
  const { data, isLoading, refetch } = useQuery({
    queryKey: ['mcp-servers'],
    queryFn: () => api.listMcpServers(),
    // While an OAuth prompt is open, poll faster so submitting the redirect clears the
    // card and flips the server to Connected without a long "stuck" delay.
    refetchInterval: (query) => ((query.state.data?.pendingOAuth?.length ?? 0) > 0 ? 1_500 : 5_000),
  });

  const [editorOpen, setEditorOpen] = useState(false);
  const [ed, setEd] = useState<EditorState>(emptyEditor());
  const [saving, setSaving] = useState(false);
  const [testing, setTesting] = useState(false);
  const [testResult, setTestResult] = useState<McpProbeResponseDto | null>(null);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [importOpen, setImportOpen] = useState(false);
  const [importJson, setImportJson] = useState('');
  const [importScope, setImportScope] = useState<'global' | 'project'>('global');
  const [importProjectRoot, setImportProjectRoot] = useState('');
  const [importing, setImporting] = useState(false);
  const [logsModal, setLogsModal] = useState<{ title: string; lines: string[] } | null>(null);
  const [confirmRemove, setConfirmRemove] = useState<McpServerStatusDto | null>(null);

  const firstWorkspaceRoot = data?.workspaces[0]?.root ?? '';
  const updateCache = (snapshot: McpSnapshotDto | undefined) => {
    if (!snapshot) return;
    queryClient.setQueryData(['mcp-servers'], snapshot);
    void queryClient.invalidateQueries({ queryKey: ['tools-list'] });
    void queryClient.invalidateQueries({ queryKey: ['settings'] });
  };

  const pendingOAuth = data?.pendingOAuth ?? [];
  const servers = useMemo(() => data?.servers ?? [], [data?.servers]);
  const globalServers = servers.filter((s) => s.scope !== 'project');
  const projectServers = servers.filter((s) => s.scope === 'project');

  useEffect(() => {
    const onMessage = (ev: MessageEvent) => {
      if (ev.data === 'blazorly-mcp-oauth-closed') void refetch();
    };
    window.addEventListener('message', onMessage);
    return () => window.removeEventListener('message', onMessage);
  }, [refetch]);

  const openAdd = (scope: 'global' | 'project' = 'global', preset?: Preset) => {
    const root = preset || scope === 'project' ? firstWorkspaceRoot : '';
    const next = emptyEditor(root, scope);
    if (preset) {
      next.name = preset.id;
      next.transport = preset.transport;
      next.command = preset.command ?? '';
      next.argsText = (preset.args ?? []).join(' ');
      next.url = preset.url ?? '';
      next.authType = preset.authType ?? 'none';
      if (preset.envHint) {
        next.envRows = [{ key: preset.envHint.key, value: '', isSet: false }];
      }
    }
    setEd(next);
    setTestResult(null);
    setEditorOpen(true);
  };

  const openEdit = (s: McpServerStatusDto) => {
    setEd(statusToEditor(s, s.projectRoot || firstWorkspaceRoot));
    setTestResult(null);
    setEditorOpen(true);
  };

  const applyPresetInEditor = (preset: Preset) => {
    setEd((cur) => ({
      ...cur,
      name: cur.name.trim() || preset.id,
      transport: preset.transport,
      command: preset.command ?? cur.command,
      argsText: preset.args ? preset.args.join(' ') : cur.argsText,
      url: preset.url ?? cur.url,
      authType: preset.authType ?? 'none',
      envRows: preset.envHint ? [{ key: preset.envHint.key, value: '', isSet: false }] : [],
      headerRows: [],
    }));
    setTestResult(null);
  };

  const handleSave = async (andSignIn = false) => {
    if (!ed.name.trim()) {
      toast.error('Give the server a short name (letters, digits, dashes, underscores).');
      return;
    }
    setSaving(true);
    try {
      const res = await api.saveMcpServer({
        server: editorToConfig(ed),
        scope: ed.scope,
        projectRoot: ed.scope === 'project' ? ed.projectRoot || firstWorkspaceRoot : null,
        previousName: ed.previousName ?? null,
      });
      updateCache(res.snapshot);
      setEditorOpen(false);
      toast.success(`MCP server "${ed.name.trim()}" saved`);
      if (andSignIn || (ed.transport !== 'stdio' && ed.authType === 'oauth')) {
        void triggerSignIn(ed.name.trim(), ed.scope, ed.scope === 'project' ? ed.projectRoot || firstWorkspaceRoot : null);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to save MCP server');
    } finally {
      setSaving(false);
    }
  };

  const handleTest = async () => {
    setTesting(true);
    setTestResult(null);
    try {
      const res = await api.testMcpServer({
        server: editorToConfig(ed),
        scope: ed.scope,
        projectRoot: ed.scope === 'project' ? ed.projectRoot || firstWorkspaceRoot : null,
        previousName: ed.previousName ?? null,
        allowOAuth: false,
      });
      setTestResult(res);
      if (res.ok) toast.success(`Connected — ${res.tools?.length ?? 0} tools available`);
      else toast.error(res.error || 'Connection failed');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Connection test failed');
    } finally {
      setTesting(false);
      void refetch();
    }
  };

  const triggerSignIn = async (name: string, scope: string, projectRoot?: string | null) => {
    setBusyKey(`signin:${scope}:${name}`);
    try {
      const pending = await api.signInMcpServer({ name, scope, projectRoot });
      if (pending.snapshot) updateCache(pending.snapshot);
      if (pending.ok) {
        toast.success(`Signed in to ${name}`);
      } else {
        toast.error(pending.error || `Sign-in to ${name} did not complete. Try again.`);
      }
      await refetch();
      window.setTimeout(() => void refetch(), 1_200);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Sign-in failed');
    } finally {
      setBusyKey(null);
    }
  };

  const handleToggle = async (s: McpServerStatusDto, enabled: boolean) => {
    setBusyKey(`toggle:${s.scope}:${s.projectRoot ?? ''}:${s.name}`);
    try {
      const res = await api.setMcpServerEnabled({
        name: s.name,
        enabled,
        scope: s.scope,
        projectRoot: s.projectRoot ?? null,
      });
      updateCache(res.snapshot);
      toast.success(enabled ? `Enabled ${s.name}` : `Disabled ${s.name}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not update server');
    } finally {
      setBusyKey(null);
    }
  };

  const handleRestart = async (s: McpServerStatusDto) => {
    setBusyKey(`restart:${s.scope}:${s.projectRoot ?? ''}:${s.name}`);
    try {
      const res = await api.restartMcpServer({ name: s.name, scope: s.scope, projectRoot: s.projectRoot ?? null });
      updateCache(res.snapshot);
      toast.success(`Reconnecting ${s.name}…`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Restart failed');
    } finally {
      setBusyKey(null);
    }
  };

  const handleRemove = async () => {
    if (!confirmRemove) return;
    const s = confirmRemove;
    setBusyKey(`remove:${s.scope}:${s.name}`);
    try {
      const res = await api.removeMcpServer({ name: s.name, scope: s.scope, projectRoot: s.projectRoot ?? null });
      updateCache(res.snapshot);
      setConfirmRemove(null);
      toast.success(`Removed ${s.name}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Remove failed');
    } finally {
      setBusyKey(null);
    }
  };

  const handleToggleGlobal = async (enabled: boolean) => {
    try {
      const res = await api.setMcpGlobalEnabled(enabled);
      updateCache(res.snapshot);
      toast.success(enabled ? 'MCP servers enabled' : 'All MCP servers paused');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to update MCP setting');
    }
  };

  const handleImport = async () => {
    setImporting(true);
    try {
      const res = await api.importMcpServers({
        json: importJson,
        scope: importScope,
        projectRoot: importScope === 'project' ? importProjectRoot || firstWorkspaceRoot : null,
      });
      updateCache(res.snapshot);
      setImportOpen(false);
      setImportJson('');
      toast.success(`Imported ${res.imported} MCP server${res.imported === 1 ? '' : 's'}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Import failed — check the JSON format');
    } finally {
      setImporting(false);
    }
  };

  const handleSubmitOAuth = async (srv: string, scope: string, projectRoot: string | null | undefined, input: string) => {
    try {
      await api.submitMcpOAuthInput({ server: srv, scope, projectRoot: projectRoot ?? null, input });
      toast.success('Callback received — completing sign-in…');
      await refetch();
      window.setTimeout(() => void refetch(), 800);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not use that redirect URL');
    }
  };

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="text-base font-semibold tracking-tight text-neutral-900">MCP servers</h2>
          <p className="mt-0.5 text-xs text-neutral-500">
            Connect external tools over MCP — local commands like <code>npx</code> and <code>uvx</code>, or remote
            URLs with an API key or browser sign-in. Changes apply live, no restart needed.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <label className="mr-1 inline-flex cursor-pointer items-center gap-2 text-xs text-neutral-600">
            <Switch
              aria-label="Enable all MCP servers"
              checked={data?.enableMcp ?? true}
              onCheckedChange={(v) => void handleToggleGlobal(v)}
            />
            MCP enabled
          </label>
          <DepthOutlineButton size="sm" onClick={() => setImportOpen(true)}>
            <Upload className="h-3.5 w-3.5" />
            Import JSON
          </DepthOutlineButton>
          <ThreeDButton size="sm" onClick={() => openAdd('global')}>
            <Plus className="h-3.5 w-3.5" />
            Add server
          </ThreeDButton>
        </div>
      </div>

      {/* One-click popular presets */}
      <section className="rounded-xl border border-border bg-card p-3.5">
        <div className="mb-2.5 flex items-center gap-1.5 text-xs font-semibold text-foreground">
          <Sparkles className="h-3.5 w-3.5 text-muted-foreground" />
          Quick add popular servers
        </div>
        <div className="grid grid-cols-1 gap-2 sm:grid-cols-2 lg:grid-cols-4">
          {PRESETS.map((p) => {
            const alreadyAdded = servers.some((s) => s.name === p.id && s.scope === 'global');
            return (
              <button
                key={p.id}
                type="button"
                onClick={() => openAdd('global', p)}
                className="group flex flex-col justify-between rounded-lg border border-neutral-200 bg-white p-2.5 text-left transition-colors hover:border-neutral-400 hover:bg-neutral-50"
              >
                <div className="flex items-center justify-between gap-1.5">
                  <span className="text-xs font-medium text-neutral-800">{p.label}</span>
                  {alreadyAdded ? (
                    <CheckCircle2 className="h-3.5 w-3.5 text-emerald-600" />
                  ) : (
                    <Plus className="h-3.5 w-3.5 text-neutral-400 group-hover:text-neutral-700" />
                  )}
                </div>
                <p className="mt-1 text-[0.6875rem] leading-snug text-neutral-500">{p.tagline}</p>
                <div className="mt-1.5 flex items-center gap-1 text-[0.625rem] text-neutral-400">
                  {p.transport === 'stdio' ? <Terminal className="h-2.5 w-2.5" /> : <Globe className="h-2.5 w-2.5" />}
                  <span>{p.transport === 'stdio' ? 'Local command' : p.authType === 'oauth' ? 'Remote · OAuth' : 'Remote URL'}</span>
                </div>
              </button>
            );
          })}
        </div>
      </section>

      {pendingOAuth.length > 0 && (
        <div className="space-y-2 rounded-xl border border-amber-300 bg-amber-50/60 p-3.5">
          <div className="flex items-center gap-2 text-xs font-semibold text-amber-900">
            <KeyRound className="h-4 w-4" />
            Sign-in needed to finish connecting
          </div>
          {pendingOAuth.map((p) => (
            <OAuthPendingCard
              key={p.key}
              url={p.authorizationUrl}
              server={p.server}
              scope={p.scope}
              projectRoot={p.projectRoot}
              onSubmit={(input) => handleSubmitOAuth(p.server, p.scope, p.projectRoot, input)}
              onCancel={async () => {
                await api.cancelMcpOAuth(p.key);
                await refetch();
              }}
            />
          ))}
        </div>
      )}

      {!(data?.enableMcp ?? true) && (
        <div className="rounded-xl border border-amber-200 bg-amber-50 px-3.5 py-2.5 text-xs text-amber-900">
          MCP is turned off globally — configured servers are saved but their tools are not connected to chats.
        </div>
      )}

      <p className="text-[0.6875rem] text-muted-foreground">
        Tip: use <strong>Settings → Capabilities</strong> to turn individual MCP tools on or off for the default tool set or per workspace.
      </p>

      {isLoading ? (
        <div className="rounded-xl border border-border bg-card p-8 text-center text-xs text-neutral-500">
          <Loader2 className="mx-auto mb-2 h-4 w-4 animate-spin" />
          Loading MCP servers…
        </div>
      ) : servers.length === 0 ? (
        <div className="rounded-xl border border-dashed border-border bg-card px-6 py-10 text-center">
          <Plug className="mx-auto mb-2.5 h-7 w-7 text-neutral-400" />
          <h3 className="text-sm font-semibold text-neutral-800">No MCP servers configured yet</h3>
          <p className="mx-auto mt-1 max-w-md text-xs text-neutral-500">
            Pick one of the popular servers above for a one-click start, or add any MCP server by command or URL.
          </p>
          <div className="mt-4 flex flex-wrap justify-center gap-2">
            <ThreeDButton size="sm" onClick={() => openAdd('global')}>
              <Plus className="h-3.5 w-3.5" />
              Add your first server
            </ThreeDButton>
            <DepthOutlineButton size="sm" onClick={() => setImportOpen(true)}>
              <Upload className="h-3.5 w-3.5" />
              Paste mcp.json / mcpServers JSON
            </DepthOutlineButton>
          </div>
          <p className="mt-4 font-mono text-[0.6875rem] text-neutral-400">
            Saved in {data?.globalConfigPath || '~/.blazorly/mcp.json'}
          </p>
        </div>
      ) : (
        <>
          {globalServers.length > 0 && (
            <ServerGroup
              title="Global servers"
              hint="Available in every workspace"
              icon={<Server className="h-3.5 w-3.5 text-neutral-500" />}
              servers={globalServers}
              busyKey={busyKey}
              onToggle={handleToggle}
              onRestart={handleRestart}
              onEdit={openEdit}
              onRemove={setConfirmRemove}
              onSignIn={(s) => void triggerSignIn(s.name, s.scope, s.projectRoot)}
              onLogs={(s) => setLogsModal({ title: `${s.name} — server logs`, lines: s.recentLogs })}
            />
          )}
          {projectServers.length > 0 && (
            <ServerGroup
              title="Project servers"
              hint="Only available inside their workspace; saved in <workspace>/.blazorly/mcp.json"
              icon={<FolderGit2 className="h-3.5 w-3.5 text-neutral-500" />}
              servers={projectServers}
              busyKey={busyKey}
              onToggle={handleToggle}
              onRestart={handleRestart}
              onEdit={openEdit}
              onRemove={setConfirmRemove}
              onSignIn={(s) => void triggerSignIn(s.name, s.scope, s.projectRoot)}
              onLogs={(s) => setLogsModal({ title: `${s.name} — server logs`, lines: s.recentLogs })}
            />
          )}
        </>
      )}

      {/* Add / Edit modal */}
      <Dialog open={editorOpen} onOpenChange={setEditorOpen}>
        <DialogContent className="max-h-[90vh] max-w-2xl overflow-y-auto">
          <DialogHeader>
            <DialogTitle>{ed.previousName ? `Edit ${ed.previousName}` : 'Add MCP server'}</DialogTitle>
            <DialogDescription>
              Connect a local command (stdio) or a remote MCP endpoint. Saved servers connect immediately.
            </DialogDescription>
          </DialogHeader>

          <form
            className="space-y-4"
            onSubmit={(e) => {
              e.preventDefault();
              void handleSave(false);
            }}
          >
            {/* Preset chips */}
            {!ed.previousName && (
              <div className="flex flex-wrap gap-1.5">
                {PRESETS.map((p) => (
                  <button
                    key={p.id}
                    type="button"
                    onClick={() => applyPresetInEditor(p)}
                    className="rounded-full border border-neutral-200 bg-neutral-50 px-2.5 py-1 text-[0.6875rem] text-neutral-600 hover:border-neutral-400 hover:text-neutral-900"
                  >
                    {p.label}
                  </button>
                ))}
              </div>
            )}

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
              <div>
                <label className="mb-1 block text-xs font-medium text-neutral-700">Name *</label>
                <Input
                  value={ed.name}
                  onChange={(e) =>
                    setEd({
                      ...ed,
                      name: e.target.value.toLowerCase().replace(/[^a-z0-9_-]/g, '-').replace(/^-+|-+$/g, '').slice(0, 64),
                    })
                  }
                  placeholder="github"
                />
                <p className="mt-1 text-[0.625rem] text-neutral-500">Tools appear as mcp__{ed.name || 'name'}__…</p>
              </div>
              <div>
                <label className="mb-1 block text-xs font-medium text-neutral-700">Scope</label>
                <select
                  className={selectClass}
                  value={ed.scope}
                  disabled={Boolean(ed.previousName)}
                  onChange={(e) =>
                    setEd({ ...ed, scope: e.target.value as 'global' | 'project', projectRoot: firstWorkspaceRoot })
                  }
                >
                  <option value="global">Global (all workspaces)</option>
                  <option value="project">Project (one workspace)</option>
                </select>
              </div>
              <div>
                <label className="mb-1 block text-xs font-medium text-neutral-700">Connection type</label>
                <select
                  className={selectClass}
                  value={ed.transport}
                  onChange={(e) => {
                    const t = e.target.value as 'stdio' | 'http' | 'sse';
                    setEd({ ...ed, transport: t });
                  }}
                >
                  <option value="stdio">Local command (stdio)</option>
                  <option value="http">Remote URL (HTTP)</option>
                  <option value="sse">Remote URL (SSE)</option>
                </select>
              </div>
            </div>

            {ed.scope === 'project' && (
              <div>
                <label className="mb-1 block text-xs font-medium text-neutral-700">Workspace</label>
                {data && data.workspaces.length > 0 ? (
                  <select
                    className={selectClass}
                    value={ed.projectRoot}
                    onChange={(e) => setEd({ ...ed, projectRoot: e.target.value })}
                  >
                    {data.workspaces.map((w) => (
                      <option key={w.id} value={w.root}>
                        {w.name} — {w.root}
                      </option>
                    ))}
                  </select>
                ) : (
                  <Input
                    value={ed.projectRoot}
                    onChange={(e) => setEd({ ...ed, projectRoot: e.target.value })}
                    placeholder="/path/to/project"
                  />
                )}
              </div>
            )}

            {ed.transport === 'stdio' ? (
              <>
                <div>
                  <label className="mb-1 block text-xs font-medium text-neutral-700">Command *</label>
                  <Input
                    value={ed.command}
                    onChange={(e) => setEd({ ...ed, command: e.target.value })}
                    placeholder="npx"
                    className="font-mono"
                  />
                  <p className="mt-1 text-[0.625rem] text-neutral-500">
                    The executable to run, e.g. <code>npx</code>, <code>uvx</code>, <code>python3</code>, or <code>dotnet</code>.
                  </p>
                </div>
                <div>
                  <label className="mb-1 block text-xs font-medium text-neutral-700">Arguments</label>
                  <Input
                    value={ed.argsText}
                    onChange={(e) => setEd({ ...ed, argsText: e.target.value })}
                    placeholder="-y @modelcontextprotocol/server-filesystem /tmp"
                    className="font-mono"
                  />
                  <p className="mt-1 text-[0.625rem] text-neutral-500">
                    Space-separated arguments. Wrap arguments with spaces in quotes.
                  </p>
                </div>
                <div>
                  <label className="mb-1 block text-xs font-medium text-neutral-700">
                    Working directory <span className="font-normal text-neutral-400">(optional)</span>
                  </label>
                  <Input
                    value={ed.workingDirectory}
                    onChange={(e) => setEd({ ...ed, workingDirectory: e.target.value })}
                    placeholder="Defaults to the project folder"
                    className="font-mono"
                  />
                </div>
                <KeyValueEditor
                  title="Environment variables"
                  hint="Use ${VAR} to reference an existing environment variable or a saved credential name."
                  rows={ed.envRows}
                  keyPlaceholder="GITHUB_TOKEN"
                  valuePlaceholder="token value or ${GITHUB_TOKEN}"
                  onChange={(rows) => setEd({ ...ed, envRows: rows })}
                />
              </>
            ) : (
              <>
                <div>
                  <label className="mb-1 block text-xs font-medium text-neutral-700">Server URL *</label>
                  <Input
                    value={ed.url}
                    onChange={(e) => setEd({ ...ed, url: e.target.value })}
                    placeholder="https://mcp.example.com/mcp"
                    className="font-mono"
                  />
                </div>
                <div>
                  <label className="mb-1 block text-xs font-medium text-neutral-700">Authentication</label>
                  <select
                    className={selectClass}
                    value={ed.authType}
                    onChange={(e) => setEd({ ...ed, authType: e.target.value as 'none' | 'bearer' | 'oauth' })}
                  >
                    <option value="none">None</option>
                    <option value="bearer">Bearer token / API key</option>
                    <option value="oauth">OAuth — sign in with browser</option>
                  </select>
                  {ed.authType === 'bearer' && oauthOnlyProviderHint(ed.url) && (
                    <p className="mt-1.5 text-[0.6875rem] leading-snug text-amber-700">
                      {oauthOnlyProviderHint(ed.url)}
                    </p>
                  )}
                </div>
                {ed.authType === 'bearer' && (
                  <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
                    <div>
                      <label className="mb-1 block text-xs font-medium text-neutral-700">Bearer token</label>
                      <Input
                        type="password"
                        value={ed.bearerToken}
                        onChange={(e) => setEd({ ...ed, bearerToken: e.target.value })}
                        placeholder={ed.previousName ? 'Leave blank to keep saved token' : 'Token or ${MCP_TOKEN}'}
                      />
                    </div>
                    <div>
                      <label className="mb-1 block text-xs font-medium text-neutral-700">
                        Or env var name <span className="font-normal text-neutral-400">(optional)</span>
                      </label>
                      <Input
                        value={ed.bearerTokenEnv}
                        onChange={(e) => setEd({ ...ed, bearerTokenEnv: e.target.value })}
                        placeholder="GITHUB_TOKEN"
                      />
                    </div>
                  </div>
                )}
                <KeyValueEditor
                  title="Custom HTTP headers"
                  hint="Optional extra headers (e.g. X-Api-Key). Authorization is set automatically for Bearer/OAuth."
                  rows={ed.headerRows}
                  keyPlaceholder="X-Api-Key"
                  valuePlaceholder="value or ${API_KEY}"
                  onChange={(rows) => setEd({ ...ed, headerRows: rows })}
                />
              </>
            )}

            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <div>
                <label className="mb-1 block text-xs font-medium text-neutral-700">Tool approval</label>
                <select
                  className={selectClass}
                  value={ed.approval}
                  onChange={(e) => setEd({ ...ed, approval: e.target.value as 'default' | 'always' | 'never' })}
                >
                  <option value="default">Follow session permissions</option>
                  <option value="always">Always ask before calling tools</option>
                  <option value="never">Never ask (run automatically)</option>
                </select>
              </div>
              <div className="flex items-end pb-2">
                <label className="inline-flex cursor-pointer items-center gap-2 text-xs text-neutral-700">
                  <Switch
                    checked={ed.enabled}
                    onCheckedChange={(v) => setEd({ ...ed, enabled: v })}
                  />
                  Enabled (connect now)
                </label>
              </div>
            </div>

            {testResult && (
              <div
                className={cn(
                  'rounded-lg border p-3 text-xs',
                  testResult.ok
                    ? 'border-emerald-200 bg-emerald-50 text-emerald-900'
                    : 'border-red-200 bg-red-50 text-red-900',
                )}
              >
                {testResult.ok ? (
                  <div>
                    <p className="flex items-center gap-1.5 font-semibold">
                      <CheckCircle2 className="h-3.5 w-3.5" />
                      Connection succeeded — {testResult.tools?.length ?? 0} tools found
                    </p>
                    <p className="mt-1 break-words font-mono text-[0.625rem]">
                      {(testResult.tools ?? [])
                        .slice(0, 10)
                        .map((t) => t.name)
                        .join(', ') || 'No tools advertised'}
                      {(testResult.tools?.length ?? 0) > 10 ? ' …' : ''}
                    </p>
                  </div>
                ) : (
                  <p className="flex items-start gap-1.5">
                    <XCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
                    <span>{testResult.error}</span>
                  </p>
                )}
              </div>
            )}

            <DialogFooter className="flex-wrap gap-2 sm:justify-between">
              <div>
                <DepthOutlineButton type="button" size="sm" onClick={() => void handleTest()} disabled={testing || saving}>
                  {testing ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Plug className="h-3.5 w-3.5" />}
                  Test connection
                </DepthOutlineButton>
              </div>
              <div className="flex flex-wrap gap-2">
                {ed.transport !== 'stdio' && ed.authType === 'oauth' && (
                  <DepthOutlineButton
                    type="button"
                    size="sm"
                    onClick={() => void handleSave(true)}
                    disabled={saving}
                  >
                    <KeyRound className="h-3.5 w-3.5" />
                    Save &amp; Sign in
                  </DepthOutlineButton>
                )}
                <Button type="button" variant="outline" size="sm" onClick={() => setEditorOpen(false)}>
                  Cancel
                </Button>
                <ThreeDButton type="submit" size="sm" disabled={saving}>
                  {saving && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
                  Save server
                </ThreeDButton>
              </div>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>

      {/* Import JSON modal */}
      <Dialog open={importOpen} onOpenChange={setImportOpen}>
        <DialogContent className="max-w-xl">
          <DialogHeader>
            <DialogTitle>Import MCP configuration JSON</DialogTitle>
            <DialogDescription>
              Paste Claude Code (<code>mcpServers</code>), Codex, or Blazorly (<code>servers</code>) JSON. Existing
              servers with the same name are updated.
            </DialogDescription>
          </DialogHeader>
          <div className="space-y-3">
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
              <select
                className={selectClass}
                value={importScope}
                onChange={(e) => setImportScope(e.target.value as 'global' | 'project')}
              >
                <option value="global">Import into Global</option>
                <option value="project">Import into Project</option>
              </select>
              {importScope === 'project' && (
                <select className={selectClass} value={importProjectRoot} onChange={(e) => setImportProjectRoot(e.target.value)}>
                  {(data?.workspaces ?? []).map((w) => (
                    <option key={w.id} value={w.root}>
                      {w.name}
                    </option>
                  ))}
                </select>
              )}
            </div>
            <Textarea
              value={importJson}
              onChange={(e) => setImportJson(e.target.value)}
              rows={12}
              placeholder={'{\n  "mcpServers": {\n    "github": {\n      "command": "npx",\n      "args": ["-y", "@modelcontextprotocol/server-github"],\n      "env": { "GITHUB_PERSONAL_ACCESS_TOKEN": "ghp_..." }\n    }\n  }\n}'}
              className="font-mono text-xs"
            />
          </div>
          <DialogFooter>
            <Button variant="outline" size="sm" onClick={() => setImportOpen(false)}>
              Cancel
            </Button>
            <ThreeDButton size="sm" onClick={() => void handleImport()} disabled={importing || !importJson.trim()}>
              {importing ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Upload className="h-3.5 w-3.5" />}
              Import servers
            </ThreeDButton>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Logs modal */}
      <Dialog open={logsModal !== null} onOpenChange={(open) => { if (!open) setLogsModal(null); }}>
        <DialogContent className="max-w-xl">
          <DialogHeader>
            <DialogTitle>{logsModal?.title}</DialogTitle>
          </DialogHeader>
          <pre className="max-h-80 overflow-auto rounded-lg bg-neutral-950 p-3 font-mono text-[0.6875rem] text-neutral-100">
            {logsModal && logsModal.lines.length > 0 ? logsModal.lines.join('\n') : 'No server logs recorded yet.'}
          </pre>
          <DialogFooter>
            <Button variant="outline" size="sm" onClick={() => setLogsModal(null)}>Close</Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>

      {/* Remove confirm modal */}
      <Dialog open={confirmRemove !== null} onOpenChange={(open) => { if (!open) setConfirmRemove(null); }}>
        <DialogContent className="max-w-sm">
          <DialogHeader>
            <DialogTitle>Remove {confirmRemove?.name}?</DialogTitle>
            <DialogDescription>
              Stops its connection and removes it from{' '}
              {confirmRemove?.scope === 'project' ? 'this project’s mcp.json' : 'global mcp.json'}.
            </DialogDescription>
          </DialogHeader>
          <DialogFooter>
            <Button variant="outline" size="sm" onClick={() => setConfirmRemove(null)}>Cancel</Button>
            <ThreeDButton variant="danger" size="sm" onClick={() => void handleRemove()}>
              <Trash2 className="h-3.5 w-3.5" />
              Remove
            </ThreeDButton>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </div>
  );
}

function ServerGroup({
  title,
  hint,
  icon,
  servers,
  busyKey,
  onToggle,
  onRestart,
  onEdit,
  onRemove,
  onSignIn,
  onLogs,
}: {
  title: string;
  hint: string;
  icon: React.ReactNode;
  servers: McpServerStatusDto[];
  busyKey: string | null;
  onToggle: (s: McpServerStatusDto, enabled: boolean) => void;
  onRestart: (s: McpServerStatusDto) => void;
  onEdit: (s: McpServerStatusDto) => void;
  onRemove: (s: McpServerStatusDto) => void;
  onSignIn: (s: McpServerStatusDto) => void;
  onLogs: (s: McpServerStatusDto) => void;
}) {
  return (
    <section className="space-y-2">
      <div className="flex items-center gap-2">
        {icon}
        <h3 className="text-xs font-semibold text-neutral-800">{title}</h3>
        <span className="text-[0.6875rem] text-neutral-500">— {hint}</span>
      </div>
      <div className="space-y-2">
        {servers.map((s) => {
          const key = `${s.scope}:${s.projectRoot ?? ''}:${s.name}`;
          const isBusy = busyKey !== null;
          return (
            <div key={key} className="rounded-xl border border-border bg-card p-3.5">
              <div className="flex flex-wrap items-start justify-between gap-3">
                <div className="min-w-0 flex-1">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="text-xs font-semibold text-neutral-900">{s.name}</span>
                    <StatusBadge server={s} />
                    <span className="inline-flex items-center gap-1 rounded-md bg-neutral-100 px-1.5 py-0.5 font-mono text-[0.625rem] text-neutral-600">
                      {s.transport === 'stdio' ? <Terminal className="h-2.5 w-2.5" /> : <Globe className="h-2.5 w-2.5" />}
                      {s.transport === 'stdio' ? 'stdio' : s.transport.toUpperCase()}
                    </span>
                    {s.approval === 'always' && (
                      <Badge variant="warning" className="text-[0.625rem] font-normal">Asks each call</Badge>
                    )}
                  </div>
                  <p className="mt-1 break-all font-mono text-[0.6875rem] text-neutral-600">
                    {s.transport === 'stdio'
                      ? [s.command, ...(s.args ?? [])].filter(Boolean).join(' ')
                      : s.url}
                  </p>
                  {s.scope === 'project' && s.projectRoot && (
                    <p className="mt-0.5 text-[0.625rem] text-neutral-500">Project: {s.projectRoot}</p>
                  )}
                  {s.lastError && s.state !== 'disabled' && (
                    <p className="mt-1.5 break-words rounded-md bg-red-50 px-2 py-1 text-[0.6875rem] text-red-700">
                      {s.lastError}
                    </p>
                  )}
                  {s.tools.length > 0 && (
                    <details className="mt-1.5">
                      <summary className="cursor-pointer text-[0.6875rem] text-neutral-600 hover:text-neutral-900">
                        <Wrench className="mr-1 inline h-3 w-3" />
                        {s.toolCount} tools · click to inspect
                      </summary>
                      <div className="mt-1.5 flex flex-wrap gap-1">
                        {s.tools.map((t) => (
                          <span
                            key={t}
                            className="rounded border border-neutral-200 bg-neutral-50 px-1.5 py-0.5 font-mono text-[0.625rem] text-neutral-600"
                          >
                            {t}
                          </span>
                        ))}
                      </div>
                    </details>
                  )}
                </div>

                <div className="flex flex-wrap items-center gap-2">
                  <Switch
                    aria-label={`Enable ${s.name}`}
                    checked={s.enabled}
                    disabled={isBusy}
                    onCheckedChange={(v) => onToggle(s, v)}
                  />
                  {s.authType === 'oauth' && (
                    <DepthOutlineButton size="xs" disabled={isBusy} onClick={() => onSignIn(s)}>
                      <KeyRound className="h-3 w-3" />
                      {s.hasOAuthToken ? 'Re-sign in' : 'Sign in'}
                    </DepthOutlineButton>
                  )}
                  <DepthOutlineButton
                    size="xs"
                    disabled={isBusy || !s.enabled}
                    onClick={() => onRestart(s)}
                    title="Reconnect server"
                  >
                    <RotateCw className={cn('h-3 w-3', s.state === 'starting' && 'animate-spin')} />
                  </DepthOutlineButton>
                  <DepthOutlineButton size="xs" onClick={() => onLogs(s)} title="View server logs">
                    Logs
                  </DepthOutlineButton>
                  <DepthOutlineButton size="xs" onClick={() => onEdit(s)} title="Edit server">
                    <Pencil className="h-3 w-3" />
                  </DepthOutlineButton>
                  <Button
                    variant="outline"
                    size="icon"
                    className="h-7 w-7 text-red-600 hover:bg-red-50"
                    onClick={() => onRemove(s)}
                    title="Remove server"
                  >
                    <Trash2 className="h-3.5 w-3.5" />
                  </Button>
                </div>
              </div>
            </div>
          );
        })}
      </div>
    </section>
  );
}

function StatusBadge({ server: s }: { server: McpServerStatusDto }) {
  if (!s.enabled || s.state === 'disabled')
    return <Badge variant="secondary" className="text-[0.625rem] font-normal">Disabled</Badge>;
  if (s.state === 'ready')
    return (
      <Badge variant="success" className="text-[0.625rem] font-normal">
        Connected{s.toolCount > 0 ? ` · ${s.toolCount} tools` : ''}
      </Badge>
    );
  if (s.state === 'authorizing')
    return <Badge variant="warning" className="text-[0.625rem] font-normal">Signing in…</Badge>;
  if (s.needsOAuth && s.authType === 'oauth')
    return <Badge variant="warning" className="text-[0.625rem] font-normal">Sign-in needed</Badge>;
  if (s.state === 'starting' || s.state === 'reconnecting')
    return (
      <Badge variant="warning" className="gap-1 text-[0.625rem] font-normal">
        <Loader2 className="h-2.5 w-2.5 animate-spin" />
        {s.state === 'reconnecting' ? 'Reconnecting…' : 'Connecting…'}
      </Badge>
    );
  return <Badge variant="destructive" className="text-[0.625rem] font-normal">Failed</Badge>;
}

function OAuthPendingCard({
  url,
  server,
  onSubmit,
  onCancel,
}: {
  url: string;
  server: string;
  scope: string;
  projectRoot?: string | null;
  onSubmit: (input: string) => Promise<void>;
  onCancel: () => Promise<void>;
}) {
  const [redirect, setRedirect] = useState('');
  const [submitting, setSubmitting] = useState(false);

  return (
    <div className="rounded-lg border border-amber-200 bg-white p-3 text-xs">
      <p className="font-medium text-neutral-800">
        Authorize <strong>{server}</strong> in your browser to finish connecting.
      </p>
      <div className="mt-2 flex flex-wrap gap-2">
        <ThreeDButton size="sm" onClick={() => window.open(url, '_blank', 'noopener,noreferrer')}>
          <ExternalLink className="h-3.5 w-3.5" />
          Open sign-in page
        </ThreeDButton>
        <Button variant="outline" size="sm" onClick={() => void onCancel()}>Cancel sign-in</Button>
      </div>
      <details className="mt-2.5">
        <summary className="cursor-pointer text-[0.6875rem] text-neutral-500 hover:text-neutral-800">
          Browser opened on a different machine? Paste the redirect URL here
        </summary>
        <div className="mt-2 flex gap-2">
          <Input
            value={redirect}
            onChange={(e) => setRedirect(e.target.value)}
            placeholder="http://127.0.0.1:PORT/callback?code=…&state=…"
            className="font-mono text-xs"
          />
          <Button
            size="sm"
            disabled={!redirect.trim() || submitting}
            onClick={async () => {
              setSubmitting(true);
              await onSubmit(redirect);
              setSubmitting(false);
            }}
          >
            Submit
          </Button>
        </div>
      </details>
    </div>
  );
}

function KeyValueEditor({
  title,
  hint,
  rows,
  keyPlaceholder,
  valuePlaceholder,
  onChange,
}: {
  title: string;
  hint: string;
  rows: { key: string; value: string; isSet?: boolean; hint?: string }[];
  keyPlaceholder: string;
  valuePlaceholder: string;
  onChange: (rows: { key: string; value: string; isSet?: boolean; hint?: string }[]) => void;
}) {
  return (
    <div>
      <div className="mb-1.5 flex items-center justify-between">
        <label className="text-xs font-medium text-neutral-700">{title}</label>
        <button
          type="button"
          onClick={() => onChange([...rows, { key: '', value: '' }])}
          className="inline-flex items-center gap-1 text-[0.6875rem] text-neutral-600 hover:text-neutral-900"
        >
          <Plus className="h-3 w-3" />
          Add row
        </button>
      </div>
      {rows.length === 0 ? (
        <p className="text-[0.625rem] text-neutral-400">None added.</p>
      ) : (
        <div className="space-y-1.5">
          {rows.map((row, idx) => (
            <div key={idx} className="flex gap-1.5">
              <input
                value={row.key}
                onChange={(e) =>
                  onChange(rows.map((r, i) => (i === idx ? { ...r, key: e.target.value, isSet: false } : r)))
                }
                placeholder={keyPlaceholder}
                className={cn(inputClass, 'w-2/5 font-mono')}
              />
              <input
                type={row.isSet ? 'text' : 'password'}
                value={row.isSet ? '' : row.value}
                onChange={(e) => onChange(rows.map((r, i) => (i === idx ? { ...r, value: e.target.value } : r)))}
                placeholder={row.isSet ? `Saved (${row.hint ?? '••••'}) — type to replace` : valuePlaceholder}
                className={cn(inputClass, 'flex-1 font-mono')}
              />
              <button
                type="button"
                onClick={() => onChange(rows.filter((_, i) => i !== idx))}
                className="px-1.5 text-neutral-400 hover:text-red-600"
                aria-label="Remove row"
              >
                <Trash2 className="h-3.5 w-3.5" />
              </button>
            </div>
          ))}
        </div>
      )}
      <p className="mt-1 text-[0.625rem] text-neutral-500">{hint}</p>
    </div>
  );
}
