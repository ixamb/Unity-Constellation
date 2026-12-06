using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Collectors;
using Constellation.Editor.Core;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Constellation.Tests.Tests.Editor
{
    public class DependencyGraphTests
    {
        private static DependencyGraph CreateGraph(params string[] ids)
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string id in ids)
                graph.AddOrGetNode(id, $"Assets/{id}.asset", NodeKind.Other, null, true);
            return graph;
        }

        [Test]
        public void AddOrGetNode_ReturnsExistingNode_AndPromotesScope()
        {
            DependencyGraph graph = new DependencyGraph();
            Node first = graph.AddOrGetNode("a", "Packages/p/a.mat", NodeKind.Material, "Material", false);
            Node second = graph.AddOrGetNode("a", "ignored", NodeKind.Other, null, true);

            Assert.AreSame(first, second);
            Assert.AreEqual(1, graph.NodeCount);
            Assert.IsTrue(first.InScope);
            Assert.AreEqual("Packages/p/a.mat", first.Path);
            Assert.AreEqual(NodeKind.Material, first.Kind);
        }

        [Test]
        public void AddEdge_FillsForwardAndReverseIndexes()
        {
            DependencyGraph graph = CreateGraph("scene", "prefab", "script");
            graph.AddEdge("scene", "prefab", EdgeKind.References);
            graph.AddEdge("prefab", "script", EdgeKind.UsesScript);

            Assert.AreEqual(2, graph.EdgeCount);
            CollectionAssert.AreEqual(new[] { "prefab" }, graph.GetOutgoing("scene").Select(e => e.TargetId));
            CollectionAssert.AreEqual(new[] { "scene" }, graph.GetIncoming("prefab").Select(e => e.SourceId));
            CollectionAssert.AreEqual(new[] { "prefab" },
                graph.GetEdges("script", LinkDirection.Dependents).Select(e => e.OtherEnd(LinkDirection.Dependents)));
            Assert.IsEmpty(graph.GetIncoming("scene"));
            Assert.IsEmpty(graph.GetOutgoing("script"));
        }

        [Test]
        public void AddEdge_MergesKindsAndIgnoresSelfLinks()
        {
            DependencyGraph graph = CreateGraph("a", "b");

            Edge first = graph.AddEdge("a", "b", EdgeKind.References);
            Edge second = graph.AddEdge("a", "b", EdgeKind.PrefabInstance);

            Assert.AreSame(first, second);
            Assert.IsNull(graph.AddEdge("a", "a", EdgeKind.References));
            Assert.AreEqual(1, graph.EdgeCount);
            Assert.AreEqual(1, graph.GetOutgoing("a").Count);
            Assert.AreEqual(EdgeKind.References | EdgeKind.PrefabInstance, first.Kinds);
            Assert.IsTrue(first.Has(EdgeKind.PrefabInstance));
            Assert.IsFalse(first.Has(EdgeKind.PrefabVariant));
            Assert.IsTrue(graph.TryGetEdge("a", "b", out Edge found));
            Assert.AreSame(first, found);
            Assert.IsFalse(graph.TryGetEdge("b", "a", out _));
        }

        [Test]
        public void AddEdge_DeduplicatesAndCapsDetails()
        {
            DependencyGraph graph = CreateGraph("a", "b");
            LinkDetail detail = new LinkDetail(EdgeKind.References, "Root", "Weapon", "data");
            graph.AddEdge("a", "b", EdgeKind.References, detail);
            Edge edge = graph.AddEdge("a", "b", EdgeKind.References, new LinkDetail(EdgeKind.References, "Root", "Weapon", "data"));
            Assert.AreEqual(1, edge.Details.Count);

            for (int i = 0; i < Edge.MaxDetails + 5; i++)
                graph.AddEdge("a", "b", EdgeKind.References, new LinkDetail(EdgeKind.References, "Root", "List", $"items[{i}]"));

            Assert.AreEqual(Edge.MaxDetails, edge.Details.Count);
            Assert.AreEqual(6, edge.DroppedDetails);
        }

        [Test]
        public void LinkDetail_ToString_IsReadable()
        {
            Assert.AreEqual("Player › Weapon.data", new LinkDetail(EdgeKind.References, "Player", "Weapon", "data").ToString());
            Assert.AreEqual("Player › Health (script)", new LinkDetail(EdgeKind.UsesScript, "Player", "Health", null).ToString());
            Assert.AreEqual("Player (prefab instance)", new LinkDetail(EdgeKind.PrefabInstance, "Player", null, null).ToString());
            Assert.AreEqual("Enemy › override weapon", new LinkDetail(EdgeKind.References, "Enemy", null, "weapon", true).ToString());
        }

        [Test]
        public void AddEdge_RejectsUnknownNodes()
        {
            DependencyGraph graph = CreateGraph("a");
            Assert.Throws<KeyNotFoundException>(() => graph.AddEdge("a", "missing", EdgeKind.References));
            Assert.Throws<KeyNotFoundException>(() => graph.AddEdge("missing", "a", EdgeKind.References));
        }

        [Test]
        public void Queries_OnUnknownOrNullId_ReturnEmpty()
        {
            DependencyGraph graph = CreateGraph("a");
            Assert.IsEmpty(graph.GetOutgoing("missing"));
            Assert.IsEmpty(graph.GetIncoming(null));
            Assert.IsFalse(graph.TryGetNode(null, out _));
        }

        [Test]
        public void Graph_SupportsCycles()
        {
            DependencyGraph graph = CreateGraph("a", "b");
            graph.AddEdge("a", "b", EdgeKind.References);
            graph.AddEdge("b", "a", EdgeKind.References);

            Assert.AreEqual("a", graph.GetOutgoing("b")[0].TargetId);
            Assert.AreEqual("b", graph.GetIncoming("a")[0].SourceId);
        }

        [TestCase("Assets/Main.unity", null, NodeKind.Scene)]
        [TestCase("Assets/Player.prefab", typeof(GameObject), NodeKind.Prefab)]
        [TestCase("Assets/Hero.fbx", typeof(GameObject), NodeKind.Model)]
        [TestCase("Assets/Player.cs", typeof(MonoScript), NodeKind.Script)]
        [TestCase("Assets/Lit.shadergraph", null, NodeKind.Shader)]
        [TestCase("Assets/Wall.mat", typeof(Material), NodeKind.Material)]
        [TestCase("Assets/Wall.png", typeof(Texture2D), NodeKind.Texture)]
        [TestCase("Assets/Data.asset", typeof(ScriptableObject), NodeKind.ScriptableObject)]
        [TestCase("Assets/readme.txt", typeof(TextAsset), NodeKind.Other)]
        [TestCase("Assets/unknown.xyz", null, NodeKind.Other)]
        public void AssetClassifier_MapsPathAndType(string path, System.Type type, NodeKind expected)
        {
            Assert.AreEqual(expected, AssetClassifier.Classify(path, type));
        }

        [TestCase("Assets/a.prefab", ScanScope.Assets, true)]
        [TestCase("Packages/com.x/a.prefab", ScanScope.Assets, false)]
        [TestCase("Packages/com.x/a.prefab", ScanScope.AssetsAndPackages, true)]
        [TestCase("Library/unity default resources", ScanScope.AssetsAndPackages, false)]
        [TestCase("Resources/unity_builtin_extra", ScanScope.AssetsAndPackages, false)]
        public void AssetDependencyCollector_Scope(string path, ScanScope scope, bool expected)
        {
            Assert.AreEqual(expected, AssetDependencyCollector.IsInScope(path, scope));
        }

        [TestCase("Assets/Game/Player.prefab", "Player.prefab", ".prefab", "Player")]
        [TestCase("Assets/Game/Archive.tar.gz", "Archive.tar.gz", ".gz", "Archive.tar")]
        [TestCase("Assets/Game/README", "README", "", "README")]
        [TestCase("(unresolved Resources.Load(\"Bosses/<Boss>|\"))", "(unresolved Resources.Load(\"Bosses/<Boss>|\"))", "", "(unresolved Resources.Load(\"Bosses/<Boss>|\"))")]
        [TestCase("(missing guid)", "(missing guid)", "", "(missing guid)")]
        public void NodePaths_NeverThrow(string path, string name, string extension, string withoutExtension)
        {
            Assert.AreEqual(name, NodePaths.GetFileName(path));
            Assert.AreEqual(extension, NodePaths.GetExtension(path));
            Assert.AreEqual(withoutExtension, NodePaths.GetFileNameWithoutExtension(path));
        }

        [Test]
        public void UnusedAnalysis_AcceptsVirtualNodesWithIllegalCharacters()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("script", "Assets/Scripts/Spawner.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("unresolved:Resources:<x>", "(unresolved Resources.Load(\"<x>|\"))", NodeKind.Missing, null, false);
            graph.AddEdge("script", "unresolved:Resources:<x>", EdgeKind.SoftReference);
            Assert.DoesNotThrow(() => UsageAnalysis.FindUnused(graph, node => UsageAnalysis.IsDefaultRoot(node, null)));
        }
    }
}
