using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ZoneTests
    {
        private static float Distance((float x, float y) a, (float x, float y) b) =>
            (float)Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));

        [Test]
        public void Outline_SurroundsTheCircles()
        {
            List<(float x, float y, float radius)> circles = new List<(float x, float y, float radius)> { (0f, 0f, 5f), (100f, 0f, 5f), (50f, 80f, 10f), (50f, 30f, 2f) };
            List<(float x, float y)> outline = ZoneOutline.Around(circles);

            foreach ((float x, float y, float radius) in circles)
                Assert.IsTrue(ZoneOutline.Contains(outline, x, y), $"({x}, {y}) inside");
            Assert.IsTrue(ZoneOutline.Contains(outline, -4f, 0f), "the padding of a circle is inside");
            Assert.IsFalse(ZoneOutline.Contains(outline, -6f, 0f));
            Assert.IsFalse(ZoneOutline.Contains(outline, 50f, 95f));
            Assert.Less(outline.Count, circles.Count * 12, "inner points are dropped");
        }

        [Test]
        public void Tab_StraddlesTheTopEdge_AndSlidesOffTheTabsAlreadyPlaced()
        {
            // A wide zone; its parent's outline 12 px further out, as nested outlines are drawn.
            List<(float x, float y)> inner = ZoneOutline.Around(new List<(float, float, float)> { (0f, 100f, 20f), (300f, 140f, 20f) });
            List<(float x, float y)> outer = ZoneOutline.Around(new List<(float, float, float)> { (0f, 100f, 32f), (300f, 140f, 32f) });

            List<(float x, float y, float width, float height)> placed = new List<(float x, float y, float width, float height)>();
            (float x, float y) parent = ZoneOutline.PlaceTab(outer, 60f, 14f, placed);
            float parentTop = ZoneOutline.TopAt(outer, parent.x + 30f).Value;
            Assert.AreEqual(parentTop, parent.y + 7f, 0.01f, "centered on the edge");
            Assert.Less(parent.x + 30f, 60f, "at the highest point: the left end");
            placed.Add((parent.x, parent.y, 60f, 14f));

            (float x, float y) child = ZoneOutline.PlaceTab(inner, 60f, 14f, placed);
            Assert.AreEqual(ZoneOutline.TopAt(inner, child.x + 30f).Value, child.y + 7f, 0.01f);
            bool overlap = child.x < parent.x + 62f && parent.x < child.x + 62f && child.y < parent.y + 16f && parent.y < child.y + 16f;
            Assert.IsFalse(overlap, "slid along its edge, off the parent's tab");
        }

        [Test]
        public void AssemblyFolders_AreMarked_WhenGroupedByFolder()
        {
            ProjectMap map = CreateFolderMap();
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/UI", "dir:Assets/UI/Menus" };
            Dictionary<string, string> asmdefs = new Dictionary<string, string> { ["Assets/UI"] = "Game.UI" };
            MapModel model = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true, assemblyFolders: asmdefs).model;
            CollectionAssert.AreEqual(new string[] { null, "Game.UI", null }, model.Zones.Select(z => z.Assembly));
            StringAssert.Contains("Assembly definition: Game.UI", model.Zones[1].Info);

            Assert.AreEqual("Game.UI", model.Zones[1].AssemblyBadge, "named otherwise than its folder: the assembly is shown");
            Assert.AreEqual("asm", MapModelBuilder.GetAssemblyBadge("Core", "Core"), "named after its folder: just marked");
            Assert.Greater(MapModelBuilder.GetZoneLabelSize("UI", "Game.UI").width, MapModelBuilder.GetZoneLabelSize("UI", "asm").width);
            Assert.Greater(MapModelBuilder.GetZoneLabelSize("UI", "asm").width, MapModelBuilder.GetZoneLabelSize("UI").width, "room for the badge");

            // Collapsed, the folder is a cluster: marked too.
            MapModel collapsed = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assets" }, null, null, false,
                assemblyFolders: asmdefs).model;
            MapItem ui = collapsed.Items.Single(i => i.Id == "dir:Assets/UI");
            Assert.AreEqual(("Game.UI", "Game.UI"), (ui.Assembly, ui.AssemblyBadge));
            StringAssert.Contains("Assembly definition: Game.UI", ui.Info);
            Assert.IsTrue(collapsed.Items.Where(i => i.Id != ui.Id).All(i => i.Assembly == null));
        }

        [Test]
        public void Outline_OfOneCircleIsAPolygonAroundIt()
        {
            List<(float x, float y)> outline = ZoneOutline.Around(new List<(float, float, float)> { (10f, 10f, 20f) });
            Assert.AreEqual(12, outline.Count);
            Assert.IsTrue(ZoneOutline.Contains(outline, 25f, 10f));
            Assert.IsFalse(ZoneOutline.Contains(outline, 31f, 10f));
        }

        [TestCase("Game.UI.Menu", "Game.UI")]
        [TestCase("Game.Menu+Item", "Game")]
        [TestCase("Menu", "")]
        [TestCase("Menu+Item", "")]
        [TestCase(null, null)]
        public void Namespaces_FromFullTypeNames(string fullName, string expected)
        {
            Assert.AreEqual(expected, CodeNamespaces.GetNamespace(fullName));
        }

        [Test]
        public void Namespaces_BuildMapLevels()
        {
            DependencyGraph graph = new DependencyGraph();
            Node menu = graph.AddOrGetNode("menu", "Assets/Scripts/Menu.cs", NodeKind.Script, null, true);
            Node global = graph.AddOrGetNode("global", "Assets/Scripts/Global.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("unknown", "Assets/Scripts/Unknown.cs", NodeKind.Script, null, true);
            menu.ClassName = "Game.UI.Menu";
            global.ClassName = "Global";

            ProjectMap map = new ProjectMap(graph, _ => true, null, CodeNamespaces.GetGroupPath);
            Assert.AreSame(map.GetFolder("Game"), map.GetFolder("Game/UI").Parent);
            Assert.AreEqual(1, map.GetFolder(CodeNamespaces.GlobalNamespace).TotalCount);
            Assert.AreEqual(1, map.GetFolder(CodeNamespaces.Unresolved).TotalCount);
            Assert.AreEqual("Game.UI", CodeNamespaces.FromGroupPath("Game/UI"));
            Assert.AreEqual("Namespace Game.UI", MapModelBuilder.GetGroupTitle(map.GetFolder("Game/UI"), MapGrouping.Namespaces));
        }

        /// <summary>
        /// Many collapsed folders of very different sizes, linked: the project map at its start. Returns the pairs of
        /// clusters whose drawn discs (ring included) touch, at zoom 1.
        /// </summary>
        internal static List<string> FindClusterCollisions(int seed, int folders)
        {
            Random random = new Random(seed);
            DependencyGraph graph = new DependencyGraph();
            List<string> ids = new List<string>();
            for (int f = 0; f < folders; f++)
            {
                int count = random.Next(3) == 0 ? random.Next(80, 400) : random.Next(1, 30);
                for (int i = 0; i < count; i++)
                {
                    string id = $"f{f}/a{i}";
                    graph.AddOrGetNode(id, $"Assets/Folder{f}/Asset{i}.prefab", NodeKind.Prefab, null, true);
                    ids.Add(id);
                }
            }
            for (int k = 0; k < ids.Count / 4; k++)
                graph.AddEdge(ids[random.Next(ids.Count)], ids[random.Next(ids.Count)], EdgeKind.References);
            ProjectMap map = new ProjectMap(graph, n => n.InScope);
            (MapModel model, MapLayout layout) = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assets" }, null, null, false);

            List<MapItem> clusters = model.Items.Where(i => i.IsCluster).ToList();
            List<string> collisions = new List<string>();
            for (int a = 0; a < clusters.Count; a++)
            {
                for (int b = a + 1; b < clusters.Count; b++)
                {
                    MapLayout.Body first = layout.Get(clusters[a].Id), second = layout.Get(clusters[b].Id);
                    float distance = Distance((first.X, first.Y), (second.X, second.Y));
                    float touching = MapModelBuilder.GetClusterDrawnRadius(clusters[a].Radius) + MapModelBuilder.GetClusterDrawnRadius(clusters[b].Radius);
                    if (distance < touching)
                        collisions.Add($"{clusters[a].Label} × {clusters[b].Label} ({touching - distance:0} overlap)");
                }
            }
            return collisions;
        }

        [Test]
        public void Clusters_ManyAndLarge_DoNotCollide()
        {
            List<string> failures = new List<string>();
            foreach (int seed in new[] { 1, 2, 3 })
            {
                List<string> collisions = FindClusterCollisions(seed, 40);
                if (collisions.Count > 0)
                    failures.Add($"seed {seed}: {collisions.Count} ({string.Join(", ", collisions.Take(3))})");
            }
            CollectionAssert.IsEmpty(failures);
        }

        private static ProjectMap CreateFolderMap()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("menu", "Assets/UI/Menus/Main.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("pause", "Assets/UI/Menus/Pause.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("hud", "Assets/UI/Hud.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("player", "Assets/Game/Player.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("enemy", "Assets/Game/Enemy.prefab", NodeKind.Prefab, null, true);
            graph.AddEdge("hud", "player", EdgeKind.References);
            return new ProjectMap(graph, n => n.InScope);
        }

        [Test]
        public void Zones_ShownWhenEveryScriptIsInOneGroup()
        {
            // A single assembly (or namespace) holding every script: its zone must still be drawn.
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("a", "Assets/Scripts/A.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("b", "Assets/Scripts/B.cs", NodeKind.Script, null, true);
            ProjectMap map = new ProjectMap(graph, _ => true, null, _ => "Assembly-CSharp");
            MapModel model = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assembly-CSharp" },
                null, null, false, grouping: MapGrouping.Assemblies, zones: true).model;

            Assert.AreEqual(1, model.Zones.Count);
            Assert.AreEqual("Assembly-CSharp", model.Zones[0].Label);
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, model.Zones[0].MemberIds);
        }

        [Test]
        public void OpenFolders_AreListedParentsFirst()
        {
            ProjectMap map = CreateFolderMap();
            List<ProjectMap.Folder> open = map.GetOpenFolders(new HashSet<string> { "dir:Assets", "dir:Assets/UI", "dir:Assets/UI/Menus", "dir:Assets/Game/Nope" });
            CollectionAssert.AreEqual(new[] { "Assets", "Assets/UI", "Assets/UI/Menus" }, open.Select(f => f.Path));
        }

        [Test]
        public void Zones_SurroundOpenFolders()
        {
            ProjectMap map = CreateFolderMap();
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/UI", "dir:Assets/UI/Menus" };
            MapModel model = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true).model;

            // "Assets" holds every item and is still outlined.
            CollectionAssert.AreEqual(new[] { "dir:Assets", "dir:Assets/UI", "dir:Assets/UI/Menus" }, model.Zones.Select(z => z.Id));
            MapZone assets = model.Zones[0];
            MapZone ui = model.Zones[1];
            MapZone menus = model.Zones[2];
            Assert.AreEqual("UI", ui.Label);
            Assert.AreEqual(model.Items.Count, assets.MemberIds.Count);
            CollectionAssert.AreEquivalent(new[] { "menu", "pause", "hud" }, ui.MemberIds);
            CollectionAssert.AreEquivalent(new[] { "menu", "pause" }, menus.MemberIds);
            Assert.AreEqual((0, 2), (assets.Depth, assets.NestedLevels));
            Assert.AreEqual((1, 1, "dir:Assets"), (ui.Depth, ui.NestedLevels, ui.ParentId));
            Assert.AreEqual((2, 0, "dir:Assets/UI"), (menus.Depth, menus.NestedLevels, menus.ParentId));

            Assert.IsEmpty(MapModelBuilder.FromProjectMap(map, expanded, null, null, false).model.Zones);
        }

        [Test]
        public void Outline_IsTheHullOfEveryCircle()
        {
            Random random = new Random(5);
            for (int round = 0; round < 20; round++)
            {
                List<(float x, float y, float radius)> circles = Enumerable.Range(0, 1 + round * 10)
                    .Select(_ => ((float)random.NextDouble() * 900f, (float)random.NextDouble() * 500f, 10f + random.Next(4) * 15f)).ToList();
                List<(float x, float y)> points = circles.SelectMany(c => Enumerable.Range(0, 12).Select(i => i * 2.0 * Math.PI / 12)
                    .Select(a => (c.x + (float)Math.Cos(a) * c.radius, c.y + (float)Math.Sin(a) * c.radius))).ToList();
                CollectionAssert.AreEqual(ZoneOutline.ConvexHull(points), ZoneOutline.Around(circles));
            }
        }
    }
}
