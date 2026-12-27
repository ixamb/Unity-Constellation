using System;
using System.Collections.Generic;

namespace Constellation.Editor.Core
{
    public enum NeighborhoodDirection
    {
        /// <summary>Downstream (what the center uses) and upstream (what uses the center).</summary>
        Both,
        Dependencies,
        Dependents,
    }

    /// <summary>
    /// The part of the graph around one node, up to a given depth. Each node keeps the side it was reached
    /// from, so "Both" shows the downstream chain and the upstream chain without mixing them. Pure C#.
    /// </summary>
    public sealed class Neighborhood
    {
        private readonly Dictionary<string, int> _depths = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LinkDirection> _sides = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _hiddenLinks = new(StringComparer.Ordinal);

        private Neighborhood(Node center) => Center = center;

        public Node Center { get; }
        public List<Node> Nodes { get; } = new();

        /// <summary>Every edge between two included nodes (including cross links), after filtering.</summary>
        public List<Edge> Edges { get; } = new();

        /// <summary>True when <c>maxNodes</c> was reached and some neighbors were left out.</summary>
        public bool Truncated { get; private set; }

        public bool Contains(string id) => _depths.ContainsKey(id);

        /// <summary>Distance from the center (0 for the center).</summary>
        public int GetDepth(string id) => _depths.TryGetValue(id, out int depth) ? depth : -1;

        /// <summary>
        /// Links of the node that the view does not show, in the directions explored from it (beyond the depth, or
        /// left out when the view was truncated); links and nodes removed by the filters are not counted.
        /// Recentering on the node shows them.
        /// </summary>
        public int GetHiddenLinks(string id) => _hiddenLinks.TryGetValue(id, out int count) ? count : 0;

        /// <summary>Side the node was reached from; null for the center.</summary>
        public LinkDirection? GetSide(string id) => _sides.TryGetValue(id, out LinkDirection side) ? side : (LinkDirection?)null;

        /// <param name="edgeFilter">Edges to follow and to show; null for all.</param>
        /// <param name="nodeFilter">Nodes to include (the center is always included); null for all.</param>
        /// <returns>Null if the center is not in the graph.</returns>
        public static Neighborhood Extract(DependencyGraph graph, string centerId, int maxDepth, NeighborhoodDirection direction,
            Func<Edge, bool> edgeFilter = null, Func<Node, bool> nodeFilter = null, int maxNodes = 300)
        {
            if (!graph.TryGetNode(centerId, out Node center))
                return null;

            Neighborhood result = new(center);
            result.Add(center, 0, null);

            Queue<string> queue = new Queue<string>();
            queue.Enqueue(center.Id);
            while (queue.Count > 0)
            {
                string id = queue.Dequeue();
                int depth = result._depths[id];
                if (depth >= maxDepth)
                    continue;

                LinkDirection? side = result.GetSide(id);
                if (direction != NeighborhoodDirection.Dependents && side != LinkDirection.Dependents)
                    result.Expand(graph, id, depth, LinkDirection.Dependencies, edgeFilter, nodeFilter, maxNodes, queue);
                if (direction != NeighborhoodDirection.Dependencies && side != LinkDirection.Dependencies)
                    result.Expand(graph, id, depth, LinkDirection.Dependents, edgeFilter, nodeFilter, maxNodes, queue);
            }

            foreach (Node node in result.Nodes)
            {
                foreach (Edge edge in graph.GetOutgoing(node.Id))
                {
                    if (result.Contains(edge.TargetId) && (edgeFilter == null || edgeFilter(edge)))
                        result.Edges.Add(edge);
                }
            }
            result.CountHiddenLinks(graph, direction, edgeFilter, nodeFilter);
            return result;
        }

        private void Expand(DependencyGraph graph, string id, int depth, LinkDirection direction, Func<Edge, bool> edgeFilter,
            Func<Node, bool> nodeFilter, int maxNodes, Queue<string> queue)
        {
            foreach (Edge edge in graph.GetEdges(id, direction))
            {
                if (edgeFilter != null && !edgeFilter(edge))
                    continue;
                string otherId = edge.OtherEnd(direction);
                if (Contains(otherId) || !graph.TryGetNode(otherId, out Node other))
                    continue;
                if (nodeFilter != null && !nodeFilter(other))
                    continue;
                if (Nodes.Count >= maxNodes)
                {
                    Truncated = true;
                    return;
                }
                Add(other, depth + 1, direction);
                queue.Enqueue(otherId);
            }
        }

        private void CountHiddenLinks(DependencyGraph graph, NeighborhoodDirection direction, Func<Edge, bool> edgeFilter,
            Func<Node, bool> nodeFilter)
        {
            foreach (Node node in Nodes)
            {
                LinkDirection? side = GetSide(node.Id);
                int hidden = 0;
                foreach (LinkDirection way in new[] { LinkDirection.Dependencies, LinkDirection.Dependents })
                {
                    bool explored = side.HasValue
                        ? side.Value == way
                        : direction == NeighborhoodDirection.Both || (way == LinkDirection.Dependencies) == (direction == NeighborhoodDirection.Dependencies);
                    if (!explored)
                        continue;
                    foreach (Edge edge in graph.GetEdges(node.Id, way))
                    {
                        string otherId = edge.OtherEnd(way);
                        if (Contains(otherId) || (edgeFilter != null && !edgeFilter(edge)) || !graph.TryGetNode(otherId, out Node other))
                            continue;
                        if (nodeFilter == null || nodeFilter(other))
                            hidden++;
                    }
                }
                if (hidden > 0)
                    _hiddenLinks[node.Id] = hidden;
            }
        }

        private void Add(Node node, int depth, LinkDirection? side)
        {
            Nodes.Add(node);
            _depths[node.Id] = depth;
            if (side.HasValue)
                _sides[node.Id] = side.Value;
        }
    }
}
