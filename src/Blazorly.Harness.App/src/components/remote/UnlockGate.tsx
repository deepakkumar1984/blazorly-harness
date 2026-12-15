import { useEffect, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, KeyRound, Laptop, Loader2, QrCode, Server, ShieldCheck } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { AuthStatusResponse, DeviceApprovalStartResponse } from '@/api/types';
import { DepthOutlineButton, SegmentedToggleButton, ThreeDButton } from '@/components/opensource-ui';
import { BrandMark } from '@/components/ui/brand-mark';
import { Input } from '@/components/ui/input';
import { getActiveEnvironmentTarget, useEnvironmentStore } from '@/stores/environments';

function guessDeviceLabel(): { name: string; platform: string } {
  const ua = navigator.userAgent || '';
  if (/iPhone|iPad|iPod/i.test(ua)) return { name: 'iPhone / iPad (Web)', platform: 'ios-web' };
  if (/Android/i.test(ua)) return { name: 'Android (Web)', platform: 'android-web' };
  if (/Electron/i.test(ua)) return { name: 'Blazorly Desktop', platform: 'desktop' };
  if (/Mac/i.test(ua)) return { name: 'Mac Browser', platform: 'macos-web' };
  if (/Win/i.test(ua)) return { name: 'Windows Browser', platform: 'windows-web' };
  return { name: 'Linux Browser', platform: 'linux-web' };
}

export function UnlockGate({ children }: { children: React.ReactNode }) {
  const queryClient = useQueryClient();
  const authRequired = useEnvironmentStore((s) => s.authRequired);
  const activeEnvironmentId = useEnvironmentStore((s) => s.activeEnvironmentId);
  const setActiveEnvironment = useEnvironmentStore((s) => s.setActiveEnvironment);
  const setLocalOriginToken = useEnvironmentStore((s) => s.setLocalOriginToken);
  const upsertEnvironment = useEnvironmentStore((s) => s.upsertEnvironment);
  const setAuthRequired = useEnvironmentStore((s) => s.setAuthRequired);

  const [bootChecking, setBootChecking] = useState(true);
  const [hostMeta, setHostMeta] = useState<AuthStatusResponse | null>(null);
  const [tab, setTab] = useState<'code' | 'approve' | 'token'>('code');
  const [pairingCode, setPairingCode] = useState('');
  const [accessToken, setAccessToken] = useState('');
  const [deviceName, setDeviceName] = useState(() => guessDeviceLabel().name);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pendingApproval, setPendingApproval] = useState<DeviceApprovalStartResponse | null>(null);
  const handledUrlParamsRef = useRef(false);

  // Handle `?pair=`, `?token=`, or Desktop `?pair_deeplink=` once at startup
  useEffect(() => {
    if (handledUrlParamsRef.current) return;
    handledUrlParamsRef.current = true;

    const run = async () => {
      const url = new URL(window.location.href);
      const pairParam = url.searchParams.get('pair');
      const tokenParam = url.searchParams.get('token');
      const deepLinkParam = url.searchParams.get('pair_deeplink');

      if (pairParam || tokenParam || deepLinkParam) {
        url.searchParams.delete('pair');
        url.searchParams.delete('token');
        url.searchParams.delete('pair_deeplink');
        window.history.replaceState({}, '', url.pathname + (url.search ? url.search : '') + url.hash);
      }

      const dev = guessDeviceLabel();

      // 1. Desktop `blazorly://pair?url=...&code=...` deep link
      if (deepLinkParam) {
        try {
          const parsedLink = new URL(deepLinkParam);
          const remoteBase = parsedLink.searchParams.get('url');
          const code = parsedLink.searchParams.get('code');
          if (remoteBase && code) {
            const unlocked = await api.unlockHost(
              { pairingCode: code, deviceName: dev.name, platform: dev.platform },
              remoteBase,
            );
            const envId = `direct:${unlocked.environmentId}`;
            upsertEnvironment({
              id: envId,
              name: unlocked.machineName || remoteBase,
              baseUrl: remoteBase,
              token: unlocked.token,
              platform: unlocked.platform,
              version: unlocked.version,
              via: 'direct',
              online: true,
            });
            setActiveEnvironment(envId);
            await queryClient.resetQueries();
            toast.success(`Paired with ${unlocked.machineName}`);
            setBootChecking(false);
            return;
          }
        } catch (err) {
          toast.error(err instanceof Error ? err.message : 'Failed to pair from deep link');
        }
      }

      // 2. Same-origin QR `?pair=<code>` or `?token=<token>`
      if (pairParam || tokenParam) {
        try {
          const unlocked = await api.unlockHost(
            pairParam
              ? { pairingCode: pairParam, deviceName: dev.name, platform: dev.platform }
              : { token: tokenParam!, deviceName: dev.name, platform: dev.platform },
            '',
          );
          setLocalOriginToken(unlocked.token);
          setActiveEnvironment('local');
          setAuthRequired(false);
          await queryClient.resetQueries();
          toast.success(`Signed in to ${unlocked.machineName}`);
          setBootChecking(false);
          return;
        } catch (err) {
          setError(err instanceof Error ? err.message : 'Could not redeem pairing link.');
          setAuthRequired(true);
          setBootChecking(false);
          return;
        }
      }

      // 3. Normal boot auth status check
      try {
        const status = await api.getAuthStatus();
        setHostMeta(status);
        if (!status.authorized) {
          setAuthRequired(true);
        }
      } catch {
        // Relay or transient network state will surface per query
      } finally {
        setBootChecking(false);
      }
    };

    void run();
  }, [queryClient, setActiveEnvironment, setAuthRequired, setLocalOriginToken, upsertEnvironment]);

  // Refresh host metadata whenever UnlockGate opens
  useEffect(() => {
    if (!authRequired) {
      setPendingApproval(null);
      return;
    }
    api
      .getAuthStatus()
      .then(setHostMeta)
      .catch(() => setHostMeta(null));
  }, [authRequired, activeEnvironmentId]);

  // Poll pending 6-digit approval request
  useEffect(() => {
    if (!pendingApproval || !authRequired) return;
    let cancelled = false;
    const target = getActiveEnvironmentTarget();
    const explicitBase = target.isRemote ? target.baseUrl : '';

    const timer = window.setInterval(async () => {
      if (cancelled) return;
      try {
        const res = await api.pollDeviceApproval(
          { requestId: pendingApproval.requestId, pollSecret: pendingApproval.pollSecret },
          explicitBase,
        );
        if (res.status === 'approved' && res.token) {
          if (target.isRemote) {
            upsertEnvironment({
              id: target.id,
              name: res.machineName || target.name,
              baseUrl: target.baseUrl,
              token: res.token,
              platform: res.platform,
              version: res.version,
              via: target.via === 'relay' ? 'relay' : 'direct',
              online: true,
            });
          } else {
            setLocalOriginToken(res.token);
          }
          setPendingApproval(null);
          setAuthRequired(false);
          await queryClient.resetQueries();
          toast.success(`Device approved on ${res.machineName}`);
        } else if (res.status === 'denied' || res.status === 'expired') {
          setPendingApproval(null);
          setError(res.status === 'denied' ? 'Approval was declined on the host.' : 'Approval code expired.');
        }
      } catch {
        // retry on next tick
      }
    }, 2000);

    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [pendingApproval, authRequired, queryClient, setAuthRequired, setLocalOriginToken, upsertEnvironment]);

  const handleSubmitUnlock = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setBusy(true);
    const target = getActiveEnvironmentTarget();
    const explicitBase = target.isRemote ? target.baseUrl : '';
    const dev = guessDeviceLabel();

    try {
      const unlocked = await api.unlockHost(
        tab === 'code'
          ? { pairingCode: pairingCode.trim(), deviceName: deviceName.trim() || dev.name, platform: dev.platform }
          : { token: accessToken.trim(), deviceName: deviceName.trim() || dev.name, platform: dev.platform },
        explicitBase,
      );

      if (target.isRemote) {
        upsertEnvironment({
          id: target.id,
          name: unlocked.machineName || target.name,
          baseUrl: target.baseUrl,
          token: unlocked.token,
          platform: unlocked.platform,
          version: unlocked.version,
          via: target.via === 'relay' ? 'relay' : 'direct',
          online: true,
        });
      } else {
        setLocalOriginToken(unlocked.token);
      }

      setAuthRequired(false);
      setPairingCode('');
      setAccessToken('');
      await queryClient.resetQueries();
      toast.success(`Connected to ${unlocked.machineName}`);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Authentication failed.');
    } finally {
      setBusy(false);
    }
  };

  const handleStartApproval = async () => {
    setError(null);
    setBusy(true);
    const target = getActiveEnvironmentTarget();
    const explicitBase = target.isRemote ? target.baseUrl : '';
    const dev = guessDeviceLabel();
    try {
      const started = await api.requestDeviceApproval(
        { deviceName: deviceName.trim() || dev.name, platform: dev.platform },
        explicitBase,
      );
      setPendingApproval(started);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Could not request device approval.');
    } finally {
      setBusy(false);
    }
  };

  if (bootChecking) {
    return (
      <div className="flex h-[100dvh] w-screen items-center justify-center bg-background text-foreground">
        <div className="flex items-center gap-2.5 text-xs text-neutral-500">
          <Loader2 className="h-4 w-4 animate-spin" />
          <span>Connecting to Blazorly…</span>
        </div>
      </div>
    );
  }

  if (!authRequired) {
    return <>{children}</>;
  }

  const target = getActiveEnvironmentTarget();

  return (
    <div className="flex min-h-[100dvh] w-screen items-center justify-center bg-background p-4 text-foreground">
      <div className="w-full max-w-md overflow-hidden rounded-2xl border border-neutral-200 bg-white shadow-[var(--shadow-lg)]">
        <div className="border-b border-neutral-100 bg-neutral-50/70 px-6 py-5">
          <div className="flex items-center gap-2.5">
            <BrandMark size={24} />
            <div>
              <h1 className="text-base font-semibold tracking-tight text-neutral-900">
                Pair with {hostMeta?.machineName ?? target.name}
              </h1>
              <p className="text-xs text-neutral-500">
                {hostMeta ? `${hostMeta.platform} · ${hostMeta.version}` : target.baseUrl || window.location.origin}
              </p>
            </div>
          </div>
        </div>

        <div className="space-y-4 p-6">
          <div>
            <label className="mb-1.5 block text-xs font-medium text-neutral-600">This device name</label>
            <Input
              value={deviceName}
              onChange={(e) => setDeviceName(e.target.value)}
              placeholder="My Laptop / iPhone"
            />
          </div>

          <SegmentedToggleButton
            aria-label="Unlock method"
            size="xs"
            fullWidth
            value={tab}
            onValueChange={(v) => {
              setTab(v as 'code' | 'approve' | 'token');
              setError(null);
            }}
            options={[
              { value: 'code', label: 'Pair code', icon: <QrCode className="h-3 w-3" /> },
              { value: 'approve', label: 'Approve', icon: <ShieldCheck className="h-3 w-3" /> },
              { value: 'token', label: 'Token', icon: <KeyRound className="h-3 w-3" /> },
            ]}
          />

          {tab === 'approve' ? (
            <div className="space-y-3 pt-1">
              {pendingApproval ? (
                <div className="rounded-xl border border-neutral-200 bg-neutral-50 p-4 text-center space-y-2">
                  <p className="text-xs text-neutral-500">Approve this code on the host UI or terminal:</p>
                  <p className="font-mono text-2xl font-bold tracking-widest text-neutral-900">
                    {pendingApproval.userCode}
                  </p>
                  <p className="font-mono text-[0.6875rem] text-neutral-500">
                    blazorly devices approve {pendingApproval.userCode}
                  </p>
                  <div className="flex items-center justify-center gap-1.5 pt-1 text-xs text-neutral-500">
                    <Loader2 className="h-3.5 w-3.5 animate-spin" />
                    <span>Waiting for host approval…</span>
                  </div>
                </div>
              ) : (
                <div className="space-y-3">
                  <p className="text-xs leading-relaxed text-neutral-500">
                    Generate a 6-digit code and approve it from an already signed-in window or by running{' '}
                    <code className="rounded bg-neutral-100 px-1 py-0.5 font-mono text-[0.6875rem]">
                      blazorly devices approve &lt;code&gt;
                    </code>{' '}
                    on the remote machine.
                  </p>
                  <ThreeDButton className="w-full" disabled={busy} onClick={() => void handleStartApproval()}>
                    {busy ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Laptop className="h-3.5 w-3.5" />}
                    Request 6-digit approval code
                  </ThreeDButton>
                </div>
              )}
            </div>
          ) : (
            <form onSubmit={(e) => void handleSubmitUnlock(e)} className="space-y-3 pt-1">
              {tab === 'code' ? (
                <div className="space-y-1.5">
                  <label className="block text-xs font-medium text-neutral-600">
                    6-digit code (run <code className="font-mono">blazorly pair</code> on the host)
                  </label>
                  <Input
                    value={pairingCode}
                    onChange={(e) => setPairingCode(e.target.value)}
                    placeholder="842-910"
                    className="text-center font-mono text-base tracking-widest"
                    autoFocus
                  />
                </div>
              ) : (
                <div className="space-y-1.5">
                  <label className="block text-xs font-medium text-neutral-600">Host or device access token</label>
                  <Input
                    type="password"
                    value={accessToken}
                    onChange={(e) => setAccessToken(e.target.value)}
                    placeholder="Paste access token…"
                    className="font-mono text-xs"
                    autoFocus
                  />
                </div>
              )}

              <ThreeDButton
                type="submit"
                className="w-full"
                disabled={busy || (tab === 'code' ? !pairingCode.trim() : !accessToken.trim())}
              >
                {busy ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <CheckCircle2 className="h-3.5 w-3.5" />}
                {busy ? 'Verifying…' : 'Pair & connect'}
              </ThreeDButton>
            </form>
          )}

          {error && (
            <div className="rounded-xl border border-[var(--danger-border)] bg-[var(--danger-soft)] px-3 py-2 text-xs text-[var(--danger-text)]">
              {error}
            </div>
          )}

          {target.isRemote && (
            <div className="border-t border-neutral-100 pt-3">
              <DepthOutlineButton
                size="sm"
                className="w-full"
                onClick={async () => {
                  setActiveEnvironment('local');
                  setAuthRequired(false);
                  await queryClient.resetQueries();
                }}
              >
                <Server className="h-3.5 w-3.5" />
                Switch back to local machine
              </DepthOutlineButton>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}
