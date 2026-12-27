using System;
using System.Collections.Generic;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// In-memory directed graph with both a forward index (what X depends on) and a reverse index
    /// (what depends on X). Pure C#, no Unity API, so it can be unit-tested and reused by any collector.
    /// </summary>
    public sealed class DependencyGraph
    {
        private static readonly IReadOnlyList<Edge> NoEdges = Array.Empty<Edge>();

        private readonly Dictionary<string, Node> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Edge>> _outgoing = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Edge>> _incoming = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, string), Edge> _edges = new();

        public int NodeCount => _nodes.Count;
        public int EdgeCount => _edges.Count;
        public IEnumerable<Node> Nodes => _nodes.Values;
        public IEnumerable<Edge> Edges => _edges.Values;

        /// <summary>
        /// Adds a node, or returns the existing one with the same id. An existing node is promoted to
        /// in-scope if <paramref name="inScope"/> is true; its other data is kept.
        /// </summary>
        public Node AddOrGetNode(string id, string path, NodeKind kind, string typeName, bool inScope)
        {
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("Node id must not be empty.", nameof(id));

            if (_nodes.TryGetValue(id, out Node existing))
            {
                if (inScope)
                    existing.InScope = true;
                return existing;
            }

            Node node = new(id, path, kind, typeName, inScope);
            _nodes.Add(id, node);
            return node;
        }

        public bool TryGetNode(string id, out Node node)
        {
            if (id == null)
            {
                node = null;
                return false;
            }
            return _nodes.TryGetValue(id, out node);
        }

        /// <summary>
        /// Adds a directed link between two existing nodes, or merges <paramref name="kind"/> and
        /// <paramref name="detail"/> into the existing edge. Self-links are ignored.
        /// </summary>
        /// <returns>The edge, or null for a self-link.</returns>
        public Edge AddEdge(string sourceId, string targetId, EdgeKind kind, LinkDetail detail = null)
        {
            if (sourceId == null || !_nodes.ContainsKey(sourceId))
                throw new KeyNotFoundException($"Unknown source node '{sourceId}'.");
            if (targetId == null || !_nodes.ContainsKey(targetId))
                throw new KeyNotFoundException($"Unknown target node '{targetId}'.");
            if (string.Equals(sourceId, targetId, StringComparison.Ordinal))
                return null;

            (string sourceId, string targetId) key = (sourceId, targetId);
            if (!_edges.TryGetValue(key, out Edge edge))
            {
                edge = new Edge(sourceId, targetId);
                _edges.Add(key, edge);
                GetOrCreate(_outgoing, sourceId).Add(edge);
                GetOrCreate(_incoming, targetId).Add(edge);
            }

            edge.Kinds |= kind;
            if (detail != null)
                edge.AddDetail(detail);
            return edge;
        }

        public bool TryGetEdge(string sourceId, string targetId, out Edge edge)
        {
            if (sourceId == null || targetId == null)
            {
                edge = null;
                return false;
            }
            return _edges.TryGetValue((sourceId, targetId), out edge);
        }

        /// <summary>Edges whose source is <paramref name="id"/> (its dependencies).</summary>
        public IReadOnlyList<Edge> GetOutgoing(string id) =>
            id != null && _outgoing.TryGetValue(id, out List<Edge> list) ? list : NoEdges;

        /// <summary>Edges whose target is <paramref name="id"/> (its dependents).</summary>
        public IReadOnlyList<Edge> GetIncoming(string id) =>
            id != null && _incoming.TryGetValue(id, out List<Edge> list) ? list : NoEdges;

        public IReadOnlyList<Edge> GetEdges(string id, LinkDirection direction) =>
            direction == LinkDirection.Dependencies ? GetOutgoing(id) : GetIncoming(id);

        // ---------- Mutation (incremental updates) ----------

        /// <summary>Removes a link. Returns false if there was none.</summary>
        public bool RemoveEdge(string sourceId, string targetId)
        {
            if (sourceId == null || targetId == null || !_edges.TryGetValue((sourceId, targetId), out Edge edge))
                return false;
            _edges.Remove((sourceId, targetId));
            _outgoing[sourceId].Remove(edge);
            _incoming[targetId].Remove(edge);
            return true;
        }

        /// <summary>
        /// Removes <paramref name="kinds"/> from the links leaving <paramref name="sourceId"/> (all links when null);
        /// links with no kind left are deleted. Returns the number of deleted links.
        /// </summary>
        public int RemoveKinds(EdgeKind kinds, string sourceId = null)
        {
            List<Edge> candidates = sourceId != null ? new List<Edge>(GetOutgoing(sourceId)) : new List<Edge>(_edges.Values);
            int deleted = 0;
            foreach (Edge edge in candidates)
            {
                if ((edge.Kinds & kinds) != 0 && edge.RemoveKinds(kinds) && RemoveEdge(edge.SourceId, edge.TargetId))
                    deleted++;
            }
            return deleted;
        }

        /// <summary>
        /// Moves the <paramref name="kinds"/> of the links of <paramref name="fromId"/> (both directions) to
        /// <paramref name="toId"/>, details included; links left without a kind are deleted. A link between the two
        /// nodes is dropped (it would become a self-link). Returns the number of links moved.
        /// </summary>
        public int MoveEdges(string fromId, string toId, EdgeKind kinds)
        {
            if (!_nodes.ContainsKey(fromId ?? string.Empty) || !_nodes.ContainsKey(toId ?? string.Empty) || fromId == toId)
                return 0;
            int moved = 0;
            foreach (bool outgoing in new[] { true, false })
            {
                foreach (Edge edge in new List<Edge>(outgoing ? GetOutgoing(fromId) : GetIncoming(fromId)))
                {
                    EdgeKind moving = edge.Kinds & kinds;
                    if (moving == EdgeKind.None)
                        continue;
                    string source = outgoing ? toId : edge.SourceId;
                    string target = outgoing ? edge.TargetId : toId;
                    if (source != target)
                    {
                        Edge copy = AddEdge(source, target, moving);
                        foreach (LinkDetail detail in edge.Details)
                        {
                            if ((detail.Kind & moving) != 0)
                                copy.AddDetail(detail);
                        }
                        copy.DroppedDetails += edge.Kinds == moving ? edge.DroppedDetails : 0;
                        moved++;
                    }
                    if (edge.RemoveKinds(moving))
                        RemoveEdge(edge.SourceId, edge.TargetId);
                }
            }
            return moved;
        }

        /// <summary>Removes a node and every link from or to it.</summary>
        public bool RemoveNode(string id)
        {
            if (id == null || !_nodes.Remove(id))
                return false;
            foreach (Edge edge in new List<Edge>(GetOutgoing(id)))
                RemoveEdge(edge.SourceId, edge.TargetId);
            foreach (Edge edge in new List<Edge>(GetIncoming(id)))
                RemoveEdge(edge.SourceId, edge.TargetId);
            _outgoing.Remove(id);
            _incoming.Remove(id);
            return true;
        }

        /// <summary>Removes the nodes without any link that <paramref name="canRemove"/> accepts. Returns how many.</summary>
        public int RemoveDetachedNodes(Func<Node, bool> canRemove)
        {
            List<string> detached = new List<string>();
            foreach (Node node in _nodes.Values)
            {
                if (GetOutgoing(node.Id).Count == 0 && GetIncoming(node.Id).Count == 0 && canRemove(node))
                    detached.Add(node.Id);
            }
            foreach (string id in detached)
                RemoveNode(id);
            return detached.Count;
        }

        private static List<Edge> GetOrCreate(Dictionary<string, List<Edge>> map, string key)
        {
            if (!map.TryGetValue(key, out List<Edge> list))
            {
                list = new List<Edge>();
                map.Add(key, list);
            }
            return list;
        }
    }

    public enum LinkDirection
    {
        /// <summary>Follow edges forward: what the node uses.</summary>
        Dependencies,

        /// <summary>Follow edges backward: what uses the node.</summary>
        Dependents,
    }
}
