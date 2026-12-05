import * as React from 'react';
import { cn } from '@/lib/utils';

export type InputProps = React.InputHTMLAttributes<HTMLInputElement>;

export const Input = React.forwardRef<HTMLInputElement, InputProps>(({ className, type, ...props }, ref) => (
  <input
    ref={ref}
    type={type}
    className={cn(
      'flex h-9 w-full rounded-lg border border-neutral-200 bg-white px-3 py-1.5 font-sans text-sm text-neutral-900 ring-0 outline-none transition-[border-color,background-color] duration-200',
      'placeholder:text-neutral-400 focus:border-primary focus:ring-0 focus-visible:border-primary focus-visible:outline-none focus-visible:ring-0',
      'disabled:cursor-not-allowed disabled:bg-neutral-50 disabled:text-neutral-400',
      className,
    )}
    {...props}
  />
));
Input.displayName = 'Input';
