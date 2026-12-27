using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Bends links around items and their names. A link is a quadratic curve; its bend is the distance of its control
    /// point from the middle of the straight line, as a fraction of the length of that line. Pure C#.
    /// </summary>
    public static class LinkCurves
    {
        /// <summary>Above this, links stay straight: too many to follow by eye, and too slow to bend at each refresh.</summary>
        public const int MaxLinks = 2000;

        // Straight first: at equal cost, the least bent wins.
        private static readonly float[] Bends = { 0f, 0.12f, -0.12f, 0.25f, -0.25f, 0.4f, -0.4f, 0.6f, -0.6f };

        /// <summary>Control points stay this close to the straight line, or long links would leave the map.</summary>
        private const float MaxOffset = 450f;

        /// <summary>Length over names that a full bend is worth: slightly crossing one beats a wide detour.</summary>
        private const float BendCost = 30f;

        private const float SampleStep = 12f; // a name is about 16 high
        private const int MaxSamples = 80;
        private const float CellSize = 120f;

        /// <summary>Control point of a curve from a to b; the same whatever the scale.</summary>
        public static (float x, float y) GetControl(float ax, float ay, float bx, float by, float bend) =>
            ((ax + bx) * 0.5f - (by - ay) * bend, (ay + by) * 0.5f + (bx - ax) * bend);

        public static (float x, float y) GetPoint(float ax, float ay, float cx, float cy, float bx, float by, float t)
        {
            float u = 1f - t;
            return (u * u * ax + 2f * u * t * cx + t * t * bx, u * u * ay + 2f * u * t * cy + t * t * by);
        }

        /// <summary>For each link, the bend that runs least over the items and their names.</summary>
        public static float[] Choose(ForceLayout layout, Func<string, Footprint> room, IReadOnlyList<(string from, string to)> links)
        {
            if (links.Count > MaxLinks)
                return new float[links.Count];

            // Items by cell of a grid, to only test those near the curve.
            List<(ForceLayout.Body body, Footprint room)> items = layout.Bodies.Select(b => (b, room(b.Id))).ToList();
            Dictionary<(int, int), List<int>> grid = new Dictionary<(int, int), List<int>>();
            for (int i = 0; i < items.Count; i++)
            {
                (ForceLayout.Body body, Footprint size) = items[i];
                for (int x = Cell(body.X - size.Left); x <= Cell(body.X + size.Right); x++)
                {
                    for (int y = Cell(body.Y - size.Top); y <= Cell(body.Y + size.Bottom); y++)
                    {
                        if (!grid.TryGetValue((x, y), out List<int> cell))
                            grid[(x, y)] = cell = new List<int>();
                        cell.Add(i);
                    }
                }
            }

            HashSet<(string, string)> pairs = new HashSet<(string, string)>(links);
            float[] result = new float[links.Count];
            for (int i = 0; i < links.Count; i++)
            {
                ForceLayout.Body a = layout.Get(links[i].from), b = layout.Get(links[i].to);
                if (a == null || b == null)
                    continue;
                float length = (float)Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                bool mutual = pairs.Contains((links[i].to, links[i].from));
                float best = float.MaxValue;
                foreach (float bend in Bends)
                {
                    // Links both ways: each bends to its own right, so that they never merge.
                    if (Math.Abs(bend) * length > MaxOffset && bend != Bends[1] || mutual && bend <= 0f)
                        continue;
                    float cost = Math.Abs(bend) * BendCost;
                    if (cost < best)
                        cost += LengthOverItems(a, b, bend, length, best - cost);
                    if (cost < best)
                        (best, result[i]) = (cost, bend);
                }
            }
            return result;

            float LengthOverItems(ForceLayout.Body a, ForceLayout.Body b, float bend, float length, float limit)
            {
                (float cx, float cy) = GetControl(a.X, a.Y, b.X, b.Y, bend);
                int samples = Math.Min(Math.Max((int)(length / SampleStep), 4), MaxSamples);
                float step = length / samples, over = 0f;
                for (int s = 1; s < samples && over < limit; s++)
                {
                    (float x, float y) = GetPoint(a.X, a.Y, cx, cy, b.X, b.Y, (float)s / samples);
                    if (!grid.TryGetValue((Cell(x), Cell(y)), out List<int> cell))
                        continue;
                    foreach (int i in cell)
                    {
                        if (!IsOver(items[i], x, y, a, b))
                            continue;
                        over += step;
                        break;
                    }
                }
                return over;
            }
        }

        private static bool IsOver((ForceLayout.Body body, Footprint room) item, float x, float y, ForceLayout.Body a, ForceLayout.Body b)
        {
            float dx = x - item.body.X, dy = y - item.body.Y;
            if (dx < -item.room.Left || dx > item.room.Right || dy < -item.room.Top || dy > item.room.Bottom)
                return false;
            // A link has to touch its own ends: only their names count.
            float own = Math.Min(item.room.Left, item.room.Right);
            return item.body != a && item.body != b || Math.Abs(dx) > own;
        }

        private static int Cell(float value) => (int)Math.Floor(value / CellSize);
    }
}
