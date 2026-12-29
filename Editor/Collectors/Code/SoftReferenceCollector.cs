using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>
    /// Links scripts to the assets they load by name: Resources, scenes, asset paths and Addressables
    /// addresses. Calls whose string matches no asset become "unresolved" nodes (likely broken loads).
    /// Read-only: it only reads .cs files and Addressables group files.
    /// </summary>
    public sealed class SoftReferenceCollector : IGraphCollector
    {
        private const int ProgressInterval = 32;

        public string DisplayName => "scan_step.soft_references";

        /// <summary>GUIDs of the assets marked as Addressable, alone or by their folder (they are loaded at runtime, hence used).</summary>
        public HashSet<string> AddressableGuids { get; } = new(StringComparer.Ordinal);

        public bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress)
        {
            NodeFactory nodes = new(graph, scope);
            // Every project path is known to the resolver, so that a name matching a package asset is not reported
            // as unresolved; targets outside the scope are then simply not added (see NodeFactory.GetByPath).
            List<string> allPaths = AssetDatabase.GetAllAssetPaths().Where(AssetDependencyCollector.IsProjectAsset).ToList();
            SoftReferenceResolver resolver = new(allPaths, ReadAddressables(allPaths));

            List<Node> scripts = graph.Nodes
                .Where(n => n.InScope && n.Kind == NodeKind.Script && !n.IsCodeType && n.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .ToList();

            for (int i = 0; i < scripts.Count; i++)
            {
                Node script = scripts[i];
                if (progress != null && i % ProgressInterval == 0 && progress(script.Path, (float)i / scripts.Count))
                    return false;

                string code;
                try
                {
                    code = File.ReadAllText(AssetFiles.GetPhysicalPath(script.Path));
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[Constellation] Could not read {script.Path}: {exception.Message}");
                    continue;
                }

                foreach (SoftReferenceCall call in SoftReferenceScanner.Scan(code))
                {
                    LinkDetail detail = LinkDetail.FromText(EdgeKind.SoftReference, $"{script.Name}:{call.Line} {call}");
                    List<string> targets = resolver.Resolve(call);
                    if (targets.Count == 0)
                    {
                        Node unresolved = nodes.GetVirtual($"unresolved:{call.Kind}:{call.Argument}",
                            $"(unresolved {call})", NodeKind.Missing, false);
                        graph.AddEdge(script.Id, unresolved.Id, EdgeKind.SoftReference, detail);
                        continue;
                    }

                    foreach (string path in targets)
                    {
                        Node target = nodes.GetByPath(path);
                        if (target != null)
                            graph.AddEdge(script.Id, target.Id, EdgeKind.SoftReference, detail);
                    }
                }
            }

            progress?.Invoke("Done", 1f);
            return true;
        }

        /// <summary>Reads Addressables groups as text, so the Addressables package is not required.</summary>
        private List<(string address, string path)> ReadAddressables(List<string> allPaths)
        {
            List<(string, string)> entries = new List<(string, string)>();
            foreach (string groupPath in allPaths.Where(p =>
                         p.Contains("/AddressableAssetsData/AssetGroups/") && p.EndsWith(".asset", StringComparison.Ordinal)))
            {
                string text;
                try
                {
                    text = File.ReadAllText(AssetFiles.GetPhysicalPath(groupPath));
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    continue;
                }

                foreach ((string guid, string address, string[] labels) in AddressablesCatalog.ParseGroup(text))
                {
                    AddressableGuids.Add(guid);
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (string.IsNullOrEmpty(path))
                        continue;

                    entries.Add((address, path));
                    if (!AssetDatabase.IsValidFolder(path))
                    {
                        entries.AddRange(labels.Select(label => (label, path)));
                        continue;
                    }
                    foreach ((string address, string path) asset in AddressablesCatalog.GetFolderAssets(address, path, allPaths))
                    {
                        if (AssetDatabase.IsValidFolder(asset.path))
                            continue;
                        AddressableGuids.Add(AssetDatabase.AssetPathToGUID(asset.path));
                        entries.Add(asset);
                        entries.AddRange(labels.Select(label => (label, asset.path)));
                    }
                }
            }
            return entries;
        }
    }
}
