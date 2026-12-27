using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    /// <summary>What the constellation tells beyond the links: hidden links, path to the center, build inclusion.</summary>
    public class ConstellationInsightTests
    {
        // e2 → e1 → center → b → c → d, and center → b2 (code link)
        private static DependencyGraph CreateChain()
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in new[] { "center", "b", "c", "d", "e1", "e2", "b2" })
                graph.AddOrGetNode(id, $"Assets/{id}.prefab", NodeKind.Prefab, null, true);
            graph.AddEdge("center", "b", EdgeKind.References);
            graph.AddEdge("b", "c", EdgeKind.References);
            graph.AddEdge("c", "d", EdgeKind.References);
            graph.AddEdge("e1", "center", EdgeKind.References);
            graph.AddEdge("e2", "e1", EdgeKind.References);
            graph.AddEdge("center", "b2", EdgeKind.FieldType);
            return graph;
        }

        [Test]
        public void HiddenLinks_CountWhatTheDepthLeavesOut()
        {
            Neighborhood hood = Neighborhood.Extract(CreateChain(), "center", 1, NeighborhoodDirection.Both);
            Assert.AreEqual(0, hood.GetHiddenLinks("center"));
            Assert.AreEqual(1, hood.GetHiddenLinks("b"), "b → c is beyond the depth");
            Assert.AreEqual(1, hood.GetHiddenLinks("e1"), "e2 → e1 is beyond the depth");
            Assert.AreEqual(0, hood.GetHiddenLinks("b2"));

            Neighborhood deeper = Neighborhood.Extract(CreateChain(), "center", 2, NeighborhoodDirection.Both);
            Assert.AreEqual(0, deeper.GetHiddenLinks("b"));
            Assert.AreEqual(1, deeper.GetHiddenLinks("c"));
            Assert.AreEqual(0, deeper.GetHiddenLinks("e2"));
        }

        [Test]
        public void HiddenLinks_FollowTheDirectionAndTheFilters()
        {
            // Dependencies only: what uses the center is not explored, so not "hidden" either.
            Neighborhood down = Neighborhood.Extract(CreateChain(), "center", 1, NeighborhoodDirection.Dependencies);
            Assert.AreEqual(0, down.GetHiddenLinks("center"));
            Assert.AreEqual(1, down.GetHiddenLinks("b"));

            // A filtered-out link is neither shown nor counted.
            Neighborhood assetsOnly = Neighborhood.Extract(CreateChain(), "center", 1, NeighborhoodDirection.Both,
                edge => (edge.Kinds & EdgeKind.References) != 0);
            Assert.IsFalse(assetsOnly.Contains("b2"));
            Assert.AreEqual(0, assetsOnly.GetHiddenLinks("center"));

            // A filtered-out node neither.
            Neighborhood noC = Neighborhood.Extract(CreateChain(), "center", 1, NeighborhoodDirection.Both, null, n => n.Id != "c");
            Assert.AreEqual(0, noC.GetHiddenLinks("b"));
        }

        [Test]
        public void PathToCenter_FollowsTheRingsOnTheSameSide()
        {
            Neighborhood hood = Neighborhood.Extract(CreateChain(), "center", 3, NeighborhoodDirection.Both);
            (MapModel model, _) = MapModelBuilder.FromNeighborhood(hood);

            HashSet<string> nodes = new HashSet<string>();
            HashSet<MapLink> links = new HashSet<MapLink>();
            model.CollectPathToCenter("d", nodes, links);
            CollectionAssert.AreEquivalent(new[] { "d", "c", "b", "center" }, nodes);
            CollectionAssert.AreEquivalent(new[] { "c→d", "b→c", "center→b" }, links.Select(l => $"{l.From}→{l.To}"));

            nodes.Clear();
            links.Clear();
            model.CollectPathToCenter("e2", nodes, links);
            CollectionAssert.AreEquivalent(new[] { "e2", "e1", "center" }, nodes);

            nodes.Clear();
            model.CollectPathToCenter("center", nodes, links);
            Assert.IsEmpty(nodes, "nothing to explain for the center");
        }

        [Test]
        public void PathToCenter_KeepsEveryShortestChain()
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in new[] { "center", "a", "b", "leaf" })
                graph.AddOrGetNode(id, $"Assets/{id}.asset", NodeKind.ScriptableObject, null, true);
            graph.AddEdge("center", "a", EdgeKind.References);
            graph.AddEdge("center", "b", EdgeKind.References);
            graph.AddEdge("a", "leaf", EdgeKind.References);
            graph.AddEdge("b", "leaf", EdgeKind.References);
            (MapModel model, _) = MapModelBuilder.FromNeighborhood(Neighborhood.Extract(graph, "center", 2, NeighborhoodDirection.Both));
            HashSet<string> nodes = new HashSet<string>();
            HashSet<MapLink> links = new HashSet<MapLink>();
            model.CollectPathToCenter("leaf", nodes, links);
            CollectionAssert.AreEquivalent(new[] { "leaf", "a", "b", "center" }, nodes);
            Assert.AreEqual(4, links.Count);
        }

        private static DependencyGraph CreateProject()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("main", "Assets/Scenes/Main.unity", NodeKind.Scene, null, true);
            graph.AddOrGetNode("level", "Assets/Prefabs/Level.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("player", "Assets/Prefabs/Player.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("skin", "Assets/Art/Skin.mat", NodeKind.Material, null, true);
            graph.AddOrGetNode("old", "Assets/Art/Old.mat", NodeKind.Material, null, true);
            graph.AddOrGetNode("icon", "Assets/Resources/Icon.png", NodeKind.Texture, null, true);
            graph.AddOrGetNode("loaded", "Assets/Art/Loaded.png", NodeKind.Texture, null, true);
            graph.AddOrGetNode("move", "Assets/Scripts/Move.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("tool", "Assets/Editor/Tool.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("settings", "ProjectSettings/TagManager.asset", NodeKind.Settings, null, true);
            graph.AddEdge("main", "level", EdgeKind.PrefabInstance);
            graph.AddEdge("level", "player", EdgeKind.PrefabInstance);
            graph.AddEdge("player", "skin", EdgeKind.References);
            graph.AddEdge("player", "move", EdgeKind.UsesScript);
            graph.AddEdge("move", "loaded", EdgeKind.SoftReference); // loaded by name: code does not pull it in
            graph.AddEdge("tool", "old", EdgeKind.References);
            return graph;
        }

        [Test]
        public void Build_FollowsSerializedLinksFromTheRoots()
        {
            DependencyGraph graph = CreateProject();
            BuildAnalysis build = new BuildAnalysis(graph, new[] { ("main", "scene in build"), ("icon", "Resources folder") });

            Assert.AreEqual((true, "scene in build"), (Status("main").Included, Status("main").Reason));
            Assert.AreEqual("used by scene in build Main.unity", Status("level").Reason);
            Assert.AreEqual("scene in build Main.unity → Level.prefab", Status("player").Reason);
            Assert.AreEqual("scene in build Main.unity → Level.prefab → Player.prefab", Status("skin").Reason);
            Assert.AreEqual((true, "Resources folder"), (Status("icon").Included, Status("icon").Reason));
            Assert.IsFalse(Status("old").Included, "only referenced by editor code");
            Assert.IsFalse(Status("loaded").Included, "a soft reference does not pull an asset in");
            Assert.IsFalse(Status("settings").Known);
            return;

            BuildStatus Status(string id) => build.GetStatus(graph.TryGetNode(id, out Node node) ? node : null);
        }

        [Test]
        public void Build_ScriptsDependOnTheirAssembly()
        {
            DependencyGraph graph = CreateProject();
            BuildAnalysis byPath = new BuildAnalysis(graph, new[] { ("main", "scene in build") });
            graph.TryGetNode("move", out Node move);
            graph.TryGetNode("tool", out Node tool);
            Assert.AreEqual((true, "compiled into the player"), (byPath.GetStatus(move).Included, byPath.GetStatus(move).Reason));
            Assert.AreEqual((false, "editor-only code"), (byPath.GetStatus(tool).Included, byPath.GetStatus(tool).Reason));

            BuildAnalysis byAssembly = new BuildAnalysis(graph, new[] { ("main", "scene in build") }, node => node.Id == "tool");
            Assert.IsFalse(byAssembly.GetStatus(move).Included);
            Assert.IsTrue(byAssembly.GetStatus(tool).Included);
        }

        [Test]
        public void Build_LongChainsAreShortened()
        {
            DependencyGraph graph = new DependencyGraph();
            for (int i = 0; i < 7; i++)
                graph.AddOrGetNode("n" + i, $"Assets/N{i}.prefab", NodeKind.Prefab, null, true);
            for (int i = 0; i < 6; i++)
                graph.AddEdge("n" + i, "n" + (i + 1), EdgeKind.PrefabInstance);
            BuildAnalysis build = new BuildAnalysis(graph, new[] { ("n0", "AssetBundle \"world\"") });
            graph.TryGetNode("n6", out Node last);
            Assert.AreEqual("AssetBundle \"world\" N0.prefab → … → N3.prefab → N4.prefab → N5.prefab", build.GetStatus(last).Reason);
        }

        [Test]
        public void Model_CarriesDepthHiddenLinksAndBuild()
        {
            DependencyGraph graph = CreateProject();
            BuildAnalysis build = new BuildAnalysis(graph, new[] { ("main", "scene in build") });
            Neighborhood hood = Neighborhood.Extract(graph, "level", 1, NeighborhoodDirection.Both);
            (MapModel model, _) = MapModelBuilder.FromNeighborhood(hood, buildStatusOf: build.GetStatus);

            MapItem player = model.Items.Single(i => i.Id == "player");
            Assert.AreEqual((1, (LinkDirection?)LinkDirection.Dependencies, 2), (player.Depth, player.Side, player.HiddenLinks));
            Assert.IsTrue(player.Build.Included);
            StringAssert.Contains("+2 links not shown · double-click to recenter on it", player.Info);
            StringAssert.Contains("In build: scene in build Main.unity → Level.prefab", player.Info);

            MapItem level = model.Items.Single(i => i.Id == "level");
            Assert.AreEqual((0, (LinkDirection?)null), (level.Depth, level.Side));
            Assert.AreEqual(0, level.HiddenLinks);
        }
    }
}
