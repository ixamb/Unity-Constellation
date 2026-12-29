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
    }
}
