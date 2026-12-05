import type { LucideIcon } from 'lucide-react';
import { Loader } from 'lucide-react';
import { cn } from '@/lib/utils';

export type SpinLoaderSize = 'xs' | 'sm' | 'md' | 'lg';

export type SpinLoaderProps = Readonly<{
  size?: SpinLoaderSize;
  icon?: LucideIcon;
  label?: string;
  className?: string;
  iconClassName?: string;
}>;

const SIZE: Record<SpinLoaderSize, number> = {
  xs: 13,
  sm: 16,
  md: 22,
  lg: 30,
};

// Opensource UI — SpinLoader
export function SpinLoader({
  size = 'md',
  icon: Icon = Loader,
  label = 'Loading',
  className,
  iconClassName,
}: SpinLoaderProps) {
  const iconSize = SIZE[size];

  return (
    <div
      data-slot="spin-loader"
      data-size={size}
      className={cn('inline-flex items-center justify-center', className)}
      role="status"
      aria-live="polite"
      aria-label={label}
    >
      <Icon
        size={iconSize}
        strokeWidth={2}
        className={cn(
          'animate-spin text-primary motion-reduce:animate-none',
          iconClassName,
        )}
        aria-hidden
      />
    </div>
  );
}
