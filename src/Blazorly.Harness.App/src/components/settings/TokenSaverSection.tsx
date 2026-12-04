import { useState } from 'react';
import {
  AlertTriangle,
  Check,
  CheckCircle2,
  Copy,
  ExternalLink,
  Loader2,
  XCircle,
} from 'lucide-react';
import { api } from '@/api/client';
import type { HeadroomCheckResponse } from '@/api/types';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';

export interface TokenSaverDraft {
  toolOutput: boolean;
  terseOutput: boolean;
  minimalCode: boolean;
  headroom: boolean;
  headroomUrl: string;
}

interface TokenSaverSectionProps {
  draft: TokenSaverDraft;
  onChange: (patch: Partial<TokenSaverDraft>) => void;
  compressionStats: { callsCompressed: number; estimatedTokensSaved: number };
}

export function TokenSaverSection({ draft, onChange, compressionStats }: TokenSaverSectionProps) {
  const [checkingHeadroom, setCheckingHeadroom] = useState(false);
  const [headroomResult, setHeadroomResult] = useState<HeadroomCheckResponse | null>(null);
  const [headroomErr, setHeadroomErr] = useState<string | null>(null);
  const [copiedCmd, setCopiedCmd] = useState(false);

  const handleCheckHeadroom = async () => {
    setCheckingHeadroom(true);
    setHeadroomErr(null);
    setHeadroomResult(null);
    try {
      const res = await api.checkHeadroom(draft.headroomUrl.trim() || undefined);
      setHeadroomResult(res);
    } catch (err) {
      setHeadroomErr(err instanceof Error ? err.message : 'Headroom check failed');
    } finally {
      setCheckingHeadroom(false);
    }
  };

  const copyHeadroomCmd = () => {
    void navigator.clipboard.writeText('uv tool install "headroom-ai[proxy]" && headroom proxy --port 8787');
    setCopiedCmd(true);
    window.setTimeout(() => setCopiedCmd(false), 1400);
  };

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-base font-semibold tracking-tight text-foreground">Token saver</h2>
        <p className="mt-0.5 text-xs text-muted-foreground">
          Independent token-reduction strategies. All start off and apply to open chats on their next turn once saved.
        </p>
      </div>

      {/* Compact 2x2 grid — all 4 strategies visible without scrolling */}
      <div className="grid gap-3 sm:grid-cols-2">
        {/* 1. Compress tool output */}
        <section
          className={cn(
            'flex flex-col justify-between gap-3 rounded-xl border bg-card p-4 transition-colors',
            draft.toolOutput ? 'border-primary/60' : 'border-border',
          )}
        >
          <div className="flex items-start justify-between gap-3">
            <div className="space-y-1">
              <div className="flex items-center gap-1.5">
                <p className="text-sm font-medium text-foreground">Compress tool output</p>
                <Badge variant="outline" className="text-[10px]">
                  RTK
                </Badge>
              </div>
              <p className="text-xs leading-relaxed text-muted-foreground">
                Compacts noisy <code className="font-mono text-foreground">git</code>, search, and log outputs before
                the model reads them. File reads and errors stay untouched.
              </p>
            </div>
            <Switch
              aria-label="Compress tool output"
              checked={draft.toolOutput}
              onCheckedChange={(v) => onChange({ toolOutput: v })}
            />
          </div>

          {compressionStats.callsCompressed > 0 && (
            <p className="text-[11px] font-medium tabular-nums text-success">
              {compressionStats.callsCompressed.toLocaleString()} results compressed · ~
              {compressionStats.estimatedTokensSaved.toLocaleString()} tokens saved this boot
            </p>
          )}
        </section>

        {/* 2. Terse output */}
        <section
          className={cn(
            'flex flex-col justify-between gap-3 rounded-xl border bg-card p-4 transition-colors',
            draft.terseOutput ? 'border-primary/60' : 'border-border',
          )}
        >
          <div className="flex items-start justify-between gap-3">
            <div className="space-y-1">
              <div className="flex items-center gap-1.5">
                <p className="text-sm font-medium text-foreground">Terse output</p>
                <Badge variant="outline" className="text-[10px]">
                  Caveman
                </Badge>
              </div>
              <p className="text-xs leading-relaxed text-muted-foreground">
                Drops prose filler and replies in short fragments. Code, paths, commands, and errors stay exact.
              </p>
            </div>
            <Switch
              aria-label="Terse output"
              checked={draft.terseOutput}
              onCheckedChange={(v) => onChange({ terseOutput: v })}
            />
          </div>

          {draft.terseOutput && (
            <p className="flex items-center gap-1.5 text-[11px] font-medium text-warning">
              <AlertTriangle className="h-3.5 w-3.5 shrink-0" />
              Pauses your Answers style while active.
            </p>
          )}
        </section>

        {/* 3. Minimal code */}
        <section
          className={cn(
            'flex flex-col justify-between gap-3 rounded-xl border bg-card p-4 transition-colors',
            draft.minimalCode ? 'border-primary/60' : 'border-border',
          )}
        >
          <div className="flex items-start justify-between gap-3">
            <div className="space-y-1">
              <div className="flex items-center gap-1.5">
                <p className="text-sm font-medium text-foreground">Minimal code</p>
                <Badge variant="outline" className="text-[10px]">
                  Ponytail
                </Badge>
              </div>
              <p className="text-xs leading-relaxed text-muted-foreground">
                Prefers reuse, stdlib, and the smallest working diff over new abstractions. Never cuts validation or
                tests.
              </p>
            </div>
            <Switch
              aria-label="Minimal code"
              checked={draft.minimalCode}
              onCheckedChange={(v) => onChange({ minimalCode: v })}
            />
          </div>
        </section>

        {/* 4. Headroom external proxy */}
        <section
          className={cn(
            'flex flex-col justify-between gap-3 rounded-xl border bg-card p-4 transition-colors',
            draft.headroom ? 'border-primary/60' : 'border-border',
          )}
        >
          <div className="flex items-start justify-between gap-3">
            <div className="space-y-1">
              <div className="flex items-center gap-1.5">
                <p className="text-sm font-medium text-foreground">Headroom proxy</p>
                <Badge variant="secondary" className="text-[10px]">
                  External
                </Badge>
              </div>
              <p className="text-xs leading-relaxed text-muted-foreground">
                Routes prompts through a local{' '}
                <a
                  href="https://github.com/chopratejas/headroom"
                  target="_blank"
                  rel="noopener noreferrer"
                  className="inline-flex items-center gap-0.5 text-primary-text hover:underline"
                >
                  Headroom
                  <ExternalLink className="h-2.5 w-2.5" />
                </a>{' '}
                proxy to compress full context, files, and history.
              </p>
            </div>
            <Switch
              aria-label="Compress context with Headroom"
              checked={draft.headroom}
              onCheckedChange={(v) => onChange({ headroom: v })}
            />
          </div>
        </section>
      </div>

      {/* Headroom proxy configuration panel (shown cleanly only when enabled) */}
      {draft.headroom && (
        <section className="space-y-3 rounded-xl border border-primary/40 bg-card p-4">
          <div className="flex flex-wrap items-end gap-2">
            <label className="flex min-w-[220px] flex-1 flex-col gap-1.5">
              <span className="text-xs font-medium text-foreground">Headroom proxy URL</span>
              <Input
                value={draft.headroomUrl}
                onChange={(e) => {
                  onChange({ headroomUrl: e.target.value });
                  setHeadroomResult(null);
                  setHeadroomErr(null);
                }}
                placeholder="http://localhost:8787"
                className="h-8 font-mono text-xs"
              />
            </label>
            <Button
              size="sm"
              variant="outline"
              type="button"
              disabled={checkingHeadroom}
              onClick={() => void handleCheckHeadroom()}
            >
              {checkingHeadroom && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
              {checkingHeadroom ? 'Checking…' : 'Check proxy'}
            </Button>
          </div>

          {headroomResult && (
            <div
              role="status"
              className={cn(
                'flex items-center gap-2 rounded-lg border px-3 py-2 text-xs',
                headroomResult.reachable
                  ? 'border-success/30 bg-[var(--success-soft)] text-success'
                  : 'border-destructive/30 bg-destructive/10 text-destructive-text',
              )}
            >
              {headroomResult.reachable ? (
                <CheckCircle2 className="h-4 w-4 shrink-0" />
              ) : (
                <XCircle className="h-4 w-4 shrink-0" />
              )}
              <span className="min-w-0 break-words">{headroomResult.detail}</span>
            </div>
          )}

          {headroomErr && (
            <div
              role="alert"
              className="flex items-center gap-2 rounded-lg border border-destructive/30 bg-destructive/10 px-3 py-2 text-xs text-destructive-text"
            >
              <XCircle className="h-4 w-4 shrink-0" />
              <span>{headroomErr}</span>
            </div>
          )}

          <div className="flex items-center justify-between gap-2 rounded-lg bg-[var(--code-bg)] px-3 py-2 font-mono text-[11px] text-muted-foreground">
            <span className="truncate">
              uv tool install &quot;headroom-ai[proxy]&quot; &amp;&amp; headroom proxy --port 8787
            </span>
            <Button
              size="icon-sm"
              variant="ghost"
              type="button"
              onClick={copyHeadroomCmd}
              aria-label="Copy Headroom command"
            >
              {copiedCmd ? <Check className="h-3.5 w-3.5 text-success" /> : <Copy className="h-3.5 w-3.5" />}
            </Button>
          </div>
        </section>
      )}
    </div>
  );
}
