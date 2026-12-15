import { Check } from 'lucide-react';
import { DepthOutlineButton, SystemAlertBanner } from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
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
        <h2 className="text-base font-semibold tracking-tight text-neutral-900">Answer style</h2>
        <p className="mt-0.5 text-xs text-neutral-500">
          Controls how replies are structured across every workspace, from the next message after you save.
        </p>
      </div>

      {terseOutputOn && (
        <SystemAlertBanner
          tone="warning"
          title="Paused while Terse output is enabled in Token saver"
          action={
            <DepthOutlineButton size="xs" onClick={onJumpToTokenSaver}>
              Open Token saver
            </DepthOutlineButton>
          }
        />
      )}

      {/* 3-column selectable style strip */}
      <div role="radiogroup" aria-label="Answer style" className="grid gap-2.5 md:grid-cols-3">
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
                'flex cursor-pointer flex-col items-start gap-1.5 rounded-xl border p-3.5 text-left transition-colors',
                selected
                  ? 'border-primary bg-neutral-50'
                  : 'border-neutral-200 bg-white hover:border-neutral-300',
              )}
            >
              <span className="flex w-full items-center justify-between gap-2">
                <span className="flex items-center gap-1.5">
                  <span className="text-sm font-medium text-neutral-900">{opt.title}</span>
                  {opt.badge && <Badge variant="default">{opt.badge}</Badge>}
                </span>
                <span
                  className={cn(
                    'flex h-4 w-4 shrink-0 items-center justify-center rounded-full border',
                    selected ? 'border-primary bg-primary text-primary-foreground' : 'border-neutral-300',
                  )}
                >
                  {selected && <Check className="h-2.5 w-2.5" strokeWidth={3} />}
                </span>
              </span>
              <span className="text-xs leading-relaxed text-neutral-500">{opt.description}</span>
            </button>
          );
        })}
      </div>

      {/* Live synced sample output preview */}
      <section className="overflow-hidden rounded-2xl border border-neutral-200 bg-white">
        <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-4 py-2 text-xs">
          <span className="font-medium text-neutral-900">Sample response · {activeStyle.title}</span>
          <span className="text-[0.6875rem] text-neutral-400">Example output for “Fix sign-in expiry”</span>
        </div>

        <div className="space-y-2.5 bg-white px-4 py-4 text-xs leading-relaxed text-neutral-700">
          {activeStyle.id === 'layered' && (
            <>
              <div>
                <p className="font-semibold text-neutral-900">What happened</p>
                <p className="mt-0.5 text-neutral-500">
                  Sign-in works again. You can sign in with your normal password.
                </p>
              </div>
              <div className="border-t border-neutral-100 pt-2.5">
                <p className="font-semibold text-neutral-900">Technical details</p>
                <p className="mt-0.5 text-neutral-500">
                  Fixed token expiry handling in{' '}
                  <code className="rounded border border-neutral-200 bg-neutral-50 px-1 py-0.5 font-mono text-neutral-900">
                    Login.cs
                  </code>
                  . All 42 tests passed.
                </p>
              </div>
            </>
          )}

          {activeStyle.id === 'simple' && (
            <p className="text-neutral-500">
              Sign-in works again. You can sign in with your normal password. Nothing else needs your attention.
            </p>
          )}

          {activeStyle.id === 'technical' && (
            <div className="space-y-1.5 text-neutral-500">
              <p>
                <strong className="text-neutral-900">Summary</strong> — fixed token expiry handling in{' '}
                <code className="rounded border border-neutral-200 bg-neutral-50 px-1 py-0.5 font-mono text-neutral-900">
                  Login.cs
                </code>
                .
              </p>
              <p>
                <strong className="text-neutral-900">Verification</strong> — full suite: 42 passed, 0 failed.
              </p>
              <p>
                <strong className="text-neutral-900">Risks</strong> — sessions issued before the fix expire once and
                must sign in again.
              </p>
            </div>
          )}
        </div>
      </section>

      <p className="text-[0.6875rem] text-neutral-400">
        Workspace Agent setup instructions still apply; this setting only shapes answer formatting. Multi-step answers
        can also include Mermaid flowcharts rendered inline in chat.
      </p>
    </div>
  );
}
