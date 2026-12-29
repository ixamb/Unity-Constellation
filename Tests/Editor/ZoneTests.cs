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
        /// <summary>Bodies of several groups, interleaved on the starting spiral, with links across groups.</summary>
        private static ForceLayout BuildGroupedLayout(int groups, int perGroup, out List<LayoutGroup> declared, bool arrange = false)
        {
            List<string> ids = new List<string>();
            for (int i = 0; i < perGroup; i++)
            {
                for (int g = 0; g < groups; g++)
                    ids.Add($"g{g}/n{i}");
            }
            List<(string, string)> links = new List<(string, string)>();
            for (int i = 0; i + 1 < ids.Count; i += 3)
                links.Add((ids[i], ids[i + 1])); // across groups: they pull the groups together
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 6f);
            declared = Enumerable.Range(0, groups)
                .Select(g => new LayoutGroup($"g{g}", null, ids.Where(id => id.StartsWith($"g{g}/", StringComparison.Ordinal)).ToList()))
                .ToList();
            layout.SetGroups(declared);
            if (arrange)
                layout.ArrangeByGroups();
            return layout;
        }

        private static (float x, float y) Centroid(ForceLayout layout, IEnumerable<string> ids)
        {
            List<ForceLayout.Body> bodies = ids.Select(layout.Get).ToList();
            return (bodies.Average(b => b.X), bodies.Average(b => b.Y));
        }

        private static float Distance((float x, float y) a, (float x, float y) b) =>
            (float)Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));

        [TestCase(3, 15, false)]
        [TestCase(10, 30, false)]
        [TestCase(10, 30, true)]
        [TestCase(20, 5, true)]
        public void Groups_SeparateInterleavedMembers(int groupCount, int perGroup, bool arrange)
        {
            ForceLayout layout = BuildGroupedLayout(groupCount, perGroup, out List<LayoutGroup> groups, arrange);
            layout.Settle(2000);

            // Every body is closer to the center of its own group than to the center of any other group.
            Dictionary<string, (float x, float y)> centers = groups.ToDictionary(g => g.Id, g => Centroid(layout, g.Members));
            int misplaced = 0;
            foreach (LayoutGroup group in groups)
            {
                foreach (string id in group.Members)
                {
                    ForceLayout.Body body = layout.Get(id);
                    float own = Distance((body.X, body.Y), centers[group.Id]);
                    if (centers.Where(c => c.Key != group.Id).Any(c => Distance((body.X, body.Y), c.Value) < own))
                        misplaced++;
                }
            }
            Assert.AreEqual(0, misplaced, "bodies nearer another group's center");
        }

        [TestCase(4, 12, false)]
        [TestCase(10, 30, true)]
        public void Groups_OutlinesDoNotOverlap(int groupCount, int perGroup, bool arrange)
        {
            ForceLayout layout = BuildGroupedLayout(groupCount, perGroup, out List<LayoutGroup> groups, arrange);
            layout.Settle(2000);

            // A body of a group must not fall inside the outline of another group.
            Dictionary<string, List<(float x, float y)>> outlines = groups.ToDictionary(g => g.Id, g => ZoneOutline.Around(
                g.Members.Select(id => layout.Get(id)).Select(b => (b.X, b.Y, b.Size + 4f)).ToList()));
            int intruders = 0;
            foreach (LayoutGroup group in groups)
            {
                foreach (LayoutGroup other in groups.Where(o => o != group))
                    intruders += group.Members.Select(layout.Get).Count(b => ZoneOutline.Contains(outlines[other.Id], b.X, b.Y));
            }
            Assert.AreEqual(0, intruders);
        }

        [Test]
        public void Groups_DirectMembersStayOutOfSubgroups()
        {
            // "UI" holds 8 bodies directly and a subgroup "UI/Menus" of 10 bodies.
            List<string> direct = Enumerable.Range(0, 8).Select(i => $"ui{i}").ToList();
            List<string> nested = Enumerable.Range(0, 10).Select(i => $"menu{i}").ToList();
            List<string> ids = direct.Zip(nested, (a, b) => new[] { a, b }).SelectMany(p => p).Concat(nested.Skip(direct.Count)).ToList();
            ForceLayout layout = new ForceLayout(ids, Array.Empty<(string, string)>(), size: _ => 6f);
            layout.SetGroups(new[]
            {
                new LayoutGroup("UI", null, ids),
                new LayoutGroup("UI/Menus", "UI", nested),
            });
            Assert.AreEqual(2, layout.GroupCount);
            layout.Settle(2000);

            List<(float x, float y)> outline = ZoneOutline.Around(nested.Select(layout.Get).Select(b => (b.X, b.Y, b.Size + 4f)).ToList());
            Assert.AreEqual(0, direct.Select(layout.Get).Count(b => ZoneOutline.Contains(outline, b.X, b.Y)));
        }

        [Test]
        public void Groups_KeepTheUsualSpacing()
        {
            // Zones must not pack stars tighter than the plain layout (labels need room).
            ForceLayout layout = BuildGroupedLayout(4, 12, out _, arrange: true);
            layout.Settle(2000);
            float nearest = layout.Bodies.Average(b => layout.Bodies.Where(o => o != b)
                .Min(o => (float)Math.Sqrt((b.X - o.X) * (b.X - o.X) + (b.Y - o.Y) * (b.Y - o.Y))) - 12f);
            Assert.Greater(nearest, 50f);
        }

        [Test]
        public void Arrange_PutsEachGroupOnItsOwnPatch()
        {
            ForceLayout layout = BuildGroupedLayout(5, 8, out List<LayoutGroup> groups, arrange: true);
            Dictionary<string, List<(float x, float y)>> outlines = groups.ToDictionary(g => g.Id, g => ZoneOutline.Around(
                g.Members.Select(layout.Get).Select(b => (b.X, b.Y, b.Size)).ToList()));
            foreach (LayoutGroup group in groups)
            {
                foreach (LayoutGroup other in groups.Where(o => o != group))
                    Assert.IsFalse(group.Members.Select(layout.Get).Any(b => ZoneOutline.Contains(outlines[other.Id], b.X, b.Y)));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Groups_DraggedOutsiderDoesNotStayInsideAZone(bool nested)
        {
            // Zones "A" and "B" (or "Root/A" and "Root/B"); a body of B is dragged into the middle of A.
            List<string> a = Enumerable.Range(0, 12).Select(i => $"a{i}").ToList();
            List<string> b = Enumerable.Range(0, 12).Select(i => $"b{i}").ToList();
            List<string> ids = a.Concat(b).ToList();
            ForceLayout layout = new ForceLayout(ids, new[] { ("a0", "b0"), ("a3", "b5") }, size: _ => 6f);
            List<LayoutGroup> groups = new List<LayoutGroup>();
            string parent = nested ? "Root" : null;
            if (nested)
                groups.Add(new LayoutGroup("Root", null, ids));
            groups.Add(new LayoutGroup("A", parent, a));
            groups.Add(new LayoutGroup("B", parent, b));
            layout.SetGroups(groups);
            layout.ArrangeByGroups();
            layout.Settle(2000);

            ForceLayout.Body dragged = layout.Get("b3");
            (float x, float y) center = Centroid(layout, a);
            dragged.Pinned = true; // as the view does while (and after) dragging
            dragged.X = center.x;
            dragged.Y = center.y;
            layout.AlphaTarget = 0.12f;
            layout.Reheat(0.12f);
            for (int i = 0; i < 120; i++)
                layout.Step();
            layout.AlphaTarget = 0f;
            layout.Settle(2000);

            Assert.AreEqual((center.x, center.y), (dragged.X, dragged.Y), "a pinned body does not move: the zone does");
            List<(float x, float y)> outline = ZoneOutline.Around(a.Select(layout.Get).Select(body => (body.X, body.Y, body.Size + ForceLayout.ZonePadding)).ToList());
            Assert.IsFalse(ZoneOutline.Contains(outline, dragged.X, dragged.Y), "the zone moved aside");
        }

        /// <summary>Whether two convex outlines overlap: a vertex of one inside the other, or crossing edges.</summary>
        private static bool Overlap(List<(float x, float y)> first, List<(float x, float y)> second)
        {
            if (first.Any(p => ZoneOutline.Contains(second, p.x, p.y)) || second.Any(p => ZoneOutline.Contains(first, p.x, p.y)))
                return true;
            for (int i = 0; i < first.Count; i++)
            {
                (float x, float y) a1 = first[i];
                (float x, float y) a2 = first[(i + 1) % first.Count];
                for (int j = 0; j < second.Count; j++)
                {
                    (float x, float y) b1 = second[j];
                    (float x, float y) b2 = second[(j + 1) % second.Count];
                    float d1 = Cross(b1, b2, a1), d2 = Cross(b1, b2, a2), d3 = Cross(a1, a2, b1), d4 = Cross(a1, a2, b2);
                    if (d1 * d2 < 0f && d3 * d4 < 0f)
                        return true;
                }
            }
            return false;
        }

        private static float Cross((float x, float y) o, (float x, float y) a, (float x, float y) b) =>
            (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);

        [TestCase(false)]
        [TestCase(true)]
        public void Groups_DrawnOutlinesOfNestedZonesDoNotOverlap(bool crossLinks)
        {
            // Two top-level zones, each with two subzones, each with a subzone: outlines are padded per nested level,
            // as the view draws them; sibling outlines must not cross.
            List<LayoutGroup> groups = new List<LayoutGroup>();
            List<string> ids = new List<string>();
            Dictionary<string, int> levels = new Dictionary<string, int>();
            foreach (string top in new[] { "A", "B" })
            {
                List<string> topMembers = new List<string>();
                foreach (string middle in new[] { "1", "2" })
                {
                    List<string> middleMembers = Enumerable.Range(0, 6).Select(i => $"{top}{middle}/n{i}").ToList();
                    List<string> deepMembers = Enumerable.Range(0, 5).Select(i => $"{top}{middle}x/n{i}").ToList();
                    groups.Add(new LayoutGroup($"{top}/{middle}/x", $"{top}/{middle}", deepMembers));
                    groups.Add(new LayoutGroup($"{top}/{middle}", top, middleMembers.Concat(deepMembers).ToList()));
                    levels[$"{top}/{middle}/x"] = 0;
                    levels[$"{top}/{middle}"] = 1;
                    topMembers.AddRange(middleMembers.Concat(deepMembers));
                }
                topMembers.AddRange(Enumerable.Range(0, 4).Select(i => $"{top}/n{i}"));
                groups.Add(new LayoutGroup(top, null, topMembers));
                levels[top] = 2;
                ids.AddRange(topMembers);
            }
            List<(string, string)> links = crossLinks
                ? Enumerable.Range(0, ids.Count / 2).Select(i => (ids[i], ids[ids.Count - 1 - i])).ToList()
                : new List<(string, string)>();
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 6f);
            layout.SetGroups(groups);
            layout.ArrangeByGroups();
            layout.Settle(3000);

            Dictionary<string, LayoutGroup> byId = groups.ToDictionary(g => g.Id);
            Dictionary<string, List<(float x, float y)>> outlines = groups.ToDictionary(g => g.Id, g => ZoneOutline.Around(g.Members.Select(layout.Get)
                .Select(b => (b.X, b.Y, b.Size + ForceLayout.ZonePadding + levels[g.Id] * ForceLayout.ZonePaddingPerLevel)).ToList()));
            List<string> overlaps = new List<string>();
            foreach (LayoutGroup first in groups)
            {
                foreach (LayoutGroup second in groups)
                {
                    if (string.CompareOrdinal(first.Id, second.Id) < 0 && !IsAncestor(first.Id, second.Id) && !IsAncestor(second.Id, first.Id)
                        && Overlap(outlines[first.Id], outlines[second.Id]))
                        overlaps.Add($"{first.Id} × {second.Id}");
                }
            }
            CollectionAssert.IsEmpty(overlaps);
            return;

            bool IsAncestor(string ancestor, string of)
            {
                for (string current = of; current != null; current = byId[current].ParentId)
                {
                    if (current == ancestor)
                        return true;
                }
                return false;
            }
        }

        /// <summary>
        /// A folder tree like a real project's: zones up to six levels deep, of uneven sizes, each with a label and
        /// direct members next to its subzones, links across. Returns the overlapping pairs of outlines, drawn as the
        /// view draws them at zoom 1 (members padded per nested level, labels inside their zone and its ancestors).
        /// </summary>
        internal static List<string> FindDeepOverlaps(int seed, int steps = 3000) => FindDeepOverlaps(seed, steps, null, out _);

        /// <param name="reopen">Run after the first settling, before settling again (pins, restored alpha…).</param>
        /// <param name="growth">How much wider the map got from the first settling to the end (1: same width).</param>
        internal static List<string> FindDeepOverlaps(int seed, int steps, Action<ForceLayout, List<LayoutGroup>> reopen, out float growth)
        {
            Random random = new Random(seed);
            List<LayoutGroup> groups = new List<LayoutGroup>();
            List<string> ids = new List<string>();
            Dictionary<string, int> depthOf = new Dictionary<string, int>();
            Dictionary<string, string> parentOf = new Dictionary<string, string>();

            for (int top = 0; top < 3; top++)
                Build($"T{top}", null, 1);

            List<(string, string)> links = new List<(string, string)>();
            for (int i = 0; i < ids.Count; i++)
                links.Add((ids[i], ids[random.Next(ids.Count)]));
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 4f + (float)random.NextDouble() * 6f);
            layout.SetGroups(groups);
            layout.ArrangeByGroups();
            layout.Settle(steps);
            float before = Span();
            if (reopen != null)
            {
                reopen(layout, groups);
                for (int i = 0; i < steps && !layout.IsStill; i++)
                    layout.Step();
            }
            growth = Span() / Math.Max(before, 1f);

            Dictionary<string, int> nestedLevels = groups.ToDictionary(g => g.Id, g => 0);
            foreach (LayoutGroup group in groups)
            {
                int levels = 0;
                for (string p = group.ParentId; p != null; p = parentOf[p])
                    nestedLevels[p] = Math.Max(nestedLevels[p], ++levels);
            }

            Dictionary<string, List<(float x, float y)>> outlines = new Dictionary<string, List<(float x, float y)>>();
            foreach (LayoutGroup group in groups)
            {
                float padding = ForceLayout.ZonePadding + nestedLevels[group.Id] * ForceLayout.ZonePaddingPerLevel;
                List<(float X, float Y, float)> circles = group.Members.Select(layout.Get).Select(b => (b.X, b.Y, b.Size + padding)).ToList();
                foreach (LayoutGroup owner in groups.Where(o => IsAncestor(group.Id, o.Id)))
                {
                    if (!layout.TryGetGroupLabel(owner.Id, out float x, out float y, out float hw, out float hh))
                        continue;
                    float labelPadding = 4f + (depthOf[owner.Id] - depthOf[group.Id]) * ForceLayout.ZonePaddingPerLevel;
                    circles.Add((x - hw, y - hh, labelPadding));
                    circles.Add((x + hw, y - hh, labelPadding));
                    circles.Add((x - hw, y + hh, labelPadding));
                    circles.Add((x + hw, y + hh, labelPadding));
                }
                outlines[group.Id] = ZoneOutline.Around(circles);
            }

            List<string> overlaps = new List<string>();
            foreach (LayoutGroup first in groups)
            {
                foreach (LayoutGroup second in groups)
                {
                    if (string.CompareOrdinal(first.Id, second.Id) < 0 && !IsAncestor(first.Id, second.Id) && !IsAncestor(second.Id, first.Id)
                        && Overlap(outlines[first.Id], outlines[second.Id]))
                        overlaps.Add($"{first.Id} × {second.Id}");
                }
            }
            return overlaps;

            List<string> Build(string id, string parent, int depth)
            {
                List<string> members = new List<string>();
                int direct = depth == 0 ? 0 : random.Next(depth >= 4 ? 1 : 0, 5);
                for (int i = 0; i < direct; i++)
                    members.Add($"{id}/n{i}");
                ids.AddRange(members);
                int children = depth >= 5 ? 0 : random.Next(depth < 2 ? 2 : 0, depth < 2 ? 4 : 3);
                for (int c = 0; c < children; c++)
                    members.AddRange(Build($"{id}/{(char)('A' + c)}", id, depth + 1));
                if (members.Count == 0)
                {
                    members.Add($"{id}/n0");
                    ids.Add($"{id}/n0");
                }
                if (parent != null || depth > 0)
                {
                    groups.Add(new LayoutGroup(id, parent, members, 20f + id.Length * 5f, 16f));
                    depthOf[id] = depth;
                    parentOf[id] = parent;
                }
                return members;
            }

            float Span()
            {
                (float minX, float minY, float maxX, float maxY) = layout.GetBounds();
                return Math.Max(maxX - minX, maxY - minY);
            }

            bool IsAncestor(string ancestor, string of)
            {
                for (string current = of; current != null; current = parentOf[current])
                {
                    if (current == ancestor)
                        return true;
                }
                return false;
            }
        }

        [Test]
        public void Groups_DeepTrees_OutlinesDoNotOverlap()
        {
            List<string> failures = new List<string>();
            for (int seed = 1; seed <= 8; seed++)
            {
                List<string> overlaps = FindDeepOverlaps(seed);
                if (overlaps.Count > 0)
                    failures.Add($"seed {seed}: {overlaps.Count} ({string.Join(", ", overlaps.Take(4))})");
            }
            CollectionAssert.IsEmpty(failures);
        }

        /// <summary>
        /// As when a saved layout is shown again: bodies pinned where the user dragged them (next to a sibling zone),
        /// the simulation starting nearly cold. The map must not spread out (members marching away from a pinned
        /// one); with one pin, zones must not overlap either (with several, two zones may each hold one: then the
        /// user placed them so).
        /// </summary>
        [TestCase(1)]
        [TestCase(4)]
        public void Groups_DeepTrees_WithPinnedBodies_StayPut_WhenReopened(int pins)
        {
            List<string> failures = new List<string>();
            for (int seed = 1; seed <= 8; seed++)
            {
                List<string> overlaps = FindDeepOverlaps(seed, 3000, (layout, groups) =>
                {
                    // A body dragged near a sibling zone and left pinned there, as a user does.
                    Random random = new Random(seed);
                    foreach (LayoutGroup group in groups.Where(g => g.Id.Count(c => c == '/') >= 2).Take(pins))
                    {
                        LayoutGroup sibling = groups.FirstOrDefault(g => g.ParentId == group.ParentId && g.Id != group.Id);
                        ForceLayout.Body body = layout.Get(group.Members[random.Next(group.Members.Count)]);
                        if (sibling != null)
                        {
                            (float x, float y) target = Centroid(layout, sibling.Members);
                            body.X = (body.X + target.x) * 0.5f;
                            body.Y = (body.Y + target.y) * 0.5f;
                        }
                        body.Pinned = true;
                    }
                    layout.SetAlpha(0.1f);
                }, out float growth);
                if ((pins == 1 && overlaps.Count > 0) || growth > 1.25f)
                    failures.Add($"seed {seed}: growth {growth:0.00}, {overlaps.Count} overlaps ({string.Join(", ", overlaps.Take(3))})");
            }
            CollectionAssert.IsEmpty(failures);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Groups_DoNotDriftWhileANodeIsHeld(bool pinned)
        {
            // Zones of very different sizes, nested, with links across: their forces must cancel out, or the whole
            // map slides away while the user holds a node (the simulation then stays warm).
            Random random = new Random(3);
            List<string> ids = new List<string>();
            List<LayoutGroup> groups = new List<LayoutGroup>();
            int[] sizes = { 40, 5, 18, 2, 60, 9 };
            for (int g = 0; g < sizes.Length; g++)
            {
                List<string> members = Enumerable.Range(0, sizes[g]).Select(i => $"g{g}/n{i}").ToList();
                List<string> nested = members.Take(members.Count / 3).ToList();
                if (nested.Count > 0)
                    groups.Add(new LayoutGroup($"g{g}/sub", $"g{g}", nested));
                groups.Add(new LayoutGroup($"g{g}", null, members));
                ids.AddRange(members);
            }
            List<(string, string)> links = Enumerable.Range(0, ids.Count).Select(i => (ids[i], ids[random.Next(ids.Count)])).ToList();
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 6f);
            layout.SetGroups(groups);
            layout.ArrangeByGroups();
            while (!layout.IsStill)
                layout.Step();

            ForceLayout.Body held = layout.Get("g4/n7");
            held.Pinned = pinned;
            List<ForceLayout.Body> others = layout.Bodies.Where(b => b != held).ToList();
            (float x, float y) before = (others.Average(b => b.X), others.Average(b => b.Y));
            layout.AlphaTarget = 0.12f; // as while dragging
            layout.Reheat(0.12f);
            for (int i = 0; i < 900; i++) // 15 s at 60 frames per second
                layout.Step();
            (float x, float y) after = (others.Average(b => b.X), others.Average(b => b.Y));

            Assert.Less(Distance(before, after), 40f, "the rest of the map slid away");
        }

        [Test]
        public void Arrange_IsCenteredOnTheOrigin()
        {
            ForceLayout layout = BuildGroupedLayout(7, 9, out _, arrange: true);
            Assert.Less(Math.Abs(layout.Bodies.Average(b => b.X)), 0.5f);
            Assert.Less(Math.Abs(layout.Bodies.Average(b => b.Y)), 0.5f);
        }

        /// <summary>Two top-level zones with a subzone each, every zone with a label; settled.</summary>
        private static (ForceLayout layout, List<LayoutGroup> groups) BuildLabelledLayout() => BuildLabelledLayout(5, 6);

        private static (ForceLayout layout, List<LayoutGroup> groups) BuildLabelledLayout(int seed, int nestedCount)
        {
            List<string> ids = new List<string>();
            List<LayoutGroup> groups = new List<LayoutGroup>();
            Random random = new Random(seed);
            foreach (string top in new[] { "UI", "Gameplay" })
            {
                List<string> members = Enumerable.Range(0, 14).Select(i => $"{top}/n{i}").ToList();
                List<string> nested = members.Skip(seed % 5).Take(nestedCount).ToList();
                groups.Add(new LayoutGroup(top, null, members, 60f, 18f));
                groups.Add(new LayoutGroup(top + "/Sub", top, nested, 45f, 18f));
                ids.AddRange(members);
            }
            List<(string, string)> links = Enumerable.Range(0, ids.Count).Select(i => (ids[i], ids[random.Next(ids.Count)])).ToList();
            ForceLayout layout = new ForceLayout(ids, links, size: _ => 6f);
            layout.SetGroups(groups);
            layout.ArrangeByGroups();
            layout.Settle(3000);
            return (layout, groups);
        }

        [Test]
        public void Labels_TakeRoom_AtTheTopOfTheirZone()
        {
            (ForceLayout layout, List<LayoutGroup> groups) = BuildLabelledLayout();
            foreach (LayoutGroup group in groups)
            {
                Assert.IsTrue(layout.TryGetGroupLabel(group.Id, out float x, out float y, out float halfWidth, out float halfHeight));
                List<ForceLayout.Body> members = group.Members.Select(layout.Get).ToList();

                // Nothing overlaps the label.
                foreach (ForceLayout.Body body in layout.Bodies)
                {
                    float dx = Math.Max(Math.Abs(body.X - x) - halfWidth, 0f);
                    float dy = Math.Max(Math.Abs(body.Y - y) - halfHeight, 0f);
                    Assert.Greater(Math.Sqrt(dx * dx + dy * dy), body.Size, $"{body.Id} overlaps the label of {group.Id}");
                }

                // At the top edge of its zone, above its members, and horizontally over them.
                Assert.Less(y, members.Min(b => b.Y), group.Id + ": label above the members");
                float below = members.Min(b => b.Y - b.Size);
                foreach (LayoutGroup child in groups.Where(g => g.ParentId == group.Id))
                {
                    layout.TryGetGroupLabel(child.Id, out _, out float childY, out _, out float childHalfHeight);
                    below = Math.Min(below, childY - childHalfHeight);
                }
                Assert.Less(below - (y + halfHeight), 50f, group.Id + ": label close to what it labels");
                Assert.That(x, Is.InRange(members.Min(b => b.X), members.Max(b => b.X)), group.Id + ": label over the zone");
            }
        }

        [Test]
        public void ParentLabels_StayOutOfTheirSubzones()
        {
            for (int seed = 1; seed <= 8; seed++)
            {
                foreach (int nestedCount in new[] { 3, 6, 9 })
                    AssertParentLabelsOutOfSubzones(seed, nestedCount);
            }
        }

        private static void AssertParentLabelsOutOfSubzones(int seed, int nestedCount)
        {
            (ForceLayout layout, List<LayoutGroup> groups) = BuildLabelledLayout(seed, nestedCount);
            foreach (LayoutGroup child in groups.Where(g => g.ParentId != null))
            {
                // The subzone as drawn: its members with the outline padding, and its own label.
                List<ForceLayout.Body> members = child.Members.Select(layout.Get).ToList();
                float pad = ForceLayout.ZonePadding;
                float minX = members.Min(b => b.X - b.Size - pad), maxX = members.Max(b => b.X + b.Size + pad);
                float minY = members.Min(b => b.Y - b.Size - pad), maxY = members.Max(b => b.Y + b.Size + pad);
                layout.TryGetGroupLabel(child.Id, out float cx, out float cy, out float cw, out float ch);
                minY = Math.Min(minY, cy - ch);

                layout.TryGetGroupLabel(child.ParentId, out float x, out float y, out float w, out float h);
                bool inside = x + w > minX && x - w < maxX && y + h > minY && y - h < maxY;
                Assert.IsFalse(inside, $"seed {seed}, {nestedCount} nested: label of {child.ParentId} inside {child.Id}");
            }
        }

        [Test]
        public void Labels_OfNestedZonesDoNotOverlap()
        {
            (ForceLayout layout, List<LayoutGroup> groups) = BuildLabelledLayout();
            List<(string Id, float x, float y, float w, float h)> boxes = groups.Select(g =>
            {
                layout.TryGetGroupLabel(g.Id, out float x, out float y, out float w, out float h);
                return (g.Id, x, y, w, h);
            }).ToList();
            foreach ((string Id, float x, float y, float w, float h) a in boxes)
            {
                foreach ((string Id, float x, float y, float w, float h) b in boxes.Where(b => string.CompareOrdinal(a.Id, b.Id) < 0))
                {
                    bool overlap = Math.Abs(a.x - b.x) < a.w + b.w && Math.Abs(a.y - b.y) < a.h + b.h;
                    Assert.IsFalse(overlap, $"labels of {a.Id} and {b.Id} overlap");
                }
            }
        }

        [Test]
        public void Labels_DoNotMakeTheMapDrift()
        {
            (ForceLayout layout, _) = BuildLabelledLayout();
            while (!layout.IsStill)
                layout.Step();
            (float x, float y) before = (layout.Bodies.Average(b => b.X), layout.Bodies.Average(b => b.Y));
            layout.AlphaTarget = 0.12f;
            layout.Reheat(0.12f);
            for (int i = 0; i < 900; i++)
                layout.Step();
            (float x, float y) after = (layout.Bodies.Average(b => b.X), layout.Bodies.Average(b => b.Y));
            Assert.Less(Distance(before, after), 20f);
        }

        [Test]
        public void Labels_AbsentWhenNotDeclared()
        {
            ForceLayout layout = BuildGroupedLayout(2, 4, out _);
            Assert.IsFalse(layout.TryGetGroupLabel("g0", out _, out _, out _, out _));
            Assert.IsFalse(layout.TryGetGroupLabel("nope", out _, out _, out _, out _));
        }

        [Test]
        public void Groups_StillCoolDown()
        {
            ForceLayout layout = BuildGroupedLayout(3, 10, out _);
            for (int i = 0; i < 1000 && !layout.IsStill; i++)
                layout.Step();
            Assert.IsTrue(layout.IsStill);
        }

        [Test]
        public void Groups_UnknownMembersAndParentsAreIgnored()
        {
            ForceLayout layout = new ForceLayout(new[] { "a", "b" }, Array.Empty<(string, string)>());
            layout.SetGroups(new[]
            {
                new LayoutGroup("empty", null, new[] { "nope" }),
                new LayoutGroup("orphan", "missing", new[] { "a", "nope" }),
            });
            Assert.AreEqual(1, layout.GroupCount);
            Assert.DoesNotThrow(() => layout.Settle(50));
            layout.SetGroups(null);
            Assert.AreEqual(0, layout.GroupCount);
        }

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
        public void ZoneNames_TakeNoRoomInTheLayout()
        {
            ProjectMap map = CreateFolderMap();
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/UI", "dir:Assets/UI/Menus" };
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true);
            Assert.IsNotEmpty(model.Zones);
            Assert.IsFalse(model.Zones.Any(z => layout.TryGetGroupLabel(z.Id, out _, out _, out _, out _)));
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
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assets" }, null, null, false);
            while (!layout.IsStill)
                layout.Step();

            List<MapItem> clusters = model.Items.Where(i => i.IsCluster).ToList();
            List<string> collisions = new List<string>();
            for (int a = 0; a < clusters.Count; a++)
            {
                for (int b = a + 1; b < clusters.Count; b++)
                {
                    ForceLayout.Body first = layout.Get(clusters[a].Id), second = layout.Get(clusters[b].Id);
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
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assembly-CSharp" },
                null, null, false, grouping: MapGrouping.Assemblies, zones: true);

            Assert.AreEqual(1, model.Zones.Count);
            Assert.AreEqual("Assembly-CSharp", model.Zones[0].Label);
            CollectionAssert.AreEquivalent(new[] { "a", "b" }, model.Zones[0].MemberIds);
            Assert.AreEqual(1, layout.GroupCount);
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
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false, zones: true);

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
            Assert.AreEqual(3, layout.GroupCount);

            (MapModel plain, ForceLayout plainLayout) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false);
            Assert.IsEmpty(plain.Zones);
            Assert.AreEqual(0, plainLayout.GroupCount);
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
