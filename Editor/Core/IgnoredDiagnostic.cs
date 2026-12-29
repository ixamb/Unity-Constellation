using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Constellation.Editor.Core
{
    /// <summary>A diagnostic the team accepts: left out of the list and of the check in CI. Pure C#.</summary>
    [Serializable]
    public sealed class IgnoredDiagnostic
    {
        public const string RulePrefix = "rule|", MissingPrefix = "missing|", CyclePrefix = "cycle|", ReferencePrefix = "reference|", HubPrefix = "hub|";

        // Written in the shared file, like the prefixes: they must not change.
        public string key;

        /// <summary>For people: in the list, and when reading the file.</summary>
        public string name;

        public static IgnoredDiagnostic Missing(DependencyGraph graph, Edge link) =>
            new() { key = $"{MissingPrefix}{link.SourceId}|{link.TargetId}", name = GetName(graph, link) };

        public static IgnoredDiagnostic BrokenRule(DependencyGraph graph, ArchitectureRule rule, Edge link) =>
            new() { key = $"{RulePrefix}{rule.from}|{rule.to}|{link.SourceId}|{link.TargetId}", name = GetName(graph, link) };

        /// <summary>By its members: once another element joins the loop, it is a new diagnostic.</summary>
        public static IgnoredDiagnostic Cycle(DependencyCycle cycle)
        {
            using MD5 md5 = MD5.Create();
            byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", cycle.Members.Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal))));
            return new IgnoredDiagnostic
            {
                key = CyclePrefix + BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant(),
                name = string.Join(", ", cycle.Members.Take(4).Select(m => m.Name)) + (cycle.Members.Count > 4 ? $"… ({cycle.Members.Count})" : string.Empty),
            };
        }

        public static IgnoredDiagnostic UnusedReference((string from, string to) reference) =>
            new() { key = $"{ReferencePrefix}{reference.from}|{reference.to}", name = $"{reference.from} → {reference.to}" };

        public static IgnoredDiagnostic Hub(Node node) => new() { key = HubPrefix + node.Id, name = node.Name };

        private static string GetName(DependencyGraph graph, Edge link) =>
            $"{(graph.TryGetNode(link.SourceId, out Node source) ? source.Name : link.SourceId)} → {(graph.TryGetNode(link.TargetId, out Node target) ? target.Name : link.TargetId)}";
    }
}
