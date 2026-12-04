import { Toaster as Sonner } from 'sonner';
import { resolveTheme, useAppearanceStore } from '@/stores/appearance';

export function Toaster() {
  const theme = useAppearanceStore((s) => s.theme);
  const resolved = resolveTheme(theme);

  return (
    <Sonner
      theme={resolved}
      position="bottom-right"
      toastOptions={{
        classNames: {
          toast:
            'border border-border bg-popover text-popover-foreground shadow-[var(--shadow-lg)] rounded-xl text-sm',
          description: 'text-muted-foreground text-xs',
          actionButton: 'bg-primary text-primary-foreground',
          cancelButton: 'bg-secondary text-secondary-foreground',
        },
      }}
    />
  );
}
