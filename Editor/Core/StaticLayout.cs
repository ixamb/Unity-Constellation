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
    /// Places the bodies of a <see cref="ForceLayout"/> at once, without simulation: every item gets its own room,
    /// name included, so nothing overlaps. Freezes the layout. Deterministic, close to linear time. Pure C#.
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
            public readonly List<(ForceLayout.Body body, float x, float y)> Bodies = new();

            public void Add(Block inner, float x, float y)
            {
                foreach ((ForceLayout.Body body, float bx, float by) in inner.Bodies)
                    Bodies.Add((body, bx + x, by + y));
            }
        }

        /// <summary>
        /// Project map: each group is a rectangle holding its items in columns, linked ones close to each other, and
        /// its subgroups.
        /// </summary>
        /// <param name="groups">Zones, parents before their children; a label width is the least width of the zone.</param>
        public static void Arrange(ForceLayout layout, Func<string, Footprint> room,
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
            ILookup<string, ForceLayout.Body> direct = layout.Bodies.ToLookup(b => innermost.TryGetValue(b.Id, out string group) ? group : string.Empty);

            Block map = Build(string.Empty);
            Place(map, -map.Width * 0.5f, -map.Height * 0.5f);
            foreach (ForceLayout.Body body in layout.Bodies)
                body.Pinned = false;
            layout.Frozen = true;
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
                    float padding = ForceLayout.ZonePadding + content.Levels * ForceLayout.ZonePaddingPerLevel;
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

                List<ForceLayout.Body> bodies = OrderByLinks(direct[groupId].ToList(), neighbors);
                foreach (ForceLayout.Body body in bodies.Where(b => room(b.Id).Height > MaxRowHeight))
                {
                    Footprint own = room(body.Id);
                    Block block = new() { Width = own.Left + own.Right, Height = own.Height, Gap = GapAfter(own.Left + own.Right) };
                    block.Bodies.Add((body, own.Left, own.Top));
                    blocks.Add(block);
                }
                List<ForceLayout.Body> rows = bodies.Where(b => room(b.Id).Height <= MaxRowHeight).ToList();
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
        public static void ArrangeLayers(ForceLayout layout, Func<string, Footprint> room,
            IEnumerable<(string from, string to)> links, Func<string, int> layerOf)
        {
            Dictionary<string, List<string>> neighbors = GetNeighbors(links);
            float maxHeight = Math.Max(8f, 2f * (float)Math.Sqrt(layout.Bodies.Count)) * 30f;
            HashSet<string> placed = new HashSet<string>(StringComparer.Ordinal);
            float right = 0f, left = 0f;
            foreach (IGrouping<int, ForceLayout.Body> layer in layout.Bodies.GroupBy(b => layerOf(b.Id)).OrderBy(g => Math.Abs(g.Key)).ThenBy(g => g.Key))
            {
                List<ForceLayout.Body> bodies = OrderByLinks(layer.ToList(), neighbors).OrderBy(HeightOf).ToList();
                if (layer.Key == 0)
                {
                    foreach (ForceLayout.Body center in bodies)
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
                float HeightOf(ForceLayout.Body body)
                {
                    if (!neighbors.TryGetValue(body.Id, out List<string> linked))
                        return 0f;
                    return linked.Where(placed.Contains).Select(id => layout.Get(id).Y).DefaultIfEmpty(0f).Average();
                }
            }
            foreach (ForceLayout.Body body in layout.Bodies)
                body.Pinned = layerOf(body.Id) == 0;
            layout.Frozen = true;
        }

        private static void Place(Block block, float left, float top)
        {
            foreach ((ForceLayout.Body body, float x, float y) in block.Bodies)
                (body.X, body.Y) = (left + x, top + y);
        }

        /// <summary>Bodies in as many columns as <paramref name="maxHeight"/> asks for.</summary>
        /// <param name="alternate">
        /// Fill the columns row by row, so that the order reads from top to bottom across all of them; otherwise one
        /// column after the other.
        /// </param>
        private static Block Columns(List<ForceLayout.Body> bodies, Func<string, Footprint> room, float maxHeight, bool alternate)
        {
            float total = bodies.Sum(b => room(b.Id).Height + RowGap);
            int count = Math.Max(1, Math.Min(bodies.Count, (int)Math.Ceiling(total / Math.Max(maxHeight, 1f))));
            List<ForceLayout.Body>[] columns = new List<ForceLayout.Body>[count];
            for (int c = 0; c < count; c++)
                columns[c] = new List<ForceLayout.Body>();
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
        private static List<ForceLayout.Body> OrderByLinks(List<ForceLayout.Body> bodies, Dictionary<string, List<string>> neighbors)
        {
            Dictionary<string, ForceLayout.Body> left = bodies.ToDictionary(b => b.Id, StringComparer.Ordinal);
            List<ForceLayout.Body> ordered = new List<ForceLayout.Body>(bodies.Count);
            foreach (ForceLayout.Body start in bodies.OrderByDescending(b => neighbors.TryGetValue(b.Id, out List<string> n) ? n.Count : 0))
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
                        if (left.TryGetValue(id, out ForceLayout.Body body))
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
