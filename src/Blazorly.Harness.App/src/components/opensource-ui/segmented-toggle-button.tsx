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
  'transition-transform duration-350 ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none';

const LABEL_MOTION =
  'transition-[color,opacity] duration-250 ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none';

function segmentGridClass(count: number): string {
  if (count <= 2) return 'grid-cols-2';
  if (count === 3) return 'grid-cols-3';
  if (count === 4) return 'grid-cols-4';
  return 'grid-cols-5';
}

function indicatorWidthClass(count: number): string {
  if (count <= 2) return 'w-[calc((100%-0.75rem)/2)]';
  if (count === 3) return 'w-[calc((100%-1rem)/3)]';
  if (count === 4) return 'w-[calc((100%-1.25rem)/4)]';
  return 'w-[calc((100%-1.5rem)/5)]';
}

function indicatorOffsetClass(count: number, active: number): string {
  if (active <= 0) return 'translate-x-0';
  const offsets: Record<number, Record<number, string>> = {
    2: { 1: 'translate-x-[calc(100%+0.25rem)]' },
    3: {
      1: 'translate-x-[calc(100%+0.25rem)]',
      2: 'translate-x-[calc(200%+0.5rem)]',
    },
    4: {
      1: 'translate-x-[calc(100%+0.25rem)]',
      2: 'translate-x-[calc(200%+0.5rem)]',
      3: 'translate-x-[calc(300%+0.75rem)]',
    },
    5: {
      1: 'translate-x-[calc(100%+0.25rem)]',
      2: 'translate-x-[calc(200%+0.5rem)]',
      3: 'translate-x-[calc(300%+0.75rem)]',
      4: 'translate-x-[calc(400%+1rem)]',
    },
  };
  const capped = Math.min(count, 5);
  return offsets[capped]?.[active] ?? 'translate-x-0';
}

function normalizeOption(opt: SegmentedOption) {
  if (typeof opt === 'string') {
    return { value: opt, label: opt, icon: undefined, badge: undefined };
  }
  return opt;
}

const BUTTON_SIZE = {
  xs: 'px-2 py-1 text-[11px] rounded-md gap-1',
  sm: 'px-2.5 py-1 text-xs rounded-lg gap-1.5',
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

    const count = normalized.length;
    const rawActive = controlledIndex ?? internalIndex;
    const safeActive = Math.min(Math.max(rawActive, 0), Math.max(count - 1, 0));

    const select = (index: number) => {
      const item = normalized[index];
      if (!item) return;
      if (controlledIndex === undefined) {
        setInternalIndex(index);
      }
      onChange?.(index, item.value);
      onValueChange?.(item.value, index);
    };

    return (
      <div
        ref={ref}
        role="tablist"
        data-slot="segmented-toggle-button"
        className={cn(
          'relative inline-grid font-sans font-medium select-none bg-neutral-100',
          'shadow-[var(--seg-track-shadow)]',
          fullWidth ? 'w-full' : 'w-fit',
          TRACK_SIZE[size],
          segmentGridClass(count),
          className,
        )}
        {...props}
      >
        <span
          aria-hidden
          className={cn(
            'pointer-events-none absolute top-1 bottom-1 left-1 bg-white',
            size === 'xs' ? 'rounded-md' : 'rounded-lg',
            'shadow-[var(--seg-thumb-shadow)]',
            SEGMENT_MOTION,
            indicatorWidthClass(count),
            indicatorOffsetClass(count, safeActive),
          )}
        />

        {normalized.map((option, index) => (
          <button
            key={option.value}
            type="button"
            role="tab"
            aria-selected={safeActive === index}
            tabIndex={safeActive === index ? 0 : -1}
            onClick={() => select(index)}
            className={cn(
              'relative z-10 inline-flex cursor-pointer items-center justify-center whitespace-nowrap outline-none focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-neutral-900',
              BUTTON_SIZE[size],
              LABEL_MOTION,
              safeActive === index
                ? 'text-neutral-900'
                : 'text-neutral-500 hover:text-neutral-700',
            )}
          >
            {option.icon}
            <span>{option.label}</span>
            {option.badge}
          </button>
        ))}
      </div>
    );
  },
);

SegmentedToggleButton.displayName = 'SegmentedToggleButton';
