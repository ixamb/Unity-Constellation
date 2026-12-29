using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Outline of a zone: the convex hull of its members' circles, sampled around each circle so that the corners
    /// come out rounded. Pure C#, works in any 2D space (screen or world).
    /// </summary>
    public static class ZoneOutline
    {
        /// <summary>Counter-clockwise outline (in a y-down space) around the circles, or an empty list.</summary>
        /// <param name="samples">Points taken around each circle: more is rounder.</param>
        public static List<(float x, float y)> Around(IReadOnlyList<(float x, float y, float radius)> circles, int samples = 12)
        {
            List<(float x, float y)> points = new List<(float x, float y)>();
            // Among circles of one size, only those on the hull of their centers can reach the outline.
            foreach ((float x, float y, float radius) in circles.GroupBy(c => c.radius)
                         .SelectMany(g => ConvexHull(g.Select(c => (c.x, c.y)).ToList()).Select(c => (c.x, c.y, g.Key))))
            {
                for (int i = 0; i < samples; i++)
                {
                    double angle = i * 2.0 * Math.PI / samples;
                    points.Add((x + (float)Math.Cos(angle) * radius, y + (float)Math.Sin(angle) * radius));
                }
            }
            return ConvexHull(points);
        }

        /// <summary>Andrew's monotone chain; collinear points are dropped.</summary>
        public static List<(float x, float y)> ConvexHull(List<(float x, float y)> points)
        {
            if (points.Count < 3)
                return new List<(float x, float y)>(points);

            points.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            (float x, float y)[] hull = new (float x, float y)[points.Count * 2];
            int count = 0;
            for (int i = 0; i < points.Count; i++)
            {
                while (count >= 2 && Cross(hull[count - 2], hull[count - 1], points[i]) <= 0f)
                    count--;
                hull[count++] = points[i];
            }
            for (int i = points.Count - 2, lower = count + 1; i >= 0; i--)
            {
                while (count >= lower && Cross(hull[count - 2], hull[count - 1], points[i]) <= 0f)
                    count--;
                hull[count++] = points[i];
            }

            List<(float x, float y)> result = new List<(float x, float y)>(count - 1);
            for (int i = 0; i < count - 1; i++)
                result.Add(hull[i]);
            return result;
        }

        /// <summary>Whether a point is inside a polygon (even-odd rule).</summary>
        public static bool Contains(IReadOnlyList<(float x, float y)> polygon, float x, float y)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                (float xi, float yi) = polygon[i];
                (float xj, float yj) = polygon[j];
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi)
                    inside = !inside;
            }
            return inside;
        }

        /// <summary>Top of the outline above <paramref name="x"/> (smallest y of its edges there; y grows downward), or null.</summary>
        public static float? TopAt(IReadOnlyList<(float x, float y)> polygon, float x)
        {
            float? top = null;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                (float xi, float yi) = polygon[i];
                (float xj, float yj) = polygon[j];
                if (x < Math.Min(xi, xj) || x > Math.Max(xi, xj))
                    continue;
                float y = Math.Abs(xj - xi) < 0.001f ? Math.Min(yi, yj) : yi + (yj - yi) * (x - xi) / (xj - xi);
                top = top.HasValue ? Math.Min(top.Value, y) : y;
            }
            return top;
        }

        /// <summary>
        /// Where a zone's name goes: a tab of <paramref name="width"/> × <paramref name="height"/> straddling the top
        /// edge of its outline, at the highest point when free, else slid along the edge to the first place that
        /// covers none of the tabs already placed (those of enclosing zones, placed first). Takes no room in the
        /// layout: the outline stays around the members alone. Returns (left, top).
        /// </summary>
        public static (float x, float y) PlaceTab(IReadOnlyList<(float x, float y)> outline, float width, float height,
            IReadOnlyList<(float x, float y, float width, float height)> placed, float margin = 2f)
        {
            float minX = float.MaxValue, maxX = float.MinValue, topX = 0f, topY = float.MaxValue;
            foreach ((float x, float y) in outline)
            {
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                if (y < topY)
                    (topX, topY) = (x, y);
            }
            float low = minX + width * 0.5f + 4f, high = maxX - width * 0.5f - 4f;
            if (low > high)
                low = high = (minX + maxX) * 0.5f;

            float start = Math.Max(low, Math.Min(high, topX));
            (float x, float y) first = Tab(start);
            if (Free(first))
                return first;
            float step = Math.Max(8f, width * 0.25f);
            for (int k = 1; k <= 40; k++)
            {
                foreach (float candidate in new[] { start + k * step, start - k * step })
                {
                    if (candidate < low || candidate > high)
                        continue;
                    (float x, float y) tab = Tab(candidate);
                    if (Free(tab))
                        return tab;
                }
                if (start + k * step > high && start - k * step < low)
                    break;
            }
            return first;

            (float x, float y) Tab(float centerX)
            {
                float top = TopAt(outline, centerX) ?? topY;
                return (centerX - width * 0.5f, top - height * 0.5f);
            }

            bool Free((float x, float y) tab)
            {
                foreach ((float x, float y, float w, float h) other in placed)
                {
                    if (tab.x < other.x + other.w + margin && other.x < tab.x + width + margin
                                                           && tab.y < other.y + other.h + margin && other.y < tab.y + height + margin)
                        return false;
                }
                return true;
            }
        }

        private static float Cross((float x, float y) o, (float x, float y) a, (float x, float y) b) =>
            (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
    }
}
