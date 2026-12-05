import {
  forwardRef,
  type ComponentPropsWithoutRef,
  type ReactNode,
} from 'react';
import { cn } from '@/lib/utils';

export type SoftPillButtonVariant = 'light' | 'dark';
export type SoftPillButtonSize = 'xs' | 'sm' | 'md' | 'lg';

export type SoftPillButtonProps = Readonly<
  {
    children: ReactNode;
    variant?: SoftPillButtonVariant;
    size?: SoftPillButtonSize;
  } & ComponentPropsWithoutRef<'button'>
>;

const SIZE: Record<SoftPillButtonSize, string> = {
  xs: 'h-7 gap-1.5 rounded-full px-3 text-xs',
  sm: 'h-8.5 gap-1.5 rounded-full px-4 text-xs',
  md: 'h-10 gap-2 rounded-full px-5 text-sm',
  lg: 'h-11 gap-2 rounded-full px-6 text-sm',
};

const VARIANT: Record<SoftPillButtonVariant, string> = {
  light: cn(
    'border border-neutral-200/80 bg-white text-neutral-800',
    'shadow-[var(--pill-light-shadow)]',
    'hover:bg-neutral-50 hover:text-neutral-900',
    'active:bg-neutral-100',
  ),
  dark: cn(
    'bg-primary text-primary-foreground',
    'shadow-[var(--primary-bevel-shadow)]',
    'hover:bg-[var(--primary-hover)]',
    'active:bg-[var(--primary-active)]',
  ),
};

// Opensource UI — SoftPillButton
export const SoftPillButton = forwardRef<HTMLButtonElement, SoftPillButtonProps>(
  (
    {
      className,
      children,
      variant = 'light',
      size = 'md',
      type = 'button',
      disabled,
      ...props
    },
    ref,
  ) => {
    return (
      <button
        ref={ref}
        type={type}
        disabled={disabled}
        data-slot="soft-pill-button"
        data-variant={variant}
        data-size={size}
        className={cn(
          'inline-flex cursor-pointer items-center justify-center whitespace-nowrap font-sans font-semibold outline-none select-none',
          'transition-[background-color,box-shadow,color,transform] duration-200 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
          'active:translate-y-px motion-reduce:active:translate-y-0',
          'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-neutral-900',
          'disabled:pointer-events-none disabled:cursor-not-allowed disabled:opacity-40 [&_svg]:pointer-events-none [&_svg]:shrink-0',
          SIZE[size],
          VARIANT[variant],
          className,
        )}
        {...props}
      >
        {children}
      </button>
    );
  },
);

SoftPillButton.displayName = 'SoftPillButton';
