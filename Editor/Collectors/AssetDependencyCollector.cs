using System;
using System.Collections.Generic;
using Constellation.Editor.Core;
using UnityEditor;

namespace Constellation.Editor.Collectors
{
    /// <summary>
    /// Builds asset-level links from <see cref="AssetDatabase.GetDependencies(string, bool)"/>.
    /// Read-only: it never loads, imports, modifies or saves an asset.
    /// </summary>
    public sealed class AssetDependencyCollector : IGraphCollector
    {
        private const int ProgressInterval = 64;

        public string DisplayName => "Asset dependencies";

        private readonly Dictionary<string, Node> _nodesByPath = new(StringComparer.Ordinal);

        public static bool IsProjectAsset(string path) =>
            path != null
            && (path.StartsWith("Assets/", StringComparison.Ordinal)
                || path.StartsWith("Packages/", StringComparison.Ordinal));

        public static bool IsInScope(string path, ScanScope scope) => ScanScopes.IsScanned(path, scope);

        /// <summary>When set, only these assets are (re)collected; otherwise every asset in scope.</summary>
        public IReadOnlyCollection<string> OnlyPaths { get; set; }

        /// <summary>Fills <paramref name="graph"/>. Returns false if the scan was canceled.</summary>
        public bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress)
        {
            _nodesByPath.Clear();

            List<string> paths = new List<string>();
            foreach (string path in OnlyPaths ?? (IEnumerable<string>)AssetDatabase.GetAllAssetPaths())
            {
                if (IsInScope(path, scope) && !AssetDatabase.IsValidFolder(path))
                    paths.Add(path);
            }

            for (int i = 0; i < paths.Count; i++)
            {
                string path = paths[i];
                if (progress != null && i % ProgressInterval == 0
                    && progress(path, (float)i / paths.Count))
                {
                    return false;
                }

                Node source = GetOrAddNode(graph, path, true, _nodesByPath);
                if (source == null)
                    continue;

                foreach (string dependencyPath in AssetDatabase.GetDependencies(path, false))
                {
                    // Built-in resources ("Resources/unity_builtin_extra", "Library/...") are not project assets.
                    if (dependencyPath == path || !ScanScopes.IsVisible(dependencyPath, scope))
                        continue;

                    Node target = GetOrAddNode(graph, dependencyPath, IsInScope(dependencyPath, scope), _nodesByPath);
                    if (target == null)
                        continue;

                    EdgeKind kind = target.Kind == NodeKind.Script ? EdgeKind.UsesScript : EdgeKind.References;
                    graph.AddEdge(source.Id, target.Id, kind);
                }
            }

            progress?.Invoke("Done", 1f);
            return true;
        }

        /// <summary>Returns the node of a project asset, creating it on first use. Null if the path has no GUID.</summary>
        internal static Node GetOrAddNode(DependencyGraph graph, string path, bool inScope, Dictionary<string, Node> cache)
        {
            if (cache.TryGetValue(path, out Node node))
            {
                if (inScope && !node.InScope)
                    graph.AddOrGetNode(node.Id, node.Path, node.Kind, node.TypeName, true);
                return node;
            }

            string guid = AssetDatabase.AssetPathToGUID(path);
            if (string.IsNullOrEmpty(guid))
                return null;

            Type mainType = AssetDatabase.GetMainAssetTypeAtPath(path);
            node = graph.AddOrGetNode(guid, path, AssetClassifier.Classify(path, mainType), mainType?.Name, inScope);
            cache[path] = node;
            return node;
        }
    }
}
