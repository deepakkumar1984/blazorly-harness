import { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Gauge, Sparkles, Zap } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { SessionSnapshot } from '@/api/types';
import { DepthOutlineButton, ProgressRingCard } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Popover, PopoverContent, PopoverTrigger } from '@/components/ui/popover';
import { cn, formatDurationMs, formatTokenSpeed, formatTokens } from '@/lib/utils';

interface ChatStatusBarProps {
  snapshot: SessionSnapshot;
  onRefresh: () => void;
}

/**
 * Slim transcript footer for live session vitals. Token speed and context occupancy used to live
 * in the session header, where they crowded the title, view switcher, model, and workspace controls.
 */
export function ChatStatusBar({ snapshot, onRefresh }: ChatStatusBarProps) {
  const navigate = useNavigate();
  const [ctxOpen, setCtxOpen] = useState(false);
  const [speedOpen, setSpeedOpen] = useState(false);
  const [compacting, setCompacting] = useState(false);
  const isCompacting = compacting || Boolean(snapshot.compacting);

  const ctx = snapshot.context ?? null;
  const ctxPercent = ctx?.occupancyPercent ?? 0;
  const ctxWindow = ctx?.contextWindowTokens ?? 0;
  const modelCtxWindow = snapshot.route.modelContextWindowTokens ?? null;
  const configuredCtxWindow = snapshot.route.configuredContextWindowTokens ?? null;
  const ctxSysTools = (ctx?.systemTokens ?? 0) + (ctx?.toolsTokens ?? 0);
  const ctxMessages = ctx?.messageTokens ?? 0;
  const ctxSysPct = ctxWindow > 0 ? Math.min(100, Math.round((ctxSysTools / ctxWindow) * 100)) : 0;
  const ctxMsgPct = ctxWindow > 0 ? Math.min(100, Math.round((ctxMessages / ctxWindow) * 100)) : 0;
  const ctxRingColors =
    ctxPercent >= 85
      ? { start: '#f43f5e', end: '#e11d48' }
      : ctxPercent >= 65
        ? { start: '#f59e0b', end: '#d97706' }
        : { start: 'var(--primary-ring-start)', end: 'var(--primary-ring-end)' };

  const speed = snapshot.speed ?? null;
  const currentSpeed = speed?.currentTokensPerSecond ?? null;
  const averageSpeed = speed?.averageTokensPerSecond ?? null;
  const speedStreaming = Boolean(speed?.isStreaming);
  const hasSpeed = currentSpeed != null || averageSpeed != null;
  const speedTitle = hasSpeed
    ? `Current: ${formatTokenSpeed(currentSpeed)} tok/s · Session avg: ${formatTokenSpeed(averageSpeed)} tok/s`
    : 'Token generation speed (current · session average)';

  const handleCompact = async () => {
    setCompacting(true);
    try {
      const outcome = await api.runCommand(snapshot.id, '/compact');
      if (outcome.ok) toast.success(outcome.text);
      else toast.error(outcome.text);
      onRefresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Compaction failed');
    } finally {
      setCompacting(false);
    }
  };

  const triggerClass =
    'inline-flex cursor-pointer items-center gap-1.5 rounded-md px-1.5 py-0.5 text-[0.6875rem] tabular-nums text-neutral-500 transition-colors hover:bg-neutral-100 hover:text-neutral-800';

  return (
    <div className="mx-auto flex w-full max-w-[76ch] shrink-0 flex-wrap items-center justify-between gap-x-3 gap-y-0.5 px-4 pb-1 pt-0.5">
      {/* Token speed popover (current live/latest speed + session average) */}
      <Popover open={speedOpen} onOpenChange={setSpeedOpen}>
        <PopoverTrigger asChild>
          <button type="button" className={triggerClass} title={speedTitle} aria-label={speedTitle}>
            <Zap
              className={cn(
                'h-3 w-3 shrink-0',
                speedStreaming ? 'animate-pulse text-primary-text' : 'text-neutral-400',
              )}
            />
            {hasSpeed ? (
              <>
                <span className="font-mono font-medium text-neutral-700">
                  {formatTokenSpeed(currentSpeed)}
                </span>
                <span className="font-mono text-neutral-400">t/s</span>
                <span className="text-neutral-400">
                  · avg{' '}
                  <span className="font-mono font-medium text-neutral-700">
                    {formatTokenSpeed(averageSpeed)}
                  </span>
                </span>
              </>
            ) : (
              <span className="font-mono text-neutral-400">{speedStreaming ? '… t/s' : '— t/s'}</span>
            )}
          </button>
        </PopoverTrigger>
        <PopoverContent side="top" align="start" className="w-72 space-y-3 p-3">
          <div className="flex items-center justify-between gap-2">
            <span className="text-xs font-semibold text-foreground">Token speed</span>
            {speedStreaming ? (
              <Badge variant="default" className="gap-1 text-[0.625rem]">
                <span className="h-1.5 w-1.5 animate-pulse rounded-full bg-current" />
                Live
              </Badge>
            ) : (speed?.measuredSteps ?? 0) > 0 ? (
              <span className="font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                {speed!.measuredSteps} {speed!.measuredSteps === 1 ? 'step' : 'steps'}
              </span>
            ) : null}
          </div>

          <div className="grid grid-cols-2 gap-2">
            <div className="rounded-lg border border-border bg-muted/30 px-2.5 py-2">
              <div className="text-[0.6875rem] text-muted-foreground">
                {speedStreaming ? 'Current (live)' : 'Current (latest)'}
              </div>
              <div className="mt-0.5 flex items-baseline gap-1 font-mono tabular-nums">
                <span className="text-base font-semibold text-foreground">{formatTokenSpeed(currentSpeed)}</span>
                <span className="text-[0.6875rem] text-muted-foreground">tok/s</span>
              </div>
            </div>
            <div className="rounded-lg border border-border bg-muted/30 px-2.5 py-2">
              <div className="text-[0.6875rem] text-muted-foreground">Session avg</div>
              <div className="mt-0.5 flex items-baseline gap-1 font-mono tabular-nums">
                <span className="text-base font-semibold text-foreground">{formatTokenSpeed(averageSpeed)}</span>
                <span className="text-[0.6875rem] text-muted-foreground">tok/s</span>
              </div>
            </div>
          </div>

          {hasSpeed ? (
            <div className="space-y-1.5 border-t border-neutral-100 pt-2 text-[0.6875rem] tabular-nums text-neutral-500">
              {speed?.lastStepOutputTokens != null && speed?.lastStepDurationMs != null && (
                <div className="flex items-center justify-between gap-2">
                  <span>Last step</span>
                  <span className="font-mono text-neutral-700">
                    {formatTokens(speed.lastStepOutputTokens)} tok · {formatDurationMs(speed.lastStepDurationMs)}
                  </span>
                </div>
              )}
              {speed?.lastStepTimeToFirstTokenMs != null && (
                <div className="flex items-center justify-between gap-2">
                  <span>First token (TTFT)</span>
                  <span className="font-mono text-neutral-700">
                    {formatDurationMs(speed.lastStepTimeToFirstTokenMs)}
                  </span>
                </div>
              )}
              {(speed?.measuredSteps ?? 0) > 0 && (
                <div className="flex items-center justify-between gap-2">
                  <span>Session output</span>
                  <span className="font-mono text-neutral-700">
                    {formatTokens(speed!.totalOutputTokens)} tok · {formatDurationMs(speed!.totalGenerationMs)}
                  </span>
                </div>
              )}
            </div>
          ) : (
            <p className="border-t border-neutral-100 pt-2 text-[0.6875rem] text-muted-foreground">
              Live and session-average output speed will appear as the model generates tokens.
            </p>
          )}
        </PopoverContent>
      </Popover>

      {/* Context meter popover with Opensource UI ProgressRingCard */}
      {ctx && (
        <Popover open={ctxOpen} onOpenChange={setCtxOpen}>
          <PopoverTrigger asChild>
            <button
              type="button"
              className={triggerClass}
              title={`Context ${ctxPercent}% of ${formatTokens(ctxWindow)} used`}
              aria-label={`Context usage: ${ctxPercent}% of ${formatTokens(ctxWindow)} used`}
            >
              <Gauge
                className={cn(
                  'h-3 w-3 shrink-0',
                  ctxPercent >= 85
                    ? 'text-[var(--danger-text)]'
                    : ctxPercent >= 65
                      ? 'text-[var(--warning-text)]'
                      : 'text-neutral-400',
                )}
              />
              <span className="font-mono font-medium text-neutral-700">{ctxPercent}%</span>
              <span className="text-neutral-400">context</span>
            </button>
          </PopoverTrigger>
          <PopoverContent side="top" align="end" className="w-72 space-y-3 p-3">
            <ProgressRingCard
              compact
              className="border-0 p-0"
              title={`Context · ${formatTokens(ctxWindow)}`}
              progress={ctxPercent}
              progressLabel="occupied"
              ringStartColor={ctxRingColors.start}
              ringEndColor={ctxRingColors.end}
              stages={[
                {
                  label: 'System',
                  value: ctxSysPct,
                  meta: formatTokens(ctxSysTools),
                  color: 'bg-primary',
                },
                {
                  label: 'Messages',
                  value: ctxMsgPct,
                  meta: formatTokens(ctxMessages),
                  color: 'bg-neutral-500',
                },
              ]}
            />

            <div className="flex items-center justify-between border-t border-neutral-100 pt-2 text-[0.6875rem] tabular-nums text-neutral-500">
              <span>Total in / out</span>
              <span className="font-mono text-neutral-700">
                {formatTokens(ctx.totalInputTokens)} / {formatTokens(ctx.totalOutputTokens)}
              </span>
            </div>

            {modelCtxWindow != null &&
              configuredCtxWindow != null &&
              modelCtxWindow > 0 &&
              configuredCtxWindow > 0 &&
              modelCtxWindow < configuredCtxWindow && (
                <div className="flex items-center justify-between gap-2 rounded-lg border border-[var(--warning-border)] bg-[var(--warning-soft)] px-2.5 py-1.5 text-[0.6875rem] text-[var(--warning-text)]">
                  <span className="min-w-0">
                    Model limit <strong className="font-mono">{formatTokens(modelCtxWindow)}</strong> (setting{' '}
                    <span className="font-mono">{formatTokens(configuredCtxWindow)}</span>)
                  </span>
                  <button
                    type="button"
                    onClick={() => {
                      setCtxOpen(false);
                      navigate('/settings?tab=providers');
                    }}
                    className="shrink-0 cursor-pointer font-medium underline underline-offset-2 hover:opacity-80"
                  >
                    Edit
                  </button>
                </div>
              )}

            {modelCtxWindow != null &&
              configuredCtxWindow != null &&
              modelCtxWindow > configuredCtxWindow && (
                <div className="flex items-center justify-between gap-2 text-[0.6875rem] tabular-nums text-neutral-500">
                  <span>Model max</span>
                  <span className="font-mono text-neutral-700">
                    {formatTokens(modelCtxWindow)} · cap {formatTokens(configuredCtxWindow)}
                  </span>
                </div>
              )}

            <DepthOutlineButton
              size="xs"
              className="w-full"
              disabled={snapshot.running || isCompacting}
              onClick={() => void handleCompact()}
            >
              <Sparkles className="h-3.5 w-3.5" />
              {isCompacting ? 'Compacting…' : 'Compact older context'}
            </DepthOutlineButton>
            {isCompacting && (
              <p className="mt-1.5 text-[0.6875rem] leading-relaxed text-neutral-500">
                New messages queue until the summary lands; the next model step waits for it.
              </p>
            )}
          </PopoverContent>
        </Popover>
      )}
    </div>
  );
}
