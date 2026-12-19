import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  BadgeCheck,
  BookOpenCheck,
  CheckCircle2,
  FlaskConical,
  ShieldCheck,
  Sparkles,
  X,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { EarnedPlaybook } from '@/api/types';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';

export function PlaybookPanel({ sessionId, running }: { sessionId: string; running: boolean }) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState<string | null>(null);
  const { data, isLoading, refetch } = useQuery({
    queryKey: ['session', sessionId, 'playbooks'],
    queryFn: () => api.listPlaybooks(sessionId),
    enabled: sessionId.length > 0,
    refetchInterval: running ? 4000 : false,
  });

  const playbooks = data?.playbooks ?? [];
  const visible = playbooks.filter((p) => p.status !== 'rejected');
  const adopted = visible.filter((p) => p.status === 'adopted').length;
  const proposed = visible.filter((p) => p.status === 'proposed').length;

  const refresh = () => {
    void refetch();
    void queryClient.invalidateQueries({ queryKey: ['session', sessionId] });
  };

  const runGate = async (playbook: EarnedPlaybook) => {
    setBusy(playbook.id);
    try {
      const response = await api.gatePlaybook(sessionId, playbook.id);
      if (response.gate.passed) toast.success('Gate passed on the current workspace');
      else toast.error('Gate failed — this playbook stays proposed');
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not run the adoption gate');
    } finally {
      setBusy(null);
    }
  };

  const adopt = async (playbook: EarnedPlaybook) => {
    setBusy(playbook.id);
    try {
      await api.adoptPlaybook(sessionId, playbook.id);
      toast.success('Playbook adopted — future sessions in this workspace will see it');
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not adopt this playbook');
      refresh();
    } finally {
      setBusy(null);
    }
  };

  const reject = async (playbook: EarnedPlaybook) => {
    if (playbook.status === 'adopted' && !window.confirm('Revoke this adopted playbook? Future prompts will no longer include it.')) return;
    setBusy(playbook.id);
    try {
      await api.rejectPlaybook(sessionId, playbook.id);
      toast.success(playbook.status === 'adopted' ? 'Playbook revoked' : 'Proposal dismissed');
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not update this playbook');
    } finally {
      setBusy(null);
    }
  };

  return (
    <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2">
            <BookOpenCheck className="h-4 w-4 text-neutral-600" />
            <h3 className="text-sm font-semibold text-neutral-900">Earned playbooks</h3>
          </div>
          <p className="mt-1 max-w-2xl text-xs leading-relaxed text-neutral-500">
            Checks that proved themselves in this workspace become reviewable rules. Nothing is adopted on the model&apos;s word: a playbook must pass a fresh gate run and can be revoked at any time.
          </p>
        </div>
        <div className="flex shrink-0 gap-1.5 text-[0.6875rem] text-neutral-500">
          {adopted > 0 && <span className="rounded-full bg-emerald-50 px-2 py-0.5 text-emerald-700">{adopted} adopted</span>}
          {proposed > 0 && <span className="rounded-full bg-amber-50 px-2 py-0.5 text-amber-700">{proposed} proposed</span>}
        </div>
      </div>

      {isLoading && playbooks.length === 0 ? (
        <p className="mt-4 text-xs text-neutral-500">Looking for checks worth remembering…</p>
      ) : visible.length === 0 ? (
        <div className="mt-4 rounded-xl border border-dashed border-neutral-300 p-4 text-xs text-neutral-500">
          No playbooks yet. Once a verification command passes in a change receipt, it will be proposed here for review — never adopted automatically.
        </div>
      ) : (
        <div className="mt-4 space-y-2">
          {visible.map((playbook) => {
            const gate = playbook.gate;
            const gateStale = gate ? gate.treeHash !== data?.treeHash : false;
            const isBusy = busy === playbook.id;
            const isAdopted = playbook.status === 'adopted';
            return (
              <div key={playbook.id} className={cn('rounded-xl border p-3', isAdopted ? 'border-emerald-200 bg-emerald-50/40' : 'border-neutral-200 bg-neutral-50/50')}>
                <div className="flex flex-wrap items-start gap-2">
                  <div className="min-w-0 flex-1">
                    <div className="flex flex-wrap items-center gap-2">
                      {isAdopted ? <BadgeCheck className="h-4 w-4 text-emerald-600" /> : <Sparkles className="h-4 w-4 text-amber-600" />}
                      <h4 className="text-xs font-semibold text-neutral-900">{playbook.title}</h4>
                      <span className={cn('rounded-full border px-1.5 py-0.5 text-[0.625rem] font-medium uppercase tracking-wide', isAdopted ? 'border-emerald-200 bg-white text-emerald-700' : 'border-amber-200 bg-white text-amber-700')}>
                        {isAdopted ? 'adopted' : 'proposed'}
                      </span>
                    </div>
                    <p className="mt-1 text-xs leading-relaxed text-neutral-700">{playbook.rule}</p>
                    {playbook.command && (
                      <code className="mt-1.5 block rounded-md bg-white px-2 py-1.5 font-mono text-[0.6875rem] whitespace-pre-wrap break-words text-neutral-700">
                        {playbook.command}
                      </code>
                    )}
                    {gate && (
                      <div className={cn('mt-2 flex flex-wrap items-center gap-x-2 gap-y-1 text-[0.6875rem]', gate.passed && !gateStale ? 'text-emerald-700' : 'text-rose-700')}>
                        {gate.passed && !gateStale ? <CheckCircle2 className="h-3 w-3" /> : <XCircle className="h-3 w-3" />}
                        <span>gate {gateStale ? 'stale' : gate.passed ? 'passed' : 'failed'} · exit {gate.exitCode ?? '—'} · {Math.round(gate.durationMs / 100) / 10}s</span>
                        {gate.output && (
                          <details className="w-full">
                            <summary className="cursor-pointer text-neutral-500">show gate output</summary>
                            <pre className="mt-1 max-h-40 overflow-auto whitespace-pre-wrap break-words rounded bg-neutral-950 p-2 font-mono text-[0.625rem] text-neutral-100">{gate.output}</pre>
                          </details>
                        )}
                      </div>
                    )}
                    <details className="mt-2 text-[0.6875rem] text-neutral-500">
                      <summary className="cursor-pointer">captured evidence · {playbook.evidence.length} check{playbook.evidence.length === 1 ? '' : 's'}</summary>
                      <ul className="mt-1 space-y-1">
                        {playbook.evidence.slice(0, 6).map((ref) => (
                          <li key={`${ref.sessionId}-${ref.evidenceSeq}`} className="flex items-center gap-1.5">
                            {ref.passed ? <CheckCircle2 className="h-3 w-3 text-emerald-600" /> : <XCircle className="h-3 w-3 text-rose-600" />}
                            <span className="truncate">{ref.title}</span>
                            <span className="text-neutral-400">#{ref.evidenceSeq} · turn {ref.turn}</span>
                          </li>
                        ))}
                      </ul>
                    </details>
                  </div>
                  <div className="flex shrink-0 flex-wrap gap-1.5">
                    {!isAdopted && (
                      <>
                        <Button size="xs" variant="outline" disabled={isBusy} onClick={() => void runGate(playbook)}>
                          <FlaskConical className="h-3 w-3" /> Run gate
                        </Button>
                        <Button size="xs" disabled={isBusy} onClick={() => void adopt(playbook)}>
                          <ShieldCheck className="h-3 w-3" /> Adopt
                        </Button>
                      </>
                    )}
                    <Button size="xs" variant="ghost" disabled={isBusy} onClick={() => void reject(playbook)}>
                      {isAdopted ? <X className="mr-0.5 h-3 w-3" /> : <X className="h-3 w-3" />}
                      {isAdopted ? 'Revoke' : 'Dismiss'}
                    </Button>
                  </div>
                </div>
              </div>
            );
          })}
        </div>
      )}
    </section>
  );
}
