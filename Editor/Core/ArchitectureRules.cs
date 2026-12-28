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
        public static (List<string> folders, List<string> assemblies, List<string> namespaces) GetNames(DependencyGraph graph,
            Func<Node, string> assemblyOf)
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

            foreach (Node node in graph.Nodes.Where(n => n.InScope && (ScanScopes.IsUnderAssets(n.Path) || ScanScopes.IsUnderPackages(n.Path))))
            {
                AddWithParents(folders, node.Path.Substring(0, node.Path.LastIndexOf('/')), '/');
                if (node.Kind != NodeKind.Script)
                    continue;
                AddWithParents(namespaces, CodeNamespaces.GetNamespace(node.ClassName), '.');
                string assembly = assemblyOf(node);
                if (assembly != null && !assembly.StartsWith("(", StringComparison.Ordinal)) // "(no assembly)"
                    assemblies.Add(assembly);
            }
            return (folders.ToList(), assemblies.ToList(), namespaces.ToList());
        }

        private static HashSet<string> Select(DependencyGraph graph, string name, Func<Node, string> assemblyOf)
        {
            name = name.Trim().TrimEnd('/');
            bool isPath = name == "Assets" || name == "Packages" || name.Contains('/');
            bool Matches(Node node)
            {
                if (isPath)
                    return IsInside(node.Path, name, '/');
                return node.Kind == NodeKind.Script
                    && (assemblyOf(node) == name || IsInside(CodeNamespaces.GetNamespace(node.ClassName), name, '.'));
            }
            return new HashSet<string>(graph.Nodes.Where(Matches).Select(n => n.Id), StringComparer.Ordinal);
        }

        private static bool IsInside(string path, string parent, char separator) =>
            path != null && path.StartsWith(parent, StringComparison.Ordinal)
            && (path.Length == parent.Length || path[parent.Length] == separator);
    }
}
