import { useEffect, useId, useState } from 'react';
import { Code2, Eye } from 'lucide-react';
import { CopyButton } from '@/components/opensource-ui';
import { isDarkSurface, useAppearanceStore } from '@/stores/appearance';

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
  const surface = useAppearanceStore((s) => s.surface);
  const dark = isDarkSurface(surface);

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
          theme: dark ? 'dark' : 'neutral',
          fontFamily: '"Geist", sans-serif',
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
  }, [code, settled, reactId, dark]);

  if (!settled) {
    return (
      <div className="my-3 rounded-xl border border-neutral-200 bg-neutral-50 p-3 font-mono text-xs text-neutral-500">
        Streaming diagram…
      </div>
    );
  }

  return (
    <div className="my-3 overflow-hidden rounded-xl border border-neutral-200 bg-white">
      <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-3 py-1.5">
        <span className="font-mono text-[11px] font-medium text-neutral-500">mermaid</span>
        <div className="flex items-center gap-1.5">
          <CopyButton value={code} label="Copy" copiedLabel="Copied" size="xs" />
          <button
            type="button"
            onClick={() => setShowSource((v) => !v)}
            className="inline-flex cursor-pointer items-center gap-1 rounded-md border border-neutral-200 bg-white px-2 py-0.5 text-[11px] font-medium text-neutral-600 transition-colors hover:border-neutral-300 hover:text-neutral-900"
          >
            {showSource ? <Eye className="h-3 w-3" /> : <Code2 className="h-3 w-3" />}
            <span>{showSource ? 'Diagram' : 'Source'}</span>
          </button>
        </div>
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
