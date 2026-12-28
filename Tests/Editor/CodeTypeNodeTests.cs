using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    /// <summary>Code types as nodes: declared per file, asset links moved to the main type and back, map grouping.</summary>
    public class CodeTypeNodeTests
    {
        private const string PlayerSource = @"
namespace Game
{
    /// <summary>What the player is doing.</summary>
    public enum PlayerState { Idle, Run }
    public interface IDamageable { }
    public class Player : UnityEngine.MonoBehaviour, IDamageable { public struct Stats { } }
}";

        /// <summary>Player.prefab uses Player.cs (as Unity records it); Player.cs declares four types.</summary>
        private static DependencyGraph CreateGraph(out Node file)
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("prefab", "Assets/Prefabs/Player.prefab", NodeKind.Prefab, null, true);
            file = graph.AddOrGetNode("file", "Assets/Scripts/Player.cs", NodeKind.Script, "MonoScript", true);
            graph.AddOrGetNode("tools", "Assets/Scripts/Tools.cs", NodeKind.Script, "MonoScript", true);
            graph.AddEdge("prefab", "file", EdgeKind.UsesScript, new LinkDetail(EdgeKind.UsesScript, "Player", "Player", null));

            List<DeclaredCodeType> declared = CSharpDeclarationReader.Read(PlayerSource);
            file.ClassName = CodeTypeNodes.ChooseMain(file, declared, "Game.Player").FullName;
            CodeTypeNodes.Declare(graph, file, declared);
            graph.TryGetNode("tools", out Node tools);
            List<DeclaredCodeType> toolTypes = CSharpDeclarationReader.Read("static class Tools { }");
            tools.ClassName = CodeTypeNodes.ChooseMain(tools, toolTypes, null).FullName;
            CodeTypeNodes.Declare(graph, tools, toolTypes);
            CodeTypeNodes.UpdateCounts(graph);
            return graph;
        }

        [Test]
        public void Declare_MakesOneNodePerType()
        {
            DependencyGraph graph = CreateGraph(out Node file);
            List<Node> types = CodeTypeNodes.GetTypes(graph, file).OrderBy(n => n.Id).ToList();
            CollectionAssert.AreEqual(
                new[] { "type:Game.IDamageable", "type:Game.Player", "type:Game.Player+Stats", "type:Game.PlayerState" },
                types.Select(t => t.Id));
            Node stats = types[2];
            Assert.AreEqual(("Player.Stats", CodeTypeKind.Struct, "Assets/Scripts/Player.cs", NodeKind.Script),
                (stats.Name, stats.CodeType, stats.Path, stats.Kind));
            Assert.AreEqual(4, file.FileTypeCount);
            Assert.IsTrue(file.IsFileWithTypes);
            Assert.AreEqual(4, stats.FileTypeCount);
            Assert.AreEqual("Game.Player", file.ClassName, "Unity's class is the main type");

            graph.TryGetNode("type:Tools", out Node tools);
            Assert.AreEqual((1, CodeTypeTraits.Static, "static class"), (tools.FileTypeCount, tools.CodeTraits, CodeTypeNodes.Describe(tools)));
        }

        [Test]
        public void Bind_MovesAssetLinksToTheMainType_AndUnbindBack()
        {
            DependencyGraph graph = CreateGraph(out Node file);
            CodeTypeNodes.Bind(graph);
            Assert.IsFalse(graph.TryGetEdge("prefab", "file", out _));
            Assert.IsTrue(graph.TryGetEdge("prefab", "type:Game.Player", out Edge moved));
            Assert.AreEqual(EdgeKind.UsesScript, moved.Kinds);
            Assert.AreEqual("Player", moved.Details.Single().ObjectPath, "details move with the link");
            Assert.IsTrue(graph.TryGetEdge("type:Game.PlayerState", "file", out Edge declared) && declared.Has(EdgeKind.DeclaredIn));

            CodeTypeNodes.Unbind(graph);
            Assert.IsFalse(graph.Nodes.Any(n => n.IsCodeType));
            Assert.IsTrue(graph.TryGetEdge("prefab", "file", out Edge back) && back.Has(EdgeKind.UsesScript));
            Assert.AreEqual(1, back.Details.Count);
            Assert.AreEqual(0, file.FileTypeCount);
        }

        [Test]
        public void PartialType_IsOneNodeNamedAfterItsFile()
        {
            DependencyGraph graph = new DependencyGraph();
            Node a = graph.AddOrGetNode("a", "Assets/Game.Network.cs", NodeKind.Script, null, true);
            Node b = graph.AddOrGetNode("b", "Assets/Game.cs", NodeKind.Script, null, true);
            Node c = graph.AddOrGetNode("c", "Assets/Game.Save.cs", NodeKind.Script, null, true);
            foreach (Node file in new[] { a, b, c })
                CodeTypeNodes.Declare(graph, file, CSharpDeclarationReader.Read("partial class Game { }"));
            graph.TryGetNode("type:Game", out Node game);
            Assert.AreEqual("Assets/Game.cs", game.Path);
            Assert.AreEqual(3, graph.GetOutgoing(game.Id).Count(e => e.Has(EdgeKind.DeclaredIn)));
            Assert.AreSame(b, CodeTypeNodes.GetFile(graph, game));
        }

        [Test]
        public void ProjectMap_GroupsTheTypesOfAFileUnderIt()
        {
            DependencyGraph graph = CreateGraph(out _);
            CodeTypeNodes.Bind(graph);
            ProjectMap map = new ProjectMap(graph, n => n.InScope && !n.IsFileWithTypes);

            ProjectMap.Folder scripts = map.GetFolder("Assets/Scripts");
            CollectionAssert.AreEqual(new[] { "Tools" }, scripts.Assets.Select(n => n.Name), "a file's only type sits in the folder");
            CollectionAssert.AreEqual(new[] { "Assets/Scripts/Player.cs" }, scripts.Children.Select(f => f.Path));
            Assert.AreEqual("Player.cs", scripts.Children[0].Name);
            Assert.AreEqual(4, scripts.Children[0].TotalCount);

            // Collapsed, the file is one cluster: the prefab's link goes to it.
            List<ProjectMap.Item> items = map.GetVisibleItems(new HashSet<string> { "dir:Assets", "dir:Assets/Scripts", "dir:Assets/Prefabs" });
            List<ProjectMap.Link> links = map.AggregateLinks(items);
            Assert.AreEqual(("prefab", "dir:Assets/Scripts/Player.cs"), (links.Single().From, links.Single().To));
        }

        [Test]
        public void Unused_ListsTypesNotFiles_AndAFileInUseKeepsItsTypes()
        {
            DependencyGraph graph = CreateGraph(out _);
            CodeTypeNodes.Bind(graph);
            graph.AddOrGetNode("scene", "Assets/Main.unity", NodeKind.Scene, null, true);
            graph.AddEdge("scene", "prefab", EdgeKind.PrefabInstance);

            List<string> unused = UsageAnalysis.FindUnused(graph, n => n.Id == "scene").Select(u => u.Node.Id).ToList();
            CollectionAssert.AreEquivalent(new[] { "type:Tools" }, unused,
                "Player is used by the prefab, so its file and the other types of the file are; the Tools file is not listed, its type is");
        }

        [Test]
        public void FilesToDelete_AreTheOnesDeclaringAType_AndOnlyInAssets()
        {
            DependencyGraph graph = CreateGraph(out Node file);
            CodeTypeNodes.Bind(graph);
            graph.TryGetNode("type:Game.PlayerState", out Node state);
            graph.TryGetNode("prefab", out Node prefab);
            CollectionAssert.AreEqual(new[] { file.Path }, UsageAnalysis.GetFilesToDelete(graph, state));
            CollectionAssert.AreEqual(new[] { prefab.Path }, UsageAnalysis.GetFilesToDelete(graph, prefab));
            Node noType = graph.AddOrGetNode("info", "Assets/AssemblyInfo.cs", NodeKind.Script, null, true);
            Node package = graph.AddOrGetNode("pkg", "Packages/x/a.mat", NodeKind.Material, null, true);
            Assert.IsEmpty(UsageAnalysis.GetFilesToDelete(graph, noType));
            Assert.IsEmpty(UsageAnalysis.GetFilesToDelete(graph, package));

            Assert.AreEqual(1, UsageAnalysis.CountStillUsed(graph, new[] { file.Path }), "the prefab uses the script");
            Assert.AreEqual(0, UsageAnalysis.CountStillUsed(graph, new[] { file.Path, prefab.Path }));
        }

        [Test]
        public void MoveEdges_MergesIntoExistingLinksAndDropsSelfLinks()
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in new[] { "a", "b", "c" })
                graph.AddOrGetNode(id, "Assets/" + id, NodeKind.Other, null, true);
            graph.AddEdge("a", "b", EdgeKind.References | EdgeKind.FieldType);
            graph.AddEdge("a", "c", EdgeKind.References);
            graph.AddEdge("c", "b", EdgeKind.SoftReference);

            Assert.AreEqual(1, graph.MoveEdges("b", "c", EdgeKind.References | EdgeKind.SoftReference));
            Assert.IsTrue(graph.TryGetEdge("a", "b", out Edge kept) && kept.Kinds == EdgeKind.FieldType, "other kinds stay");
            Assert.IsTrue(graph.TryGetEdge("a", "c", out Edge merged) && merged.Kinds == EdgeKind.References);
            Assert.IsFalse(graph.TryGetEdge("c", "b", out _), "c → b would become c → c: dropped");
        }
    
        [Test]
        public void Serializer_KeepsCodeTypes()
        {
            IndexSnapshot snapshot = new IndexSnapshot();
            DependencyGraph graph = CreateGraph(out Node file);
            CodeTypeNodes.Bind(graph);
            foreach (Node node in graph.Nodes)
            {
                Node copy = snapshot.Graph.AddOrGetNode(node.Id, node.Path, node.Kind, node.TypeName, node.InScope);
                copy.ClassName = node.ClassName;
                copy.CodeType = node.CodeType;
                copy.CodeTraits = node.CodeTraits;
                copy.DisplayName = node.DisplayName;
                copy.FileTypeCount = node.FileTypeCount;
                copy.Summary = node.Summary;
            }
            foreach (Edge edge in graph.Edges)
                snapshot.Graph.AddEdge(edge.SourceId, edge.TargetId, edge.Kinds);

            IndexSnapshot read;
            using (MemoryStream stream = new MemoryStream())
            {
                IndexSerializer.Write(stream, snapshot);
                stream.Position = 0;
                read = IndexSerializer.Read(stream);
            }
            read.Graph.TryGetNode("type:Game.Player+Stats", out Node stats);
            Assert.AreEqual(("Player.Stats", CodeTypeKind.Struct, 4, "Game.Player+Stats"), (stats.Name, stats.CodeType, stats.FileTypeCount, stats.ClassName));
            read.Graph.TryGetNode("type:Tools", out Node tools);
            Assert.AreEqual(CodeTypeTraits.Static, tools.CodeTraits);
            read.Graph.TryGetNode("type:Game.PlayerState", out Node state);
            Assert.AreEqual("What the player is doing.", state.Summary);
            read.Graph.TryGetNode("file", out Node readFile);
            Assert.IsTrue(readFile.IsFileWithTypes);
            Assert.IsTrue(read.Graph.TryGetEdge("type:Game.IDamageable", "file", out Edge declared) && declared.Has(EdgeKind.DeclaredIn));
        }

        [Test]
        public void Constellation_DescribesTheKindOfType_AndBoxesMakeRoomForItsLetter()
        {
            DependencyGraph graph = CreateGraph(out _);
            CodeTypeNodes.Bind(graph);
            graph.TryGetNode("type:Game.Player", out Node player);
            player.Relocate(player.Path, NodeKind.Script, "MonoBehaviour", true);
            player.ClassName = "Game.Player";

            Neighborhood hood = Neighborhood.Extract(graph, "type:Game.Player", 1, NeighborhoodDirection.Both);
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromNeighborhood(hood, nodeStyle: NodeStyle.Boxes);
            MapItem item = model.Items.Single(i => i.Id == "type:Game.Player");
            StringAssert.StartsWith("Player — class (MonoBehaviour)\nGame.Player\nAssets/Scripts/Player.cs (declares 4 types)", item.Info);

            Neighborhood stateHood = Neighborhood.Extract(graph, "type:Game.PlayerState", 1, NeighborhoodDirection.Both);
            MapItem state = MapModelBuilder.FromNeighborhood(stateHood).model.Items.Single(i => i.Id == "type:Game.PlayerState");
            Assert.AreEqual("What the player is doing.", state.DocSummary, "the summary is shown apart, under the details");
            StringAssert.DoesNotContain("What the player", state.Info);
            Assert.IsNull(item.DocSummary, "no doc, no summary");

            NodeCard card = item.Card;
            CollectionAssert.AreEqual(new[] { "class", "MonoBehaviour" }, card.Tags);
            Assert.AreEqual(("Player", "Game.Player", "Assets/Scripts/Player.cs", "declares 4 types", true),
                (card.Title, card.FullName, card.Path, card.PathNote, card.IsCenter));
            Assert.AreEqual((1, 1), (card.Uses.Value, card.UsedBy.Value), "declared in its file · used by the prefab");

            (float plain, _) = MapModelBuilder.GetNodeBoxSize("Player", true);
            Assert.AreEqual(plain + MapModelBuilder.KindBadgeWidth, layout.Get("type:Game.Player").HalfWidth * 2f, 0.01f);
        }

        [Test]
        public void Controls_AreListedApart_FromTheSummaryOfTheView()
        {
            DependencyGraph graph = CreateGraph(out _);
            CodeTypeNodes.Bind(graph);
            Neighborhood hood = Neighborhood.Extract(graph, "type:Game.Player", 1, NeighborhoodDirection.Both);
            MapModel local = MapModelBuilder.FromNeighborhood(hood).model;
            StringAssert.DoesNotContain("Wheel", local.Summary);
            CollectionAssert.Contains(local.Controls, ("help.double_click", "help.double_click.recenter"));

            ProjectMap map = new ProjectMap(graph, n => n.InScope && !n.IsFileWithTypes);
            MapModel project = MapModelBuilder.FromProjectMap(map, new HashSet<string>(), null, null, false).model;
            StringAssert.DoesNotContain("Wheel", project.Summary);
            CollectionAssert.Contains(project.Controls, ("help.right_click", "help.right_click.action"));
            Assert.AreEqual("help.wheel", project.Controls[0].input);
        }
}
}
