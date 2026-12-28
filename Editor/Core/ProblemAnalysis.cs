using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>Elements that all depend on each other, directly or not.</summary>
    public sealed class DependencyCycle
    {
        internal DependencyCycle(List<Node> members, List<Edge> links)
        {
            Members = members;
            Links = links;
        }

        /// <summary>Every element of the knot, by path.</summary>
        public IReadOnlyList<Node> Members { get; }

        /// <summary>A shortest loop through the first member: each link starts where the previous one ends.</summary>
        public IReadOnlyList<Edge> Links { get; }
    }

    /// <summary>What deserves a look in a project. Pure C#.</summary>
    public static class ProblemAnalysis
    {
        /// <summary>From this number of links with other code, a type is reported as highly connected.</summary>
        public const int HubLinks = 20;

        /// <summary>Links to assets that no longer exist, or to names in code that match nothing, by source path.</summary>
        public static List<Edge> FindMissing(DependencyGraph graph) =>
            graph.Nodes.Where(n => n.Kind == NodeKind.Missing)
                .SelectMany(n => graph.GetIncoming(n.Id))
                .OrderBy(e => graph.TryGetNode(e.SourceId, out Node source) ? source.Path : e.SourceId, StringComparer.Ordinal)
                .ThenBy(e => e.TargetId, StringComparer.Ordinal)
                .ToList();

        /// <summary>
        /// Groups of elements that depend on each other in a loop, smallest first; groups without any scanned element
        /// (packages) are left out.
        /// </summary>
        public static List<DependencyCycle> FindCycles(DependencyGraph graph)
        {
            // Tarjan's strongly connected components, with an explicit stack: chains of assets can be very long.
            Dictionary<string, int> order = new Dictionary<string, int>(StringComparer.Ordinal);
            Dictionary<string, int> low = new Dictionary<string, int>(StringComparer.Ordinal);
            HashSet<string> open = new HashSet<string>(StringComparer.Ordinal);
            Stack<string> pending = new Stack<string>();
            Stack<(string id, int next)> calls = new Stack<(string id, int next)>();
            List<DependencyCycle> cycles = new List<DependencyCycle>();

            void Enter(string id)
            {
                order[id] = low[id] = order.Count;
                pending.Push(id);
                open.Add(id);
                calls.Push((id, 0));
            }

            foreach (Node root in graph.Nodes)
            {
                if (order.ContainsKey(root.Id))
                    continue;
                Enter(root.Id);
                while (calls.Count > 0)
                {
                    (string id, int next) = calls.Pop();
                    IReadOnlyList<Edge> links = graph.GetOutgoing(id);
                    if (next < links.Count)
                    {
                        calls.Push((id, next + 1));
                        string target = links[next].TargetId;
                        if (!order.ContainsKey(target))
                            Enter(target);
                        else if (open.Contains(target))
                            low[id] = Math.Min(low[id], order[target]);
                        continue;
                    }

                    if (calls.Count > 0)
                    {
                        string caller = calls.Peek().id;
                        low[caller] = Math.Min(low[caller], low[id]);
                    }
                    if (low[id] != order[id])
                        continue;
                    List<Node> members = new List<Node>();
                    string member;
                    do
                    {
                        member = pending.Pop();
                        open.Remove(member);
                        if (graph.TryGetNode(member, out Node node))
                            members.Add(node);
                    } while (member != id);
                    if (members.Count > 1 && members.Any(n => n.InScope)
                                          && members.Any(n => n.Path != members[0].Path)) // a type and those declared with it
                    {
                        members.Sort((a, b) => string.CompareOrdinal(a.Path + a.Id, b.Path + b.Id));
                        cycles.Add(new DependencyCycle(members, FindLoop(graph, members)));
                    }
                }
            }
            return cycles.OrderBy(c => c.Members.Count).ThenBy(c => c.Members[0].Path, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// The group of elements in a loop with this one, or null. Every loop through it is inside: each member depends
        /// on it and it depends on each member.
        /// </summary>
        public static DependencyCycle FindCycle(DependencyGraph graph, string id) =>
            FindCycles(graph).FirstOrDefault(c => c.Members.Any(m => m.Id == id));

        /// <summary>Breadth-first from the first member back to itself, without leaving the group.</summary>
        private static List<Edge> FindLoop(DependencyGraph graph, List<Node> members)
        {
            HashSet<string> group = new HashSet<string>(members.Select(m => m.Id), StringComparer.Ordinal);
            string start = members[0].Id;
            Dictionary<string, Edge> cameBy = new Dictionary<string, Edge>(StringComparer.Ordinal);
            Queue<string> queue = new Queue<string>();
            queue.Enqueue(start);
            while (!cameBy.ContainsKey(start))
            {
                foreach (Edge edge in graph.GetOutgoing(queue.Dequeue()))
                {
                    if (!group.Contains(edge.TargetId) || cameBy.ContainsKey(edge.TargetId))
                        continue;
                    cameBy[edge.TargetId] = edge;
                    queue.Enqueue(edge.TargetId);
                }
            }

            List<Edge> loop = new List<Edge>();
            string at = start;
            do
            {
                loop.Add(cameBy[at]);
                at = cameBy[at].SourceId;
            } while (at != start);
            loop.Reverse();
            return loop;
        }

        /// <summary>
        /// Declared assembly references that no link between scripts uses, among assemblies with scanned scripts.
        /// </summary>
        public static List<(string from, string to)> FindUnusedReferences(DependencyGraph graph, Func<Node, string> assemblyOf,
            IEnumerable<(string from, string to)> declared)
        {
            HashSet<string> scanned = new HashSet<string>(graph.Nodes.Where(n => n.InScope).Select(assemblyOf).Where(a => a != null), StringComparer.Ordinal);
            HashSet<(string, string)> used = new HashSet<(string, string)>();
            foreach (Edge edge in graph.Edges)
            {
                if (graph.TryGetNode(edge.SourceId, out Node source) && graph.TryGetNode(edge.TargetId, out Node target))
                    used.Add((assemblyOf(source), assemblyOf(target)));
            }
            return declared.Where(r => r.from != r.to && scanned.Contains(r.from) && scanned.Contains(r.to) && !used.Contains(r))
                .Distinct().OrderBy(r => r.from, StringComparer.Ordinal).ThenBy(r => r.to, StringComparer.Ordinal).ToList();
        }

        /// <summary>Scanned types with at least <paramref name="minimum"/> links with other code, most connected first.</summary>
        public static List<(Node node, int uses, int usedBy)> FindHubs(DependencyGraph graph, int minimum = HubLinks)
        {
            bool IsCode(string id) => graph.TryGetNode(id, out Node node) && node.IsCodeType;
            return graph.Nodes.Where(n => n.IsCodeType && n.InScope)
                .Select(n => (node: n, uses: graph.GetOutgoing(n.Id).Count(e => IsCode(e.TargetId)),
                    usedBy: graph.GetIncoming(n.Id).Count(e => IsCode(e.SourceId))))
                .Where(h => h.uses + h.usedBy >= minimum)
                .OrderByDescending(h => h.uses + h.usedBy).ThenBy(h => h.node.Path, StringComparer.Ordinal)
                .ToList();
        }
    }
}
