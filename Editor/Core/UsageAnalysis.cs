using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>An asset that no root reaches.</summary>
    public sealed class UnusedAsset
    {
        public UnusedAsset(Node node, bool isOrphan)
        {
            Node = node;
            IsOrphan = isOrphan;
        }

        public Node Node { get; }

        /// <summary>True when nothing references it at all; false when only other unused assets do.</summary>
        public bool IsOrphan { get; }
    }

    /// <summary>
    /// Finds assets that cannot be reached from the project roots (settings, scenes in build, Resources,
    /// Addressables, editor code…) by following links forward. Pure C#.
    /// </summary>
    public static class UsageAnalysis
    {
        private static readonly string[] RootFolders = { "/Resources/", "/Editor/", "/Tests/", "/Editor Default Resources/", "/Gizmos/", "/StreamingAssets/" };

        private static readonly HashSet<string> RootExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".asmdef", ".asmref", ".rsp", ".dll", ".so", ".dylib", ".bundle", ".jslib", ".jspre", ".aar", ".jar",
            ".md", ".txt", ".json", ".xml", ".cginc", ".hlsl", ".uss", ".tss", ".uxml",
        };

        /// <summary>
        /// Default root rule: settings files, types that Unity calls by itself, assets loaded by path at runtime or used by the editor, and file
        /// types that Unity uses without serialized references (assembly definitions, plugins, shader includes…).
        /// </summary>
        public static bool IsDefaultRoot(Node node, ISet<string> addressableGuids)
        {
            if (node.Kind == NodeKind.Settings)
                return true;
            if ((node.CodeTraits & CodeTypeTraits.EntryPoint) != 0)
                return true;
            if (addressableGuids != null && addressableGuids.Contains(node.Id))
                return true;

            string path = "/" + node.Path;
            foreach (string folder in RootFolders)
            {
                if (path.IndexOf(folder, StringComparison.Ordinal) >= 0)
                    return true;
            }
            return RootExtensions.Contains(NodePaths.GetExtension(node.Path));
        }

        /// <summary>In-scope assets not reachable from any root, sorted by kind then path.</summary>
        public static List<UnusedAsset> FindUnused(DependencyGraph graph, Func<Node, bool> isRoot)
        {
            HashSet<string> reached = new HashSet<string>(StringComparer.Ordinal);
            Queue<string> queue = new Queue<string>();
            foreach (Node node in graph.Nodes)
            {
                if (isRoot(node) && reached.Add(node.Id))
                    queue.Enqueue(node.Id);
            }

            while (queue.Count > 0)
            {
                string id = queue.Dequeue();

                // A script file in use (one of its types is) keeps all its types: helper enums, structs and
                // interfaces next to a class are often used in ways the links do not show (constants, casts…).
                if (graph.TryGetNode(id, out Node reachedNode) && reachedNode.IsFileWithTypes)
                {
                    foreach (Edge declared in graph.GetIncoming(id))
                    {
                        if (declared.Has(EdgeKind.DeclaredIn) && reached.Add(declared.SourceId))
                            queue.Enqueue(declared.SourceId);
                    }
                }

                foreach (Edge edge in graph.GetOutgoing(id))
                {
                    // A custom editor does not make the inspected component used.
                    if (edge.Kinds == EdgeKind.EditorFor)
                        continue;
                    if (reached.Add(edge.TargetId))
                        queue.Enqueue(edge.TargetId);
                }
            }

            return graph.Nodes
                .Where(n => n.InScope && n.Kind != NodeKind.Missing && n.Kind != NodeKind.Settings && !reached.Contains(n.Id))
                .Where(n => !n.IsFileWithTypes) // its types are listed instead (a file is used when one of its types is)
                .OrderBy(n => n.Kind)
                .ThenBy(n => n.Path, StringComparer.Ordinal)
                .Select(n => new UnusedAsset(n, graph.GetIncoming(n.Id).Count == 0))
                .ToList();
        }
    }
}
