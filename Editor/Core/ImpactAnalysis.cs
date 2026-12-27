using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>An element that depends on the analyzed one, directly or through others.</summary>
    public sealed class ImpactedNode
    {
        internal ImpactedNode(Node node, Edge edge, ImpactedNode next)
        {
            Node = node;
            Edge = edge;
            Next = next;
            Distance = next == null ? 1 : next.Distance + 1;
        }

        public Node Node { get; }

        /// <summary>Link to the next element on the way to the analyzed one (the analyzed one itself when direct).</summary>
        public Edge Edge { get; }

        /// <summary>Next element on a shortest way to the analyzed one; null when it depends on it directly.</summary>
        public ImpactedNode Next { get; }

        /// <summary>Number of links to the analyzed element: 1 when it depends on it directly.</summary>
        public int Distance { get; }

        /// <summary>The elements in between, from this one to the analyzed one, both left out.</summary>
        public IEnumerable<Node> Through
        {
            get
            {
                for (ImpactedNode step = Next; step != null; step = step.Next)
                    yield return step.Node;
            }
        }
    }

    /// <summary>What may be affected when an element is changed or deleted. Pure C#.</summary>
    public static class ImpactAnalysis
    {
        /// <summary>
        /// A shortest chain of links by which <paramref name="fromId"/> depends on <paramref name="toId"/>: its first
        /// element, followed by <see cref="ImpactedNode.Next"/>. Null when it does not depend on it.
        /// </summary>
        public static ImpactedNode FindPath(DependencyGraph graph, string fromId, string toId) =>
            Find(graph, toId).Find(n => n.Node.Id == fromId);

        /// <summary>Everything that depends on <paramref name="id"/>, however far, closest first then by path.</summary>
        public static List<ImpactedNode> Find(DependencyGraph graph, string id)
        {
            List<ImpactedNode> impacted = new List<ImpactedNode>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal) { id };

            void AddDependents(string of, ImpactedNode next)
            {
                foreach (Edge edge in graph.GetIncoming(of))
                {
                    if (graph.TryGetNode(edge.SourceId, out Node node) && seen.Add(node.Id))
                        impacted.Add(new ImpactedNode(node, edge, next));
                }
            }

            AddDependents(id, null);
            for (int i = 0; i < impacted.Count; i++) // breadth-first: the list grows while it is read
                AddDependents(impacted[i].Node.Id, impacted[i]);

            return impacted.OrderBy(n => n.Distance).ThenBy(n => n.Node.Path, StringComparer.Ordinal).ToList();
        }
    }
}
