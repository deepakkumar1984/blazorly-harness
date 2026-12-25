import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle,
  Box,
  ChevronLeft,
  Focus,
  Layers,
  Loader2,
  Map as MapIcon,
  Maximize2,
  Minus,
  Orbit,
  Plus,
  RefreshCw,
  RotateCw,
  Search,
  Square,
  Terminal,
  Waypoints,
  X,
} from 'lucide-react';
import { toast } from 'sonner';
import { api } from '@/api/client';
import {
  codeGraphApi,
  type GraphArchNode,
  type GraphArchResponse,
  type GraphEdge,
  type GraphSubgraphResponse,
} from '@/api/codeGraph';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Graph3DCanvas } from '@/components/graph/Graph3DCanvas';
import { GraphCommandSearch } from '@/components/graph/GraphCommandSearch';
import { NodeInspector } from '@/components/graph/NodeInspector';
import { WebGLGraphCanvas } from '@/components/graph/WebGLGraphCanvas';
import type { PositionedCanvasNode } from '@/lib/graph-canvas';
import type { GraphViewportEngine } from '@/lib/graph-viewport';
import { EDGE_KINDS, NODE_KINDS, kindStyle } from '@/lib/graph-colors';
import { computeIncrementalPositions, type Point2D } from '@/lib/graph-layout-explorer';
import { cn } from '@/lib/utils';
import { isDarkSurface, useAppearanceStore } from '@/stores/appearance';
import { useWorkspaceStore } from '@/stores/workspace';

type ViewMode = 'architecture' | 'explorer';
type ArchLevel = 'project' | 'module' | 'types';

interface TrailItem {
  viewMode: ViewMode;
  archLevel?: ArchLevel;
  moduleFilter?: string | null;
  seedId?: string;
  label: string;
}

interface GraphMaps {
  nodes: Map<string, PositionedCanvasNode>;
  edges: Map<string, GraphEdge>;
}

function edgeKey(e: GraphEdge): string {
  return `${e.src}\u001f${e.dst}\u001f${e.kind}`;
}

const EXPLORER_KIND_CHIPS = ['Call', 'Instantiate', 'Implement', 'Inherit', 'References', 'Imports'];

export function CodeGraphPage() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const surface = useAppearanceStore((s) => s.surface);
  const dark = isDarkSurface(surface);

  const { data: wsData } = useQuery({ queryKey: ['workspaces'], queryFn: api.listWorkspaces });
  const activeWorkspaceId = useWorkspaceStore((s) => s.activeWorkspaceId);
  const openFileTab = useWorkspaceStore((s) => s.openFileTab);
  const setActiveWorkspaceId = useWorkspaceStore((s) => s.setActiveWorkspaceId);

  const workspaces = useMemo(() => (wsData?.workspaces ?? []).filter((w) => Boolean(w.root)), [wsData]);

  const [wsId, setWsId] = useState<string>('');
  useEffect(() => {
    if (wsId || workspaces.length === 0) return;
    const preferred =
      (activeWorkspaceId && workspaces.some((w) => w.id === activeWorkspaceId) ? activeWorkspaceId : null) ??
      wsData?.defaultWorkspaceId ??
      workspaces[0].id;
    if (preferred) setWsId(preferred);
  }, [activeWorkspaceId, workspaces, wsData, wsId]);

  const selectedWorkspace = workspaces.find((w) => w.id === wsId);

  const statusQuery = useQuery({
    queryKey: ['codegraph-status', wsId],
    queryFn: () => codeGraphApi.status({ workspaceId: wsId }),
    enabled: Boolean(wsId),
    refetchInterval: (q) => (q.state.data?.running || q.state.data?.status === 'provisioning' ? 650 : false),
  });
  const status = statusQuery.data;

  const [viewMode, setViewMode] = useState<ViewMode>('architecture');
  const [renderMode, setRenderMode] = useState<'3d' | '2d'>('3d');
  const [autoRotate, setAutoRotate] = useState(false);
  const [isolateConnections, setIsolateConnections] = useState(false);
  const [reducedMotion, setReducedMotion] = useState(() => window.matchMedia('(prefers-reduced-motion: reduce)').matches);
  const [archLevel, setArchLevel] = useState<ArchLevel>('project');
  const [archModuleFilter, setArchModuleFilter] = useState<string | null>(null);
  const [trail, setTrail] = useState<TrailItem[]>([]);
  const [trailIndex, setTrailIndex] = useState(-1);

  const [direction, setDirection] = useState<'both' | 'callers' | 'callees'>('both');
  const [depth, setDepth] = useState(1);
  const [edgeKindsOn, setEdgeKindsOn] = useState<Set<string>>(
    () => new Set(['Call', 'Instantiate']),
  );
  const [maxNodes, setMaxNodes] = useState(300);
  const [minEdgeWeight, setMinEdgeWeight] = useState(1);
  const [truncatedNote, setTruncatedNote] = useState(false);

  const [leftTab, setLeftTab] = useState<'symbols' | 'routes'>('symbols');
  const [leftOpen, setLeftOpen] = useState(true);
  const [searchQuery, setSearchQuery] = useState('');
  const [debouncedQuery, setDebouncedQuery] = useState('');
  const [kindFilter, setKindFilter] = useState('');
  const [routeFilter, setRouteFilter] = useState('');
  const [debouncedRouteFilter, setDebouncedRouteFilter] = useState('');

  const [selectedSymbolId, setSelectedSymbolId] = useState<string | null>(null);
  const [selectedArchNode, setSelectedArchNode] = useState<GraphArchNode | null>(null);
  const [drawerOpen, setDrawerOpen] = useState(false);
  const [legendOpen, setLegendOpen] = useState(true);
  const [indexBusy, setIndexBusy] = useState(false);
  const [viewLoading, setViewLoading] = useState(false);
  const [autoIndexOnOpen, setAutoIndexOnOpen] = useState(true);

  const [graph, setGraph] = useState<GraphMaps>({ nodes: new Map(), edges: new Map() });
  const graphRef = useRef(graph);
  const positionsRef = useRef<Map<string, Point2D>>(new Map());
  const currentScopeRef = useRef('explorer');
  const archNodesRef = useRef<Map<string, GraphArchNode>>(new Map());
  const pendingFitRef = useRef<string[] | 'all' | null>(null);
  const reqSeqRef = useRef(0);
  const autoStartedRef = useRef<string | null>(null);
  const wasRunningRef = useRef(false);
  const engineRef = useRef<GraphViewportEngine | null>(null);

  useEffect(() => {
    const media = window.matchMedia('(prefers-reduced-motion: reduce)');
    const update = () => setReducedMotion(media.matches);
    media.addEventListener('change', update);
    return () => media.removeEventListener('change', update);
  }, []);

  useEffect(() => {
    const t = setTimeout(() => setDebouncedQuery(searchQuery.trim()), 200);
    return () => clearTimeout(t);
  }, [searchQuery]);

  useEffect(() => {
    const t = setTimeout(() => setDebouncedRouteFilter(routeFilter.trim()), 200);
    return () => clearTimeout(t);
  }, [routeFilter]);

  const commitGraph = useCallback((nextNodes: Map<string, PositionedCanvasNode>, nextEdges: Map<string, GraphEdge>, positions?: Map<string, Point2D>) => {
    const g = { nodes: nextNodes, edges: nextEdges };
    graphRef.current = g;
    setGraph(g);
    if (positions) positionsRef.current = positions;
  }, []);

  const pushTrail = useCallback((item: TrailItem) => {
    const last = trail[trailIndex];
    if (
      last &&
      last.viewMode === item.viewMode &&
      last.archLevel === item.archLevel &&
      (last.moduleFilter ?? null) === (item.moduleFilter ?? null) &&
      last.seedId === item.seedId &&
      last.label === item.label
    ) return;
    setTrail((prev) => [...prev.slice(0, trailIndex + 1), item].slice(-40));
    setTrailIndex((prev) => Math.min(prev + 1, 39));
  }, [trail, trailIndex]);

  const resetCanvasState = useCallback(() => {
    commitGraph(new Map(), new Map(), new Map());
    positionsRef.current = new Map();
    setSelectedSymbolId(null);
    setSelectedArchNode(null);
    setTruncatedNote(false);
    setTrail([]);
    setTrailIndex(-1);
  }, [commitGraph]);

  const handleWorkspaceChange = (nextId: string) => {
    reqSeqRef.current++;
    setWsId(nextId);
    resetCanvasState();
    setArchLevel('project');
    setArchModuleFilter(null);
    setViewMode('architecture');
  };

  const activeEdgeKinds = useCallback((): string[] => {
    const list = Object.keys(EDGE_KINDS).filter((k) => k !== 'Architecture' && k !== 'Member' && edgeKindsOn.has(k));
    return list.length > 0 ? list : ['Call'];
  }, [edgeKindsOn]);

  const refreshCurrentViewRef = useRef<() => void>(() => {});

  const loadArchitecture = useCallback(
    async (level: ArchLevel, moduleFilter: string | null, recordTrail: boolean) => {
      if (!wsId) return;
      const seq = ++reqSeqRef.current;
      setViewMode('architecture');
      setArchLevel(level);
      setArchModuleFilter(moduleFilter);
      setSelectedSymbolId(null);
      setSelectedArchNode(null);
      setViewLoading(true);
      try {
        const res: GraphArchResponse = await codeGraphApi.architecture({
          workspaceId: wsId,
          level,
          moduleFilter: moduleFilter ?? undefined,
        });
        if (seq !== reqSeqRef.current) return;

        archNodesRef.current = new Map(res.nodes.map((n) => [n.id, n]));
        currentScopeRef.current = res.scope;

        const moduleLabels = new Map<string, string>();
        if (level === 'module') {
          const byBase = new Map<string, GraphArchNode[]>();
          for (const n of res.nodes) {
            const base = n.label.split('/').filter(Boolean).pop() || n.label;
            const arr = byBase.get(base) ?? [];
            arr.push(n);
            byBase.set(base, arr);
          }
          const genericBases = new Set(['src', 'lib', 'app', 'main']);
          for (const [base, group] of byBase) {
            if (group.length === 1 && !genericBases.has(base)) {
              const only = group[0];
              moduleLabels.set(only.id, only.label.split('/').filter(Boolean).pop() || only.label);
            } else if (group.length === 1) {
              const parts = group[0].label.split('/').filter(Boolean);
              moduleLabels.set(group[0].id, parts.length >= 2 ? parts.slice(-2).join('/') : group[0].label);
            } else {
              for (const n of group) {
                const parts = n.label.split('/').filter(Boolean);
                moduleLabels.set(n.id, parts.length >= 2 ? parts.slice(-2).join('/') : n.label);
              }
            }
          }
        }

        const nodesMap = new Map<string, PositionedCanvasNode>();
        const positions = new Map<string, Point2D>();
        for (const n of res.nodes) {
          const label = level === 'module' ? (moduleLabels.get(n.id) ?? n.label) : n.label;
          nodesMap.set(n.id, {
            id: n.id,
            label,
            fullLabel: n.label,
            kind: n.kind,
            symbolCount: n.symbolCount,
            inWeight: n.inWeight,
            outWeight: n.outWeight,
            file: n.file || undefined,
            line: n.line || undefined,
            partial: n.partial,
            x: n.x,
            y: n.y,
          });
          positions.set(n.id, { x: n.x, y: n.y });
        }
        const edgesMap = new Map<string, GraphEdge>();
        for (const e of res.edges) edgesMap.set(edgeKey(e), { ...e, kind: 'Architecture' });

        positionsRef.current = positions;
        pendingFitRef.current = 'all';
        commitGraph(nodesMap, edgesMap, positions);
        setTruncatedNote(false);

        if (recordTrail) {
          const label =
            level === 'project'
              ? 'Packages'
              : level === 'module'
                ? 'Modules'
                : `Symbols · ${(moduleFilter ?? '').replace(/^mod:/, '').split('/').filter(Boolean).slice(-2).join('/') || 'module'}`;
          pushTrail({ viewMode: 'architecture', archLevel: level, moduleFilter, label });
        }
      } catch (err) {
        toast.error(err instanceof Error ? err.message : 'Could not load architecture map');
      } finally {
        if (seq === reqSeqRef.current) setViewLoading(false);
      }
    },
    [wsId, commitGraph, pushTrail],
  );

  const mapSubgraphNode = useCallback((n: GraphSubgraphResponse['nodes'][number]): Omit<PositionedCanvasNode, 'x' | 'y'> => {
    return {
      id: n.id,
      label: n.name,
      fullLabel: n.signature ? n.signature : n.fqn,
      kind: n.kind,
      inCalls: n.inCalls,
      outCalls: n.outCalls,
      file: n.file || undefined,
      line: n.line || undefined,
      isSeed: n.isSeed,
    };
  }, []);

  const openExplorerSeed = useCallback(
    async (
      seedId: string,
      opts?: {
        direction?: 'both' | 'callers' | 'callees';
        depth?: number;
        mode?: 'symbol' | 'members';
        edgeKindOverride?: string[];
        label?: string;
        recordTrail?: boolean;
      },
    ) => {
      if (!wsId) return;
      const seq = ++reqSeqRef.current;
      setViewLoading(true);
      try {
        const res = await codeGraphApi.subgraph({
          workspaceId: wsId,
          ids: [seedId],
          mode: opts?.mode ?? 'symbol',
          direction: opts?.direction ?? direction,
          depth: opts?.depth ?? (opts?.mode === 'members' ? 1 : depth),
          edgeKinds: opts?.edgeKindOverride ?? activeEdgeKinds(),
          maxNodes,
          perNodeLimit: 60,
          scope: 'explorer',
        });
        if (seq !== reqSeqRef.current) return;

        const posMap = computeIncrementalPositions(res.nodes, res.edges, new Map(), [seedId]);
        const nodesMap = new Map<string, PositionedCanvasNode>();
        for (const n of res.nodes) {
          const base = mapSubgraphNode(n);
          const p = posMap.get(n.id) ?? { x: 0, y: 0 };
          nodesMap.set(n.id, { ...base, x: p.x, y: p.y });
        }
        const positions = new Map<string, Point2D>();
        for (const n of nodesMap.values()) positions.set(n.id, { x: n.x, y: n.y });
        positionsRef.current = positions;
        currentScopeRef.current = 'explorer';
        pendingFitRef.current = 'all';

        const edgesMap = new Map<string, GraphEdge>();
        for (const e of res.edges) {
          if (nodesMap.has(e.src) && nodesMap.has(e.dst)) edgesMap.set(edgeKey(e), e);
        }
        commitGraph(nodesMap, edgesMap, positions);
        setViewMode('explorer');
        setSelectedSymbolId(seedId);
        setSelectedArchNode(null);
        setTruncatedNote(res.truncated || res.truncatedIds.length > 0);

        if (opts?.recordTrail !== false) {
          pushTrail({
            viewMode: 'explorer',
            seedId,
            label: opts?.label ?? res.nodes.find((n) => n.id === seedId)?.name ?? seedId.slice(0, 24),
          });
        }
      } catch (err) {
        toast.error(err instanceof Error ? err.message : 'Could not load symbol subgraph');
      } finally {
        if (seq === reqSeqRef.current) setViewLoading(false);
      }
    },
    [wsId, direction, depth, activeEdgeKinds, maxNodes, mapSubgraphNode, commitGraph, pushTrail],
  );

  const mergeSubgraph = useCallback(
    async (
      ids: string[],
      opts: { mode?: 'symbol' | 'members'; direction?: 'both' | 'callers' | 'callees' } = {},
    ) => {
      if (!wsId || ids.length === 0) return;
      setViewLoading(true);
      try {
        const prev = graphRef.current;
        const excludeIds = Array.from(prev.nodes.keys());
        const res = await codeGraphApi.subgraph({
          workspaceId: wsId,
          ids,
          mode: opts.mode ?? 'symbol',
          direction: opts.direction ?? direction,
          depth: 1,
          edgeKinds: activeEdgeKinds(),
          maxNodes: Math.min(300, maxNodes),
          perNodeLimit: 60,
          excludeIds,
          scope: 'explorer',
        });

        const current = graphRef.current;
        const nodesMap = new Map(current.nodes);
        const missing = new Set(res.missingIds);
        for (const m of missing) nodesMap.delete(m);

        const anchorSet = new Set(ids);
        for (const n of res.nodes) {
          if (nodesMap.has(n.id)) continue;
          nodesMap.set(n.id, { ...mapSubgraphNode(n), x: 0, y: 0 });
        }

        const positions = new Map(positionsRef.current);
        for (const m of missing) positions.delete(m);
        const newNodes = res.nodes
          .filter((n) => nodesMap.has(n.id) && !positions.has(n.id))
          .map((n) => ({ ...mapSubgraphNode(n), x: 0, y: 0 }));
        const focusCandidates = res.nodes.filter((n) => n.isSeed || anchorSet.has(n.id)).map((n) => n.id);
        const anchorIds = focusCandidates.length > 0 ? focusCandidates : ids;
        const computed = computeIncrementalPositions(newNodes, res.edges, positions, anchorIds);
        for (const [nid, p] of computed) {
          positions.set(nid, p);
          const existing = nodesMap.get(nid);
          if (existing) nodesMap.set(nid, { ...existing, x: p.x, y: p.y });
        }
        // Keep original positions of existing nodes
        for (const [existingId, node] of nodesMap) {
          const prevPos = positions.get(existingId);
          if (prevPos) nodesMap.set(existingId, { ...node, x: prevPos.x, y: prevPos.y });
        }

        const edgesMap = new Map(current.edges);
        for (const key of Array.from(edgesMap.keys())) {
          const e = edgesMap.get(key)!;
          if (missing.has(e.src) || missing.has(e.dst)) edgesMap.delete(key);
        }
        for (const e of res.edges) {
          if (nodesMap.has(e.src) && nodesMap.has(e.dst)) edgesMap.set(edgeKey(e), e);
        }

        positionsRef.current = positions;
        commitGraph(nodesMap, edgesMap, positions);
        if (viewMode !== 'explorer') setViewMode('explorer');
        setSelectedSymbolId(ids[0]);
        setSelectedArchNode(null);
        if (res.truncated || res.truncatedIds.length > 0) setTruncatedNote(true);

        const focusIds = [...new Set([...ids, ...newNodes.map((n) => n.id)])];
        pendingFitRef.current = focusIds.length > 0 ? focusIds : 'all';
        engineRef.current?.fitToNodes(focusIds);
      } catch (err) {
        toast.error(err instanceof Error ? err.message : 'Could not expand graph');
      } finally {
        setViewLoading(false);
      }
    },
    [wsId, direction, activeEdgeKinds, maxNodes, mapSubgraphNode, commitGraph, viewMode],
  );

  refreshCurrentViewRef.current = () => {
    if (viewMode === 'architecture') {
      void loadArchitecture(archLevel, archModuleFilter, false);
    } else if (selectedSymbolId && graphRef.current.nodes.size === 0) {
      void openExplorerSeed(selectedSymbolId, { recordTrail: false });
    }
  };

  // Auto-load initial view and auto-index once per workspace when unindexed.
  useEffect(() => {
    if (!wsId || !status) return;
    if (!status.workerAvailable) return;
    if (
      status.status === 'missing' &&
      status.workerAvailable &&
      !status.running &&
      autoIndexOnOpen &&
      autoStartedRef.current !== wsId
    ) {
      autoStartedRef.current = wsId;
      void runIndex('incremental', true);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [wsId, status?.status, status?.workerAvailable]);

  // Initial architecture load when index becomes ready and canvas empty on architecture view
  useEffect(() => {
    if (!wsId || !status?.hasIndex || status.running) return;
    if (viewMode === 'architecture' && graphRef.current.nodes.size === 0) {
      void loadArchitecture(archLevel, archModuleFilter, false);
      setTrail([{ viewMode: 'architecture', archLevel, moduleFilter: archModuleFilter, label: archLevel === 'project' ? 'Packages' : archLevel === 'module' ? 'Modules' : 'Symbols' }]);
      setTrailIndex(0);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [wsId, status?.hasIndex, status?.running, viewMode]);

  useEffect(() => {
    const running = Boolean(status?.running);
    if (wasRunningRef.current && !running) {
      void statusQuery.refetch();
      queryClient.invalidateQueries({ queryKey: ['codegraph-search'] });
      queryClient.invalidateQueries({ queryKey: ['codegraph-routes'] });
      queryClient.invalidateQueries({ queryKey: ['codegraph-symbol'] });
      queryClient.invalidateQueries({ queryKey: ['codegraph-source'] });
      if (status?.status === 'ready') {
        toast.success('Code graph index updated');
        refreshCurrentViewRef.current();
      } else if (status?.status === 'error') {
        toast.error(status.error ?? 'Indexing failed — check worker log');
        setDrawerOpen(true);
      }
    }
    wasRunningRef.current = running;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [status?.running]);

  // Fit after graph data reaches child engine
  const nodeList = useMemo(() => [...graph.nodes.values()], [graph]);
  const allEdgeList = useMemo(() => [...graph.edges.values()], [graph]);
  const edgeList = useMemo(
    () =>
      viewMode === 'architecture' && minEdgeWeight > 1
        ? allEdgeList.filter((e) => (e.weight ?? 1) >= minEdgeWeight)
        : allEdgeList,
    [allEdgeList, viewMode, minEdgeWeight],
  );

  const activeSelectedId = viewMode === 'architecture' ? selectedArchNode?.id ?? null : selectedSymbolId;
  const selectedConnectionCounts = useMemo(() => {
    if (!activeSelectedId) return { incoming: 0, outgoing: 0 };
    let incoming = 0;
    let outgoing = 0;
    for (const edge of edgeList) {
      if (edge.src === activeSelectedId) outgoing++;
      if (edge.dst === activeSelectedId) incoming++;
    }
    return { incoming, outgoing };
  }, [activeSelectedId, edgeList]);

  useEffect(() => {
    if (!pendingFitRef.current) return;
    const target = pendingFitRef.current;
    pendingFitRef.current = null;
    engineRef.current?.fitToNodes(target === 'all' ? undefined : target);
  }, [nodeList]);

  const hasIndex = Boolean(status?.hasIndex);

  const searchItemsQuery = useQuery({
    queryKey: ['codegraph-search', wsId, debouncedQuery, kindFilter],
    queryFn: () => codeGraphApi.search({ workspaceId: wsId, q: debouncedQuery, kinds: kindFilter || undefined, limit: 45 }),
    enabled: Boolean(wsId && hasIndex && leftTab === 'symbols'),
  });

  const routesQuery = useQuery({
    queryKey: ['codegraph-routes', wsId, debouncedRouteFilter],
    queryFn: () => codeGraphApi.routes({ workspaceId: wsId, q: debouncedRouteFilter, limit: 350 }),
    enabled: Boolean(wsId && hasIndex && leftTab === 'routes'),
  });

  async function runIndex(mode: 'incremental' | 'full', restore: boolean) {
    if (!wsId || indexBusy) return;
    setIndexBusy(true);
    try {
      await codeGraphApi.index({ workspaceId: wsId, mode, restore });
      await queryClient.invalidateQueries({ queryKey: ['codegraph-status', wsId] });
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not start indexing');
      setDrawerOpen(true);
    } finally {
      setIndexBusy(false);
    }
  }

  async function cancelIndex() {
    if (!wsId) return;
    try {
      await codeGraphApi.cancel({ workspaceId: wsId });
      await queryClient.invalidateQueries({ queryKey: ['codegraph-status', wsId] });
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not cancel indexing');
    }
  }

  const handleNodeMove = useCallback(
    (id: string, x: number, y: number) => {
      const cur = graphRef.current;
      const node = cur.nodes.get(id);
      if (!node) return;
      const nextNodes = new Map(cur.nodes);
      nextNodes.set(id, { ...node, x, y });
      positionsRef.current.set(id, { x, y });
      commitGraph(nextNodes, cur.edges, positionsRef.current);

      const scope = currentScopeRef.current;
      setTimeout(() => {
        const p = positionsRef.current.get(id);
        if (p) void codeGraphApi.savePositions(wsId, scope, [{ id, x: p.x, y: p.y }]).catch(() => {});
      }, 200);
    },
    [wsId, commitGraph],
  );

  const handleDoubleClick = useCallback(
    (id: string) => {
      if (viewMode === 'architecture') {
        const archNode = archNodesRef.current.get(id);
        if (!archNode) return;
        if (archLevel === 'project') {
          void loadArchitecture('module', id, true);
        } else if (archLevel === 'module') {
          void loadArchitecture('types', id, true);
        } else {
          void openExplorerSeed(id, { direction: 'both', depth: 1, label: archNode.label });
        }
        return;
      }
      const node = graphRef.current.nodes.get(id);
      if (!node) return;
      if (['class', 'record', 'interface', 'struct', 'trait', 'enum'].includes(node.kind)) {
        void mergeSubgraph([id], { mode: 'members' });
      } else {
        void mergeSubgraph([id], { direction: direction === 'both' ? 'both' : direction });
      }
    },
    [viewMode, archLevel, loadArchitecture, openExplorerSeed, mergeSubgraph, direction],
  );

  const handleSelect = useCallback(
    (id: string | null) => {
      if (viewMode === 'architecture') {
        setSelectedArchNode(id ? archNodesRef.current.get(id) ?? null : null);
      } else {
        setSelectedSymbolId(id);
        setSelectedArchNode(null);
      }
    },
    [viewMode],
  );

  const resetLayout = async () => {
    if (!wsId) return;
    try {
      await codeGraphApi.resetPositions(wsId, currentScopeRef.current);
      refreshCurrentViewRef.current();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Could not reset layout');
    }
  };

  const goBack = () => {
    if (trailIndex <= 0) return;
    const prevIndex = trailIndex - 1;
    const item = trail[prevIndex];
    setTrailIndex(prevIndex);
    if (item.viewMode === 'architecture' && item.archLevel) {
      void loadArchitecture(item.archLevel, item.moduleFilter ?? null, false);
    } else if (item.viewMode === 'explorer' && item.seedId) {
      void openExplorerSeed(item.seedId, { recordTrail: false });
    }
  };

  const statusBadge = useMemo(() => {
    if (!status) return { text: 'Loading…', cls: 'bg-secondary text-muted-foreground' };
    if (status.status === 'building') return { text: 'Indexing…', cls: 'text-blue-600 bg-blue-500/10' };
    if (status.status === 'provisioning') return { text: 'Setting up CodeGraph…', cls: 'text-blue-600 bg-blue-500/10' };
    if (status.status === 'disabled') return { text: 'Disabled in Settings', cls: 'text-amber-700 bg-amber-500/10' };
    if (status.status === 'ready') {
      return status.partialProjects.length > 0
        ? { text: 'Indexed · parse notes', cls: 'text-amber-700 bg-amber-500/10' }
        : { text: 'Indexed', cls: 'text-emerald-700 bg-emerald-500/10' };
    }
    if (status.status === 'error') return { text: 'Error', cls: 'text-rose-700 bg-rose-500/10' };
    return { text: status.status === 'interrupted' ? 'Interrupted' : 'Not indexed', cls: 'bg-secondary text-muted-foreground' };
  }, [status]);

  const percent =
    status && status.total && status.total > 0
      ? Math.min(100, Math.round(((status.done ?? 0) / status.total) * 100))
      : null;

  const toggleEdgeKind = (k: string) => {
    setEdgeKindsOn((prev) => {
      const next = new Set(prev);
      if (next.has(k)) next.delete(k);
      else next.add(k);
      return next.size > 0 ? next : prev;
    });
  };

  return (
    <div className="flex h-full min-h-0 flex-col bg-background text-foreground">
      {/* Top bar */}
      <header className="flex flex-wrap items-center gap-2 border-b border-border px-3 py-2">
        <div className="flex items-center gap-2 pr-1">
          <span className="flex h-7 w-7 items-center justify-center rounded-md border border-border bg-secondary/60">
            <Waypoints className="h-4 w-4 text-foreground" />
          </span>
          <h1 className="text-sm font-semibold tracking-tight">Code graph</h1>
        </div>

        <select
          value={wsId}
          onChange={(e) => handleWorkspaceChange(e.target.value)}
          className="h-8 max-w-[220px] rounded-md border border-input bg-background px-2 text-xs text-foreground outline-none focus-visible:ring-2 focus-visible:ring-ring"
          aria-label="Workspace"
        >
          {workspaces.map((w) => (
            <option key={w.id} value={w.id}>
              {w.name}
            </option>
          ))}
        </select>

        <div className="flex items-center rounded-md bg-secondary p-0.5">
          <button
            type="button"
            onClick={() => void loadArchitecture('project', null, true)}
            className={cn('rounded px-2.5 py-1 text-xs font-medium transition-colors', viewMode === 'architecture' ? 'bg-background text-foreground shadow-sm' : 'text-muted-foreground hover:text-foreground')}
          >
            Architecture
          </button>
          <button
            type="button"
            onClick={() => {
              setViewMode('explorer');
              setSelectedArchNode(null);
              if (graphRef.current.nodes.size === 0 && hasIndex) {
                setLeftOpen(true);
                setLeftTab('symbols');
              }
            }}
            className={cn('rounded px-2.5 py-1 text-xs font-medium transition-colors', viewMode === 'explorer' ? 'bg-background text-foreground shadow-sm' : 'text-muted-foreground hover:text-foreground')}
          >
            Explorer
          </button>
        </div>

        <div className="flex items-center rounded-md bg-secondary p-0.5" aria-label="Graph rendering mode">
          <button
            type="button"
            onClick={() => setRenderMode('3d')}
            className={cn('flex items-center gap-1 rounded px-2.5 py-1 text-xs font-medium transition-colors', renderMode === '3d' ? 'bg-background text-foreground shadow-sm' : 'text-muted-foreground hover:text-foreground')}
            aria-pressed={renderMode === '3d'}
          >
            <Box className="h-3.5 w-3.5" />
            3D
          </button>
          <button
            type="button"
            onClick={() => setRenderMode('2d')}
            className={cn('flex items-center gap-1 rounded px-2.5 py-1 text-xs font-medium transition-colors', renderMode === '2d' ? 'bg-background text-foreground shadow-sm' : 'text-muted-foreground hover:text-foreground')}
            aria-pressed={renderMode === '2d'}
          >
            <MapIcon className="h-3.5 w-3.5" />
            2D
          </button>
        </div>

        {viewMode === 'architecture' && (
          <div className="flex items-center rounded-md border border-border p-0.5 text-xs">
            {(['project', 'module'] as ArchLevel[]).map((lv) => (
              <button
                key={lv}
                type="button"
                onClick={() => void loadArchitecture(lv, null, true)}
                className={cn('rounded px-2 py-0.5 font-medium', archLevel === lv ? 'bg-secondary text-foreground' : 'text-muted-foreground hover:text-foreground')}
              >
                {lv === 'project' ? 'Packages' : 'Modules'}
              </button>
            ))}
            {archLevel === 'types' && (
              <span className="px-2 py-0.5 text-muted-foreground">Symbols in {(archModuleFilter ?? '').replace(/^mod:/, '').split('/').filter(Boolean).slice(-2).join('/') || 'module'}</span>
            )}
          </div>
        )}

        <div className="ml-auto flex flex-wrap items-center gap-1.5">
          {status?.headChanged && (
            <span className="hidden items-center gap-1 rounded-md border px-2 py-1 text-[11px] sm:inline-flex" style={{ background: 'var(--warning-soft)', borderColor: 'var(--warning-border)', color: 'var(--warning-text)' }}>
              HEAD moved — update index
            </span>
          )}

          <button
            type="button"
            onClick={() => setDrawerOpen((v) => !v)}
            className={cn('inline-flex h-7 items-center gap-1.5 rounded-md px-2 text-[11px] font-medium transition-colors', statusBadge.cls)}
            title="Toggle index status, logs and project diagnostics"
          >
            {status?.running && <Loader2 className="h-3 w-3 animate-spin" />}
            {statusBadge.text}
            {status?.hasIndex && !status.running && (
              <span className="tabular-nums opacity-80">· {status.counts.symbols.toLocaleString()} symbols</span>
            )}
          </button>

          {status?.running ? (
            <Button size="sm" variant="outline" className="h-8 gap-1 text-xs" onClick={() => void cancelIndex()}>
              <Square className="h-3 w-3" />
              Stop
            </Button>
          ) : (
            <>
              <Button
                size="sm"
                variant="default"
                className="h-8 gap-1.5 text-xs"
                disabled={!status?.workerAvailable || indexBusy}
                onClick={() => void runIndex('incremental', hasIndex ? false : true)}
                title={hasIndex ? 'Incremental update: sync changed files' : 'Build a local multi-language index (CodeGraph tree-sitter, auto-installed on first use)'}
              >
                <RefreshCw className={cn('h-3.5 w-3.5', indexBusy && 'animate-spin')} />
                {hasIndex ? 'Update index' : 'Build index'}
              </Button>
              {hasIndex && (
                <Button
                  size="sm"
                  variant="outline"
                  className="h-8 px-2 text-xs"
                  disabled={!status?.workerAvailable || indexBusy}
                  onClick={() => void runIndex('full', true)}
                  title="Full rebuild of the local multi-language index"
                >
                  Rebuild
                </Button>
              )}
            </>
          )}
        </div>
      </header>

      {/* Context strip */}
      <div className="flex min-h-9 flex-wrap items-center gap-2 border-b border-border bg-secondary/30 px-3 py-1 text-[11px]">
        <button
          type="button"
          onClick={goBack}
          disabled={trailIndex <= 0}
          className="inline-flex h-6 items-center gap-0.5 rounded px-1.5 font-medium text-muted-foreground hover:bg-accent hover:text-foreground disabled:opacity-40"
          title="Back"
        >
          <ChevronLeft className="h-3.5 w-3.5" />
          Back
        </button>
        <div className="flex min-w-0 items-center gap-1.5 truncate text-muted-foreground">
          {trail.length === 0 ? (
            <span>Build the graph to explore module dependencies and call flow.</span>
          ) : (
            trail.slice(Math.max(0, trailIndex - 2), trailIndex + 1).map((t, i) => {
              const isLast = i === Math.min(trail.length, 3) - 1 || trail[trailIndex] === t;
              return (
                <span key={`${t.label}-${i}`} className={cn('truncate', isLast && 'font-medium text-foreground')}>
                  {i > 0 && <span className="mr-1.5 text-muted-foreground">/</span>}
                  {t.label}
                </span>
              );
            })
          )}
        </div>

        {viewMode === 'explorer' && (
          <div className="ml-auto flex flex-wrap items-center gap-1.5">
            <select
              value={direction}
              onChange={(e) => setDirection(e.target.value as 'both' | 'callers' | 'callees')}
              className="h-6 rounded border border-input bg-background px-1.5 text-[11px]"
              title="Direction for new searches and expansions"
            >
              <option value="both">Callers &amp; callees</option>
              <option value="callers">Callers</option>
              <option value="callees">Callees</option>
            </select>
            <select
              value={depth}
              onChange={(e) => setDepth(Number(e.target.value))}
              className="h-6 rounded border border-input bg-background px-1.5 text-[11px] tabular-nums"
              title="Depth for fresh searches"
            >
              <option value={1}>Depth 1</option>
              <option value={2}>Depth 2</option>
              <option value={3}>Depth 3</option>
            </select>
            {EXPLORER_KIND_CHIPS.map((k) => {
              const es = EDGE_KINDS[k];
              const on = edgeKindsOn.has(k);
              return (
                <button
                  key={k}
                  type="button"
                  onClick={() => toggleEdgeKind(k)}
                  title={es.hint}
                  className={cn(
                    'inline-flex h-6 items-center gap-1 rounded-md border px-1.5 text-[10.5px] font-medium transition-colors',
                    on ? 'border-border bg-background text-foreground' : 'border-transparent text-muted-foreground/60 hover:text-foreground',
                  )}
                >
                  <span className="h-2 w-2 rounded-full" style={{ backgroundColor: on ? es.hex : 'currentColor', opacity: on ? 1 : 0.4 }} />
                  {es.label}
                </button>
              );
            })}
            <select
              value={maxNodes}
              onChange={(e) => setMaxNodes(Number(e.target.value))}
              className="h-6 rounded border border-input bg-background px-1 text-[11px] tabular-nums"
              title="Maximum new nodes per query"
            >
              <option value={200}>≤200 nodes</option>
              <option value={300}>≤300 nodes</option>
              <option value={600}>≤600 nodes</option>
              <option value={1000}>≤1000 nodes</option>
            </select>
          </div>
        )}

        {viewMode === 'architecture' && (
          <div className="ml-auto flex items-center gap-2 text-[11px] text-muted-foreground">
            <label className="flex items-center gap-1.5">
              Min edge weight
              <select
                value={minEdgeWeight}
                onChange={(e) => setMinEdgeWeight(Number(e.target.value))}
                className="h-6 rounded border border-input bg-background px-1.5 text-[11px] tabular-nums text-foreground"
              >
                <option value={1}>1+</option>
                <option value={3}>3+</option>
                <option value={10}>10+</option>
                <option value={25}>25+</option>
              </select>
            </label>
          </div>
        )}
      </div>

      {/* Main workspace */}
      <div className="flex min-h-0 flex-1">
        {/* Left search / routes */}
        {leftOpen ? (
          <aside className="hidden w-[276px] shrink-0 flex-col border-r border-border bg-surface-sidebar md:flex">
            <div className="flex items-center justify-between border-b border-border px-2 py-1.5">
              <div className="flex gap-1">
                <button
                  type="button"
                  onClick={() => setLeftTab('symbols')}
                  className={cn('rounded px-2 py-1 text-[11px] font-medium', leftTab === 'symbols' ? 'bg-secondary text-foreground' : 'text-muted-foreground hover:text-foreground')}
                >
                  Symbols
                </button>
                <button
                  type="button"
                  onClick={() => setLeftTab('routes')}
                  className={cn('rounded px-2 py-1 text-[11px] font-medium', leftTab === 'routes' ? 'bg-secondary text-foreground' : 'text-muted-foreground hover:text-foreground')}
                >
                  Routes {hasIndex ? <span className="tabular-nums text-muted-foreground">({status?.counts.routes ?? 0})</span> : null}
                </button>
              </div>
              <button
                type="button"
                onClick={() => setLeftOpen(false)}
                className="rounded p-1 text-muted-foreground hover:bg-accent hover:text-foreground"
                title="Collapse sidebar"
                aria-label="Collapse sidebar"
              >
                <ChevronLeft className="h-3.5 w-3.5" />
              </button>
            </div>

            {leftTab === 'symbols' ? (
              <>
                <div className="space-y-1.5 border-b border-border p-2.5">
                  <div className="relative">
                    <Search className="pointer-events-none absolute left-2 top-2 h-3.5 w-3.5 text-muted-foreground" />
                    <Input
                      value={searchQuery}
                      onChange={(e) => setSearchQuery(e.target.value)}
                      placeholder="Search functions, classes…"
                      className="h-8 pl-7 text-xs"
                      disabled={!hasIndex}
                    />
                  </div>
                  <select
                    value={kindFilter}
                    onChange={(e) => setKindFilter(e.target.value)}
                    className="h-7 w-full rounded-md border border-input bg-background px-2 text-[11px] text-foreground"
                    disabled={!hasIndex}
                  >
                    <option value="">All kinds</option>
                    <option value="function,method">Functions &amp; methods</option>
                    <option value="class,struct,trait,enum,type_alias">Types</option>
                    <option value="class">Classes</option>
                    <option value="interface">Interfaces</option>
                    <option value="component">Components</option>
                    <option value="property,field">Properties &amp; fields</option>
                    <option value="route">Routes</option>
                  </select>
                </div>
                <div className="min-h-0 flex-1 overflow-y-auto p-1.5">
                  {!hasIndex ? (
                    <p className="px-2 py-3 text-xs leading-relaxed text-muted-foreground">Build the index to search symbols across TypeScript, Python, PHP, C#, Go, Rust and more.</p>
                  ) : searchItemsQuery.isLoading ? (
                    <div className="space-y-1.5 p-1.5">
                      {Array.from({ length: 8 }).map((_, i) => (
                        <div key={i} className="h-9 animate-pulse rounded bg-muted/70" />
                      ))}
                    </div>
                  ) : (
                    <>
                      {debouncedQuery.length === 0 && (
                        <p className="px-2 pb-1.5 pt-1 text-[10.5px] text-muted-foreground">Top connected symbols — click to open in Explorer.</p>
                      )}
                      {(searchItemsQuery.data?.items ?? []).map((item) => (
                        <div
                          key={item.id}
                          className={cn(
                            'group flex items-start gap-2 rounded-md px-2 py-1.5 transition-colors hover:bg-accent',
                            selectedSymbolId === item.id && 'bg-accent',
                          )}
                        >
                          <button
                            type="button"
                            onClick={() => void openExplorerSeed(item.id, { label: item.name })}
                            className="min-w-0 flex-1 text-left"
                          >
                            <span className="flex items-center gap-1.5">
                              <span className="h-2 w-2 shrink-0 rounded-full" style={{ backgroundColor: kindStyle(item.kind).hex }} />
                              <span className="truncate font-mono text-xs font-medium text-foreground">{item.name}</span>
                            </span>
                            <span className="mt-0.5 block truncate font-mono text-[10px] text-muted-foreground" title={item.fqn}>
                              {item.fqn}
                            </span>
                            <span className="block truncate text-[10px] text-muted-foreground">
                              {item.project} · {item.file.split('/').pop()}:{item.line}
                            </span>
                            <span className="mt-0.5 flex gap-2.5 text-[10px] text-muted-foreground tabular-nums">
                              <span>{item.inCalls} callers</span>
                              <span>{item.outCalls} callees</span>
                            </span>
                          </button>
                          <button
                            type="button"
                            onClick={() => {
                              if (viewMode !== 'explorer' || graphRef.current.nodes.size === 0) {
                                void openExplorerSeed(item.id, { label: item.name });
                              } else {
                                void mergeSubgraph([item.id], {});
                              }
                            }}
                            className="mt-0.5 rounded p-1 text-muted-foreground opacity-0 transition-opacity hover:bg-secondary hover:text-foreground group-hover:opacity-100"
                            title="Add to current canvas"
                            aria-label={`Add ${item.name} to canvas`}
                          >
                            <Plus className="h-3 w-3" />
                          </button>
                        </div>
                      ))}
                      {searchItemsQuery.data?.items.length === 0 && (
                        <p className="px-2 py-4 text-xs text-muted-foreground">No symbols match “{debouncedQuery}”.</p>
                      )}
                    </>
                  )}
                </div>
              </>
            ) : (
              <>
                <div className="border-b border-border p-2.5">
                  <Input
                    value={routeFilter}
                    onChange={(e) => setRouteFilter(e.target.value)}
                    placeholder="Filter route or handler…"
                    className="h-8 text-xs"
                    disabled={!hasIndex}
                  />
                  <p className="mt-1.5 text-[10.5px] leading-snug text-muted-foreground">
                    Click a route to trace 3 hops of callees from its handler.
                  </p>
                </div>
                <div className="min-h-0 flex-1 overflow-y-auto p-1.5">
                  {(routesQuery.data?.items ?? []).map((r) => (
                    <button
                      key={`${r.method}:${r.pattern}:${r.line}`}
                      type="button"
                      onClick={() =>
                        void openExplorerSeed(r.symbolId, {
                          direction: r.kind === 'route' ? 'both' : 'callees',
                          depth: 3,
                          edgeKindOverride: ['Call', 'Instantiate', 'References'],
                          label: `${r.method} ${r.pattern}`,
                        })
                      }
                      className="block w-full rounded-md px-2 py-1.5 text-left hover:bg-accent"
                    >
                      <span className="flex items-center gap-1.5">
                        <span
                          className={cn(
                            'rounded px-1 py-0.5 font-mono text-[9.5px] font-semibold',
                            r.method === 'GET' && 'bg-emerald-500/12 text-emerald-700',
                            r.method === 'POST' && 'bg-blue-500/12 text-blue-700',
                            r.method === 'PUT' && 'bg-amber-500/15 text-amber-700',
                            r.method === 'DELETE' && 'bg-rose-500/12 text-rose-700',
                            r.method !== 'GET' && r.method !== 'POST' && r.method !== 'PUT' && r.method !== 'DELETE' && 'bg-violet-500/12 text-violet-700',
                          )}
                        >
                          {r.method}
                        </span>
                        <span className="truncate font-mono text-[11px] font-medium text-foreground">{r.pattern}</span>
                      </span>
                      <span className="mt-0.5 block truncate font-mono text-[10px] text-muted-foreground">{r.symbolName}</span>
                    </button>
                  ))}
                  {routesQuery.data?.items.length === 0 && (
                    <p className="px-2 py-4 text-xs text-muted-foreground">No routes match.</p>
                  )}
                </div>
              </>
            )}
          </aside>
        ) : (
          <button
            type="button"
            onClick={() => setLeftOpen(true)}
            className="hidden w-8 shrink-0 flex-col items-center gap-2 border-r border-border bg-surface-sidebar py-2 text-muted-foreground hover:bg-accent hover:text-foreground md:flex"
            title="Open symbol & route search"
          >
            <Search className="h-3.5 w-3.5" />
            <span className="text-[10px] [writing-mode:vertical-rl]">Search</span>
          </button>
        )}

        {/* Canvas */}
        <div className="relative min-h-0 min-w-0 flex-1">
          {renderMode === '3d' ? (
            <Graph3DCanvas
              nodes={nodeList}
              edges={edgeList}
              selectedId={activeSelectedId}
              dark={dark}
              autoRotate={autoRotate}
              isolate={isolateConnections}
              reducedMotion={reducedMotion}
              engineRef={engineRef}
              onSelect={handleSelect}
              onDoubleClick={handleDoubleClick}
            />
          ) : (
            <WebGLGraphCanvas
              nodes={nodeList}
              edges={edgeList}
              selectedId={activeSelectedId}
              dark={dark}
              engineRef={engineRef}
              onSelect={handleSelect}
              onDoubleClick={handleDoubleClick}
              onNodeMove={handleNodeMove}
            />
          )}

          <GraphCommandSearch
            workspaceId={wsId}
            hasIndex={hasIndex}
            onOpen={(item) => void openExplorerSeed(item.id, { label: item.name })}
            onAdd={(item) => {
              if (viewMode !== 'explorer' || graphRef.current.nodes.size === 0) {
                void openExplorerSeed(item.id, { label: item.name });
              } else {
                void mergeSubgraph([item.id], {});
              }
            }}
          />

          {renderMode === '3d' && nodeList.length > 0 && !activeSelectedId && (
            <div className="pointer-events-none absolute left-3 top-3 z-10 hidden items-center gap-2 rounded-lg border px-2.5 py-1.5 text-[10px] font-medium shadow-sm lg:flex"
              style={{ background: dark ? 'rgba(9,14,25,0.88)' : 'rgba(255,255,255,0.9)', borderColor: dark ? '#26334a' : '#cbd8e4', color: dark ? '#c7d5e8' : '#34495e' }}
            >
              <Box className="h-3.5 w-3.5" />
              Spatial view
              <span className="h-1 w-1 rounded-full bg-emerald-400" />
              Live
            </div>
          )}

          {/* Legend */}
          {legendOpen ? (
            <div
              className="pointer-events-auto absolute bottom-[128px] right-3 z-10 hidden w-48 rounded-lg border p-2.5 text-[10.5px] shadow-sm md:block"
              style={{ background: 'var(--card)', borderColor: 'var(--border)' }}
            >
              <div className="mb-1.5 flex items-center justify-between">
                <span className="font-semibold text-foreground">Legend</span>
                <button type="button" onClick={() => setLegendOpen(false)} className="rounded p-0.5 text-muted-foreground hover:text-foreground" aria-label="Hide legend">
                  <X className="h-3 w-3" />
                </button>
              </div>
              <div className="grid grid-cols-2 gap-x-2 gap-y-1">
                {(viewMode === 'architecture'
                  ? archLevel === 'project'
                    ? ['project']
                    : archLevel === 'module'
                      ? ['module']
                      : ['class', 'interface', 'function', 'method', 'enum']
                  : ['function', 'method', 'class', 'interface', 'component', 'route']
                ).map((k) => (
                  <span key={k} className="flex items-center gap-1.5 text-muted-foreground">
                    <span className="h-2 w-2 rounded-full" style={{ backgroundColor: NODE_KINDS[k].hex }} />
                    {NODE_KINDS[k].label}
                  </span>
                ))}
              </div>
              <p className="mt-2 border-t border-border pt-1.5 leading-relaxed text-muted-foreground">
                {renderMode === '3d'
                  ? 'Drag to orbit. Scroll to zoom. Click a node to light its connections; double-click to expand. Keyboard: arrows select, Enter expands, F fits. Packets follow dependency direction.'
                  : 'Double-click: drill in or expand neighbors. Drag node to move. Arrows point caller → callee. Include References for route handlers.'}
              </p>
            </div>
          ) : (
            <button
              type="button"
              onClick={() => setLegendOpen(true)}
              className="absolute bottom-[128px] right-3 z-10 rounded-md border px-2 py-1 text-[10.5px] shadow-sm"
              style={{ background: 'var(--card)', borderColor: 'var(--border)', color: 'var(--muted-foreground)' }}
            >
              Legend
            </button>
          )}

          {/* Canvas view controls */}
          <div
            className="absolute right-3 top-3 z-10 flex flex-col items-center gap-0.5 rounded-lg border p-1 shadow-sm"
            style={{ background: 'var(--card)', borderColor: 'var(--border)' }}
          >
            <Button size="icon-sm" variant="ghost" title="Fit graph to view (F)" onClick={() => engineRef.current?.fitToNodes()} aria-label="Fit to view">
              <Maximize2 className="h-3.5 w-3.5" />
            </Button>
            <Button size="icon-sm" variant="ghost" title="Zoom in" onClick={() => engineRef.current?.zoomBy(1.25)} aria-label="Zoom in">
              <Plus className="h-3.5 w-3.5" />
            </Button>
            <Button size="icon-sm" variant="ghost" title="Zoom out" onClick={() => engineRef.current?.zoomBy(1 / 1.25)} aria-label="Zoom out">
              <Minus className="h-3.5 w-3.5" />
            </Button>
            {renderMode === '3d' && (
              <Button
                size="icon-sm"
                variant="ghost"
                title={reducedMotion ? 'Auto-rotation is disabled by your reduced motion preference' : autoRotate ? 'Stop auto-rotation' : 'Auto-rotate the 3D graph'}
                disabled={reducedMotion}
                onClick={() => setAutoRotate((value) => !value)}
                aria-label={autoRotate ? 'Stop auto-rotation' : 'Auto-rotate graph'}
                aria-pressed={autoRotate}
                className={cn(autoRotate && 'bg-accent text-foreground')}
              >
                <Orbit className={cn('h-3.5 w-3.5', autoRotate && 'animate-spin [animation-duration:5s]')} />
              </Button>
            )}
            {activeSelectedId && (
              <Button
                size="icon-sm"
                variant="ghost"
                title="Frame selected node and its direct connections"
                onClick={() => engineRef.current?.focusNode?.(activeSelectedId)}
                aria-label="Focus selected connections"
              >
                <Focus className="h-3.5 w-3.5" />
              </Button>
            )}
            <Button
              size="icon-sm"
              variant="ghost"
              title={renderMode === '3d' ? 'Reset camera' : 'Reset layout positions'}
              onClick={() => renderMode === '3d' ? engineRef.current?.resetView?.() : void resetLayout()}
              aria-label={renderMode === '3d' ? 'Reset camera' : 'Reset layout positions'}
            >
              <RotateCw className="h-3.5 w-3.5" />
            </Button>
            {graph.nodes.size > 0 && (
              <Button
                size="sm"
                variant="ghost"
                className="h-7 px-2 text-[11px]"
                title="Clear canvas"
                onClick={() => {
                  resetCanvasState();
                  pendingFitRef.current = null;
                }}
              >
                Clear
              </Button>
            )}
          </div>

          {renderMode === '3d' && activeSelectedId && (
            <div className="absolute bottom-12 left-1/2 z-20 flex max-w-[calc(100%-2rem)] -translate-x-1/2 items-center gap-2 rounded-xl border px-2 py-1.5 shadow-lg"
              style={{ background: 'var(--popover)', borderColor: 'var(--border)', boxShadow: '0 12px 34px rgba(0,0,0,0.2)' }}
            >
              <span className="h-2.5 w-2.5 shrink-0 rounded-full" style={{ backgroundColor: kindStyle(graphRef.current.nodes.get(activeSelectedId)?.kind ?? 'function').hex }} />
              <span className="max-w-40 truncate font-mono text-[11px] font-medium sm:max-w-64">
                {graphRef.current.nodes.get(activeSelectedId)?.label ?? 'Selected symbol'}
              </span>
              <span className="hidden whitespace-nowrap text-[10px] tabular-nums text-muted-foreground sm:inline">
                {selectedConnectionCounts.incoming} in · {selectedConnectionCounts.outgoing} out
              </span>
              <button
                type="button"
                onClick={() => engineRef.current?.focusNode?.(activeSelectedId)}
                className="rounded-md p-1.5 text-muted-foreground hover:bg-accent hover:text-foreground"
                title="Frame this neighborhood"
                aria-label="Frame selected neighborhood"
              >
                <Focus className="h-3.5 w-3.5" />
              </button>
              <button
                type="button"
                onClick={() => setIsolateConnections((value) => !value)}
                className={cn('whitespace-nowrap rounded-md px-2 py-1 text-[10px] font-medium transition-colors', isolateConnections ? 'bg-primary text-primary-foreground' : 'bg-secondary text-foreground hover:bg-accent')}
                aria-pressed={isolateConnections}
              >
                {isolateConnections ? 'Show full graph' : 'Isolate connections'}
              </button>
            </div>
          )}

          {/* Bottom-left stacked notices */}
          <div className="pointer-events-none absolute bottom-3 left-3 z-10 flex max-w-[min(420px,65%)] flex-col items-start gap-1.5">
            {truncatedNote && nodeList.length > 0 && (
              <div
                className="flex items-center gap-1.5 rounded-md border px-2.5 py-1.5 text-[11px] shadow-sm"
                style={{ background: 'var(--warning-soft)', borderColor: 'var(--warning-border)', color: 'var(--warning-text)' }}
              >
                <AlertTriangle className="h-3.5 w-3.5 shrink-0" />
                Some hubs hit the fan-out cap — double-click to expand deeper or narrow edge kinds.
              </div>
            )}
            <div
              className="flex items-center gap-2 rounded-md border px-2.5 py-1 text-[11px] tabular-nums shadow-sm"
              style={{ background: 'var(--card)', borderColor: 'var(--border)' }}
            >
              <span>{nodeList.length} nodes</span>
              <span className="text-muted-foreground/50">·</span>
              <span>{edgeList.length} edges</span>
              {viewLoading && <Loader2 className="h-3 w-3 animate-spin text-muted-foreground" />}
            </div>
          </div>

          {/* Status banners when running or not indexed */}
          {status?.running ? (
            <div
              className="absolute left-1/2 top-[72px] z-20 w-[min(460px,90%)] -translate-x-1/2 rounded-xl border p-3 shadow-md"
              style={{ background: 'var(--card)', borderColor: 'var(--border)' }}
            >
              <div className="flex items-center justify-between text-xs font-medium">
                <span className="flex items-center gap-1.5">
                  <Loader2 className="h-3.5 w-3.5 animate-spin text-blue-500" />
                  {status.phase === 'restore' ? 'Restoring packages' : status.phase === 'load' ? 'Loading solution with MSBuild' : status.phase === 'symbols' ? 'Extracting symbols' : status.phase === 'edges' ? 'Linking edges' : 'Updating code graph'}
                </span>
                <span className="tabular-nums text-muted-foreground">
                  {percent !== null ? `${percent}%` : '…'}
                </span>
              </div>
              <div className="mt-2 h-1.5 w-full overflow-hidden rounded-full bg-muted">
                <div
                  className="h-full rounded-full bg-blue-500 transition-all duration-300"
                  style={{ width: percent !== null ? `${percent}%` : '35%' }}
                />
              </div>
              <div className="mt-1.5 flex items-center justify-between font-mono text-[10.5px] text-muted-foreground">
                <span className="truncate">{status.currentProject || 'Worker starting…'}</span>
                {status.total ? (
                  <span className="tabular-nums">
                    {status.done ?? 0}/{status.total}
                  </span>
                ) : null}
              </div>
              {status.logs.length > 0 && (
                <p className="mt-1 truncate font-mono text-[10px] text-muted-foreground/80">{status.logs[status.logs.length - 1]}</p>
              )}
            </div>
          ) : !hasIndex && status ? (
            <div className="pointer-events-none absolute inset-0 z-10 flex items-center justify-center p-6">
              <div
                className="pointer-events-auto w-full max-w-md rounded-xl border p-5 shadow-md"
                style={{ background: 'var(--card)', borderColor: 'var(--border)' }}
              >
                <div className="flex items-center gap-2.5">
                  <span className="flex h-9 w-9 items-center justify-center rounded-lg bg-secondary">
                    <Waypoints className="h-4.5 w-4.5 text-foreground" />
                  </span>
                  <h2 className="text-base font-semibold text-foreground">Build the code graph for {selectedWorkspace?.name ?? 'this workspace'}</h2>
                </div>
                <p className="mt-2.5 text-xs leading-relaxed text-muted-foreground">
                  CodeGraph indexes TypeScript/JavaScript, Python, PHP, C#, Go, Rust, Java, Ruby, C/C++ and 20+ other languages with tree-sitter — functions, classes, method calls, inheritance, instantiation, imports and HTTP routes — into a local SQLite graph in <code className="font-mono">.codegraph/</code>. The sidecar is MIT-licensed, self-contained, auto-installs on first use with checksum verification, sends no telemetry, and needs no compiler or package restore.
                </p>

                {!status.workerAvailable && (
                  <div className="mt-3 rounded-md border p-2.5 text-xs" style={{ background: 'var(--warning-soft)', borderColor: 'var(--warning-border)', color: 'var(--warning-text)' }}>
                    Code graph is turned off. Enable “Code graph” under Settings → Capabilities &amp; tools.
                  </div>
                )}
                {status.status === 'provisioning' && (
                  <p className="mt-3 text-xs text-muted-foreground">{status.phase}</p>
                )}
                {status.error && (
                  <p className="mt-3 break-words rounded-md border border-rose-500/25 bg-rose-500/5 p-2 text-xs text-rose-700">{status.error}</p>
                )}

                <div className="mt-4 flex items-center justify-between gap-3">
                  <label className="flex items-center gap-1.5 text-[11px] text-muted-foreground">
                    <input type="checkbox" checked={autoIndexOnOpen} onChange={(e) => setAutoIndexOnOpen(e.target.checked)} />
                    Auto-build on open
                  </label>
                  <Button
                    variant="default"
                    size="sm"
                    className="gap-1.5"
                    disabled={!status.workerAvailable || indexBusy}
                    onClick={() => void runIndex('full', true)}
                  >
                    <RefreshCw className="h-3.5 w-3.5" />
                    Build code graph
                  </Button>
                </div>
              </div>
            </div>
          ) : null}

          {/* Partial project completeness warning */}
          {hasIndex && (status?.partialProjects.length ?? 0) > 0 && !status?.running && (
            <button
              type="button"
              onClick={() => setDrawerOpen(true)}
              className="absolute left-1/2 top-[72px] z-10 flex w-fit max-w-[70%] -translate-x-1/2 items-center gap-1.5 rounded-full border px-3 py-1 text-[11px] shadow-sm"
              style={{ background: 'var(--warning-soft)', borderColor: 'var(--warning-border)', color: 'var(--warning-text)' }}
            >
              <AlertTriangle className="h-3 w-3" />
              {status!.partialProjects.length} file(s) with parse notes — inspect details
            </button>
          )}
        </div>

        {/* Inspector (rendered only when a node is selected) */}
        {(selectedSymbolId || selectedArchNode) && (
          <div className="fixed inset-x-0 bottom-0 z-50 h-[62vh] border-t border-border bg-background shadow-2xl md:static md:z-auto md:block md:h-full md:border-t-0 md:shadow-none">
            <NodeInspector
            workspaceId={wsId}
            selectedSymbolId={viewMode === 'explorer' ? selectedSymbolId : null}
            selectedArchNode={viewMode === 'architecture' ? selectedArchNode : null}
            archLevel={archLevel}
            onClose={() => {
              setSelectedSymbolId(null);
              setSelectedArchNode(null);
            }}
            onCenterSymbol={(id) => void openExplorerSeed(id, { label: 'Focus' })}
            onExpandSymbol={(id, dir) => void mergeSubgraph([id], { direction: dir })}
            onExpandMembers={(id) => void mergeSubgraph([id], { mode: 'members' })}
            onTraceFromSymbol={(id) => void openExplorerSeed(id, { direction: 'callees', depth: 3, edgeKindOverride: ['Call', 'Instantiate'], label: 'Trace' })}
            onInspectSymbolId={(id) => {
              if (viewMode !== 'explorer' || !graphRef.current.nodes.has(id)) {
                void openExplorerSeed(id, { label: 'Symbol' });
              } else {
                setSelectedSymbolId(id);
              }
            }}
            onOpenArchModuleTypes={(moduleId) => void loadArchitecture('types', moduleId, true)}
            onOpenTypeInExplorer={(typeId) => void openExplorerSeed(typeId, { direction: 'both', depth: 1, label: 'Type' })}
            onOpenInEditor={(relativeFile) => {
              const wsRoot = selectedWorkspace?.root ?? status?.repoRoot ?? '';
              const repoRoot = status?.repoRoot ?? wsRoot;
              let rel = relativeFile;
              if (wsRoot && repoRoot && wsRoot !== repoRoot) {
                const fullParts = `${repoRoot}/${relativeFile}`.split('/');
                const baseParts = wsRoot.split('/');
                let common = 0;
                while (common < fullParts.length && common < baseParts.length && fullParts[common] === baseParts[common]) common++;
                rel = [...Array(Math.max(0, baseParts.length - common)).fill('..'), ...fullParts.slice(common)].join('/');
              }
              setActiveWorkspaceId(wsId);
              openFileTab(wsId, rel);
              navigate('/code');
            }}
            />
          </div>
        )}
      </div>

      {/* Worker status / logs drawer */}
      {drawerOpen && (
        <div className="flex h-44 shrink-0 flex-col border-t border-border bg-background">
          <div className="flex items-center justify-between border-b border-border px-3 py-1.5 text-xs">
            <div className="flex items-center gap-4">
              <span className="flex items-center gap-1.5 font-medium">
                <Terminal className="h-3.5 w-3.5" />
                Indexer &amp; graph health
              </span>
              {status && (
                <span className="text-muted-foreground tabular-nums">
                  {status.counts.projects} packages · {status.counts.symbols.toLocaleString()} symbols · {status.counts.edges.toLocaleString()} edges · {status.counts.routes.toLocaleString()} routes
                </span>
              )}
              {status?.commitSha && (
                <span className="font-mono text-[11px] text-muted-foreground">commit {status.commitSha.slice(0, 8)} · {status.branch}</span>
              )}
            </div>
            <Button size="icon-sm" variant="ghost" onClick={() => setDrawerOpen(false)} aria-label="Close drawer">
              <X className="h-4 w-4" />
            </Button>
          </div>
          <div className="grid min-h-0 flex-1 grid-cols-1 md:grid-cols-2">
            <div className="overflow-auto border-r border-border bg-secondary/25 px-3 py-2 font-mono text-[10.5px] leading-relaxed text-muted-foreground">
              {(status?.logs.length ?? 0) === 0 ? (
                <p>No index log lines yet this session. Click Update index or Build index to run the CodeGraph sidecar.</p>
              ) : (
                status!.logs.map((l, i) => <div key={i} className="whitespace-pre-wrap">{l}</div>)
              )}
              {(status?.stderrTail.length ?? 0) > 0 && (
                <div className="mt-1.5 text-rose-600">
                  {status!.stderrTail.map((l, i) => (
                    <div key={`err-${i}`}>{l}</div>
                  ))}
                </div>
              )}
            </div>
            <div className="overflow-auto px-3 py-2 text-[11px]">
              {status?.restoreNote && <p className="mb-2 text-amber-700">Restore note: {status.restoreNote}</p>}
              {(status?.partialProjects.length ?? 0) === 0 ? (
                <p className="text-muted-foreground">
                  {status?.hasIndex
                    ? `All indexed source files parsed cleanly across ${status.counts.projects} package(s). Tree-sitter reads source directly — no compilers or package restore required.`
                    : 'File parse health will appear after indexing.'}
                </p>
              ) : (
                status!.partialProjects.map((p) => (
                  <div key={p.name} className="mb-2 rounded border border-border p-2">
                    <div className="flex items-center gap-1.5 font-medium text-amber-700">
                      <Layers className="h-3 w-3" />
                      {p.name}
                    </div>
                    {p.diagnostic && <p className="mt-1 break-words font-mono text-[10px] text-muted-foreground">{p.diagnostic}</p>}
                  </div>
                ))
              )}
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
