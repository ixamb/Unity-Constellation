using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Core;
using UnityEngine;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Index
{
    /// <summary>
    /// The architecture rules of the project, its entry points and the diagnostics it ignores, in ProjectSettings/ConstellationRules.json: a file to
    /// commit, shared by the team. Written only when the user edits them.
    /// </summary>
    public static class ConstellationRules
    {
        public const string FilePath = "ProjectSettings/ConstellationRules.json";

        [Serializable]
        private sealed class Content
        {
            public List<ArchitectureRule> rules = new();
            public List<string> entryPoints = new(); // full names of types
            public List<IgnoredDiagnostic> ignored = new();
        }

        private static List<ArchitectureRule> _rules;
        private static List<string> _entryPoints = new();
        private static List<IgnoredDiagnostic> _ignored = new();
        private static DateTime _readTime;

        /// <summary>Raised after the rules were edited here.</summary>
        public static event Action Changed;

        /// <summary>Why the file could not be read (merge conflict, typo…), or null.</summary>
        public static string Error => _readError == null ? null : Tr("rules.unreadable", FilePath, _readError);

        private static string _readError;

        /// <summary>Current rules; the file is read again when it changed. The same list as long as it did not.</summary>
        public static IReadOnlyList<ArchitectureRule> Get()
        {
            DateTime time = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : default;
            if (_rules != null && time == _readTime)
                return _rules;
            _readTime = time;
            _rules = new List<ArchitectureRule>();
            _entryPoints = new List<string>();
            _ignored = new List<IgnoredDiagnostic>();
            _readError = null;
            if (time == default)
                return _rules;
            try
            {
                Content content = JsonUtility.FromJson<Content>(File.ReadAllText(FilePath));
                _rules = content?.rules ?? _rules;
                _entryPoints = content?.entryPoints ?? _entryPoints;
                _ignored = content?.ignored ?? _ignored;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException)
            {
                _readError = exception.Message;
            }
            return _rules;
        }

        /// <summary>
        /// Ids of the types marked as entry points: they set everything up, so what they use does not count against the
        /// project. Some may no longer exist.
        /// </summary>
        public static IReadOnlyList<string> GetEntryPoints()
        {
            Get();
            return _entryPoints.Select(CodeTypeNodes.GetId).ToList();
        }

        /// <summary>
        /// Grade of the code of the game (no package, plugin, test or editor code), with the current rules and entry
        /// points.
        /// </summary>
        /// <param name="assemblyOf">Assembly of a script: today's, or <see cref="ScriptAssemblies.GetFormerAssembly"/> for an older scan.</param>
        public static ArchitectureReport Grade(DependencyGraph graph, ScriptAssemblies assemblies, Func<Node, string> assemblyOf, RuleReport rules,
            Func<Node, bool> isInPart = null) =>
            ArchitectureScore.Compute(graph, node => IsGraded(node, assemblies, assemblyOf) && isInPart?.Invoke(node) != false, GetViolations(rules), new HashSet<string>(GetEntryPoints()));

        /// <summary>The same code, part by part (see <see cref="ArchitectureScore.GradeParts"/>).</summary>
        public static List<PartScore> GradeParts(DependencyGraph graph, ScriptAssemblies assemblies, RuleReport rules, Func<Node, string> partOf, int maximum = int.MaxValue,
            Func<Node, bool> isInPart = null) =>
            ArchitectureScore.GradeParts(graph, node => IsGraded(node, assemblies, assemblies.GetAssembly) && isInPart?.Invoke(node) != false, GetViolations(rules),
                new HashSet<string>(GetEntryPoints()), partOf, maximum);

        public static List<Node> GetGradedTypes(DependencyGraph graph, ScriptAssemblies assemblies) =>
            graph.Nodes.Where(n => n.IsCodeType && IsGraded(n, assemblies, assemblies.GetAssembly)).ToList();

        private static bool IsGraded(Node node, ScriptAssemblies assemblies, Func<Node, string> assemblyOf) =>
            node.InScope && ScanScopes.IsOwn(node.Path)
            && !node.Path.Contains("/Tests/") && assemblies.IsRuntime(assemblyOf(node)) == true;

        private static ICollection<Edge> GetViolations(RuleReport rules) => Get().Any(r => r.IsComplete) ? new HashSet<Edge>(rules.Violations.Keys) : null;

        /// <summary>Marks a type as an entry point, or no longer. Does nothing when the file is unreadable.</summary>
        public static void ToggleEntryPoint(string typeId)
        {
            Get();
            string name = typeId.Substring(Node.CodeTypeIdPrefix.Length);
            List<string> names = _entryPoints.Where(n => n != name).ToList();
            if (names.Count == _entryPoints.Count)
                names.Add(name);
            names.Sort(StringComparer.Ordinal);
            if (Error == null)
                Write(new Content { rules = _rules, entryPoints = names, ignored = _ignored });
        }

        /// <summary>Diagnostics the team accepts. Some may no longer be found.</summary>
        public static IReadOnlyList<IgnoredDiagnostic> GetIgnored()
        {
            Get();
            return _ignored;
        }

        /// <summary>Does nothing when the file is unreadable.</summary>
        public static void Ignore(IEnumerable<IgnoredDiagnostic> diagnostics) =>
            SetIgnored(GetIgnored().Concat(diagnostics).GroupBy(d => d.key).Select(g => g.First()));

        /// <summary>Reports a diagnostic again. Does nothing when the file is unreadable.</summary>
        public static void Restore(string key) => SetIgnored(GetIgnored().Where(d => d.key != key));

        private static void SetIgnored(IEnumerable<IgnoredDiagnostic> ignored)
        {
            if (Error == null)
                Write(new Content { rules = _rules, entryPoints = _entryPoints, ignored = ignored.OrderBy(d => d.key, StringComparer.Ordinal).ToList() });
        }

        /// <summary>Writes the complete rules. Does nothing when the file is unreadable: it is not ours to overwrite.</summary>
        public static void Save(IEnumerable<ArchitectureRule> rules)
        {
            IReadOnlyList<ArchitectureRule> current = Get();
            Content content = new() { rules = rules.Where(r => r.IsComplete).ToList(), entryPoints = _entryPoints, ignored = _ignored };
            if (Error != null || content.rules.Select(r => r.ToString()).SequenceEqual(current.Select(r => r.ToString())))
                return;
            Write(content);
        }

        private static void Write(Content content)
        {
            try
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(content, prettyPrint: true) + "\n");
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogError($"[Constellation] Could not save the architecture rules: {exception.Message}");
                return;
            }
            _rules = null;
            Changed?.Invoke();
        }
    }
}
