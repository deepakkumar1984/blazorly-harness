import {
  forwardRef,
  type ComponentPropsWithoutRef,
  type ReactNode,
} from 'react';
import { cn } from '@/lib/utils';

export type DepthOutlineButtonSize = 'xs' | 'sm' | 'md' | 'lg';

export type DepthOutlineButtonProps = Readonly<
  {
    children: ReactNode;
    size?: DepthOutlineButtonSize;
  } & ComponentPropsWithoutRef<'button'>
>;

const SIZE: Record<DepthOutlineButtonSize, string> = {
  xs: 'h-7 gap-1.5 rounded-md px-2.5 text-xs',
  sm: 'h-8.5 gap-1.5 rounded-lg px-3 text-xs',
  md: 'h-10 gap-2 rounded-xl px-4 text-sm',
  lg: 'h-11 gap-2 rounded-xl px-5 text-sm',
};

const REST = 'shadow-[var(--depth-btn-shadow)]';

const HOVER = 'hover:bg-neutral-50 hover:text-neutral-950 hover:shadow-[var(--depth-btn-hover)]';

const PRESSED = 'active:bg-neutral-100 active:shadow-[var(--depth-btn-pressed)]';

// Opensource UI — DepthOutlineButton
export const DepthOutlineButton = forwardRef<
  HTMLButtonElement,
  DepthOutlineButtonProps
>(
  (
    { className, children, size = 'md', type = 'button', disabled, ...props },
    ref,
  ) => {
    return (
      <button
        ref={ref}
        type={type}
        disabled={disabled}
        data-slot="depth-outline-button"
        data-size={size}
        className={cn(
          'inline-flex cursor-pointer items-center justify-center whitespace-nowrap bg-white font-sans font-medium text-neutral-800 outline-none select-none',
          'transition-[background-color,box-shadow,color,transform] duration-200 ease-[cubic-bezier(0.32,0.72,0,1)] motion-reduce:transition-none',
          'active:translate-y-px motion-reduce:active:translate-y-0',
          'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-neutral-900',
          'disabled:pointer-events-none disabled:cursor-not-allowed disabled:opacity-40 [&_svg]:pointer-events-none [&_svg]:shrink-0',
          REST,
          HOVER,
          PRESSED,
          SIZE[size],
          className,
        )}
        {...props}
      >
        {children}
      </button>
    );
  },
);

DepthOutlineButton.displayName = 'DepthOutlineButton';
