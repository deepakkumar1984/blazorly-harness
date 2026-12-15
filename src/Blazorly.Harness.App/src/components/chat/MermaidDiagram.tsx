import { useEffect, useId, useState } from 'react';
import { Code2, Eye } from 'lucide-react';
import { CopyButton } from '@/components/opensource-ui';
import { isDarkSurface, useAppearanceStore } from '@/stores/appearance';

interface MermaidDiagramProps {
  code: string;
  settled?: boolean;
}

type RenderStatus = 'loading' | 'rendered' | 'plain' | 'error';

let mermaidPromise: Promise<typeof import('mermaid')> | null = null;
let renderQueue: Promise<void> = Promise.resolve();
let renderSeq = 0;

function loadMermaid() {
  if (!mermaidPromise) {
    mermaidPromise = import('mermaid');
  }
  return mermaidPromise;
}

function isUnknownDiagramError(err: unknown): boolean {
  if (!(err instanceof Error)) return false;
  return err.name === 'UnknownDiagramError' || /no diagram type detected/i.test(err.message);
}

function enqueueRender<T>(task: () => Promise<T>): Promise<T> {
  const result = renderQueue.then(task, task);
  renderQueue = result.then(
    () => undefined,
    () => undefined,
  );
  return result;
}

function cleanupMermaidTempNodes(renderId: string) {
  document.getElementById(renderId)?.remove();
  document.getElementById(`d${renderId}`)?.remove();
}

export function MermaidDiagram({ code, settled = true }: MermaidDiagramProps) {
  const safeId = useId().replace(/[^a-zA-Z0-9_-]/g, '');
  const surface = useAppearanceStore((s) => s.surface);
  const dark = isDarkSurface(surface);

  const [svg, setSvg] = useState<string | null>(null);
  const [status, setStatus] = useState<RenderStatus>('loading');
  const [showSource, setShowSource] = useState(false);

  useEffect(() => {
    if (!settled) return;
    const trimmed = code.trim();
    if (trimmed.length === 0) {
      setSvg(null);
      setStatus('plain');
      return;
    }

    let cancelled = false;
    setStatus('loading');

    const renderDiagram = async () => {
      try {
        const renderedSvg = await enqueueRender(async () => {
          const mod = await loadMermaid();
          const mermaid = mod.default;
          mermaid.initialize({
            startOnLoad: false,
            securityLevel: 'strict',
            suppressErrorRendering: true,
            theme: dark ? 'dark' : 'neutral',
            fontFamily: '"Geist", sans-serif',
          });
          const renderId = `mmd-${safeId}-${++renderSeq}`;
          try {
            const result = await mermaid.render(renderId, trimmed);
            return result.svg;
          } finally {
            cleanupMermaidTempNodes(renderId);
          }
        });
        if (!cancelled) {
          setSvg(renderedSvg);
          setStatus('rendered');
        }
      } catch (err) {
        if (!cancelled) {
          setSvg(null);
          setStatus(isUnknownDiagramError(err) ? 'plain' : 'error');
        }
      }
    };

    void renderDiagram();
    return () => {
      cancelled = true;
    };
  }, [code, settled, safeId, dark]);

  if (!settled) {
    return (
      <div className="my-3 rounded-xl border border-neutral-200 bg-neutral-50 p-3 font-mono text-xs text-neutral-500">
        Streaming diagram…
      </div>
    );
  }

  // Non-Mermaid content (e.g. a directory tree mistakenly fenced as ```mermaid) falls back
  // silently to a standard plain-text code block with no error banner.
  if (status === 'plain') {
    return (
      <div className="my-3 overflow-hidden rounded-xl border border-neutral-200 bg-white">
        <div className="flex items-center justify-between border-b border-neutral-100 bg-neutral-50 px-3 py-1.5">
          <span className="font-mono text-[0.6875rem] text-neutral-500">text</span>
          <CopyButton value={code} label="Copy" copiedLabel="Copied" size="xs" />
        </div>
        <pre className="overflow-x-auto bg-white p-3.5 text-xs leading-relaxed">
          <code className="text-neutral-800">{code}</code>
        </pre>
      </div>
    );
  }

  const canToggleDiagram = status === 'rendered' && svg !== null;

  return (
    <div className="my-3 overflow-hidden rounded-xl border border-neutral-200 bg-white">
      <div className="flex items-center justify-between gap-2 border-b border-neutral-100 bg-neutral-50 px-3 py-1.5">
        <div className="flex min-w-0 items-center gap-2">
          <span className="font-mono text-[0.6875rem] font-medium text-neutral-500">mermaid</span>
          {status === 'error' && (
            <span className="truncate text-[0.6875rem] text-neutral-400">
              Could not render diagram — showing source
            </span>
          )}
        </div>
        <div className="flex shrink-0 items-center gap-1.5">
          <CopyButton value={code} label="Copy" copiedLabel="Copied" size="xs" />
          {canToggleDiagram && (
            <button
              type="button"
              onClick={() => setShowSource((v) => !v)}
              className="inline-flex cursor-pointer items-center gap-1 rounded-md border border-neutral-200 bg-white px-2 py-0.5 text-[0.6875rem] font-medium text-neutral-600 transition-colors hover:border-neutral-300 hover:text-neutral-900"
            >
              {showSource ? <Eye className="h-3 w-3" /> : <Code2 className="h-3 w-3" />}
              <span>{showSource ? 'Diagram' : 'Source'}</span>
            </button>
          )}
        </div>
      </div>

      {!canToggleDiagram || showSource ? (
        <pre className="overflow-x-auto bg-white p-3.5 font-mono text-xs leading-relaxed">
          <code className="text-neutral-800">{code}</code>
        </pre>
      ) : (
        <div
          className="flex justify-center overflow-x-auto p-4 [&_svg]:h-auto [&_svg]:max-w-full"
          dangerouslySetInnerHTML={{ __html: svg }}
        />
      )}
    </div>
  );
}
