import { Check, Monitor, Moon, RotateCcw, Sparkles, Sun } from 'lucide-react';
import { toast } from 'sonner';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';
import {
  ACCENT_PRESETS,
  useAppearanceStore,
  type TextSize,
  type ThemeMode,
} from '@/stores/appearance';

export function AppearanceSection() {
  const theme = useAppearanceStore((s) => s.theme);
  const accent = useAppearanceStore((s) => s.accent);
  const textSize = useAppearanceStore((s) => s.textSize);
  const reducedMotion = useAppearanceStore((s) => s.reducedMotion);
  const setTheme = useAppearanceStore((s) => s.setTheme);
  const setAccent = useAppearanceStore((s) => s.setAccent);
  const setTextSize = useAppearanceStore((s) => s.setTextSize);
  const setReducedMotion = useAppearanceStore((s) => s.setReducedMotion);
  const resetAppearance = useAppearanceStore((s) => s.reset);

  return (
    <div className="space-y-5">
      <div className="flex items-end justify-between gap-3">
        <div>
          <h2 className="text-base font-semibold tracking-tight text-foreground">Appearance</h2>
          <p className="mt-0.5 text-xs text-muted-foreground">
            Saved locally and applied live across the workbench.
          </p>
        </div>
        <Button
          size="xs"
          variant="ghost"
          onClick={() => {
            resetAppearance();
            toast.success('Appearance reset to defaults');
          }}
          className="text-muted-foreground"
        >
          <RotateCcw className="h-3.5 w-3.5" />
          Reset
        </Button>
      </div>

      {/* Side-by-side controls + live preview */}
      <div className="grid items-start gap-5 lg:grid-cols-[1fr_300px]">
        <div className="space-y-5">
          {/* Theme polarity */}
          <section className="space-y-2">
            <h3 className="text-xs font-semibold text-foreground">Theme</h3>
            <div className="grid grid-cols-3 gap-2">
              {(
                [
                  { id: 'system', label: 'System', icon: Monitor },
                  { id: 'light', label: 'Daylight', icon: Sun },
                  { id: 'dark', label: 'Obsidian', icon: Moon },
                ] satisfies { id: ThemeMode; label: string; icon: typeof Sun }[]
              ).map((opt) => {
                const Icon = opt.icon;
                const active = theme === opt.id;
                return (
                  <button
                    key={opt.id}
                    type="button"
                    aria-pressed={active}
                    onClick={() => setTheme(opt.id)}
                    className={cn(
                      'flex items-center justify-center gap-2 rounded-lg border px-3 py-2 text-xs font-medium transition-colors cursor-pointer',
                      active
                        ? 'border-primary bg-primary/10 text-foreground ring-1 ring-primary/20'
                        : 'border-border bg-card text-muted-foreground hover:border-border-strong hover:text-foreground',
                    )}
                  >
                    <Icon className="h-3.5 w-3.5" />
                    <span>{opt.label}</span>
                  </button>
                );
              })}
            </div>
          </section>

          {/* Contrast-verified accents */}
          <section className="space-y-2">
            <h3 className="text-xs font-semibold text-foreground">Accent</h3>
            <div className="flex flex-wrap gap-1.5">
              {ACCENT_PRESETS.map((preset) => {
                const active = accent === preset.id;
                return (
                  <button
                    key={preset.id}
                    type="button"
                    aria-pressed={active}
                    onClick={() => setAccent(preset.id)}
                    className={cn(
                      'flex items-center gap-2 rounded-lg border px-2.5 py-1.5 text-xs font-medium transition-colors cursor-pointer',
                      active
                        ? 'border-primary bg-primary/10 text-foreground ring-1 ring-primary/20'
                        : 'border-border bg-card text-muted-foreground hover:border-border-strong hover:text-foreground',
                    )}
                  >
                    <span
                      className="flex h-3.5 w-3.5 items-center justify-center rounded-full"
                      style={{ backgroundColor: preset.swatch }}
                    >
                      {active && <Check className="h-2.5 w-2.5 text-white" strokeWidth={3} />}
                    </span>
                    <span>{preset.label}</span>
                  </button>
                );
              })}
            </div>
          </section>

          {/* Text size */}
          <section className="space-y-2">
            <h3 className="text-xs font-semibold text-foreground">Text scale</h3>
            <div className="grid grid-cols-3 gap-2">
              {(
                [
                  { id: 'compact', label: 'Compact', note: '14.5 px' },
                  { id: 'default', label: 'Default', note: '15 px' },
                  { id: 'comfortable', label: 'Comfortable', note: '16 px' },
                ] satisfies { id: TextSize; label: string; note: string }[]
              ).map((opt) => {
                const active = textSize === opt.id;
                return (
                  <button
                    key={opt.id}
                    type="button"
                    aria-pressed={active}
                    onClick={() => setTextSize(opt.id)}
                    className={cn(
                      'flex flex-col items-center gap-0.5 rounded-lg border px-3 py-2 text-center transition-colors cursor-pointer',
                      active
                        ? 'border-primary bg-primary/10 text-foreground ring-1 ring-primary/20'
                        : 'border-border bg-card text-muted-foreground hover:border-border-strong hover:text-foreground',
                    )}
                  >
                    <span className="text-xs font-medium">{opt.label}</span>
                    <span className="font-mono text-[10px] text-muted-foreground tabular-nums">{opt.note}</span>
                  </button>
                );
              })}
            </div>
          </section>

          {/* Motion */}
          <div className="flex items-center justify-between gap-4 rounded-xl border border-border bg-card px-4 py-3">
            <div>
              <p className="text-xs font-medium text-foreground">Reduce motion</p>
              <p className="text-[11px] text-muted-foreground">Disable animations and smooth scroll transitions.</p>
            </div>
            <Switch aria-label="Reduce motion" checked={reducedMotion} onCheckedChange={setReducedMotion} />
          </div>
        </div>

        {/* Live preview beside controls */}
        <section
          aria-label="Live appearance preview"
          className="overflow-hidden rounded-xl border border-border bg-card"
        >
          <div className="flex items-center justify-between border-b border-border bg-muted/35 px-3.5 py-2 text-xs">
            <span className="font-medium text-foreground">Live preview</span>
            <Badge variant="default">Active</Badge>
          </div>
          <div className="space-y-3 bg-background/60 p-3.5">
            <div className="ml-auto max-w-[90%] rounded-2xl bg-primary px-3 py-2 text-xs text-primary-foreground shadow-[var(--shadow-sm)]">
              Refactor retry backoff and run tests.
            </div>
            <div className="space-y-2 text-xs leading-relaxed text-foreground">
              <p>
                Updated{' '}
                <code className="rounded bg-muted px-1 py-0.5 font-mono text-[11px] text-primary-text">
                  RetryPolicy.cs
                </code>{' '}
                with capped exponential jitter.
              </p>
              <div className="flex flex-wrap items-center gap-1.5">
                <Badge variant="success">42 passed</Badge>
                <Badge variant="secondary" className="font-mono">
                  1.4s
                </Badge>
                <span className="inline-flex items-center gap-1 text-[11px] font-medium text-primary-text">
                  <Sparkles className="h-3 w-3" />
                  Ready
                </span>
              </div>
            </div>
          </div>
        </section>
      </div>
    </div>
  );
}
