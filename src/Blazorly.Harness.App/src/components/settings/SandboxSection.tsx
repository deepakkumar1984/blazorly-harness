import { Check, Cloud, Eye, FolderLock, ShieldAlert, ShieldCheck, ShieldOff } from 'lucide-react';
import type { SettingsSnapshot } from '@/api/types';
import { SecretKeyField } from '@/components/settings/CapabilitiesSection';
import { Badge } from '@/components/ui/badge';
import { Input } from '@/components/ui/input';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';

export interface SandboxDraft {
  mode: string;
  failClosedWhenUnsupported: boolean;
  enableE2b: boolean;
  /** `undefined` = untouched; `""` = clear saved key; non-empty = set new key. */
  e2bApiKey?: string;
  e2bTemplate: string;
  e2bBaseUrl: string;
}

interface SandboxSectionProps {
  settings: SettingsSnapshot;
  draft: SandboxDraft;
  onChange: (patch: Partial<SandboxDraft>) => void;
}

const PRESETS = [
  {
    id: 'full-access',
    label: 'Full access',
    desc: 'Runs directly on this machine with no write confinement.',
    icon: ShieldOff,
  },
  {
    id: 'workspace-write',
    label: 'Workspace write',
    desc: 'Confines writes to the workspace folder where OS confinement exists.',
    icon: FolderLock,
  },
  {
    id: 'read-only',
    label: 'Read only',
    desc: 'Denies file edits and mutating shell commands across new chats.',
    icon: Eye,
  },
] as const;

export function SandboxSection({ settings, draft, onChange }: SandboxSectionProps) {
  const confinementSupported = settings.sandbox.confinementSupported;

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-base font-semibold tracking-tight text-foreground">Permissions &amp; sandbox</h2>
        <p className="mt-0.5 text-xs text-muted-foreground">
          Default permission preset for new sessions, host confinement behavior, and remote E2B sandboxes.
        </p>
      </div>

      {/* Default permission preset */}
      <div role="radiogroup" aria-label="Default permission preset" className="grid gap-2.5 sm:grid-cols-3">
        {PRESETS.map((preset) => {
          const Icon = preset.icon;
          const active = draft.mode === preset.id;
          return (
            <button
              key={preset.id}
              type="button"
              role="radio"
              aria-checked={active}
              onClick={() => onChange({ mode: preset.id })}
              className={cn(
                'flex flex-col items-start gap-1.5 rounded-xl border bg-card p-3.5 text-left transition-colors cursor-pointer',
                active
                  ? 'border-primary bg-primary/[0.06] ring-1 ring-primary/25'
                  : 'border-border hover:border-border-strong',
              )}
            >
              <span className="flex w-full items-center justify-between gap-2">
                <span className="flex items-center gap-1.5">
                  <Icon className={cn('h-3.5 w-3.5', active ? 'text-primary-text' : 'text-muted-foreground')} />
                  <span className="text-sm font-medium text-foreground">{preset.label}</span>
                </span>
                <span
                  className={cn(
                    'flex h-4 w-4 shrink-0 items-center justify-center rounded-full border',
                    active ? 'border-primary bg-primary text-primary-foreground' : 'border-border-strong',
                  )}
                >
                  {active && <Check className="h-2.5 w-2.5" strokeWidth={3} />}
                </span>
              </span>
              <span className="text-xs leading-relaxed text-muted-foreground">{preset.desc}</span>
            </button>
          );
        })}
      </div>

      {/* Host confinement */}
      <section className="overflow-hidden rounded-xl border border-border bg-card">
        <div className="flex items-center justify-between gap-2 border-b border-border bg-muted/35 px-4 py-2">
          <span className="flex items-center gap-1.5 text-xs font-medium text-foreground">
            {confinementSupported ? (
              <ShieldCheck className="h-3.5 w-3.5 text-success" />
            ) : (
              <ShieldAlert className="h-3.5 w-3.5 text-warning" />
            )}
            Host OS confinement
          </span>
          <Badge variant={confinementSupported ? 'success' : 'warning'}>
            {confinementSupported ? 'Linux Landlock available' : 'Unavailable on this OS'}
          </Badge>
        </div>

        <div className="flex items-center justify-between gap-4 px-4 py-3.5">
          <div className="min-w-0">
            <p className="text-sm font-medium text-foreground">Fail closed instead of running unconfined</p>
            <p className="text-xs text-muted-foreground">
              Off by default on macOS/Windows. Explicit per-session sandbox overrides always fail closed.
            </p>
          </div>
          <Switch
            aria-label="Fail closed when host cannot confine"
            checked={draft.failClosedWhenUnsupported}
            onCheckedChange={(v) => onChange({ failClosedWhenUnsupported: v })}
          />
        </div>
      </section>

      {/* Remote sandbox (E2B) */}
      <section
        className={cn(
          'overflow-hidden rounded-xl border bg-card transition-colors',
          draft.enableE2b ? 'border-primary/60' : 'border-border',
        )}
      >
        <div className="flex items-center justify-between gap-4 px-4 py-3.5">
          <div className="min-w-0">
            <p className="flex items-center gap-1.5 text-sm font-medium text-foreground">
              <Cloud className="h-4 w-4 text-muted-foreground" />
              Remote sandbox (E2B)
            </p>
            <p className="text-xs text-muted-foreground">
              Execute agent tools inside isolated E2B cloud sandboxes. Applies after restart.
            </p>
          </div>
          <Switch
            aria-label="Enable E2B remote sandbox"
            checked={draft.enableE2b}
            onCheckedChange={(v) => onChange({ enableE2b: v })}
          />
        </div>

        {draft.enableE2b && (
          <div className="space-y-4 border-t border-border/70 bg-background/40 p-4">
            <SecretKeyField
              id="e2b-api-key"
              label="E2B API key"
              placeholder="e2b_…"
              hasSavedKey={settings.sandbox.hasE2bApiKey}
              keyHint={settings.sandbox.e2bKeyHint}
              envName={settings.sandbox.e2bApiKeyEnv}
              value={draft.e2bApiKey}
              onChange={(val) => onChange({ e2bApiKey: val })}
            />

            <div className="grid gap-4 sm:grid-cols-2">
              <label className="flex flex-col gap-1.5">
                <span className="text-xs font-medium text-foreground">E2B template</span>
                <Input
                  value={draft.e2bTemplate}
                  onChange={(e) => onChange({ e2bTemplate: e.target.value })}
                  placeholder="base"
                  className="h-8 font-mono text-xs"
                />
              </label>

              <label className="flex flex-col gap-1.5">
                <span className="text-xs font-medium text-foreground">E2B base URL</span>
                <Input
                  value={draft.e2bBaseUrl}
                  onChange={(e) => onChange({ e2bBaseUrl: e.target.value })}
                  placeholder="https://api.e2b.app"
                  className="h-8 font-mono text-xs"
                />
              </label>
            </div>
          </div>
        )}
      </section>
    </div>
  );
}
