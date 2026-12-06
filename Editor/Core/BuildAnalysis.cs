using System;
using System.Collections.Generic;

namespace Constellation.Editor.Core
{
    /// <summary>Whether an asset ends up in a player build, and why.</summary>
    public readonly struct BuildStatus
    {
        public BuildStatus(bool included, string reason)
        {
            Known = true;
            Included = included;
            Reason = reason;
        }

        /// <summary>False for nodes the question does not apply to (project settings, missing assets).</summary>
        public bool Known { get; }

        public bool Included { get; }

        /// <summary>One line: how the asset gets in ("scene in build Main.unity, via Player.prefab"), or why not.</summary>
        public string Reason { get; }

        public static BuildStatus Unknown => default;
    }

    /// <summary>
    /// Assets that a player build includes: those reached from the build roots (scenes in build, Resources folders,
    /// Addressables, AssetBundles, project settings) by following the links a build follows (serialized references,
    /// scripts on objects, prefab instances and variants). Code links do not pull assets in. Pure C#.
    /// </summary>
    public sealed class BuildAnalysis
    {
        /// <summary>Links through which a build pulls the target asset in.</summary>
        public const EdgeKind PullingKinds = EdgeKind.References | EdgeKind.UsesScript | EdgeKind.PrefabInstance | EdgeKind.PrefabVariant;

        /// <summary>Most steps described in a reason ("Main.unity → A → B → C").</summary>
        private const int MaxStepsDescribed = 3;

        private readonly DependencyGraph _graph;
        private readonly Dictionary<string, string> _rootReasons = new(StringComparer.Ordinal);

        /// <summary>For each asset reached, the asset that pulled it in (null for a root).</summary>
        private readonly Dictionary<string, string> _parents = new(StringComparer.Ordinal);

        private readonly Func<Node, bool?> _scriptIsRuntime;

        /// <param name="roots">Build roots and their reason ("scene in build", "Resources folder"…).</param>
        /// <param name="scriptIsRuntime">
        /// For a script: true when compiled into the player, false when editor only, null when unknown (then the
        /// script's path decides: under an Editor folder, it is editor only).
        /// </param>
        public BuildAnalysis(DependencyGraph graph, IEnumerable<(string id, string reason)> roots, Func<Node, bool?> scriptIsRuntime = null)
        {
            _graph = graph;
            _scriptIsRuntime = scriptIsRuntime;
            var queue = new Queue<string>();
            foreach ((string id, string reason) in roots)
            {
                if (id == null || _rootReasons.ContainsKey(id) || !graph.TryGetNode(id, out _))
                    continue;
                _rootReasons[id] = reason;
                _parents[id] = null;
                queue.Enqueue(id);
            }
            while (queue.Count > 0)
            {
                string id = queue.Dequeue();
                foreach (Edge edge in graph.GetOutgoing(id))
                {
                    if ((edge.Kinds & PullingKinds) == 0 || _parents.ContainsKey(edge.TargetId))
                        continue;
                    _parents[edge.TargetId] = id;
                    queue.Enqueue(edge.TargetId);
                }
            }
        }

        /// <summary>Number of assets a build includes (scripts aside).</summary>
        public int IncludedCount => _parents.Count;

        public BuildStatus GetStatus(Node node)
        {
            if (node == null || node.Kind == NodeKind.Settings || node.Kind == NodeKind.Missing)
                return BuildStatus.Unknown;

            if (node.Kind == NodeKind.Script && node.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                bool runtime = _scriptIsRuntime?.Invoke(node) ?? !IsUnderEditorFolder(node.Path);
                return runtime
                    ? new BuildStatus(true, "compiled into the player")
                    : new BuildStatus(false, "editor-only code");
            }

            if (!_parents.TryGetValue(node.Id, out string parent))
                return new BuildStatus(false, "not reached from any build root (scenes in build, Resources, Addressables, AssetBundles)");
            if (parent == null)
                return new BuildStatus(true, _rootReasons[node.Id]);

            // "scene in build Main.unity → Level.prefab → Player.prefab": from the root down to the asset's user.
            var steps = new List<string>();
            string current = parent;
            while (_parents.TryGetValue(current, out string next) && next != null)
            {
                steps.Add(NameOf(current));
                current = next;
            }
            steps.Reverse();
            if (steps.Count > MaxStepsDescribed)
                steps.RemoveRange(0, steps.Count - MaxStepsDescribed);
            string root = $"{_rootReasons[current]} {NameOf(current)}";
            if (steps.Count == 0)
                return new BuildStatus(true, $"used by {root}");
            string gap = DepthOf(parent) > MaxStepsDescribed ? " → …" : string.Empty;
            return new BuildStatus(true, $"{root}{gap} → {string.Join(" → ", steps)}");
        }

        private int DepthOf(string id)
        {
            int depth = 0;
            for (string current = id; _parents.TryGetValue(current, out string next) && next != null; current = next)
                depth++;
            return depth;
        }

        private string NameOf(string id) => _graph.TryGetNode(id, out Node node) ? node.Name : id;

        private static bool IsUnderEditorFolder(string path) =>
            ("/" + path).IndexOf("/Editor/", StringComparison.Ordinal) >= 0;
    }
}
