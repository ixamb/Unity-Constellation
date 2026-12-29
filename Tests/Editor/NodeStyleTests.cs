using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class NodeStyleTests
    {
        [Test]
        public void EdgeDistance_FollowsTheShape()
        {
            MapLayout layout = new(new[] { "box", "round" }, id => id == "box" ? (40f, 10f) : ((float, float)?)null);
            MapLayout.Body box = layout.Get("box");
            Assert.IsTrue(box.IsBox);
            Assert.IsFalse(layout.Get("round").IsBox);
            Assert.AreEqual(40f, box.EdgeDistance(1f, 0f), 1e-3f);
            Assert.AreEqual(10f, box.EdgeDistance(0f, -1f), 1e-3f);
            Assert.AreEqual(10f / 0.6f, box.EdgeDistance(0.8f, 0.6f), 1e-3f); // through the top side
        }

        private static DependencyGraph CreateGraph()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("player", "Assets/Game/Player.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("enemy", "Assets/Game/Enemy.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("health", "Assets/Scripts/Health.cs", NodeKind.Script, null, true);
            graph.AddEdge("player", "health", EdgeKind.UsesScript);
            graph.AddEdge("enemy", "health", EdgeKind.UsesScript);
            return graph;
        }

        [Test]
        public void ProjectMap_Boxes_ForAssetsOnly()
        {
            ProjectMap map = new ProjectMap(CreateGraph(), n => n.InScope);
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/Game" };
            (MapModel model, MapLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false,
                nodeStyle: NodeStyle.Boxes);
            Assert.AreEqual(NodeStyle.Boxes, model.NodeStyle);
            foreach (MapItem item in model.Items)
            {
                MapLayout.Body body = layout.Get(item.Id);
                Assert.AreEqual(!item.IsCluster, body.IsBox, item.Id);
                if (body.IsBox)
                {
                    (float width, float height) = MapModelBuilder.GetNodeBoxSize(item.Label, item.IsCenter);
                    Assert.AreEqual((width * 0.5f, height * 0.5f), (body.HalfWidth, body.HalfHeight));
                }
            }
            Assert.IsTrue(model.Items.Any(i => i.IsCluster), "the Scripts folder stays a cluster");

            (MapModel circles, MapLayout circleLayout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false);
            Assert.AreEqual(NodeStyle.Circles, circles.NodeStyle);
            Assert.IsFalse(circleLayout.Bodies.Any(b => b.IsBox));
        }

        [Test]
        public void Neighborhood_Boxes_FitTheirNames()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "health", 1, NeighborhoodDirection.Both);
            (MapModel model, MapLayout layout) = MapModelBuilder.FromNeighborhood(hood, nodeStyle: NodeStyle.Boxes);
            MapLayout.Body center = layout.Get("health");
            MapLayout.Body player = layout.Get("player");
            Assert.IsTrue(center.IsBox && player.IsBox);
            Assert.Greater(center.HalfHeight, player.HalfHeight, "the center's name is written larger");
            Assert.Greater(player.HalfWidth * 2f, "Player.prefab".Length * MapModelBuilder.NodeBoxFontSize * 0.5f);
        }

        [Test]
        public void ClusterNames_AreLeftOut_OnlyWhenTheyCoverSomething()
        {
            // Discs of 20 with a name of 60 under each: far apart, then one whose name runs over the next disc or name.
            (UnityEngine.Rect, UnityEngine.Rect) At(float x, float y) => (new(x - 30f, y + 14f, 60f, 14f), new(x - 10f, y - 10f, 20f, 20f));
            CollectionAssert.AreEqual(new[] { 0, 1 }, MapModelBuilder.PickNames(new[] { At(0f, 0f), At(100f, 0f) }, new UnityEngine.Rect[0]));
            CollectionAssert.AreEqual(new[] { 0 }, MapModelBuilder.PickNames(new[] { At(0f, 0f), At(40f, 0f) }, new UnityEngine.Rect[0]));
            CollectionAssert.AreEqual(new[] { 1 }, MapModelBuilder.PickNames(new[] { At(0f, 0f), At(0f, 20f) }, new UnityEngine.Rect[0]));
            CollectionAssert.IsEmpty(MapModelBuilder.PickNames(new[] { At(0f, 0f) }, new[] { new UnityEngine.Rect(20f, 20f, 50f, 5f) }));
        }
    }
}
