import * as React from 'react';
import { cn } from '@/lib/utils';

export type TextareaProps = React.TextareaHTMLAttributes<HTMLTextAreaElement>;

export const Textarea = React.forwardRef<HTMLTextAreaElement, TextareaProps>(({ className, ...props }, ref) => (
  <textarea
    ref={ref}
    className={cn(
      'flex min-h-[76px] w-full rounded-lg border border-neutral-200 bg-white px-3 py-2 font-sans text-sm text-neutral-900 ring-0 outline-none transition-[border-color,background-color] duration-200',
      'placeholder:text-neutral-400 focus:border-primary focus:ring-0 focus-visible:border-primary focus-visible:outline-none focus-visible:ring-0',
      'disabled:cursor-not-allowed disabled:bg-neutral-50 disabled:text-neutral-400',
      className,
    )}
    {...props}
  />
));
Textarea.displayName = 'Textarea';
