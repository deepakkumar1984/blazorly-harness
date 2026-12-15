import { useMemo, useState } from 'react';
import { RotateCcw } from 'lucide-react';
import type { ToolGroupDto } from '@/api/types';
import { SearchInput } from '@/components/opensource-ui';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { cn } from '@/lib/utils';

interface ToolGroupPickerProps {
  groups: ToolGroupDto[];
  allToolNames: string[];
  /** `null` means every tool is enabled (including tools added later by MCP/plugins). */
  selected: Set<string> | null;
  onChange: (next: Set<string> | null) => void;
  hint?: string;
  maxHeightClass?: string;
  columns?: 1 | 2;
}

export function ToolGroupPicker({
  groups,
  allToolNames,
  selected,
  onChange,
  hint,
  maxHeightClass,
  columns = 2,
}: ToolGroupPickerProps) {
  const [filter, setFilter] = useState('');

  const activeSet = useMemo(() => selected ?? new Set(allToolNames), [selected, allToolNames]);
  const isAllEnabled = selected === null || allToolNames.every((n) => activeSet.has(n));

  const q = filter.trim().toLowerCase();
  const visibleGroups = useMemo(() => {
    if (!q) return groups;
    return groups
      .map((g) => ({
        ...g,
        tools: g.tools.filter(
          (t) =>
            t.name.toLowerCase().includes(q) ||
            t.description.toLowerCase().includes(q) ||
            g.label.toLowerCase().includes(q),
        ),
      }))
      .filter((g) => g.tools.length > 0);
  }, [groups, q]);

  const commit = (next: Set<string>) => {
    if (allToolNames.length > 0 && allToolNames.every((n) => next.has(n))) {
      onChange(null);
    } else {
      onChange(next);
    }
  };

  const toggleGroup = (names: string[], checked: boolean) => {
    const next = new Set(activeSet);
    for (const n of names) {
      if (checked) next.add(n);
      else next.delete(n);
    }
    commit(next);
  };

  const toggleTool = (name: string, checked: boolean) => {
    const next = new Set(activeSet);
    if (checked) next.add(name);
    else next.delete(name);
    commit(next);
  };

  return (
    <div className="space-y-3">
      {hint && <p className="text-xs text-muted-foreground">{hint}</p>}

      <div className="flex flex-wrap items-center justify-between gap-2">
        <SearchInput
          compact
          containerClassName="min-w-[200px] max-w-xs flex-1"
          value={filter}
          onChange={(val) => setFilter(val)}
          onClear={() => setFilter('')}
          placeholder="Filter tools…"
          label="Filter tools"
        />

        <div className="flex items-center gap-2">
          <span className="font-mono text-xs tabular-nums text-muted-foreground">
            {isAllEnabled ? `All ${allToolNames.length} enabled` : `${activeSet.size} / ${allToolNames.length}`}
          </span>
          {!isAllEnabled && (
            <Button size="xs" variant="outline" onClick={() => onChange(null)}>
              <RotateCcw className="h-3 w-3" />
              Enable all
            </Button>
          )}
        </div>
      </div>

      <div
        className={cn(
          'grid gap-2.5',
          columns === 2 ? 'grid-cols-1 md:grid-cols-2' : 'grid-cols-1',
          maxHeightClass && `${maxHeightClass} overflow-y-auto pr-1`,
        )}
      >
        {visibleGroups.length === 0 ? (
          <p className="col-span-full rounded-lg border border-dashed border-border px-4 py-6 text-center text-xs text-muted-foreground">
            No tools match “{filter}”.
          </p>
        ) : (
          visibleGroups.map((group) => {
            const names = group.tools.map((t) => t.name);
            const checkedCount = names.filter((n) => activeSet.has(n)).length;
            const allChecked = checkedCount === names.length;
            const someChecked = checkedCount > 0 && !allChecked;
            return (
              <div key={group.id} className="flex flex-col justify-between rounded-xl border border-border bg-card p-3">
                <div className="flex items-start justify-between gap-2">
                  <label className="flex min-w-0 items-start gap-2 cursor-pointer select-none">
                    <Checkbox
                      className="mt-0.5"
                      checked={allChecked ? true : someChecked ? 'indeterminate' : false}
                      onCheckedChange={(v) => toggleGroup(names, v === true)}
                    />
                    <span className="min-w-0">
                      <span className="block truncate text-xs font-semibold text-foreground">{group.label}</span>
                      {group.hint && (
                        <span className="block line-clamp-1 text-[0.6875rem] text-muted-foreground" title={group.hint}>
                          {group.hint}
                        </span>
                      )}
                    </span>
                  </label>
                  <span className="shrink-0 font-mono text-[0.6875rem] tabular-nums text-muted-foreground">
                    {checkedCount}/{names.length}
                  </span>
                </div>

                <div className="mt-2.5 flex flex-wrap gap-1 pl-6">
                  {group.tools.map((tool) => {
                    const on = activeSet.has(tool.name);
                    return (
                      <button
                        key={tool.name}
                        type="button"
                        onClick={() => toggleTool(tool.name, !on)}
                        title={tool.description}
                        aria-pressed={on}
                        className={cn(
                          'cursor-pointer rounded-md border px-1.5 py-0.5 font-mono text-[0.6875rem] transition-colors',
                          on
                            ? 'border-primary bg-primary text-primary-foreground'
                            : 'border-neutral-200 bg-neutral-50 text-neutral-500 hover:border-neutral-300 hover:text-neutral-900',
                        )}
                      >
                        {tool.name}
                      </button>
                    );
                  })}
                </div>
              </div>
            );
          })
        )}
      </div>
    </div>
  );
}
