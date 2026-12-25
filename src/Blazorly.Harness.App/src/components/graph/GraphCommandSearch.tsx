import { useEffect, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { CornerDownLeft, Loader2, Plus, Search, X } from 'lucide-react';
import { codeGraphApi, type GraphSearchItem } from '@/api/codeGraph';
import { kindStyle } from '@/lib/graph-colors';
import { cn } from '@/lib/utils';

interface Props {
  workspaceId: string;
  hasIndex: boolean;
  onOpen: (item: GraphSearchItem) => void;
  onAdd: (item: GraphSearchItem) => void;
}

export function GraphCommandSearch({ workspaceId, hasIndex, onOpen, onAdd }: Props) {
  const rootRef = useRef<HTMLDivElement | null>(null);
  const inputRef = useRef<HTMLInputElement | null>(null);
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [debouncedQuery, setDebouncedQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);

  useEffect(() => {
    const timer = setTimeout(() => setDebouncedQuery(query.trim()), 180);
    return () => clearTimeout(timer);
  }, [query]);

  const searchQuery = useQuery({
    queryKey: ['codegraph-command-search', workspaceId, debouncedQuery],
    queryFn: () => codeGraphApi.search({ workspaceId, q: debouncedQuery, limit: 12 }),
    enabled: Boolean(workspaceId && hasIndex && open),
  });
  const items = searchQuery.data?.items ?? [];

  useEffect(() => setActiveIndex(0), [debouncedQuery]);

  useEffect(() => {
    const handleKey = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement | null;
      const editing = target?.matches('input, textarea, select, [contenteditable="true"]');
      if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        setOpen(true);
        requestAnimationFrame(() => inputRef.current?.focus());
      } else if (event.key === '/' && !editing) {
        event.preventDefault();
        setOpen(true);
        requestAnimationFrame(() => inputRef.current?.focus());
      } else if (event.key === 'Escape' && open) {
        setOpen(false);
        inputRef.current?.blur();
      }
    };
    const handlePointer = (event: PointerEvent) => {
      if (open && rootRef.current && !rootRef.current.contains(event.target as Node)) setOpen(false);
    };
    window.addEventListener('keydown', handleKey);
    document.addEventListener('pointerdown', handlePointer);
    return () => {
      window.removeEventListener('keydown', handleKey);
      document.removeEventListener('pointerdown', handlePointer);
    };
  }, [open]);

  const openItem = (item: GraphSearchItem) => {
    onOpen(item);
    setOpen(false);
    inputRef.current?.blur();
  };

  return (
    <div ref={rootRef} className="absolute left-1/2 top-3 z-30 w-[min(520px,calc(100%-7rem))] -translate-x-1/2">
      <div
        className={cn(
          'relative flex h-10 items-center rounded-xl border shadow-lg transition-colors',
          open ? 'border-primary/45' : 'border-border/80 hover:border-border',
        )}
        style={{ background: 'var(--popover)', boxShadow: '0 10px 34px rgba(0,0,0,0.18)' }}
      >
        <Search className="pointer-events-none absolute left-3 h-4 w-4 text-muted-foreground" />
        <input
          ref={inputRef}
          value={query}
          onChange={(event) => {
            setQuery(event.target.value);
            setOpen(true);
          }}
          onFocus={() => setOpen(true)}
          disabled={!hasIndex}
          placeholder={hasIndex ? 'Find a symbol, class, or route…' : 'Build the index to search code'}
          className="h-full min-w-0 flex-1 rounded-xl bg-transparent pl-9 pr-24 text-xs text-foreground outline-none placeholder:text-muted-foreground disabled:cursor-not-allowed"
          role="combobox"
          aria-expanded={open}
          aria-controls="graph-search-results"
          aria-activedescendant={open && items[activeIndex] ? `graph-search-${activeIndex}` : undefined}
          aria-label="Search code graph"
          onKeyDown={(event) => {
            if (event.key === 'ArrowDown') {
              event.preventDefault();
              setActiveIndex((index) => Math.min(index + 1, Math.max(0, items.length - 1)));
            } else if (event.key === 'ArrowUp') {
              event.preventDefault();
              setActiveIndex((index) => Math.max(0, index - 1));
            } else if (event.key === 'Enter' && items[activeIndex]) {
              event.preventDefault();
              openItem(items[activeIndex]);
            }
          }}
        />
        {query ? (
          <button type="button" onClick={() => setQuery('')} className="absolute right-12 rounded p-1 text-muted-foreground hover:bg-accent hover:text-foreground" aria-label="Clear graph search">
            <X className="h-3.5 w-3.5" />
          </button>
        ) : null}
        <kbd className="pointer-events-none absolute right-3 rounded border border-border bg-secondary px-1.5 py-0.5 font-sans text-[9px] text-muted-foreground">⌘ K</kbd>
      </div>

      {open && hasIndex && (
        <div id="graph-search-results" role="listbox" className="mt-2 overflow-hidden rounded-xl border border-border bg-popover text-popover-foreground shadow-xl" style={{ boxShadow: '0 18px 50px rgba(0,0,0,0.24)' }}>
          <div className="flex items-center justify-between border-b border-border px-3 py-2 text-[10px] text-muted-foreground">
            <span>{debouncedQuery ? `Matches for “${debouncedQuery}”` : 'Most connected symbols'}</span>
            {searchQuery.isFetching && <Loader2 className="h-3 w-3 animate-spin" />}
          </div>
          <div className="max-h-[min(430px,60vh)] overflow-y-auto p-1.5">
            {items.map((item, index) => (
              <div
                id={`graph-search-${index}`}
                key={item.id}
                role="option"
                aria-selected={index === activeIndex}
                className={cn('group flex items-center gap-1 rounded-lg px-1.5 py-1', index === activeIndex ? 'bg-accent' : 'hover:bg-accent/60')}
                onMouseEnter={() => setActiveIndex(index)}
              >
                <button type="button" onClick={() => openItem(item)} className="flex min-w-0 flex-1 items-center gap-2.5 py-1 text-left">
                  <span className="flex h-7 w-7 shrink-0 items-center justify-center rounded-md border border-border/70" style={{ backgroundColor: `${kindStyle(item.kind).hex}16` }}>
                    <span className="h-2.5 w-2.5 rounded-full" style={{ backgroundColor: kindStyle(item.kind).hex }} />
                  </span>
                  <span className="min-w-0 flex-1">
                    <span className="flex items-baseline gap-2">
                      <span className="truncate font-mono text-xs font-medium">{item.name}</span>
                      <span className="shrink-0 text-[9px] uppercase tracking-wide text-muted-foreground">{kindStyle(item.kind).label}</span>
                    </span>
                    <span className="mt-0.5 block truncate font-mono text-[10px] text-muted-foreground">{item.fqn}</span>
                    <span className="mt-0.5 block truncate text-[9.5px] text-muted-foreground">{item.project} · {item.file}:{item.line}</span>
                  </span>
                  <span className="hidden shrink-0 text-right text-[9.5px] leading-relaxed tabular-nums text-muted-foreground sm:block">
                    {item.inCalls} in<br />{item.outCalls} out
                  </span>
                </button>
                <button
                  type="button"
                  onClick={() => {
                    onAdd(item);
                    setOpen(false);
                  }}
                  className="rounded-md p-1.5 text-muted-foreground opacity-0 hover:bg-secondary hover:text-foreground group-hover:opacity-100 focus:opacity-100"
                  title="Add to current graph"
                  aria-label={`Add ${item.name} to current graph`}
                >
                  <Plus className="h-3.5 w-3.5" />
                </button>
              </div>
            ))}
            {!searchQuery.isLoading && items.length === 0 && (
              <div className="px-3 py-8 text-center">
                <p className="text-xs font-medium">No symbols found</p>
                <p className="mt-1 text-[11px] text-muted-foreground">Try a shorter name or a fully qualified symbol.</p>
              </div>
            )}
          </div>
          <div className="flex items-center gap-3 border-t border-border bg-secondary/35 px-3 py-1.5 text-[9.5px] text-muted-foreground">
            <span>↑↓ Navigate</span>
            <span className="flex items-center gap-1"><CornerDownLeft className="h-2.5 w-2.5" /> Open graph</span>
            <span className="ml-auto">Esc Close</span>
          </div>
        </div>
      )}
    </div>
  );
}
