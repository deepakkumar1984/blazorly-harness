import { useEffect, useMemo, useRef, useState } from 'react';
import type { CanvasGraphEdge, PositionedCanvasNode } from '@/lib/graph-canvas';
import { Graph3DEngine } from '@/lib/graph-3d-engine';
import type { GraphViewportEngine } from '@/lib/graph-viewport';
import { kindStyle } from '@/lib/graph-colors';

interface Props {
  nodes: PositionedCanvasNode[];
  edges: CanvasGraphEdge[];
  selectedId: string | null;
  dark: boolean;
  autoRotate: boolean;
  isolate: boolean;
  reducedMotion: boolean;
  engineRef: React.MutableRefObject<GraphViewportEngine | null>;
  onSelect: (id: string | null) => void;
  onDoubleClick: (id: string) => void;
}

export function Graph3DCanvas({ nodes, edges, selectedId, dark, autoRotate, isolate, reducedMotion, engineRef, onSelect, onDoubleClick }: Props) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const labelLayerRef = useRef<HTMLDivElement | null>(null);
  const engineInstanceRef = useRef<Graph3DEngine | null>(null);
  const callbacksRef = useRef({ onSelect, onDoubleClick });
  callbacksRef.current = { onSelect, onDoubleClick };
  const [hover, setHover] = useState<{ id: string; x: number; y: number } | null>(null);
  const [supported, setSupported] = useState(true);
  const nodesById = useMemo(() => new Map(nodes.map((n) => [n.id, n])), [nodes]);

  useEffect(() => {
    const canvas = canvasRef.current;
    const labels = labelLayerRef.current;
    if (!canvas || !labels) return;
    const engine = new Graph3DEngine(
      canvas,
      labels,
      {
        onSelect: (id) => callbacksRef.current.onSelect(id),
        onDoubleClick: (id) => callbacksRef.current.onDoubleClick(id),
        onHover: (id, clientX, clientY) => {
          if (!id) setHover(null);
          else {
            const rect = canvas.getBoundingClientRect();
            setHover({ id, x: clientX - rect.left, y: clientY - rect.top });
          }
        },
      },
      dark,
    );
    engineInstanceRef.current = engine;
    setSupported(engine.supported);
    engineRef.current = engine.supported ? engine : null;
    return () => {
      engine.dispose();
      if (engineRef.current === engine) engineRef.current = null;
      if (engineInstanceRef.current === engine) engineInstanceRef.current = null;
    };
    // The scene is created once; updates flow through the effects below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => engineInstanceRef.current?.setData(nodes, edges), [nodes, edges]);
  useEffect(() => engineInstanceRef.current?.setSelected(selectedId), [selectedId]);
  useEffect(() => engineInstanceRef.current?.setTheme(dark), [dark]);
  useEffect(() => engineInstanceRef.current?.setAutoRotate(autoRotate), [autoRotate]);
  useEffect(() => engineInstanceRef.current?.setIsolate(isolate), [isolate]);
  useEffect(() => engineInstanceRef.current?.setReducedMotion(reducedMotion), [reducedMotion]);

  const hoveredNode = hover ? nodesById.get(hover.id) : null;

  return (
    <div
      className="relative h-full w-full overflow-hidden outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
      style={{ background: dark ? '#070b14' : '#eaf0f6' }}
      tabIndex={0}
      aria-label="Interactive 3D code graph. Drag to orbit, scroll to zoom, or use arrow keys to select nodes and Enter to expand."
      onKeyDown={(event) => {
        if (event.key === 'Escape') onSelect(null);
        if (event.key === '+' || event.key === '=') engineRef.current?.zoomBy(1.2);
        if (event.key === '-') engineRef.current?.zoomBy(1 / 1.2);
        if (event.key.toLowerCase() === 'f') engineRef.current?.fitToNodes();
        if (event.key.startsWith('Arrow') && nodes.length > 0) {
          event.preventDefault();
          const current = nodes.findIndex((node) => node.id === selectedId);
          const delta = event.key === 'ArrowRight' || event.key === 'ArrowDown' ? 1 : -1;
          const nextIndex = current < 0 ? 0 : (current + delta + nodes.length) % nodes.length;
          const next = nodes[nextIndex];
          onSelect(next.id);
          engineRef.current?.focusNode?.(next.id);
        }
        if (event.key === 'Enter' && selectedId) {
          event.preventDefault();
          onDoubleClick(selectedId);
        }
      }}
    >
      <canvas ref={canvasRef} className="block h-full w-full touch-none" style={{ cursor: 'grab' }} />
      <div ref={labelLayerRef} className="pointer-events-none absolute inset-0 overflow-hidden" />

      {!supported && (
        <div className="absolute inset-0 flex items-center justify-center bg-background/95 p-6 text-center">
          <div className="max-w-md text-sm leading-relaxed text-muted-foreground">
            WebGL is unavailable in this browser. Enable hardware acceleration, or switch to the 2D view.
          </div>
        </div>
      )}

      <div className="pointer-events-none absolute bottom-3 right-3 hidden items-center gap-2 rounded-md border px-2.5 py-1.5 text-[10px] shadow-sm sm:flex"
        style={{ background: dark ? 'rgba(9,14,25,0.88)' : 'rgba(255,255,255,0.9)', borderColor: dark ? '#26334a' : '#cbd8e4', color: dark ? '#9fb1c8' : '#52667b' }}
      >
        <span>Drag · orbit</span>
        <span className="opacity-40">/</span>
        <span>Shift + drag · pan</span>
        <span className="opacity-40">/</span>
        <span>Scroll · zoom</span>
      </div>

      {hoveredNode && hover && (
        <div
          className="pointer-events-none absolute z-30 max-w-[310px] rounded-lg border px-3 py-2 text-xs shadow-lg"
          style={{
            left: Math.max(8, Math.min(hover.x + 16, (canvasRef.current?.clientWidth ?? 800) - 320)),
            top: Math.max(8, Math.min(hover.y + 14, (canvasRef.current?.clientHeight ?? 600) - 112)),
            background: 'var(--popover)',
            color: 'var(--popover-foreground)',
            borderColor: 'var(--border)',
          }}
        >
          <div className="flex items-center gap-1.5">
            <span className="h-2 w-2 shrink-0 rounded-full" style={{ backgroundColor: kindStyle(hoveredNode.kind).hex }} />
            <span className="truncate font-semibold">{hoveredNode.label}</span>
            <span className="ml-auto text-[9px] uppercase tracking-wider text-muted-foreground">{kindStyle(hoveredNode.kind).label}</span>
          </div>
          <div className="mt-0.5 truncate font-mono text-[10.5px] text-muted-foreground">{hoveredNode.fullLabel}</div>
          {hoveredNode.file && (
            <div className="mt-1 truncate font-mono text-[10px] text-muted-foreground">
              {hoveredNode.file}{hoveredNode.line ? `:${hoveredNode.line}` : ''}
            </div>
          )}
          <div className="mt-1.5 flex flex-wrap gap-x-3 gap-y-0.5 text-[10.5px] tabular-nums text-muted-foreground">
            {hoveredNode.symbolCount !== undefined && <span>{hoveredNode.symbolCount.toLocaleString()} symbols</span>}
            {hoveredNode.inCalls !== undefined && <span>{hoveredNode.inCalls} callers</span>}
            {hoveredNode.outCalls !== undefined && <span>{hoveredNode.outCalls} callees</span>}
          </div>
        </div>
      )}
    </div>
  );
}
