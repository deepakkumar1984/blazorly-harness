import {
  forwardRef,
  useEffect,
  useId,
  useMemo,
  useState,
  type ComponentPropsWithoutRef,
} from 'react';
import { cn } from '@/lib/utils';

export type ProgressStage = {
  label: string;
  value: number;
  meta?: string;
  color?: string;
};

export type ProgressRingCardProps = Readonly<
  {
    title?: string;
    progress?: number;
    progressLabel?: string;
    showPercentage?: boolean;
    ringStartColor?: string;
    ringEndColor?: string;
    stages?: ProgressStage[];
    animateOnMount?: boolean;
    compact?: boolean;
    onStageClick?: (stage: ProgressStage, index: number) => void;
  } & ComponentPropsWithoutRef<'div'>
>;

const RADIUS = 40;
const STROKE_WIDTH = 6.5;

// Opensource UI — ProgressRingCard
export const ProgressRingCard = forwardRef<HTMLDivElement, ProgressRingCardProps>(
  (
    {
      className,
      title = 'Progress',
      progress = 0,
      progressLabel = 'used',
      showPercentage = true,
      ringStartColor = 'var(--primary-ring-start)',
      ringEndColor = 'var(--primary-ring-end)',
      stages = [],
      animateOnMount = true,
      compact = false,
      onStageClick,
      ...props
    },
    ref,
  ) => {
    const gradientId = useId();
    const [displayProgress, setDisplayProgress] = useState(
      animateOnMount ? 0 : progress,
    );
    const [activeStage, setActiveStage] = useState<number | null>(null);

    const normalizedProgress = useMemo(
      () => Math.min(100, Math.max(0, Math.round(progress))),
      [progress],
    );

    const normalizedStages = useMemo(
      () =>
        stages.map((stage) => ({
          ...stage,
          value: Math.min(100, Math.max(0, Math.round(stage.value))),
        })),
      [stages],
    );

    const circumference = useMemo(() => 2 * Math.PI * RADIUS, []);

    const offset = useMemo(
      () => circumference - (displayProgress / 100) * circumference,
      [circumference, displayProgress],
    );

    useEffect(() => {
      if (
        !animateOnMount ||
        window.matchMedia('(prefers-reduced-motion: reduce)').matches ||
        document.documentElement.classList.contains('reduce-motion')
      ) {
        setDisplayProgress(normalizedProgress);
        return;
      }

      const start = performance.now();
      const duration = 650;

      const frame = (time: number) => {
        const t = Math.min(1, (time - start) / duration);
        const eased = 1 - (1 - t) ** 3;
        setDisplayProgress(Math.round(normalizedProgress * eased));
        if (t < 1) requestAnimationFrame(frame);
      };

      const raf = requestAnimationFrame(frame);
      return () => cancelAnimationFrame(raf);
    }, [animateOnMount, normalizedProgress]);

    const handleStageClick = (stage: ProgressStage, index: number) => {
      setActiveStage(index);
      onStageClick?.(stage, index);
    };

    return (
      <div
        ref={ref}
        data-slot="progress-ring-card"
        className={cn(
          'rounded-xl border border-neutral-200 bg-white font-sans',
          compact ? 'p-3' : 'p-4',
          className,
        )}
        {...props}
      >
        {title ? (
          <p
            data-slot="progress-ring-card-title"
            className="mb-3 font-mono text-[0.625rem] tracking-widest text-neutral-400 uppercase"
          >
            {title}
          </p>
        ) : null}

        <div
          data-slot="progress-ring-card-ring"
          className={cn(
            'relative mx-auto',
            compact ? 'mb-3 h-22 w-22' : 'mb-4 h-26 w-26',
          )}
        >
          <svg
            role="img"
            aria-label={`${displayProgress}% ${progressLabel}`}
            viewBox="0 0 100 100"
            className="h-full w-full -rotate-90"
          >
            <circle
              cx="50"
              cy="50"
              r={RADIUS}
              fill="none"
              stroke="var(--muted)"
              strokeWidth={STROKE_WIDTH}
            />
            <circle
              cx="50"
              cy="50"
              r={RADIUS}
              fill="none"
              stroke={`url(#${gradientId})`}
              strokeWidth={STROKE_WIDTH}
              strokeLinecap="round"
              strokeDasharray={circumference}
              strokeDashoffset={offset}
              className="transition-[stroke-dashoffset] duration-500 ease-out"
            />
            <defs>
              <linearGradient id={gradientId} x1="0%" y1="0%" x2="100%" y2="0%">
                <stop offset="0%" stopColor={ringStartColor} />
                <stop offset="100%" stopColor={ringEndColor} />
              </linearGradient>
            </defs>
          </svg>

          <div className="absolute inset-0 flex flex-col items-center justify-center">
            {showPercentage && (
              <span
                className={cn(
                  'font-light tabular-nums text-neutral-900',
                  compact ? 'text-xl' : 'text-2xl',
                )}
              >
                {displayProgress}%
              </span>
            )}
            <span className="font-mono text-[0.5625rem] text-neutral-400">
              {progressLabel}
            </span>
          </div>
        </div>

        {normalizedStages.length > 0 ? (
          <div data-slot="progress-ring-card-breakdown" className="space-y-1.5">
            {normalizedStages.map((stage, index) => (
              <button
                key={stage.label}
                type="button"
                onClick={() => handleStageClick(stage, index)}
                data-slot="progress-ring-card-stage"
                className={cn(
                  'flex w-full cursor-pointer items-center gap-2 rounded-lg px-1.5 py-1 text-left transition-colors hover:bg-neutral-50',
                  activeStage === index && 'bg-neutral-100',
                )}
              >
                <span className="w-16 shrink-0 truncate text-[0.6875rem] text-neutral-600">
                  {stage.label}
                </span>
                <div className="h-1.5 flex-1 overflow-hidden rounded-full bg-neutral-100">
                  <div
                    className={cn(
                      'h-full rounded-full transition-all duration-500',
                      stage.color ?? 'bg-primary',
                    )}
                    style={{ width: `${stage.value}%` }}
                  />
                </div>
                <span className="w-11 shrink-0 text-right font-mono text-[0.625rem] tabular-nums text-neutral-500">
                  {stage.meta ?? `${stage.value}%`}
                </span>
              </button>
            ))}
          </div>
        ) : null}
      </div>
    );
  },
);

ProgressRingCard.displayName = 'ProgressRingCard';
