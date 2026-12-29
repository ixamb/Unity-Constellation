using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class NodeStyleTests
    {
        private static void AssertNoBoxOverlap(IEnumerable<ForceLayout.Body> bodies)
        {
            List<ForceLayout.Body> list = bodies.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                for (int j = i + 1; j < list.Count; j++)
                {
                    ForceLayout.Body a = list[i], b = list[j];
                    bool overlap = Math.Abs(a.X - b.X) < a.ExtentX + b.ExtentX && Math.Abs(a.Y - b.Y) < a.ExtentY + b.ExtentY;
                    Assert.IsFalse(overlap, $"{a.Id} and {b.Id} overlap");
                }
            }
        }

        [Test]
        public void EdgeDistance_FollowsTheShape()
        {
            ForceLayout layout = new ForceLayout(new[] { "box", "round" }, Array.Empty<(string, string)>(), size: _ => 6f,
                box: id => id == "box" ? (40f, 10f) : ((float, float)?)null);
            ForceLayout.Body box = layout.Get("box");
            ForceLayout.Body round = layout.Get("round");
            Assert.IsTrue(box.IsBox);
            Assert.IsFalse(round.IsBox);
            Assert.AreEqual(40f, box.EdgeDistance(1f, 0f), 1e-3f);
            Assert.AreEqual(10f, box.EdgeDistance(0f, -1f), 1e-3f);
            Assert.AreEqual(10f / 0.6f, box.EdgeDistance(0.8f, 0.6f), 1e-3f); // through the top side
            Assert.AreEqual(6f, round.EdgeDistance(0.8f, 0.6f), 1e-3f);
            Assert.AreEqual((float)Math.Sqrt(40 * 40 + 10 * 10), box.Reach, 1e-3f);
        }

        [Test]
        public void Boxes_NeverOverlap()
        {
            Random random = new Random(3);
            List<string> ids = Enumerable.Range(0, 40).Select(i => "n" + i).ToList();
            List<(string, string)> links = Enumerable.Range(0, 60).Select(_ => (ids[random.Next(ids.Count)], ids[random.Next(ids.Count)])).ToList();
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 6f, box: id => (20f + id.Length * 12f, 9f));
            layout.Settle(3000);
            AssertNoBoxOverlap(layout.Bodies);
        }

        [Test]
        public void Boxes_InZones_NeverOverlapNorCoverLabels()
        {
            List<string> ids = new List<string>();
            List<LayoutGroup> groups = new List<LayoutGroup>();
            foreach (string top in new[] { "UI", "Gameplay", "Audio" })
            {
                List<string> members = Enumerable.Range(0, 8).Select(i => $"{top}/Element{i}").ToList();
                groups.Add(new LayoutGroup(top, null, members, 50f, 14f));
                ids.AddRange(members);
            }
            List<(string, string)> links = Enumerable.Range(0, ids.Count - 1).Select(i => (ids[i], ids[i + 1])).ToList();
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 6f, box: id => (id.Length * 3f + 7f, 9f));
            layout.SetGroups(groups);
            layout.ArrangeByGroups();
            layout.Settle(3000);

            AssertNoBoxOverlap(layout.Bodies);
            foreach (LayoutGroup group in groups)
            {
                layout.TryGetGroupLabel(group.Id, out float x, out float y, out float w, out float h);
                foreach (ForceLayout.Body body in layout.Bodies)
                {
                    bool covered = Math.Abs(body.X - x) < body.HalfWidth + w && Math.Abs(body.Y - y) < body.HalfHeight + h;
                    Assert.IsFalse(covered, $"{body.Id} covers the label of {group.Id}");
                }
            }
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
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false,
                nodeStyle: NodeStyle.Boxes);
            Assert.AreEqual(NodeStyle.Boxes, model.NodeStyle);
            foreach (MapItem item in model.Items)
            {
                ForceLayout.Body body = layout.Get(item.Id);
                Assert.AreEqual(!item.IsCluster, body.IsBox, item.Id);
                if (body.IsBox)
                {
                    (float width, float height) = MapModelBuilder.GetNodeBoxSize(item.Label, item.IsCenter);
                    Assert.AreEqual((width * 0.5f, height * 0.5f), (body.HalfWidth, body.HalfHeight));
                }
            }
            Assert.IsTrue(model.Items.Any(i => i.IsCluster), "the Scripts folder stays a cluster");

            (MapModel circles, ForceLayout circleLayout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false);
            Assert.AreEqual(NodeStyle.Circles, circles.NodeStyle);
            Assert.IsFalse(circleLayout.Bodies.Any(b => b.IsBox));
        }

        [Test]
        public void Neighborhood_Boxes_FitTheirNames()
        {
            Neighborhood hood = Neighborhood.Extract(CreateGraph(), "health", 1, NeighborhoodDirection.Both);
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromNeighborhood(hood, nodeStyle: NodeStyle.Boxes);
            ForceLayout.Body center = layout.Get("health");
            ForceLayout.Body player = layout.Get("player");
            Assert.IsTrue(center.IsBox && player.IsBox);
            Assert.Greater(center.HalfHeight, player.HalfHeight, "the center's name is written larger");
            Assert.Greater(player.HalfWidth * 2f, "Player.prefab".Length * MapModelBuilder.NodeBoxFontSize * 0.5f);
            layout.Settle(2000);
            AssertNoBoxOverlap(layout.Bodies);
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
