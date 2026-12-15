import {
  forwardRef,
  useEffect,
  useRef,
  useState,
  type ComponentPropsWithoutRef,
} from 'react';
import { Check, Copy } from 'lucide-react';
import { cn } from '@/lib/utils';

export type CopyButtonProps = Readonly<
  {
    value: string;
    label?: string;
    copiedLabel?: string;
    resetMs?: number;
    size?: 'xs' | 'sm' | 'md';
    iconOnly?: boolean;
  } & ComponentPropsWithoutRef<'button'>
>;

const ICON_LAYER =
  'absolute inset-0 grid place-items-center transition-opacity ease-out motion-reduce:transition-none';

const LABEL_LAYER =
  'col-start-1 row-start-1 text-left transition-opacity ease-out motion-reduce:transition-none';

const ICON_SHADOW =
  'filter-[drop-shadow(0_1px_1px_rgba(0,0,0,0.18))_drop-shadow(0_1px_2px_rgba(0,0,0,0.1))]';
const ICON_SHADOW_COPIED =
  'filter-[drop-shadow(0_1px_1px_rgba(4,120,87,0.28))_drop-shadow(0_1px_2px_rgba(4,120,87,0.14))]';

const SIZE_CLASSES = {
  xs: 'h-6.5 rounded-md px-2 text-[0.6875rem] gap-1.5',
  sm: 'h-8 rounded-lg px-2.5 text-xs gap-1.5',
  md: 'h-10 rounded-lg px-3.5 text-sm gap-2',
} as const;

// Opensource UI — CopyButton
export const CopyButton = forwardRef<HTMLButtonElement, CopyButtonProps>(
  (
    {
      className,
      value,
      label = 'Copy',
      copiedLabel = 'Copied',
      resetMs = 1500,
      size = 'sm',
      iconOnly = false,
      onClick,
      ...props
    },
    ref,
  ) => {
    const [copied, setCopied] = useState(false);
    const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

    useEffect(() => {
      return () => {
        if (timerRef.current !== null) {
          globalThis.clearTimeout(timerRef.current);
        }
      };
    }, []);

    const handleClick = async (event: React.MouseEvent<HTMLButtonElement>) => {
      onClick?.(event);
      try {
        await navigator.clipboard.writeText(value);
      } catch {
        // Clipboard may be unavailable; still show confirmation state.
      }
      setCopied(true);
      if (timerRef.current !== null) globalThis.clearTimeout(timerRef.current);
      timerRef.current = globalThis.setTimeout(() => setCopied(false), resetMs);
    };

    const iconPx = size === 'xs' ? 11 : size === 'sm' ? 12 : 13;
    const checkPx = size === 'xs' ? 12 : size === 'sm' ? 13 : 14;

    return (
      <button
        ref={ref}
        type="button"
        data-slot="copy-button"
        data-copied={copied}
        aria-label={props['aria-label'] ?? (copied ? copiedLabel : label)}
        onClick={handleClick}
        className={cn(
          'inline-flex cursor-pointer items-center justify-center bg-neutral-50 font-sans font-medium outline-none select-none',
          'transition-[background-color,box-shadow,color] duration-200 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
          'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-neutral-900',
          'shadow-[var(--keycap-light-shadow)]',
          'active:bg-neutral-100 active:shadow-[var(--keycap-light-pressed)]',
          iconOnly
            ? size === 'xs'
              ? 'size-6.5 rounded-md p-0'
              : size === 'sm'
                ? 'size-7.5 rounded-lg p-0'
                : 'size-9 rounded-lg p-0'
            : SIZE_CLASSES[size],
          copied
            ? 'text-[var(--success-text)]'
            : 'text-neutral-700 hover:text-neutral-900',
          className,
        )}
        {...props}
      >
        <span className="relative size-3.5 shrink-0">
          <span
            aria-hidden
            className={cn(
              ICON_LAYER,
              copied
                ? 'opacity-0 duration-150'
                : 'opacity-100 delay-150 duration-250',
            )}
          >
            <Copy size={iconPx} strokeWidth={2} className={ICON_SHADOW} />
          </span>
          <span
            aria-hidden
            className={cn(
              ICON_LAYER,
              copied
                ? 'opacity-100 delay-150 duration-250'
                : 'opacity-0 duration-150',
            )}
          >
            <Check size={checkPx} strokeWidth={2.5} className={ICON_SHADOW_COPIED} />
          </span>
        </span>

        {!iconOnly && (
          <span className="grid [text-shadow:var(--copy-text-shadow)]">
            <span
              aria-hidden={copied}
              className={cn(
                LABEL_LAYER,
                copied
                  ? 'opacity-0 duration-150'
                  : 'opacity-100 delay-150 duration-250',
              )}
            >
              {label}
            </span>
            <span
              aria-hidden={!copied}
              className={cn(
                LABEL_LAYER,
                copied
                  ? 'opacity-100 delay-150 duration-250'
                  : 'opacity-0 duration-150',
              )}
            >
              {copiedLabel}
            </span>
          </span>
        )}

        <span className="sr-only" aria-live="polite">
          {copied ? copiedLabel : ''}
        </span>
      </button>
    );
  },
);

CopyButton.displayName = 'CopyButton';
