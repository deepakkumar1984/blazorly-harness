import { useState } from 'react';
import { ChevronDown, ChevronRight } from 'lucide-react';

interface JsonTreeProps {
  value: unknown;
  name?: string;
  depth?: number;
  autoExpandDepth?: number;
}

export function JsonTree({ value, name, depth = 0, autoExpandDepth = 2 }: JsonTreeProps) {
  const isObject = value !== null && typeof value === 'object';
  const isArray = Array.isArray(value);
  const [open, setOpen] = useState(depth < autoExpandDepth);

  if (!isObject) {
    return (
      <div className="flex items-baseline gap-1.5 py-0.5 font-mono text-xs leading-5" style={{ paddingLeft: depth * 14 }}>
        {name !== undefined && <span className="shrink-0 text-muted-foreground">{name}:</span>}
        <PrimitiveValue value={value} />
      </div>
    );
  }

  const entries = isArray
    ? value.map((item, index) => [String(index), item] as const)
    : Object.entries(value as Record<string, unknown>);

  const summary = isArray ? `[${entries.length}]` : `{${entries.length}}`;

  return (
    <div>
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        aria-expanded={open}
        className="flex w-full items-center gap-1 rounded py-0.5 text-left font-mono text-xs leading-5 transition-colors hover:bg-accent/60 cursor-pointer"
        style={{ paddingLeft: depth * 14 }}
      >
        {open ? (
          <ChevronDown className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        ) : (
          <ChevronRight className="h-3.5 w-3.5 shrink-0 text-muted-foreground" />
        )}
        {name !== undefined && <span className="text-foreground">{name}:</span>}
        <span className="text-muted-foreground">{summary}</span>
      </button>

      {open && (
        <div>
          {entries.length === 0 ? (
            <div className="py-0.5 font-mono text-xs text-muted-foreground" style={{ paddingLeft: (depth + 1) * 14 }}>
              empty
            </div>
          ) : (
            entries.map(([k, v]) => (
              <JsonTree key={k} name={k} value={v} depth={depth + 1} autoExpandDepth={autoExpandDepth} />
            ))
          )}
        </div>
      )}
    </div>
  );
}

function PrimitiveValue({ value }: { value: unknown }) {
  if (value === null) return <span className="text-muted-foreground">null</span>;
  if (typeof value === 'boolean') return <span className="text-[var(--hl-keyword)]">{String(value)}</span>;
  if (typeof value === 'number') return <span className="tabular-nums text-[var(--hl-number)]">{String(value)}</span>;
  if (typeof value === 'string') {
    const clipped = value.length > 400 ? `${value.slice(0, 400)}…` : value;
    return <span className="break-all text-[var(--hl-string)]">"{clipped}"</span>;
  }
  return <span className="text-foreground">{String(value)}</span>;
}
