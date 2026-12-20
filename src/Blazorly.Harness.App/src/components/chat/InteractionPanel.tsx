import { useEffect, useRef, useState } from 'react';
import { ArrowLeft, ArrowRight, BookOpen, Check, HelpCircle } from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import type { AskQuestion, PendingInteraction } from '@/api/types';
import {
  DepthOutlineButton,
  SystemAlertBanner,
  ThreeDButton,
} from '@/components/opensource-ui';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { Textarea } from '@/components/ui/textarea';
import { getToolDisplayName } from '@/lib/tool-display';
import { cn } from '@/lib/utils';
import { MarkdownView } from './MarkdownView';

interface InteractionPanelProps {
  interactions: PendingInteraction[];
  onAnswered: () => void;
}

export function InteractionPanel({ interactions, onAnswered }: InteractionPanelProps) {
  if (interactions.length === 0) return null;

  return (
    <div className="mx-auto mb-3 w-full max-w-[76ch] shrink-0 space-y-2.5 px-4">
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
    <SystemAlertBanner
      tone="warning"
      appName="Approval requested"
      title={getToolDisplayName(interaction.toolName)}
      description={
        <div className="space-y-2.5">
          {interaction.reason && <p className="text-sm text-neutral-600">{interaction.reason}</p>}
          <div className="flex flex-wrap items-center gap-2 pt-0.5">
            <ThreeDButton size="xs" variant="solid" disabled={busy} onClick={() => void respond('allowed')}>
              Allow once
            </ThreeDButton>
            <ThreeDButton size="xs" variant="danger" disabled={busy} onClick={() => void respond('rejected')}>
              Reject
            </ThreeDButton>
            <Button size="xs" variant="ghost" disabled={busy} onClick={() => void respond('cancelled')}>
              Cancel
            </Button>
          </div>
        </div>
      }
    />
  );
}

function QuestionCard({ interaction, onAnswered }: { interaction: PendingInteraction; onAnswered: () => void }) {
  const questions = interaction.questions ?? [];
  const [answers, setAnswers] = useState<Record<string, string[]>>({});
  const [otherText, setOtherText] = useState<Record<string, string>>({});
  const [otherPicked, setOtherPicked] = useState<Record<string, boolean>>({});
  const [step, setStep] = useState(0);
  const [busy, setBusy] = useState(false);
  const [planOpen, setPlanOpen] = useState(false);
  const planBodyRef = useRef<HTMLDivElement>(null);
  const ownAnswerRef = useRef<HTMLTextAreaElement>(null);

  const safeStep = Math.min(step, Math.max(0, questions.length - 1));
  const current = questions[safeStep];
  const isMultiQuestion = questions.length > 1;
  const isLastStep = safeStep >= questions.length - 1;
  const currentPicked = current ? answers[current.id] ?? [] : [];
  const currentHasOptions = Boolean(current?.options?.length);
  const currentOther = current ? otherText[current.id] ?? '' : '';
  const currentOtherPicked = Boolean(current && otherPicked[current.id]);
  const currentAnswered = currentPicked.some((value) => value.trim().length > 0)
    || (currentHasOptions && currentOtherPicked && currentOther.trim().length > 0);

  useEffect(() => {
    if (step >= questions.length && questions.length > 0) setStep(questions.length - 1);
  }, [questions.length, step]);

  useEffect(() => {
    if (!currentOtherPicked) return;
    const frame = window.requestAnimationFrame(() => {
      ownAnswerRef.current?.scrollIntoView({ block: 'nearest' });
    });
    return () => window.cancelAnimationFrame(frame);
  }, [current?.id, currentOtherPicked]);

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
    if (!q.multiSelect) {
      setOtherPicked((prev) => (prev[q.id] ? { ...prev, [q.id]: false } : prev));
    }
  };

  const setFreeText = (qId: string, value: string) => {
    setAnswers((prev) => ({ ...prev, [qId]: value.trim().length > 0 ? [value] : [] }));
  };

  const setOwnText = (qId: string, value: string) => {
    setOtherText((prev) => ({ ...prev, [qId]: value }));
  };

  const toggleOther = (q: AskQuestion) => {
    const next = !otherPicked[q.id];
    setOtherPicked((prev) => ({ ...prev, [q.id]: next }));
    if (next && !q.multiSelect) setAnswers((prev) => ({ ...prev, [q.id]: [] }));
  };

  const answeredCount = questions.filter((q) =>
    (answers[q.id]?.some((value) => value.trim().length > 0) ?? false)
    || (Boolean(q.options?.length) && Boolean(otherPicked[q.id]) && (otherText[q.id]?.trim().length ?? 0) > 0),
  ).length;

  const submitPayload = async (customAnswers?: Record<string, string[]>) => {
    const map = customAnswers ?? answers;
    const parts: string[] = [];
    for (const q of questions) {
      for (const val of map[q.id] ?? []) {
        if (val.trim().length > 0) parts.push(`${q.id}=${val}`);
      }
      if (!customAnswers && q.options?.length && otherPicked[q.id]) {
        const typed = otherText[q.id]?.trim();
        if (typed) parts.push(`${q.id}=${typed}`);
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
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to dismiss question');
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
  const questionLabelId = current ? `ask-${interaction.id}-q-${current.id}` : undefined;

  if (!current) return null;

  return (
    <div className="flex max-h-[min(52dvh,28rem)] min-h-0 flex-col overflow-hidden rounded-2xl border border-primary/25 bg-white shadow-[var(--shadow-md)]">
      {/* Header: title, wizard position, and answered count stay visible while the question body scrolls. */}
      <div className="flex shrink-0 items-center justify-between gap-3 px-4 py-3">
        <div className="flex min-w-0 items-center gap-2">
          <HelpCircle className="h-4 w-4 shrink-0 text-primary-text" />
          <span className="truncate text-sm font-semibold text-neutral-900">
            {interaction.document ? interaction.document.title : 'Input needed'}
          </span>
        </div>
        <div className="flex shrink-0 items-center gap-2">
          {isMultiQuestion && (
            <span className="font-mono text-[0.6875rem] tabular-nums text-neutral-600">
              Question {safeStep + 1} of {questions.length}
            </span>
          )}
          {isMultiQuestion && answeredCount > 0 && (
            <span className="rounded-full bg-neutral-100 px-2 py-0.5 font-mono text-[0.625rem] tabular-nums text-neutral-600">
              {answeredCount} answered
            </span>
          )}
        </div>
      </div>

      {isMultiQuestion && (
        <div
          role="progressbar"
          aria-label="Question progress"
          aria-valuemin={1}
          aria-valuemax={questions.length}
          aria-valuenow={safeStep + 1}
          className="h-[2px] w-full shrink-0 bg-neutral-200/80"
        >
          <div
            className="h-full bg-primary transition-[width] duration-200 ease-out"
            style={{ width: `${((safeStep + 1) / questions.length) * 100}%` }}
          />
        </div>
      )}

      {interaction.document && (
        <div className="flex shrink-0 items-center justify-between gap-3 border-b border-neutral-200/70 bg-neutral-50/60 px-4 py-2">
          <p className="min-w-0 flex-1 truncate text-xs text-neutral-600">{interaction.document.preview}</p>
          <DepthOutlineButton size="xs" onClick={() => setPlanOpen(true)}>
            <BookOpen className="h-3.5 w-3.5" />
            Read document
          </DepthOutlineButton>
        </div>
      )}

      {/* Scrollable body: one question at a time in a wizard, so 10 questions never grow the card. */}
      <div
        key={`${interaction.id}-${current.id}`}
        className="min-h-0 flex-1 overflow-y-auto px-4 py-3"
      >
        <div className="space-y-2.5">
          <div className="space-y-1">
            {current.header && (
              <span className="block font-mono text-[0.625rem] font-medium tracking-wider text-neutral-500 uppercase">
                {current.header}
              </span>
            )}
            <p id={questionLabelId} className="text-sm leading-relaxed text-neutral-900">
              {current.question}
            </p>
          </div>

          {current.options && current.options.length > 0 ? (
            <div
              role="group"
              aria-labelledby={questionLabelId}
              className="space-y-1"
            >
              {current.options.map((opt) => {
                const selected = currentPicked.includes(opt.label);
                return (
                  <button
                    key={opt.label}
                    type="button"
                    aria-pressed={selected}
                    onClick={() => toggleOption(current, opt.label)}
                    className={cn(
                      'flex w-full cursor-pointer items-start gap-2.5 rounded-lg border px-3 py-2 text-left text-xs transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring',
                      selected
                        ? 'border-primary bg-neutral-50 text-neutral-900'
                        : 'border-neutral-200 bg-white hover:border-neutral-300 hover:bg-neutral-50',
                    )}
                  >
                    <span
                      className={cn(
                        'mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center border',
                        current.multiSelect ? 'rounded-[4px]' : 'rounded-full',
                        selected
                          ? 'border-primary bg-primary text-primary-foreground'
                          : 'border-neutral-300 bg-white',
                      )}
                    >
                      {selected && <Check className="h-2.5 w-2.5" strokeWidth={3} />}
                    </span>
                    <span className="min-w-0 flex-1">
                      <span className="block font-medium leading-snug text-neutral-900">{opt.label}</span>
                      {opt.description && (
                        <span className="mt-0.5 block line-clamp-2 text-[0.6875rem] leading-relaxed text-neutral-600">
                          {opt.description}
                        </span>
                      )}
                    </span>
                  </button>
                );
              })}
              <button
                type="button"
                aria-pressed={currentOtherPicked}
                onClick={() => toggleOther(current)}
                className={cn(
                  'flex w-full cursor-pointer items-start gap-2.5 rounded-lg border px-3 py-2 text-left text-xs transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring',
                  currentOtherPicked
                    ? 'border-primary bg-neutral-50 text-neutral-900'
                    : 'border-neutral-200 bg-white hover:border-neutral-300 hover:bg-neutral-50',
                )}
              >
                <span
                  className={cn(
                    'mt-0.5 flex h-4 w-4 shrink-0 items-center justify-center border',
                    current.multiSelect ? 'rounded-[4px]' : 'rounded-full',
                    currentOtherPicked
                      ? 'border-primary bg-primary text-primary-foreground'
                      : 'border-neutral-300 bg-white',
                  )}
                >
                  {currentOtherPicked && <Check className="h-2.5 w-2.5" strokeWidth={3} />}
                </span>
                <span className="min-w-0 flex-1">
                  <span className="block font-medium leading-snug text-neutral-900">Other</span>
                  <span className="mt-0.5 block text-[0.6875rem] leading-relaxed text-neutral-600">
                    {current.multiSelect ? 'Add your own answer.' : 'Write your own answer instead.'}
                  </span>
                </span>
              </button>
              {currentOtherPicked && (
                <Textarea
                  ref={ownAnswerRef}
                  autoFocus
                  rows={2}
                  value={currentOther}
                  onChange={(e) => setOwnText(current.id, e.target.value)}
                  aria-label={`Your own answer to: ${current.question}`}
                  placeholder="Write your own answer…"
                  className="min-h-[68px] scroll-mb-2 resize-y text-xs leading-relaxed placeholder:text-neutral-500"
                />
              )}
            </div>
          ) : (
            <Textarea
              rows={2}
              value={currentPicked[0] ?? ''}
              onChange={(e) => setFreeText(current.id, e.target.value)}
              aria-label={current.question}
              placeholder="Type your response…"
              className="min-h-[68px] resize-y text-xs leading-relaxed placeholder:text-neutral-500"
            />
          )}

          {current.multiSelect && (
            <p className="text-[0.6875rem] text-neutral-500">Select all that apply.</p>
          )}
        </div>
      </div>

      {/* Footer stays fixed while the body scrolls; wizard navigation knows the last step. */}
      <div className="flex shrink-0 items-center justify-between gap-2 border-t border-neutral-200/70 bg-neutral-50/50 px-4 py-2.5">
        <Button
          size="sm"
          variant="ghost"
          disabled={busy}
          onClick={() => void cancel()}
          className="text-neutral-600"
        >
          Dismiss
        </Button>
        <div className="flex items-center gap-1.5">
          {isMultiQuestion && safeStep > 0 && (
            <Button
              size="sm"
              variant="ghost"
              disabled={busy}
              onClick={() => setStep((s) => Math.max(0, Math.min(s, questions.length - 1) - 1))}
              className="text-neutral-700"
            >
              <ArrowLeft className="h-3.5 w-3.5" />
              Back
            </Button>
          )}
          {isMultiQuestion && !isLastStep ? (
            <ThreeDButton
              size="sm"
              disabled={busy}
              onClick={() => setStep((s) => Math.min(questions.length - 1, Math.max(s, safeStep) + 1))}
            >
              {currentAnswered ? 'Next' : 'Skip'}
              <ArrowRight className="h-3.5 w-3.5" />
            </ThreeDButton>
          ) : (
            <ThreeDButton
              size="sm"
              disabled={busy || answeredCount === 0}
              onClick={() => void submitPayload()}
            >
              {busy ? 'Sending…' : isMultiQuestion ? 'Submit answers' : 'Submit'}
            </ThreeDButton>
          )}
        </div>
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
