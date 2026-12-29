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
            List<Node> nodes = graph.Nodes.ToList();
            Dictionary<string, int> indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < nodes.Count; i++)
                indexOf[nodes[i].Id] = i;
            List<int>[] outgoing = nodes.Select(n => graph.GetOutgoing(n.Id).Select(e => indexOf[e.TargetId]).ToList()).ToArray();

            List<DependencyCycle> cycles = new List<DependencyCycle>();
            foreach (List<int> knot in FindKnots(outgoing))
            {
                if (knot.Count < 2)
                    continue;
                List<Node> members = knot.Select(i => nodes[i]).ToList();
                if (!members.Any(n => n.InScope) || members.All(n => n.Path == members[0].Path)) // a type and those declared with it
                    continue;
                members.Sort((a, b) => string.CompareOrdinal(a.Path + a.Id, b.Path + b.Id));
                cycles.Add(new DependencyCycle(members, FindLoop(graph, members)));
            }
            return cycles.OrderBy(c => c.Members.Count).ThenBy(c => c.Members[0].Path, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Groups in which each element leads to all the others; an element in no loop is alone in its group.
        /// (Tarjan's strongly connected components, with an explicit stack: chains of assets can be very long.)
        /// </summary>
        /// <param name="outgoing">For each element, the ones it leads to.</param>
        internal static List<List<int>> FindKnots(IReadOnlyList<List<int>> outgoing)
        {
            int[] order = new int[outgoing.Count]; // 0: not met yet
            int[] low = new int[outgoing.Count];
            bool[] open = new bool[outgoing.Count];
            int met = 0;
            Stack<int> pending = new Stack<int>();
            Stack<(int id, int next)> calls = new Stack<(int id, int next)>();
            List<List<int>> knots = new List<List<int>>();

            for (int root = 0; root < outgoing.Count; root++)
            {
                if (order[root] != 0)
                    continue;
                Enter(root);
                while (calls.Count > 0)
                {
                    (int id, int next) = calls.Pop();
                    if (next < outgoing[id].Count)
                    {
                        calls.Push((id, next + 1));
                        int target = outgoing[id][next];
                        if (order[target] == 0)
                            Enter(target);
                        else if (open[target])
                            low[id] = Math.Min(low[id], order[target]);
                        continue;
                    }

                    if (calls.Count > 0)
                    {
                        int caller = calls.Peek().id;
                        low[caller] = Math.Min(low[caller], low[id]);
                    }
                    if (low[id] != order[id])
                        continue;
                    List<int> knot = new List<int>();
                    int member;
                    do
                    {
                        member = pending.Pop();
                        open[member] = false;
                        knot.Add(member);
                    } while (member != id);
                    knots.Add(knot);
                }
            }
            return knots;

            void Enter(int id)
            {
                order[id] = low[id] = ++met;
                pending.Push(id);
                open[id] = true;
                calls.Push((id, 0));
            }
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

        /// <summary>
        /// Scanned types with at least <paramref name="minimum"/> links with other code, a quarter of them each way, most
        /// connected first. One that is only used (an identifier, a base type) or only uses is not listed; nor are tests and
        /// <paramref name="entryPoints"/> (ids).
        /// </summary>
        public static List<(Node node, int uses, int usedBy)> FindHubs(DependencyGraph graph, int minimum = HubLinks, ICollection<string> entryPoints = null)
        {
            bool IsCode(string id) => graph.TryGetNode(id, out Node node) && node.IsCodeType;
            return graph.Nodes.Where(n => n.IsCodeType && n.InScope && !n.Path.Contains("/Tests/") && entryPoints?.Contains(n.Id) != true)
                .Select(n => (node: n, uses: graph.GetOutgoing(n.Id).Count(e => IsCode(e.TargetId)),
                    usedBy: graph.GetIncoming(n.Id).Count(e => IsCode(e.SourceId))))
                .Where(h => h.uses + h.usedBy >= minimum && Math.Min(h.uses, h.usedBy) >= minimum / 4)
                .OrderByDescending(h => h.uses + h.usedBy).ThenBy(h => h.node.Path, StringComparer.Ordinal)
                .ToList();
        }
    }
}
