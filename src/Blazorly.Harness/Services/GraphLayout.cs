namespace Blazorly.Harness.Services;

internal sealed record LayeredLayoutResult(
    Dictionary<string, (double X, double Y, int Layer)> Positions,
    HashSet<string> CycleNodeIds,
    Dictionary<string, int> GroupSizes,
    int LayerCount);

/// <summary>
/// Deterministic module layout: Tarjan SCC condensation turns cyclic dependencies into a DAG,
/// longest-path layering places callers left of dependencies, and barycenter sweeps reduce crossings.
/// Cycle members sit in a compact ring so UI can render cycle-group outlines and badges.
/// </summary>
internal static class GraphLayout
{
    public static LayeredLayoutResult LayoutLayered(
        IReadOnlyList<string> nodeIds,
        IReadOnlyList<(string Src, string Dst, double Weight)> edges,
        double colSpacing = 360,
        double rowSpacing = 96)
    {
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < nodeIds.Count; i++) indexOf[nodeIds[i]] = i;

        var adj = new List<int>[nodeIds.Count];
        var pred = new List<int>[nodeIds.Count];
        for (var i = 0; i < nodeIds.Count; i++) { adj[i] = []; pred[i] = []; }

        var uniquePairs = new HashSet<long>();
        foreach (var (src, dst, _) in edges)
        {
            if (!indexOf.TryGetValue(src, out var s) || !indexOf.TryGetValue(dst, out var d)) continue;
            if (s == d) continue;
            var key = ((long)s << 32) | (uint)d;
            if (!uniquePairs.Add(key)) continue;
            adj[s].Add(d);
            pred[d].Add(s);
        }

        var compOf = TarjanScc(adj, out var compMembers);
        var compCount = compMembers.Count;
        var cycleComps = new bool[compCount];
        var selfLoop = new HashSet<int>();
        foreach (var (src, dst, _) in edges)
        {
            if (!indexOf.TryGetValue(src, out var s) || !indexOf.TryGetValue(dst, out var d)) continue;
            if (s == d) selfLoop.Add(compOf[s]);
        }
        for (var c = 0; c < compCount; c++)
            cycleComps[c] = compMembers[c].Count > 1 || selfLoop.Contains(c);

        var compAdj = new List<int>[compCount];
        var compPred = new List<int>[compCount];
        for (var c = 0; c < compCount; c++) { compAdj[c] = []; compPred[c] = []; }
        var compEdgeSeen = new HashSet<long>();
        foreach (var (src, dst, _) in edges)
        {
            if (!indexOf.TryGetValue(src, out var s) || !indexOf.TryGetValue(dst, out var d)) continue;
            var cs = compOf[s];
            var cd = compOf[d];
            if (cs == cd) continue;
            var key = ((long)cs << 32) | (uint)cd;
            if (!compEdgeSeen.Add(key)) continue;
            compAdj[cs].Add(cd);
            compPred[cd].Add(cs);
        }

        // Kahn topological order with longest-path layer assignment
        var indegree = new int[compCount];
        for (var c = 0; c < compCount; c++) indegree[c] = compPred[c].Count;
        var queue = new Queue<int>();
        for (var c = 0; c < compCount; c++) if (indegree[c] == 0) queue.Enqueue(c);
        var topo = new List<int>(compCount);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            topo.Add(cur);
            foreach (var next in compAdj[cur])
            {
                if (--indegree[next] == 0) queue.Enqueue(next);
            }
        }

        // Balanced monotonic topological buckets: topo order guarantees layer[pred] <= layer[node]
        // while avoiding long chains stretching into 1-node-wide skinny strips.
        var layers = new Dictionary<int, List<int>>();
        if (topo.Count > 0)
        {
            var targetCols = Math.Clamp((int)Math.Round(Math.Sqrt(topo.Count * 2.2)), 1, Math.Min(8, topo.Count));
            for (var rank = 0; rank < topo.Count; rank++)
            {
                var l = Math.Min(targetCols - 1, (rank * targetCols) / topo.Count);
                if (!layers.TryGetValue(l, out var list)) layers[l] = list = [];
                list.Add(topo[rank]);
            }
        }
        else
        {
            layers[0] = [];
        }
        var maxLayer = layers.Keys.Max();
        for (var l = 0; l <= maxLayer; l++) if (!layers.ContainsKey(l)) layers[l] = [];

        static double RingRadius(int count)
            => count <= 1 ? 0 : Math.Max(190, count * 230.0 / (2 * Math.PI));

        static double SlotHeight(int count, double rowSpacing)
            => count <= 1 ? rowSpacing : 2 * RingRadius(count) + rowSpacing;

        for (var sweep = 0; sweep < 4; sweep++)
        {
            var forward = sweep % 2 == 0;
            for (var step = 0; step <= maxLayer; step++)
            {
                var l = forward ? step : maxLayer - step;
                var neighborLayer = forward ? l - 1 : l + 1;
                if (neighborLayer < 0 || neighborLayer > maxLayer) continue;

                var posInNeighbor = new Dictionary<int, int>();
                for (var i = 0; i < layers[neighborLayer].Count; i++)
                    posInNeighbor[layers[neighborLayer][i]] = i;

                var bary = new Dictionary<int, double>();
                foreach (var c in layers[l])
                {
                    var neighbors = forward ? compPred[c] : compAdj[c];
                    var neighborPositions = neighbors.Where(posInNeighbor.ContainsKey).Select(n => (double)posInNeighbor[n]).ToList();
                    bary[c] = neighborPositions.Count > 0 ? neighborPositions.Average() : double.NaN;
                }

                var oldOrder = new Dictionary<int, int>();
                for (var i = 0; i < layers[l].Count; i++) oldOrder[layers[l][i]] = i;
                layers[l] = layers[l]
                    .OrderBy(c => double.IsNaN(bary[c]) ? oldOrder[c] : bary[c])
                    .ThenBy(c => oldOrder[c])
                    .ToList();
            }
        }

        var positions = new Dictionary<string, (double X, double Y, int Layer)>(StringComparer.Ordinal);
        var groupSizes = new Dictionary<string, int>(StringComparer.Ordinal);
        var cycleNodeIds = new HashSet<string>(StringComparer.Ordinal);

        var colX = new double[maxLayer + 1];
        var cursorX = 0.0;
        for (var l = 0; l <= maxLayer; l++)
        {
            colX[l] = cursorX;
            var maxDiameter = layers[l].Count == 0 ? 0 : layers[l].Max(c => 2 * RingRadius(compMembers[c].Count));
            cursorX += Math.Max(colSpacing, maxDiameter + 200);
        }
        var totalWidth = cursorX - Math.Max(colSpacing, 200);
        var xOffset = -totalWidth / 2.0;

        for (var l = 0; l <= maxLayer; l++)
        {
            var comps = layers[l];
            var totalHeight = comps.Sum(c => SlotHeight(compMembers[c].Count, rowSpacing));
            var yCursor = -totalHeight / 2.0;
            var x = colX[l] + xOffset;

            for (var ci = 0; ci < comps.Count; ci++)
            {
                var c = comps[ci];
                var members = compMembers[c];
                var cy = yCursor + SlotHeight(members.Count, rowSpacing) / 2.0;
                yCursor += SlotHeight(members.Count, rowSpacing);

                if (members.Count == 1)
                {
                    var id = nodeIds[members[0]];
                    positions[id] = (Math.Round(x, 1), Math.Round(cy, 1), l);
                    if (cycleComps[c]) cycleNodeIds.Add(id);
                }
                else
                {
                    var radius = RingRadius(members.Count);
                    for (var i = 0; i < members.Count; i++)
                    {
                        var angle = 2.0 * Math.PI * i / members.Count - Math.PI / 2.0;
                        var mx = x + Math.Cos(angle) * radius;
                        var my = cy + Math.Sin(angle) * radius;
                        var id = nodeIds[members[i]];
                        positions[id] = (Math.Round(mx, 1), Math.Round(my, 1), l);
                        groupSizes[id] = members.Count;
                        if (cycleComps[c]) cycleNodeIds.Add(id);
                    }
                }
            }
        }

        return new LayeredLayoutResult(positions, cycleNodeIds, groupSizes, maxLayer + 1);
    }

    private static int[] TarjanScc(List<int>[] adj, out List<List<int>> components)
    {
        var n = adj.Length;
        var indices = new int[n];
        var low = new int[n];
        var onStack = new bool[n];
        var stack = new Stack<int>();
        var result = new List<List<int>>();
        var nextIndex = 1;

        for (var i = 0; i < n; i++)
            if (indices[i] == 0) StrongConnect(i);

        var map = new int[n];
        for (var c = 0; c < result.Count; c++)
            foreach (var node in result[c]) map[node] = c;
        components = result;
        return map;

        void StrongConnect(int v)
        {
            indices[v] = nextIndex;
            low[v] = nextIndex;
            nextIndex++;
            stack.Push(v);
            onStack[v] = true;

            foreach (var w in adj[v])
            {
                if (indices[w] == 0)
                {
                    StrongConnect(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack[w])
                {
                    low[v] = Math.Min(low[v], indices[w]);
                }
            }

            if (low[v] == indices[v])
            {
                var comp = new List<int>();
                int w;
                do
                {
                    w = stack.Pop();
                    onStack[w] = false;
                    comp.Add(w);
                } while (w != v);
                comp.Sort();
                result.Add(comp);
            }
        }
    }
}
