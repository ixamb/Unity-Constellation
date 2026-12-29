using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>Room an item takes around its position, name included, in world units.</summary>
    public readonly struct Footprint
    {
        public Footprint(float left, float right, float top, float bottom) =>
            (Left, Right, Top, Bottom) = (left, right, top, bottom);

        public float Left { get; }
        public float Right { get; }
        public float Top { get; }
        public float Bottom { get; }
        public float Height => Top + Bottom;
    }

    /// <summary>
    /// Places the bodies of a <see cref="MapLayout"/> at once: every item gets its own room,
    /// name included, so nothing overlaps. Deterministic, close to linear time. Pure C#.
    /// </summary>
    public static class StaticLayout
    {
        /// <summary>Smallest zoom at which names, written at a fixed size on screen, still fit in their room.</summary>
        public const float MinNameZoom = 0.8f;

        private const float RowGap = 14f;
        private const float BlockGap = 26f;
        private const float LayerGap = 90f;

        /// <summary>Items taller than this (clusters, hubs) are placed on their own rather than in columns.</summary>
        private const float MaxRowHeight = 40f;

        /// <summary>Items of a column are shifted sideways by up to this, so that links along it do not merge into one line.</summary>
        private const float Stagger = 24f;

        /// <summary>Something placed as a whole: its size, and its bodies relative to its top left corner.</summary>
        private sealed class Block
        {
            public float Width, Height;
            public int Levels;

            /// <summary>Free width to keep on its right.</summary>
            public float Gap = BlockGap;
            public readonly List<(MapLayout.Body body, float x, float y)> Bodies = new();

            public void Add(Block inner, float x, float y)
            {
                foreach ((MapLayout.Body body, float bx, float by) in inner.Bodies)
                    Bodies.Add((body, bx + x, by + y));
            }
        }

        /// <summary>
        /// Project map: each group is a rectangle holding its items in columns, linked ones close to each other, and
        /// its subgroups.
        /// </summary>
        /// <param name="groups">Zones, parents before their children; a label width is the least width of the zone.</param>
        public static void Arrange(MapLayout layout, Func<string, Footprint> room,
            IEnumerable<(string from, string to)> links, IReadOnlyList<LayoutGroup> groups)
        {
            Dictionary<string, List<string>> neighbors = GetNeighbors(links);
            HashSet<string> known = new HashSet<string>(groups.Select(g => g.Id), StringComparer.Ordinal);
            ILookup<string, LayoutGroup> children = groups.ToLookup(g => g.ParentId != null && known.Contains(g.ParentId) ? g.ParentId : string.Empty);
            Dictionary<string, string> innermost = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (LayoutGroup group in groups)
            {
                foreach (string id in group.Members)
                    innermost[id] = group.Id; // children come last and win
            }
            ILookup<string, MapLayout.Body> direct = layout.Bodies.ToLookup(b => innermost.TryGetValue(b.Id, out string group) ? group : string.Empty);

            Block map = Build(string.Empty);
            Place(map, -map.Width * 0.5f, -map.Height * 0.5f);
            foreach (MapLayout.Body body in layout.Bodies)
                body.Pinned = false;
            return;

            Block Build(string groupId)
            {
                List<Block> blocks = new List<Block>();
                int levels = 0;
                foreach (LayoutGroup child in children[groupId])
                {
                    Block content = Build(child.Id);
                    if (content.Bodies.Count == 0)
                        continue;
                    float padding = MapLayout.ZonePadding + content.Levels * MapLayout.ZonePaddingPerLevel;
                    Block zone = new()
                    {
                        Width = Math.Max(content.Width + padding * 2f, child.LabelWidth),
                        Height = content.Height + padding * 2f,
                        Gap = Math.Max(BlockGap, content.Gap - padding),
                    };
                    zone.Add(content, (zone.Width - content.Width) * 0.5f, padding);
                    blocks.Add(zone);
                    levels = Math.Max(levels, content.Levels + 1);
                }

                List<MapLayout.Body> bodies = OrderByLinks(direct[groupId].ToList(), neighbors);
                foreach (MapLayout.Body body in bodies.Where(b => room(b.Id).Height > MaxRowHeight))
                {
                    Footprint own = room(body.Id);
                    Block block = new() { Width = own.Left + own.Right, Height = own.Height, Gap = GapAfter(own.Left + own.Right) };
                    block.Bodies.Add((body, own.Left, own.Top));
                    blocks.Add(block);
                }
                List<MapLayout.Body> rows = bodies.Where(b => room(b.Id).Height <= MaxRowHeight).ToList();
                if (rows.Count > 0)
                {
                    float area = rows.Sum(b => (room(b.Id).Left + room(b.Id).Right + Stagger) * (room(b.Id).Height + RowGap));
                    blocks.Add(Columns(rows, room, (float)Math.Sqrt(area / 1.6f), alternate: false));
                }
                Block packed = Pack(blocks);
                packed.Levels = levels;
                return packed;
            }
        }

        /// <summary>
        /// Constellation: the center in the middle, one layer of columns per depth on each side of it, items near the
        /// height of those they are linked to.
        /// </summary>
        /// <param name="layerOf">0 for the center, else the depth: positive on the right, negative on the left.</param>
        public static void ArrangeLayers(MapLayout layout, Func<string, Footprint> room,
            IEnumerable<(string from, string to)> links, Func<string, int> layerOf)
        {
            Dictionary<string, List<string>> neighbors = GetNeighbors(links);
            float maxHeight = Math.Max(8f, 2f * (float)Math.Sqrt(layout.Bodies.Count)) * 30f;
            HashSet<string> placed = new HashSet<string>(StringComparer.Ordinal);
            float right = 0f, left = 0f;
            foreach (IGrouping<int, MapLayout.Body> layer in layout.Bodies.GroupBy(b => layerOf(b.Id)).OrderBy(g => Math.Abs(g.Key)).ThenBy(g => g.Key))
            {
                List<MapLayout.Body> bodies = OrderByLinks(layer.ToList(), neighbors).OrderBy(HeightOf).ToList();
                if (layer.Key == 0)
                {
                    foreach (MapLayout.Body center in bodies)
                    {
                        center.X = center.Y = 0f;
                        right = room(center.Id).Right;
                        left = -room(center.Id).Left;
                    }
                }
                else
                {
                    Block block = Columns(bodies, room, maxHeight, alternate: true);
                    float x = layer.Key > 0 ? right + LayerGap : left - LayerGap - block.Width;
                    Place(block, x, -block.Height * 0.5f);
                    if (layer.Key > 0)
                        right = x + block.Width;
                    else
                        left = x;
                }
                placed.UnionWith(bodies.Select(b => b.Id));
                continue;

                // Average height of the linked items already placed, those closer to the center.
                float HeightOf(MapLayout.Body body)
                {
                    if (!neighbors.TryGetValue(body.Id, out List<string> linked))
                        return 0f;
                    return linked.Where(placed.Contains).Select(id => layout.Get(id).Y).DefaultIfEmpty(0f).Average();
                }
            }
            foreach (MapLayout.Body body in layout.Bodies)
                body.Pinned = layerOf(body.Id) == 0;
        }

        /// <summary>
        /// Project map after folders were opened or closed: every item stays where it was, what comes out of a folder takes
        /// its place, and the rest makes room for it. Items are only ever moved apart, whole sides of the map at a time, so
        /// none can land on another. False when the saved map has nothing in common with this one.
        /// </summary>
        /// <param name="holderBefore">The saved item that held an item which was not on the map, or null.</param>
        /// <param name="holderNow">The item that holds a saved item which is no longer on the map, or null.</param>
        public static bool Adapt(MapLayout layout, Func<string, Footprint> room, IEnumerable<(string from, string to)> links,
            IReadOnlyList<LayoutGroup> groups, IReadOnlyDictionary<string, SavedPosition> saved,
            Func<string, string> holderBefore, Func<string, string> holderNow)
        {
            if (saved == null)
                return false;
            (Dictionary<string, SavedPosition> before, Dictionary<string, SavedPosition> remembered) = MapLayout.Split(saved);
            List<MapLayout.Body> placed = layout.Bodies.Where(b => before.ContainsKey(b.Id)).ToList();
            foreach (MapLayout.Body body in placed)
                (body.X, body.Y, body.Pinned) = (before[body.Id].X, before[body.Id].Y, before[body.Id].Pinned);

            // What replaces what: a folder by its content, or the other way around.
            Dictionary<string, (HashSet<string> added, HashSet<string> removed)> swaps = new(StringComparer.Ordinal);
            List<string> fresh = new();
            foreach (MapLayout.Body body in layout.Bodies.Where(b => !before.ContainsKey(b.Id)))
            {
                if (holderBefore(body.Id) is string holder && before.ContainsKey(holder))
                    AddSwap(holder, body.Id, holder);
                else
                    fresh.Add(body.Id);
            }
            foreach (string id in before.Keys.Where(id => layout.Get(id) == null))
            {
                if (holderNow(id) is string holder && fresh.Contains(holder))
                    AddSwap(holder, holder, id);
            }
            fresh.RemoveAll(swaps.ContainsKey);
            if (placed.Count == 0 && swaps.Count == 0)
                return false; // nothing in common

            List<(LayoutGroup group, HashSet<string> members, float padding)> zones = GetZones(groups);
            List<(string from, string to)> allLinks = links.ToList();

            // Swaps that wait for their turn are points on the map, which move with the rest.
            List<(MapLayout.Body point, List<string> added)> waiting = new();
            foreach ((HashSet<string> added, HashSet<string> removed) in swaps.Values)
            {
                List<SavedPosition> places = removed.Select(id => before[id]).ToList();
                MapLayout.Body point = new(added.First())
                {
                    X = (places.Min(p => p.X) + places.Max(p => p.X)) * 0.5f,
                    Y = (places.Min(p => p.Y) + places.Max(p => p.Y)) * 0.5f,
                };
                if (places.Any(p => p.Pinned))
                {
                    foreach (string id in removed)
                        layout.Remembered[id] = new SavedPosition(before[id].X - point.X, before[id].Y - point.Y, before[id].Pinned);
                }
                waiting.Add((point, added.ToList()));
            }
            placed.AddRange(waiting.Select(w => w.point));
            foreach ((MapLayout.Body point, List<string> added) in waiting)
            {
                placed.Remove(point);
                Insert(added, point.X, point.Y, below: false);
            }

            // New assets: under the others of their folder.
            foreach (IGrouping<LayoutGroup, string> group in fresh.GroupBy(id => zones.LastOrDefault(z => z.members.Contains(id) && placed.Any(b => z.members.Contains(b.Id))).group).ToList())
            {
                HashSet<string> members = group.Key != null ? new HashSet<string>(group.Key.Members, StringComparer.Ordinal) : null;
                Box around = Bounds(placed.Where(b => members == null || members.Contains(b.Id)), 1f);
                Insert(group.ToList(), (around.Left + around.Right) * 0.5f, around.Bottom, below: true);
            }

            foreach (KeyValuePair<string, SavedPosition> pair in remembered.Where(r => layout.Get(r.Key) == null))
                layout.Remembered.TryAdd(pair.Key, pair.Value);
            return true;

            void AddSwap(string key, string added, string removed)
            {
                if (!swaps.TryGetValue(key, out (HashSet<string> added, HashSet<string> removed) swap))
                    swaps[key] = swap = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                swap.added.Add(added);
                swap.removed.Add(removed);
            }

            void Insert(List<string> ids, float x, float y, bool below)
            {
                HashSet<string> inside = new HashSet<string>(ids, StringComparer.Ordinal);
                List<MapLayout.Body> bodies = ids.Select(layout.Get).ToList();
                if (ids.All(remembered.ContainsKey))
                {
                    foreach (MapLayout.Body body in bodies)
                        (body.X, body.Y, body.Pinned) = (remembered[body.Id].X, remembered[body.Id].Y, remembered[body.Id].Pinned);
                }
                else
                {
                    MapLayout block = new(ids, id => layout.Get(id).IsBox ? (layout.Get(id).HalfWidth, layout.Get(id).HalfHeight) : null);
                    Arrange(block, room, allLinks.Where(l => inside.Contains(l.from) && inside.Contains(l.to)),
                        zones.Where(z => z.members.IsSubsetOf(inside)).Select(z => z.group).ToList());
                    foreach (MapLayout.Body body in bodies)
                        (body.X, body.Y) = (block.Get(body.Id).X, block.Get(body.Id).Y);
                }

                float middleX = (bodies.Min(b => b.X) + bodies.Max(b => b.X)) * 0.5f, middleY = (bodies.Min(b => b.Y) + bodies.Max(b => b.Y)) * 0.5f;
                (LayoutGroup group, HashSet<string> members, float padding) own = zones.FirstOrDefault(z => z.members.SetEquals(inside));
                float drop = below ? middleY - Bounds(bodies, 1f / MinNameZoom).Top + own.padding + BlockGap : 0f;
                foreach (MapLayout.Body body in bodies)
                    (body.X, body.Y) = (body.X + x - middleX, body.Y + y - middleY + drop);

                // Zones around the others: they need room too.
                Dictionary<string, float> paddings = new(StringComparer.Ordinal);
                foreach ((LayoutGroup _, HashSet<string> members, float padding) in zones.Where(z => !z.members.Overlaps(inside)))
                {
                    foreach (string id in members)
                        paddings.TryAdd(id, padding);
                }

                Box point = new(x, y, x, y);
                Box taken = Bounds(bodies, 1f / MinNameZoom).Inflate(own.padding);
                float missing = own.group != null ? Math.Max(0f, own.group.LabelWidth - taken.Right + taken.Left) * 0.5f : 0f;
                MakeRoom(point, point, new Box(taken.Left - missing, taken.Top, taken.Right + missing, taken.Bottom), _ => false, paddings);

                // The zones around are larger now: the same for each of them, from the inside out.
                for (int i = zones.Count - 1; i >= 0; i--)
                {
                    HashSet<string> members = zones[i].members;
                    if (!members.Contains(ids[0]) || members.IsSubsetOf(inside))
                        continue;
                    List<MapLayout.Body> others = placed.Where(b => members.Contains(b.Id)).ToList();
                    if (others.Count == 0)
                        continue;
                    Box wide = Bounds(others, 1f / MinNameZoom);
                    MakeRoom(Bounds(others, 1f), wide.Inflate(zones[i].padding), wide.Union(taken).Inflate(zones[i].padding), members.Contains, paddings);
                }
                placed.AddRange(bodies);
            }

            // Something went from "old" (names included: "oldWide") to "now": pushes away what is on each side of it.
            void MakeRoom(Box old, Box oldWide, Box now, Func<string, bool> isInside, Dictionary<string, float> paddings)
            {
                float left = 0f, right = 0f, up = 0f, down = 0f;
                foreach (MapLayout.Body body in placed)
                {
                    if (isInside(body.Id))
                        continue;
                    Box wide = BoxOf(body, 1f / MinNameZoom).Inflate(BlockGap + paddings.GetValueOrDefault(body.Id));
                    if (wide.Left >= now.Right || wide.Right <= now.Left || wide.Top >= now.Bottom || wide.Bottom <= now.Top)
                        continue;
                    Box box = BoxOf(body, 1f);
                    // Never further than what it grew by: what was close by stays as close.
                    float toRight = box.Left >= old.Right ? Math.Min(now.Right - wide.Left, now.Right - oldWide.Right) : float.MaxValue;
                    float toLeft = box.Right <= old.Left ? Math.Min(wide.Right - now.Left, oldWide.Left - now.Left) : float.MaxValue;
                    float toBottom = box.Top >= old.Bottom ? Math.Min(now.Bottom - wide.Top, now.Bottom - oldWide.Bottom) : float.MaxValue;
                    float toTop = box.Bottom <= old.Top ? Math.Min(wide.Bottom - now.Top, oldWide.Top - now.Top) : float.MaxValue;
                    float least = Math.Min(Math.Min(toRight, toLeft), Math.Min(toBottom, toTop));
                    if (least == float.MaxValue || least <= 0f)
                        continue; // the user put it there, or it has its room
                    if (least == toRight)
                        right = Math.Max(right, least);
                    else if (least == toLeft)
                        left = Math.Max(left, least);
                    else if (least == toBottom)
                        down = Math.Max(down, least);
                    else
                        up = Math.Max(up, least);
                }
                foreach (MapLayout.Body body in placed)
                {
                    if (isInside(body.Id))
                        continue;
                    body.X += body.X >= old.Right ? right : body.X <= old.Left ? -left : 0f;
                    body.Y += body.Y >= old.Bottom ? down : body.Y <= old.Top ? -up : 0f;
                }
            }

            Box BoxOf(MapLayout.Body body, float scale)
            {
                Footprint own = layout.Get(body.Id) == body ? room(body.Id) : default; // a point
                return new Box(body.X - own.Left * scale, body.Y - own.Top * scale, body.X + own.Right * scale, body.Y + own.Bottom * scale);
            }

            Box Bounds(IEnumerable<MapLayout.Body> bodies, float scale) => bodies.Select(b => BoxOf(b, scale)).Aggregate((a, b) => a.Union(b));
        }

        private readonly struct Box
        {
            public Box(float left, float top, float right, float bottom) => (Left, Top, Right, Bottom) = (left, top, right, bottom);

            public readonly float Left, Top, Right, Bottom;

            public Box Inflate(float by) => new(Left - by, Top - by, Right + by, Bottom + by);

            public Box Union(Box other) => new(Math.Min(Left, other.Left), Math.Min(Top, other.Top), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
        }

        /// <summary>The groups, parents first, with the padding of their outline.</summary>
        private static List<(LayoutGroup group, HashSet<string> members, float padding)> GetZones(IReadOnlyList<LayoutGroup> groups)
        {
            Dictionary<string, int> levels = groups.ToDictionary(g => g.Id, _ => 0, StringComparer.Ordinal);
            foreach (LayoutGroup group in groups.Reverse())
            {
                if (group.ParentId != null && levels.TryGetValue(group.ParentId, out int parent))
                    levels[group.ParentId] = Math.Max(parent, levels[group.Id] + 1);
            }
            return groups.Select(g => (g, new HashSet<string>(g.Members, StringComparer.Ordinal),
                MapLayout.ZonePadding + levels[g.Id] * MapLayout.ZonePaddingPerLevel)).ToList();
        }

        private static void Place(Block block, float left, float top)
        {
            foreach ((MapLayout.Body body, float x, float y) in block.Bodies)
                (body.X, body.Y) = (left + x, top + y);
        }

        /// <summary>Bodies in as many columns as <paramref name="maxHeight"/> asks for.</summary>
        /// <param name="alternate">
        /// Fill the columns row by row, so that the order reads from top to bottom across all of them; otherwise one
        /// column after the other.
        /// </param>
        private static Block Columns(List<MapLayout.Body> bodies, Func<string, Footprint> room, float maxHeight, bool alternate)
        {
            float total = bodies.Sum(b => room(b.Id).Height + RowGap);
            int count = Math.Max(1, Math.Min(bodies.Count, (int)Math.Ceiling(total / Math.Max(maxHeight, 1f))));
            List<MapLayout.Body>[] columns = new List<MapLayout.Body>[count];
            for (int c = 0; c < count; c++)
                columns[c] = new List<MapLayout.Body>();
            for (int i = 0; i < bodies.Count; i++)
                columns[alternate ? i % count : (int)((long)i * count / bodies.Count)].Add(bodies[i]);

            Block block = new();
            float x = 0f;
            for (int c = 0; c < count; c++)
            {
                float left = columns[c].Max(b => room(b.Id).Left);
                float width = left + columns[c].Max(b => room(b.Id).Right) + Stagger;
                float y = c % 2 == 0 ? 0f : total / bodies.Count * 0.5f; // half a row: links across columns pass between names
                for (int i = 0; i < columns[c].Count; i++)
                {
                    Footprint own = room(columns[c][i].Id);
                    block.Bodies.Add((columns[c][i], x + left + Stagger * (i * 0.618034f % 1f), y + own.Top));
                    y += own.Height + RowGap;
                }
                block.Width = x + width;
                block.Height = Math.Max(block.Height, y - RowGap);
                block.Gap = GapAfter(width);
                x += width + block.Gap;
            }
            return block;
        }

        /// <summary>Free width after something: names keep their size when zoomed out to <see cref="MinNameZoom"/>.</summary>
        private static float GapAfter(float width) => BlockGap + width * (1f / MinNameZoom - 1f);

        /// <summary>Blocks on shelves, tallest first, in a rectangle a little wider than high.</summary>
        private static Block Pack(List<Block> blocks)
        {
            Block result = new();
            if (blocks.Count == 0)
                return result;
            double area = blocks.Sum(b => (double)(b.Width + b.Gap) * (b.Height + BlockGap));
            float target = Math.Max(blocks.Max(b => b.Width), (float)Math.Sqrt(area * 1.8));
            float x = 0f, y = 0f, shelf = 0f;
            foreach (Block block in blocks.OrderByDescending(b => b.Height))
            {
                if (x > 0f && x + block.Width > target)
                {
                    x = 0f;
                    y += shelf + BlockGap;
                    shelf = 0f;
                }
                result.Add(block, x, y);
                result.Width = Math.Max(result.Width, x + block.Width);
                shelf = Math.Max(shelf, block.Height);
                result.Height = Math.Max(result.Height, y + shelf);
                result.Gap = Math.Max(result.Gap, block.Gap);
                x += block.Width + block.Gap;
            }
            return result;
        }

        private static Dictionary<string, List<string>> GetNeighbors(IEnumerable<(string from, string to)> links)
        {
            Dictionary<string, List<string>> neighbors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach ((string from, string to) in links)
            {
                Add(from, to);
                Add(to, from);
            }
            return neighbors;

            void Add(string from, string to)
            {
                if (!neighbors.TryGetValue(from, out List<string> list))
                    neighbors[from] = list = new List<string>();
                list.Add(to);
            }
        }

        /// <summary>Linked bodies next to each other: breadth-first from the most connected ones.</summary>
        private static List<MapLayout.Body> OrderByLinks(List<MapLayout.Body> bodies, Dictionary<string, List<string>> neighbors)
        {
            Dictionary<string, MapLayout.Body> left = bodies.ToDictionary(b => b.Id, StringComparer.Ordinal);
            List<MapLayout.Body> ordered = new List<MapLayout.Body>(bodies.Count);
            foreach (MapLayout.Body start in bodies.OrderByDescending(b => neighbors.TryGetValue(b.Id, out List<string> n) ? n.Count : 0))
            {
                if (!left.Remove(start.Id))
                    continue;
                int next = ordered.Count;
                ordered.Add(start);
                for (; next < ordered.Count; next++)
                {
                    if (!neighbors.TryGetValue(ordered[next].Id, out List<string> linked))
                        continue;
                    foreach (string id in linked)
                    {
                        if (left.TryGetValue(id, out MapLayout.Body body))
                        {
                            left.Remove(id);
                            ordered.Add(body);
                        }
                    }
                }
            }
            return ordered;
        }
    }
}
