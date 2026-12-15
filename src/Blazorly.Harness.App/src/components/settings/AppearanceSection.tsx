import { useState } from 'react';
import { Check, Moon, Palette, RotateCcw, Sparkles, Sun } from 'lucide-react';
import { toast } from 'sonner';
import {
  CopyButton,
  DepthOutlineButton,
  DotGridPattern,
  SegmentedToggleButton,
  SwitchFieldInput,
  TextLoader,
  ThreeDButton,
} from '@/components/opensource-ui';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Switch } from '@/components/ui/switch';
import { cn } from '@/lib/utils';
import {
  ACCENT_COLORS,
  SURFACE_THEMES,
  isDarkSurface,
  useAppearanceStore,
  type AccentColorPreset,
  type SurfaceThemePreset,
  type TextSize,
} from '@/stores/appearance';

const LIGHT_SURFACES = SURFACE_THEMES.filter((t) => t.mode === 'light');
const DARK_SURFACES = SURFACE_THEMES.filter((t) => t.mode === 'dark');

function SurfaceThemeCard({
  preset,
  active,
  accentPreset,
  onSelect,
}: {
  preset: SurfaceThemePreset;
  active: boolean;
  accentPreset: AccentColorPreset;
  onSelect: () => void;
}) {
  const accentColor =
    preset.mode === 'dark' ? accentPreset.swatchDark : accentPreset.swatchLight;
  const { canvas, sidebar, card, border, ink } = preset.preview;

  return (
    <button
      type="button"
      role="radio"
      aria-checked={active}
      title={`${preset.label} — ${preset.description}`}
      onClick={onSelect}
      className={cn(
        'group flex cursor-pointer flex-col overflow-hidden rounded-xl border text-left transition-[border-color,box-shadow,transform] duration-150',
        active
          ? 'border-primary bg-neutral-50/70 ring-1 ring-primary/25'
          : 'border-neutral-200 bg-white hover:border-neutral-300',
      )}
    >
      {/* Compact mini-workbench preview */}
      <div
        aria-hidden="true"
        className="relative flex h-12 w-full overflow-hidden border-b"
        style={{ backgroundColor: canvas, borderColor: border }}
      >
        {/* Mini sidebar rail */}
        <div
          className="flex w-[28%] flex-col gap-1 border-r p-1.5"
          style={{ backgroundColor: sidebar, borderColor: border }}
        >
          <div className="flex items-center gap-1">
            <span
              className="h-1.5 w-1.5 rounded-[2px]"
              style={{ backgroundColor: accentColor }}
            />
            <span
              className="h-1 flex-1 rounded-full opacity-45"
              style={{ backgroundColor: ink }}
            />
          </div>
          <span
            className="mt-0.5 h-1 w-full rounded-full opacity-20"
            style={{ backgroundColor: ink }}
          />
          <span
            className="h-1 w-2/3 rounded-full opacity-15"
            style={{ backgroundColor: ink }}
          />
        </div>

        {/* Mini canvas */}
        <div className="flex flex-1 flex-col justify-between p-1.5">
          <div className="flex items-center justify-between gap-1">
            <span
              className="h-1 w-10 rounded-full opacity-35"
              style={{ backgroundColor: ink }}
            />
            <span
              className="h-2 w-5 rounded-[3px]"
              style={{ backgroundColor: accentColor }}
            />
          </div>
          <div
            className="rounded border px-1.5 py-1"
            style={{ backgroundColor: card, borderColor: border }}
          >
            <span
              className="block h-1 w-4/5 rounded-full opacity-50"
              style={{ backgroundColor: ink }}
            />
          </div>
        </div>

        {active && (
          <span className="absolute right-1.5 bottom-1.5 flex h-4 w-4 items-center justify-center rounded-full bg-primary text-primary-foreground shadow-2xs">
            <Check className="h-2.5 w-2.5" strokeWidth={3} />
          </span>
        )}
      </div>

      {/* Concise label row */}
      <div className="px-2.5 py-1.5">
        <span className="block truncate text-xs font-medium text-neutral-900">
          {preset.label}
        </span>
      </div>
    </button>
  );
}

export function AppearanceSection() {
  const surface = useAppearanceStore((s) => s.surface);
  const accent = useAppearanceStore((s) => s.accent);
  const textSize = useAppearanceStore((s) => s.textSize);
  const reducedMotion = useAppearanceStore((s) => s.reducedMotion);
  const setSurface = useAppearanceStore((s) => s.setSurface);
  const setAccent = useAppearanceStore((s) => s.setAccent);
  const setTextSize = useAppearanceStore((s) => s.setTextSize);
  const setReducedMotion = useAppearanceStore((s) => s.setReducedMotion);
  const resetAppearance = useAppearanceStore((s) => s.reset);

  const [previewSwitchOn, setPreviewSwitchOn] = useState(true);

  const dark = isDarkSurface(surface);
  const activeSurface =
    SURFACE_THEMES.find((t) => t.id === surface) ?? SURFACE_THEMES[0];
  const activeAccent =
    ACCENT_COLORS.find((a) => a.id === accent) ?? ACCENT_COLORS[0];

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h2 className="text-base font-semibold tracking-tight text-neutral-900">
            Appearance
          </h2>
          <p className="mt-0.5 text-xs text-neutral-500">
            Combine light or dark surface palettes with 10 accent colors. Changes apply smoothly across the app.
          </p>
        </div>
        <div className="flex items-center gap-2">
          <Badge variant="outline" className="gap-1.5 font-mono text-[0.6875rem]">
            <span
              className="h-2 w-2 rounded-full"
              style={{
                backgroundColor: dark
                  ? activeAccent.swatchDark
                  : activeAccent.swatchLight,
              }}
            />
            {activeSurface.label} · {activeAccent.label}
          </Badge>
          <Button
            size="xs"
            variant="ghost"
            onClick={() => {
              resetAppearance();
              toast.success('Appearance reset to defaults');
            }}
            className="text-neutral-500"
          >
            <RotateCcw className="h-3.5 w-3.5" />
            Reset
          </Button>
        </div>
      </div>

      {/* Full-width two-column layout: compact controls on left, live preview on right */}
      <div className="grid items-start gap-4 xl:grid-cols-[minmax(0,1fr)_20rem]">
        <div className="min-w-0 space-y-4">
          {/* Surface themes: 4-across Light row + 4-across Dark row */}
          <section className="space-y-3 rounded-2xl border border-neutral-200 bg-white p-4">
            <div className="flex items-center justify-between gap-2">
              <div>
                <h3 className="text-xs font-semibold text-neutral-900">
                  Surface theme
                </h3>
                <p className="text-[0.6875rem] text-neutral-500">
                  {activeSurface.description}
                </p>
              </div>
              <Badge variant="secondary" className="font-mono text-[0.625rem]">
                {SURFACE_THEMES.length} themes
              </Badge>
            </div>

            <div className="space-y-2.5">
              <div className="space-y-1.5">
                <div className="flex items-center gap-1.5 font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
                  <Sun className="h-3 w-3" />
                  <span>Light</span>
                </div>
                <div
                  role="radiogroup"
                  aria-label="Light surface themes"
                  className="grid grid-cols-2 gap-2 md:grid-cols-4"
                >
                  {LIGHT_SURFACES.map((preset) => (
                    <SurfaceThemeCard
                      key={preset.id}
                      preset={preset}
                      active={surface === preset.id}
                      accentPreset={activeAccent}
                      onSelect={() => setSurface(preset.id)}
                    />
                  ))}
                </div>
              </div>

              <div className="space-y-1.5 border-t border-neutral-100 pt-2.5">
                <div className="flex items-center gap-1.5 font-mono text-[0.625rem] font-medium tracking-wider text-neutral-400 uppercase">
                  <Moon className="h-3 w-3" />
                  <span>Dark</span>
                </div>
                <div
                  role="radiogroup"
                  aria-label="Dark surface themes"
                  className="grid grid-cols-2 gap-2 md:grid-cols-4"
                >
                  {DARK_SURFACES.map((preset) => (
                    <SurfaceThemeCard
                      key={preset.id}
                      preset={preset}
                      active={surface === preset.id}
                      accentPreset={activeAccent}
                      onSelect={() => setSurface(preset.id)}
                    />
                  ))}
                </div>
              </div>
            </div>
          </section>

          {/* Accent color: compact 5-across grid */}
          <section className="space-y-2.5 rounded-2xl border border-neutral-200 bg-white p-4">
            <div className="flex items-center justify-between gap-2">
              <div className="flex items-center gap-1.5">
                <Palette className="h-3.5 w-3.5 text-primary-text" />
                <h3 className="text-xs font-semibold text-neutral-900">
                  Accent color
                </h3>
              </div>
              <Badge variant="secondary" className="font-mono text-[0.625rem]">
                {ACCENT_COLORS.length} colors
              </Badge>
            </div>

            <div
              role="radiogroup"
              aria-label="Accent color"
              className="grid grid-cols-2 gap-2 sm:grid-cols-5"
            >
              {ACCENT_COLORS.map((preset) => {
                const selected = accent === preset.id;
                const swatch = dark ? preset.swatchDark : preset.swatchLight;
                return (
                  <button
                    key={preset.id}
                    type="button"
                    role="radio"
                    aria-checked={selected}
                    onClick={() => setAccent(preset.id)}
                    className={cn(
                      'group flex cursor-pointer items-center gap-2 rounded-lg border px-2.5 py-1.5 text-left transition-colors',
                      selected
                        ? 'border-primary bg-neutral-50 text-neutral-900 ring-1 ring-primary/20'
                        : 'border-neutral-200 bg-white text-neutral-700 hover:border-neutral-300 hover:bg-neutral-50/70 hover:text-neutral-900',
                    )}
                  >
                    <span
                      className="flex h-4 w-4 shrink-0 items-center justify-center rounded-full border border-black/15 shadow-2xs transition-transform duration-150 group-hover:scale-110 dark:border-white/20"
                      style={{ backgroundColor: swatch }}
                    >
                      {selected && (
                        <Check
                          className="h-2.5 w-2.5 text-primary-foreground"
                          strokeWidth={3}
                        />
                      )}
                    </span>
                    <span className="truncate text-xs font-medium">
                      {preset.label}
                    </span>
                  </button>
                );
              })}
            </div>
          </section>

          {/* Text scale & Reduce motion side-by-side */}
          <div className="grid gap-4 lg:grid-cols-[minmax(0,1.4fr)_minmax(0,1fr)]">
            <section className="flex min-w-0 flex-col justify-between gap-2.5 rounded-2xl border border-neutral-200 bg-white p-4">
              <div>
                <h3 className="text-xs font-semibold text-neutral-900">
                  Text scale
                </h3>
                <p className="mt-0.5 text-[0.6875rem] text-neutral-500">
                  Scales root typography across chat, editor, and settings.
                </p>
              </div>
              <SegmentedToggleButton
                aria-label="Text scale"
                size="sm"
                fullWidth
                options={[
                  { value: 'compact', label: 'Compact' },
                  { value: 'default', label: 'Default' },
                  { value: 'comfortable', label: 'Comfortable' },
                ]}
                value={textSize}
                onValueChange={(v) => setTextSize(v as TextSize)}
              />
            </section>

            <section className="flex items-center rounded-2xl border border-neutral-200 bg-white p-4">
              <SwitchFieldInput
                label="Reduce motion"
                hint="Disable animations, transitions, and smooth scroll."
                checked={reducedMotion}
                onCheckedChange={setReducedMotion}
              />
            </section>
          </div>
        </div>

        {/* Sticky Live Component Stage on DotGridPattern */}
        <section
          aria-label="Live appearance preview"
          className="overflow-hidden rounded-2xl border border-neutral-200 bg-white xl:sticky xl:top-0"
        >
          <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-3.5 py-2 text-xs">
            <span className="font-medium text-neutral-900">Live preview</span>
            <Badge variant="default">{activeSurface.mode}</Badge>
          </div>
          <DotGridPattern className="space-y-3 p-4">
            <div className="ml-auto max-w-[92%] rounded-2xl border border-neutral-200 bg-white px-3 py-2 text-xs text-neutral-900 shadow-2xs">
              Refactor retry backoff and run tests.
            </div>
            <div className="space-y-2.5 rounded-xl border border-neutral-200 bg-white p-3 text-xs leading-relaxed text-neutral-700 shadow-2xs">
              <p>
                Updated{' '}
                <code className="rounded border border-neutral-200 bg-neutral-50 px-1 py-0.5 font-mono text-[0.6875rem] text-neutral-900">
                  RetryPolicy.cs
                </code>{' '}
                with capped exponential jitter.
              </p>
              <div className="flex flex-wrap items-center gap-1.5">
                <Badge variant="success">42 passed</Badge>
                <Badge variant="warning">2 skipped</Badge>
                <Badge variant="secondary" className="font-mono">
                  1.4s
                </Badge>
              </div>
              <div className="flex items-center justify-between gap-2 rounded-lg border border-neutral-100 bg-neutral-50 px-2.5 py-1.5">
                <span className="inline-flex items-center gap-1.5 text-[0.6875rem] font-medium text-neutral-700">
                  <Sparkles className="h-3 w-3 text-primary-text" />
                  Auto-verify diffs
                </span>
                <Switch
                  aria-label="Preview toggle"
                  checked={previewSwitchOn}
                  onCheckedChange={setPreviewSwitchOn}
                />
              </div>
              <div className="flex flex-wrap items-center gap-1.5 pt-0.5">
                <ThreeDButton size="xs">Run</ThreeDButton>
                <DepthOutlineButton size="xs">Inspect</DepthOutlineButton>
                <CopyButton
                  value="dotnet test"
                  label="Copy"
                  copiedLabel="Copied"
                  size="xs"
                />
              </div>
            </div>
            <div className="px-1">
              <TextLoader text="Thinking" variant="ocean" />
            </div>
          </DotGridPattern>
        </section>
      </div>
    </div>
  );
}
