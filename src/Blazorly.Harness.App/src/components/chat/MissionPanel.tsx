import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertOctagon, Flag, Pencil, Target } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';

export function MissionPanel({ sessionId }: { sessionId: string }) {
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState(false);
  const [saving, setSaving] = useState(false);
  const [title, setTitle] = useState('');
  const [objective, setObjective] = useState('');
  const [maxTokens, setMaxTokens] = useState('');
  const [maxMinutes, setMaxMinutes] = useState('');
  const [maxCostUsd, setMaxCostUsd] = useState('');

  const { data } = useQuery({
    queryKey: ['session', sessionId, 'mission'],
    queryFn: () => api.getMission(sessionId),
    enabled: sessionId.length > 0,
  });
  const mission = data?.mission ?? null;
  const receiptStatus = data?.receiptStatus ?? 'unverified';

  useEffect(() => {
    if (!mission) return;
    setTitle(mission.title);
    setObjective(mission.objective);
    setMaxTokens(mission.maxTokens ? String(mission.maxTokens) : '');
    setMaxMinutes(mission.maxMinutes ? String(mission.maxMinutes) : '');
    setMaxCostUsd(mission.maxCostUsd ? String(mission.maxCostUsd) : '');
  }, [mission?.missionId, mission?.maxTokens, mission?.maxMinutes, mission?.maxCostUsd]);

  useEffect(() => {
    setEditing(false);
    setTitle('');
    setObjective('');
    setMaxTokens('');
    setMaxMinutes('');
    setMaxCostUsd('');
  }, [sessionId]);

  const save = async () => {
    if (!objective.trim()) {
      toast.error('Give the mission an objective.');
      return;
    }
    const tokens = maxTokens.trim() ? Number(maxTokens) : null;
    const minutes = maxMinutes.trim() ? Number(maxMinutes) : null;
    const dollars = maxCostUsd.trim() ? Number(maxCostUsd) : null;
    if ((tokens !== null && (!Number.isFinite(tokens) || tokens <= 0)) || (minutes !== null && (!Number.isFinite(minutes) || minutes <= 0)) || (dollars !== null && (!Number.isFinite(dollars) || dollars <= 0))) {
      toast.error('Budgets must be positive numbers.');
      return;
    }
    setSaving(true);
    try {
      await api.setMission({
        sessionId,
        title: title.trim() || 'Workspace mission',
        objective: objective.trim(),
        maxTokens: tokens,
        maxMinutes: minutes,
        maxCostUsd: dollars,
      });
      toast.success(mission ? 'Mission budget updated — the budget window restarted' : 'Mission set');
      setEditing(false);
      void queryClient.invalidateQueries({ queryKey: ['session', sessionId] });
      void queryClient.invalidateQueries({ queryKey: ['inbox'] });
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not save the mission');
    } finally {
      setSaving(false);
    }
  };

  const phase = mission?.paused
    ? 'Budget paused'
    : receiptStatus === 'proven'
      ? 'Definition of done proven'
      : 'Active';

  return (
    <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2">
            <Target className="h-4 w-4 text-neutral-600" />
            <h3 className="text-sm font-semibold text-neutral-900">Mission</h3>
            {mission && (
              <span className={cn(
                'rounded-full border px-1.5 py-0.5 text-[0.625rem] font-semibold uppercase tracking-wide',
                mission.paused ? 'border-amber-200 bg-amber-50 text-amber-700' : receiptStatus === 'proven' ? 'border-emerald-200 bg-emerald-50 text-emerald-700' : 'border-neutral-200 bg-neutral-50 text-neutral-600',
              )}>
                {phase}
              </span>
            )}
          </div>
          <p className="mt-1 max-w-2xl text-xs leading-relaxed text-neutral-500">
            Give this chat an explicit outcome and a hard token or wall-clock budget. The runtime stops the next model request when the budget is reached. Definition of done is the acceptance contract below.
          </p>
        </div>
        {!editing && (
          <Button size="xs" variant="outline" onClick={() => setEditing(true)}>
            {mission ? <><Pencil className="h-3 w-3" /> Adjust budget</> : <><Flag className="h-3 w-3" /> Set mission</>}
          </Button>
        )}
      </div>

      {mission && !editing && (
        <div className="mt-4 space-y-3">
          <div>
            <p className="text-sm font-medium text-neutral-900">{mission.title}</p>
            <p className="mt-0.5 whitespace-pre-wrap text-xs leading-relaxed text-neutral-600">{mission.objective}</p>
          </div>
          {mission.paused && (
            <div className="flex items-start gap-2 rounded-lg border border-amber-200 bg-amber-50 p-2.5 text-xs text-amber-800">
              <AlertOctagon className="mt-0.5 h-4 w-4 shrink-0" />
              <span>{mission.pausedReason ?? 'The mission is paused.'} Adjust the budget to restart the window and resume.</span>
            </div>
          )}
          <div className="grid gap-3 sm:grid-cols-3">
            <BudgetBar label="Tokens" used={mission.tokensUsed} limit={mission.maxTokens ?? null} format={(n) => n.toLocaleString()} />
            <BudgetBar label="Wall time" used={mission.elapsedMs} limit={mission.maxMinutes ? mission.maxMinutes * 60_000 : null} format={formatDuration} />
            <BudgetBar
              label="Estimated cost"
              used={mission.costUsd ?? 0}
              limit={mission.maxCostUsd ?? null}
              format={(n) => `$${n.toFixed(n > 0 && n < 0.01 ? 4 : 2)}`}
              unknown={mission.maxCostUsd ? mission.costUsd == null : false}
            />
          </div>
        </div>
      )}

      {editing && (
        <div className="mt-4 space-y-3">
          <label className="block text-xs font-medium text-neutral-700">
            Title
            <input
              value={title}
              onChange={(e) => setTitle(e.target.value)}
              placeholder="Workspace mission"
              className="mt-1.5 h-8 w-full rounded-lg border border-neutral-300 bg-white px-2.5 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
            />
          </label>
          <label className="block text-xs font-medium text-neutral-700">
            Objective
            <textarea
              value={objective}
              onChange={(e) => setObjective(e.target.value)}
              rows={3}
              placeholder="What should be true when this mission is finished?"
              className="mt-1.5 w-full resize-y rounded-lg border border-neutral-300 bg-white px-2.5 py-2 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
            />
          </label>
          <div className="grid gap-3 sm:grid-cols-3">
            <label className="block text-xs font-medium text-neutral-700">
              Token budget — optional
              <input
                type="number"
                min={1}
                value={maxTokens}
                onChange={(e) => setMaxTokens(e.target.value)}
                placeholder="No limit"
                className="mt-1.5 h-8 w-full rounded-lg border border-neutral-300 bg-white px-2.5 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
              />
            </label>
            <label className="block text-xs font-medium text-neutral-700">
              Time budget (minutes) — optional
              <input
                type="number"
                min={1}
                value={maxMinutes}
                onChange={(e) => setMaxMinutes(e.target.value)}
                placeholder="No limit"
                className="mt-1.5 h-8 w-full rounded-lg border border-neutral-300 bg-white px-2.5 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
              />
            </label>
            <label className="block text-xs font-medium text-neutral-700">
              Cost budget (USD) — optional
              <input
                type="number"
                min={0}
                step="0.01"
                value={maxCostUsd}
                onChange={(e) => setMaxCostUsd(e.target.value)}
                placeholder="Requires model prices"
                className="mt-1.5 h-8 w-full rounded-lg border border-neutral-300 bg-white px-2.5 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
              />
            </label>
          </div>
          <p className="text-[0.6875rem] text-neutral-500">
            Saving always starts a fresh budget window. Used tokens come from settled assistant responses in this chat. A cost budget is enforced only once every model used by the chat has a price in Settings → Portfolio &amp; cost.
          </p>
          <div className="flex gap-2">
            <Button size="sm" disabled={saving} onClick={() => void save()}>
              {saving ? 'Saving…' : mission ? 'Save and restart budget' : 'Start mission'}
            </Button>
            <Button size="sm" variant="ghost" disabled={saving} onClick={() => setEditing(false)}>Cancel</Button>
          </div>
        </div>
      )}
    </section>
  );
}

function BudgetBar({
  label,
  used,
  limit,
  format,
  unknown = false,
}: {
  label: string;
  used: number;
  limit: number | null;
  format: (n: number) => string;
  unknown?: boolean;
}) {
  const pct = limit && limit > 0 && !unknown ? Math.min(100, Math.round((used / limit) * 100)) : null;
  return (
    <div>
      <div className="flex items-center justify-between gap-2 text-[0.6875rem]">
        <span className="font-medium text-neutral-600">{label}</span>
        <span className="tabular-nums text-neutral-500">
          {unknown ? 'cost unknown — add model prices' : `${format(used)}${limit ? ` / ${format(limit)}` : ' · no limit'}`}
        </span>
      </div>
      <div className="mt-1.5 h-1.5 overflow-hidden rounded-full bg-neutral-100">
        {pct !== null && <div className={cn('h-full rounded-full transition-all', pct >= 100 ? 'bg-rose-500' : pct >= 80 ? 'bg-amber-500' : 'bg-emerald-500')} style={{ width: `${pct}%` }} />}
      </div>
    </div>
  );
}

function formatDuration(ms: number) {
  const minutes = Math.floor(ms / 60_000);
  if (minutes < 60) return `${minutes}m`;
  return `${Math.floor(minutes / 60)}h ${minutes % 60}m`;
}
