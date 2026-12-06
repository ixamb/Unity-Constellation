using System;
using System.Collections.Generic;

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
            var points = new List<(float x, float y)>(circles.Count * samples);
            foreach ((float x, float y, float radius) in circles)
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
            var hull = new (float x, float y)[points.Count * 2];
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

            var result = new List<(float x, float y)>(count - 1);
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

        private static float Cross((float x, float y) o, (float x, float y) a, (float x, float y) b) =>
            (a.x - o.x) * (b.y - o.y) - (a.y - o.y) * (b.x - o.x);
    }
}
