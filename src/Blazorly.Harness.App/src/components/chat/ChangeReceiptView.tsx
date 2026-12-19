import { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  CheckCircle2,
  ClipboardCopy,
  Clock3,
  FileCheck2,
  FlaskConical,
  Pencil,
  RotateCcw,
  ShieldCheck,
  XCircle,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { ReceiptEvidence } from '@/api/types';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { cn } from '@/lib/utils';
import { CheckpointTimeline } from '@/components/chat/CheckpointTimeline';
import { PlaybookPanel } from '@/components/chat/PlaybookPanel';
import { MissionPanel } from '@/components/chat/MissionPanel';

interface ChangeReceiptViewProps {
  sessionId: string;
  running: boolean;
}

const STATUS_META: Record<string, { label: string; tone: string; icon: typeof ShieldCheck }> = {
  proven: { label: 'Proven', tone: 'border-emerald-200 bg-emerald-50 text-emerald-800', icon: ShieldCheck },
  partial: { label: 'Partly proven', tone: 'border-amber-200 bg-amber-50 text-amber-800', icon: Clock3 },
  failed: { label: 'Failed', tone: 'border-rose-200 bg-rose-50 text-rose-800', icon: XCircle },
  unverified: { label: 'Unverified', tone: 'border-neutral-200 bg-neutral-50 text-neutral-700', icon: AlertTriangle },
};

function linesOf(values: string[]) {
  return values.map((v) => v.trim()).filter(Boolean);
}

export function ChangeReceiptView({ sessionId, running }: ChangeReceiptViewProps) {
  const queryClient = useQueryClient();
  const [editing, setEditing] = useState(false);
  const [criteriaText, setCriteriaText] = useState('');
  const [assumptionsText, setAssumptionsText] = useState('');
  const [nonGoalsText, setNonGoalsText] = useState('');
  const [saving, setSaving] = useState(false);
  const [verifying, setVerifying] = useState(false);
  const [copying, setCopying] = useState(false);

  const { data: receipt, isLoading, error, refetch } = useQuery({
    queryKey: ['session', sessionId, 'receipt'],
    queryFn: () => api.getReceipt(sessionId),
    enabled: sessionId.length > 0,
    refetchInterval: running ? 2000 : false,
  });

  useEffect(() => {
    setEditing(false);
    setVerifying(false);
  }, [sessionId]);

  const checks = useMemo(
    () => (receipt?.evidence ?? []).filter((e) => e.kind === 'check'),
    [receipt],
  );
  const changes = useMemo(
    () => (receipt?.evidence ?? []).filter((e) => e.kind === 'change'),
    [receipt],
  );
  const otherEvidence = useMemo(
    () => (receipt?.evidence ?? []).filter((e) => e.kind !== 'check' && e.kind !== 'change'),
    [receipt],
  );

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ['session', sessionId] });
    void refetch();
  };

  const startEditing = () => {
    if (!receipt) return;
    setCriteriaText(receipt.criteria.map((c) => c.text).join('\n'));
    setAssumptionsText(receipt.assumptions.join('\n'));
    setNonGoalsText(receipt.nonGoals.join('\n'));
    setEditing(true);
  };

  const handleSaveContract = async () => {
    const criteria = linesOf(criteriaText.split('\n'));
    if (criteria.length === 0) {
      toast.error('Add at least one acceptance criterion.');
      return;
    }
    setSaving(true);
    try {
      await api.saveReceiptContract(sessionId, criteria, linesOf(assumptionsText.split('\n')), linesOf(nonGoalsText.split('\n')));
      toast.success('Acceptance contract saved');
      setEditing(false);
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not save the contract');
    } finally {
      setSaving(false);
    }
  };

  const handleVerify = async () => {
    if (verifying) return;
    setVerifying(true);
    try {
      const response = await api.verifyReceipt(sessionId);
      if (response.result.passed) toast.success('Clean-worktree verification passed');
      else toast.error(response.result.error ?? 'Clean-worktree verification failed');
      refresh();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not run clean verification');
    } finally {
      setVerifying(false);
    }
  };

  const handleCopy = async () => {
    if (copying) return;
    setCopying(true);
    try {
      const { markdown } = await api.getReceiptMarkdown(sessionId);
      await navigator.clipboard.writeText(markdown);
      toast.success('Receipt copied as a PR comment');
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not copy the receipt');
    } finally {
      setCopying(false);
    }
  };

  if (isLoading && !receipt) {
    return (
      <div className="mx-auto w-full max-w-5xl space-y-4 p-6">
        <Skeleton className="h-28 w-full rounded-xl" />
        <Skeleton className="h-48 w-full rounded-xl" />
        <Skeleton className="h-48 w-full rounded-xl" />
      </div>
    );
  }

  if (error || !receipt) {
    return (
      <div className="mx-auto max-w-xl p-6 text-sm text-neutral-600">
        <p className="font-medium text-neutral-900">Could not load the change receipt.</p>
        <p className="mt-1">{error instanceof Error ? error.message : 'Unknown error'}</p>
        <Button className="mt-4" size="sm" variant="outline" onClick={() => void refetch()}>
          <RotateCcw className="h-3.5 w-3.5" /> Retry
        </Button>
      </div>
    );
  }

  const meta = STATUS_META[receipt.status] ?? STATUS_META.unverified;
  const StatusIcon = meta.icon;
  const clean = receipt.cleanVerification;
  const provenCount = receipt.criteria.filter((c) => c.status === 'proven').length;

  return (
    <div className="min-h-0 flex-1 overflow-y-auto bg-background">
      <div className="mx-auto w-full max-w-5xl space-y-5 px-4 py-6 sm:px-6">
        <section className={cn('rounded-2xl border p-5 shadow-sm', meta.tone)}>
          <div className="flex flex-wrap items-start justify-between gap-4">
            <div className="min-w-0">
              <div className="flex items-center gap-2">
                <StatusIcon className="h-5 w-5" />
                <h2 className="font-serif text-2xl leading-tight">{meta.label}</h2>
                <span className="rounded-full border border-current/15 px-2 py-0.5 text-[0.6875rem] font-semibold uppercase tracking-wider opacity-75">
                  Change receipt
                </span>
              </div>
              <p className="mt-1.5 max-w-2xl text-sm leading-relaxed">{receipt.summary}</p>
              <div className="mt-3 flex flex-wrap items-center gap-x-4 gap-y-1 text-xs opacity-75">
                <span>{provenCount}/{receipt.criteria.length} criteria proven</span>
                <span title={receipt.treeHash}>workspace seal {receipt.treeHash.slice(0, 12) || 'missing'}</span>
                <span>contract: {receipt.contractSource}</span>
              </div>
            </div>
            <div className="flex shrink-0 flex-wrap gap-2">
              <Button size="sm" variant="outline" disabled={copying} onClick={() => void handleCopy()}>
                <ClipboardCopy className="h-3.5 w-3.5" /> {copying ? 'Copying…' : 'Copy PR comment'}
              </Button>
              <Button size="sm" variant="outline" disabled={verifying || running} onClick={() => void handleVerify()}>
                <FlaskConical className={cn('h-3.5 w-3.5', verifying && 'animate-pulse')} />
                {verifying ? 'Verifying in clean worktree…' : 'Verify clean'}
              </Button>
            </div>
          </div>
        </section>

        <MissionPanel sessionId={sessionId} />

        <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div>
              <h3 className="text-sm font-semibold text-neutral-900">Acceptance contract</h3>
              <p className="mt-0.5 text-xs text-neutral-500">
                What must be true for this work to count as done. Evidence is bound to the workspace seal above.
              </p>
            </div>
            {!editing && (
              <Button size="xs" variant="ghost" onClick={startEditing}>
                <Pencil className="h-3.5 w-3.5" /> Edit criteria
              </Button>
            )}
          </div>

          {editing ? (
            <div className="mt-4 space-y-3">
              <label className="block text-xs font-medium text-neutral-700">
                Criteria — one per line
                <textarea
                  value={criteriaText}
                  onChange={(e) => setCriteriaText(e.target.value)}
                  rows={Math.min(10, Math.max(3, criteriaText.split('\n').length))}
                  className="mt-1.5 w-full resize-y rounded-lg border border-neutral-300 bg-white px-3 py-2 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
                />
              </label>
              <div className="grid gap-3 sm:grid-cols-2">
                <label className="block text-xs font-medium text-neutral-700">
                  Assumptions — optional, one per line
                  <textarea
                    value={assumptionsText}
                    onChange={(e) => setAssumptionsText(e.target.value)}
                    rows={2}
                    className="mt-1.5 w-full resize-y rounded-lg border border-neutral-300 bg-white px-3 py-2 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
                  />
                </label>
                <label className="block text-xs font-medium text-neutral-700">
                  Non-goals — optional, one per line
                  <textarea
                    value={nonGoalsText}
                    onChange={(e) => setNonGoalsText(e.target.value)}
                    rows={2}
                    className="mt-1.5 w-full resize-y rounded-lg border border-neutral-300 bg-white px-3 py-2 text-sm font-normal text-neutral-900 outline-none focus:border-neutral-500 focus:ring-2 focus:ring-neutral-200"
                  />
                </label>
              </div>
              <div className="flex gap-2">
                <Button size="sm" disabled={saving} onClick={() => void handleSaveContract()}>
                  {saving ? 'Saving…' : 'Save contract'}
                </Button>
                <Button size="sm" variant="ghost" onClick={() => setEditing(false)}>
                  Cancel
                </Button>
              </div>
              <p className="text-xs text-neutral-500">
                Saving resets evidence statuses until the agent fresh-attests the new criteria.
              </p>
            </div>
          ) : (
            <>
              <div className="mt-4 space-y-2">
                {receipt.criteria.map((criterion) => {
                  const criterionMeta = STATUS_META[criterion.status] ?? STATUS_META.unverified;
                  const Icon = criterionMeta.icon;
                  return (
                    <div key={criterion.id} className="flex gap-3 rounded-xl border border-neutral-200 bg-neutral-50/60 p-3">
                      <Icon className={cn('mt-0.5 h-4 w-4 shrink-0', criterion.status === 'proven' ? 'text-emerald-600' : criterion.status === 'failed' ? 'text-rose-600' : 'text-neutral-500')} />
                      <div className="min-w-0 flex-1">
                        <div className="flex flex-wrap items-center gap-2">
                          <span className="font-mono text-[0.6875rem] text-neutral-500">{criterion.id}</span>
                          <p className="text-sm text-neutral-900">{criterion.text}</p>
                          <span className={cn('rounded-full border px-1.5 py-0.5 text-[0.625rem] font-semibold uppercase tracking-wide', criterionMeta.tone)}>
                            {criterion.status}
                          </span>
                        </div>
                        {criterion.invalidation && (
                          <p className="mt-1 text-xs text-amber-700">{criterion.invalidation}</p>
                        )}
                        {criterion.note && <p className="mt-1 text-xs text-neutral-600">{criterion.note}</p>}
                        {criterion.evidenceSeqs.length > 0 && (
                          <p className="mt-1 text-[0.6875rem] text-neutral-500">
                            cited evidence: {criterion.evidenceSeqs.map((seq) => `#${seq}`).join(', ')}
                          </p>
                        )}
                      </div>
                    </div>
                  );
                })}
              </div>
              {(receipt.assumptions.length > 0 || receipt.nonGoals.length > 0) && (
                <div className="mt-4 grid gap-3 text-xs text-neutral-600 sm:grid-cols-2">
                  {receipt.assumptions.length > 0 && (
                    <div>
                      <p className="font-semibold text-neutral-700">Assumptions</p>
                      <ul className="mt-1 list-disc space-y-0.5 pl-4">
                        {receipt.assumptions.map((line) => <li key={line}>{line}</li>)}
                      </ul>
                    </div>
                  )}
                  {receipt.nonGoals.length > 0 && (
                    <div>
                      <p className="font-semibold text-neutral-700">Non-goals</p>
                      <ul className="mt-1 list-disc space-y-0.5 pl-4">
                        {receipt.nonGoals.map((line) => <li key={line}>{line}</li>)}
                      </ul>
                    </div>
                  )}
                </div>
              )}
            </>
          )}
        </section>

        {clean && (
          <section className={cn('rounded-2xl border p-5 shadow-sm', clean.stale ? 'border-amber-200 bg-amber-50/50' : clean.passed ? 'border-emerald-200 bg-emerald-50/50' : 'border-rose-200 bg-rose-50/50')}>
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <FileCheck2 className="h-4 w-4" />
                <h3 className="text-sm font-semibold text-neutral-900">Clean-worktree verification</h3>
              </div>
              <span className="text-xs text-neutral-600">
                {clean.stale ? 'Stale — workspace changed after this run' : clean.passed ? 'Passed' : 'Failed'} · {Math.round(clean.durationMs / 100) / 10}s
              </span>
            </div>
            {clean.error && <p className="mt-2 text-xs text-rose-700">{clean.error}</p>}
            <div className="mt-3 space-y-2">
              {clean.results.map((result, index) => (
                <details key={`${result.command}-${index}`} className="rounded-lg border border-neutral-200 bg-white p-2.5" open={!result.passed}>
                  <summary className="flex cursor-pointer items-center gap-2 text-xs">
                    {result.passed ? <CheckCircle2 className="h-3.5 w-3.5 text-emerald-600" /> : <XCircle className="h-3.5 w-3.5 text-rose-600" />}
                    <code className="min-w-0 truncate font-mono text-[0.6875rem] text-neutral-800">{result.command}</code>
                    <span className="ml-auto shrink-0 text-neutral-500">exit {result.exitCode ?? '—'}</span>
                  </summary>
                  <pre className="mt-2 max-h-56 overflow-auto whitespace-pre-wrap break-words rounded bg-neutral-950 p-2 font-mono text-[0.6875rem] leading-relaxed text-neutral-100">{result.output || '(no output)'}</pre>
                </details>
              ))}
            </div>
          </section>
        )}

        <section className="rounded-2xl border border-neutral-200 bg-white p-5 shadow-sm">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div>
              <h3 className="text-sm font-semibold text-neutral-900">Captured evidence</h3>
              <p className="mt-0.5 text-xs text-neutral-500">
                Recorded by the runtime from actual tool results. Evidence becomes stale when the workspace changes.
              </p>
            </div>
            <span className="text-xs text-neutral-500">{receipt.evidence.length} event{receipt.evidence.length === 1 ? '' : 's'}</span>
          </div>
          {receipt.evidence.length === 0 ? (
            <div className="mt-4 rounded-xl border border-dashed border-neutral-300 p-5 text-sm text-neutral-600">
              No evidence yet. Send the task to the agent, or configure criteria and run a check yourself. The receipt only turns green when the cited evidence matches this exact workspace state.
            </div>
          ) : (
            <div className="mt-4 space-y-4">
              <EvidenceGroup title="Verification checks" items={checks} empty="No test, build, or lint command has been captured yet." />
              <EvidenceGroup title="File changes" items={changes} empty="No file edits have been captured yet." />
              {otherEvidence.length > 0 && <EvidenceGroup title="Other commands" items={otherEvidence} defaultOpen={false} />}
            </div>
          )}
        </section>
        <CheckpointTimeline sessionId={sessionId} running={running} />
        <PlaybookPanel sessionId={sessionId} running={running} />
      </div>
    </div>
  );
}

function EvidenceGroup({
  title,
  items,
  empty,
  defaultOpen = true,
}: {
  title: string;
  items: ReceiptEvidence[];
  empty?: string;
  defaultOpen?: boolean;
}) {
  if (items.length === 0 && !empty) return null;
  return (
    <details open={defaultOpen} className="group">
      <summary className="flex cursor-pointer items-center gap-2 text-xs font-semibold text-neutral-700">
        <span>{title}</span>
        <span className="rounded-full bg-neutral-100 px-1.5 py-0.5 font-mono text-[0.625rem] font-normal text-neutral-500">{items.length}</span>
      </summary>
      <div className="mt-2 space-y-2">
        {items.length === 0 && <p className="text-xs text-neutral-500">{empty}</p>}
        {items.map((evidence) => (
          <details key={evidence.seq} className="rounded-xl border border-neutral-200 bg-neutral-50/50 p-3">
            <summary className="flex cursor-pointer list-none flex-wrap items-center gap-x-2 gap-y-1">
              <span className="font-mono text-[0.6875rem] text-neutral-500">#{evidence.seq}</span>
              {evidence.passed
                ? <CheckCircle2 className="h-3.5 w-3.5 shrink-0 text-emerald-600" />
                : <XCircle className="h-3.5 w-3.5 shrink-0 text-rose-600" />}
              <span className="min-w-0 truncate text-xs text-neutral-900">{evidence.title}</span>
              <span className="text-[0.6875rem] text-neutral-500">{evidence.summary}</span>
              {evidence.stale && (
                <span className="rounded-full border border-amber-200 bg-amber-50 px-1.5 py-0.5 text-[0.625rem] font-medium text-amber-700">stale</span>
              )}
              <span className="ml-auto text-[0.625rem] text-neutral-400">turn {evidence.turn} · step {evidence.step}</span>
            </summary>
            <div className="mt-2 space-y-1.5">
              {evidence.command && (
                <code className="block rounded-md bg-white px-2 py-1.5 font-mono text-[0.6875rem] whitespace-pre-wrap break-words text-neutral-700">{evidence.command}</code>
              )}
              {evidence.files.length > 0 && <p className="text-[0.6875rem] text-neutral-500">{evidence.files.join(', ')}</p>}
              {evidence.detail && (
                <pre className="max-h-60 overflow-auto whitespace-pre-wrap break-words rounded-md bg-neutral-950 p-2 font-mono text-[0.6875rem] leading-relaxed text-neutral-100">{evidence.detail}</pre>
              )}
            </div>
          </details>
        ))}
      </div>
    </details>
  );
}
