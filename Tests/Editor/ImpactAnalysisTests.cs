using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ImpactAnalysisTests
    {
        private static DependencyGraph CreateGraph(params (string from, string to)[] links)
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in links.SelectMany(l => new[] { l.from, l.to }).Distinct())
                graph.AddOrGetNode(id, $"Assets/{id}.prefab", NodeKind.Prefab, null, true);
            foreach ((string from, string to) in links)
                graph.AddEdge(from, to, EdgeKind.References);
            return graph;
        }

        [Test]
        public void Find_FollowsDependentsOnly_ByTheShortestWay()
        {
            // scene → player → weapon → target → texture, and scene → hud → target
            DependencyGraph graph = CreateGraph(("scene", "player"), ("player", "weapon"), ("weapon", "target"),
                ("target", "texture"), ("scene", "hud"), ("hud", "target"), ("other", "texture"));
            List<ImpactedNode> impacted = ImpactAnalysis.Find(graph, "target");

            CollectionAssert.AreEqual(new[] { "hud", "weapon", "player", "scene" }, impacted.Select(n => n.Node.Id));
            CollectionAssert.AreEqual(new[] { 1, 1, 2, 2 }, impacted.Select(n => n.Distance));
            CollectionAssert.AreEqual(new[] { "hud" }, impacted.Single(n => n.Node.Id == "scene").Through.Select(n => n.Id));
            Assert.IsEmpty(impacted[0].Through);
            Assert.AreEqual("hud", impacted.Single(n => n.Node.Id == "scene").Edge.TargetId);
        }

        [Test]
        public void FindPath_IsTheShortestChain_InOneDirection()
        {
            DependencyGraph graph = CreateGraph(("scene", "player"), ("player", "weapon"), ("weapon", "texture"),
                ("scene", "hud"), ("hud", "texture"));
            ImpactedNode path = ImpactAnalysis.FindPath(graph, "scene", "texture");

            Assert.AreEqual(2, path.Distance);
            Assert.AreEqual("hud", path.Edge.TargetId);
            Assert.AreEqual("texture", path.Next.Edge.TargetId);
            Assert.IsNull(path.Next.Next);
            Assert.IsNull(ImpactAnalysis.FindPath(graph, "texture", "scene"), "links are followed forward only");
            Assert.IsNull(ImpactAnalysis.FindPath(graph, "player", "hud"));
        }

        [Test]
        public void Find_StopsOnCycles_AndLeavesTheTargetOut()
        {
            DependencyGraph graph = CreateGraph(("a", "target"), ("b", "a"), ("target", "b"), ("a", "b"));
            CollectionAssert.AreEqual(new[] { "a", "b" }, ImpactAnalysis.Find(graph, "target").Select(n => n.Node.Id));
            Assert.IsEmpty(ImpactAnalysis.Find(CreateGraph(("target", "x")), "target"));
        }
    }
}
