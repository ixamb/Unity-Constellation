using System;
using System.Collections.Generic;
using System.IO;
using Constellation.Editor.Core;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Constellation.Editor.Collectors
{
    /// <summary>Creates or reuses graph nodes for asset paths and GUIDs, shared by the collectors.</summary>
    public sealed class NodeFactory
    {
        private readonly DependencyGraph _graph;
        private readonly ScanScope _scope;
        private readonly Dictionary<string, Node> _nodesByPath = new(StringComparer.Ordinal);

        public NodeFactory(DependencyGraph graph, ScanScope scope)
        {
            _graph = graph;
            _scope = scope;
            foreach (Node node in graph.Nodes)
            {
                if (!node.IsCodeType) // code types share the path of their script file
                    _nodesByPath[node.Path] = node;
            }
        }

        public DependencyGraph Graph => _graph;

        /// <summary>Node of a project asset (Assets/ or Packages/), or null if the path is not a project asset.</summary>
        public Node GetByPath(string path)
        {
            if (!ScanScopes.IsVisible(path, _scope))
                return null; // outside the scope (e.g. in an excluded Plugins folder)
            return AssetDependencyCollector.GetOrAddNode(_graph, path, AssetDependencyCollector.IsInScope(path, _scope), _nodesByPath);
        }

        /// <summary>
        /// Node of the asset with this GUID. Built-in GUIDs give null; unknown GUIDs give a <see cref="NodeKind.Missing"/> node.
        /// </summary>
        public Node GetByGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid) || guid.StartsWith("0000000000000000", StringComparison.Ordinal))
                return null; // built-in resources (default materials, sprites…)

            if (_graph.TryGetNode(guid, out Node existing))
                return existing;

            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || AssetDatabase.GetMainAssetTypeAtPath(path) == null)
                return _graph.AddOrGetNode(guid, $"(missing {guid})", NodeKind.Missing, null, false);
            return GetByPath(path);
        }

        /// <summary>A node that is not an asset: a settings file or an unresolved soft reference.</summary>
        public Node GetVirtual(string id, string path, NodeKind kind, bool inScope) =>
            _graph.AddOrGetNode(id, path, kind, null, inScope);
    }

    /// <summary>File access helpers for collectors that read asset files directly.</summary>
    public static class AssetFiles
    {
        /// <summary>Absolute path on disk of an asset path, including assets of embedded or cached packages.</summary>
        public static string GetPhysicalPath(string assetPath)
        {
            if (assetPath.StartsWith("Packages/", StringComparison.Ordinal))
            {
                PackageInfo package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                if (package != null && !string.IsNullOrEmpty(package.resolvedPath))
                    return Path.Combine(package.resolvedPath, assetPath.Substring(package.assetPath.Length).TrimStart('/'));
            }
            return Path.GetFullPath(assetPath);
        }
    }
}
