using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;
using Vector2 = UnityEngine.Vector2;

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
        private static (float left, float top, float right, float bottom) Room(MapItem item, MapLayout.Body body, float zoom)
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

        private static void AssertReadable(MapModel model, MapLayout layout)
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
        public void Map_NothingOverlaps_AndIsAlwaysTheSame(NodeStyle style, bool open)
        {
            for (int seed = 0; seed < 4; seed++)
            {
                ProjectMap map = new(CreateProject(400, seed), _ => true);
                HashSet<string> expanded = open ? AllFolders(map) : new HashSet<string> { "dir:Assets", "dir:Assets/F1" };
                (MapModel model, MapLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false,
                    zones: true, nodeStyle: style);

                AssertReadable(model, layout);
                MapLayout again = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true, nodeStyle: style).layout;
                CollectionAssert.AreEquivalent(layout.Snapshot(), again.Snapshot());

                // A zone's rectangle, as outlined, holds none of the other zones' items.
                foreach (MapZone zone in model.Zones)
                {
                    float padding = MapLayout.ZonePadding + zone.NestedLevels * MapLayout.ZonePaddingPerLevel;
                    HashSet<string> members = new HashSet<string>(zone.MemberIds);
                    List<(float left, float top, float right, float bottom)> rooms = model.Items.Where(i => members.Contains(i.Id)).Select(i => Room(i, layout.Get(i.Id), 1f)).ToList();
                    float left = rooms.Min(r => r.left) - padding, right = rooms.Max(r => r.right) + padding;
                    float top = rooms.Min(r => r.top) - padding, bottom = rooms.Max(r => r.bottom) + padding;
                    foreach (MapItem other in model.Items.Where(i => !members.Contains(i.Id)))
                    {
                        MapLayout.Body body = layout.Get(other.Id);
                        Assert.IsFalse(body.X > left && body.X < right && body.Y > top && body.Y < bottom, $"{other.Label} in {zone.Label}");
                    }
                }
            }
        }

        [Test]
        public void Map_KeepsItemsInPlace_AndOpensFoldersWhereTheyAre()
        {
            ProjectMap map = new(CreateProject(60, 1), _ => true);
            HashSet<string> expanded = new HashSet<string> { "dir:Assets" };
            (MapModel model, MapLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true);
            Assert.IsTrue(model.Rearranged);
            layout.Bodies[0].X = 5000f;

            (MapModel same, MapLayout kept) = MapModelBuilder.FromProjectMap(map, expanded, null, layout.Snapshot(), false, zones: true);
            Assert.IsFalse(same.Rearranged);
            Assert.AreEqual(5000f, kept.Bodies[0].X);

            expanded.Add("dir:Assets/F1");
            (MapModel opened, MapLayout again) = MapModelBuilder.FromProjectMap(map, expanded, null, kept.Snapshot(), false, zones: true);
            Assert.IsFalse(opened.Rearranged);
            AssertReadable(opened, again);
            List<MapLayout.Body> inside = again.Bodies.Where(b => kept.Get(b.Id) == null).ToList();
            Assert.AreEqual(kept.Get("dir:Assets/F1").X, (inside.Min(b => b.X) + inside.Max(b => b.X)) * 0.5f, 0.1f);
            Assert.AreEqual(kept.Get("dir:Assets/F1").Y, (inside.Min(b => b.Y) + inside.Max(b => b.Y)) * 0.5f, 0.1f);
        }

        [TestCase(NodeStyle.Circles)]
        [TestCase(NodeStyle.Boxes)]
        public void Map_WithMovedItems_MakesRoomForAnOpenedFolder(NodeStyle style)
        {
            for (int seed = 0; seed < 6; seed++)
            {
                ProjectMap map = new(CreateProject(300, seed), _ => true);
                HashSet<string> expanded = new HashSet<string> { "dir:Assets" };
                (MapModel model, MapLayout layout) = Show(null);
                MapLayout.Body moved = layout.Get("dir:Assets/F2"); // on its own, at the far right
                (moved.X, moved.Y, moved.Pinned) = (layout.Bodies.Max(b => b.X) + 900f, 40f, true);

                // Every folder in turn, then all of them closed.
                Random random = new(seed);
                for (int step = 0; step < 12; step++)
                {
                    List<MapItem> closed = model.Items.Where(i => i.IsCluster).ToList();
                    if (closed.Count == 0)
                        break;
                    expanded.Add(closed[random.Next(closed.Count)].Id);
                    Dictionary<string, SavedPosition> before = layout.Snapshot();
                    (model, layout) = Show(before);
                    Assert.IsFalse(model.Rearranged);
                    AssertReadable(model, layout);
                    foreach (MapLayout.Body a in layout.Bodies.Where(b => before.ContainsKey(b.Id)))
                    {
                        foreach (MapLayout.Body b in layout.Bodies.Where(b => before.ContainsKey(b.Id) && before[b.Id].X > before[a.Id].X))
                            Assert.GreaterOrEqual(b.X - a.X, before[b.Id].X - before[a.Id].X - 0.1f, "only moved apart");
                    }
                }

                Dictionary<string, SavedPosition> moves = layout.Snapshot();

                // All at once, from closed folders only.
                expanded = new HashSet<string>();
                (model, layout) = Show(null);
                layout.Bodies[0].Pinned = true;
                expanded = AllFolders(map);
                (model, layout) = Show(layout.Snapshot());
                Assert.IsFalse(model.Rearranged);
                AssertReadable(model, layout);

                expanded = new HashSet<string> { "dir:Assets" };
                (model, layout) = Show(moves);
                AssertReadable(model, layout);
                Assert.IsTrue(layout.Get("dir:Assets/F2").Pinned);

                // The room that was made is there for the next time.
                Dictionary<string, SavedPosition> all = layout.Snapshot();
                expanded.Add("dir:Assets/F2");
                (_, layout) = Show(all);
                Dictionary<string, SavedPosition> first = layout.Snapshot();
                expanded.Remove("dir:Assets/F2");
                (_, layout) = Show(first);
                expanded.Add("dir:Assets/F2");
                (_, layout) = Show(layout.Snapshot());
                foreach (MapLayout.Body body in layout.Bodies)
                    Assert.Less(Vector2.Distance(new Vector2(body.X, body.Y), new Vector2(first[body.Id].X, first[body.Id].Y)), 0.5f);

                (MapModel, MapLayout) Show(IReadOnlyDictionary<string, SavedPosition> previous) =>
                    MapModelBuilder.FromProjectMap(map, expanded, null, previous, false, zones: true, nodeStyle: style);
            }
        }

        [Test]
        public void Map_ItemsMovedInAFolder_AreBackWhenItOpensAgain()
        {
            ProjectMap map = new(CreateProject(60, 1), _ => true);
            HashSet<string> open = new HashSet<string> { "dir:Assets", "dir:Assets/F1" }, closed = new HashSet<string> { "dir:Assets" };
            MapLayout before = MapModelBuilder.FromProjectMap(map, open, null, null, false, zones: true).layout;
            string[] inside = before.Bodies.Select(b => b.Id).Except(MapModelBuilder.FromProjectMap(map, closed, null, null, false).layout.Bodies.Select(b => b.Id)).ToArray();
            MapLayout.Body moved = before.Get(inside[0]);
            (moved.X, moved.Y, moved.Pinned) = (moved.X + 400f, moved.Y + 300f, true);

            // Saved and read again in between, as when the editor restarts.
            Dictionary<string, SavedPosition> saved = MapModelBuilder.FromProjectMap(map, closed, null, before.Snapshot(), false, zones: true).layout.Snapshot();
            saved = MapModelBuilder.FromProjectMap(map, closed, null, saved, false, zones: true).layout.Snapshot();
            MapLayout after = MapModelBuilder.FromProjectMap(map, open, null, saved, false, zones: true).layout;

            Assert.IsTrue(after.Get(inside[0]).Pinned);
            foreach (string id in inside)
            {
                Assert.AreEqual(moved.X - before.Get(id).X, after.Get(inside[0]).X - after.Get(id).X, 0.1f);
                Assert.AreEqual(moved.Y - before.Get(id).Y, after.Get(inside[0]).Y - after.Get(id).Y, 0.1f);
            }
        }

        [Test]
        public void Map_WithMovedItems_PutsNewAssetsAside()
        {
            DependencyGraph graph = CreateProject(60, 1);
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/F1" };
            MapLayout layout = MapModelBuilder.FromProjectMap(new ProjectMap(graph, _ => true), expanded, null, null, false, zones: true).layout;
            layout.Bodies[0].Pinned = true;
            graph.AddOrGetNode("new1", "Assets/F1/New1.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("new2", "Assets/New2.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("new3", "Packages/New/New3.cs", NodeKind.Script, null, true);

            (MapModel model, MapLayout after) = MapModelBuilder.FromProjectMap(new ProjectMap(graph, _ => true), expanded, null, layout.Snapshot(), false, zones: true);
            Assert.IsFalse(model.Rearranged);
            AssertReadable(model, after);
        }

        [Test]
        public void Map_ItemsStartFromTheirCluster_AndGoBackToIt()
        {
            ProjectMap map = new(CreateProject(60, 1), _ => true);
            (MapModel closed, MapLayout closedLayout) = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assets" }, null, null, false);
            (MapModel opened, MapLayout openedLayout) = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assets", "dir:Assets/F1" }, null, null, false);
            Dictionary<string, Vector2> before = Positions(closedLayout), after = Positions(openedLayout);
            List<string> inside = opened.Items.Where(i => !before.ContainsKey(i.Id)).Select(i => i.Id).ToList();
            Assert.IsNotEmpty(inside);

            Dictionary<string, Vector2> opening = MapModelBuilder.GetStartPositions(closed, before, opened);
            foreach (MapItem item in opened.Items)
                Assert.AreEqual(before[inside.Contains(item.Id) ? "dir:Assets/F1" : item.Id], opening[item.Id], item.Label);

            Dictionary<string, Vector2> closing = MapModelBuilder.GetStartPositions(opened, after, closed);
            Vector2 middle = inside.Aggregate(Vector2.zero, (sum, id) => sum + after[id]) / inside.Count;
            Assert.Less(Vector2.Distance(middle, closing["dir:Assets/F1"]), 0.1f);

            static Dictionary<string, Vector2> Positions(MapLayout layout) => layout.Bodies.ToDictionary(b => b.Id, b => new Vector2(b.X, b.Y));
        }

        [TestCase(NodeStyle.Circles)]
        [TestCase(NodeStyle.Boxes)]
        public void Constellation_ReadsFromLeftToRight(NodeStyle style)
        {
            Neighborhood hood = Neighborhood.Extract(CreateProject(300, 2), "n0", 2, NeighborhoodDirection.Both);
            (MapModel model, MapLayout layout) = MapModelBuilder.FromNeighborhood(hood, nodeStyle: style);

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
            MapModelBuilder.FromProjectMap(map, AllFolders(map), null, null, false, zones: true);
            Assert.Less(watch.ElapsedMilliseconds, 3000);
            Console.WriteLine($"5000 assets placed in {watch.ElapsedMilliseconds} ms");
        }

        [Test]
        public void EmptyMap_DoesNotFail()
        {
            ProjectMap map = new(CreateProject(5, 0), _ => false);
            Assert.AreEqual(0, MapModelBuilder.FromProjectMap(map, new HashSet<string>(), null, null, false).layout.Bodies.Count);
        }
    }
}
