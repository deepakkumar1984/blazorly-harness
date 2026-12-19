import {
  forwardRef,
  useState,
  type ComponentPropsWithoutRef,
  type ReactNode,
} from 'react';
import { cn } from '@/lib/utils';

export type SegmentedOption =
  | string
  | Readonly<{
      value: string;
      label: string;
      icon?: ReactNode;
      badge?: ReactNode;
    }>;

export type SegmentedToggleButtonProps = Readonly<
  {
    options: readonly SegmentedOption[];
    value?: string;
    defaultIndex?: number;
    size?: 'xs' | 'sm' | 'md';
    fullWidth?: boolean;
    onValueChange?: (value: string, index: number) => void;
    onChange?: (index: number, value: string) => void;
  } & Omit<ComponentPropsWithoutRef<'div'>, 'onChange'>
>;

const SEGMENT_MOTION =
  'transition-transform duration-300 ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none';

const LABEL_MOTION =
  'transition-[color,opacity] duration-200 ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none';

function normalizeOption(opt: SegmentedOption) {
  if (typeof opt === 'string') {
    return { value: opt, label: opt, icon: undefined, badge: undefined };
  }
  return opt;
}

const BUTTON_SIZE = {
  xs: 'px-2 py-1 text-[0.6875rem] rounded-md gap-1',
  sm: 'px-2.5 py-1.5 text-xs rounded-lg gap-1.5',
  md: 'px-4 py-2 text-sm rounded-lg gap-1.5',
} as const;

const TRACK_SIZE = {
  xs: 'rounded-lg p-1 gap-1',
  sm: 'rounded-xl p-1 gap-1',
  md: 'rounded-xl p-1 gap-1',
} as const;

// Opensource UI — SegmentedToggleButton (iOS-style tactile sliding pill)
export const SegmentedToggleButton = forwardRef<
  HTMLDivElement,
  SegmentedToggleButtonProps
>(
  (
    {
      className,
      style,
      options,
      value,
      defaultIndex = 0,
      size = 'sm',
      fullWidth = false,
      onValueChange,
      onChange,
      ...props
    },
    ref,
  ) => {
    const normalized = options.map(normalizeOption);
    const [internalIndex, setInternalIndex] = useState(defaultIndex);

    const controlledIndex =
      value !== undefined
        ? Math.max(
            0,
            normalized.findIndex((item) => item.value === value),
          )
        : undefined;

    const count = Math.max(1, normalized.length);
    const rawActive = controlledIndex ?? internalIndex;
    const safeActive = Math.min(Math.max(rawActive, 0), count - 1);

    const select = (index: number) => {
      const item = normalized[index];
      if (!item) return;
      if (controlledIndex === undefined) {
        setInternalIndex(index);
      }
      onChange?.(index, item.value);
      onValueChange?.(item.value, index);
    };

    const totalNonColumnRem = 0.5 + (count - 1) * 0.25;

    return (
      <div
        ref={ref}
        role="tablist"
        data-slot="segmented-toggle-button"
        style={{
          ...style,
          gridTemplateColumns: `repeat(${count}, minmax(0, 1fr))`,
        }}
        className={cn(
          'relative border border-neutral-200/80 bg-[var(--seg-track)] font-sans font-medium select-none',
          'shadow-[var(--seg-track-shadow)]',
          fullWidth ? 'grid w-full' : 'inline-grid w-fit',
          TRACK_SIZE[size],
          className,
        )}
        {...props}
      >
        <span
          aria-hidden
          style={{
            width: `calc((100% - ${totalNonColumnRem}rem) / ${count})`,
            transform: `translateX(calc(${safeActive * 100}% + ${safeActive * 0.25}rem))`,
          }}
          className={cn(
            'pointer-events-none absolute top-1 bottom-1 left-1 border border-[var(--seg-thumb-border)] bg-[var(--seg-thumb)]',
            size === 'xs' ? 'rounded-md' : 'rounded-lg',
            'shadow-[var(--seg-thumb-shadow)]',
            SEGMENT_MOTION,
          )}
        />

        {normalized.map((option, index) => (
          <button
            key={option.value}
            type="button"
            role="tab"
            aria-label={option.label}
            title={option.label}
            aria-selected={safeActive === index}
            tabIndex={safeActive === index ? 0 : -1}
            onClick={() => select(index)}
            className={cn(
              'relative z-10 inline-flex min-w-0 cursor-pointer items-center justify-center overflow-hidden whitespace-nowrap outline-none focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-neutral-900 [&_svg]:shrink-0',
              BUTTON_SIZE[size],
              LABEL_MOTION,
              safeActive === index
                ? 'font-semibold text-neutral-900'
                : 'text-neutral-500 hover:text-neutral-800',
            )}
          >
            {option.icon}
            <span className="truncate">{option.label}</span>
            {option.badge}
          </button>
        ))}
      </div>
    );
  },
);

SegmentedToggleButton.displayName = 'SegmentedToggleButton';
