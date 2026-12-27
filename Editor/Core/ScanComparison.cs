using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// What changed between two scans. Assets are matched by GUID (a renamed or moved asset is the same one), code types
    /// by full name. Pure C#.
    /// </summary>
    public sealed class ScanComparison
    {
        public List<Node> Added { get; } = new();
        public List<Node> Removed { get; } = new();
        public List<(Node before, Node after)> Moved { get; } = new();

        /// <summary>New links of elements that are in both scans; those of an added element come with it.</summary>
        public List<Edge> AddedLinks { get; } = new();

        /// <summary>Lost links of elements that are in both scans; those of a removed element went with it.</summary>
        public List<Edge> RemovedLinks { get; } = new();

        public bool IsEmpty => Added.Count + Removed.Count + Moved.Count + AddedLinks.Count + RemovedLinks.Count == 0;

        public static ScanComparison Compare(DependencyGraph before, DependencyGraph after)
        {
            ScanComparison result = new ScanComparison();
            result.Added.AddRange(OnlyIn(after, before));
            result.Removed.AddRange(OnlyIn(before, after));
            foreach (Node node in Elements(after))
            {
                if (before.TryGetNode(node.Id, out Node old) && old.InScope && old.Path != node.Path)
                    result.Moved.Add((old, node));
            }
            result.AddedLinks.AddRange(LinksOnlyIn(after, before));
            result.RemovedLinks.AddRange(LinksOnlyIn(before, after));
            return result;
        }

        /// <summary>Scanned elements by path. A script file is left out when its types are there: they stand for it.</summary>
        private static IEnumerable<Node> Elements(DependencyGraph graph) =>
            graph.Nodes.Where(n => n.InScope && !n.IsFileWithTypes)
                .OrderBy(n => n.Path, StringComparer.Ordinal).ThenBy(n => n.Id, StringComparer.Ordinal);

        private static bool IsScanned(DependencyGraph graph, string id) => graph.TryGetNode(id, out Node node) && node.InScope;

        private static IEnumerable<Node> OnlyIn(DependencyGraph graph, DependencyGraph other) =>
            Elements(graph).Where(n => !IsScanned(other, n.Id));

        private static IEnumerable<Edge> LinksOnlyIn(DependencyGraph graph, DependencyGraph other) =>
            Elements(graph).Where(n => IsScanned(other, n.Id))
                .SelectMany(n => graph.GetOutgoing(n.Id).OrderBy(e => e.TargetId, StringComparer.Ordinal))
                .Where(e => e.Kinds != EdgeKind.DeclaredIn && !other.TryGetEdge(e.SourceId, e.TargetId, out _));
    }
}
