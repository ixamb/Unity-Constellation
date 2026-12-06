using System;
using System.IO;
using System.Linq;
using Constellation.Editor.Collectors.Yaml;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Collectors
{
    /// <summary>
    /// Adds the project settings (ProjectSettings/*.asset) as root nodes: render pipeline assets, input
    /// actions, scenes in the build… are used through them even though no asset references them.
    /// Read-only: it reads the settings files and <see cref="EditorBuildSettings.scenes"/>.
    /// </summary>
    public sealed class ProjectSettingsCollector : IGraphCollector
    {
        public const string BuildSettingsId = "ProjectSettings/EditorBuildSettings.asset";

        public string DisplayName => "Project settings";

        public bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress)
        {
            if (!ScanScopes.ReadsProjectSettings(scope))
            {
                progress?.Invoke("Skipped (Assets only)", 1f);
                return true; // "Assets only": ProjectSettings/ and the build settings are not read
            }

            NodeFactory nodes = new(graph, scope);
            UnityAssetNameResolver names = new();
            string[] files = Directory.Exists("ProjectSettings")
                ? Directory.GetFiles("ProjectSettings", "*.asset").Select(p => p.Replace('\\', '/')).OrderBy(p => p, StringComparer.Ordinal).ToArray()
                : Array.Empty<string>();

            for (int i = 0; i < files.Length; i++)
            {
                string path = files[i];
                if (progress != null && progress(path, (float)i / files.Length))
                    return false;

                System.Collections.Generic.List<YamlObject> objects;
                try
                {
                    objects = YamlReferenceCollector.ReadObjects(path);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[Constellation] Could not read {path}: {exception.Message}");
                    continue;
                }
                if (objects == null)
                    continue;

                var references = YamlReferenceExtractor.Extract(objects, false, names);
                if (references.Count == 0 && path != BuildSettingsId)
                    continue;

                Node source = nodes.GetVirtual(path, path, NodeKind.Settings, true);
                foreach (ExtractedReference reference in references)
                {
                    Node target = nodes.GetByGuid(reference.TargetGuid);
                    if (target != null)
                        graph.AddEdge(source.Id, target.Id, reference.Kind, reference.Detail);
                }
            }

            AddBuildScenes(graph, nodes);
            progress?.Invoke("Done", 1f);
            return true;
        }

        private static void AddBuildScenes(DependencyGraph graph, NodeFactory nodes)
        {
            var scenes = EditorBuildSettings.scenes;
            if (scenes.Length == 0)
                return;

            Node source = nodes.GetVirtual(BuildSettingsId, BuildSettingsId, NodeKind.Settings, true);
            for (int i = 0; i < scenes.Length; i++)
            {
                EditorBuildSettingsScene scene = scenes[i];
                Node target = nodes.GetByGuid(scene.guid.ToString());
                if (target == null)
                    continue;
                string state = scene.enabled ? string.Empty : " (disabled)";
                graph.AddEdge(source.Id, target.Id, EdgeKind.References,
                    LinkDetail.FromText(EdgeKind.References, $"Scenes In Build #{i}{state}"));
            }
        }
    }
}
