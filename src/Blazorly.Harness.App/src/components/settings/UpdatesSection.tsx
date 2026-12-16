import { useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Download, Loader2, RefreshCw, RotateCw } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { CopyButton, DepthOutlineButton, ThreeDButton } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { getDesktopBridge } from '@/lib/desktop';
import { cn } from '@/lib/utils';
import { getActiveEnvironmentTarget, useEnvironmentStore } from '@/stores/environments';

export function UpdatesSection() {
  const queryClient = useQueryClient();
  const [searchParams, setSearchParams] = useSearchParams();
  const activeEnvironmentId = useEnvironmentStore((s) => s.activeEnvironmentId);
  const isRemote = activeEnvironmentId !== 'local';
  const [checking, setChecking] = useState(false);
  const [installing, setInstalling] = useState(false);
  const [restarting, setRestarting] = useState(false);
  const [restartNote, setRestartNote] = useState<string | null>(null);
  const autoCheckTriggeredRef = useRef(false);

  const { data: systemInfo } = useQuery({
    queryKey: ['system-info'],
    queryFn: api.getSystemInfo,
    staleTime: 30_000,
  });

  const { data: updateStatus, refetch: refetchUpdates } = useQuery({
    queryKey: ['update-status'],
    queryFn: api.getUpdateStatus,
    refetchInterval: (q) => {
      const st = q.state.data?.state;
      return st === 'checking' || st === 'updating' ? 1000 : false;
    },
  });

  const state = (updateStatus?.state ?? 'unknown').toLowerCase();
  const isBusy = state === 'checking' || state === 'updating' || checking || installing;
  const isAvailable = state === 'available';
  const isReadyToRestart = state === 'readytorestart' || state === 'ready_to_restart';

  const handleCheck = async () => {
    setChecking(true);
    try {
      await api.checkUpdates();
      await refetchUpdates();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Update check failed');
    } finally {
      setChecking(false);
    }
  };

  useEffect(() => {
    if (searchParams.get('check') !== '1' || autoCheckTriggeredRef.current) return;
    autoCheckTriggeredRef.current = true;
    const next = new URLSearchParams(searchParams);
    next.delete('check');
    setSearchParams(next, { replace: true });
    if (state !== 'checking' && state !== 'updating' && !isReadyToRestart) {
      void handleCheck();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [searchParams, setSearchParams]);

  const handleInstall = async () => {
    setInstalling(true);
    try {
      const updated = await api.installUpdate();
      queryClient.setQueryData(['update-status'], updated);
      const nextState = (updated.state ?? '').toLowerCase();
      if (nextState === 'readytorestart' || nextState === 'ready_to_restart') {
        toast.success('Update installed — restart now to apply');
      } else if (nextState === 'failed' || nextState === 'unsupported') {
        toast.error(updated.message ?? 'Could not install update');
      } else {
        toast.success('Update started');
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not start update');
    } finally {
      setInstalling(false);
    }
  };

  const waitForReload = () => {
    const start = Date.now();
    const target = getActiveEnvironmentTarget();
    const poll = async () => {
      try {
        const info = await api.getSystemInfo();
        if (info?.version) {
          if (target.isRemote) {
            setRestarting(false);
            setRestartNote(null);
            await queryClient.resetQueries();
            toast.success(`Reconnected to ${info.machineName ?? target.name} (${info.displayVersion})`);
            return;
          }
          window.location.reload();
          return;
        }
      } catch {
        // server restarting
      }
      if (Date.now() - start < 40_000) {
        window.setTimeout(() => void poll(), 800);
      } else {
        setRestarting(false);
        setRestartNote('Engine did not respond within 40s. Check Remote Services or reload manually.');
      }
    };
    window.setTimeout(() => void poll(), 1200);
  };

  const handleRestart = async () => {
    const target = getActiveEnvironmentTarget();
    setRestarting(true);
    setRestartNote(target.isRemote ? `Restarting ${target.name}…` : 'Restarting engine…');
    try {
      const desktop = getDesktopBridge();
      if (desktop && !target.isRemote) {
        const status = await desktop.getServerStatus().catch(() => null);
        const isExternalAttach = Boolean((status as { attachMode?: boolean } | null)?.attachMode);
        if (!isExternalAttach) {
          await desktop.restartServer();
          return;
        }
      }
      const res = await api.restartApp();
      if (!res.ok) {
        setRestarting(false);
        setRestartNote(res.error ?? 'Could not restart engine.');
        return;
      }
      await queryClient.cancelQueries();
      waitForReload();
    } catch (err) {
      setRestarting(false);
      const msg = err instanceof Error ? err.message : 'Could not restart engine.';
      setRestartNote(msg);
      toast.error(msg);
    }
  };

  const checkedAtText = updateStatus?.checkedAt ? new Date(updateStatus.checkedAt).toLocaleString() : null;

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-base font-semibold tracking-tight text-neutral-900">Updates &amp; engine</h2>
        <p className="mt-0.5 text-xs text-neutral-500">
          Release checks, local engine restart, and host environment diagnostics.
        </p>
      </div>

      {/* Updates + Restart unified card */}
      <section className="divide-y divide-neutral-100 overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <div className="flex flex-wrap items-center justify-between gap-4 p-4">
          <div className="min-w-0 flex-1 space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <h3 className="text-sm font-semibold text-neutral-900">Blazorly Harness</h3>
              <Badge variant="outline" className="font-mono">
                {updateStatus?.displayVersion ?? systemInfo?.displayVersion ?? '…'}
              </Badge>
              {updateStatus && !updateStatus.isInstalled && <Badge variant="secondary">dev build</Badge>}
              {isAvailable && <Badge variant="default">Update available</Badge>}
              {isReadyToRestart && <Badge variant="success">Ready to restart</Badge>}
            </div>

            <p role="status" className="text-xs text-neutral-500">
              {updateStatus?.message ??
                'Not checked this session. Checks the latest GitHub tag without downloading.'}
            </p>
            {checkedAtText && <p className="text-[0.6875rem] text-neutral-400">Last checked {checkedAtText}</p>}
          </div>

          <div className="flex shrink-0 items-center gap-2">
            <DepthOutlineButton size="sm" disabled={isBusy} onClick={() => void handleCheck()}>
              <RefreshCw className={cn('h-3.5 w-3.5', (checking || state === 'checking') && 'animate-spin')} />
              {checking || state === 'checking' ? 'Checking…' : 'Check for updates'}
            </DepthOutlineButton>

            {(isAvailable || state === 'updating') && !updateStatus?.updateBlockedReason && (
              <ThreeDButton size="sm" disabled={isBusy} onClick={() => void handleInstall()}>
                {installing || state === 'updating' ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <Download className="h-3.5 w-3.5" />
                )}
                {installing || state === 'updating'
                  ? 'Updating…'
                  : `Update to ${updateStatus?.latestVersion ?? 'latest'}`}
              </ThreeDButton>
            )}
          </div>
        </div>

        {isAvailable && updateStatus?.updateBlockedReason && (
          <div className="bg-neutral-50 px-4 py-2.5 text-xs text-neutral-500">
            {updateStatus.updateBlockedReason}
          </div>
        )}

        <div className="flex flex-wrap items-center justify-between gap-3 p-4">
          <div className="min-w-0 flex-1 space-y-0.5">
            <p className="text-xs font-medium text-neutral-900">
              {isRemote ? `Restart remote engine (${systemInfo?.machineName ?? 'host'})` : 'Restart engine'}
            </p>
            <p className="text-[0.6875rem] text-neutral-500">
              {restartNote ??
                updateStatus?.restartBlockedReason ??
                (isReadyToRestart
                  ? 'Update installed — restart now to run the new version.'
                  : 'Required after changing feature switches, search backend, or E2B sandbox.')}
            </p>
          </div>
          {isReadyToRestart ? (
            <ThreeDButton
              size="sm"
              disabled={restarting || Boolean(updateStatus?.restartBlockedReason && !getDesktopBridge())}
              onClick={() => void handleRestart()}
            >
              <RotateCw className={cn('h-3.5 w-3.5', restarting && 'animate-spin')} />
              {restarting ? 'Restarting…' : 'Restart now'}
            </ThreeDButton>
          ) : (
            <DepthOutlineButton
              size="sm"
              disabled={restarting || Boolean(updateStatus?.restartBlockedReason && !getDesktopBridge())}
              onClick={() => void handleRestart()}
            >
              <RotateCw className={cn('h-3.5 w-3.5', restarting && 'animate-spin')} />
              {restarting ? 'Restarting…' : 'Restart now'}
            </DepthOutlineButton>
          )}
        </div>

        {updateStatus?.updateLog && updateStatus.updateLog.trim().length > 0 && (
          <div className="space-y-2 p-4">
            <p className="font-mono text-[0.625rem] tracking-wider text-neutral-400 uppercase">Update log</p>
            <div className="overflow-hidden rounded-xl border border-white/10 bg-[#0d0d0d]">
              <div className="flex items-center gap-1.5 border-b border-white/10 px-3 py-2">
                <span className="h-2.5 w-2.5 rounded-full bg-[#ff5f57]" />
                <span className="h-2.5 w-2.5 rounded-full bg-[#febc2e]" />
                <span className="h-2.5 w-2.5 rounded-full bg-[#28c840]" />
                <span className="ml-2 font-mono text-[0.625rem] text-[#8a8a8a]">updater.log</span>
              </div>
              <pre className="max-h-44 overflow-auto p-3 font-mono text-[0.6875rem] leading-relaxed text-[#e5e5e5] whitespace-pre-wrap break-words">
                {updateStatus.updateLog}
              </pre>
            </div>
          </div>
        )}
      </section>

      {/* Host environment table with Opensource UI CopyButton */}
      {systemInfo && (
        <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white">
          <div className="border-b border-neutral-100 bg-neutral-50 px-4 py-2 font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
            Host environment
          </div>
          <dl className="divide-y divide-neutral-100 text-xs">
            <div className="grid grid-cols-[130px_1fr] items-center gap-3 px-4 py-2.5">
              <dt className="text-neutral-500">Platform</dt>
              <dd className="font-mono text-neutral-900">{systemInfo.platform}</dd>
            </div>
            <div className="grid grid-cols-[130px_1fr] items-center gap-3 px-4 py-2.5">
              <dt className="text-neutral-500">OS confinement</dt>
              <dd className="text-neutral-900">
                {systemInfo.confinementSupported ? 'Linux Landlock' : 'Not supported on this OS'}
              </dd>
            </div>
            <div className="grid grid-cols-[130px_1fr] items-center gap-3 px-4 py-2.5">
              <dt className="text-neutral-500">Terminals</dt>
              <dd className="text-neutral-900">{systemInfo.terminalSupported ? 'PTY supported' : 'Unavailable on Windows'}</dd>
            </div>
            <div className="grid grid-cols-[130px_1fr_auto] items-center gap-3 px-4 py-2">
              <dt className="text-neutral-500">Settings file</dt>
              <dd className="min-w-0 truncate font-mono text-neutral-900" title={systemInfo.settingsFilePath}>
                {systemInfo.settingsFilePath}
              </dd>
              <CopyButton value={systemInfo.settingsFilePath} label="Copy" copiedLabel="Copied" size="xs" />
            </div>
            <div className="grid grid-cols-[130px_1fr_auto] items-center gap-3 px-4 py-2">
              <dt className="text-neutral-500">Data directory</dt>
              <dd className="min-w-0 truncate font-mono text-neutral-900" title={systemInfo.dataDirectory}>
                {systemInfo.dataDirectory}
              </dd>
              <CopyButton value={systemInfo.dataDirectory} label="Copy" copiedLabel="Copied" size="xs" />
            </div>
          </dl>
        </section>
      )}
    </div>
  );
}
