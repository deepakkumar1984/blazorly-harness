import {
  forwardRef,
  type ComponentPropsWithoutRef,
  type ReactNode,
} from 'react';
import { cn } from '@/lib/utils';

export type ThreeDButtonVariant = 'solid' | 'soft' | 'muted' | 'danger';
export type ThreeDButtonSize = 'xs' | 'sm' | 'md' | 'lg' | 'icon';

export type ThreeDButtonProps = Readonly<
  {
    children: ReactNode;
    variant?: ThreeDButtonVariant;
    size?: ThreeDButtonSize;
  } & ComponentPropsWithoutRef<'button'>
>;

const SIZE: Record<ThreeDButtonSize, string> = {
  xs: 'h-7 gap-1.5 rounded-md px-2.5 text-xs',
  sm: 'h-8 gap-1.5 rounded-lg px-3 text-xs',
  md: 'h-9.5 gap-2 rounded-lg px-4 text-sm',
  lg: 'h-10.5 gap-2 rounded-xl px-5 text-sm',
  icon: 'size-8.5 rounded-lg p-0',
};

const BEVEL_LIGHT = 'shadow-[var(--keycap-light-shadow)]';
const PRESSED_LIGHT = 'active:shadow-[var(--keycap-light-pressed)]';

const BEVEL_PRIMARY = 'shadow-[var(--primary-bevel-shadow)]';
const PRESSED_PRIMARY = 'active:shadow-[var(--primary-bevel-pressed)]';

const BEVEL_DANGER =
  'shadow-[0_1px_2px_rgba(190,18,60,0.22),0_0_0_1px_rgba(190,18,60,0.12),inset_0_1px_0_rgba(255,255,255,0.18),inset_0_-1px_0_rgba(136,19,55,0.2)]';
const PRESSED_DANGER =
  'active:shadow-[0_0_0_1px_rgba(136,19,55,0.25),inset_0_1px_2px_rgba(136,19,55,0.3)]';

const VARIANT: Record<ThreeDButtonVariant, string> = {
  solid: cn(
    'bg-primary text-primary-foreground hover:bg-[var(--primary-hover)] active:bg-[var(--primary-active)]',
    BEVEL_PRIMARY,
    PRESSED_PRIMARY,
  ),
  soft: cn(
    'bg-neutral-50 text-neutral-800 hover:text-neutral-900 active:bg-neutral-100',
    BEVEL_LIGHT,
    PRESSED_LIGHT,
  ),
  muted: cn(
    'bg-neutral-100 text-neutral-700 hover:bg-neutral-200/80 hover:text-neutral-900 active:bg-neutral-200',
    BEVEL_LIGHT,
    PRESSED_LIGHT,
  ),
  danger: cn(
    'bg-rose-600 text-white hover:bg-rose-500 active:bg-rose-700',
    BEVEL_DANGER,
    PRESSED_DANGER,
  ),
};

// Opensource UI — ThreeDButton
export const ThreeDButton = forwardRef<HTMLButtonElement, ThreeDButtonProps>(
  (
    {
      className,
      children,
      variant = 'solid',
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
        data-slot="3d-button"
        data-variant={variant}
        data-size={size}
        className={cn(
          'inline-flex cursor-pointer items-center justify-center whitespace-nowrap font-sans font-medium outline-none select-none',
          'transition-[background-color,box-shadow,color] duration-150 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
          'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring',
          'disabled:pointer-events-none disabled:cursor-not-allowed disabled:opacity-40 [&_svg]:pointer-events-none [&_svg]:shrink-0',
          SIZE[size],
          VARIANT[variant],
          size === 'icon' && 'shrink-0',
          className,
        )}
        {...props}
      >
        {children}
      </button>
    );
  },
);

ThreeDButton.displayName = 'ThreeDButton';
