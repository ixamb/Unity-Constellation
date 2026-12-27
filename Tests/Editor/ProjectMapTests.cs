using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ProjectMapTests
    {
        private static DependencyGraph CreateGraph()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("scene", "Assets/Game/Scenes/Arena.unity", NodeKind.Scene, null, true);
            graph.AddOrGetNode("player", "Assets/Game/Prefabs/Player.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("enemy", "Assets/Game/Prefabs/Enemy.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("health", "Assets/Scripts/Health.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("old", "Assets/Scripts/Old.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("pkg", "Packages/com.x/Runtime/Thing.cs", NodeKind.Script, null, false);
            graph.AddOrGetNode("missing", "(missing guid)", NodeKind.Missing, null, false);

            graph.AddEdge("scene", "player", EdgeKind.PrefabInstance);
            graph.AddEdge("scene", "enemy", EdgeKind.PrefabInstance);
            graph.AddEdge("player", "health", EdgeKind.UsesScript);
            graph.AddEdge("enemy", "health", EdgeKind.UsesScript);
            graph.AddEdge("health", "pkg", EdgeKind.FieldType);
            graph.AddEdge("enemy", "missing", EdgeKind.References);
            return graph;
        }

        private static ProjectMap CreateMap(DependencyGraph graph) =>
            new ProjectMap(graph, n => n.InScope || n.Kind == NodeKind.Missing, new[] { "old" });

        [Test]
        public void Folders_CountAssetsAndUnused()
        {
            ProjectMap map = CreateMap(CreateGraph());

            Assert.AreEqual(6, map.AssetCount, "the out-of-scope package script is excluded");
            CollectionAssert.AreEquivalent(new[] { "Assets", ProjectMap.UnresolvedFolder }, map.Root.Children.Select(f => f.Path));

            ProjectMap.Folder assets = map.GetFolder("Assets");
            Assert.AreEqual(5, assets.TotalCount);
            Assert.AreEqual(1, assets.UnusedCount);
            Assert.AreEqual(2, assets.Composition[NodeKind.Prefab]);
            Assert.AreEqual(2, assets.Composition[NodeKind.Script]);
            Assert.AreEqual(3, map.GetFolder("Assets/Game").TotalCount);
            Assert.AreSame(map.GetFolder("Assets/Game"), map.GetFolder("Assets/Game/Prefabs").Parent);
        }

        [Test]
        public void Only_KeepsOneGroupAtTheTopLevel()
        {
            DependencyGraph graph = CreateGraph();
            graph.AddOrGetNode("other", "Assets/Game/PrefabsOld/Other.prefab", NodeKind.Prefab, null, true);
            ProjectMap map = new ProjectMap(graph, n => n.InScope, only: "Assets/Game");

            Assert.AreEqual(4, map.AssetCount);
            CollectionAssert.AreEqual(new[] { "Assets/Game" }, map.Root.Children.Select(f => f.Path));
            HashSet<string> expanded = new HashSet<string> { "dir:Assets/Game", "dir:Assets/Game/Scenes" };
            List<ProjectMap.Item> visible = map.GetVisibleItems(expanded);
            CollectionAssert.AreEquivalent(new[] { "dir:Assets/Game/Prefabs", "dir:Assets/Game/PrefabsOld", "scene" }, visible.Select(i => i.Id));
            Assert.AreEqual(1, map.AggregateLinks(visible).Count, "links leaving the group are dropped");
            Assert.AreEqual("Assets/Game", map.GetOpenFolders(expanded)[0].Path, "no zone for the folders above");

            map = new ProjectMap(graph, n => n.InScope, only: "Assets/Game/Prefabs");
            Assert.AreEqual(2, map.AssetCount, "a folder whose name merely starts the same is left out");
            Assert.AreEqual(0, new ProjectMap(graph, n => n.InScope, only: "Gone").AssetCount);
        }

        [Test]
        public void Collapsed_AggregatesLinksBetweenClusters()
        {
            ProjectMap map = CreateMap(CreateGraph());
            List<ProjectMap.Item> visible = map.GetVisibleItems(new HashSet<string> { "dir:Assets" });

            CollectionAssert.AreEquivalent(new[] { "dir:Assets/Game", "dir:Assets/Scripts", "dir:" + ProjectMap.UnresolvedFolder },
                visible.Select(i => i.Id));

            List<ProjectMap.Link> links = map.AggregateLinks(visible);
            Assert.AreEqual(2, links.Count, "scene→prefab links are internal to Game and dropped");
            ProjectMap.Link gameToScripts = links.Single(l => l.From == "dir:Assets/Game" && l.To == "dir:Assets/Scripts");
            Assert.AreEqual(2, gameToScripts.Count);
            Assert.AreEqual(EdgeKind.UsesScript, gameToScripts.Kinds);
            Assert.IsTrue(links.Any(l => l.To == "dir:" + ProjectMap.UnresolvedFolder));
        }

        [Test]
        public void Expanded_ShowsStarsAndSubfolders()
        {
            ProjectMap map = CreateMap(CreateGraph());
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/Game", "dir:Assets/Game/Prefabs" };
            List<ProjectMap.Item> visible = map.GetVisibleItems(expanded);
            List<string> ids = visible.Select(i => i.Id).ToList();

            CollectionAssert.Contains(ids, "player");
            CollectionAssert.Contains(ids, "enemy");
            CollectionAssert.Contains(ids, "dir:Assets/Game/Scenes");
            CollectionAssert.DoesNotContain(ids, "dir:Assets/Game");

            List<ProjectMap.Link> links = map.AggregateLinks(visible);
            Assert.IsTrue(links.Any(l => l.From == "dir:Assets/Game/Scenes" && l.To == "player" && l.Count == 1));
            Assert.AreEqual(2, links.Count(l => l.To == "dir:Assets/Scripts"));

            ProjectMap.Item player = visible.Single(i => i.Id == "player");
            Assert.AreEqual(ProjectMap.ItemType.Star, player.Type);
            Assert.AreEqual("Assets/Game/Prefabs", player.Parent.Path);
        }

        [Test]
        public void EdgeFilter_IsApplied()
        {
            ProjectMap map = CreateMap(CreateGraph());
            List<ProjectMap.Item> visible = map.GetVisibleItems(new HashSet<string> { "dir:Assets" });
            List<ProjectMap.Link> links = map.AggregateLinks(visible, edge => !edge.Has(EdgeKind.UsesScript));
            Assert.IsFalse(links.Any(l => l.To == "dir:Assets/Scripts"));
        }

        [Test]
        public void LargeFolder_IsGroupedByKind()
        {
            DependencyGraph graph = new DependencyGraph();
            for (int i = 0; i < ProjectMap.MaxDirectStars + 10; i++)
                graph.AddOrGetNode("t" + i, $"Assets/Art/T{i}.png", NodeKind.Texture, null, true);
            graph.AddOrGetNode("m", "Assets/Art/M.mat", NodeKind.Material, null, true);
            graph.AddEdge("m", "t3", EdgeKind.References);
            ProjectMap map = new ProjectMap(graph, n => true);

            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/Art" };
            List<ProjectMap.Item> visible = map.GetVisibleItems(expanded);
            string textures = ProjectMap.GetKindGroupId(map.GetFolder("Assets/Art"), NodeKind.Texture);
            string materials = ProjectMap.GetKindGroupId(map.GetFolder("Assets/Art"), NodeKind.Material);
            CollectionAssert.AreEquivalent(new[] { materials, textures }, visible.Select(i => i.Id));
            Assert.AreEqual(ProjectMap.MaxDirectStars + 10, visible.Single(i => i.Id == textures).Count);
            Assert.AreEqual(textures, map.GetItemIdOf(graph.Nodes.First(n => n.Id == "t3"), visible.Select(i => i.Id).ToList()));
            Assert.AreEqual(1, map.AggregateLinks(visible).Single().Count);

            expanded.Add(materials);
            CollectionAssert.Contains(map.GetVisibleItems(expanded).Select(i => i.Id).ToList(), "m");
        }

        [Test]
        public void Layout_KeepsSizedBodiesApart()
        {
            string[] ids = new[] { "a", "b", "c" };
            ForceLayout layout = new ForceLayout(ids, new[] { ("a", "b"), ("b", "c") },
                size: id => id == "b" ? 60f : 10f,
                initialPosition: id => (0f, 0f));
            layout.Settle(2000);

            ForceLayout.Body a = layout.Get("a");
            ForceLayout.Body b = layout.Get("b");
            float distance = (float)System.Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
            Assert.Greater(distance, 70f, "bodies do not overlap their sizes");
        }

        [Test]
        public void Layout_IsDeterministic()
        {
            ForceLayout first = Build();
            ForceLayout second = Build();
            foreach (ForceLayout.Body body in first.Bodies)
            {
                Assert.AreEqual(body.X, second.Get(body.Id).X);
                Assert.AreEqual(body.Y, second.Get(body.Id).Y);
            }

            return;

            ForceLayout Build()
            {
                ForceLayout layout = new ForceLayout(new[] { "x", "y", "z", "w" }, new[] { ("x", "y"), ("y", "z") });
                layout.Settle(300);
                return layout;
            }
        }
    
        [Test]
        public void CustomGrouping_BuildsClustersFromGroupPaths()
        {
            DependencyGraph graph = CreateGraph();
            Dictionary<string, string> assemblyOf = new Dictionary<string, string>
            {
                { "health", "Game.Runtime/Combat" },
                { "old", "Game.Legacy" },
            };
            ProjectMap map = new(graph, n => assemblyOf.ContainsKey(n.Id), null, n => assemblyOf[n.Id]);

            Assert.AreEqual(2, map.AssetCount);
            CollectionAssert.AreEqual(new[] { "Game.Legacy", "Game.Runtime" }, map.Root.Children.Select(f => f.Path));
            Assert.AreEqual("Game.Runtime/Combat", map.GetFolderOf(graph.Nodes.First(n => n.Id == "health")).Path);

            List<ProjectMap.Item> collapsed = map.GetVisibleItems(new HashSet<string>());
            CollectionAssert.AreEquivalent(new[] { "dir:Game.Legacy", "dir:Game.Runtime" }, collapsed.Select(i => i.Id));
            Assert.AreEqual(0, map.AggregateLinks(collapsed).Count, "links to assets outside the map are ignored");
        }
    
        private static float NearestNeighborDistance(ForceLayout layout, bool average)
        {
            float total = 0f, min = float.MaxValue;
            foreach (ForceLayout.Body a in layout.Bodies)
            {
                float nearest = float.MaxValue;
                foreach (ForceLayout.Body b in layout.Bodies)
                {
                    if (a == b)
                        continue;
                    float dx = a.X - b.X, dy = a.Y - b.Y;
                    nearest = System.Math.Min(nearest, (float)System.Math.Sqrt(dx * dx + dy * dy));
                }
                total += nearest;
                min = System.Math.Min(min, nearest);
            }
            return average ? total / layout.Bodies.Count : min;
        }

        private static ForceLayout BuildStar(int leaves)
        {
            // One hub linked to every leaf, plus a few links between leaves: the crowded case.
            List<string> ids = new List<string> { "hub" };
            List<(string, string)> links = new List<(string, string)>();
            for (int i = 0; i < leaves; i++)
            {
                ids.Add("n" + i);
                links.Add(("hub", "n" + i));
                if (i % 5 == 0 && i > 0)
                    links.Add(("n" + i, "n" + (i - 1)));
            }
            ForceLayout layout = new(ids, links, pinnedId: "hub");
            layout.Settle(1500);
            return layout;
        }

        [Test]
        public void Layout_SpacingDoesNotShrinkWithSize()
        {
            ForceLayout small = BuildStar(20);
            ForceLayout large = BuildStar(300);

            float smallSpacing = NearestNeighborDistance(small, average: true);
            float largeSpacing = NearestNeighborDistance(large, average: true);
            Assert.Greater(largeSpacing, smallSpacing * 0.6f, $"average spacing {largeSpacing} vs {smallSpacing}");
            Assert.Greater(NearestNeighborDistance(large, average: false), large.MinSpacing * 0.6f, "no two stars on top of each other");
            Assert.Less(large.EffectiveGravity, small.EffectiveGravity);
        }
    
        [Test]
        public void Layout_CoolsDownToACompleteStop()
        {
            ForceLayout layout = BuildStar(200);
            int steps = 0;
            while (!layout.IsStill && steps < 2000)
            {
                layout.Step();
                steps++;
            }
            Assert.IsTrue(layout.IsStill, "the simulation stops by itself");

            Dictionary<string, SavedPosition> before = layout.Snapshot();
            for (int i = 0; i < 100; i++)
                Assert.AreEqual(0f, layout.Step(), "no trembling once still");
            foreach (ForceLayout.Body body in layout.Bodies)
                Assert.AreEqual(before[body.Id].X, body.X);
        }

        [Test]
        public void Layout_DragDoesNotStartAChainReaction()
        {
            ForceLayout layout = BuildStar(150);
            while (!layout.IsStill)
                layout.Step();
            Dictionary<string, SavedPosition> before = layout.Snapshot();

            // Drag one leaf by a few pixels over a few frames, as the view does, then release.
            ForceLayout.Body dragged = layout.Get("n10");
            dragged.Pinned = true;
            for (int frame = 0; frame < 10; frame++)
            {
                dragged.X += 1f;
                layout.AlphaTarget = 0.12f;
                layout.Reheat(0.12f);
                layout.Step();
            }
            layout.AlphaTarget = 0f;

            int steps = 0;
            while (!layout.IsStill && steps < 1000)
            {
                layout.Step();
                steps++;
            }
            Assert.IsTrue(layout.IsStill, $"still after {steps} steps");

            float largestMove = 0f;
            foreach (ForceLayout.Body body in layout.Bodies)
            {
                if (body == dragged)
                    continue;
                float dx = body.X - before[body.Id].X, dy = body.Y - before[body.Id].Y;
                largestMove = System.Math.Max(largestMove, (float)System.Math.Sqrt(dx * dx + dy * dy));
            }
            Assert.Less(largestMove, 30f, "a 10 px nudge only moves the others a little");
        }

        [Test]
        public void Layout_RestoredLayoutStartsCool()
        {
            ForceLayout layout = BuildStar(50);
            Dictionary<string, SavedPosition> saved = layout.Snapshot();
            List<string> ids = layout.Bodies.Select(b => b.Id).ToList();
            ForceLayout restored = new(ids, ids.Skip(1).Select(id => ("hub", id)),
                initialPosition: id => (saved[id].X, saved[id].Y), pinnedId: "hub");
            restored.SetAlpha(0.1f);
            restored.Settle(1000);

            foreach (ForceLayout.Body body in restored.Bodies)
            {
                float dx = body.X - saved[body.Id].X, dy = body.Y - saved[body.Id].Y;
                Assert.Less(System.Math.Sqrt(dx * dx + dy * dy), 40.0, body.Id + " stays roughly where it was");
            }
        }
    }
}
