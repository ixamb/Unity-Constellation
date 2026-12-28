using Constellation.Editor.Core;
using UnityEngine;
using UnityEngine.UIElements;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Small vector icon of a link kind, drawn in the kind's color (Links list):
    /// reference = chain, script = &lt;/&gt;, prefab instance = cube, variant = copied box, inherits = UML arrow,
    /// field type = slot, RequireComponent = "!", editor = pencil, soft reference = dashed arrow,
    /// singleton = target, static access = bolt, component lookup = magnifier, declared in = page.
    /// </summary>
    public sealed class LinkKindIcon : VisualElement
    {
        public const float DefaultSize = 11f;

        public EdgeKind Kind { get; }

        private readonly Color _color;

        public LinkKindIcon(EdgeKind kind, float size = DefaultSize)
            : this(kind, ConstellationPalette.GetKindColor(kind), size)
        {
        }

        public LinkKindIcon(EdgeKind kind, Color color, float size = DefaultSize)
        {
            Kind = kind;
            _color = color;
            AddToClassList("cst-link-icon");
            style.width = size;
            style.height = size;
            style.flexShrink = 0;
            pickingMode = PickingMode.Ignore;
            tooltip = ConstellationPalette.GetKindLabel(kind);
            generateVisualContent += Draw;
        }

        private void Draw(MeshGenerationContext context)
        {
            Rect rect = contentRect;
            float size = Mathf.Min(rect.width, rect.height);
            if (size <= 0f)
                return;
            Vector2 origin = rect.center - new Vector2(size, size) * 0.5f;

            Painter2D painter = context.painter2D;
            painter.strokeColor = _color;
            painter.fillColor = _color;
            painter.lineWidth = Mathf.Max(1f, size * 0.12f);
            painter.lineCap = LineCap.Round;
            painter.lineJoin = LineJoin.Round;

            switch (Kind)
            {
                case EdgeKind.References: // two chain rings
                    Circle(0.34f, 0.5f, 0.24f, false);
                    Circle(0.66f, 0.5f, 0.24f, false);
                    break;

                case EdgeKind.UsesScript: // </>
                    Line(P(0.3f, 0.22f), P(0.06f, 0.5f), P(0.3f, 0.78f));
                    Line(P(0.7f, 0.22f), P(0.94f, 0.5f), P(0.7f, 0.78f));
                    Line(P(0.58f, 0.14f), P(0.42f, 0.86f));
                    break;

                case EdgeKind.PrefabInstance: // isometric cube
                    Shape(false, P(0.5f, 0.06f), P(0.92f, 0.28f), P(0.92f, 0.72f), P(0.5f, 0.94f), P(0.08f, 0.72f), P(0.08f, 0.28f));
                    Line(P(0.08f, 0.28f), P(0.5f, 0.5f), P(0.92f, 0.28f));
                    Line(P(0.5f, 0.5f), P(0.5f, 0.94f));
                    break;

                case EdgeKind.PrefabVariant: // a box and its copy
                    Shape(false, P(0.08f, 0.08f), P(0.62f, 0.08f), P(0.62f, 0.62f), P(0.08f, 0.62f));
                    Shape(true, P(0.38f, 0.38f), P(0.92f, 0.38f), P(0.92f, 0.92f), P(0.38f, 0.92f));
                    break;

                case EdgeKind.Inherits: // UML generalization: hollow triangle on a stem
                    Shape(false, P(0.5f, 0.06f), P(0.88f, 0.5f), P(0.12f, 0.5f));
                    Line(P(0.5f, 0.5f), P(0.5f, 0.94f));
                    break;

                case EdgeKind.FieldType: // a field slot holding a typed value
                    Shape(false, P(0.06f, 0.24f), P(0.94f, 0.24f), P(0.94f, 0.76f), P(0.06f, 0.76f));
                    Shape(true, P(0.2f, 0.38f), P(0.42f, 0.38f), P(0.42f, 0.62f), P(0.2f, 0.62f));
                    Line(P(0.56f, 0.5f), P(0.8f, 0.5f));
                    break;

                case EdgeKind.RequiresComponent: // "!" in a circle
                    Circle(0.5f, 0.5f, 0.42f, false);
                    Line(P(0.5f, 0.26f), P(0.5f, 0.56f));
                    Circle(0.5f, 0.74f, 0.07f, true);
                    break;

                case EdgeKind.EditorFor: // pencil
                    Shape(false, P(0.72f, 0.08f), P(0.92f, 0.28f), P(0.34f, 0.86f), P(0.1f, 0.9f), P(0.14f, 0.66f));
                    Line(P(0.6f, 0.2f), P(0.8f, 0.4f));
                    break;

                case EdgeKind.SoftReference: // dashed arrow (found by name, not by reference)
                    Line(P(0.06f, 0.5f), P(0.2f, 0.5f));
                    Line(P(0.34f, 0.5f), P(0.48f, 0.5f));
                    Line(P(0.62f, 0.5f), P(0.86f, 0.5f));
                    Line(P(0.64f, 0.26f), P(0.9f, 0.5f), P(0.64f, 0.74f));
                    break;

                case EdgeKind.SingletonAccess: // target: the one instance
                    Circle(0.5f, 0.5f, 0.42f, false);
                    Circle(0.5f, 0.5f, 0.16f, true);
                    break;

                case EdgeKind.StaticAccess: // bolt
                    Shape(true, P(0.6f, 0.04f), P(0.18f, 0.56f), P(0.46f, 0.56f), P(0.38f, 0.96f), P(0.82f, 0.42f), P(0.54f, 0.42f));
                    break;

                case EdgeKind.ComponentLookup: // magnifier
                    Circle(0.42f, 0.42f, 0.3f, false);
                    Line(P(0.64f, 0.64f), P(0.92f, 0.92f));
                    break;

                case EdgeKind.TypeUse: // T
                    Line(P(0.18f, 0.16f), P(0.82f, 0.16f));
                    Line(P(0.5f, 0.16f), P(0.5f, 0.88f));
                    break;

                case EdgeKind.DeclaredIn: // a page with a folded corner (the script file)
                    Shape(false, P(0.2f, 0.06f), P(0.62f, 0.06f), P(0.82f, 0.26f), P(0.82f, 0.94f), P(0.2f, 0.94f));
                    Line(P(0.62f, 0.06f), P(0.62f, 0.26f), P(0.82f, 0.26f));
                    Line(P(0.34f, 0.5f), P(0.68f, 0.5f));
                    Line(P(0.34f, 0.7f), P(0.68f, 0.7f));
                    break;

                default: // plain link
                    Line(P(0.1f, 0.5f), P(0.9f, 0.5f));
                    break;
            }

            return;

            Vector2 P(float x, float y) => origin + new Vector2(x, y) * size;

            void Line(params Vector2[] points)
            {
                painter.BeginPath();
                painter.MoveTo(points[0]);
                for (int i = 1; i < points.Length; i++)
                    painter.LineTo(points[i]);
                painter.Stroke();
            }

            void Shape(bool fill, params Vector2[] points)
            {
                painter.BeginPath();
                painter.MoveTo(points[0]);
                for (int i = 1; i < points.Length; i++)
                    painter.LineTo(points[i]);
                painter.ClosePath();
                if (fill)
                    painter.Fill();
                else
                    painter.Stroke();
            }

            void Circle(float x, float y, float radius, bool fill)
            {
                painter.BeginPath();
                painter.Arc(P(x, y), radius * size, Angle.Degrees(0f), Angle.Degrees(360f));
                painter.ClosePath();
                if (fill)
                    painter.Fill();
                else
                    painter.Stroke();
            }
        }
    }
}
