using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static Constellation.Editor.Core.Localization;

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
            ConstellationSettingsWindow window = GetWindow<ConstellationSettingsWindow>(utility: true, title: Tr("settings.title"));
            window.minSize = new Vector2(480f, 200f);
            window.scope = scope;
            window.Rebuild(); // already open, maybe for the other window
            window.Show();
        }

        private void Rebuild()
        {
            rootVisualElement.Clear();
            CreateGUI();
        }

        private string _shownLanguage;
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
                tooltip = Tr("rules.side.tooltip"),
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
                    ShowNotification(new GUIContent(Tr("rules.scan_first")));
                else
                    new RuleNameDropdown(name => field.value = name).Show(field.worldBound);
            };
            pick.tooltip = Tr("rules.pick.tooltip");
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
                AdvancedDropdownItem root = new(Tr("rules.pick.title"));
                foreach ((string title, List<string> names) in new[] { (Tr("rules.pick.folders"), folders), (Tr("rules.pick.assemblies"), assemblies), (Tr("rules.pick.namespaces"), namespaces) })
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
                row.Add(new Label(Tr("rules.must_not_depend_on")));
                AddRuleSide(row, rule.to, name => rule.to = name);
                row.Add(new Button(() =>
                {
                    _editedRules.Remove(rule);
                    SaveRules();
                    BuildRules();
                }) { text = "×", tooltip = Tr("rules.remove") });
                _rulesList.Add(row);
            }
            _rulesList.Add(new Button(() =>
            {
                _editedRules.Add(new ArchitectureRule());
                BuildRules();
            }) { text = Tr("rules.add") });
        }

        private void CreateGUI()
        {
            if (rootVisualElement.childCount > 0)
                return; // built by Open already
            _shownLanguage = Localization.Current;
            titleContent = new GUIContent(Tr("settings.title"));
            StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(ConstellationWindow.StyleSheetPath);
            if (styleSheet != null)
                rootVisualElement.styleSheets.Add(styleSheet);
            rootVisualElement.AddToClassList("cst-settings");

            ScrollView sections = new(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
            rootVisualElement.Add(sections);

            // ---------- General: in every scope ----------
            VisualElement general = AddSection(sections, Tr("settings.general"));
            PopupField<string> language = new(Tr("settings.language"), Localization.GetLanguages(), ConstellationSettings.Language,
                Localization.GetLanguageName, Localization.GetLanguageName);
            language.tooltip = Tr("settings.language.tooltip");
            language.RegisterValueChangedCallback(evt => ConstellationSettings.Language = evt.newValue);
            general.Add(language);

            // ---------- Constellation & project map ----------
            VisualElement map = AddSection(sections, Tr("settings.maps"));
            map.style.display = scope == SettingsScope.Lists ? DisplayStyle.None : DisplayStyle.Flex;
            PopupField<NodeStyle> nodeStyle = CreateChoice(Tr("settings.node_style"), ConstellationSettings.NodeStyle, style => TrEnum(style));
            nodeStyle.tooltip = Tr("settings.node_style.tooltip");
            nodeStyle.RegisterValueChangedCallback(evt => ConstellationSettings.NodeStyle = evt.newValue);
            map.Add(nodeStyle);

            PopupField<HighlightTrigger> highlight = CreateChoice(Tr("settings.highlight"), ConstellationSettings.HighlightTrigger, trigger => TrEnum(trigger));
            highlight.tooltip = Tr("settings.highlight.tooltip");
            highlight.RegisterValueChangedCallback(evt => ConstellationSettings.HighlightTrigger = evt.newValue);
            map.Add(highlight);

            Toggle physics = new(Tr("settings.physics"))
            {
                value = ConstellationSettings.Physics,
                tooltip = Tr("settings.physics.tooltip"),
            };
            physics.RegisterValueChangedCallback(evt => ConstellationSettings.Physics = evt.newValue);
            map.Add(physics);

            // ---------- Links list ----------
            VisualElement links = AddSection(sections, Tr("settings.lists"));
            links.style.display = scope == SettingsScope.Maps ? DisplayStyle.None : DisplayStyle.Flex;
            Toggle details = new(Tr("settings.link_details"))
            {
                value = ConstellationSettings.ShowLinkDetails,
                tooltip = Tr("settings.link_details.tooltip"),
            };
            details.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkDetails = evt.newValue);
            links.Add(details);

            Toggle tags = new(Tr("settings.link_tags"))
            {
                value = ConstellationSettings.ShowLinkTags,
                tooltip = Tr("settings.link_tags.tooltip"),
            };
            tags.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkTags = evt.newValue);
            links.Add(tags);

            Toggle counts = new(Tr("settings.link_counts"))
            {
                value = ConstellationSettings.ShowLinkCounts,
                tooltip = Tr("settings.link_counts.tooltip"),
            };
            counts.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkCounts = evt.newValue);
            links.Add(counts);

            Toggle summaries = new(Tr("settings.summaries"))
            {
                value = ConstellationSettings.ShowLinkSummaries,
                tooltip = Tr("settings.summaries.tooltip"),
            };
            summaries.RegisterValueChangedCallback(evt => ConstellationSettings.ShowLinkSummaries = evt.newValue);
            links.Add(summaries);

            // ---------- Architecture rules ----------
            VisualElement rules = AddSection(sections, Tr("settings.rules"));
            Label where = new(Tr("settings.rules.where", ConstellationRules.FilePath));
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
                if (_shownLanguage != Localization.Current)
                {
                    rootVisualElement.schedule.Execute(Rebuild); // not while one of its fields is being changed
                    return;
                }
                nodeStyle.SetValueWithoutNotify(ConstellationSettings.NodeStyle);
                highlight.SetValueWithoutNotify(ConstellationSettings.HighlightTrigger);
                physics.SetValueWithoutNotify(ConstellationSettings.Physics);
                details.SetValueWithoutNotify(ConstellationSettings.ShowLinkDetails);
                tags.SetValueWithoutNotify(ConstellationSettings.ShowLinkTags);
                counts.SetValueWithoutNotify(ConstellationSettings.ShowLinkCounts);
                summaries.SetValueWithoutNotify(ConstellationSettings.ShowLinkSummaries);
            }
        }

        private static PopupField<TValue> CreateChoice<TValue>(string label, TValue value, System.Func<TValue, string> nameOf) =>
            new(label, System.Enum.GetValues(typeof(TValue)).Cast<TValue>().ToList(), value, nameOf, nameOf);

        private static VisualElement AddSection(VisualElement parent, string title)
        {
            Foldout section = new() { text = title, value = true };
            section.AddToClassList("cst-settings-section");
            parent.Add(section);
            return section;
        }
    }
}
