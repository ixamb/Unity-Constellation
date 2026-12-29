using System;
using System.Collections.Generic;
using System.Linq;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// "From must not depend on To". Each side names a folder or file ("Assets/Scripts/UI"), an assembly
    /// ("Game.Runtime") or a namespace with those inside it ("Game.UI").
    /// </summary>
    [Serializable]
    public sealed class ArchitectureRule
    {
        // Names written in the shared file: they must not change.
        public string from = string.Empty;
        public string to = string.Empty;

        public bool IsComplete => !string.IsNullOrWhiteSpace(from) && !string.IsNullOrWhiteSpace(to);

        public override string ToString() => Tr("rules.rule", from, to);
    }

    /// <summary>Result of checking the rules against the links of a project.</summary>
    public sealed class RuleReport
    {
        /// <summary>The links that break a rule, with the first rule they break.</summary>
        public Dictionary<Edge, ArchitectureRule> Violations { get; } = new();

        /// <summary>Sides of rules that name nothing in the index: a typo, or something renamed since.</summary>
        public List<(ArchitectureRule rule, string side)> Unmatched { get; } = new();
    }

    /// <summary>What the diagnostics are about: the whole project, or one part of it.</summary>
    public enum ProjectPart
    {
        Project,
        Assembly,
        Namespace,
        Folder,
    }

    /// <summary>Checks <see cref="ArchitectureRule"/>s on direct links. Pure C#.</summary>
    public static class ArchitectureRules
    {
        public static RuleReport Check(DependencyGraph graph, IEnumerable<ArchitectureRule> rules, Func<Node, string> assemblyOf)
        {
            RuleReport report = new RuleReport();
            foreach (ArchitectureRule rule in rules.Where(r => r.IsComplete))
            {
                HashSet<string> from = Select(graph, rule.from, assemblyOf);
                HashSet<string> to = Select(graph, rule.to, assemblyOf);
                if (from.Count == 0)
                    report.Unmatched.Add((rule, rule.from));
                if (to.Count == 0)
                    report.Unmatched.Add((rule, rule.to));

                foreach (string id in from)
                {
                    foreach (Edge edge in graph.GetOutgoing(id))
                    {
                        // A type is always linked to its own file: not a dependency.
                        if (!to.Contains(edge.TargetId) || edge.Kinds == EdgeKind.DeclaredIn || report.Violations.ContainsKey(edge))
                            continue;
                        // One side inside the other ("Scripts" and "Scripts/UI"): links within the inner one are fine.
                        if (to.Contains(id) && from.Contains(edge.TargetId))
                            continue;
                        report.Violations.Add(edge, rule);
                    }
                }
            }
            return report;
        }

        /// <summary>What a side of a rule can name: the folders, assemblies and namespaces of the scanned elements, sorted.</summary>
        /// <param name="ownOnly">Leaves out the packages and the "Plugins" folders.</param>
        public static (List<string> folders, List<string> assemblies, List<string> namespaces) GetNames(DependencyGraph graph,
            Func<Node, string> assemblyOf, bool ownOnly = false)
        {
            SortedSet<string> folders = new SortedSet<string>(StringComparer.Ordinal);
            SortedSet<string> assemblies = new SortedSet<string>(StringComparer.Ordinal);
            SortedSet<string> namespaces = new SortedSet<string>(StringComparer.Ordinal);

            // "Assets/Scripts/UI" also gives "Assets/Scripts" and "Assets".
            void AddWithParents(SortedSet<string> names, string name, char separator)
            {
                while (!string.IsNullOrEmpty(name) && names.Add(name))
                    name = name.Substring(0, Math.Max(name.LastIndexOf(separator), 0));
            }

            foreach (Node node in graph.Nodes.Where(n => n.InScope && (ScanScopes.IsUnderAssets(n.Path) || ScanScopes.IsUnderPackages(n.Path))
                         && (!ownOnly || ScanScopes.IsOwn(n.Path))))
            {
                AddWithParents(folders, node.Path.Substring(0, node.Path.LastIndexOf('/')), '/');
                if (node.Kind != NodeKind.Script)
                    continue;
                string ns = CodeNamespaces.GetNamespace(node.ClassName);
                if (!IsPlatform(ns)) // "System.Runtime.CompilerServices.IsExternalInit", added for the compiler
                    AddWithParents(namespaces, ns, '.');
                string assembly = assemblyOf(node);
                if (assembly != null && !assembly.StartsWith("(", StringComparison.Ordinal)) // "(no assembly)"
                    assemblies.Add(assembly);
            }
            return (folders.ToList(), assemblies.ToList(), namespaces.ToList());
        }

        private static bool IsPlatform(string ns) =>
            new[] { "System", "Unity", "UnityEngine", "UnityEditor" }.Any(root => IsInside(ns, root, '.'));

        private static HashSet<string> Select(DependencyGraph graph, string name, Func<Node, string> assemblyOf)
        {
            name = name.Trim().TrimEnd('/');
            bool isPath = name == "Assets" || name == "Packages" || name.Contains('/');
            bool Matches(Node node) => isPath
                ? IsIn(node, ProjectPart.Folder, name, assemblyOf)
                : IsIn(node, ProjectPart.Assembly, name, assemblyOf) || IsIn(node, ProjectPart.Namespace, name, assemblyOf);
            return new HashSet<string>(graph.Nodes.Where(Matches).Select(n => n.Id), StringComparer.Ordinal);
        }

        /// <summary>Whether an element is in a folder, an assembly or a namespace, with those inside it.</summary>
        public static bool IsIn(Node node, ProjectPart part, string name, Func<Node, string> assemblyOf) => part switch
        {
            ProjectPart.Folder => IsInside(node.Path, name, '/'),
            ProjectPart.Assembly => node.Kind == NodeKind.Script && assemblyOf(node) == name,
            ProjectPart.Namespace => node.Kind == NodeKind.Script && IsInside(CodeNamespaces.GetNamespace(node.ClassName), name, '.'),
            _ => true,
        };

        private static bool IsInside(string path, string parent, char separator) =>
            path != null && path.StartsWith(parent, StringComparison.Ordinal)
            && (path.Length == parent.Length || path[parent.Length] == separator);
    }
}
