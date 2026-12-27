using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Collectors.Yaml;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.Collectors
{
    /// <summary>
    /// Reads text-serialized assets (scenes, prefabs, ScriptableObjects, materials…) to find which
    /// GameObject, component and field each link comes from, plus prefab instances and variants.
    /// Read-only: it opens files for reading only and never loads scenes or prefabs.
    /// </summary>
    public sealed class YamlReferenceCollector : IGraphCollector
    {
        private const int ProgressInterval = 16;

        /// <summary>Extensions of Unity-native assets that are serialized as YAML in Force Text mode.</summary>
        private static readonly HashSet<string> YamlExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".unity", ".prefab", ".asset", ".mat", ".controller", ".overrideController", ".anim", ".playable",
            ".mask", ".mixer", ".spriteatlas", ".lighting", ".physicMaterial", ".physicsMaterial",
            ".physicsMaterial2D", ".preset", ".terrainlayer", ".renderTexture", ".flare", ".guiskin",
            ".fontsettings", ".signal", ".brush", ".giparams", ".cubemap",
        };

        public string DisplayName => "Serialized references";

        /// <summary>Number of files parsed during the last collection.</summary>
        public int ParsedFiles { get; private set; }

        /// <summary>Files with a YAML-capable extension that were binary-serialized and therefore skipped.</summary>
        public int BinaryFiles { get; private set; }

        /// <summary>When set, only the assets with these ids are read; otherwise every text asset in scope.</summary>
        public ICollection<string> OnlySourceIds { get; set; }

        public static bool IsYamlCandidate(string path) => YamlExtensions.Contains(NodePaths.GetExtension(path));

        public bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress)
        {
            ParsedFiles = 0;
            BinaryFiles = 0;
            NodeFactory nodes = new(graph, scope);
            UnityAssetNameResolver names = new();
            List<Node> sources = graph.Nodes
                .Where(n => n.InScope && IsYamlCandidate(n.Path) && (OnlySourceIds == null || OnlySourceIds.Contains(n.Id)))
                .ToList();

            for (int i = 0; i < sources.Count; i++)
            {
                Node source = sources[i];
                if (progress != null && i % ProgressInterval == 0 && progress(source.Path, (float)i / sources.Count))
                    return false;

                List<YamlObject> objects;
                try
                {
                    objects = ReadObjects(source.Path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[Constellation] Could not read {source.Path}: {exception.Message}");
                    continue;
                }

                if (objects == null)
                {
                    BinaryFiles++;
                    continue;
                }
                ParsedFiles++;

                bool isPrefab = source.Kind == NodeKind.Prefab;
                foreach (ExtractedReference reference in YamlReferenceExtractor.Extract(objects, isPrefab, names))
                {
                    Node target = nodes.GetByGuid(reference.TargetGuid);
                    if (target != null)
                        graph.AddEdge(source.Id, target.Id, reference.Kind, reference.Detail);
                }
            }

            AssignScriptClasses(graph, names);
            progress?.Invoke("Done", 1f);
            return true;
        }

        /// <summary>Parses the file, or returns null if it is not text-serialized.</summary>
        internal static List<YamlObject> ReadObjects(string assetPath)
        {
            using (StreamReader reader = new(AssetFiles.GetPhysicalPath(assetPath)))
            {
                if (!UnityYamlParser.IsUnityYamlHeader(reader.ReadLine()))
                    return null;
                return UnityYamlParser.Parse(reader);
            }
        }

        internal static void AssignScriptClasses(DependencyGraph graph, UnityAssetNameResolver names)
        {
            foreach (Node node in graph.Nodes)
            {
                if (node.Kind == NodeKind.Script && node.ClassName == null && node.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    node.ClassName = names.GetScriptClass(node.Id)?.FullName;
            }
        }
    }
}
