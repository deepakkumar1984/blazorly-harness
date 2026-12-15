import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  AlertCircle,
  Bot,
  Check,
  Circle,
  Clock,
  ListChecks,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { DelegationView, TodoItem } from '@/api/types';
import { ProgressRingCard, SpinLoader } from '@/components/opensource-ui';
import { Button } from '@/components/ui/button';
import { cn, formatElapsedSince, formatTimeOfDay } from '@/lib/utils';

interface SessionRightRailProps {
  sessionId: string;
  todos: TodoItem[];
  delegations: DelegationView[];
  onMutated: () => void;
}

export function SessionRightRail({ sessionId, todos, delegations, onMutated }: SessionRightRailProps) {
  const [now, setNow] = useState(() => Date.now());
  const hasRunningDelegations = delegations.some((d) => d.isInProgress);

  useEffect(() => {
    if (!hasRunningDelegations) return;
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [hasRunningDelegations]);

  const completedTodos = todos.filter((t) => t.status === 'completed').length;
  const todoPercent = todos.length > 0 ? Math.round((completedTodos / todos.length) * 100) : 0;

  const handleClearTodos = async () => {
    try {
      await api.clearTodos(sessionId);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not clear tasks');
    }
  };

  const handleDismissDelegation = async (childId: string) => {
    try {
      await api.dismissDelegation(sessionId, childId);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not dismiss agent');
    }
  };

  const handleClearDelegations = async (mode: 'settled' | 'all') => {
    try {
      await api.clearDelegations(sessionId, mode);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not clear agents');
    }
  };

  if (todos.length === 0 && delegations.length === 0) return null;

  return (
    <aside
      aria-label="Tasks and delegated agents"
      className="hidden h-full w-[18.5rem] shrink-0 flex-col overflow-y-auto border-l border-neutral-200 bg-neutral-50 lg:flex"
    >
      {/* Tactile Tasks timeline rail with Opensource UI ProgressRingCard */}
      {todos.length > 0 && (
        <section className="border-b border-neutral-200 p-3.5">
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-center gap-1.5">
              <ListChecks className="h-3.5 w-3.5 text-neutral-500" />
              <h2 className="text-xs font-semibold text-neutral-900">Tasks</h2>
              <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-400">
                {completedTodos}/{todos.length}
              </span>
            </div>
            <Button
              size="xs"
              variant="ghost"
              onClick={() => void handleClearTodos()}
              className="h-6 px-1.5 text-[0.6875rem] text-neutral-500"
            >
              Clear
            </Button>
          </div>

          <div className="mt-2.5">
            <ProgressRingCard
              compact
              title=""
              progress={todoPercent}
              progressLabel={`${completedTodos} of ${todos.length}`}
              ringStartColor={todoPercent === 100 ? '#10b981' : 'var(--primary-ring-start)'}
              ringEndColor={todoPercent === 100 ? '#047857' : 'var(--primary-ring-end)'}
            />
          </div>

          <ol className="relative mt-3 space-y-1">
            {todos.map((todo, idx) => {
              const isDone = todo.status === 'completed';
              const isActive = todo.status === 'in_progress';
              const isLast = idx === todos.length - 1;
              return (
                <li
                  key={`${idx}-${todo.content}`}
                  className={cn(
                    'relative flex items-start gap-2.5 rounded-lg px-2 py-1.5 text-xs transition-colors',
                    isActive && 'border border-neutral-200 bg-white',
                  )}
                >
                  {!isLast && (
                    <span
                      aria-hidden="true"
                      className="absolute left-[15px] top-6 bottom-[-6px] w-px bg-neutral-200"
                    />
                  )}
                  <span
                    className={cn(
                      'relative z-10 mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center rounded-full border',
                      isDone
                        ? 'border-emerald-600 bg-emerald-600 text-white'
                        : isActive
                          ? 'border-primary bg-white text-primary'
                          : 'border-neutral-300 bg-white text-neutral-400',
                    )}
                  >
                    {isDone ? (
                      <Check className="h-2.5 w-2.5" strokeWidth={3} />
                    ) : isActive ? (
                      <SpinLoader size="xs" label="In progress" iconClassName="size-2.5" />
                    ) : (
                      <Circle className="h-1.5 w-1.5 fill-current" />
                    )}
                  </span>
                  <span
                    className={cn(
                      'leading-snug',
                      isDone ? 'text-neutral-400 line-through' : 'text-neutral-800',
                      isActive && 'font-medium text-neutral-900',
                    )}
                  >
                    {todo.content}
                  </span>
                </li>
              );
            })}
          </ol>
        </section>
      )}

      {/* Delegated Agents panel */}
      {delegations.length > 0 && (
        <section className="p-3.5">
          <div className="flex items-center justify-between gap-2">
            <div className="flex items-center gap-1.5">
              <Bot className="h-3.5 w-3.5 text-neutral-500" />
              <h2 className="text-xs font-semibold text-neutral-900">Agents</h2>
              <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-400">{delegations.length}</span>
            </div>
            <div className="flex items-center gap-0.5">
              {delegations.some((d) => !d.isInProgress) && (
                <Button
                  size="xs"
                  variant="ghost"
                  onClick={() => void handleClearDelegations('settled')}
                  className="h-6 px-1.5 text-[0.6875rem] text-neutral-500"
                >
                  Clear done
                </Button>
              )}
              <Button
                size="xs"
                variant="ghost"
                onClick={() => void handleClearDelegations('all')}
                className="h-6 px-1.5 text-[0.6875rem] text-neutral-500"
              >
                Clear all
              </Button>
            </div>
          </div>

          <div className="mt-2.5 space-y-2">
            {delegations.map((d) => {
              const isRunning = d.isInProgress;
              const isError = d.status === 'error';
              const isDone = d.status === 'finished';
              return (
                <div
                  key={d.childSessionId}
                  className={cn(
                    'rounded-xl border bg-white p-2.5 text-xs transition-colors',
                    isRunning ? 'border-primary' : 'border-neutral-200',
                  )}
                >
                  <div className="flex items-start gap-2">
                    <span className="mt-0.5 shrink-0">
                      {isRunning ? (
                        <SpinLoader size="xs" label="Agent running" />
                      ) : isDone ? (
                        <Check className="h-3.5 w-3.5 text-[var(--success-text)]" />
                      ) : isError ? (
                        <AlertCircle className="h-3.5 w-3.5 text-[var(--danger-text)]" />
                      ) : (
                        <Circle className="h-3.5 w-3.5 text-neutral-400" />
                      )}
                    </span>
                    <Link
                      to={`/session/${d.childSessionId}`}
                      className="min-w-0 flex-1 font-medium text-neutral-900 hover:underline"
                    >
                      {d.description || d.childSessionId}
                    </Link>
                    <button
                      type="button"
                      aria-label="Hide agent row"
                      onClick={() => void handleDismissDelegation(d.childSessionId)}
                      className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-neutral-400 hover:bg-neutral-100 hover:text-neutral-900"
                    >
                      <X className="h-3 w-3" />
                    </button>
                  </div>

                  {d.startedAt > 0 && (
                    <div className="mt-1.5 flex items-center gap-1 font-mono text-[0.625rem] tabular-nums text-neutral-400">
                      <Clock className="h-3 w-3" />
                      <span>{formatTimeOfDay(d.startedAt)}</span>
                      {isRunning && <span>· {formatElapsedSince(d.startedAt, now)}</span>}
                    </div>
                  )}

                  {d.summary && (
                    <p className="mt-1.5 line-clamp-3 text-[0.6875rem] leading-relaxed text-neutral-500">{d.summary}</p>
                  )}
                </div>
              );
            })}
          </div>
        </section>
      )}
    </aside>
  );
}
