using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Constellation.Editor.UI
{
    /// <summary>Settings of Constellation, opened from the gear of its window; the plugin version closes the list.</summary>
    public sealed class ConstellationSettingsWindow : EditorWindow
    {
        public static void Open()
        {
            var window = GetWindow<ConstellationSettingsWindow>(utility: true, title: "Constellation Settings");
            window.minSize = new Vector2(320f, 140f);
            window.Show();
        }

        private void CreateGUI()
        {
            StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(ConstellationWindow.StyleSheetPath);
            if (styleSheet != null)
                rootVisualElement.styleSheets.Add(styleSheet);
            rootVisualElement.AddToClassList("cst-settings");

            Label displayHeader = new("Display");
            displayHeader.AddToClassList("cst-settings-header");
            rootVisualElement.Add(displayHeader);

            EnumField nodeStyle = new("Node style", ConstellationSettings.NodeStyle)
            {
                tooltip = "Circles: a star per asset, its name beside it.\n"
                          + "Boxes: a box per asset in the color of its kind, its name written inside.\n"
                          + "Collapsed folders stay round (their size tells how many assets they hold).",
            };
            nodeStyle.RegisterValueChangedCallback(evt => ConstellationSettings.NodeStyle = (NodeStyle)evt.newValue);
            rootVisualElement.Add(nodeStyle);

            // Kept in sync when the setting changes elsewhere (another project window, a script).
            void OnChanged() => nodeStyle.SetValueWithoutNotify(ConstellationSettings.NodeStyle);
            ConstellationSettings.Changed += OnChanged;
            rootVisualElement.RegisterCallback<DetachFromPanelEvent>(_ => ConstellationSettings.Changed -= OnChanged);

            rootVisualElement.Add(new VisualElement { style = { flexGrow = 1 } });

            Label version = new($"Constellation {ConstellationSettings.PluginVersion}");
            version.AddToClassList("cst-settings-version");
            rootVisualElement.Add(version);
        }
    }
}
