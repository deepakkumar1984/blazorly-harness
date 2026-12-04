import { useEffect, useId, useState } from 'react';
import { Code2, Eye } from 'lucide-react';
import { resolveTheme, useAppearanceStore } from '@/stores/appearance';

interface MermaidDiagramProps {
  code: string;
  settled?: boolean;
}

let mermaidPromise: Promise<typeof import('mermaid')> | null = null;

function loadMermaid() {
  if (!mermaidPromise) {
    mermaidPromise = import('mermaid');
  }
  return mermaidPromise;
}

export function MermaidDiagram({ code, settled = true }: MermaidDiagramProps) {
  const reactId = useId().replace(/[:]/g, '');
  const themeMode = useAppearanceStore((s) => s.theme);
  const resolved = resolveTheme(themeMode);

  const [svg, setSvg] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [showSource, setShowSource] = useState(false);

  useEffect(() => {
    if (!settled) return;
    let cancelled = false;

    const renderDiagram = async () => {
      try {
        const mod = await loadMermaid();
        const mermaid = mod.default;
        mermaid.initialize({
          startOnLoad: false,
          securityLevel: 'strict',
          theme: resolved === 'dark' ? 'dark' : 'neutral',
          fontFamily: '"DM Sans", sans-serif',
        });
        const renderId = `mmd-${reactId}-${Date.now()}`;
        const result = await mermaid.render(renderId, code.trim());
        if (!cancelled) {
          setSvg(result.svg);
          setError(null);
        }
      } catch (err) {
        if (!cancelled) {
          setSvg(null);
          setError(err instanceof Error ? err.message : 'Diagram could not be rendered.');
        }
      }
    };

    void renderDiagram();
    return () => {
      cancelled = true;
    };
  }, [code, settled, resolved, reactId]);

  if (!settled) {
    return (
      <div className="my-3 rounded-lg border border-border bg-muted/40 p-3 font-mono text-xs text-muted-foreground">
        Streaming diagram…
      </div>
    );
  }

  return (
    <div className="my-3 overflow-hidden rounded-lg border border-border bg-card">
      <div className="flex items-center justify-between border-b border-border bg-muted/40 px-3 py-1.5">
        <span className="font-mono text-[11px] font-medium text-muted-foreground">mermaid</span>
        <button
          type="button"
          onClick={() => setShowSource((v) => !v)}
          className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-xs text-muted-foreground transition-colors hover:bg-accent hover:text-foreground cursor-pointer"
        >
          {showSource ? <Eye className="h-3.5 w-3.5" /> : <Code2 className="h-3.5 w-3.5" />}
          <span>{showSource ? 'Diagram' : 'Source'}</span>
        </button>
      </div>

      {showSource || error || !svg ? (
        <div className="p-3">
          {error && <p className="mb-2 text-xs text-destructive-text">{error}</p>}
          <pre className="overflow-x-auto font-mono text-xs leading-relaxed text-foreground">
            <code>{code}</code>
          </pre>
        </div>
      ) : (
        <div
          className="flex justify-center overflow-x-auto p-4 [&_svg]:max-w-full"
          dangerouslySetInnerHTML={{ __html: svg }}
        />
      )}
    </div>
  );
}
