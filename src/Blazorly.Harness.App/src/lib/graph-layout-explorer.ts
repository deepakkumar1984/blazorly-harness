export interface Point2D {
  x: number;
  y: number;
}

export interface LayoutInputNode {
  id: string;
  isSeed?: boolean;
  savedX?: number | null;
  savedY?: number | null;
}

export interface LayoutInputEdge {
  src: string;
  dst: string;
  kind: string;
}

/**
 * Places new nodes without moving already-positioned nodes:
 * - saved user positions and existing positions win;
 * - Member children fan out in a ring around their parent;
 * - callers/callees form wrapped sub-grid bands left/right of the seed (so a 60-callee hop renders
 *   as a compact ~11x6 block rather than a 4000px single column), ordered by neighbor y to reduce crossings.
 */
export function computeIncrementalPositions(
  incomingNodes: LayoutInputNode[],
  edges: LayoutInputEdge[],
  existingPositions: Map<string, Point2D>,
  anchorIds: string[],
): Map<string, Point2D> {
  const result = new Map<string, Point2D>();
  for (const [id, p] of existingPositions) result.set(id, { x: p.x, y: p.y });

  for (const n of incomingNodes) {
    if (existingPositions.has(n.id)) continue;
    if (n.savedX != null && n.savedY != null) result.set(n.id, { x: n.savedX, y: n.savedY });
  }

  const nodeIds = new Set(incomingNodes.map((n) => n.id));
  const childrenOf = new Map<string, string[]>();
  const adjOut = new Map<string, string[]>();
  const adjIn = new Map<string, string[]>();

  for (const e of edges) {
    if (!nodeIds.has(e.src) || !nodeIds.has(e.dst)) continue;
    if (e.kind === 'Member') {
      if (!childrenOf.has(e.src)) childrenOf.set(e.src, []);
      childrenOf.get(e.src)!.push(e.dst);
      continue;
    }
    if (!adjOut.has(e.src)) adjOut.set(e.src, []);
    adjOut.get(e.src)!.push(e.dst);
    if (!adjIn.has(e.dst)) adjIn.set(e.dst, []);
    adjIn.get(e.dst)!.push(e.src);
  }

  // 1. Member rings around positioned parents
  for (const [parentId, childIds] of childrenOf) {
    const pp = result.get(parentId);
    if (!pp) continue;
    const pending = childIds.filter((cid) => !result.has(cid));
    if (pending.length === 0) continue;
    const radius = Math.max(150, pending.length * 11);
    pending.forEach((cid, i) => {
      const angle = (2 * Math.PI * i) / pending.length - Math.PI / 2;
      result.set(cid, { x: Math.round(pp.x + Math.cos(angle) * radius), y: Math.round(pp.y + Math.sin(angle) * radius) });
    });
  }

  // 2. Hop columns for caller/callee expansion
  const seedList = anchorIds.filter((id) => result.has(id) || incomingNodes.some((n) => n.id === id));
  const outDist = new Map<string, number>();
  const inDist = new Map<string, number>();

  const bfs = (starts: string[], adj: Map<string, string[]>, out: Map<string, number>) => {
    const q: string[] = [];
    for (const s of starts) {
      out.set(s, 0);
      q.push(s);
    }
    let head = 0;
    while (head < q.length) {
      const cur = q[head++];
      const d = out.get(cur)!;
      if (d >= 6) continue;
      for (const nx of adj.get(cur) ?? []) {
        if (!out.has(nx)) {
          out.set(nx, d + 1);
          q.push(nx);
        }
      }
    }
  };
  bfs(seedList, adjOut, outDist);
  bfs(seedList, adjIn, inDist);

  const remaining = incomingNodes.filter((n) => !result.has(n.id));
  const groups = new Map<number, LayoutInputNode[]>();
  const groupOf = (n: LayoutInputNode): number => {
    if (seedList.includes(n.id)) return 0;
    const od = outDist.get(n.id);
    const id = inDist.get(n.id);
    if (od !== undefined && (id === undefined || od <= id)) return od === 0 ? 0 : od;
    if (id !== undefined && id > 0) return -id;
    return 1;
  };

  for (const n of remaining) {
    const g = groupOf(n);
    if (!groups.has(g)) groups.set(g, []);
    groups.get(g)!.push(n);
  }

  const yHint = (n: LayoutInputNode): number => {
    const ys: number[] = [];
    for (const nx of adjIn.get(n.id) ?? []) {
      const p = result.get(nx);
      if (p) ys.push(p.y);
    }
    for (const nx of adjOut.get(n.id) ?? []) {
      const p = result.get(nx);
      if (p) ys.push(p.y);
    }
    return ys.length > 0 ? ys.reduce((a, b) => a + b, 0) / ys.length : 0;
  };

  const sortedKeys = [...groups.keys()].sort((a, b) => a - b);
  // Assign band centers along X, keeping group 0 at x = 0 when present
  const bandWidth = new Map<number, number>();
  const subColsOf = new Map<number, number>();
  for (const k of sortedKeys) {
    const count = groups.get(k)!.length;
    const subCols = k === 0 ? Math.max(1, Math.ceil(Math.sqrt(count))) : Math.max(1, Math.ceil(Math.sqrt(count * 1.65)));
    subColsOf.set(k, subCols);
    bandWidth.set(k, subCols * 160);
  }

  const totalWidth =
    sortedKeys.reduce((acc, k) => acc + bandWidth.get(k)!, 0) + Math.max(0, sortedKeys.length - 1) * 110;
  let cursor = -totalWidth / 2;

  // If group 0 exists, align group 0 center at origin for a balanced star
  let shiftX = 0;
  {
    let c = cursor;
    for (const k of sortedKeys) {
      if (k === 0) {
        shiftX = c + bandWidth.get(k)! / 2;
        break;
      }
      c += bandWidth.get(k)! + 110;
    }
  }

  const existingByCol = new Map<number, Point2D[]>();
  for (const p of result.values()) {
    const col = Math.round(p.x / 80);
    if (!existingByCol.has(col)) existingByCol.set(col, []);
    existingByCol.get(col)!.push(p);
  }

  const isFree = (x: number, y: number): boolean => {
    for (let dc = -2; dc <= 2; dc++) {
      const list = existingByCol.get(Math.round(x / 80) + dc);
      if (!list) continue;
      for (const p of list) {
        if (Math.abs(p.x - x) < 52 && Math.abs(p.y - y) < 44) return false;
      }
    }
    return true;
  };

  for (const k of sortedKeys) {
    const list = groups.get(k)!;
    list.sort((a, b) => yHint(a) - yHint(b));
    const subCols = subColsOf.get(k)!;
    const rows = Math.ceil(list.length / subCols);
    const width = bandWidth.get(k)!;
    const bandCenterX = cursor + width / 2 - shiftX;
    cursor += width + 110;

    const neighborYs: number[] = [];
    for (const n of list) {
      for (const nx of [...(adjIn.get(n.id) ?? []), ...(adjOut.get(n.id) ?? [])]) {
        const p = result.get(nx);
        if (p) neighborYs.push(p.y);
      }
    }
    const centerY = neighborYs.length > 0 ? neighborYs.reduce((a, b) => a + b, 0) / neighborYs.length : 0;

    list.forEach((n, i) => {
      const r = Math.floor(i / subCols);
      const c = i % subCols;
      let px = Math.round(bandCenterX + (c - (subCols - 1) / 2) * 160);
      let py = Math.round(centerY + (r - (rows - 1) / 2) * 62);
      let guard = 0;
      while (!isFree(px, py) && guard < 60) {
        py += 22;
        guard++;
      }
      const p = { x: px, y: py };
      result.set(n.id, p);
      const colKey = Math.round(px / 80);
      if (!existingByCol.has(colKey)) existingByCol.set(colKey, []);
      existingByCol.get(colKey)!.push(p);
    });
  }

  for (const n of incomingNodes) {
    if (!result.has(n.id)) result.set(n.id, { x: 0, y: 0 });
  }
  return result;
}

export function commonLabelPrefix(labels: string[]): string {
  if (labels.length < 2) return '';
  const first = labels[0];
  let end = first.length;
  for (let i = 1; i < labels.length; i++) {
    const l = labels[i];
    let j = 0;
    while (j < end && j < l.length && first[j] === l[j]) j++;
    end = j;
    if (end === 0) return '';
  }
  const prefix = first.slice(0, end);
  const lastSep = Math.max(prefix.lastIndexOf('.'), prefix.lastIndexOf('/'));
  return lastSep > 0 ? prefix.slice(0, lastSep + 1) : '';
}

export function shortModuleLabel(label: string, sharedPrefix: string): string {
  if (sharedPrefix && label.startsWith(sharedPrefix) && label.length > sharedPrefix.length) {
    return label.slice(sharedPrefix.length);
  }
  return label;
}
