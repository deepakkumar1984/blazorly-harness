import {
  forwardRef,
  useEffect,
  useRef,
  useState,
  type ComponentPropsWithoutRef,
  type KeyboardEvent as ReactKeyboardEvent,
} from 'react';
import { Check, Trash2 } from 'lucide-react';
import { cn } from '@/lib/utils';

export type HoldToDeleteButtonProps = Readonly<
  {
    label?: string;
    doneLabel?: string;
    holdMs?: number;
    size?: 'sm' | 'md';
    onHoldComplete?: () => void;
  } & Omit<ComponentPropsWithoutRef<'button'>, 'onHoldComplete'>
>;

const HOLD_STEPS = [
  { ms: 500, className: 'duration-500' },
  { ms: 700, className: 'duration-700' },
  { ms: 1000, className: 'duration-1000' },
  { ms: 1100, className: 'duration-[1100ms]' },
  { ms: 1500, className: 'duration-[1500ms]' },
  { ms: 2000, className: 'duration-[2000ms]' },
] as const;

function nearestHoldStep(holdMs: number) {
  return HOLD_STEPS.reduce((best, step) =>
    Math.abs(step.ms - holdMs) < Math.abs(best.ms - holdMs) ? step : best,
  );
}

// Opensource UI — HoldToDeleteButton
export const HoldToDeleteButton = forwardRef<
  HTMLButtonElement,
  HoldToDeleteButtonProps
>(
  (
    {
      className,
      label = 'Hold to delete',
      doneLabel = 'Deleted',
      holdMs = 1000,
      size = 'sm',
      disabled = false,
      onHoldComplete,
      ...props
    },
    ref,
  ) => {
    const [holding, setHolding] = useState(false);
    const [done, setDone] = useState(false);
    const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

    const step = nearestHoldStep(holdMs);

    useEffect(() => {
      return () => {
        if (timerRef.current !== null) globalThis.clearTimeout(timerRef.current);
      };
    }, []);

    const start = () => {
      if (disabled || done || timerRef.current !== null) return;
      setHolding(true);
      timerRef.current = globalThis.setTimeout(() => {
        timerRef.current = null;
        setHolding(false);
        setDone(true);
        onHoldComplete?.();
      }, step.ms);
    };

    const cancel = () => {
      if (timerRef.current !== null) {
        globalThis.clearTimeout(timerRef.current);
        timerRef.current = null;
      }
      setHolding(false);
    };

    const handleKeyDown = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
      if (event.repeat) return;
      if (event.key === ' ' || event.key === 'Enter') {
        event.preventDefault();
        start();
      }
    };

    const handleKeyUp = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
      if (event.key === ' ' || event.key === 'Enter') cancel();
    };

    const wipeMotion = cn(
      'transition-transform motion-reduce:transition-none motion-reduce:transform-none',
      holding || done
        ? cn('ease-linear', step.className)
        : 'duration-300 ease-out',
    );

    const isDisabled = disabled || done;

    return (
      <button
        ref={ref}
        type="button"
        data-slot="hold-to-delete-button"
        data-holding={holding || undefined}
        data-done={done || undefined}
        aria-label={done ? doneLabel : label}
        onPointerDown={start}
        onPointerUp={cancel}
        onPointerLeave={cancel}
        onPointerCancel={cancel}
        onKeyDown={handleKeyDown}
        onKeyUp={handleKeyUp}
        onContextMenu={(event) => event.preventDefault()}
        disabled={isDisabled}
        className={cn(
          'relative inline-flex touch-none items-center justify-center overflow-hidden bg-neutral-50 font-sans font-medium outline-none select-none',
          size === 'sm' ? 'h-9 min-w-44 rounded-lg px-4 text-xs' : 'h-11 min-w-52 rounded-xl px-5 text-sm',
          'transition-shadow duration-300 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
          'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-rose-600',
          'shadow-[var(--keycap-light-shadow)]',
          (holding || done) && 'shadow-[var(--keycap-light-pressed)]',
          !isDisabled ? 'cursor-pointer' : 'cursor-not-allowed opacity-50',
          className,
        )}
        {...props}
      >
        <span className="flex items-center justify-center gap-1.5 text-[var(--danger-text)]">
          <Trash2 size={size === 'sm' ? 13 : 15} strokeWidth={2} aria-hidden />
          {label}
        </span>

        <span
          aria-hidden
          className={cn(
            'absolute inset-0 overflow-hidden bg-rose-600',
            wipeMotion,
            holding || done ? 'translate-x-0' : '-translate-x-full',
          )}
        >
          <span
            className={cn(
              'absolute inset-0 flex items-center justify-center gap-1.5 text-white',
              wipeMotion,
              holding || done ? 'translate-x-0' : 'translate-x-full',
              'transition-[transform,opacity]',
              done ? 'opacity-0 duration-300 ease-out' : 'opacity-100',
            )}
          >
            <Trash2 size={size === 'sm' ? 13 : 15} strokeWidth={2} aria-hidden />
            {label}
          </span>

          <span
            className={cn(
              'absolute inset-0 flex items-center justify-center gap-1.5 text-white',
              'transition-opacity duration-500 ease-out motion-reduce:transition-none',
              done ? 'opacity-100 delay-300' : 'opacity-0',
            )}
          >
            <Check size={size === 'sm' ? 14 : 15} strokeWidth={2.5} aria-hidden />
            {doneLabel}
          </span>
        </span>

        <span
          aria-hidden
          className={cn(
            'pointer-events-none absolute inset-0 rounded-[inherit]',
            'transition-shadow duration-300 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
            holding || done
              ? 'shadow-[inset_0_1px_0_rgba(255,255,255,0.25),inset_0_2px_4px_rgba(0,0,0,0.25),inset_0_-2px_3px_rgba(0,0,0,0.2)]'
              : 'shadow-[inset_0_-2px_3px_rgba(0,0,0,0.08)]',
          )}
        />

        <span className="sr-only" aria-live="polite">
          {done ? doneLabel : ''}
        </span>
      </button>
    );
  },
);

HoldToDeleteButton.displayName = 'HoldToDeleteButton';
