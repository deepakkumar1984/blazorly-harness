import {
  forwardRef,
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type ChangeEvent,
  type ComponentPropsWithoutRef,
} from 'react';
import { Search, X } from 'lucide-react';
import { cn } from '@/lib/utils';

export type SearchInputProps = Readonly<
  {
    label?: string;
    hint?: string;
    error?: boolean;
    errorMessage?: string;
    clearLabel?: string;
    compact?: boolean;
    containerClassName?: string;
    onValueChange?: (value: string, event: ChangeEvent<HTMLInputElement>) => void;
    onClear?: () => void;
  } & Omit<ComponentPropsWithoutRef<'input'>, 'size' | 'type' | 'onChange'>
> & {
  onChange?: (value: string, event: ChangeEvent<HTMLInputElement>) => void;
};

// Opensource UI — SearchInput
export const SearchInput = forwardRef<HTMLInputElement, SearchInputProps>(
  function SearchInput(
    {
      className,
      containerClassName,
      id,
      label = 'Search',
      hint,
      error = false,
      errorMessage = 'No matching results.',
      clearLabel = 'Clear search',
      compact = false,
      disabled,
      value,
      defaultValue = '',
      placeholder = 'Search…',
      onChange,
      onValueChange,
      onClear,
      ...props
    },
    ref,
  ) {
    const generatedId = useId();
    const inputId = id ?? generatedId;
    const hintId = `${inputId}-hint`;
    const errorId = `${inputId}-error`;
    const localRef = useRef<HTMLInputElement | null>(null);

    const isControlled = value !== undefined;
    const [internal, setInternal] = useState(String(defaultValue));
    const current = isControlled ? String(value) : internal;
    const hasValue = current.length > 0;

    const handleChange = useCallback(
      (event: ChangeEvent<HTMLInputElement>) => {
        const next = event.target.value;
        if (!isControlled) setInternal(next);
        onChange?.(next, event);
        onValueChange?.(next, event);
      },
      [isControlled, onChange, onValueChange],
    );

    const handleClear = useCallback(() => {
      if (!isControlled) setInternal('');
      onClear?.();
      localRef.current?.focus();
    }, [isControlled, onClear]);

    const setRefs = useCallback(
      (node: HTMLInputElement | null) => {
        localRef.current = node;
        if (typeof ref === 'function') ref(node);
        else if (ref) ref.current = node;
      },
      [ref],
    );

    useEffect(() => {
      if (isControlled) return;
      const form = localRef.current?.form;
      if (!form) return;
      const handleReset = () => setInternal(String(defaultValue));
      form.addEventListener('reset', handleReset);
      return () => form.removeEventListener('reset', handleReset);
    }, [defaultValue, isControlled]);

    return (
      <div
        data-slot="search-input"
        data-error={error || undefined}
        className={cn('w-full font-sans', containerClassName)}
      >
        <label htmlFor={inputId} className="sr-only">
          {label}
        </label>

        <div className="relative">
          <Search
            size={compact ? 14 : 16}
            strokeWidth={2}
            aria-hidden
            className={cn(
              'pointer-events-none absolute top-1/2 -translate-y-1/2 text-neutral-400',
              compact ? 'left-2.5' : 'left-3.5',
            )}
          />

          <input
            ref={setRefs}
            id={inputId}
            type="search"
            role="searchbox"
            disabled={disabled}
            value={current}
            placeholder={placeholder}
            aria-invalid={error || undefined}
            aria-describedby={error ? errorId : hint ? hintId : undefined}
            onChange={handleChange}
            className={cn(
              'w-full rounded-lg border bg-white font-sans text-neutral-900 ring-0 transition-[border-color,background-color] duration-200 outline-none placeholder:text-neutral-400 focus:ring-0 disabled:cursor-not-allowed disabled:bg-neutral-50 disabled:text-neutral-400',
              '[&::-webkit-search-cancel-button]:hidden [&::-webkit-search-decoration]:hidden',
              compact ? 'h-8 py-1.5 pr-7 pl-8 text-xs' : 'h-10 py-2 pr-10 pl-10 text-sm',
              error
                ? 'border-[var(--danger-border)] focus:border-destructive'
                : 'border-neutral-200 focus:border-primary',
              className,
            )}
            {...props}
          />

          {hasValue && !disabled ? (
            <button
              type="button"
              aria-label={clearLabel}
              onClick={handleClear}
              className={cn(
                'absolute top-1/2 flex -translate-y-1/2 cursor-pointer items-center justify-center rounded-md text-neutral-400 transition-colors hover:bg-neutral-100 hover:text-neutral-700',
                compact ? 'right-1.5 size-5' : 'right-2.5 size-6',
              )}
            >
              <X size={compact ? 12 : 14} strokeWidth={2} aria-hidden />
            </button>
          ) : null}
        </div>

        {error ? (
          <p id={errorId} role="alert" className="mt-1.5 text-xs text-[var(--danger-text)]">
            {errorMessage}
          </p>
        ) : hint ? (
          <p id={hintId} className="mt-1.5 text-xs text-neutral-500">
            {hint}
          </p>
        ) : null}
      </div>
    );
  },
);

SearchInput.displayName = 'SearchInput';
