import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Download,
  FileText,
  Loader2,
  Pencil,
  Play,
  Plus,
  RefreshCw,
  RotateCw,
  Server,
  Square,
  Terminal,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { HostServiceItemDto, ManagedServiceConfigDto } from '@/api/types';
import { DepthOutlineButton, ThreeDButton } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { cn } from '@/lib/utils';

const EMPTY_SERVICE: ManagedServiceConfigDto = {
  name: '',
  description: '',
  workingDirectory: '',
  statusCommand: '',
  startCommand: '',
  stopCommand: '',
  restartCommand: '',
  updateCommand: '',
  logsCommand: '',
};

export function ServicesSection() {
  const queryClient = useQueryClient();

  const { data, isLoading, refetch } = useQuery({
    queryKey: ['remote-services'],
    queryFn: () => api.listServices(false),
    refetchInterval: 10_000,
  });

  const [daemonBusy, setDaemonBusy] = useState<string | null>(null);
  const [serviceBusyKey, setServiceBusyKey] = useState<string | null>(null);
  const [toolBusyId, setToolBusyId] = useState<string | null>(null);
  const [refreshingTools, setRefreshingTools] = useState(false);

  const [logModal, setLogModal] = useState<{ title: string; content: string } | null>(null);
  const [editorOpen, setEditorOpen] = useState(false);
  const [draft, setDraft] = useState<ManagedServiceConfigDto>(EMPTY_SERVICE);
  const [savingService, setSavingService] = useState(false);

  const handleDaemonAction = async (action: string) => {
    setDaemonBusy(action);
    try {
      const res = await api.controlDaemon({ action });
      await refetch();
      await queryClient.invalidateQueries({ queryKey: ['remote-status'] });
      if (action === 'logs') {
        setLogModal({ title: 'Blazorly Background Service Logs', content: res.output });
      } else if (res.ok) {
        toast.success(res.output || `Service ${action} succeeded`);
      } else {
        toast.error(res.output || `Service ${action} failed`);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `Could not run ${action}`);
    } finally {
      setDaemonBusy(null);
    }
  };

  const handleServiceAction = async (svc: HostServiceItemDto, action: 'start' | 'stop' | 'restart' | 'update' | 'logs') => {
    const key = `${svc.id}:${action}`;
    setServiceBusyKey(key);
    try {
      const res = await api.executeServiceAction(svc.id, action);
      await refetch();
      if (action === 'logs') {
        setLogModal({ title: `${svc.name} — Logs`, content: res.output });
      } else if (res.ok) {
        toast.success(`${svc.name}: ${action} completed`);
        if (res.output && res.output.length > 0 && action === 'update') {
          setLogModal({ title: `${svc.name} — Update Output`, content: res.output });
        }
      } else {
        setLogModal({ title: `${svc.name} — ${action} failed`, content: res.output });
        toast.error(`${svc.name}: ${action} failed`);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `Failed to ${action} ${svc.name}`);
    } finally {
      setServiceBusyKey(null);
    }
  };

  const handleSaveCustomService = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!draft.name.trim()) return;
    setSavingService(true);
    try {
      await api.saveService(draft);
      await refetch();
      setEditorOpen(false);
      toast.success('Managed service saved');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to save service');
    } finally {
      setSavingService(false);
    }
  };

  const handleRemoveService = async (svc: HostServiceItemDto) => {
    try {
      await api.removeService(svc.id);
      await refetch();
      toast.success(`Removed ${svc.name}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to remove service');
    }
  };

  const handleRefreshTools = async () => {
    setRefreshingTools(true);
    try {
      const fresh = await api.listServices(true);
      queryClient.setQueryData(['remote-services'], fresh);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not refresh CLI versions');
    } finally {
      setRefreshingTools(false);
    }
  };

  const handleUpdateTool = async (toolId: string, toolName: string) => {
    setToolBusyId(toolId);
    try {
      const res = await api.updateCliTool(toolId);
      await refetch();
      setLogModal({ title: `${toolName} — Update Output`, content: res.output });
      if (res.ok) toast.success(`Updated ${toolName}`);
      else toast.error(`Could not update ${toolName}`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `Failed to update ${toolName}`);
    } finally {
      setToolBusyId(null);
    }
  };

  const daemon = data?.daemon;
  const services = data?.services ?? [];
  const cliTools = data?.cliTools ?? [];

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-base font-semibold tracking-tight text-neutral-900">Remote Services &amp; Tools</h2>
          <p className="mt-0.5 text-xs text-neutral-500">
            Manage the persistent Blazorly OS daemon, update Docker Compose / systemd / custom host services, and keep
            agent CLIs up to date on the connected machine.
          </p>
        </div>
        <ThreeDButton
          size="sm"
          onClick={() => {
            setDraft(EMPTY_SERVICE);
            setEditorOpen(true);
          }}
        >
          <Plus className="h-3.5 w-3.5" />
          Add service
        </ThreeDButton>
      </div>

      {/* 1. Blazorly Persistent Background Daemon */}
      <section className="divide-y divide-neutral-100 overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <div className="flex flex-wrap items-center justify-between gap-4 p-4">
          <div className="min-w-0 flex-1 space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <Server className="h-4 w-4 text-neutral-500" />
              <h3 className="text-sm font-semibold text-neutral-900">Blazorly Background Daemon</h3>
              {daemon && (
                <>
                  <Badge variant="outline" className="font-mono">
                    {daemon.kind}
                  </Badge>
                  <Badge variant={daemon.running ? 'success' : daemon.installed ? 'warning' : 'secondary'}>
                    {daemon.running ? 'Running' : daemon.installed ? 'Stopped' : 'Not installed'}
                  </Badge>
                </>
              )}
            </div>
            <p className="text-xs text-neutral-500">
              {daemon?.message ?? 'Checking daemon status…'}
            </p>
            {daemon?.installed && (
              <p className="truncate font-mono text-[0.6875rem] text-neutral-400">
                http://{daemon.host}:{daemon.port} · {daemon.unitPath}
              </p>
            )}
          </div>

          <div className="flex flex-wrap items-center gap-1.5">
            {daemon && !daemon.installed ? (
              <ThreeDButton
                size="sm"
                disabled={daemonBusy !== null || !daemon.supported}
                onClick={() => void handleDaemonAction('install')}
              >
                {daemonBusy === 'install' && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
                Install background service
              </ThreeDButton>
            ) : (
              daemon && (
                <>
                  {!daemon.running ? (
                    <ThreeDButton
                      size="xs"
                      disabled={daemonBusy !== null}
                      onClick={() => void handleDaemonAction('start')}
                    >
                      <Play className="h-3 w-3" />
                      Start
                    </ThreeDButton>
                  ) : (
                    <DepthOutlineButton
                      size="xs"
                      disabled={daemonBusy !== null}
                      onClick={() => void handleDaemonAction('stop')}
                    >
                      <Square className="h-3 w-3" />
                      Stop
                    </DepthOutlineButton>
                  )}
                  <DepthOutlineButton
                    size="xs"
                    disabled={daemonBusy !== null}
                    onClick={() => void handleDaemonAction('restart')}
                  >
                    <RotateCw className={cn('h-3 w-3', daemonBusy === 'restart' && 'animate-spin')} />
                    Restart
                  </DepthOutlineButton>
                  <DepthOutlineButton
                    size="xs"
                    disabled={daemonBusy !== null}
                    onClick={() => void handleDaemonAction('logs')}
                  >
                    <FileText className="h-3 w-3" />
                    Logs
                  </DepthOutlineButton>
                  <DepthOutlineButton
                    size="xs"
                    disabled={daemonBusy !== null}
                    onClick={() => void handleDaemonAction('uninstall')}
                  >
                    <Trash2 className="h-3 w-3" />
                    Uninstall
                  </DepthOutlineButton>
                </>
              )
            )}
          </div>
        </div>
      </section>

      {/* 2. Host, Docker Compose & Custom Services */}
      <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-4 py-2.5">
          <span className="text-xs font-semibold text-neutral-900">
            Machine Services ({services.length})
          </span>
          <button
            type="button"
            onClick={() => void refetch()}
            className="inline-flex cursor-pointer items-center gap-1 text-[0.6875rem] font-medium text-neutral-500 hover:text-neutral-900"
          >
            <RefreshCw className={cn('h-3 w-3', isLoading && 'animate-spin')} />
            Refresh
          </button>
        </div>

        {services.length === 0 ? (
          <div className="px-4 py-7 text-center text-xs text-neutral-400">
            No host services discovered yet. Docker Compose workspaces and Linux <code className="font-mono">systemd --user</code>{' '}
            units appear automatically, or click <strong>Add service</strong> to register custom update/restart scripts.
          </div>
        ) : (
          <div className="divide-y divide-neutral-100">
            {services.map((svc) => (
              <div key={svc.id} className="flex flex-wrap items-center justify-between gap-3 p-4">
                <div className="min-w-0 flex-1 space-y-0.5">
                  <div className="flex flex-wrap items-center gap-2">
                    <span
                      className={cn(
                        'h-2 w-2 rounded-full',
                        svc.status === 'running'
                          ? 'bg-emerald-500'
                          : svc.status === 'stopped'
                            ? 'bg-neutral-300'
                            : 'bg-amber-400',
                      )}
                    />
                    <span className="text-xs font-semibold text-neutral-900">{svc.name}</span>
                    <Badge variant="outline" className="font-mono text-[0.625rem]">
                      {svc.source}
                    </Badge>
                    <Badge variant={svc.status === 'running' ? 'success' : 'secondary'} className="text-[0.625rem]">
                      {svc.status}
                    </Badge>
                  </div>
                  {svc.description && <p className="text-xs text-neutral-500">{svc.description}</p>}
                  <p className="truncate font-mono text-[0.6875rem] text-neutral-400">{svc.workingDirectory}</p>
                </div>

                <div className="flex flex-wrap items-center gap-1.5">
                  {svc.canUpdate && (
                    <ThreeDButton
                      size="xs"
                      disabled={serviceBusyKey !== null}
                      onClick={() => void handleServiceAction(svc, 'update')}
                    >
                      {serviceBusyKey === `${svc.id}:update` ? (
                        <Loader2 className="h-3 w-3 animate-spin" />
                      ) : (
                        <Download className="h-3 w-3" />
                      )}
                      Update
                    </ThreeDButton>
                  )}
                  {svc.canStart && svc.status !== 'running' && (
                    <DepthOutlineButton
                      size="xs"
                      disabled={serviceBusyKey !== null}
                      onClick={() => void handleServiceAction(svc, 'start')}
                    >
                      <Play className="h-3 w-3" />
                      Start
                    </DepthOutlineButton>
                  )}
                  {svc.canStop && svc.status === 'running' && (
                    <DepthOutlineButton
                      size="xs"
                      disabled={serviceBusyKey !== null}
                      onClick={() => void handleServiceAction(svc, 'stop')}
                    >
                      <Square className="h-3 w-3" />
                      Stop
                    </DepthOutlineButton>
                  )}
                  {svc.canRestart && (
                    <DepthOutlineButton
                      size="xs"
                      disabled={serviceBusyKey !== null}
                      onClick={() => void handleServiceAction(svc, 'restart')}
                    >
                      <RotateCw className={cn('h-3 w-3', serviceBusyKey === `${svc.id}:restart` && 'animate-spin')} />
                      Restart
                    </DepthOutlineButton>
                  )}
                  {svc.canLogs && (
                    <DepthOutlineButton
                      size="xs"
                      disabled={serviceBusyKey !== null}
                      onClick={() => void handleServiceAction(svc, 'logs')}
                    >
                      <FileText className="h-3 w-3" />
                      Logs
                    </DepthOutlineButton>
                  )}
                  {svc.editable && svc.config && (
                    <>
                      <DepthOutlineButton
                        size="xs"
                        onClick={() => {
                          setDraft(svc.config!);
                          setEditorOpen(true);
                        }}
                      >
                        <Pencil className="h-3 w-3" />
                      </DepthOutlineButton>
                      <DepthOutlineButton size="xs" onClick={() => void handleRemoveService(svc)}>
                        <Trash2 className="h-3 w-3" />
                      </DepthOutlineButton>
                    </>
                  )}
                </div>
              </div>
            ))}
          </div>
        )}
      </section>

      {/* 3. Agent & Developer CLIs on Remote Host */}
      <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-4 py-2.5">
          <div className="flex items-center gap-2">
            <Terminal className="h-3.5 w-3.5 text-neutral-500" />
            <span className="text-xs font-semibold text-neutral-900">Agent &amp; Host CLIs</span>
          </div>
          <button
            type="button"
            disabled={refreshingTools}
            onClick={() => void handleRefreshTools()}
            className="inline-flex cursor-pointer items-center gap-1 text-[0.6875rem] font-medium text-neutral-500 hover:text-neutral-900"
          >
            <RefreshCw className={cn('h-3 w-3', refreshingTools && 'animate-spin')} />
            Check versions
          </button>
        </div>

        <div className="grid grid-cols-1 divide-y divide-neutral-100 md:grid-cols-2 md:divide-x md:divide-y-0">
          {cliTools.map((tool) => (
            <div key={tool.id} className="flex items-center justify-between gap-3 border-b border-neutral-100 px-4 py-3 text-xs">
              <div className="min-w-0">
                <div className="flex items-center gap-2">
                  <span className="font-medium text-neutral-900">{tool.name}</span>
                  <Badge variant={tool.installed ? 'outline' : 'secondary'} className="font-mono text-[0.625rem]">
                    {tool.installed ? 'installed' : 'missing'}
                  </Badge>
                </div>
                <p className="truncate font-mono text-[0.6875rem] text-neutral-500">
                  {tool.version ?? tool.updateHint ?? tool.binary}
                </p>
              </div>
              {tool.canUpdate && (
                <DepthOutlineButton
                  size="xs"
                  disabled={toolBusyId !== null}
                  onClick={() => void handleUpdateTool(tool.id, tool.name)}
                >
                  {toolBusyId === tool.id ? (
                    <Loader2 className="h-3 w-3 animate-spin" />
                  ) : (
                    <Download className="h-3 w-3" />
                  )}
                  Update
                </DepthOutlineButton>
              )}
            </div>
          ))}
        </div>
      </section>

      {/* Output / Logs Modal */}
      <Dialog open={Boolean(logModal)} onOpenChange={(o) => !o && setLogModal(null)}>
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>{logModal?.title}</DialogTitle>
          </DialogHeader>
          <div className="overflow-hidden rounded-xl border border-white/10 bg-[#0d0d0d]">
            <pre className="max-h-96 overflow-auto p-3.5 font-mono text-[0.6875rem] leading-relaxed text-[#e5e5e5] whitespace-pre-wrap break-words">
              {logModal?.content || 'No output.'}
            </pre>
          </div>
        </DialogContent>
      </Dialog>

      {/* Add / Edit Custom Managed Service Modal */}
      <Dialog open={editorOpen} onOpenChange={setEditorOpen}>
        <DialogContent className="max-w-lg">
          <DialogHeader>
            <DialogTitle>{draft.id ? 'Edit Managed Service' : 'Add Remote Service'}</DialogTitle>
          </DialogHeader>
          <form onSubmit={(e) => void handleSaveCustomService(e)} className="space-y-3 text-xs">
            <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
              <div className="space-y-1">
                <label className="font-medium text-neutral-700">Service name *</label>
                <Input
                  value={draft.name}
                  onChange={(e) => setDraft({ ...draft, name: e.target.value })}
                  placeholder="API Worker / Caddy / Ollama"
                  required
                />
              </div>
              <div className="space-y-1">
                <label className="font-medium text-neutral-700">Working directory</label>
                <Input
                  value={draft.workingDirectory}
                  onChange={(e) => setDraft({ ...draft, workingDirectory: e.target.value })}
                  placeholder="/home/user/my-service"
                  className="font-mono"
                />
              </div>
            </div>

            <div className="space-y-1">
              <label className="font-medium text-neutral-700">Update command (pull &amp; redeploy)</label>
              <Input
                value={draft.updateCommand ?? ''}
                onChange={(e) => setDraft({ ...draft, updateCommand: e.target.value })}
                placeholder="git pull && docker compose pull && docker compose up -d"
                className="font-mono"
              />
            </div>

            <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
              <div className="space-y-1">
                <label className="font-medium text-neutral-700">Restart command</label>
                <Input
                  value={draft.restartCommand ?? ''}
                  onChange={(e) => setDraft({ ...draft, restartCommand: e.target.value })}
                  placeholder="systemctl --user restart my-app"
                  className="font-mono"
                />
              </div>
              <div className="space-y-1">
                <label className="font-medium text-neutral-700">Status check (exit 0 = running)</label>
                <Input
                  value={draft.statusCommand ?? ''}
                  onChange={(e) => setDraft({ ...draft, statusCommand: e.target.value })}
                  placeholder="systemctl --user is-active my-app"
                  className="font-mono"
                />
              </div>
            </div>

            <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
              <div className="space-y-1">
                <label className="font-medium text-neutral-700">Start command</label>
                <Input
                  value={draft.startCommand ?? ''}
                  onChange={(e) => setDraft({ ...draft, startCommand: e.target.value })}
                  placeholder="systemctl --user start my-app"
                  className="font-mono"
                />
              </div>
              <div className="space-y-1">
                <label className="font-medium text-neutral-700">Stop command</label>
                <Input
                  value={draft.stopCommand ?? ''}
                  onChange={(e) => setDraft({ ...draft, stopCommand: e.target.value })}
                  placeholder="systemctl --user stop my-app"
                  className="font-mono"
                />
              </div>
            </div>

            <div className="space-y-1">
              <label className="font-medium text-neutral-700">Logs command</label>
              <Input
                value={draft.logsCommand ?? ''}
                onChange={(e) => setDraft({ ...draft, logsCommand: e.target.value })}
                placeholder="journalctl --user -u my-app -n 100 --no-pager"
                className="font-mono"
              />
            </div>

            <DialogFooter>
              <DepthOutlineButton type="button" size="sm" onClick={() => setEditorOpen(false)}>
                Cancel
              </DepthOutlineButton>
              <ThreeDButton type="submit" size="sm" disabled={savingService || !draft.name.trim()}>
                {savingService && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
                Save service
              </ThreeDButton>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
    </div>
  );
}
