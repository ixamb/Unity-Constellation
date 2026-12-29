using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ProblemAnalysisTests
    {
        private static DependencyGraph CreateGraph(params (string from, string to)[] links)
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in links.SelectMany(l => new[] { l.from, l.to }).Distinct())
                graph.AddOrGetNode(id, $"Assets/{id[0]}/{id}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            foreach ((string from, string to) in links)
                graph.AddEdge(from, to, EdgeKind.FieldType);
            return graph;
        }

        [Test]
        public void Missing_ListsTheLinksToWhatIsGone()
        {
            DependencyGraph graph = CreateGraph(("a", "b"));
            graph.AddOrGetNode("gone", "(missing gone)", NodeKind.Missing, null, false);
            graph.AddEdge("b", "gone", EdgeKind.References);
            graph.AddEdge("a", "gone", EdgeKind.References);
            CollectionAssert.AreEqual(new[] { "a", "b" }, ProblemAnalysis.FindMissing(graph).Select(e => e.SourceId));
        }

        [Test]
        public void Cycles_GroupMembers_AndGiveAShortestLoop()
        {
            // x ⇄ y; a → b → c → d → a with the shortcut c → a; e only hangs from the loop.
            DependencyGraph graph = CreateGraph(("x", "y"), ("y", "x"), ("a", "b"), ("b", "c"), ("c", "d"), ("d", "a"),
                ("c", "a"), ("d", "e"), ("x", "a"));
            List<DependencyCycle> cycles = ProblemAnalysis.FindCycles(graph);

            Assert.AreEqual(2, cycles.Count);
            CollectionAssert.AreEqual(new[] { "x", "y" }, cycles[0].Members.Select(n => n.Id));
            CollectionAssert.AreEqual(new[] { "a", "b", "c", "d" }, cycles[1].Members.Select(n => n.Id));
            CollectionAssert.AreEqual(new[] { "a", "b", "c" }, cycles[1].Links.Select(l => l.SourceId));
            CollectionAssert.AreEqual(new[] { "b", "c", "a" }, cycles[1].Links.Select(l => l.TargetId));
            Assert.IsEmpty(ProblemAnalysis.FindCycles(CreateGraph(("a", "b"), ("b", "c"), ("a", "c"))));

            // One element: its group whole, and nothing that only hangs from it.
            DependencyCycle ofC = ProblemAnalysis.FindCycle(graph, "c");
            Assert.AreEqual(4, ofC.Members.Count);
            Assert.IsNull(ProblemAnalysis.FindCycle(graph, "e"));
            Neighborhood hood = Neighborhood.Extract(graph, "c", int.MaxValue, NeighborhoodDirection.Both, null, n => ofC.Members.Contains(n));
            CollectionAssert.AreEquivalent(new[] { "a", "b", "c", "d" }, hood.Nodes.Select(n => n.Id));
            Assert.AreEqual(5, hood.Edges.Count, "every link of the loops, shortcut included");
        }

        [Test]
        public void Cycles_VeryLongLoop_DoesNotOverflow()
        {
            const int count = 50000;
            DependencyGraph graph = CreateGraph(Enumerable.Range(0, count).Select(i => ("n" + i, "n" + (i + 1) % count)).ToArray());
            Assert.AreEqual(count, ProblemAnalysis.FindCycles(graph).Single().Links.Count);
        }

        [Test]
        public void UnusedReferences_IgnoreUsedAndUnscannedAssemblies()
        {
            DependencyGraph graph = CreateGraph(("a1", "b1"), ("a1", "a2"), ("c1", "c2"));
            List<(string from, string to)> unused = ProblemAnalysis.FindUnusedReferences(graph, n => n.Id.Substring(0, 1),
                new[] { ("a", "b"), ("a", "c"), ("b", "a"), ("a", "package") });
            CollectionAssert.AreEqual(new[] { ("a", "c"), ("b", "a") }, unused);
        }

        [Test]
        public void Hubs_CountLinksWithCodeOnly()
        {
            DependencyGraph graph = CreateGraph(("hub", "a"), ("b", "hub"), ("c", "hub"));
            graph.AddOrGetNode("scene", "Assets/S.unity", NodeKind.Scene, null, true);
            graph.AddEdge("scene", "hub", EdgeKind.UsesScript);
            graph.AddEdge("scene", "a", EdgeKind.UsesScript);
            (Node node, int uses, int usedBy) = ProblemAnalysis.FindHubs(graph, 3).Single();
            Assert.AreEqual(("hub", 1, 2), (node.Id, uses, usedBy));
            Assert.IsEmpty(ProblemAnalysis.FindHubs(graph, 4));
            Assert.IsEmpty(ProblemAnalysis.FindHubs(graph, 3, new[] { "hub" }), "an entry point");
        }

        [Test]
        public void Hubs_AreUsedAndUseALot()
        {
            (string, string)[] users = Enumerable.Range(0, 20).Select(i => ($"u{i}", "hub")).ToArray();
            (string, string)[] uses = Enumerable.Range(0, 5).Select(i => ("hub", $"x{i}")).ToArray();
            Assert.IsEmpty(ProblemAnalysis.FindHubs(CreateGraph(users.Concat(uses.Take(4)).ToArray())), "mostly used: a building block");
            Assert.AreEqual("hub", ProblemAnalysis.FindHubs(CreateGraph(users.Concat(uses).ToArray())).Single().node.Id);
        }

        [Test]
        public void IgnoredLoop_IsReportedAgain_WhenAnotherElementJoins()
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in new[] { "a", "b", "c" })
                graph.AddOrGetNode(id, $"Assets/{id}.asset", NodeKind.ScriptableObject, null, true);
            graph.AddEdge("a", "b", EdgeKind.References);
            graph.AddEdge("b", "a", EdgeKind.References);
            string key = IgnoredDiagnostic.Cycle(ProblemAnalysis.FindCycles(graph).Single()).key;
            Assert.AreEqual(key, IgnoredDiagnostic.Cycle(ProblemAnalysis.FindCycles(graph).Single()).key);

            graph.AddEdge("b", "c", EdgeKind.References);
            graph.AddEdge("c", "a", EdgeKind.References);
            Assert.AreNotEqual(key, IgnoredDiagnostic.Cycle(ProblemAnalysis.FindCycles(graph).Single()).key);
        }
    }
}
