using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class NeighborhoodTests
    {
        // settings -> scene -> player -> health.cs
        //                   \-> enemy  -> health.cs
        // boss -(variant)-> enemy
        private static DependencyGraph CreateGraph()
        {
            DependencyGraph graph = new DependencyGraph();
            foreach ((string id, NodeKind kind) in new[]
                     {
                         ("settings", NodeKind.Settings), ("scene", NodeKind.Scene), ("player", NodeKind.Prefab),
                         ("enemy", NodeKind.Prefab), ("boss", NodeKind.Prefab), ("health", NodeKind.Script),
                     })
            {
                graph.AddOrGetNode(id, $"Assets/{id}", kind, null, true);
            }
            graph.AddEdge("settings", "scene", EdgeKind.References);
            graph.AddEdge("scene", "player", EdgeKind.PrefabInstance);
            graph.AddEdge("scene", "enemy", EdgeKind.References);
            graph.AddEdge("player", "health", EdgeKind.UsesScript);
            graph.AddEdge("enemy", "health", EdgeKind.UsesScript);
            graph.AddEdge("boss", "enemy", EdgeKind.PrefabVariant);
            return graph;
        }

        [Test]
        public void Extract_BothWays_KeepsUpstreamAndDownstreamSeparate()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "enemy", 2, NeighborhoodDirection.Both);

            // Downstream: health. Upstream: scene, boss, then settings. Not player (dependency of an upstream node).
            CollectionAssert.AreEquivalent(new[] { "enemy", "health", "scene", "boss", "settings" }, hood.Nodes.Select(n => n.Id));
            Assert.AreEqual(LinkDirection.Dependencies, hood.GetSide("health"));
            Assert.AreEqual(LinkDirection.Dependents, hood.GetSide("settings"));
            Assert.AreEqual(2, hood.GetDepth("settings"));
            Assert.IsNull(hood.GetSide("enemy"));
            Assert.IsFalse(hood.Truncated);
        }

        [Test]
        public void Extract_IncludesCrossLinksBetweenIncludedNodes()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "scene", 2, NeighborhoodDirection.Dependencies);

            CollectionAssert.AreEquivalent(new[] { "scene", "player", "enemy", "health" }, hood.Nodes.Select(n => n.Id));
            Assert.AreEqual(4, hood.Edges.Count); // scene->player, scene->enemy, player->health, enemy->health
        }

        [Test]
        public void Extract_AppliesFiltersAndDepth()
        {
            DependencyGraph graph = CreateGraph();

            Neighborhood onlyPrefabLinks = Neighborhood.Extract(graph, "enemy", 3, NeighborhoodDirection.Both,
                edge => edge.Has(EdgeKind.PrefabVariant));
            CollectionAssert.AreEquivalent(new[] { "enemy", "boss" }, onlyPrefabLinks.Nodes.Select(n => n.Id));

            Neighborhood noScripts = Neighborhood.Extract(graph, "scene", 3, NeighborhoodDirection.Dependencies,
                nodeFilter: node => node.Kind != NodeKind.Script);
            Assert.IsFalse(noScripts.Contains("health"));

            Neighborhood depthOne = Neighborhood.Extract(graph, "scene", 1, NeighborhoodDirection.Both);
            CollectionAssert.AreEquivalent(new[] { "scene", "player", "enemy", "settings" }, depthOne.Nodes.Select(n => n.Id));
        }

        [Test]
        public void Extract_TruncatesAtMaxNodes()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "scene", 3, NeighborhoodDirection.Both, maxNodes: 3);
            Assert.AreEqual(3, hood.Nodes.Count);
            Assert.IsTrue(hood.Truncated);
        }

        [Test]
        public void Extract_UnknownCenter_ReturnsNull()
        {
            Assert.IsNull(Neighborhood.Extract(CreateGraph(), "nope", 2, NeighborhoodDirection.Both));
        }

        [Test]
        public void Layout_PinsCenter_SeparatesSides_AndSettles()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "enemy", 2, NeighborhoodDirection.Both);
            ForceLayout layout = new ForceLayout(hood);

            ForceLayout.Body center = layout.Get("enemy");
            Assert.IsTrue(center.Pinned);
            Assert.Greater(layout.Get("health").X, 0f, "dependencies start on the right");
            Assert.Less(layout.Get("scene").X, 0f, "dependents start on the left");

            float first = layout.Step();
            for (int i = 0; i < 300; i++)
                layout.Step();
            float last = layout.Step();

            Assert.AreEqual(0f, center.X);
            Assert.AreEqual(0f, center.Y);
            Assert.Less(last, first);
            Assert.Less(last, 0.5f, "the simulation settles");

            foreach (ForceLayout.Body a in layout.Bodies)
            {
                foreach (ForceLayout.Body b in layout.Bodies.Where(b => b != a))
                    Assert.Greater(System.Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)), 10.0, $"{a.Id} and {b.Id} overlap");
            }
        }

        [Test]
        public void Layout_IsDeterministic()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "scene", 2, NeighborhoodDirection.Both);
            ForceLayout first = new ForceLayout(hood);
            ForceLayout second = new ForceLayout(hood);
            first.Settle(100);
            second.Settle(100);

            foreach (ForceLayout.Body body in first.Bodies)
            {
                Assert.AreEqual(body.X, second.Get(body.Id).X);
                Assert.AreEqual(body.Y, second.Get(body.Id).Y);
            }
        }
    }
}
