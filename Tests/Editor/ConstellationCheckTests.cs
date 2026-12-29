using System.Collections.Generic;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ConstellationCheckTests
    {
        [Test]
        public void Describe_ListsBrokenRules_RulesThatCheckNothing_AndMissingReferences()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("save", "Assets/Core/Save.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("menu", "Assets/UI/Menu.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("gone", "(missing gone)", NodeKind.Missing, null, false);
            graph.AddEdge("save", "menu", EdgeKind.FieldType);
            graph.AddEdge("menu", "gone", EdgeKind.References);
            RuleReport report = ArchitectureRules.Check(graph, new[]
            {
                new ArchitectureRule { from = "Assets/Core", to = "Assets/UI" },
                new ArchitectureRule { from = "Assets/Core", to = "Assets/Gui" },
            }, _ => null);

            List<string> all = ConstellationCheck.Describe(graph, report, includeMissing: true);
            Assert.AreEqual(3, all.Count, string.Join("\n", all));
            StringAssert.StartsWith("Broken rule \"Assets/Core must not depend on Assets/UI\": Assets/Core/Save.cs → Assets/UI/Menu.cs", all[0]);
            StringAssert.Contains("\"Assets/Gui\" not found", all[1]);
            StringAssert.StartsWith("Missing reference: Assets/UI/Menu.cs → ", all[2]);

            Assert.AreEqual(2, ConstellationCheck.Describe(graph, report, includeMissing: false).Count);

            graph.TryGetEdge("save", "menu", out Edge broken);
            graph.TryGetEdge("menu", "gone", out Edge missing);
            string[] ignored = { IgnoredDiagnostic.BrokenRule(graph, report.Violations[broken], broken).key, IgnoredDiagnostic.Missing(graph, missing).key };
            StringAssert.Contains("\"Assets/Gui\" not found", string.Join("\n", ConstellationCheck.Describe(graph, report, true, ignored)));
            Assert.AreEqual(1, ConstellationCheck.Describe(graph, report, true, ignored).Count, "only the rule that checks nothing is left");

            Assert.IsEmpty(ConstellationCheck.Describe(new DependencyGraph(), new RuleReport(), includeMissing: true));
        }
    }
}
