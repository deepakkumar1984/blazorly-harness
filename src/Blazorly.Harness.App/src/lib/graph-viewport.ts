import type { CanvasGraphEdge, PositionedCanvasNode } from './graph-canvas';

export interface GraphViewportEngine {
  setData(nodes: PositionedCanvasNode[], edges: CanvasGraphEdge[]): void;
  setSelected(id: string | null): void;
  setTheme(dark: boolean): void;
  fitToNodes(ids?: string[]): void;
  zoomBy(factor: number): void;
  focusNode?(id: string): void;
  resetView?(): void;
}
