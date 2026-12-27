using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class StaticLayoutTests
    {
        /// <summary>Nested folders of scripts with names of all lengths, linked at random.</summary>
        private static DependencyGraph CreateProject(int count, int seed)
        {
            Random random = new(seed);
            DependencyGraph graph = new();
            for (int i = 0; i < count; i++)
            {
                string folder = "Assets";
                for (int depth = i % 5; depth > 0; depth--)
                    folder += "/F" + random.Next(4);
                graph.AddOrGetNode("n" + i, $"{folder}/{new string('W', 3 + random.Next(28))}{i}.cs", NodeKind.Script, null, true);
            }
            for (int i = 0; i < count * 2; i++)
                graph.AddEdge("n" + random.Next(count), "n" + (random.Next(3) == 0 ? 0 : random.Next(count)), EdgeKind.FieldType);
            return graph;
        }

        private static HashSet<string> AllFolders(ProjectMap map)
        {
            HashSet<string> ids = new HashSet<string>();
            Visit(map.Root);
            return ids;

            void Visit(ProjectMap.Folder folder)
            {
                ids.Add(folder.ItemId);
                folder.Children.ForEach(Visit);
            }
        }

        /// <summary>Rectangle of an item with its name, at a zoom where names keep their size on screen.</summary>
        private static (float left, float top, float right, float bottom) Room(MapItem item, ForceLayout.Body body, float zoom)
        {
            float x = body.X * zoom, y = body.Y * zoom;
            if (body.IsBox)
                return (x - body.HalfWidth, y - body.HalfHeight, x + body.HalfWidth, y + body.HalfHeight);
            if (item.IsCluster)
            {
                float radius = item.Radius * zoom, half = Math.Max(radius, item.Label.Length * 3.2f);
                return (x - half, y - radius, x + half, y + radius + 16f);
            }
            float r = item.Radius;
            return (x - r - Math.Max(-item.NameRoom, 0f), y - Math.Max(r, 7f), x + r + Math.Max(item.NameRoom, 0f), y + Math.Max(r, 7f));
        }

        private static void AssertReadable(MapModel model, ForceLayout layout)
        {
            foreach (float zoom in new[] { 1f, StaticLayout.MinNameZoom })
            {
                List<(MapItem i, (float left, float top, float right, float bottom) room)> rooms = model.Items.Select(i => (i, room: Room(i, layout.Get(i.Id), zoom))).ToList();
                for (int a = 0; a < rooms.Count; a++)
                {
                    for (int b = a + 1; b < rooms.Count; b++)
                    {
                        ((float left, float top, float right, float bottom) p, (float left, float top, float right, float bottom) q) = (rooms[a].room, rooms[b].room);
                        Assert.IsFalse(p.left < q.right && q.left < p.right && p.top < q.bottom && q.top < p.bottom,
                            $"{rooms[a].i.Label} and {rooms[b].i.Label} overlap at zoom {zoom}");
                    }
                }
            }
        }

        [TestCase(NodeStyle.Circles, true)]
        [TestCase(NodeStyle.Boxes, true)]
        [TestCase(NodeStyle.Circles, false)]
        public void Map_NothingOverlaps_NothingMoves(NodeStyle style, bool open)
        {
            for (int seed = 0; seed < 4; seed++)
            {
                ProjectMap map = new(CreateProject(400, seed), _ => true);
                HashSet<string> expanded = open ? AllFolders(map) : new HashSet<string> { "dir:Assets", "dir:Assets/F1" };
                (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false,
                    zones: true, nodeStyle: style, physics: false);

                AssertReadable(model, layout);
                Dictionary<string, SavedPosition> before = layout.Snapshot();
                Assert.AreEqual(0f, layout.Step());
                Assert.IsTrue(layout.IsStill);
                Assert.IsTrue(layout.Bodies.All(b => b.X == before[b.Id].X && b.Y == before[b.Id].Y));

                // A zone's rectangle, as outlined, holds none of the other zones' items.
                foreach (MapZone zone in model.Zones)
                {
                    float padding = ForceLayout.ZonePadding + zone.NestedLevels * ForceLayout.ZonePaddingPerLevel;
                    HashSet<string> members = new HashSet<string>(zone.MemberIds);
                    List<(float left, float top, float right, float bottom)> rooms = model.Items.Where(i => members.Contains(i.Id)).Select(i => Room(i, layout.Get(i.Id), 1f)).ToList();
                    float left = rooms.Min(r => r.left) - padding, right = rooms.Max(r => r.right) + padding;
                    float top = rooms.Min(r => r.top) - padding, bottom = rooms.Max(r => r.bottom) + padding;
                    foreach (MapItem other in model.Items.Where(i => !members.Contains(i.Id)))
                    {
                        ForceLayout.Body body = layout.Get(other.Id);
                        Assert.IsFalse(body.X > left && body.X < right && body.Y > top && body.Y < bottom, $"{other.Label} in {zone.Label}");
                    }
                }
            }
        }

        [Test]
        public void Map_KeepsMovedItems_UntilTheItemsChange()
        {
            ProjectMap map = new(CreateProject(60, 1), _ => true);
            HashSet<string> expanded = new HashSet<string> { "dir:Assets" };
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true, physics: false);
            Assert.IsTrue(model.Rearranged);
            layout.Bodies[0].X = 5000f;

            (MapModel same, ForceLayout kept) = MapModelBuilder.FromProjectMap(map, expanded, null, layout.Snapshot(), false, zones: true, physics: false);
            Assert.IsFalse(same.Rearranged);
            Assert.IsTrue(kept.IsStill);
            Assert.AreEqual(5000f, kept.Bodies[0].X);

            expanded.Add("dir:Assets/F1");
            (MapModel opened, ForceLayout again) = MapModelBuilder.FromProjectMap(map, expanded, null, kept.Snapshot(), false, zones: true, physics: false);
            Assert.IsTrue(opened.Rearranged);
            AssertReadable(opened, again);
        }

        [TestCase(NodeStyle.Circles)]
        [TestCase(NodeStyle.Boxes)]
        public void Constellation_ReadsFromLeftToRight(NodeStyle style)
        {
            Neighborhood hood = Neighborhood.Extract(CreateProject(300, 2), "n0", 2, NeighborhoodDirection.Both);
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromNeighborhood(hood, nodeStyle: style, physics: false);

            Assert.Greater(model.Items.Count, 50);
            AssertReadable(model, layout);
            foreach (MapItem item in model.Items.Where(i => !i.IsCenter))
                Assert.AreEqual(item.Side == LinkDirection.Dependents, layout.Get(item.Id).X < 0f, "dependents on the left");
        }

        [Test]
        public void Map_LargeProject_IsPlacedAtOnce()
        {
            ProjectMap map = new(CreateProject(5000, 3), _ => true);
            Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            MapModelBuilder.FromProjectMap(map, AllFolders(map), null, null, false, zones: true, physics: false);
            Assert.Less(watch.ElapsedMilliseconds, 3000);
            Console.WriteLine($"5000 assets placed in {watch.ElapsedMilliseconds} ms");
        }

        [Test]
        public void EmptyMap_DoesNotFail()
        {
            ProjectMap map = new(CreateProject(5, 0), _ => false);
            Assert.AreEqual(0, MapModelBuilder.FromProjectMap(map, new HashSet<string>(), null, null, false, physics: false).layout.Bodies.Count);
        }
    }
}
