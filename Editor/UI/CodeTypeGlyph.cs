using System.Collections.Generic;
using Constellation.Editor.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// How the kind of a code type shows on the map. Round nodes: class = disc, interface = hollow ring,
    /// struct = square, record = disc in a second ring, enum = diamond, delegate = triangle; abstract = paler
    /// with a dashed outline, static = a white dot in the middle. Boxes: the letter C, I, S, R, E or D.
    /// </summary>
    public static class CodeTypeGlyph
    {
        public static readonly CodeTypeKind[] Kinds =
        {
            CodeTypeKind.Class, CodeTypeKind.Interface, CodeTypeKind.Struct, CodeTypeKind.Record, CodeTypeKind.Enum, CodeTypeKind.Delegate,
        };

        public static string GetLetter(CodeTypeKind kind)
        {
            switch (kind)
            {
                case CodeTypeKind.Class: return "C";
                case CodeTypeKind.Interface: return "I";
                case CodeTypeKind.Struct: return "S";
                case CodeTypeKind.Record: return "R";
                case CodeTypeKind.Enum: return "E";
                case CodeTypeKind.Delegate: return "D";
                default: return "?";
            }
        }

        public static string GetLabel(CodeTypeKind kind)
        {
            switch (kind)
            {
                case CodeTypeKind.Class: return "Class";
                case CodeTypeKind.Interface: return "Interface";
                case CodeTypeKind.Struct: return "Struct";
                case CodeTypeKind.Record: return "Record";
                case CodeTypeKind.Enum: return "Enum";
                case CodeTypeKind.Delegate: return "Delegate";
                default: return "Type";
            }
        }

        /// <summary>Draws the glyph of <paramref name="kind"/> centered on <paramref name="center"/>, about <paramref name="radius"/> in size.</summary>
        public static void Draw(Painter2D painter, Vector2 center, float radius, CodeTypeKind kind, CodeTypeTraits traits, Color color)
        {
            bool isAbstract = (traits & CodeTypeTraits.Abstract) != 0 && kind != CodeTypeKind.Interface;
            Color fill = color;
            if (isAbstract)
                fill.a *= 0.35f;

            if (kind == CodeTypeKind.Interface)
            {
                painter.strokeColor = color;
                painter.lineWidth = Mathf.Max(1.2f, radius * 0.4f);
                Circle(painter, center, radius * 0.8f);
                painter.Stroke();
            }
            else
            {
                List<Vector2> outline = GetOutline(center, radius, kind);
                painter.fillColor = fill;
                if (outline == null)
                    Circle(painter, center, radius);
                else
                    Polygon(painter, outline);
                painter.Fill();

                if (isAbstract)
                {
                    if (outline == null)
                        DashedCircle(painter, center, radius, color, 1.1f);
                    else
                        DashedPolygon(painter, outline, color, 1.1f);
                }

                if (kind == CodeTypeKind.Record)
                {
                    painter.strokeColor = color;
                    painter.lineWidth = 1f;
                    Circle(painter, center, radius + 2.5f);
                    painter.Stroke();
                }
            }

            if ((traits & CodeTypeTraits.Static) != 0)
            {
                painter.fillColor = new Color(1f, 1f, 1f, 0.9f * color.a);
                Circle(painter, center, Mathf.Max(1f, radius * 0.32f));
                painter.Fill();
            }
        }

        /// <summary>Corners of the shape of a kind; null for a disc.</summary>
        private static List<Vector2> GetOutline(Vector2 center, float radius, CodeTypeKind kind)
        {
            switch (kind)
            {
                case CodeTypeKind.Struct:
                {
                    float h = radius * 0.88f;
                    return new List<Vector2> { center + new Vector2(-h, -h), center + new Vector2(h, -h), center + new Vector2(h, h), center + new Vector2(-h, h) };
                }
                case CodeTypeKind.Enum:
                {
                    float r = radius * 1.22f;
                    return new List<Vector2> { center + new Vector2(0f, -r), center + new Vector2(r, 0f), center + new Vector2(0f, r), center + new Vector2(-r, 0f) };
                }
                case CodeTypeKind.Delegate:
                {
                    float r = radius * 1.3f;
                    return new List<Vector2>
                    {
                        center + new Vector2(0f, -r),
                        center + new Vector2(r * 0.87f, r * 0.5f),
                        center + new Vector2(-r * 0.87f, r * 0.5f),
                    };
                }
                default:
                    return null;
            }
        }

        private static void Circle(Painter2D painter, Vector2 center, float radius)
        {
            painter.BeginPath();
            painter.Arc(center, radius, Angle.Degrees(0f), Angle.Degrees(360f));
            painter.ClosePath();
        }

        private static void Polygon(Painter2D painter, List<Vector2> points)
        {
            painter.BeginPath();
            painter.MoveTo(points[0]);
            for (int i = 1; i < points.Count; i++)
                painter.LineTo(points[i]);
            painter.ClosePath();
        }

        private static void DashedCircle(Painter2D painter, Vector2 center, float radius, Color color, float lineWidth)
        {
            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            int dashes = Mathf.Clamp(Mathf.RoundToInt(radius * 2f * Mathf.PI / 4f), 6, 32);
            float step = 360f / dashes;
            for (int i = 0; i < dashes; i++)
            {
                painter.BeginPath();
                painter.Arc(center, radius, Angle.Degrees(i * step), Angle.Degrees(i * step + step * 0.55f));
                painter.Stroke();
            }
        }

        private static void DashedPolygon(Painter2D painter, List<Vector2> points, Color color, float lineWidth)
        {
            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            for (int i = 0; i < points.Count; i++)
            {
                Vector2 from = points[i];
                Vector2 to = points[(i + 1) % points.Count];
                float length = Vector2.Distance(from, to);
                Vector2 direction = (to - from) / Mathf.Max(length, 0.01f);
                for (float d = 0f; d < length; d += 4f)
                {
                    painter.BeginPath();
                    painter.MoveTo(from + direction * d);
                    painter.LineTo(from + direction * Mathf.Min(d + 2.2f, length));
                    painter.Stroke();
                }
            }
        }
    }
}
