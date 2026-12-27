using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Settings of Constellation, opened from the gear of its window: one section per category; the plugin version
    /// always closes the list.
    /// </summary>
    public sealed class ConstellationSettingsWindow : EditorWindow
    {
        public static void Open()
        {
            ConstellationSettingsWindow window = GetWindow<ConstellationSettingsWindow>(utility: true, title: "Constellation Settings");
            window.minSize = new Vector2(340f, 200f);
            window.Show();
        }

        private void CreateGUI()
        {
            StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(ConstellationWindow.StyleSheetPath);
            if (styleSheet != null)
                rootVisualElement.styleSheets.Add(styleSheet);
            rootVisualElement.AddToClassList("cst-settings");

            ScrollView sections = new(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
            rootVisualElement.Add(sections);

            // ---------- Constellation & project map ----------
            VisualElement map = AddSection(sections, "Constellation & project map");
            EnumField nodeStyle = new("Node style", ConstellationSettings.NodeStyle)
            {
                tooltip = "Circles: a star per asset, its name beside it.\n"
                          + "Boxes: a box per asset in the color of its kind, its name written inside.\n"
                          + "Collapsed folders stay round (their size tells how many assets they hold).",
            };
            nodeStyle.RegisterValueChangedCallback(evt => ConstellationSettings.NodeStyle = (NodeStyle)evt.newValue);
            map.Add(nodeStyle);

            EnumField highlight = new("Highlight links on", ConstellationSettings.HighlightTrigger)
            {
                tooltip = "Hover: passing the mouse over an item brings out its direct links.\n"
                          + "Click: click an item, a link or a zone to bring them out; they stay while the mouse moves "
                          + "on (handy on tangled maps). Click it again, click the background or press Esc to clear.",
            };
            highlight.RegisterValueChangedCallback(evt => ConstellationSettings.HighlightTrigger = (HighlightTrigger)evt.newValue);
            map.Add(highlight);

            Toggle physics = new("Physics")
            {
                value = ConstellationSettings.Physics,
                tooltip = "On: items attract and repel each other until the map settles.\n"
                          + "Off: items are placed at once, in columns, with room for their names; nothing moves by itself. "
                          + "Best for large projects, where the simulation slows the editor down.\n"
                          + "Each mode keeps its own layouts.",
            };
            physics.RegisterValueChangedCallback(evt => ConstellationSettings.Physics = evt.newValue);
            map.Add(physics);

            // ---------- Links list ----------
            VisualElement links = AddSection(sections, "Links list");
            Toggle details = new("Show link details")
            {
                value = ConstellationSettings.ShowLinkDetails,
                tooltip = "Under each link, show where the reference is inside the source asset: object, component "
                          + "and field (\"Player/Body › Health (script)\", \"Player › Hud.target\"), overrides marked.",
            };
            details.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkDetails = evt.newValue);
            links.Add(details);

            Toggle tags = new("Show link tags")
            {
                value = ConstellationSettings.ShowLinkTags,
                tooltip = "After each asset, how it is linked: \"instance\", \"variant of\", \"script\", \"inherits\", \"field\"…",
            };
            tags.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkTags = evt.newValue);
            links.Add(tags);

            Toggle counts = new("Show link counts")
            {
                value = ConstellationSettings.ShowLinkCounts,
                tooltip = "After each asset, how many links it has in the same direction: what expanding it shows.",
            };
            counts.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkCounts = evt.newValue);
            links.Add(counts);

            Toggle summaries = new("Show code summaries")
            {
                value = ConstellationSettings.ShowLinkSummaries,
                tooltip = "Under each class, interface, struct… the summary of its documentation (///), on one line; "
                          + "in full in the header. The tooltip of a row always has it.",
            };
            summaries.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkSummaries = evt.newValue);
            links.Add(summaries);

            ConstellationSettings.Changed += OnChanged;
            rootVisualElement.RegisterCallback<DetachFromPanelEvent>(_ => ConstellationSettings.Changed -= OnChanged);

            // ---------- About: always last ----------
            Label version = new($"Constellation {ConstellationSettings.PluginVersion}");
            version.AddToClassList("cst-settings-version");
            rootVisualElement.Add(version);
            return;

            // Kept in sync when a setting changes elsewhere (another window, a script).
            void OnChanged()
            {
                nodeStyle.SetValueWithoutNotify(ConstellationSettings.NodeStyle);
                highlight.SetValueWithoutNotify(ConstellationSettings.HighlightTrigger);
                physics.SetValueWithoutNotify(ConstellationSettings.Physics);
                details.SetValueWithoutNotify(ConstellationSettings.ShowLinkDetails);
                tags.SetValueWithoutNotify(ConstellationSettings.ShowLinkTags);
                counts.SetValueWithoutNotify(ConstellationSettings.ShowLinkCounts);
                summaries.SetValueWithoutNotify(ConstellationSettings.ShowLinkSummaries);
            }
        }

        private static VisualElement AddSection(VisualElement parent, string title)
        {
            Foldout section = new() { text = title, value = true };
            section.AddToClassList("cst-settings-section");
            parent.Add(section);
            return section;
        }
    }
}
