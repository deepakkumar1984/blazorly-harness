import {
  forwardRef,
  type ComponentPropsWithoutRef,
  type ReactNode,
} from 'react';
import { cn } from '@/lib/utils';

export type ThreeDIconButtonProps = Readonly<
  {
    children: ReactNode;
    label: string;
    variant?: 'solid' | 'soft' | 'muted';
  } & Omit<ComponentPropsWithoutRef<'button'>, 'children' | 'aria-label'>
>;

const BEVEL_LIGHT = 'shadow-[var(--keycap-light-shadow)]';
const PRESSED_LIGHT = 'active:shadow-[var(--keycap-light-pressed)]';

const BEVEL_PRIMARY = 'shadow-[var(--primary-bevel-shadow)]';
const PRESSED_PRIMARY = 'active:shadow-[var(--primary-bevel-pressed)]';

const VARIANT = {
  solid: cn(
    'bg-primary text-primary-foreground hover:bg-[var(--primary-hover)] active:bg-[var(--primary-active)]',
    BEVEL_PRIMARY,
    PRESSED_PRIMARY,
  ),
  soft: cn(
    'bg-neutral-50 text-neutral-700 hover:text-neutral-900 active:bg-neutral-100',
    BEVEL_LIGHT,
    PRESSED_LIGHT,
  ),
  muted: cn(
    'bg-neutral-100 text-neutral-700 hover:bg-neutral-200/80 hover:text-neutral-900 active:bg-neutral-200',
    BEVEL_LIGHT,
    PRESSED_LIGHT,
  ),
};

// Opensource UI — ThreeDIconButton
export const ThreeDIconButton = forwardRef<
  HTMLButtonElement,
  ThreeDIconButtonProps
>(
  (
    { className, children, label, variant = 'soft', type = 'button', ...props },
    ref,
  ) => (
    <button
      ref={ref}
      type={type}
      aria-label={label}
      title={props.title ?? label}
      data-slot="3d-icon-button"
      data-variant={variant}
      className={cn(
        'inline-flex size-8 shrink-0 cursor-pointer items-center justify-center rounded-lg font-sans outline-none select-none',
        'transition-[background-color,box-shadow,color] duration-200 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
        'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring',
        'disabled:pointer-events-none disabled:cursor-not-allowed disabled:opacity-40',
        VARIANT[variant],
        className,
      )}
      {...props}
    >
      {children}
    </button>
  ),
);

ThreeDIconButton.displayName = 'ThreeDIconButton';
