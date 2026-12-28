using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Constellation.Editor.UI
{
    /// <summary>Which settings are shown: those of the window they are opened from, or all of them (from the menu).</summary>
    internal enum SettingsScope
    {
        All,
        Maps,
        Lists,
    }

    /// <summary>
    /// Settings of Constellation, opened from the gear of its windows: one section per category; the plugin version
    /// always closes the list.
    /// </summary>
    public sealed class ConstellationSettingsWindow : EditorWindow
    {
        [MenuItem("Window/Constellation/Settings", false, 2100)] // apart, below the views
        public static void Open() => Open(SettingsScope.All);

        [SerializeField] private SettingsScope scope;

        internal static void Open(SettingsScope scope)
        {
            ConstellationSettingsWindow window = GetWindow<ConstellationSettingsWindow>(utility: true, title: "Constellation Settings");
            window.minSize = new Vector2(480f, 200f);
            window.scope = scope;
            window.rootVisualElement.Clear(); // already open, maybe for the other window
            window.CreateGUI();
            window.Show();
        }

        private VisualElement _rulesList;
        private IReadOnlyList<ArchitectureRule> _shownRules;
        private List<ArchitectureRule> _editedRules;

        /// <summary>The rules file may have changed meanwhile (pulled from version control): never edit an old copy.</summary>
        private void OnFocus()
        {
            if (_rulesList != null && ConstellationRules.Get() != _shownRules)
                LoadRules();
        }

        private void LoadRules()
        {
            _shownRules = ConstellationRules.Get();
            _editedRules = _shownRules.Select(r => new ArchitectureRule { from = r.from, to = r.to }).ToList();
            BuildRules();
        }

        private void SaveRules()
        {
            ConstellationRules.Save(_editedRules); // rules still missing a side stay in this window only
            _shownRules = ConstellationRules.Get();
        }

        /// <summary>A side of a rule: its name, typed or picked in the list of what the index holds.</summary>
        private void AddRuleSide(VisualElement row, string value, System.Action<string> set)
        {
            TextField field = new()
            {
                value = value,
                isDelayed = true,
                tooltip = "A folder (\"Assets/Scripts/UI\"), an assembly (\"Game.Runtime\") or a namespace (\"Game.UI\").",
            };
            field.RegisterValueChangedCallback(evt =>
            {
                set(evt.newValue.Trim());
                SaveRules();
            });
            row.Add(field);

            Button pick = new() { text = "▾" };
            pick.clicked += () =>
            {
                if (ConstellationIndex.Graph == null)
                    ShowNotification(new GUIContent("Scan the project first (Constellation window)"));
                else
                    new RuleNameDropdown(name => field.value = name).Show(field.worldBound);
            };
            pick.tooltip = "Pick a folder, an assembly or a namespace";
            row.Add(pick);
        }

        /// <summary>Searchable list of the folders, assemblies and namespaces of the index.</summary>
        private sealed class RuleNameDropdown : AdvancedDropdown
        {
            private readonly System.Action<string> _picked;

            public RuleNameDropdown(System.Action<string> picked) : base(new AdvancedDropdownState())
            {
                _picked = picked;
                minimumSize = new Vector2(320f, 300f);
            }

            protected override AdvancedDropdownItem BuildRoot()
            {
                (List<string> folders, List<string> assemblies, List<string> namespaces) =
                    ArchitectureRules.GetNames(ConstellationIndex.Graph, ScriptAssemblies.Build().GetAssembly);
                AdvancedDropdownItem root = new("Folder, assembly or namespace");
                foreach ((string title, List<string> names) in new[] { ("Folders", folders), ("Assemblies", assemblies), ("Namespaces", namespaces) })
                {
                    if (names.Count == 0)
                        continue;
                    AdvancedDropdownItem group = new(title);
                    foreach (string name in names)
                        group.AddChild(new AdvancedDropdownItem(name));
                    root.AddChild(group);
                }
                return root;
            }

            protected override void ItemSelected(AdvancedDropdownItem item) => _picked(item.name);
        }

        private void BuildRules()
        {
            _rulesList.Clear();
            if (ConstellationRules.Error != null)
            {
                _rulesList.Add(new HelpBox(ConstellationRules.Error, HelpBoxMessageType.Error));
                return;
            }
            foreach (ArchitectureRule rule in _editedRules)
            {
                VisualElement row = new();
                row.AddToClassList("cst-rule");
                AddRuleSide(row, rule.from, name => rule.from = name);
                row.Add(new Label("must not depend on"));
                AddRuleSide(row, rule.to, name => rule.to = name);
                row.Add(new Button(() =>
                {
                    _editedRules.Remove(rule);
                    SaveRules();
                    BuildRules();
                }) { text = "×", tooltip = "Remove this rule" });
                _rulesList.Add(row);
            }
            _rulesList.Add(new Button(() =>
            {
                _editedRules.Add(new ArchitectureRule());
                BuildRules();
            }) { text = "Add a rule" });
        }

        private void CreateGUI()
        {
            if (rootVisualElement.childCount > 0)
                return; // built by Open already
            StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(ConstellationWindow.StyleSheetPath);
            if (styleSheet != null)
                rootVisualElement.styleSheets.Add(styleSheet);
            rootVisualElement.AddToClassList("cst-settings");

            ScrollView sections = new(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
            rootVisualElement.Add(sections);

            // ---------- Constellation & project map ----------
            VisualElement map = AddSection(sections, "Constellation & project map");
            map.style.display = scope == SettingsScope.Lists ? DisplayStyle.None : DisplayStyle.Flex;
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
            VisualElement links = AddSection(sections, "Lists");
            links.style.display = scope == SettingsScope.Maps ? DisplayStyle.None : DisplayStyle.Flex;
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
                tooltip = "How elements are linked, in words: \"contains an instance of\", \"inherits from\", \"is looked up by\"… "
                          + "Without them, only the arrow is shown: → uses, ← is used by.",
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

            // ---------- Architecture rules ----------
            VisualElement rules = AddSection(sections, "Architecture rules (shared with the team)");
            Label where = new($"Saved in {ConstellationRules.FilePath}: commit it. Links that break a rule are red on the maps and listed in Diagnostics.");
            where.AddToClassList("cst-message");
            rules.Add(where);
            _rulesList = new VisualElement();
            rules.Add(_rulesList);
            LoadRules();

            ConstellationSettings.Changed += OnChanged;
            sections.RegisterCallback<DetachFromPanelEvent>(_ => ConstellationSettings.Changed -= OnChanged);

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
