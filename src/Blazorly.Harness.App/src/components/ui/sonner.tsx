import { Toaster as Sonner } from 'sonner';
import { resolveTheme, useAppearanceStore } from '@/stores/appearance';

// Styled to match Opensource UI ToastNotificationBanner across all light & dark themes
export function Toaster() {
  const surface = useAppearanceStore((s) => s.surface);

  return (
    <Sonner
      theme={resolveTheme(surface)}
      position="bottom-right"
      toastOptions={{
        classNames: {
          toast:
            'border border-border bg-popover/95 text-popover-foreground backdrop-blur-xl shadow-[var(--shadow-lg)] rounded-xl font-sans text-[0.8125rem]',
          description: 'text-muted-foreground text-xs',
          actionButton: 'bg-primary text-primary-foreground rounded-md',
          cancelButton: 'bg-secondary text-secondary-foreground rounded-md',
        },
      }}
    />
  );
}
