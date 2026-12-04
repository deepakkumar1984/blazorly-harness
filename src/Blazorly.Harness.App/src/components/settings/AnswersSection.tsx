import { AlertTriangle, Check } from 'lucide-react';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { cn } from '@/lib/utils';

interface AnswersSectionProps {
  value: string;
  onChange: (style: string) => void;
  terseOutputOn: boolean;
  settingsFilePath: string;
  onJumpToTokenSaver: () => void;
}

const STYLES = [
  {
    id: 'layered',
    title: 'Plain first',
    badge: 'Recommended',
    description: 'Short plain summary up front, exact technical details below.',
  },
  {
    id: 'simple',
    title: 'Plain only',
    badge: null,
    description: 'Plain language only. Technical detail only when asked.',
  },
  {
    id: 'technical',
    title: 'Technical',
    badge: null,
    description: 'Engineer report: Summary, Verification, and Risks.',
  },
] as const;

export function AnswersSection({
  value,
  onChange,
  terseOutputOn,
  onJumpToTokenSaver,
}: AnswersSectionProps) {
  const activeStyle = STYLES.find((s) => s.id === value) ?? STYLES[0];

  return (
    <div className="space-y-5">
      <div>
        <h2 className="text-base font-semibold tracking-tight text-foreground">Answer style</h2>
        <p className="mt-0.5 text-xs text-muted-foreground">
          Controls how replies are structured across every workspace, from the next message after you save.
        </p>
      </div>

      {terseOutputOn && (
        <div
          role="status"
          className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-warning/35 bg-[var(--warning-soft)] px-4 py-2.5 text-xs text-warning"
        >
          <span className="flex items-center gap-2 font-medium">
            <AlertTriangle className="h-4 w-4 shrink-0" />
            Paused while Terse output is enabled in Token saver.
          </span>
          <Button size="xs" variant="outline" onClick={onJumpToTokenSaver}>
            Open Token saver
          </Button>
        </div>
      )}

      {/* 3-column selectable style strip */}
      <div role="radiogroup" aria-label="Answer style" className="grid gap-2.5 sm:grid-cols-3">
        {STYLES.map((opt) => {
          const selected = value === opt.id;
          return (
            <button
              key={opt.id}
              type="button"
              role="radio"
              aria-checked={selected}
              onClick={() => onChange(opt.id)}
              className={cn(
                'flex flex-col items-start gap-1.5 rounded-xl border bg-card p-3.5 text-left transition-colors cursor-pointer',
                selected
                  ? 'border-primary bg-primary/[0.06] ring-1 ring-primary/25'
                  : 'border-border hover:border-border-strong',
              )}
            >
              <span className="flex w-full items-center justify-between gap-2">
                <span className="flex items-center gap-1.5">
                  <span className="text-sm font-medium text-foreground">{opt.title}</span>
                  {opt.badge && <Badge variant="default">{opt.badge}</Badge>}
                </span>
                <span
                  className={cn(
                    'flex h-4 w-4 shrink-0 items-center justify-center rounded-full border',
                    selected ? 'border-primary bg-primary text-primary-foreground' : 'border-border-strong',
                  )}
                >
                  {selected && <Check className="h-2.5 w-2.5" strokeWidth={3} />}
                </span>
              </span>
              <span className="text-xs leading-relaxed text-muted-foreground">{opt.description}</span>
            </button>
          );
        })}
      </div>

      {/* Live synced sample output preview */}
      <section className="overflow-hidden rounded-xl border border-border bg-card">
        <div className="flex items-center justify-between border-b border-border bg-muted/35 px-4 py-2 text-xs">
          <span className="font-medium text-foreground">Sample response · {activeStyle.title}</span>
          <span className="text-[11px] text-muted-foreground">Example output for “Fix sign-in expiry”</span>
        </div>

        <div className="space-y-2.5 bg-background/40 px-4 py-4 text-xs leading-relaxed text-foreground">
          {activeStyle.id === 'layered' && (
            <>
              <div>
                <p className="font-semibold text-foreground">What happened</p>
                <p className="mt-0.5 text-muted-foreground">
                  Sign-in works again. You can sign in with your normal password.
                </p>
              </div>
              <div className="border-t border-border/60 pt-2.5">
                <p className="font-semibold text-foreground">Technical details</p>
                <p className="mt-0.5 text-muted-foreground">
                  Fixed token expiry handling in <code className="rounded bg-muted px-1 py-0.5 font-mono text-foreground">Login.cs</code>.
                  All 42 tests passed.
                </p>
              </div>
            </>
          )}

          {activeStyle.id === 'simple' && (
            <p className="text-muted-foreground">
              Sign-in works again. You can sign in with your normal password. Nothing else needs your attention.
            </p>
          )}

          {activeStyle.id === 'technical' && (
            <div className="space-y-1.5 text-muted-foreground">
              <p>
                <strong className="text-foreground">Summary</strong> — fixed token expiry handling in{' '}
                <code className="rounded bg-muted px-1 py-0.5 font-mono text-foreground">Login.cs</code>.
              </p>
              <p>
                <strong className="text-foreground">Verification</strong> — full suite: 42 passed, 0 failed.
              </p>
              <p>
                <strong className="text-foreground">Risks</strong> — sessions issued before the fix expire once and must
                sign in again.
              </p>
            </div>
          )}
        </div>
      </section>

      <p className="text-[11px] text-muted-foreground">
        Workspace Agent setup instructions still apply; this setting only shapes answer formatting. Multi-step answers
        can also include Mermaid flowcharts rendered inline in chat.
      </p>
    </div>
  );
}
