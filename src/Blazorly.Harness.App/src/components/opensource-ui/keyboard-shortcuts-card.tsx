import { forwardRef, type ComponentPropsWithoutRef } from 'react';
import { Command } from 'lucide-react';
import { cn } from '@/lib/utils';

export type KeyboardShortcut = {
  keys: string[];
  label: string;
};

export type KeyboardShortcutsCardProps = Readonly<
  {
    title?: string;
    shortcuts?: KeyboardShortcut[];
    hint?: string;
  } & ComponentPropsWithoutRef<'div'>
>;

const defaultShortcuts: KeyboardShortcut[] = [
  { keys: ['⌘', 'K'], label: 'Open command palette' },
  { keys: ['Ctrl', '`'], label: 'Toggle terminal dock' },
  { keys: ['@'], label: 'Mention workspace file' },
  { keys: ['/'], label: 'Run slash command' },
  { keys: ['⌘', 'S'], label: 'Save file or settings' },
];

// Opensource UI — KeyboardShortcutsCard
export const KeyboardShortcutsCard = forwardRef<
  HTMLDivElement,
  KeyboardShortcutsCardProps
>(
  (
    {
      className,
      title = 'Shortcuts',
      shortcuts = defaultShortcuts,
      hint = 'Press ⌘K anywhere',
      ...props
    },
    ref,
  ) => (
    <div
      ref={ref}
      data-slot="keyboard-shortcuts-card"
      className={cn(
        'w-full rounded-2xl border border-neutral-200 bg-white p-4 font-sans',
        className,
      )}
      {...props}
    >
      <div
        data-slot="keyboard-shortcuts-card-header"
        className="mb-3 flex items-center gap-2.5"
      >
        <div className="flex h-7 w-7 items-center justify-center rounded-lg bg-primary text-primary-foreground">
          <Command size={13} />
        </div>
        <div>
          <h4 className="text-xs font-semibold text-neutral-900">{title}</h4>
          <p className="text-[0.6875rem] text-neutral-400">{hint}</p>
        </div>
      </div>

      <div data-slot="keyboard-shortcuts-card-list" className="space-y-1.5">
        {shortcuts.map((shortcut) => (
          <div
            key={shortcut.label}
            data-slot="keyboard-shortcuts-card-item"
            className="flex items-center justify-between gap-3 rounded-lg bg-neutral-50 px-2.5 py-1.5"
          >
            <span className="min-w-0 truncate text-xs text-neutral-700">
              {shortcut.label}
            </span>
            <div className="flex shrink-0 gap-1">
              {shortcut.keys.map((key) => (
                <kbd
                  key={key}
                  className="flex h-5.5 min-w-5.5 items-center justify-center rounded-md border border-neutral-200 bg-white px-1.5 font-mono text-[0.625rem] font-medium text-neutral-600 shadow-2xs"
                >
                  {key}
                </kbd>
              ))}
            </div>
          </div>
        ))}
      </div>
    </div>
  ),
);

KeyboardShortcutsCard.displayName = 'KeyboardShortcutsCard';
