import {
  forwardRef,
  type ComponentPropsWithoutRef,
  type ReactNode,
} from 'react';
import { AlertCircle, AlertTriangle, CheckCircle2, Info, X } from 'lucide-react';
import { cn } from '@/lib/utils';

export type SystemAlertTone = 'warning' | 'danger' | 'success' | 'neutral';

export type SystemAlertBannerProps = Readonly<
  {
    tone?: SystemAlertTone;
    appName?: string;
    title: string;
    description?: ReactNode;
    meta?: string;
    action?: ReactNode;
    onDismiss?: () => void;
  } & ComponentPropsWithoutRef<'div'>
>;

const TONE_BADGE: Record<SystemAlertTone, string> = {
  warning: 'bg-amber-500 text-white',
  danger: 'bg-rose-500 text-white',
  success: 'bg-emerald-500 text-white',
  neutral: 'bg-primary text-primary-foreground',
};

const TONE_BORDER: Record<SystemAlertTone, string> = {
  warning: 'border-[var(--warning-border)] bg-white',
  danger: 'border-[var(--danger-border)] bg-white',
  success: 'border-[var(--success-border)] bg-white',
  neutral: 'border-neutral-200 bg-white',
};

const TONE_ICON = {
  warning: AlertTriangle,
  danger: AlertCircle,
  success: CheckCircle2,
  neutral: Info,
} as const;

// Opensource UI — SystemAlertBanner
export const SystemAlertBanner = forwardRef<
  HTMLDivElement,
  SystemAlertBannerProps
>(
  (
    {
      className,
      tone = 'warning',
      appName,
      title,
      description,
      meta,
      action,
      onDismiss,
      ...props
    },
    ref,
  ) => {
    const Icon = TONE_ICON[tone];

    return (
      <div
        ref={ref}
        role={tone === 'danger' ? 'alert' : 'status'}
        data-slot="system-alert-banner"
        data-tone={tone}
        className={cn(
          'relative rounded-2xl border font-sans shadow-[0_2px_10px_-4px_rgba(0,0,0,0.08)]',
          TONE_BORDER[tone],
          className,
        )}
        {...props}
      >
        {onDismiss ? (
          <button
            type="button"
            onClick={onDismiss}
            aria-label="Dismiss notification"
            className="absolute top-2.5 right-2.5 z-10 flex size-6 cursor-pointer items-center justify-center rounded-full text-neutral-400 transition-colors duration-150 hover:bg-neutral-100 hover:text-neutral-700"
          >
            <X size={12} />
          </button>
        ) : null}

        <div
          className={cn(
            'flex flex-wrap items-center justify-between gap-3 px-3.5 py-3',
            onDismiss && 'pr-9',
          )}
        >
          <div className="flex min-w-0 flex-1 items-start gap-3">
            <div
              className={cn(
                'mt-0.5 flex size-8 shrink-0 items-center justify-center rounded-lg shadow-2xs',
                TONE_BADGE[tone],
              )}
            >
              <Icon size={16} strokeWidth={2} aria-hidden />
            </div>

            <div className="min-w-0 flex-1">
              <div className="flex items-center justify-between gap-2">
                <p className="truncate text-xs font-semibold text-neutral-900">
                  {appName ? (
                    <>
                      <span>{appName}</span>
                      <span className="mx-1.5 font-normal text-neutral-300">·</span>
                    </>
                  ) : null}
                  {title}
                </p>
                {meta ? (
                  <span className="shrink-0 font-mono text-[0.625rem] text-neutral-400">
                    {meta}
                  </span>
                ) : null}
              </div>
              {description ? (
                <div className="mt-0.5 text-xs leading-relaxed text-neutral-600">
                  {description}
                </div>
              ) : null}
            </div>
          </div>

          {action ? <div className="shrink-0">{action}</div> : null}
        </div>
      </div>
    );
  },
);

SystemAlertBanner.displayName = 'SystemAlertBanner';
