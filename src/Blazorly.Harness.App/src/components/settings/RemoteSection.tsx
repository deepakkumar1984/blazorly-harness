import { useCallback, useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Check,
  CheckCircle2,
  ChevronDown,
  ChevronRight,
  Cloud,
  Download,
  Eye,
  FileText,
  Globe,
  KeyRound,
  Loader2,
  Play,
  QrCode,
  RefreshCw,
  RotateCcw,
  RotateCw,
  Save,
  Server,
  ShieldCheck,
  Smartphone,
  Sparkles,
  Square,
  Trash2,
  Wifi,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { PairingInviteResponse } from '@/api/types';
import { CopyButton, DepthOutlineButton, SegmentedToggleButton, ThreeDButton } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Dialog, DialogContent, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { getDesktopBridge } from '@/lib/desktop';
import { cn, formatRelativeTime } from '@/lib/utils';

type ConnectionPath = 'wifi' | 'domain' | 'sync';
type DomainOwnership = 'free' | 'own';
type OwnDomainMethod = 'cloudflare' | 'tailscale' | 'vps';

export function RemoteSection() {
  const queryClient = useQueryClient();

  const { data: status, refetch } = useQuery({
    queryKey: ['remote-status'],
    queryFn: api.getRemoteStatus,
    refetchInterval: 4000,
  });

  // Top-level "Pick ONE way to connect" choice
  const [path, setPath] = useState<ConnectionPath>('wifi');
  const [initialized, setInitialized] = useState(false);

  // Background service state
  const [daemonHost, setDaemonHost] = useState('0.0.0.0');
  const [daemonPort, setDaemonPort] = useState('5080');
  const [daemonBusy, setDaemonBusy] = useState<string | null>(null);

  // Domain / Internet path state
  const [domainOwnership, setDomainOwnership] = useState<DomainOwnership>('free');
  const [ownDomainMethod, setOwnDomainMethod] = useState<OwnDomainMethod>('cloudflare');
  const [domainInput, setDomainInput] = useState('');
  const [cfTokenInput, setCfTokenInput] = useState('');
  const [caddyEmail, setCaddyEmail] = useState('');
  const [showVpsConfigs, setShowVpsConfigs] = useState(false);
  const [editingDomain, setEditingDomain] = useState(false);
  const [domainBusyLabel, setDomainBusyLabel] = useState<string | null>(null);

  // Auto-generated QR invite state
  const [selectedWifiUrl, setSelectedWifiUrl] = useState('');
  const [invite, setInvite] = useState<PairingInviteResponse | null>(null);
  const [inviteUrlKey, setInviteUrlKey] = useState<string | null>(null);
  const [loadingInvite, setLoadingInvite] = useState(false);
  const [inviteError, setInviteError] = useState<string | null>(null);
  const [remoteEnabling, setRemoteEnabling] = useState(false);
  const desktopBridge = getDesktopBridge();
  // Older desktop shells don't have the remote-listener IPC yet; fall back to the
  // background-service path rather than offering a button that cannot work.
  const desktopCanManageRemote =
    typeof desktopBridge?.enableRemote === 'function' && typeof desktopBridge?.disableRemote === 'function';

  // Multi-PC Sync (Relay) state
  const [relayRole, setRelayRole] = useState<'connect' | 'host'>('connect');
  const [relayAuthMode, setRelayAuthMode] = useState<'login' | 'register'>('login');
  const [relayUrl, setRelayUrl] = useState('');
  const [relayEmail, setRelayEmail] = useState('');
  const [relayPassword, setRelayPassword] = useState('');
  const [relayPortInput, setRelayPortInput] = useState('5090');
  const [relayBusy, setRelayBusy] = useState(false);

  // Advanced collapsible section
  const [advancedOpen, setAdvancedOpen] = useState(false);
  const [machineNameDraft, setMachineNameDraft] = useState('');
  const [savingName, setSavingName] = useState(false);
  const [revealedToken, setRevealedToken] = useState<string | null>(null);
  const [rotatingToken, setRotatingToken] = useState(false);
  const [logViewer, setLogViewer] = useState<{ title: string; output: string } | null>(null);

  // Hydrate initial selection intelligently based on what's already configured
  useEffect(() => {
    if (!status || initialized) return;
    setInitialized(true);
    setMachineNameDraft(status.machineName);
    setDaemonHost(status.daemon.host || '0.0.0.0');
    setDaemonPort(String(status.daemon.port || 5080));
    setRelayPortInput(String(status.domain.relayDaemonPort || 5090));
    if (status.relay.relayUrl) setRelayUrl(status.relay.relayUrl);
    if (status.domain.publicUrl) setDomainInput(status.domain.publicUrl);
    if (status.domain.caddyEmail) setCaddyEmail(status.domain.caddyEmail);

    const wifiEp =
      status.endpoints.find((e) => e.kind === 'lan') ??
      status.endpoints.find((e) => e.kind === 'tailscale') ??
      status.endpoints[0];
    if (wifiEp) setSelectedWifiUrl(wifiEp.url);

    if (status.domain.publicUrl) {
      setPath('domain');
      setDomainOwnership(status.domain.cloudflareMode === 'quick' ? 'free' : 'own');
      if (status.domain.mode === 'tailscale') setOwnDomainMethod('tailscale');
      else if (status.domain.mode === 'caddy' || status.domain.mode === 'custom') setOwnDomainMethod('vps');
      else setOwnDomainMethod('cloudflare');
    } else if (status.relay.configured) {
      setPath('sync');
    } else {
      setPath('wifi');
    }
  }, [status, initialized]);

  // Compute the active target URL for the QR code based on the chosen path
  const qrTargetUrl =
    path === 'domain'
      ? status?.domain.publicUrl || ''
      : selectedWifiUrl ||
        status?.endpoints.find((e) => e.kind === 'lan')?.url ||
        status?.endpoints.find((e) => e.kind === 'tailscale')?.url ||
        status?.endpoints[0]?.url ||
        '';

  const generateQrFor = useCallback(async (targetUrl: string) => {
    if (!targetUrl) return;
    setLoadingInvite(true);
    setInviteError(null);
    // Mark the URL as attempted before the request. If it fails, the auto-generation effect
    // must not immediately retry in a loop, and an invite for a previous URL must not remain
    // on screen. A changed URL or the explicit refresh button can try again.
    setInviteUrlKey(targetUrl);
    setInvite(null);
    try {
      const created = await api.createPairingInvite(targetUrl);
      setInvite(created);
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Could not generate a pairing code.';
      setInvite(null);
      setInviteError(message);
    } finally {
      setLoadingInvite(false);
    }
  }, []);

  // A loopback-only listener can never be reached at the LAN URL in the QR code — even when a
  // separately installed background service is running. In that case the QR is intentionally
  // withheld instead of handing out an invite that can only fail.
  const wifiNeedsRemoteEnable = path === 'wifi' && Boolean(status?.isLoopbackOnly);

  // Drop any invite/error from before the listener changed. When Wi-Fi access is later enabled
  // (possibly without a full page reload), the auto-generation effect can start fresh.
  useEffect(() => {
    if (!wifiNeedsRemoteEnable) return;
    setInvite(null);
    setInviteUrlKey(null);
    setInviteError(null);
  }, [wifiNeedsRemoteEnable]);

  // Automatically generate a fresh QR whenever user views Wi-Fi or a connected Domain!
  useEffect(() => {
    if (!qrTargetUrl) return;
    if (path !== 'wifi' && !(path === 'domain' && status?.domain.publicUrl)) return;
    if (wifiNeedsRemoteEnable) return;
    if (inviteUrlKey !== qrTargetUrl && !loadingInvite) {
      void generateQrFor(qrTargetUrl);
    }
  }, [
    qrTargetUrl,
    path,
    status?.domain.publicUrl,
    wifiNeedsRemoteEnable,
    inviteUrlKey,
    loadingInvite,
    generateQrFor,
  ]);

  // Enabling Wi-Fi access rebinds this app's own engine to the LAN. The desktop shell
  // restarts the engine with the same persisted host token, so existing sessions stay valid.
  const handleRemoteAccessToggle = async (enable: boolean) => {
    if (!desktopBridge || !desktopCanManageRemote || remoteEnabling) return;
    setRemoteEnabling(true);
    setInviteError(null);
    try {
      const res = enable ? await desktopBridge.enableRemote() : await desktopBridge.disableRemote();
      if (!res.ok) {
        const message =
          res.error ?? (enable ? 'Could not enable Wi-Fi access.' : 'Could not turn off Wi-Fi access.');
        setInviteError(message);
        toast.error(message);
        setRemoteEnabling(false);
        return;
      }
      // A restart replaces this page with the splash screen. Only refresh when no restart is needed.
      if (!res.restarting) {
        setRemoteEnabling(false);
        await refetch();
      }
    } catch (err) {
      const message = err instanceof Error ? err.message : 'Could not change Wi-Fi access.';
      setInviteError(message);
      toast.error(message);
      setRemoteEnabling(false);
    }
  };

  // ---- Background Service Actions ----
  const handleDaemonAction = async (action: 'install' | 'uninstall' | 'start' | 'stop' | 'restart' | 'logs') => {
    setDaemonBusy(action);
    try {
      const portNum = Number(daemonPort) || 5080;
      const res = await api.controlDaemon({ action, host: daemonHost, port: portNum });
      await refetch();
      await queryClient.invalidateQueries({ queryKey: ['remote-services'] });
      if (action === 'logs') {
        setLogViewer({ title: 'Background Service Logs', output: res.output });
      } else if (res.ok) {
        toast.success(
          action === 'install'
            ? 'Background mode is now on!'
            : action === 'uninstall'
              ? 'Background service uninstalled.'
              : res.output || `Service ${action} done`,
        );
      } else {
        toast.error(res.output || `Could not ${action} background service`);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : `Failed to ${action} service`);
    } finally {
      setDaemonBusy(null);
    }
  };

  // ---- One-Click Free HTTPS Link (auto-installs cloudflared if missing!) ----
  const handleOneClickFreeLink = async () => {
    try {
      if (!status?.domain.cloudflaredInstalled) {
        setDomainBusyLabel('Installing tunnel helper (one-time)…');
        const inst = await api.installCloudflared();
        if (!inst.ok) {
          toast.error(inst.message);
          return;
        }
      }
      setDomainBusyLabel('Creating your free HTTPS link…');
      const started = await api.startCloudflareTunnel({ cloudflareMode: 'quick' });
      await refetch();
      if (started.domain.publicUrl) {
        setDomainInput(started.domain.publicUrl);
        setEditingDomain(false);
        void generateQrFor(started.domain.publicUrl);
        toast.success('Free HTTPS link is live!');
      } else if (!started.ok) {
        toast.error(started.message);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not create HTTPS link');
    } finally {
      setDomainBusyLabel(null);
    }
  };

  // ---- One-Click Custom Domain via Cloudflare (auto-installs cloudflared if missing!) ----
  const handleConnectCloudflareDomain = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!domainInput.trim()) return;
    try {
      if (!status?.domain.cloudflaredInstalled) {
        setDomainBusyLabel('Installing tunnel helper (one-time)…');
        const inst = await api.installCloudflared();
        if (!inst.ok) {
          toast.error(inst.message);
          return;
        }
      }
      setDomainBusyLabel('Connecting your domain…');
      const started = await api.startCloudflareTunnel({
        cloudflareMode: 'token',
        publicUrl: domainInput.trim(),
        tunnelToken: cfTokenInput.trim() || undefined,
      });
      setCfTokenInput('');
      await refetch();
      if (started.ok) {
        setEditingDomain(false);
        if (started.domain.publicUrl) {
          setDomainInput(started.domain.publicUrl);
          void generateQrFor(started.domain.publicUrl);
        }
        toast.success(started.message);
      } else {
        toast.error(started.message);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not connect domain');
    } finally {
      setDomainBusyLabel(null);
    }
  };

  const handleDisconnectDomain = async () => {
    setDomainBusyLabel('Disconnecting domain…');
    try {
      if (status?.domain.mode === 'tailscale') {
        await api.configureTailscaleDomain({ action: 'disable' });
      } else {
        await api.stopCloudflareTunnel(true);
      }
      setDomainInput('');
      setEditingDomain(false);
      setInvite(null);
      setInviteUrlKey(null);
      await refetch();
      toast.info('Domain disconnected');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not disconnect domain');
    } finally {
      setDomainBusyLabel(null);
    }
  };

  const handleTailscale = async (funnel: boolean) => {
    setDomainBusyLabel(funnel ? 'Enabling public Tailscale Funnel…' : 'Enabling Tailscale HTTPS…');
    try {
      const res = await api.configureTailscaleDomain({ action: 'enable', funnel });
      await refetch();
      if (res.ok) {
        setEditingDomain(false);
        if (res.domain.publicUrl) void generateQrFor(res.domain.publicUrl);
        toast.success(res.message);
      } else {
        toast.error(res.message);
      }
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Tailscale setup failed');
    } finally {
      setDomainBusyLabel(null);
    }
  };

  const handleVpsDomain = async (useCaddy: boolean) => {
    if (!domainInput.trim()) return;
    setDomainBusyLabel(useCaddy ? 'Configuring Caddy HTTPS…' : 'Saving domain…');
    try {
      const res = useCaddy
        ? await api.configureCaddyDomain({
            domain: domainInput.trim(),
            email: caddyEmail.trim() || undefined,
            startManagedCaddy: true,
          })
        : await api.saveCustomDomain(domainInput.trim());
      await refetch();
      if (res.domain.publicUrl) {
        setDomainInput(res.domain.publicUrl);
        setEditingDomain(false);
        void generateQrFor(res.domain.publicUrl);
      }
      if (res.ok) toast.success(res.message);
      else toast.warning(res.message);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not configure domain');
    } finally {
      setDomainBusyLabel(null);
    }
  };

  const handleVerifyDomain = async () => {
    setDomainBusyLabel('Testing HTTPS connection…');
    try {
      const res = await api.verifyDomain();
      await refetch();
      if (res.ok) toast.success(res.message);
      else toast.error(res.message);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Verification failed');
    } finally {
      setDomainBusyLabel(null);
    }
  };

  // ---- Relay & Device Actions ----
  const handleLinkRelay = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!relayUrl.trim() || !relayEmail.trim() || !relayPassword) return;
    setRelayBusy(true);
    try {
      await api.loginHostToRelay({
        relayUrl: relayUrl.trim(),
        email: relayEmail.trim(),
        password: relayPassword,
        mode: relayAuthMode,
      });
      setRelayPassword('');
      await refetch();
      toast.success('This computer is now synced to your account!');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not sign in');
    } finally {
      setRelayBusy(false);
    }
  };

  const handleControlRelayDaemon = async (action: 'install' | 'uninstall') => {
    setRelayBusy(true);
    try {
      const res = await api.controlRelayDaemon(action, Number(relayPortInput) || 5090);
      await refetch();
      if (res.ok) toast.success(res.message);
      else toast.error(res.message);
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Relay service failed');
    } finally {
      setRelayBusy(false);
    }
  };

  const handleSaveName = async () => {
    if (!machineNameDraft.trim()) return;
    setSavingName(true);
    try {
      await api.updateRemoteSettings({ machineName: machineNameDraft.trim() });
      await refetch();
      await queryClient.invalidateQueries({ queryKey: ['system-info'] });
      toast.success('Computer name saved');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not save name');
    } finally {
      setSavingName(false);
    }
  };

  const daemon = status?.daemon;
  const domain = status?.domain;
  const wifiEndpoints = (status?.endpoints ?? []).filter((e) => e.kind === 'lan' || e.kind === 'tailscale');
  const displayInvite = !wifiNeedsRemoteEnable && inviteUrlKey === qrTargetUrl ? invite : null;
  const qrDataUri = displayInvite ? `data:image/svg+xml;utf8,${encodeURIComponent(displayInvite.qrSvg)}` : null;
  const hasActiveDomain = Boolean(domain?.publicUrl) && !editingDomain;

  return (
    <div className="space-y-5">
      {/* Page Title */}
      <div>
        <h2 className="text-base font-semibold tracking-tight text-neutral-900">Remote Access</h2>
        <p className="mt-0.5 text-xs text-neutral-500">
          Use Blazorly from your phone or another computer. Turn on Wi-Fi access or background mode, then choose{' '}
          <strong>one</strong> way to connect below.
        </p>
      </div>

      {/* Pending 6-digit approval requests (only shown when a device is waiting) */}
      {status && status.pendingApprovals.length > 0 && (
        <section className="space-y-2 rounded-2xl border border-[var(--warning-border)] bg-[var(--warning-soft)] p-4">
          <p className="text-xs font-semibold text-[var(--warning-text)]">
            A new device wants to connect ({status.pendingApprovals.length})
          </p>
          {status.pendingApprovals.map((req) => (
            <div
              key={req.requestId}
              className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-neutral-200 bg-white px-3.5 py-2.5"
            >
              <div className="flex items-center gap-2 text-xs">
                <span className="font-semibold text-neutral-900">{req.deviceName}</span>
                <Badge variant="outline" className="font-mono">
                  {req.userCode}
                </Badge>
              </div>
              <div className="flex items-center gap-2">
                <DepthOutlineButton
                  size="xs"
                  onClick={() => void api.denyPendingDevice(req.userCode).then(() => refetch())}
                >
                  <X className="h-3 w-3" />
                  Decline
                </DepthOutlineButton>
                <ThreeDButton
                  size="xs"
                  onClick={() =>
                    void api.approvePendingDevice(req.userCode).then(() => {
                      toast.success(`Approved ${req.deviceName}`);
                      return refetch();
                    })
                  }
                >
                  <Check className="h-3 w-3" />
                  Allow
                </ThreeDButton>
              </div>
            </div>
          ))}
        </section>
      )}

      {/* =====================================================================
       * 1. ALWAYS-ON BACKGROUND MODE (Simple On / Off Card)
       * ===================================================================== */}
      <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white p-4">
        <div className="flex flex-wrap items-center justify-between gap-4">
          <div className="flex min-w-0 flex-1 items-start gap-3">
            <div
              className={cn(
                'mt-0.5 flex h-9 w-9 shrink-0 items-center justify-center rounded-xl border',
                daemon?.running
                  ? 'border-emerald-500/30 bg-emerald-500/10 text-emerald-600 dark:text-emerald-400'
                  : 'border-neutral-200 bg-neutral-50 text-neutral-500',
              )}
            >
              <Server className="h-4 w-4" />
            </div>
            <div className="min-w-0 flex-1 space-y-0.5">
              <div className="flex flex-wrap items-center gap-2">
                <h3 className="text-sm font-semibold text-neutral-900">Keep running in the background</h3>
                <Badge variant={daemon?.running ? 'success' : daemon?.installed ? 'warning' : 'secondary'}>
                  {daemon?.running ? 'On' : daemon?.installed ? 'Paused' : 'Off'}
                </Badge>
              </div>
              <p className="text-xs leading-relaxed text-neutral-500">
                {daemon?.running
                  ? 'Blazorly stays online automatically even if you close this window, disconnect SSH, or reboot.'
                  : daemon?.installed
                    ? 'The background service is installed, but currently stopped. Start it so your phone can reach this computer.'
                    : 'Optional, recommended for remote use. Installs a background service so your phone can connect anytime.'}
              </p>
            </div>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {!daemon?.installed ? (
              <ThreeDButton
                size="sm"
                disabled={daemonBusy !== null || !daemon?.supported}
                onClick={() => void handleDaemonAction('install')}
              >
                {daemonBusy === 'install' ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <Play className="h-3.5 w-3.5" />
                )}
                Install &amp; Turn On
              </ThreeDButton>
            ) : (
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
                    Pause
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
                  onClick={() => void handleDaemonAction('uninstall')}
                >
                  <Trash2 className="h-3 w-3" />
                  Uninstall
                </DepthOutlineButton>
              </>
            )}
          </div>
        </div>
      </section>

      {/* =====================================================================
       * 2. CHOOSE ONE WAY TO CONNECT (Clear Mutual-Exclusion Picker!)
       * ===================================================================== */}
      <div className="space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h3 className="text-sm font-semibold text-neutral-900">How do you want to connect?</h3>
          <span className="rounded-full border border-neutral-200 bg-neutral-50 px-2.5 py-0.5 text-[0.6875rem] font-medium text-neutral-600">
            Pick one option — you don&apos;t need all three
          </span>
        </div>

        {/* 3 Friendly Option Cards */}
        <div className="grid grid-cols-1 gap-3 md:grid-cols-3">
          {(
            [
              {
                id: 'wifi' as const,
                icon: Wifi,
                title: 'Same Wi-Fi',
                badge: 'Fastest',
                desc: 'Phone and computer are on the same home or office Wi-Fi. Just scan a QR code.',
                activeDot: false,
              },
              {
                id: 'domain' as const,
                icon: Globe,
                title: 'Anywhere (Web Link / Domain)',
                badge: domain?.publicUrl ? 'Connected' : 'Works on cellular',
                desc: 'Get a free HTTPS link in 1 click, or connect your own custom domain.',
                activeDot: Boolean(domain?.publicUrl),
              },
              {
                id: 'sync' as const,
                icon: Cloud,
                title: 'Multi-PC Sync Account',
                badge: status?.relay.state === 'connected' ? 'Synced' : 'Multiple servers',
                desc: 'Sign into one Blazorly Connect account to see all your machines together.',
                activeDot: status?.relay.state === 'connected',
              },
            ] as const
          ).map((card) => {
            const Icon = card.icon;
            const selected = path === card.id;
            return (
              <button
                key={card.id}
                type="button"
                onClick={() => setPath(card.id)}
                className={cn(
                  'flex cursor-pointer flex-col items-start gap-2 rounded-2xl border p-4 text-left transition-all',
                  selected
                    ? 'border-primary bg-white ring-1 ring-primary/25'
                    : 'border-neutral-200 bg-neutral-50/70 hover:border-neutral-300 hover:bg-white',
                )}
              >
                <div className="flex w-full items-center justify-between gap-2">
                  <div
                    className={cn(
                      'flex h-8 w-8 items-center justify-center rounded-lg border',
                      selected
                        ? 'border-primary/30 bg-primary/10 text-primary-text'
                        : 'border-neutral-200 bg-white text-neutral-500',
                    )}
                  >
                    <Icon className="h-4 w-4" />
                  </div>
                  <div className="flex items-center gap-1.5">
                    {card.activeDot && <span className="h-2 w-2 rounded-full bg-emerald-500" />}
                    <Badge variant={card.activeDot ? 'success' : selected ? 'default' : 'secondary'} className="text-[0.625rem]">
                      {card.badge}
                    </Badge>
                  </div>
                </div>
                <div>
                  <p className="text-sm font-semibold text-neutral-900">{card.title}</p>
                  <p className="mt-0.5 text-xs leading-relaxed text-neutral-500">{card.desc}</p>
                </div>
              </button>
            );
          })}
        </div>

        {/* ===================================================================
         * FOCUSED PANEL FOR THE CHOSEN OPTION ONLY
         * =================================================================== */}
        <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white p-5">
          {inviteError && (
            <div
              role="alert"
              className="mb-4 flex items-start gap-2 rounded-xl border border-red-300 bg-red-50 px-4 py-3 text-xs text-red-800"
            >
              <span>
                <strong>Pairing code not created.</strong> {inviteError}
              </span>
            </div>
          )}

          {/* ---------------- OPTION 1: SAME WI-FI (ZERO CONFIG) ---------------- */}
          {path === 'wifi' && (
            <div className="space-y-4">
              {wifiNeedsRemoteEnable && (
                <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-[var(--warning-border)] bg-[var(--warning-soft)] px-4 py-3 text-xs">
                  <div className="min-w-0 flex-1 text-[var(--warning-text)]">
                    {desktopCanManageRemote && !daemon?.running ? (
                      <>
                        <strong>One quick step first:</strong> Blazorly is only listening on this computer right now.
                        Enable Wi-Fi access so your phone on the same network can reach it.
                      </>
                    ) : daemon?.running ? (
                      <>
                        <strong>Not reachable on Wi-Fi yet:</strong> this Blazorly instance only listens on this
                        computer, while your background service runs separately. Open the background service&apos;s
                        address on your phone, or restart this server with <code>--host 0.0.0.0</code>.
                      </>
                    ) : (
                      <>
                        <strong>One quick step first:</strong> Blazorly is only listening on this computer right now.
                        Turn on Background Mode so your phone on Wi-Fi can connect.
                      </>
                    )}
                  </div>
                  {desktopCanManageRemote && !daemon?.running ? (
                    <ThreeDButton
                      size="xs"
                      disabled={remoteEnabling}
                      onClick={() => void handleRemoteAccessToggle(true)}
                    >
                      {remoteEnabling ? (
                        <Loader2 className="h-3 w-3 animate-spin" />
                      ) : (
                        <Wifi className="h-3 w-3" />
                      )}
                      {remoteEnabling ? 'Enabling Wi-Fi access…' : 'Enable Wi-Fi access'}
                    </ThreeDButton>
                  ) : !daemon?.running ? (
                    <ThreeDButton
                      size="xs"
                      disabled={daemonBusy !== null}
                      onClick={() => void handleDaemonAction('install')}
                    >
                      Turn On Now
                    </ThreeDButton>
                  ) : null}
                </div>
              )}

              {desktopCanManageRemote && status && !status.isLoopbackOnly && !daemon?.running && (
                <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-emerald-500/30 bg-emerald-500/10 px-4 py-3 text-xs">
                  <div className="min-w-0 flex-1 text-neutral-700">
                    <strong className="text-neutral-900">Wi-Fi access is on.</strong> This app is reachable from your
                    phone on the same network. Access still requires your pairing code or token.
                  </div>
                  <DepthOutlineButton
                    size="xs"
                    disabled={remoteEnabling}
                    onClick={() => void handleRemoteAccessToggle(false)}
                  >
                    {remoteEnabling ? <Loader2 className="h-3 w-3 animate-spin" /> : null}
                    {remoteEnabling ? 'Turning off…' : 'Turn off'}
                  </DepthOutlineButton>
                </div>
              )}

              <div className="flex flex-col items-center gap-6 md:flex-row md:items-start">
                {/* Auto-generated QR Code */}
                <div className="flex shrink-0 flex-col items-center gap-2">
                  <div className="flex h-44 w-44 items-center justify-center rounded-2xl border border-neutral-200 bg-white p-2 shadow-xs">
                    {loadingInvite && !qrDataUri ? (
                      <Loader2 className="h-6 w-6 animate-spin text-neutral-400" />
                    ) : qrDataUri ? (
                      <img src={qrDataUri} alt="Scan with your phone" className="h-full w-full" />
                    ) : (
                      <QrCode className="h-10 w-10 text-neutral-300" />
                    )}
                  </div>
                  <button
                    type="button"
                    disabled={loadingInvite || wifiNeedsRemoteEnable || remoteEnabling}
                    onClick={() => void generateQrFor(qrTargetUrl)}
                    className="inline-flex cursor-pointer items-center gap-1 text-[0.6875rem] font-medium text-neutral-500 hover:text-neutral-900"
                  >
                    <RefreshCw className={cn('h-3 w-3', loadingInvite && 'animate-spin')} />
                    New QR code
                  </button>
                </div>

                {/* Plain-English Instructions */}
                <div className="min-w-0 flex-1 space-y-4 text-xs">
                  <div className="space-y-2">
                    <h4 className="text-sm font-semibold text-neutral-900">Connect your phone in 2 taps</h4>
                    <ol className="space-y-1.5 text-neutral-600">
                      <li>
                        <strong>1.</strong> Make sure your phone is on the <strong>same Wi-Fi</strong> as this computer.
                      </li>
                      <li>
                        <strong>2.</strong> Open your phone&apos;s <strong>Camera app</strong> (or the Blazorly Mobile app)
                        and scan the QR code — it signs you in automatically.
                      </li>
                    </ol>
                  </div>

                  {displayInvite && (
                    <div className="flex flex-wrap items-center gap-3 rounded-xl border border-neutral-200 bg-neutral-50 px-3.5 py-2.5">
                      <div>
                        <span className="block text-[0.625rem] font-medium text-neutral-400 uppercase">
                          Or enter pairing code
                        </span>
                        <span className="font-mono text-lg font-bold tracking-widest text-neutral-900">
                          {displayInvite.code}
                        </span>
                      </div>
                      <CopyButton value={displayInvite.code} label="Copy code" copiedLabel="Copied" size="xs" />
                      <div className="ml-auto">
                        <CopyButton
                          value={displayInvite.webPairUrl}
                          label="Copy link"
                          copiedLabel="Copied"
                          size="xs"
                        />
                      </div>
                    </div>
                  )}

                  {wifiEndpoints.length > 1 && (
                    <div className="flex flex-wrap items-center gap-1.5 pt-1">
                      <span className="text-[0.6875rem] text-neutral-400">Wi-Fi address:</span>
                      {wifiEndpoints.map((ep) => (
                        <button
                          key={ep.url}
                          type="button"
                          onClick={() => setSelectedWifiUrl(ep.url)}
                          className={cn(
                            'cursor-pointer rounded-md border px-2 py-0.5 font-mono text-[0.6875rem] transition-colors',
                            qrTargetUrl === ep.url
                              ? 'border-primary bg-neutral-100 font-medium text-neutral-900'
                              : 'border-neutral-200 text-neutral-500 hover:text-neutral-900',
                          )}
                        >
                          {ep.host}
                        </button>
                      ))}
                    </div>
                  )}
                </div>
              </div>
            </div>
          )}

          {/* ---------------- OPTION 2: ANYWHERE (FREE LINK OR OWN DOMAIN) ---------------- */}
          {path === 'domain' && (
            <div className="space-y-4">
              {hasActiveDomain && domain ? (
                /* Already Connected State — Big Clean Success Card + Ready QR */
                <div className="space-y-4">
                  <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-emerald-500/30 bg-emerald-500/10 px-4 py-3">
                    <div className="min-w-0 space-y-0.5">
                      <div className="flex flex-wrap items-center gap-2">
                        <CheckCircle2 className="h-4 w-4 text-emerald-600 dark:text-emerald-400" />
                        <span className="text-xs font-semibold text-neutral-900">Your server is live online</span>
                        {domain.verified && <Badge variant="success">HTTPS Verified</Badge>}
                      </div>
                      <p className="truncate font-mono text-xs text-neutral-700">{domain.publicUrl}</p>
                    </div>

                    <div className="flex flex-wrap items-center gap-1.5">
                      <CopyButton value={domain.publicUrl} label="Copy URL" copiedLabel="Copied" size="xs" />
                      <DepthOutlineButton
                        size="xs"
                        disabled={domainBusyLabel !== null}
                        onClick={() => void handleVerifyDomain()}
                      >
                        <ShieldCheck className="h-3 w-3" />
                        Test
                      </DepthOutlineButton>
                      <DepthOutlineButton size="xs" onClick={() => setEditingDomain(true)}>
                        Change
                      </DepthOutlineButton>
                      <DepthOutlineButton
                        size="xs"
                        disabled={domainBusyLabel !== null}
                        onClick={() => void handleDisconnectDomain()}
                      >
                        <X className="h-3 w-3" />
                        Disconnect
                      </DepthOutlineButton>
                    </div>
                  </div>

                  {/* Instant HTTPS QR Code so user can scan right away */}
                  <div className="flex flex-col items-center gap-5 md:flex-row md:items-center">
                    <div className="flex shrink-0 flex-col items-center gap-1.5">
                      <div className="flex h-40 w-40 items-center justify-center rounded-2xl border border-neutral-200 bg-white p-2">
                        {loadingInvite && !qrDataUri ? (
                          <Loader2 className="h-5 w-5 animate-spin text-neutral-400" />
                        ) : qrDataUri ? (
                          <img src={qrDataUri} alt="Domain QR Code" className="h-full w-full" />
                        ) : (
                          <QrCode className="h-8 w-8 text-neutral-300" />
                        )}
                      </div>
                      <button
                        type="button"
                        onClick={() => void generateQrFor(domain.publicUrl)}
                        className="cursor-pointer text-[0.6875rem] font-medium text-neutral-500 hover:text-neutral-900"
                      >
                        Refresh QR
                      </button>
                    </div>
                    <div className="space-y-2 text-xs">
                      <h4 className="text-sm font-semibold text-neutral-900">Scan to connect from anywhere</h4>
                      <p className="text-neutral-500">
                        This QR code points directly to <code className="font-mono">{domain.publicUrl}</code> and works
                        from mobile data, hotel Wi-Fi, or another laptop.
                      </p>
                      {displayInvite && (
                        <div className="flex flex-wrap items-center gap-2 pt-1">
                          <span className="font-mono text-base font-bold tracking-widest text-neutral-900">
                            {displayInvite.code}
                          </span>
                          <CopyButton
                            value={displayInvite.webPairUrl}
                            label="Copy pairing link"
                            copiedLabel="Copied"
                            size="xs"
                          />
                        </div>
                      )}
                    </div>
                  </div>
                </div>
              ) : (
                /* Guided Domain Setup */
                <div className="space-y-4">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <h4 className="text-sm font-semibold text-neutral-900">Do you have your own domain name?</h4>
                    {domain?.publicUrl && (
                      <button
                        type="button"
                        onClick={() => setEditingDomain(false)}
                        className="cursor-pointer text-xs font-medium text-neutral-500 hover:text-neutral-900"
                      >
                        ← Back to active domain
                      </button>
                    )}
                  </div>

                  <SegmentedToggleButton
                    aria-label="Domain choice"
                    size="sm"
                    fullWidth
                    value={domainOwnership}
                    onValueChange={(v) => setDomainOwnership(v as DomainOwnership)}
                    options={[
                      { value: 'free', label: 'No — give me a free HTTPS link (1 click)' },
                      { value: 'own', label: 'Yes — connect my own domain (e.g. code.mysite.com)' },
                    ]}
                  />

                  {domainOwnership === 'free' ? (
                    <div className="flex flex-wrap items-center justify-between gap-4 rounded-xl border border-neutral-200 bg-neutral-50 p-4">
                      <div className="min-w-0 flex-1 space-y-1">
                        <p className="text-xs font-semibold text-neutral-900">Instant Free HTTPS Link</p>
                        <p className="text-xs leading-relaxed text-neutral-500">
                          No account, no router settings, no DNS needed. Clicking the button automatically sets up a
                          secure temporary <code className="font-mono">https://….trycloudflare.com</code> address and
                          gives you a QR code for your phone.
                        </p>
                      </div>
                      <ThreeDButton
                        size="sm"
                        disabled={domainBusyLabel !== null}
                        onClick={() => void handleOneClickFreeLink()}
                      >
                        {domainBusyLabel ? (
                          <>
                            <Loader2 className="h-3.5 w-3.5 animate-spin" />
                            {domainBusyLabel}
                          </>
                        ) : (
                          <>
                            <Sparkles className="h-3.5 w-3.5" />
                            Create Free HTTPS Link
                          </>
                        )}
                      </ThreeDButton>
                    </div>
                  ) : (
                    <div className="space-y-3.5">
                      <div className="space-y-1.5">
                        <label className="text-xs font-medium text-neutral-600">Where is this computer running?</label>
                        <SegmentedToggleButton
                          aria-label="Where is your server running"
                          size="xs"
                          fullWidth
                          value={ownDomainMethod}
                          onValueChange={(v) => setOwnDomainMethod(v as OwnDomainMethod)}
                          options={[
                            { value: 'cloudflare', label: 'Home / Office PC (Cloudflare — easiest)' },
                            { value: 'tailscale', label: 'Tailscale VPN (1 click)' },
                            { value: 'vps', label: 'Cloud VPS (Caddy / Nginx)' },
                          ]}
                        />
                      </div>

                      {ownDomainMethod === 'cloudflare' && (
                        <form
                          onSubmit={(e) => void handleConnectCloudflareDomain(e)}
                          className="space-y-3 rounded-xl border border-neutral-200 bg-neutral-50 p-4 text-xs"
                        >
                          <ol className="space-y-1 text-neutral-600">
                            <li>
                              <strong>1.</strong> In Cloudflare Zero Trust → <strong>Networks → Tunnels</strong>, create
                              a tunnel and add a Public Hostname pointing to{' '}
                              <code className="rounded bg-white px-1 py-0.5 font-mono">
                                http://localhost:{status?.boundPort ?? 5080}
                              </code>
                              .
                            </li>
                            <li>
                              <strong>2.</strong> Paste your domain and tunnel token below — Blazorly handles installing
                              and running the tunnel automatically.
                            </li>
                          </ol>
                          <div className="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
                            <Input
                              value={domainInput}
                              onChange={(e) => setDomainInput(e.target.value)}
                              placeholder="https://code.yourdomain.com"
                              required
                            />
                            <Input
                              type="password"
                              value={cfTokenInput}
                              onChange={(e) => setCfTokenInput(e.target.value)}
                              placeholder={
                                domain?.hasCloudflareToken
                                  ? 'Token saved (leave blank to reuse)'
                                  : 'Paste Cloudflare tunnel token…'
                              }
                              className="font-mono"
                              required={!domain?.hasCloudflareToken}
                            />
                          </div>
                          <div className="flex justify-end">
                            <ThreeDButton type="submit" size="sm" disabled={domainBusyLabel !== null}>
                              {domainBusyLabel ? (
                                <>
                                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                                  {domainBusyLabel}
                                </>
                              ) : (
                                <>
                                  <Globe className="h-3.5 w-3.5" />
                                  Connect My Domain
                                </>
                              )}
                            </ThreeDButton>
                          </div>
                        </form>
                      )}

                      {ownDomainMethod === 'tailscale' && (
                        <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-neutral-200 bg-neutral-50 p-4 text-xs">
                          <div className="min-w-0 flex-1 space-y-1">
                            <p className="font-semibold text-neutral-900">Automatic Tailscale HTTPS</p>
                            <p className="text-neutral-500">
                              {domain?.tailscaleInstalled
                                ? domain.tailscaleDnsName
                                  ? `Ready to expose at https://${domain.tailscaleDnsName}`
                                  : 'Tailscale detected on this computer.'
                                : 'Install Tailscale on this computer first to use automatic .ts.net HTTPS.'}
                            </p>
                          </div>
                          <div className="flex flex-wrap items-center gap-2">
                            <ThreeDButton
                              size="xs"
                              disabled={domainBusyLabel !== null || !domain?.tailscaleInstalled}
                              onClick={() => void handleTailscale(false)}
                            >
                              Enable Private HTTPS
                            </ThreeDButton>
                            <DepthOutlineButton
                              size="xs"
                              disabled={domainBusyLabel !== null || !domain?.tailscaleInstalled}
                              onClick={() => void handleTailscale(true)}
                            >
                              Enable Public Funnel
                            </DepthOutlineButton>
                          </div>
                        </div>
                      )}

                      {ownDomainMethod === 'vps' && (
                        <div className="space-y-3 rounded-xl border border-neutral-200 bg-neutral-50 p-4 text-xs">
                          <p className="text-neutral-600">
                            Point your domain&apos;s DNS <code className="font-mono">A</code> record to this server&apos;s
                            IP, then enter your domain below:
                          </p>
                          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                            <Input
                              value={domainInput}
                              onChange={(e) => setDomainInput(e.target.value)}
                              placeholder="code.yourdomain.com"
                            />
                            <Input
                              type="email"
                              value={caddyEmail}
                              onChange={(e) => setCaddyEmail(e.target.value)}
                              placeholder="Email for free SSL cert (optional)"
                            />
                          </div>
                          <div className="flex flex-wrap items-center justify-between gap-2">
                            <button
                              type="button"
                              onClick={() => setShowVpsConfigs((v) => !v)}
                              className="inline-flex cursor-pointer items-center gap-1 text-[0.6875rem] font-medium text-neutral-500 hover:text-neutral-900"
                            >
                              {showVpsConfigs ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
                              Show Caddyfile / Nginx config
                            </button>
                            <div className="flex items-center gap-2">
                              <DepthOutlineButton
                                size="xs"
                                disabled={domainBusyLabel !== null || !domainInput.trim()}
                                onClick={() => void handleVpsDomain(false)}
                              >
                                Save Proxy URL
                              </DepthOutlineButton>
                              <ThreeDButton
                                size="xs"
                                disabled={domainBusyLabel !== null || !domainInput.trim()}
                                onClick={() => void handleVpsDomain(true)}
                              >
                                Setup Auto-HTTPS (Caddy)
                              </ThreeDButton>
                            </div>
                          </div>

                          {showVpsConfigs && domain && (
                            <div className="grid grid-cols-1 gap-3 pt-1 lg:grid-cols-2">
                              <div className="overflow-hidden rounded-xl border border-white/10 bg-[#0d0d0d]">
                                <div className="flex items-center justify-between border-b border-white/10 px-3 py-1.5">
                                  <span className="font-mono text-[0.625rem] text-[#8a8a8a]">Caddyfile</span>
                                  <CopyButton value={domain.caddyfilePreview} label="Copy" copiedLabel="Copied" size="xs" />
                                </div>
                                <pre className="p-3 font-mono text-[0.6875rem] text-[#e5e5e5]">{domain.caddyfilePreview.trim()}</pre>
                              </div>
                              <div className="overflow-hidden rounded-xl border border-white/10 bg-[#0d0d0d]">
                                <div className="flex items-center justify-between border-b border-white/10 px-3 py-1.5">
                                  <span className="font-mono text-[0.625rem] text-[#8a8a8a]">nginx.conf</span>
                                  <CopyButton value={domain.nginxConfigPreview} label="Copy" copiedLabel="Copied" size="xs" />
                                </div>
                                <pre className="max-h-40 overflow-auto p-3 font-mono text-[0.6875rem] text-[#e5e5e5]">
                                  {domain.nginxConfigPreview.trim()}
                                </pre>
                              </div>
                            </div>
                          )}
                        </div>
                      )}
                    </div>
                  )}
                </div>
              )}
            </div>
          )}

          {/* ---------------- OPTION 3: MULTI-PC SYNC ACCOUNT (RELAY) ---------------- */}
          {path === 'sync' && (
            <div className="space-y-4 text-xs">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <h4 className="text-sm font-semibold text-neutral-900">Sync all your computers with one account</h4>
                  <p className="mt-0.5 text-neutral-500">
                    Just like T3 Connect: link multiple computers to your own Blazorly Connect server so they all appear
                    automatically on Desktop and Mobile.
                  </p>
                </div>
                <SegmentedToggleButton
                  aria-label="Relay mode"
                  size="xs"
                  value={relayRole}
                  onValueChange={(v) => setRelayRole(v as 'connect' | 'host')}
                  options={[
                    { value: 'connect', label: 'Sign in this PC' },
                    { value: 'host', label: 'Host Connect server here' },
                  ]}
                />
              </div>

              {relayRole === 'connect' ? (
                status?.relay.configured ? (
                  <div className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-neutral-200 bg-neutral-50 p-4">
                    <div className="space-y-0.5">
                      <div className="flex items-center gap-2">
                        <span className="font-semibold text-neutral-900">{status.relay.accountLabel}</span>
                        <Badge variant={status.relay.state === 'connected' ? 'success' : 'secondary'}>
                          {status.relay.state}
                        </Badge>
                      </div>
                      <p className="font-mono text-[0.6875rem] text-neutral-500">{status.relay.relayUrl}</p>
                    </div>
                    <div className="flex items-center gap-2">
                      <DepthOutlineButton
                        size="xs"
                        disabled={relayBusy}
                        onClick={() =>
                          void api.configureHostRelay({ enabled: !status.relay.enabled }).then(() => refetch())
                        }
                      >
                        {status.relay.enabled ? 'Pause' : 'Resume'}
                      </DepthOutlineButton>
                      <DepthOutlineButton
                        size="xs"
                        disabled={relayBusy}
                        onClick={() => void api.configureHostRelay({ disconnect: true }).then(() => refetch())}
                      >
                        Sign out
                      </DepthOutlineButton>
                    </div>
                  </div>
                ) : (
                  <form onSubmit={(e) => void handleLinkRelay(e)} className="space-y-2.5 rounded-xl border border-neutral-200 bg-neutral-50 p-4">
                    <div className="flex items-center justify-between">
                      <span className="font-medium text-neutral-700">Your Blazorly Connect server</span>
                      <SegmentedToggleButton
                        aria-label="Auth mode"
                        size="xs"
                        value={relayAuthMode}
                        onValueChange={(v) => setRelayAuthMode(v as 'login' | 'register')}
                        options={[
                          { value: 'login', label: 'Sign in' },
                          { value: 'register', label: 'Create account' },
                        ]}
                      />
                    </div>
                    <Input
                      value={relayUrl}
                      onChange={(e) => setRelayUrl(e.target.value)}
                      placeholder="https://connect.yourdomain.com (or http://your-vps:5090)"
                      required
                    />
                    <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                      <Input
                        type="email"
                        value={relayEmail}
                        onChange={(e) => setRelayEmail(e.target.value)}
                        placeholder="you@example.com"
                        required
                      />
                      <Input
                        type="password"
                        value={relayPassword}
                        onChange={(e) => setRelayPassword(e.target.value)}
                        placeholder="Password"
                        required
                      />
                    </div>
                    <div className="flex justify-end">
                      <ThreeDButton type="submit" size="sm" disabled={relayBusy}>
                        {relayBusy ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Cloud className="h-3.5 w-3.5" />}
                        {relayAuthMode === 'register' ? 'Create Account & Sync' : 'Sign In & Sync'}
                      </ThreeDButton>
                    </div>
                  </form>
                )
              ) : (
                <div className="flex flex-wrap items-center justify-between gap-4 rounded-xl border border-neutral-200 bg-neutral-50 p-4">
                  <div className="min-w-0 flex-1 space-y-1">
                    <div className="flex items-center gap-2">
                      <span className="font-semibold text-neutral-900">Self-Hosted Connect Server</span>
                      <Badge variant={domain?.relayDaemonRunning ? 'success' : 'secondary'}>
                        {domain?.relayDaemonRunning ? `Running on port ${domain.relayDaemonPort}` : 'Off'}
                      </Badge>
                    </div>
                    <p className="text-neutral-500">
                      Turn this server into your personal Blazorly Connect relay so all your other computers can sign in
                      here.
                    </p>
                  </div>
                  <div className="flex items-center gap-2">
                    <Input
                      value={relayPortInput}
                      onChange={(e) => setRelayPortInput(e.target.value)}
                      className="h-8 w-20 font-mono text-xs"
                      aria-label="Relay port"
                    />
                    {!domain?.relayDaemonRunning ? (
                      <ThreeDButton size="xs" disabled={relayBusy} onClick={() => void handleControlRelayDaemon('install')}>
                        <Download className="h-3 w-3" />
                        Install &amp; Start Relay
                      </ThreeDButton>
                    ) : (
                      <DepthOutlineButton
                        size="xs"
                        disabled={relayBusy}
                        onClick={() => void handleControlRelayDaemon('uninstall')}
                      >
                        <Trash2 className="h-3 w-3" />
                        Uninstall Relay
                      </DepthOutlineButton>
                    )}
                  </div>
                </div>
              )}
            </div>
          )}
        </section>
      </div>

      {/* =====================================================================
       * 3. CONNECTED DEVICES (Clean & Compact)
       * ===================================================================== */}
      <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-4 py-2.5">
          <div className="flex items-center gap-2">
            <Smartphone className="h-3.5 w-3.5 text-neutral-500" />
            <span className="text-xs font-semibold text-neutral-900">
              Paired Devices ({status?.pairedDevices.length ?? 0})
            </span>
          </div>
        </div>
        {!status || status.pairedDevices.length === 0 ? (
          <p className="px-4 py-4 text-xs text-neutral-400">
            No phones or other computers paired yet. Scan the QR code above to add your first device.
          </p>
        ) : (
          <div className="divide-y divide-neutral-100">
            {status.pairedDevices.map((dev) => (
              <div key={dev.id} className="flex items-center justify-between gap-3 px-4 py-2.5 text-xs">
                <div className="min-w-0">
                  <div className="flex items-center gap-2">
                    <span className="font-medium text-neutral-900">{dev.name}</span>
                    <Badge variant="secondary" className="text-[0.625rem]">
                      {dev.platform}
                    </Badge>
                  </div>
                  <p className="text-[0.6875rem] text-neutral-400">Last active {formatRelativeTime(dev.lastSeenAtMs)}</p>
                </div>
                <DepthOutlineButton
                  size="xs"
                  onClick={() =>
                    void api.revokePairedDevice(dev.id).then(() => {
                      toast.success(`Removed ${dev.name}`);
                      return refetch();
                    })
                  }
                >
                  <Trash2 className="h-3 w-3" />
                  Remove
                </DepthOutlineButton>
              </div>
            ))}
          </div>
        )}
      </section>

      {/* =====================================================================
       * 4. ADVANCED SETTINGS (Collapsed by default so first-timers stay calm!)
       * ===================================================================== */}
      <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <button
          type="button"
          onClick={() => setAdvancedOpen((v) => !v)}
          className="flex w-full cursor-pointer items-center justify-between px-4 py-3 text-left text-xs font-medium text-neutral-600 hover:bg-neutral-50 hover:text-neutral-900"
        >
          <span className="flex items-center gap-2">
            {advancedOpen ? <ChevronDown className="h-3.5 w-3.5" /> : <ChevronRight className="h-3.5 w-3.5" />}
            Advanced settings (computer name, network port, access token, logs)
          </span>
          <span className="font-mono text-[0.6875rem] text-neutral-400">
            {status?.machineName} · :{status?.boundPort ?? 5080}
          </span>
        </button>

        {advancedOpen && (
          <div className="space-y-4 border-t border-neutral-100 p-4 text-xs">
            {/* Computer name */}
            <div className="flex flex-wrap items-end gap-2">
              <div className="min-w-[200px] flex-1 space-y-1">
                <label className="font-medium text-neutral-700">Computer display name</label>
                <Input
                  value={machineNameDraft}
                  onChange={(e) => setMachineNameDraft(e.target.value)}
                  placeholder="my-dev-box"
                />
              </div>
              <DepthOutlineButton
                size="sm"
                disabled={savingName || !machineNameDraft.trim() || machineNameDraft.trim() === status?.machineName}
                onClick={() => void handleSaveName()}
              >
                <Save className="h-3.5 w-3.5" />
                Save name
              </DepthOutlineButton>
            </div>

            {/* Bind Address & Port */}
            <div className="flex flex-wrap items-end gap-3 rounded-xl border border-neutral-200 bg-neutral-50 p-3">
              <div className="min-w-[220px] flex-1 space-y-1">
                <label className="text-[0.6875rem] font-medium text-neutral-600">Background service network bind</label>
                <SegmentedToggleButton
                  aria-label="Network bind mode"
                  size="xs"
                  fullWidth
                  value={daemonHost === '127.0.0.1' || daemonHost === 'localhost' ? '127.0.0.1' : '0.0.0.0'}
                  onValueChange={(v) => setDaemonHost(v)}
                  options={[
                    { value: '0.0.0.0', label: '0.0.0.0 (Wi-Fi / LAN / VPS)' },
                    { value: '127.0.0.1', label: '127.0.0.1 (Tunnel only)' },
                  ]}
                />
              </div>
              <div className="w-24 space-y-1">
                <label className="text-[0.6875rem] font-medium text-neutral-600">Port</label>
                <Input
                  value={daemonPort}
                  onChange={(e) => setDaemonPort(e.target.value)}
                  className="h-8 font-mono text-xs"
                />
              </div>
              <DepthOutlineButton
                size="xs"
                disabled={daemonBusy !== null}
                onClick={() => void handleDaemonAction('install')}
              >
                <Save className="h-3 w-3" />
                Apply &amp; Restart Service
              </DepthOutlineButton>
            </div>

            {/* Master Access Token */}
            <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-neutral-200 bg-neutral-50 px-3 py-2.5">
              <div className="min-w-0 flex-1">
                <div className="flex items-center gap-1.5 font-medium text-neutral-700">
                  <KeyRound className="h-3.5 w-3.5 text-neutral-400" />
                  <span>Master Access Token</span>
                </div>
                <p className="truncate font-mono text-[0.6875rem] text-neutral-500">
                  {revealedToken ?? status?.hostTokenPreview ?? '••••••••'}
                </p>
              </div>
              <div className="flex items-center gap-1.5">
                {revealedToken && <CopyButton value={revealedToken} label="Copy" copiedLabel="Copied" size="xs" />}
                <DepthOutlineButton
                  size="xs"
                  onClick={async () => {
                    if (revealedToken) return setRevealedToken(null);
                    const res = await api.showHostToken();
                    setRevealedToken(res.token);
                  }}
                >
                  <Eye className="h-3 w-3" />
                  {revealedToken ? 'Hide' : 'Show'}
                </DepthOutlineButton>
                <DepthOutlineButton
                  size="xs"
                  disabled={rotatingToken}
                  onClick={async () => {
                    setRotatingToken(true);
                    try {
                      const res = await api.rotateHostToken();
                      setRevealedToken(res.token);
                      await refetch();
                      toast.success('Access token rotated');
                    } finally {
                      setRotatingToken(false);
                    }
                  }}
                >
                  <RotateCcw className="h-3 w-3" />
                  Rotate
                </DepthOutlineButton>
              </div>
            </div>

            {/* Diagnostic Logs */}
            <div className="flex flex-wrap items-center gap-2">
              <DepthOutlineButton size="xs" onClick={() => void handleDaemonAction('logs')}>
                <FileText className="h-3 w-3" />
                Background Service Logs
              </DepthOutlineButton>
              <DepthOutlineButton
                size="xs"
                onClick={async () => {
                  const res = await api.getDomainTunnelLogs();
                  setLogViewer({ title: 'Domain Tunnel Logs', output: res.output });
                }}
              >
                <FileText className="h-3 w-3" />
                Domain Tunnel Logs
              </DepthOutlineButton>
            </div>
          </div>
        )}
      </section>

      {/* Log Viewer Modal */}
      <Dialog open={Boolean(logViewer)} onOpenChange={(o) => !o && setLogViewer(null)}>
        <DialogContent className="max-w-2xl">
          <DialogHeader>
            <DialogTitle>{logViewer?.title}</DialogTitle>
          </DialogHeader>
          <div className="overflow-hidden rounded-xl border border-white/10 bg-[#0d0d0d]">
            <pre className="max-h-96 overflow-auto p-3.5 font-mono text-[0.6875rem] leading-relaxed text-[#e5e5e5] whitespace-pre-wrap break-words">
              {logViewer?.output || 'No logs available.'}
            </pre>
          </div>
        </DialogContent>
      </Dialog>
    </div>
  );
}
