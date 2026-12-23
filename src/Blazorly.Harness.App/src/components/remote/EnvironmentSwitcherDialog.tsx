import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import {
  Check,
  Cloud,
  Globe,
  Laptop,
  Link2,
  Loader2,
  LogOut,
  RefreshCw,
  Server,
  Trash2,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { DepthOutlineButton, SegmentedToggleButton, ThreeDButton } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Dialog, DialogContent, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { parsePairingInput } from '@/lib/pairing-link';
import { cn } from '@/lib/utils';
import { useEnvironmentStore } from '@/stores/environments';

interface EnvironmentSwitcherDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
}

export function EnvironmentSwitcherDialog({ open, onOpenChange }: EnvironmentSwitcherDialogProps) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();

  const activeEnvironmentId = useEnvironmentStore((s) => s.activeEnvironmentId);
  const environments = useEnvironmentStore((s) => s.environments);
  const relayAccount = useEnvironmentStore((s) => s.relayAccount);
  const setActiveEnvironment = useEnvironmentStore((s) => s.setActiveEnvironment);
  const upsertEnvironment = useEnvironmentStore((s) => s.upsertEnvironment);
  const removeEnvironment = useEnvironmentStore((s) => s.removeEnvironment);
  const setRelayAccount = useEnvironmentStore((s) => s.setRelayAccount);
  const mergeRelayEnvironments = useEnvironmentStore((s) => s.mergeRelayEnvironments);

  const [addMode, setAddMode] = useState<'none' | 'relay' | 'direct'>('none');
  const [syncing, setSyncing] = useState(false);

  // Relay login form
  const [relayAuthMode, setRelayAuthMode] = useState<'login' | 'register'>('login');
  const [relayUrl, setRelayUrl] = useState(relayAccount?.relayUrl ?? '');
  const [email, setEmail] = useState(relayAccount?.email ?? '');
  const [password, setPassword] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [relayBusy, setRelayBusy] = useState(false);

  // Direct pair form
  const [directUrl, setDirectUrl] = useState('');
  const [directAuthKind, setDirectAuthKind] = useState<'code' | 'token'>('code');
  const [directSecret, setDirectSecret] = useState('');
  const [directBusy, setDirectBusy] = useState(false);
  const [directError, setDirectError] = useState<string | null>(null);

  const syncRelay = useCallback(async () => {
    if (!relayAccount) return;
    setSyncing(true);
    try {
      const res = await api.relayListEnvironments(relayAccount.relayUrl, relayAccount.token);
      mergeRelayEnvironments(res.environments, relayAccount.token);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to sync relay environments');
    } finally {
      setSyncing(false);
    }
  }, [relayAccount, mergeRelayEnvironments]);

  useEffect(() => {
    if (open && relayAccount) {
      void syncRelay();
    }
  }, [open, relayAccount, syncRelay]);

  const handleSelectEnvironment = async (id: string) => {
    if (id === activeEnvironmentId) {
      onOpenChange(false);
      return;
    }
    setActiveEnvironment(id);
    await queryClient.resetQueries();
    navigate('/');
    onOpenChange(false);
    const chosen = id === 'local' ? 'This machine' : environments.find((e) => e.id === id)?.name ?? id;
    toast.success(`Switched to ${chosen}`);
  };

  const handleRelaySubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!relayUrl.trim() || !email.trim() || !password) return;
    setRelayBusy(true);
    try {
      const cleanUrl = relayUrl.trim().replace(/\/+$/, '');
      const auth = await api.relayAuthenticate(cleanUrl, {
        email: email.trim(),
        password,
        displayName: displayName.trim() || undefined,
        mode: relayAuthMode,
      });
      setRelayAccount({
        relayUrl: cleanUrl,
        token: auth.token,
        email: auth.account.email,
        displayName: auth.account.displayName,
      });
      const envRes = await api.relayListEnvironments(cleanUrl, auth.token);
      mergeRelayEnvironments(envRes.environments, auth.token);
      setPassword('');
      setAddMode('none');
      toast.success(`Synced ${envRes.environments.length} machine(s) from Blazorly Connect`);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Relay sign-in failed');
    } finally {
      setRelayBusy(false);
    }
  };

  const handleDirectSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setDirectError(null);
    const target = parsePairingInput(directUrl);
    if (!target) {
      const message = 'Enter a host URL such as http://192.168.1.20:5080, or paste a complete pairing link.';
      setDirectError(message);
      toast.error(message);
      return;
    }

    let credential = directSecret.trim();
    let useToken = directAuthKind === 'token';
    if (!credential) {
      if (target.pairingCode) {
        credential = target.pairingCode;
        useToken = false;
      } else if (target.token) {
        credential = target.token;
        useToken = true;
      }
    }
    if (!credential) {
      const message = useToken
        ? 'Paste the access token, or include it in a complete pairing link.'
        : 'Enter the 6-digit code, or paste a complete pairing link.';
      setDirectError(message);
      toast.error(message);
      return;
    }

    setDirectBusy(true);
    try {
      const unlocked = await api.unlockHost(
        useToken
          ? { token: credential, deviceName: 'Blazorly Client', platform: 'desktop-web' }
          : { pairingCode: credential, deviceName: 'Blazorly Client', platform: 'desktop-web' },
        target.baseUrl,
      );
      if (!unlocked || typeof unlocked.environmentId !== 'string' || typeof unlocked.token !== 'string') {
        throw new Error('That URL did not return a Blazorly pairing response. Check that it points to the Blazorly host.');
      }

      const envId = `direct:${unlocked.environmentId}`;
      upsertEnvironment({
        id: envId,
        name: unlocked.machineName || target.name || target.baseUrl,
        baseUrl: target.baseUrl,
        token: unlocked.token,
        platform: unlocked.platform,
        version: unlocked.version,
        via: 'direct',
        online: true,
      });
      setDirectSecret('');
      setDirectUrl('');
      setAddMode('none');
      await handleSelectEnvironment(envId);
    } catch (err) {
      const message = err instanceof TypeError
        ? `Could not reach ${target.baseUrl}. Check that it is reachable from this device and Blazorly is running.`
        : err instanceof Error ? err.message : 'Could not pair with remote machine';
      setDirectError(message);
      toast.error(message);
    } finally {
      setDirectBusy(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle className="flex items-center justify-between gap-2 pr-6">
            <span>Connected Machines</span>
            {relayAccount && (
              <DepthOutlineButton size="xs" disabled={syncing} onClick={() => void syncRelay()}>
                <RefreshCw className={cn('h-3 w-3', syncing && 'animate-spin')} />
                Sync
              </DepthOutlineButton>
            )}
          </DialogTitle>
        </DialogHeader>

        <div className="space-y-4">
          {/* Active & saved machines list */}
          <div className="max-h-64 space-y-1.5 overflow-y-auto pr-0.5">
            {/* Local / Current host */}
            <button
              type="button"
              onClick={() => void handleSelectEnvironment('local')}
              className={cn(
                'flex w-full cursor-pointer items-center justify-between gap-3 rounded-xl border px-3 py-2.5 text-left transition-colors',
                activeEnvironmentId === 'local'
                  ? 'border-primary bg-neutral-50 text-neutral-900'
                  : 'border-neutral-200 bg-white hover:bg-neutral-50',
              )}
            >
              <div className="flex min-w-0 items-center gap-2.5">
                <Laptop className="h-4 w-4 shrink-0 text-neutral-500" />
                <div className="min-w-0">
                  <div className="flex items-center gap-2">
                    <span className="truncate text-xs font-semibold text-neutral-900">This host (Local)</span>
                    <Badge variant="outline" className="text-[0.625rem]">
                      origin
                    </Badge>
                  </div>
                  <p className="truncate font-mono text-[0.6875rem] text-neutral-500">{window.location.origin}</p>
                </div>
              </div>
              {activeEnvironmentId === 'local' && <Check className="h-4 w-4 shrink-0 text-primary-text" />}
            </button>

            {environments.map((env) => {
              const isSelected = activeEnvironmentId === env.id;
              const isOnline = env.via === 'direct' ? true : Boolean(env.online);
              return (
                <div
                  key={env.id}
                  className={cn(
                    'flex items-center justify-between gap-2 rounded-xl border px-3 py-2.5 transition-colors',
                    isSelected
                      ? 'border-primary bg-neutral-50 text-neutral-900'
                      : 'border-neutral-200 bg-white hover:bg-neutral-50',
                  )}
                >
                  <button
                    type="button"
                    onClick={() => void handleSelectEnvironment(env.id)}
                    className="flex min-w-0 flex-1 cursor-pointer items-center gap-2.5 text-left"
                  >
                    <Server className="h-4 w-4 shrink-0 text-neutral-500" />
                    <div className="min-w-0 flex-1">
                      <div className="flex flex-wrap items-center gap-1.5">
                        <span
                          className={cn(
                            'h-2 w-2 shrink-0 rounded-full',
                            isOnline ? 'bg-emerald-500' : 'bg-neutral-300',
                          )}
                          title={isOnline ? 'Online' : 'Offline'}
                        />
                        <span className="truncate text-xs font-semibold text-neutral-900">{env.name}</span>
                        <Badge variant="secondary" className="text-[0.625rem]">
                          {env.via === 'relay' ? 'Relay' : 'Direct'}
                        </Badge>
                        {env.version && (
                          <span className="font-mono text-[0.625rem] text-neutral-400">{env.version}</span>
                        )}
                      </div>
                      <p className="truncate font-mono text-[0.6875rem] text-neutral-500">
                        {env.platform ? `${env.platform} · ` : ''}
                        {env.lanUrl || env.baseUrl}
                      </p>
                    </div>
                  </button>

                  <div className="flex shrink-0 items-center gap-1">
                    {isSelected && <Check className="h-4 w-4 text-primary-text" />}
                    {env.via === 'direct' && (
                      <button
                        type="button"
                        onClick={() => removeEnvironment(env.id)}
                        title="Remove saved host"
                        className="flex h-7 w-7 cursor-pointer items-center justify-center rounded-md text-neutral-400 hover:bg-[var(--danger-soft)] hover:text-[var(--danger-text)]"
                      >
                        <Trash2 className="h-3.5 w-3.5" />
                      </button>
                    )}
                  </div>
                </div>
              );
            })}
          </div>

          {/* Relay account strip */}
          {relayAccount && (
            <div className="flex items-center justify-between gap-2 rounded-xl border border-neutral-200 bg-neutral-50 px-3 py-2 text-xs">
              <div className="min-w-0">
                <span className="font-medium text-neutral-900">{relayAccount.email}</span>
                <span className="ml-2 font-mono text-[0.6875rem] text-neutral-500">{relayAccount.relayUrl}</span>
              </div>
              <button
                type="button"
                onClick={() => {
                  setRelayAccount(null);
                  toast.info('Signed out of Blazorly Connect');
                }}
                className="inline-flex shrink-0 cursor-pointer items-center gap-1 rounded-md px-2 py-1 text-[0.6875rem] font-medium text-neutral-500 hover:bg-neutral-200/70 hover:text-neutral-900"
              >
                <LogOut className="h-3 w-3" />
                Sign out
              </button>
            </div>
          )}

          {/* Action buttons / inline forms */}
          {addMode === 'none' ? (
            <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
              <DepthOutlineButton size="sm" onClick={() => setAddMode('relay')}>
                <Cloud className="h-3.5 w-3.5" />
                {relayAccount ? 'Switch Relay Account' : 'Sign in with Relay'}
              </DepthOutlineButton>
              <ThreeDButton
                size="sm"
                onClick={() => {
                  setDirectError(null);
                  setAddMode('direct');
                }}
              >
                <Link2 className="h-3.5 w-3.5" />
                Connect Direct / Tailscale
              </ThreeDButton>
            </div>
          ) : addMode === 'relay' ? (
            <form onSubmit={(e) => void handleRelaySubmit(e)} className="space-y-3 rounded-xl border border-neutral-200 bg-neutral-50 p-3.5">
              <div className="flex items-center justify-between">
                <span className="text-xs font-semibold text-neutral-900">Blazorly Connect Relay</span>
                <SegmentedToggleButton
                  aria-label="Relay auth mode"
                  size="xs"
                  value={relayAuthMode}
                  onValueChange={(v) => setRelayAuthMode(v as 'login' | 'register')}
                  options={[
                    { value: 'login', label: 'Sign in' },
                    { value: 'register', label: 'Create' },
                  ]}
                />
              </div>

              <Input
                value={relayUrl}
                onChange={(e) => setRelayUrl(e.target.value)}
                placeholder="https://connect.yourdomain.com (or http://host:5090)"
                required
              />
              {relayAuthMode === 'register' && (
                <Input
                  value={displayName}
                  onChange={(e) => setDisplayName(e.target.value)}
                  placeholder="Display name"
                />
              )}
              <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                <Input
                  type="email"
                  value={email}
                  onChange={(e) => setEmail(e.target.value)}
                  placeholder="you@example.com"
                  required
                />
                <Input
                  type="password"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  placeholder="Password"
                  required
                />
              </div>

              <div className="flex justify-end gap-2">
                <DepthOutlineButton size="xs" type="button" onClick={() => setAddMode('none')}>
                  Cancel
                </DepthOutlineButton>
                <ThreeDButton size="xs" type="submit" disabled={relayBusy}>
                  {relayBusy ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Globe className="h-3.5 w-3.5" />}
                  {relayAuthMode === 'register' ? 'Create & Sync' : 'Sign in & Sync'}
                </ThreeDButton>
              </div>
            </form>
          ) : (
            <form onSubmit={(e) => void handleDirectSubmit(e)} className="space-y-3 rounded-xl border border-neutral-200 bg-neutral-50 p-3.5">
              <div className="flex items-center justify-between">
                <span className="text-xs font-semibold text-neutral-900">Direct / Tailscale Host</span>
                <SegmentedToggleButton
                  aria-label="Direct credential type"
                  size="xs"
                  value={directAuthKind}
                  onValueChange={(v) => {
                    setDirectAuthKind(v as 'code' | 'token');
                    setDirectError(null);
                  }}
                  options={[
                    { value: 'code', label: '6-digit code' },
                    { value: 'token', label: 'Access token' },
                  ]}
                />
              </div>

              <Input
                value={directUrl}
                onChange={(e) => {
                  setDirectUrl(e.target.value);
                  setDirectError(null);
                }}
                placeholder="http://100.x.y.z:5080 or paste a pairing link"
                required
              />
              <Input
                type={directAuthKind === 'token' ? 'password' : 'text'}
                value={directSecret}
                onChange={(e) => {
                  setDirectSecret(e.target.value);
                  setDirectError(null);
                }}
                placeholder={directAuthKind === 'code' ? '842-910 (from `blazorly pair`)' : 'Paste host or device token'}
                className="font-mono"
              />
              <p className="text-[0.6875rem] leading-relaxed text-neutral-500">
                A pairing code is single-use. You can leave the code empty after pasting a complete pairing link.
              </p>
              {directError && (
                <div
                  role="alert"
                  className="rounded-lg border border-[var(--danger-border)] bg-[var(--danger-soft)] px-2.5 py-2 text-xs text-[var(--danger-text)]"
                >
                  {directError}
                </div>
              )}

              <div className="flex justify-end gap-2">
                <DepthOutlineButton size="xs" type="button" onClick={() => setAddMode('none')}>
                  Cancel
                </DepthOutlineButton>
                <ThreeDButton size="xs" type="submit" disabled={directBusy}>
                  {directBusy ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Link2 className="h-3.5 w-3.5" />}
                  Pair & Connect
                </ThreeDButton>
              </div>
            </form>
          )}
        </div>
      </DialogContent>
    </Dialog>
  );
}
