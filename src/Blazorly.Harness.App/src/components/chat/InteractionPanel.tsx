import { useRef, useState } from 'react';
import { BookOpen, Check, HelpCircle, ShieldAlert } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { AskQuestion, PendingInteraction } from '@/api/types';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { cn } from '@/lib/utils';
import { MarkdownView } from './MarkdownView';

interface InteractionPanelProps {
  interactions: PendingInteraction[];
  onAnswered: () => void;
}

export function InteractionPanel({ interactions, onAnswered }: InteractionPanelProps) {
  if (interactions.length === 0) return null;

  return (
    <div className="mx-auto mb-3 w-full max-w-[76ch] space-y-2.5 px-4">
      {interactions.map((interaction) =>
        interaction.kind === 'approval' ? (
          <ApprovalCard key={interaction.id} interaction={interaction} onAnswered={onAnswered} />
        ) : (
          <QuestionCard key={interaction.id} interaction={interaction} onAnswered={onAnswered} />
        ),
      )}
    </div>
  );
}

function ApprovalCard({ interaction, onAnswered }: { interaction: PendingInteraction; onAnswered: () => void }) {
  const [busy, setBusy] = useState(false);

  const respond = async (decision: 'allowed' | 'rejected' | 'cancelled') => {
    setBusy(true);
    try {
      const res = await api.answerInteraction(interaction.id, decision);
      if (!res.ok) {
        toast.info('That request expired before your response arrived.');
      }
      onAnswered();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to send decision');
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="rounded-xl border border-warning/45 bg-card p-4 shadow-[var(--shadow-md)]">
      <div className="flex items-start gap-3">
        <ShieldAlert className="mt-0.5 h-5 w-5 shrink-0 text-warning" />
        <div className="min-w-0 flex-1 space-y-2">
          <div>
            <p className="text-sm font-semibold text-foreground">
              Approval requested · <code className="font-mono text-xs">{interaction.toolName ?? 'tool'}</code>
            </p>
            {interaction.reason && <p className="mt-1 text-sm text-muted-foreground">{interaction.reason}</p>}
          </div>
          <div className="flex flex-wrap items-center gap-2 pt-1">
            <Button size="sm" disabled={busy} onClick={() => void respond('allowed')}>
              Allow once
            </Button>
            <Button size="sm" variant="destructive" disabled={busy} onClick={() => void respond('rejected')}>
              Reject
            </Button>
            <Button size="sm" variant="ghost" disabled={busy} onClick={() => void respond('cancelled')}>
              Cancel
            </Button>
          </div>
        </div>
      </div>
    </div>
  );
}

function QuestionCard({ interaction, onAnswered }: { interaction: PendingInteraction; onAnswered: () => void }) {
  const questions = interaction.questions ?? [];
  const [answers, setAnswers] = useState<Record<string, string[]>>({});
  const [busy, setBusy] = useState(false);
  const [planOpen, setPlanOpen] = useState(false);
  const planBodyRef = useRef<HTMLDivElement>(null);

  const toggleOption = (q: AskQuestion, label: string) => {
    setAnswers((prev) => {
      const cur = prev[q.id] ?? [];
      let next: string[];
      if (q.multiSelect) {
        next = cur.includes(label) ? cur.filter((x) => x !== label) : [...cur, label];
      } else {
        next = cur.length === 1 && cur[0] === label ? [] : [label];
      }
      return { ...prev, [q.id]: next };
    });
  };

  const setFreeText = (qId: string, value: string) => {
    setAnswers((prev) => ({ ...prev, [qId]: value.trim().length > 0 ? [value] : [] }));
  };

  const answeredCount = questions.filter((q) => (answers[q.id]?.length ?? 0) > 0).length;

  const submitPayload = async (customAnswers?: Record<string, string[]>) => {
    const map = customAnswers ?? answers;
    const parts: string[] = [];
    for (const q of questions) {
      for (const val of map[q.id] ?? []) {
        if (val.trim().length > 0) parts.push(`${q.id}=${val}`);
      }
    }
    if (parts.length === 0) return;

    setBusy(true);
    try {
      const res = await api.answerInteraction(interaction.id, parts.join('\u0001'));
      if (!res.ok) toast.info('That question expired before your answer arrived.');
      setPlanOpen(false);
      onAnswered();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to submit answer');
    } finally {
      setBusy(false);
    }
  };

  const cancel = async () => {
    setBusy(true);
    try {
      await api.answerInteraction(interaction.id, 'cancelled');
      setPlanOpen(false);
      onAnswered();
    } finally {
      setBusy(false);
    }
  };

  const scrollToHeading = (headingText: string) => {
    const body = planBodyRef.current;
    if (!body) return;
    const want = headingText.trim().toLowerCase();
    const headings = body.querySelectorAll('h1, h2, h3, h4');
    let fallback: Element | null = null;
    for (const h of headings) {
      const got = (h.textContent ?? '').trim().toLowerCase();
      if (got === want) {
        h.scrollIntoView({ block: 'start', behavior: 'smooth' });
        return;
      }
      if (!fallback && got.startsWith(want)) fallback = h;
    }
    fallback?.scrollIntoView({ block: 'start', behavior: 'smooth' });
  };

  const singleDocQuestion = interaction.document && questions.length === 1 ? questions[0] : null;

  return (
    <div className="rounded-xl border border-primary/35 bg-card p-4 shadow-[var(--shadow-md)]">
      <div className="flex items-start justify-between gap-3">
        <div className="flex items-center gap-2">
          <HelpCircle className="h-4 w-4 text-primary-text" />
          <span className="text-sm font-semibold text-foreground">
            {interaction.document ? interaction.document.title : 'Input needed'}
          </span>
        </div>
        {questions.length > 1 && (
          <span className="text-xs tabular-nums text-muted-foreground">
            {answeredCount}/{questions.length} answered
          </span>
        )}
      </div>

      {interaction.document && (
        <div className="mt-3 flex items-center justify-between gap-3 rounded-lg border border-border bg-muted/40 px-3 py-2.5">
          <p className="min-w-0 flex-1 truncate text-xs text-muted-foreground">{interaction.document.preview}</p>
          <Button size="xs" variant="outline" onClick={() => setPlanOpen(true)}>
            <BookOpen className="h-3.5 w-3.5" />
            Read document
          </Button>
        </div>
      )}

      <div className="mt-3 space-y-4">
        {questions.map((q) => {
          const picked = answers[q.id] ?? [];
          const hasOptions = Boolean(q.options && q.options.length > 0);
          return (
            <div key={q.id} className="space-y-2">
              <div>
                {q.header && <span className="text-xs font-medium text-primary-text">{q.header}</span>}
                <p className="text-sm text-foreground">{q.question}</p>
              </div>
              {hasOptions ? (
                <div className="grid gap-1.5 sm:grid-cols-2">
                  {q.options!.map((opt) => {
                    const selected = picked.includes(opt.label);
                    return (
                      <button
                        key={opt.label}
                        type="button"
                        onClick={() => toggleOption(q, opt.label)}
                        className={cn(
                          'flex items-start gap-2 rounded-lg border px-3 py-2 text-left text-xs transition-colors cursor-pointer',
                          selected
                            ? 'border-primary bg-primary/10 text-foreground'
                            : 'border-border bg-background hover:border-border-strong hover:bg-accent/40',
                        )}
                      >
                        <span
                          className={cn(
                            'mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center rounded-full border',
                            selected ? 'border-primary bg-primary text-primary-foreground' : 'border-border-strong',
                          )}
                        >
                          {selected && <Check className="h-2.5 w-2.5" strokeWidth={3} />}
                        </span>
                        <span className="min-w-0">
                          <span className="block font-medium text-foreground">{opt.label}</span>
                          {opt.description && (
                            <span className="mt-0.5 block text-muted-foreground">{opt.description}</span>
                          )}
                        </span>
                      </button>
                    );
                  })}
                </div>
              ) : (
                <Input
                  value={picked[0] ?? ''}
                  onChange={(e) => setFreeText(q.id, e.target.value)}
                  placeholder="Type your response…"
                />
              )}
            </div>
          );
        })}
      </div>

      <div className="mt-4 flex items-center justify-end gap-2">
        <Button size="sm" variant="ghost" disabled={busy} onClick={() => void cancel()}>
          Dismiss
        </Button>
        <Button size="sm" disabled={busy || answeredCount === 0} onClick={() => void submitPayload()}>
          {busy ? 'Sending…' : 'Submit'}
        </Button>
      </div>

      {interaction.document && (
        <Dialog open={planOpen} onOpenChange={setPlanOpen}>
          <DialogContent className="flex h-[84vh] max-w-4xl flex-col gap-0 overflow-hidden p-0">
            <DialogHeader className="border-b border-border px-5 py-4">
              <DialogTitle>{interaction.document.title}</DialogTitle>
              <DialogDescription>Review the full document before making your decision.</DialogDescription>
            </DialogHeader>

            <div className="flex min-h-0 flex-1 overflow-hidden">
              {interaction.document.outline.length > 0 && (
                <nav
                  aria-label="Document outline"
                  className="hidden w-56 shrink-0 overflow-y-auto border-r border-border bg-sidebar/50 p-3 md:block"
                >
                  <p className="mb-2 px-2 text-xs font-medium text-muted-foreground">Outline</p>
                  <div className="space-y-0.5">
                    {interaction.document.outline.map((item, idx) => (
                      <button
                        key={`${item.text}-${idx}`}
                        type="button"
                        onClick={() => scrollToHeading(item.text)}
                        className="block w-full truncate rounded-md px-2 py-1 text-left text-xs text-muted-foreground transition-colors hover:bg-accent hover:text-foreground cursor-pointer"
                        style={{ paddingLeft: 8 + (item.level - 1) * 10 }}
                      >
                        {item.text}
                      </button>
                    ))}
                  </div>
                </nav>
              )}

              <div ref={planBodyRef} className="min-w-0 flex-1 overflow-y-auto px-6 py-5">
                <MarkdownView markdown={interaction.document.markdown} settled />
              </div>
            </div>

            <DialogFooter className="border-t border-border bg-sidebar/40 px-5 py-3">
              <Button variant="outline" onClick={() => setPlanOpen(false)}>
                Close
              </Button>
              {singleDocQuestion?.options?.map((opt, idx) => (
                <Button
                  key={opt.label}
                  variant={idx === 0 ? 'default' : 'secondary'}
                  disabled={busy}
                  onClick={() => void submitPayload({ [singleDocQuestion.id]: [opt.label] })}
                >
                  {opt.label}
                </Button>
              ))}
            </DialogFooter>
          </DialogContent>
        </Dialog>
      )}
    </div>
  );
}
