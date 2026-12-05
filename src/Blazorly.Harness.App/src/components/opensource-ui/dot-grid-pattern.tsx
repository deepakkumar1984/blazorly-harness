import { forwardRef, type HTMLAttributes, type ReactNode } from 'react';
import { cn } from '@/lib/utils';

export interface DotGridPatternProps extends HTMLAttributes<HTMLDivElement> {
  children?: ReactNode;
}

// Opensource UI — DotGridPattern
export const DotGridPattern = forwardRef<HTMLDivElement, DotGridPatternProps>(
  ({ children, className, ...props }, ref) => {
    return (
      <div
        ref={ref}
        data-slot="dot-grid-pattern"
        className={cn(
          'relative isolate overflow-hidden bg-neutral-50 [background-image:radial-gradient(circle,var(--dot-grid-color)_1px,transparent_1px)] [background-size:14px_14px]',
          className,
        )}
        {...props}
      >
        {children}
      </div>
    );
  },
);

DotGridPattern.displayName = 'DotGridPattern';
