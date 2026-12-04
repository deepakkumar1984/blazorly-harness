import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Check, Copy, Download, Loader2, RefreshCw, RotateCw } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { getDesktopBridge } from '@/lib/desktop';
import { cn } from '@/lib/utils';

export function UpdatesSection() {
  const queryClient = useQueryClient();
  const [checking, setChecking] = useState(false);
  const [installing, setInstalling] = useState(false);
  const [restarting, setRestarting] = useState(false);
  const [restartNote, setRestartNote] = useState<string | null>(null);
  const [copiedKey, setCopiedKey] = useState<string | null>(null);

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

  const handleInstall = async () => {
    setInstalling(true);
    try {
      await api.installUpdate();
      await refetchUpdates();
      toast.success('Update download started');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not start update');
    } finally {
      setInstalling(false);
    }
  };

  const waitForReload = () => {
    const start = Date.now();
    const poll = async () => {
      try {
        const res = await fetch('/api/system.info', { cache: 'no-store' });
        if (res.ok) {
          window.location.reload();
          return;
        }
      } catch {
        // server restarting
      }
      if (Date.now() - start < 30_000) {
        window.setTimeout(() => void poll(), 600);
      } else {
        setRestarting(false);
        setRestartNote('Engine did not respond within 30s. Reload manually once started.');
      }
    };
    window.setTimeout(() => void poll(), 1200);
  };

  const handleRestart = async () => {
    setRestarting(true);
    setRestartNote('Restarting local engine…');
    try {
      const desktop = getDesktopBridge();
      if (desktop) {
        await desktop.restartServer();
        return;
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

  const copyPath = (key: string, value: string) => {
    void navigator.clipboard.writeText(value);
    setCopiedKey(key);
    window.setTimeout(() => setCopiedKey((cur) => (cur === key ? null : cur)), 1400);
  };

  const checkedAtText = updateStatus?.checkedAt ? new Date(updateStatus.checkedAt).toLocaleString() : null;

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-base font-semibold tracking-tight text-foreground">Updates &amp; engine</h2>
        <p className="mt-0.5 text-xs text-muted-foreground">
          Release checks, local engine restart, and host environment diagnostics.
        </p>
      </div>

      {/* Updates + Restart unified card */}
      <section className="divide-y divide-border/70 overflow-hidden rounded-xl border border-border bg-card">
        <div className="flex flex-wrap items-center justify-between gap-4 p-4">
          <div className="min-w-0 flex-1 space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <h3 className="text-sm font-semibold text-foreground">Blazorly Harness</h3>
              <Badge variant="outline" className="font-mono">
                {updateStatus?.displayVersion ?? systemInfo?.displayVersion ?? '…'}
              </Badge>
              {updateStatus && !updateStatus.isInstalled && <Badge variant="secondary">dev build</Badge>}
              {isAvailable && <Badge variant="default">Update available</Badge>}
              {isReadyToRestart && <Badge variant="success">Ready to restart</Badge>}
            </div>

            <p role="status" className="text-xs text-muted-foreground">
              {updateStatus?.message ??
                'Not checked this session. Checks the latest GitHub tag without downloading.'}
            </p>
            {checkedAtText && <p className="text-[11px] text-muted-foreground">Last checked {checkedAtText}</p>}
          </div>

          <div className="flex shrink-0 items-center gap-2">
            <Button size="sm" variant="outline" disabled={isBusy} onClick={() => void handleCheck()}>
              <RefreshCw className={cn('h-3.5 w-3.5', (checking || state === 'checking') && 'animate-spin')} />
              {checking || state === 'checking' ? 'Checking…' : 'Check for updates'}
            </Button>

            {(isAvailable || state === 'updating') && !updateStatus?.updateBlockedReason && (
              <Button size="sm" disabled={isBusy} onClick={() => void handleInstall()}>
                {installing || state === 'updating' ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <Download className="h-3.5 w-3.5" />
                )}
                {installing || state === 'updating'
                  ? 'Updating…'
                  : `Update to ${updateStatus?.latestVersion ?? 'latest'}`}
              </Button>
            )}
          </div>
        </div>

        {isAvailable && updateStatus?.updateBlockedReason && (
          <div className="bg-muted/30 px-4 py-2.5 text-xs text-muted-foreground">
            {updateStatus.updateBlockedReason}
          </div>
        )}

        <div className="flex flex-wrap items-center justify-between gap-3 p-4">
          <div className="min-w-0 flex-1 space-y-0.5">
            <p className="text-xs font-medium text-foreground">Restart local engine</p>
            <p className="text-[11px] text-muted-foreground">
              {restartNote ??
                updateStatus?.restartBlockedReason ??
                (isReadyToRestart
                  ? 'Update installed — restart now to run the new version.'
                  : 'Required after changing feature switches, search backend, or E2B sandbox.')}
            </p>
          </div>
          <Button
            size="sm"
            variant={isReadyToRestart ? 'default' : 'outline'}
            disabled={restarting || Boolean(updateStatus?.restartBlockedReason && !getDesktopBridge())}
            onClick={() => void handleRestart()}
          >
            <RotateCw className={cn('h-3.5 w-3.5', restarting && 'animate-spin')} />
            {restarting ? 'Restarting…' : 'Restart now'}
          </Button>
        </div>

        {updateStatus?.updateLog && updateStatus.updateLog.trim().length > 0 && (
          <div className="space-y-1.5 p-4">
            <p className="text-xs font-medium text-muted-foreground">Update log</p>
            <pre className="max-h-44 overflow-auto rounded-lg border border-border bg-[var(--code-bg)] p-3 font-mono text-[11px] leading-relaxed text-foreground whitespace-pre-wrap break-words">
              {updateStatus.updateLog}
            </pre>
          </div>
        )}
      </section>

      {/* Clean environment table with copyable truncated paths */}
      {systemInfo && (
        <section className="overflow-hidden rounded-xl border border-border bg-card">
          <div className="border-b border-border bg-muted/35 px-4 py-2 text-xs font-medium text-muted-foreground">
            Host environment
          </div>
          <dl className="divide-y divide-border/60 text-xs">
            <div className="grid grid-cols-[130px_1fr] items-center gap-3 px-4 py-2.5">
              <dt className="text-muted-foreground">Platform</dt>
              <dd className="font-mono text-foreground">{systemInfo.platform}</dd>
            </div>
            <div className="grid grid-cols-[130px_1fr] items-center gap-3 px-4 py-2.5">
              <dt className="text-muted-foreground">OS confinement</dt>
              <dd className="text-foreground">
                {systemInfo.confinementSupported ? 'Linux Landlock' : 'Not supported on this OS'}
              </dd>
            </div>
            <div className="grid grid-cols-[130px_1fr] items-center gap-3 px-4 py-2.5">
              <dt className="text-muted-foreground">Terminals</dt>
              <dd className="text-foreground">{systemInfo.terminalSupported ? 'PTY supported' : 'Unavailable on Windows'}</dd>
            </div>
            <div className="grid grid-cols-[130px_1fr_auto] items-center gap-3 px-4 py-2">
              <dt className="text-muted-foreground">Settings file</dt>
              <dd className="min-w-0 truncate font-mono text-foreground" title={systemInfo.settingsFilePath}>
                {systemInfo.settingsFilePath}
              </dd>
              <Button
                size="icon-sm"
                variant="ghost"
                aria-label="Copy settings path"
                onClick={() => copyPath('settings', systemInfo.settingsFilePath)}
              >
                {copiedKey === 'settings' ? (
                  <Check className="h-3.5 w-3.5 text-success" />
                ) : (
                  <Copy className="h-3.5 w-3.5 text-muted-foreground" />
                )}
              </Button>
            </div>
            <div className="grid grid-cols-[130px_1fr_auto] items-center gap-3 px-4 py-2">
              <dt className="text-muted-foreground">Data directory</dt>
              <dd className="min-w-0 truncate font-mono text-foreground" title={systemInfo.dataDirectory}>
                {systemInfo.dataDirectory}
              </dd>
              <Button
                size="icon-sm"
                variant="ghost"
                aria-label="Copy data directory path"
                onClick={() => copyPath('data', systemInfo.dataDirectory)}
              >
                {copiedKey === 'data' ? (
                  <Check className="h-3.5 w-3.5 text-success" />
                ) : (
                  <Copy className="h-3.5 w-3.5 text-muted-foreground" />
                )}
              </Button>
            </div>
          </dl>
        </section>
      )}
    </div>
  );
}
