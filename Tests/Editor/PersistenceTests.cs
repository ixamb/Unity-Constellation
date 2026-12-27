using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class PersistenceTests
    {
        private static IndexSnapshot CreateSnapshot()
        {
            IndexSnapshot snapshot = new IndexSnapshot
            {
                Scope = ScanScope.AssetsAndPackages,
                ScanTime = new DateTime(2026, 12, 6, 10, 30, 0, DateTimeKind.Local),
                ScanDuration = TimeSpan.FromSeconds(2.5),
                YamlFilesParsed = 12,
                BinaryFilesSkipped = 1,
                PackagesStamp = 42,
                CodeLinksPending = true,
            };
            snapshot.AddressableGuids.Add("player");
            snapshot.Stamps["Assets/Scenes/Arena.unity"] = 123456789L;

            DependencyGraph graph = snapshot.Graph;
            graph.AddOrGetNode("scene", "Assets/Scenes/Arena.unity", NodeKind.Scene, "SceneAsset", true);
            graph.AddOrGetNode("player", "Assets/Prefabs/Player.prefab", NodeKind.Prefab, "GameObject", true);
            graph.AddOrGetNode("health", "Assets/Scripts/Health.cs", NodeKind.Script, "MonoScript", true).ClassName = "Game.Health";
            graph.AddOrGetNode("pkg", "Packages/com.x/Thing.cs", NodeKind.Script, null, false);

            graph.AddEdge("scene", "player", EdgeKind.References | EdgeKind.PrefabInstance,
                new LinkDetail(EdgeKind.PrefabInstance, "Player", null, null));
            graph.AddEdge("scene", "player", EdgeKind.References,
                new LinkDetail(EdgeKind.References, "GameSystems", "Spawner", "prefab", isOverride: true));
            graph.AddEdge("player", "health", EdgeKind.UsesScript, new LinkDetail(EdgeKind.UsesScript, "Player", "Health", null));
            graph.AddEdge("health", "pkg", EdgeKind.FieldType, LinkDetail.FromText(EdgeKind.FieldType, "Health.thing (Thing)"));
            return snapshot;
        }

        private static IndexSnapshot RoundTrip(IndexSnapshot snapshot)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                IndexSerializer.Write(stream, snapshot);
                stream.Position = 0;
                return IndexSerializer.Read(stream);
            }
        }

        [Test]
        public void Serializer_RoundTripsEverything()
        {
            IndexSnapshot original = CreateSnapshot();
            IndexSnapshot copy = RoundTrip(original);

            Assert.AreEqual(original.Scope, copy.Scope);
            Assert.AreEqual(original.ScanTime, copy.ScanTime);
            Assert.AreEqual(original.ScanDuration, copy.ScanDuration);
            Assert.AreEqual(12, copy.YamlFilesParsed);
            Assert.AreEqual(1, copy.BinaryFilesSkipped);
            Assert.AreEqual(42, copy.PackagesStamp);
            Assert.IsTrue(copy.CodeLinksPending);
            CollectionAssert.AreEquivalent(original.AddressableGuids, copy.AddressableGuids);
            CollectionAssert.AreEquivalent(original.Stamps, copy.Stamps);

            Assert.AreEqual(original.Graph.NodeCount, copy.Graph.NodeCount);
            Assert.AreEqual(original.Graph.EdgeCount, copy.Graph.EdgeCount);
            Assert.IsTrue(copy.Graph.TryGetNode("health", out Node health));
            Assert.AreEqual("Game.Health", health.ClassName);
            Assert.AreEqual(NodeKind.Script, health.Kind);
            Assert.IsTrue(copy.Graph.TryGetNode("pkg", out Node package));
            Assert.IsFalse(package.InScope);
            Assert.IsNull(package.TypeName);

            Assert.IsTrue(copy.Graph.TryGetEdge("scene", "player", out Edge edge));
            Assert.AreEqual(EdgeKind.References | EdgeKind.PrefabInstance, edge.Kinds);
            CollectionAssert.AreEqual(
                original.Graph.Edges.Single(e => e.SourceId == "scene").Details.Select(d => d.ToString()),
                edge.Details.Select(d => d.ToString()));
            Assert.IsTrue(edge.Details[1].IsOverride);
            Assert.AreEqual("Health.thing (Thing)", copy.Graph.GetOutgoing("health")[0].Details[0].ToString());
        }

        [Test]
        public void Serializer_KeepsDroppedDetailCount()
        {
            IndexSnapshot snapshot = new IndexSnapshot();
            snapshot.Graph.AddOrGetNode("a", "Assets/a", NodeKind.Prefab, null, true);
            snapshot.Graph.AddOrGetNode("b", "Assets/b", NodeKind.Material, null, true);
            for (int i = 0; i < Edge.MaxDetails + 7; i++)
                snapshot.Graph.AddEdge("a", "b", EdgeKind.References, new LinkDetail(EdgeKind.References, "Obj" + i, "Renderer", "m_Materials"));

            Edge edge = RoundTrip(snapshot).Graph.GetOutgoing("a").Single();
            Assert.AreEqual(Edge.MaxDetails, edge.Details.Count);
            Assert.AreEqual(7, edge.DroppedDetails);
        }

        [Test]
        public void Serializer_RepeatedStringsAreStoredOnce()
        {
            IndexSnapshot snapshot = new IndexSnapshot();
            snapshot.Graph.AddOrGetNode("a", "Assets/a", NodeKind.Prefab, null, true);
            snapshot.Graph.AddOrGetNode("b", "Assets/b", NodeKind.Material, null, true);
            string longName = new string('x', 1000);
            for (int i = 0; i < 50; i++)
                snapshot.Graph.AddEdge("a", "b", EdgeKind.References, new LinkDetail(EdgeKind.References, "Obj" + i, longName, "field"));

            using (MemoryStream stream = new MemoryStream())
            {
                IndexSerializer.Write(stream, snapshot);
                Assert.Less(stream.Length, 3000);
            }
        }

        [Test]
        public void Serializer_RejectsOtherOrDamagedData()
        {
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Read(new MemoryStream(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 })));
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Read(new MemoryStream()));

            byte[] bytes;
            using (MemoryStream stream = new MemoryStream())
            {
                IndexSerializer.Write(stream, CreateSnapshot());
                bytes = stream.ToArray();
            }
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Read(new MemoryStream(bytes, 0, bytes.Length / 2)));

            bytes[4] = 99; // format version
            Assert.Throws<InvalidDataException>(() => IndexSerializer.Read(new MemoryStream(bytes)));
        }

        [Test]
        public void Stamps_FindChangedAddedAndDeleted()
        {
            Dictionary<string, long> before = new Dictionary<string, long> { { "Assets/a", 1 }, { "Assets/b", 2 }, { "Assets/c", 3 } };
            Dictionary<string, long> now = new Dictionary<string, long> { { "Assets/a", 1 }, { "Assets/b", 5 }, { "Assets/d", 4 } };
            (List<string> changed, List<string> deleted) = StampComparer.Compare(before, now);
            CollectionAssert.AreEqual(new[] { "Assets/b", "Assets/d" }, changed);
            CollectionAssert.AreEqual(new[] { "Assets/c" }, deleted);
        }

        [Test]
        public void Graph_RemoveKinds_KeepsOtherKindsAndDetails()
        {
            DependencyGraph graph = CreateSnapshot().Graph;
            graph.AddEdge("health", "pkg", EdgeKind.SoftReference, LinkDetail.FromText(EdgeKind.SoftReference, "load"));

            Assert.AreEqual(0, graph.RemoveKinds(EdgeKind.SoftReference));
            Assert.IsTrue(graph.TryGetEdge("health", "pkg", out Edge edge));
            Assert.AreEqual(EdgeKind.FieldType, edge.Kinds);
            Assert.AreEqual(1, edge.Details.Count);

            Assert.AreEqual(1, graph.RemoveKinds(EdgeKind.PrefabInstance | EdgeKind.References, "scene"));
            Assert.IsFalse(graph.TryGetEdge("scene", "player", out _));
            Assert.AreEqual(0, graph.GetIncoming("player").Count);
            Assert.AreEqual(1, graph.GetOutgoing("player").Count, "other sources are untouched");
        }

        [Test]
        public void Graph_RemoveNode_AndDetached()
        {
            DependencyGraph graph = CreateSnapshot().Graph;
            Assert.IsTrue(graph.RemoveNode("health"));
            Assert.IsFalse(graph.TryGetNode("health", out _));
            Assert.AreEqual(0, graph.GetOutgoing("player").Count);
            Assert.AreEqual(1, graph.EdgeCount);

            // "pkg" (out of scope) lost its only link.
            Assert.AreEqual(1, graph.RemoveDetachedNodes(n => !n.InScope));
            Assert.IsFalse(graph.TryGetNode("pkg", out _));
            Assert.IsTrue(graph.TryGetNode("scene", out _));
        }

        [Test]
        public void Node_Relocate_UpdatesPathAndKind()
        {
            DependencyGraph graph = CreateSnapshot().Graph;
            graph.TryGetNode("health", out Node node);
            node.Relocate("(missing health)", NodeKind.Missing, null, false);
            Assert.AreEqual(NodeKind.Missing, node.Kind);
            Assert.IsNull(node.ClassName);
            Assert.IsFalse(node.InScope);
            Assert.AreEqual(1, graph.GetIncoming("health").Count, "links to it are kept");
        }

        [Test]
        public void Layouts_RoundTripAndForgetOldest()
        {
            LayoutStore store = new LayoutStore();
            store.Set("map", new Dictionary<string, SavedPosition> { { "a", new SavedPosition(1, 2, true) } });
            for (int i = 0; i < LayoutStore.MaxLayouts; i++)
            {
                if (i == 10)
                    store.Get("map"); // used recently: kept
                store.Set("center:" + i, new Dictionary<string, SavedPosition> { { "x", new SavedPosition(i, i, false) } });
            }
            Assert.AreEqual(LayoutStore.MaxLayouts, store.Count);
            Assert.IsNotNull(store.Get("map"));
            Assert.IsNull(store.Get("center:0"), "least recently used is dropped");

            LayoutStore copy;
            using (MemoryStream stream = new MemoryStream())
            {
                store.Write(stream);
                stream.Position = 0;
                copy = LayoutStore.Read(stream);
            }
            IReadOnlyDictionary<string, SavedPosition> map = copy.Get("map");
            Assert.AreEqual(2f, map["a"].Y);
            Assert.IsTrue(map["a"].Pinned);
            Assert.AreEqual(LayoutStore.MaxLayouts, copy.Count);

            Assert.AreEqual(0, LayoutStore.Read(new MemoryStream(new byte[] { 9, 9 })).Count);
        }

        [Test]
        public void Layout_RestoreKeepsCenterAndPins()
        {
            DependencyGraph graph = CreateSnapshot().Graph;
            Neighborhood hood = Neighborhood.Extract(graph, "player", 2, NeighborhoodDirection.Both);
            ForceLayout layout = new ForceLayout(hood);
            int restored = layout.Restore(new Dictionary<string, SavedPosition>
            {
                { "player", new SavedPosition(500, 500, false) },
                { "health", new SavedPosition(120, -40, true) },
            });

            Assert.AreEqual(1, restored);
            Assert.AreEqual(0f, layout.Get("player").X, "the center stays in the middle");
            Assert.AreEqual(120f, layout.Get("health").X);
            Assert.IsTrue(layout.Get("health").Pinned);

            layout.Settle(200);
            Assert.AreEqual(120f, layout.Get("health").X, "pinned bodies do not move");
            Assert.IsTrue(layout.Snapshot()["health"].Pinned);
        }
    }
}
