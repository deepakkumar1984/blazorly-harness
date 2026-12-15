import {
  cloneElement,
  forwardRef,
  useEffect,
  useId,
  useRef,
  useState,
  type ComponentPropsWithoutRef,
  type ReactElement,
} from 'react';
import { Check, ChevronsUpDown, Folder, Plus } from 'lucide-react';
import { cn } from '@/lib/utils';

export type WorkspaceSwitcherItem = Readonly<{
  id: string;
  name?: string;
  subtitle?: string;
  icon?: ReactElement;
  badge?: string;
  active?: boolean;
  separator?: boolean;
}>;

export type WorkspaceSwitcherDropdownProps = Readonly<
  {
    triggerAriaLabel?: string;
    menuAriaLabel?: string;
    createLabel?: string;
    emptyLabel?: string;
    loading?: boolean;
    workspaces: readonly WorkspaceSwitcherItem[];
    onWorkspaceChange?: (workspace: WorkspaceSwitcherItem) => void;
    onCreateWorkspace?: () => void;
  } & ComponentPropsWithoutRef<'div'>
>;

function WorkspaceRow({
  item,
  onSelect,
  createLabel,
}: Readonly<{
  item: WorkspaceSwitcherItem;
  onSelect: (item: WorkspaceSwitcherItem) => void;
  createLabel: string;
}>) {
  if (item.separator) {
    return <hr className="my-1 border-0 border-t border-neutral-100" />;
  }

  const isCreate = item.id === 'create';

  return (
    <button
      type="button"
      role="menuitem"
      aria-label={isCreate ? createLabel : item.name}
      aria-current={item.active ? 'true' : undefined}
      onClick={() => onSelect(item)}
      className={cn(
        'flex w-full cursor-pointer items-center gap-2.5 px-2.5 py-1.5 text-left text-xs font-medium transition-colors',
        item.active
          ? 'bg-neutral-100/80 text-neutral-900'
          : 'text-neutral-700 hover:bg-neutral-50 hover:text-neutral-900',
      )}
    >
      <span className="flex size-6 shrink-0 items-center justify-center rounded-md border border-neutral-100 bg-neutral-50 text-neutral-500">
        {isCreate ? (
          <Plus size={13} strokeWidth={2} />
        ) : item.icon ? (
          cloneElement(item.icon as ReactElement<{ size?: number }>, {
            size: 13,
          })
        ) : (
          <Folder size={13} strokeWidth={2} />
        )}
      </span>
      <span className="min-w-0 flex-1">
        <span className="block truncate">{isCreate ? createLabel : item.name}</span>
        {!isCreate && item.subtitle ? (
          <span className="block truncate font-mono text-[0.625rem] font-normal text-neutral-400">
            {item.subtitle}
          </span>
        ) : null}
      </span>
      {!isCreate && item.active ? (
        <Check size={13} strokeWidth={2.5} className="shrink-0 text-primary-text" />
      ) : !isCreate && item.badge ? (
        <span className="shrink-0 font-mono text-[0.625rem] text-neutral-400">
          {item.badge}
        </span>
      ) : null}
    </button>
  );
}

// Opensource UI — WorkspaceSwitcherDropdown (inline-expanding bordered bar)
export const WorkspaceSwitcherDropdown = forwardRef<
  HTMLDivElement,
  WorkspaceSwitcherDropdownProps
>(
  (
    {
      triggerAriaLabel = 'Switch workspace',
      menuAriaLabel = 'Workspace list',
      createLabel = 'Add workspace…',
      emptyLabel = 'No workspace',
      loading = false,
      workspaces,
      onWorkspaceChange,
      onCreateWorkspace,
      className,
      ...props
    },
    ref,
  ) => {
    const [open, setOpen] = useState(false);
    const rootRef = useRef<HTMLDivElement>(null);
    const menuId = useId();

    const activeWorkspace =
      workspaces.find((w) => w.active && !w.separator && w.id !== 'create') ??
      workspaces.find((w) => !w.separator && w.id !== 'create');

    useEffect(() => {
      if (!open) return;

      const closeOnOutside = (event: globalThis.MouseEvent) => {
        if (!rootRef.current?.contains(event.target as Node)) {
          setOpen(false);
        }
      };

      const closeOnEscape = (event: KeyboardEvent) => {
        if (event.key === 'Escape') setOpen(false);
      };

      document.addEventListener('mousedown', closeOnOutside);
      document.addEventListener('keydown', closeOnEscape);
      return () => {
        document.removeEventListener('mousedown', closeOnOutside);
        document.removeEventListener('keydown', closeOnEscape);
      };
    }, [open]);

    const handleWorkspaceSelect = (item: WorkspaceSwitcherItem) => {
      setOpen(false);
      if (item.id === 'create') {
        onCreateWorkspace?.();
      } else {
        onWorkspaceChange?.(item);
      }
    };

    const toggleOpen = () => setOpen((prev) => !prev);

    return (
      <div
        ref={ref}
        data-slot="workspace-switcher-dropdown"
        className={cn('relative min-w-0 flex-1 font-sans', className)}
        {...props}
      >
        <div
          ref={rootRef}
          className={cn(
            'w-full overflow-hidden rounded-lg border bg-white transition-[border-color,box-shadow] duration-150',
            open
              ? 'border-primary shadow-[0_12px_32px_-12px_rgba(0,0,0,0.16)]'
              : 'border-neutral-200 hover:border-neutral-300',
          )}
        >
          <button
            type="button"
            title={activeWorkspace?.subtitle}
            aria-label={`${triggerAriaLabel}: ${activeWorkspace?.name ?? emptyLabel}`}
            aria-expanded={open}
            aria-haspopup="menu"
            aria-controls={open ? menuId : undefined}
            onClick={toggleOpen}
            className="flex w-full cursor-pointer items-center gap-2 px-2.5 py-2 text-left outline-none"
          >
            <span className="flex size-6 shrink-0 items-center justify-center rounded-md border border-neutral-100 bg-neutral-50 text-neutral-600">
              {activeWorkspace?.icon ? (
                cloneElement(
                  activeWorkspace.icon as ReactElement<{ size?: number }>,
                  { size: 13 },
                )
              ) : (
                <Folder size={13} strokeWidth={2} />
              )}
            </span>

            <span className="min-w-0 flex-1">
              <span className="block truncate text-xs font-semibold text-neutral-900">
                {loading ? 'Loading…' : activeWorkspace?.name ?? emptyLabel}
              </span>
              {activeWorkspace?.subtitle ? (
                <span className="block truncate font-mono text-[0.625rem] text-neutral-400">
                  {activeWorkspace.subtitle}
                </span>
              ) : null}
            </span>

            <ChevronsUpDown size={13} className="shrink-0 text-neutral-400" />
          </button>

          {open ? (
            <div
              id={menuId}
              role="menu"
              aria-label={menuAriaLabel}
              className="max-h-64 overflow-y-auto border-t border-neutral-100 py-1"
            >
              {workspaces.map((item) => (
                <WorkspaceRow
                  key={item.id}
                  item={item}
                  createLabel={createLabel}
                  onSelect={handleWorkspaceSelect}
                />
              ))}
            </div>
          ) : null}
        </div>
      </div>
    );
  },
);

WorkspaceSwitcherDropdown.displayName = 'WorkspaceSwitcherDropdown';
