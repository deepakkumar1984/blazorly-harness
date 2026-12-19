import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  AlertCircle,
  Bot,
  Check,
  ChevronDown,
  Circle,
  Clock,
  ListChecks,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { DelegationView, TodoItem } from '@/api/types';
import { SpinLoader } from '@/components/opensource-ui';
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
  const [tasksCollapsed, setTasksCollapsed] = useState(false);
  const [agentsCollapsed, setAgentsCollapsed] = useState(false);
  const [completedExpanded, setCompletedExpanded] = useState(false);
  const [clearingTodos, setClearingTodos] = useState(false);
  const [clearingAgentsMode, setClearingAgentsMode] = useState<'settled' | 'all' | null>(null);

  const hasTasks = todos.length > 0;
  const hasAgents = delegations.length > 0;
  const hasBothSections = hasTasks && hasAgents;
  const hasRunningDelegations = delegations.some((d) => d.isInProgress);

  useEffect(() => {
    setCompletedExpanded(false);
  }, [sessionId]);

  useEffect(() => {
    if (!hasRunningDelegations) return;
    const id = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(id);
  }, [hasRunningDelegations]);

  const { activeTodos, pendingTodos, completedTodos } = useMemo(() => {
    const active: TodoItem[] = [];
    const pending: TodoItem[] = [];
    const completed: TodoItem[] = [];
    for (const todo of todos) {
      if (todo.status === 'in_progress') active.push(todo);
      else if (todo.status === 'completed') completed.push(todo);
      else pending.push(todo);
    }
    return { activeTodos: active, pendingTodos: pending, completedTodos: completed };
  }, [todos]);

  const orderedDelegations = useMemo(() => {
    return [...delegations].sort((a, b) => {
      if (a.isInProgress !== b.isInProgress) return a.isInProgress ? -1 : 1;
      if (a.startedAt !== b.startedAt) return b.startedAt - a.startedAt;
      return b.startedSeq - a.startedSeq;
    });
  }, [delegations]);

  const runningDelegationsCount = useMemo(
    () => delegations.filter((d) => d.isInProgress).length,
    [delegations],
  );
  const settledDelegationsCount = delegations.length - runningDelegationsCount;

  const hasOpenTodos = activeTodos.length > 0 || pendingTodos.length > 0;
  const todoPercent = todos.length > 0 ? Math.round((completedTodos.length / todos.length) * 100) : 0;

  const handleClearCompletedTodos = async () => {
    if (completedTodos.length === 0 || clearingTodos) return;
    setClearingTodos(true);
    try {
      await api.clearTodos(sessionId, 'completed');
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not clear completed tasks');
    } finally {
      setClearingTodos(false);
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
    if (clearingAgentsMode !== null) return;
    setClearingAgentsMode(mode);
    try {
      await api.clearDelegations(sessionId, mode);
      onMutated();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not clear agents');
    } finally {
      setClearingAgentsMode(null);
    }
  };

  if (!hasTasks && !hasAgents) return null;

  const tasksOpen = !hasBothSections || !tasksCollapsed;
  const agentsOpen = !hasBothSections || !agentsCollapsed;

  return (
    <aside
      aria-label="Tasks and delegated agents"
      className="hidden h-full w-[18.5rem] shrink-0 flex-col overflow-hidden border-l border-neutral-200 bg-neutral-50 lg:flex"
    >
      {/* Tasks pane: compact progress header, pinned WIP item, scrollable pending + collapsible completed */}
      {hasTasks && (
        <section
          aria-label="Tasks"
          className={cn(
            'flex min-h-0 flex-col overflow-hidden',
            tasksOpen ? 'flex-1' : 'shrink-0',
          )}
        >
          <div className="shrink-0">
            <div className="flex h-10 items-center justify-between gap-2 px-3">
              {hasBothSections ? (
                <button
                  type="button"
                  aria-expanded={tasksOpen}
                  onClick={() => setTasksCollapsed((c) => !c)}
                  className="flex min-w-0 cursor-pointer items-center gap-1.5 rounded-md py-0.5 pr-1 text-left transition-colors hover:text-neutral-900"
                >
                  <ChevronDown
                    className={cn(
                      'h-3.5 w-3.5 shrink-0 text-neutral-500 transition-transform duration-150',
                      !tasksOpen && '-rotate-90',
                    )}
                  />
                  <ListChecks className="h-3.5 w-3.5 shrink-0 text-neutral-500" />
                  <h2 className="text-xs font-semibold text-neutral-900">Tasks</h2>
                  <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-500">
                    {completedTodos.length}/{todos.length}
                  </span>
                  {!tasksOpen && activeTodos.length > 0 && (
                    <SpinLoader size="xs" label="Task in progress" iconClassName="size-2.5" />
                  )}
                </button>
              ) : (
                <div className="flex min-w-0 items-center gap-1.5">
                  <ListChecks className="h-3.5 w-3.5 shrink-0 text-neutral-500" />
                  <h2 className="text-xs font-semibold text-neutral-900">Tasks</h2>
                  <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-500">
                    {completedTodos.length}/{todos.length}
                  </span>
                </div>
              )}

              {completedTodos.length > 0 && (
                <Button
                  size="xs"
                  variant="ghost"
                  disabled={clearingTodos}
                  onClick={() => void handleClearCompletedTodos()}
                  title="Clear completed tasks"
                  aria-label="Clear completed tasks"
                  className="h-6 shrink-0 px-1.5 text-[0.6875rem] text-neutral-600 hover:text-neutral-900"
                >
                  Clear done
                </Button>
              )}
            </div>

            {/* Hairline progress track doubling as header divider */}
            <div
              role="progressbar"
              aria-label={`${completedTodos.length} of ${todos.length} tasks completed`}
              aria-valuemin={0}
              aria-valuemax={100}
              aria-valuenow={todoPercent}
              className="h-[2px] w-full bg-neutral-200/80"
            >
              <div
                className={cn(
                  'h-full transition-[width] duration-300 ease-out',
                  todoPercent === 100 ? 'bg-[var(--success)]' : 'bg-primary',
                )}
                style={{ width: `${todoPercent}%` }}
              />
            </div>
          </div>

          {tasksOpen && (
            <>
              {/* Pinned active (WIP) task: always visible above the scroll area */}
              {activeTodos.length > 0 && (
                <div className="max-h-[40%] shrink-0 space-y-1.5 overflow-y-auto border-b border-neutral-200/80 px-2.5 py-2.5">
                  {activeTodos.map((todo, idx) => (
                    <div
                      key={`active-${idx}-${todo.content}`}
                      className="flex items-start gap-2 rounded-lg border border-primary/45 bg-white px-2.5 py-2 text-xs shadow-[var(--shadow-sm)]"
                    >
                      <span className="mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center rounded-full border border-primary bg-white text-primary">
                        <SpinLoader size="xs" label="In progress" iconClassName="size-2.5" />
                      </span>
                      <span className="min-w-0 flex-1 break-words font-medium leading-snug text-neutral-900">
                        {todo.content}
                      </span>
                    </div>
                  ))}
                </div>
              )}

              {/* Scrollable task body: pending tasks first, completed tucked below */}
              <div className="min-h-0 flex-1 overflow-y-auto px-2.5 py-2">
                {pendingTodos.length > 0 && (
                  <ol aria-label="Pending tasks" className="space-y-0.5">
                    {pendingTodos.map((todo, idx) => (
                      <li
                        key={`pending-${idx}-${todo.content}`}
                        className="flex items-start gap-2 rounded-md px-2.5 py-1.5 text-xs"
                      >
                        <span className="mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center rounded-full border border-neutral-300 bg-white text-neutral-500">
                          <Circle className="h-1.5 w-1.5 fill-current" />
                        </span>
                        <span className="min-w-0 flex-1 break-words leading-snug text-neutral-800">
                          {todo.content}
                        </span>
                      </li>
                    ))}
                  </ol>
                )}

                {completedTodos.length > 0 && hasOpenTodos && (
                  <div className={cn(pendingTodos.length > 0 && 'mt-2 border-t border-neutral-200/70 pt-2')}>
                    <button
                      type="button"
                      aria-expanded={completedExpanded}
                      onClick={() => setCompletedExpanded((v) => !v)}
                      className="flex w-full cursor-pointer items-center gap-2 rounded-md px-2.5 py-1 text-left text-[0.6875rem] font-medium text-neutral-600 transition-colors hover:bg-neutral-100 hover:text-neutral-900"
                    >
                      <span className="flex h-4 w-4 shrink-0 items-center justify-center">
                        <ChevronDown
                          className={cn(
                            'h-3.5 w-3.5 text-neutral-500 transition-transform duration-150',
                            !completedExpanded && '-rotate-90',
                          )}
                        />
                      </span>
                      <span>Completed</span>
                      <span className="font-mono tabular-nums text-neutral-500">
                        {completedTodos.length}
                      </span>
                    </button>

                    {completedExpanded && (
                      <ol aria-label="Completed tasks" className="mt-0.5 space-y-0.5">
                        {completedTodos.map((todo, idx) => (
                          <CompletedTodoRow key={`done-${idx}-${todo.content}`} content={todo.content} />
                        ))}
                      </ol>
                    )}
                  </div>
                )}

                {completedTodos.length > 0 && !hasOpenTodos && (
                  <ol aria-label="Completed tasks" className="space-y-0.5">
                    {completedTodos.map((todo, idx) => (
                      <CompletedTodoRow key={`done-${idx}-${todo.content}`} content={todo.content} />
                    ))}
                  </ol>
                )}
              </div>
            </>
          )}
        </section>
      )}

      {/* Delegated Agents pane: independently docked & scrollable so long task lists never bury it */}
      {hasAgents && (
        <section
          aria-label="Delegated agents"
          className={cn(
            'flex min-h-0 flex-col overflow-hidden',
            hasTasks && 'border-t border-neutral-200',
            !agentsOpen
              ? 'shrink-0'
              : !hasTasks || !tasksOpen
                ? 'flex-1'
                : 'max-h-[45%] shrink-0',
          )}
        >
          <div
            className={cn(
              'flex h-10 shrink-0 items-center justify-between gap-2 px-3',
              agentsOpen && 'border-b border-neutral-200/70',
            )}
          >
            {hasBothSections ? (
              <button
                type="button"
                aria-expanded={agentsOpen}
                onClick={() => setAgentsCollapsed((c) => !c)}
                className="flex min-w-0 cursor-pointer items-center gap-1.5 rounded-md py-0.5 pr-1 text-left transition-colors hover:text-neutral-900"
              >
                <ChevronDown
                  className={cn(
                    'h-3.5 w-3.5 shrink-0 text-neutral-500 transition-transform duration-150',
                    !agentsOpen && '-rotate-90',
                  )}
                />
                <Bot className="h-3.5 w-3.5 shrink-0 text-neutral-500" />
                <h2 className="text-xs font-semibold text-neutral-900">Agents</h2>
                <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-500">
                  {delegations.length}
                </span>
                {runningDelegationsCount > 0 && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-neutral-200/80 px-1.5 py-0.5 font-mono text-[0.625rem] tabular-nums text-neutral-700">
                    <SpinLoader
                      size="xs"
                      label={`${runningDelegationsCount} running`}
                      iconClassName="size-2.5"
                    />
                    {runningDelegationsCount}
                  </span>
                )}
              </button>
            ) : (
              <div className="flex min-w-0 items-center gap-1.5">
                <Bot className="h-3.5 w-3.5 shrink-0 text-neutral-500" />
                <h2 className="text-xs font-semibold text-neutral-900">Agents</h2>
                <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-500">
                  {delegations.length}
                </span>
                {runningDelegationsCount > 0 && (
                  <span className="inline-flex items-center gap-1 rounded-full bg-neutral-200/80 px-1.5 py-0.5 font-mono text-[0.625rem] tabular-nums text-neutral-700">
                    <SpinLoader
                      size="xs"
                      label={`${runningDelegationsCount} running`}
                      iconClassName="size-2.5"
                    />
                    {runningDelegationsCount}
                  </span>
                )}
              </div>
            )}

            <div className="flex shrink-0 items-center gap-0.5">
              {settledDelegationsCount > 0 && (
                <Button
                  size="xs"
                  variant="ghost"
                  disabled={clearingAgentsMode !== null}
                  onClick={() => void handleClearDelegations('settled')}
                  className="h-6 px-1.5 text-[0.6875rem] text-neutral-600 hover:text-neutral-900"
                >
                  Clear done
                </Button>
              )}
              {runningDelegationsCount > 0 && (
                <Button
                  size="xs"
                  variant="ghost"
                  disabled={clearingAgentsMode !== null}
                  onClick={() => void handleClearDelegations('all')}
                  className="h-6 px-1.5 text-[0.6875rem] text-neutral-600 hover:text-neutral-900"
                >
                  Clear all
                </Button>
              )}
            </div>
          </div>

          {agentsOpen && (
            <div className="min-h-0 flex-1 space-y-1.5 overflow-y-auto px-2.5 py-2">
              {orderedDelegations.map((d) => {
                const isRunning = d.isInProgress;
                const isError = d.status === 'error';
                const isDone = d.status === 'finished';
                return (
                  <div
                    key={d.childSessionId}
                    className={cn(
                      'rounded-lg border px-2.5 py-2 text-xs transition-colors',
                      isRunning
                        ? 'border-primary/45 bg-white shadow-[var(--shadow-sm)]'
                        : isError
                          ? 'border-[var(--danger-border)] bg-[var(--danger-soft)]'
                          : 'border-neutral-200 bg-white',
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
                          <Circle className="h-3.5 w-3.5 text-neutral-500" />
                        )}
                      </span>
                      <Link
                        to={`/session/${d.childSessionId}`}
                        className="min-w-0 flex-1 break-words font-medium leading-snug text-neutral-900 hover:underline"
                      >
                        {d.description || d.childSessionId}
                      </Link>
                      <button
                        type="button"
                        aria-label="Hide agent row"
                        onClick={() => void handleDismissDelegation(d.childSessionId)}
                        className="flex h-5 w-5 shrink-0 cursor-pointer items-center justify-center rounded text-neutral-500 transition-colors hover:bg-neutral-100 hover:text-neutral-900"
                      >
                        <X className="h-3 w-3" />
                      </button>
                    </div>

                    {d.startedAt > 0 && (
                      <div className="mt-1 flex items-center gap-1 font-mono text-[0.625rem] tabular-nums text-neutral-500">
                        <Clock className="h-3 w-3" />
                        <span>{formatTimeOfDay(d.startedAt)}</span>
                        {isRunning && <span>· {formatElapsedSince(d.startedAt, now)}</span>}
                      </div>
                    )}

                    {d.activity && (
                      <p
                        title={d.activity}
                        className={cn(
                          'mt-1 line-clamp-2 break-words text-[0.6875rem] leading-relaxed',
                          isRunning ? 'font-medium text-neutral-700' : 'text-neutral-500',
                        )}
                      >
                        {isRunning ? d.activity : `Last: ${d.activity}`}
                      </p>
                    )}

                    {d.summary && (
                      <p className="mt-1 line-clamp-2 text-[0.6875rem] leading-relaxed text-neutral-600">
                        {d.summary}
                      </p>
                    )}
                  </div>
                );
              })}
            </div>
          )}
        </section>
      )}
    </aside>
  );
}

function CompletedTodoRow({ content }: { content: string }) {
  return (
    <li className="flex items-start gap-2 rounded-md px-2.5 py-1 text-xs">
      <span className="mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center rounded-full border border-emerald-600 bg-emerald-600 text-white">
        <Check className="h-2.5 w-2.5" strokeWidth={3} />
      </span>
      <span className="min-w-0 flex-1 break-words leading-snug text-neutral-500 line-through">
        {content}
      </span>
    </li>
  );
}
