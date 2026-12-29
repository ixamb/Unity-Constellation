using Constellation.Editor.Core;
using UnityEngine;
using UnityEngine.UIElements;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Card of the hovered asset or code type (top left of the map): its glyph and name with its kind as tags,
    /// the full name and path, its links as counters, its build and usage status, and the summary of its
    /// documentation set apart at the bottom. Rich text is off everywhere: names like List&lt;T&gt; are shown as written.
    /// </summary>
    public sealed class NodeCardView : VisualElement
    {
        private static Color InBuildColor => ConstellationPalette.ForMap(new Color32(126, 211, 150, 255));
        private static Color NotInBuildColor => ConstellationPalette.ForMap(new Color(0.75f, 0.78f, 0.85f, 1f));

        private string _shownId;

        public NodeCardView()
        {
            AddToClassList("cst-card");
            pickingMode = PickingMode.Ignore;
        }

        /// <summary>Shows the card of <paramref name="item"/> (rebuilt only when the item changes).</summary>
        public void Show(MapItem item)
        {
            if (item.Id == _shownId && childCount > 0)
                return;
            _shownId = item.Id;
            Clear();
            NodeCard card = item.Card;

            // Title: glyph, name, tags.
            VisualElement header = Row("cst-card-header");
            header.Add(CreateGlyph(item));
            header.Add(Text(card.Title, "cst-card-title"));
            foreach (string tag in card.Tags)
            {
                Label chip = Text(tag, "cst-card-tag");
                chip.style.backgroundColor = new Color(item.Color.r, item.Color.g, item.Color.b, 0.28f);
                chip.style.color = Color.Lerp(item.Color, ConstellationPalette.Ink, 0.65f);
                header.Add(chip);
            }
            if (card.IsCenter)
                header.Add(Text(Tr("card.center"), "cst-card-tag", "cst-card-tag--center"));
            Add(header);

            // Where it is.
            if (card.FullName != null)
                Add(Text(card.FullName, "cst-card-subtitle", "cst-card-subtitle--name"));
            VisualElement pathRow = Row("cst-card-path-row");
            pathRow.Add(Text(card.Path, "cst-card-subtitle"));
            if (card.PathNote != null)
                pathRow.Add(Text("· " + card.PathNote, "cst-card-subtitle", "cst-card-note"));
            Add(pathRow);
            if (card.Assembly != null)
                Add(Field(Tr("card.assembly"), card.Assembly));

            // Links.
            if (card.Uses.HasValue || card.HiddenLinks > 0)
            {
                VisualElement stats = Row("cst-card-stats");
                if (card.Uses.HasValue)
                {
                    stats.Add(Stat(Tr("card.uses"), card.Uses.Value, null));
                    stats.Add(Stat(Tr("card.used_by"), card.UsedBy ?? 0, null));
                }
                if (card.HiddenLinks > 0)
                    stats.Add(Stat(Tr("card.not_shown"), card.HiddenLinks, ConstellationPalette.Highlight));
                Add(stats);
                if (card.HiddenLinks > 0 && !card.IsCenter)
                    Add(Text(Tr("card.recenter_hint"), "cst-card-hint"));
            }

            // Status.
            if (card.Build.Known)
                Add(Status(card.Build.Included ? Tr("build.included") : Tr("build.excluded"), card.Build.Reason,
                    card.Build.Included ? InBuildColor : NotInBuildColor));
            if (card.Unused)
                Add(Status(Tr("card.unused"), Tr("card.unused.reason"), ConstellationPalette.Unused));

            // Documentation.
            if (card.Summary != null)
                Add(CreateSummary(card.Summary, "cst-summary--card"));
        }

        /// <summary>The documentation of a type, set apart as in code: a bar, "///", then the text.</summary>
        public static VisualElement CreateSummary(string summary, string place)
        {
            VisualElement block = Row("cst-summary");
            block.AddToClassList(place);
            block.Add(Text("///", "cst-summary__mark"));
            block.Add(Text(summary, "cst-summary__text"));
            return block;
        }

        public void Hide()
        {
            _shownId = null;
            Clear();
        }

        private static VisualElement CreateGlyph(MapItem item)
        {
            VisualElement glyph = new();
            glyph.AddToClassList("cst-card-glyph");
            Node node = item.Node;
            Color color = item.Color;
            glyph.generateVisualContent += context =>
            {
                Vector2 center = glyph.contentRect.center;
                Painter2D painter = context.painter2D;
                if (node != null && node.IsCodeType)
                {
                    CodeTypeGlyph.Draw(painter, center, 4.5f, node.CodeType, node.CodeTraits, color);
                    return;
                }
                painter.fillColor = color;
                painter.BeginPath();
                painter.Arc(center, 5f, Angle.Degrees(0f), Angle.Degrees(360f));
                painter.Fill();
                painter.fillColor = new Color(1f, 1f, 1f, 0.85f);
                painter.BeginPath();
                painter.Arc(center, 1.8f, Angle.Degrees(0f), Angle.Degrees(360f));
                painter.Fill();
            };
            return glyph;
        }

        private static VisualElement Row(string className)
        {
            VisualElement row = new() { pickingMode = PickingMode.Ignore };
            row.AddToClassList(className);
            return row;
        }

        private static Label Text(string text, params string[] classNames)
        {
            Label label = new(text) { pickingMode = PickingMode.Ignore, enableRichText = false };
            foreach (string className in classNames)
                label.AddToClassList(className);
            return label;
        }

        private static VisualElement Field(string key, string value)
        {
            VisualElement row = Row("cst-card-field");
            row.Add(Text(key, "cst-card-key"));
            row.Add(Text(value, "cst-card-value"));
            return row;
        }

        private static VisualElement Stat(string label, int count, Color? color)
        {
            VisualElement stat = Row("cst-card-stat");
            Label number = Text(count.ToString(), "cst-card-stat-count");
            if (color.HasValue)
                number.style.color = color.Value;
            stat.Add(number);
            stat.Add(Text(label, "cst-card-stat-label"));
            return stat;
        }

        private static VisualElement Status(string title, string detail, Color color)
        {
            VisualElement row = Row("cst-card-status");
            VisualElement dot = new() { pickingMode = PickingMode.Ignore };
            dot.AddToClassList("cst-card-status-dot");
            dot.style.backgroundColor = color;
            row.Add(dot);
            Label name = Text(title, "cst-card-status-title");
            name.style.color = color;
            row.Add(name);
            if (!string.IsNullOrEmpty(detail))
                row.Add(Text(detail, "cst-card-value"));
            return row;
        }
    }
}
