import {
  forwardRef,
  useCallback,
  useId,
  useState,
  type ComponentPropsWithoutRef,
} from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { cn } from '@/lib/utils';

export type PasswordFieldInputProps = Readonly<
  {
    label?: string;
    hint?: string;
    error?: boolean;
    errorMessage?: string;
    showLabel?: string;
    hideLabel?: string;
    containerClassName?: string;
  } & Omit<ComponentPropsWithoutRef<'input'>, 'size' | 'type'>
>;

// Opensource UI — PasswordFieldInput
export const PasswordFieldInput = forwardRef<
  HTMLInputElement,
  PasswordFieldInputProps
>(function PasswordFieldInput(
  {
    className,
    containerClassName,
    id,
    label,
    hint,
    error = false,
    errorMessage = 'Password does not meet requirements.',
    showLabel = 'Show secret',
    hideLabel = 'Hide secret',
    disabled,
    required,
    autoComplete = 'off',
    ...props
  },
  ref,
) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const hintId = `${inputId}-hint`;
  const errorId = `${inputId}-error`;
  const [visible, setVisible] = useState(false);

  const toggleVisibility = useCallback(() => {
    setVisible((prev) => !prev);
  }, []);

  return (
    <div
      data-slot="password-field-input"
      data-error={error || undefined}
      className={cn('w-full font-sans', containerClassName)}
    >
      {label ? (
        <label
          htmlFor={inputId}
          className="mb-1.5 block text-xs font-medium text-neutral-900"
        >
          {label}
          {required ? (
            <span className="ml-0.5 text-rose-500" aria-hidden>
              *
            </span>
          ) : null}
        </label>
      ) : null}

      <div className="relative">
        <input
          ref={ref}
          id={inputId}
          type={visible ? 'text' : 'password'}
          disabled={disabled}
          required={required}
          autoComplete={autoComplete}
          aria-invalid={error || undefined}
          aria-describedby={error ? errorId : hint ? hintId : undefined}
          className={cn(
            'h-9 w-full rounded-lg border bg-white py-2 pr-10 pl-3 font-sans text-sm text-neutral-900 ring-0 transition-[border-color,background-color] duration-200 outline-none placeholder:text-neutral-400 focus:ring-0 disabled:cursor-not-allowed disabled:bg-neutral-50 disabled:text-neutral-400',
            error
              ? 'border-[var(--danger-border)] focus:border-destructive'
              : 'border-neutral-200 focus:border-primary',
            className,
          )}
          {...props}
        />

        <button
          type="button"
          disabled={disabled}
          aria-label={visible ? hideLabel : showLabel}
          aria-pressed={visible}
          onClick={toggleVisibility}
          className="absolute top-1/2 right-2 flex size-6 -translate-y-1/2 cursor-pointer items-center justify-center rounded-md text-neutral-400 transition-colors hover:bg-neutral-100 hover:text-neutral-700 disabled:cursor-not-allowed disabled:opacity-50"
        >
          {visible ? (
            <EyeOff size={15} strokeWidth={2} aria-hidden />
          ) : (
            <Eye size={15} strokeWidth={2} aria-hidden />
          )}
        </button>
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
});

PasswordFieldInput.displayName = 'PasswordFieldInput';
