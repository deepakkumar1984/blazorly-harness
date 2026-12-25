import { useEffect, useMemo, useRef, useState } from 'react';
import type { PositionedCanvasNode, CanvasGraphEdge } from '@/lib/graph-canvas';
import { GraphCanvasEngine } from '@/lib/graph-canvas';
import type { GraphViewportEngine } from '@/lib/graph-viewport';
import { kindStyle } from '@/lib/graph-colors';

interface Props {
  nodes: PositionedCanvasNode[];
  edges: CanvasGraphEdge[];
  selectedId: string | null;
  dark: boolean;
  engineRef: React.MutableRefObject<GraphViewportEngine | null>;
  onSelect: (id: string | null) => void;
  onDoubleClick: (id: string) => void;
  onNodeMove: (id: string, x: number, y: number) => void;
}

export function WebGLGraphCanvas({
  nodes,
  edges,
  selectedId,
  dark,
  engineRef,
  onSelect,
  onDoubleClick,
  onNodeMove,
}: Props) {
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const labelLayerRef = useRef<HTMLDivElement | null>(null);
  const minimapRef = useRef<HTMLCanvasElement | null>(null);
  const callbacksRef = useRef({ onSelect, onDoubleClick, onNodeMove });
  callbacksRef.current = { onSelect, onDoubleClick, onNodeMove };

  const [hover, setHover] = useState<{ id: string; x: number; y: number } | null>(null);
  const [supported, setSupported] = useState(true);
  const nodesById = useMemo(() => new Map(nodes.map((n) => [n.id, n])), [nodes]);

  useEffect(() => {
    const canvas = canvasRef.current;
    const labels = labelLayerRef.current;
    const minimap = minimapRef.current;
    if (!canvas || !labels || !minimap) return;

    const engine = new GraphCanvasEngine(
      canvas,
      labels,
      minimap,
      {
        onSelect: (id) => callbacksRef.current.onSelect(id),
        onDoubleClick: (id) => callbacksRef.current.onDoubleClick(id),
        onNodeMove: (id, x, y) => callbacksRef.current.onNodeMove(id, x, y),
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
    setSupported(engine.supported);
    engineRef.current = engine.supported ? engine : null;
    return () => {
      engine.dispose();
      if (engineRef.current === engine) engineRef.current = null;
    };
    // Engine is created once per mount; theme updates go through setTheme.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    engineRef.current?.setData(nodes, edges);
  }, [nodes, edges, engineRef]);

  useEffect(() => {
    engineRef.current?.setSelected(selectedId);
  }, [selectedId, engineRef]);

  useEffect(() => {
    engineRef.current?.setTheme(dark);
  }, [dark, engineRef]);

  const hoveredNode = hover ? nodesById.get(hover.id) : null;

  return (
    <div
      className="relative h-full w-full overflow-hidden"
      style={{
        backgroundColor: 'var(--code-bg)',
        backgroundImage: 'radial-gradient(var(--dot-grid-color) 1px, transparent 1px)',
        backgroundSize: '22px 22px',
      }}
      onKeyDown={(e) => {
        if (e.key === 'Escape') onSelect(null);
        if (e.key === '+' || e.key === '=') engineRef.current?.zoomBy(1.2);
        if (e.key === '-') engineRef.current?.zoomBy(1 / 1.2);
      }}
      tabIndex={0}
    >
      <canvas ref={canvasRef} className="block h-full w-full touch-none" style={{ cursor: 'grab' }} />
      <div ref={labelLayerRef} className="pointer-events-none absolute inset-0 overflow-hidden" />

      {!supported && (
        <div className="absolute inset-0 flex items-center justify-center bg-background/90 p-6 text-center">
          <div className="max-w-md text-sm text-muted-foreground">
            WebGL2 is unavailable in this browser. Enable hardware acceleration to render large code graphs.
          </div>
        </div>
      )}

      <div
        className="pointer-events-none absolute bottom-3 right-3 overflow-hidden rounded-md border shadow-sm"
        style={{ borderColor: 'var(--border)', background: 'var(--card)' }}
      >
        <canvas ref={minimapRef} style={{ width: 160, height: 110, display: 'block' }} />
      </div>

      {hoveredNode && hover && (
        <div
          className="pointer-events-none absolute z-30 max-w-[300px] rounded-lg border px-3 py-2 text-xs shadow-lg"
          style={{
            left: Math.max(8, Math.min(hover.x + 16, (canvasRef.current?.clientWidth ?? 800) - 310)),
            top: Math.max(8, Math.min(hover.y + 14, (canvasRef.current?.clientHeight ?? 600) - 110)),
            background: 'var(--popover)',
            color: 'var(--popover-foreground)',
            borderColor: 'var(--border)',
          }}
        >
          <div className="flex items-center gap-1.5">
            <span className="h-2 w-2 shrink-0 rounded-full" style={{ backgroundColor: kindStyle(hoveredNode.kind).hex }} />
            <span className="truncate font-semibold">{hoveredNode.label}</span>
          </div>
          <div className="mt-0.5 truncate font-mono text-[10.5px] text-muted-foreground">{hoveredNode.fullLabel}</div>
          {hoveredNode.file && (
            <div className="mt-1 truncate font-mono text-[10px] text-muted-foreground">
              {hoveredNode.file}
              {hoveredNode.line ? `:${hoveredNode.line}` : ''}
            </div>
          )}
          <div className="mt-1.5 flex flex-wrap gap-x-3 gap-y-0.5 text-[10.5px] text-muted-foreground tabular-nums">
            {hoveredNode.symbolCount !== undefined && hoveredNode.kind !== 'method' && (
              <span>{hoveredNode.symbolCount.toLocaleString()} symbols</span>
            )}
            {hoveredNode.inCalls !== undefined && <span>{hoveredNode.inCalls} callers</span>}
            {hoveredNode.outCalls !== undefined && <span>{hoveredNode.outCalls} callees</span>}
            {hoveredNode.inWeight !== undefined && hoveredNode.kind !== 'method' && (
              <>
                <span>in {hoveredNode.inWeight}</span>
                <span>out {hoveredNode.outWeight}</span>
              </>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
