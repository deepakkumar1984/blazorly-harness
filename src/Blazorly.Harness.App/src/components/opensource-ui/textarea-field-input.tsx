import {
  forwardRef,
  useCallback,
  useId,
  useState,
  type ChangeEvent,
  type ComponentPropsWithoutRef,
} from 'react';
import { cn } from '@/lib/utils';

export type TextareaFieldInputProps = Readonly<
  {
    label?: string;
    hint?: string;
    error?: boolean;
    errorMessage?: string;
    showCount?: boolean;
    containerClassName?: string;
  } & Omit<ComponentPropsWithoutRef<'textarea'>, 'onChange'>
> & {
  onChange?: (value: string, event: ChangeEvent<HTMLTextAreaElement>) => void;
};

// Opensource UI — TextareaFieldInput
export const TextareaFieldInput = forwardRef<
  HTMLTextAreaElement,
  TextareaFieldInputProps
>(function TextareaFieldInput(
  {
    className,
    containerClassName,
    id,
    label,
    hint,
    error = false,
    errorMessage = 'Message is too long.',
    showCount = false,
    disabled,
    required,
    value,
    defaultValue = '',
    maxLength,
    rows = 4,
    onChange,
    ...props
  },
  ref,
) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const hintId = `${inputId}-hint`;
  const errorId = `${inputId}-error`;
  const countId = `${inputId}-count`;

  const isControlled = value !== undefined;
  const [internal, setInternal] = useState(String(defaultValue));
  const current = isControlled ? String(value) : internal;
  const length = current.length;
  const safeMaxLength =
    maxLength === undefined
      ? undefined
      : Number.isFinite(maxLength)
        ? Math.max(0, Math.floor(maxLength))
        : undefined;
  const atLimit = safeMaxLength !== undefined && length >= safeMaxLength;

  const handleChange = useCallback(
    (event: ChangeEvent<HTMLTextAreaElement>) => {
      const next = event.target.value;
      if (!isControlled) setInternal(next);
      onChange?.(next, event);
    },
    [isControlled, onChange],
  );

  return (
    <div
      data-slot="textarea-field-input"
      data-error={error || undefined}
      className={cn('w-full font-sans', containerClassName)}
    >
      {label || showCount ? (
        <div className="mb-1.5 flex items-baseline justify-between gap-2">
          {label ? (
            <label
              htmlFor={inputId}
              className="block text-xs font-medium text-neutral-900"
            >
              {label}
              {required ? (
                <span className="ml-0.5 text-rose-500" aria-hidden>
                  *
                </span>
              ) : null}
            </label>
          ) : (
            <span />
          )}

          {showCount ? (
            <span
              id={countId}
              className={cn(
                'font-mono text-[0.6875rem] tabular-nums',
                atLimit ? 'text-[var(--danger-text)]' : 'text-neutral-400',
              )}
            >
              {safeMaxLength !== undefined ? `${length}/${safeMaxLength}` : length}
            </span>
          ) : null}
        </div>
      ) : null}

      <textarea
        ref={ref}
        id={inputId}
        rows={rows}
        disabled={disabled}
        required={required}
        maxLength={safeMaxLength}
        value={isControlled ? current : undefined}
        defaultValue={isControlled ? undefined : defaultValue}
        aria-invalid={error || undefined}
        aria-describedby={error ? errorId : hint ? hintId : undefined}
        onChange={handleChange}
        className={cn(
          'w-full rounded-lg border bg-white px-3.5 py-2.5 font-sans text-sm text-neutral-900 ring-0 transition-[border-color,background-color] duration-200 outline-none placeholder:text-neutral-400 focus:ring-0 disabled:cursor-not-allowed disabled:bg-neutral-50 disabled:text-neutral-400',
          error
            ? 'border-[var(--danger-border)] focus:border-destructive'
            : 'border-neutral-200 focus:border-primary',
          className,
        )}
        {...props}
      />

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
});

TextareaFieldInput.displayName = 'TextareaFieldInput';
