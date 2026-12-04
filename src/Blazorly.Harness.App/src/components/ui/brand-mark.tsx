import { cn } from '@/lib/utils';

export function BrandMark({ className, size = 22 }: { className?: string; size?: number }) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      aria-hidden="true"
      className={cn('shrink-0', className)}
    >
      <rect width="24" height="24" rx="5.5" fill="var(--primary)" />
      <g fill="none" stroke="var(--primary-foreground)" strokeWidth="2" strokeLinecap="round">
        <rect x="6.5" y="4.5" width="11" height="15" rx="3.5" />
        <path d="M4 12h16" />
      </g>
    </svg>
  );
}
