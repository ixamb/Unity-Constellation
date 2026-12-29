using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// What the two windows share: the scan, its options and status, and the element they are centered on.
    /// <see cref="ConstellationWindow"/> draws the maps, <see cref="ConstellationListWindow"/> holds the lists.
    /// They only ping and select assets, except the deletion of unused ones, asked for and confirmed by the user.
    /// </summary>
    public abstract class ConstellationWindowBase : EditorWindow
    {
        internal const string StyleSheetPath = "Packages/com.ixamb.unity-constellation/Editor/UI/ConstellationWindow.uss";
        private const string IconFolder = "Packages/com.ixamb.unity-constellation/Editor/UI/Icons";

        /// <summary>Views of both windows (serialized: only add at the end).</summary>
        protected enum View
        {
            Links,
            Unused,
            Constellation,
            Map,
            Impact,
            Path,
            Diagnostics,
            Changes,
        }

        /// <summary>In the order of the view menus.</summary>
        private static readonly (View view, string label)[] Views =
        {
            (View.Map, "view.map"),
            (View.Constellation, "view.constellation"),
            (View.Links, "view.links"),
            (View.Impact, "view.impact"),
            (View.Path, "view.path"),
            (View.Diagnostics, "view.diagnostics"),
            (View.Changes, "view.changes"),
            (View.Unused, "view.unused"),
        };

        /// <summary>
        /// Filters and options kept across windows and editor sessions, per user and per project (EditorPrefs).
        /// The window's own serialized fields only live as long as the window.
        /// </summary>
        [System.Serializable]
        protected sealed class Preferences
        {
            public LinkGroup visibleLinks = LinkGroup.All;

            /// <summary>
            /// 1: the code-usage link groups exist; 2: the declarations group exists; 3: the list window follows the
            /// selection on its own (older preferences did not know them).
            /// </summary>
            public int version;
            public int hiddenKinds;
            public int graphDepth = 2;
            public NeighborhoodDirection graphDirection;
            public bool highlightUnused;
            public int mapGrouping;
            public bool showAssemblyReferences = true;
            public bool showZones = true;
            public bool showBuildStatus = true;
            /// <summary>Former place of "show link details" (now in <see cref="ConstellationSettings"/>): read once, to carry it over.</summary>
            public bool showDetails = true;
            public bool followSelection;
            public bool listFollowSelection;
            public bool includePackages;
            public bool excludePlugins;
            /// <summary>Former place of the node style (now in <see cref="ConstellationSettings"/>): read once, to carry it over.</summary>
            public int nodeStyle;
        }

        private static string PreferencesKey => "Constellation.Preferences." + PlayerSettings.productGUID;

        [SerializeField] protected string targetGuid;
        [SerializeField] private bool followSelection;
        [SerializeField] private bool includePackages;

        /// <summary>Leave "Plugins" / "Plugin" folders out of the scan.</summary>
        [SerializeField] private bool excludePlugins;
        [SerializeField] protected View view;

        // Script → assembly, rebuilt when the index changes.
        private ScriptAssemblies _scriptAssemblies;
        private int _scriptAssembliesRevision = -1;

        private ToolbarMenu _viewMenu;
        private ObjectField _targetField;
        private Toggle _followToggle;
        private Toggle _packagesToggle;
        private Toggle _pluginsToggle;
        private ToolbarButton _scanButton;
        private ToolbarButton _updateButton;
        private HelpBox _staleBox;
        private HelpBox _binaryBox;
        protected ScrollView _content;
        private string _shownLanguage;
        private Label _statusLabel;

        private ScanScope CurrentScope => ScanScopes.WithPluginsExcluded(
            includePackages ? ScanScope.AssetsAndPackages : ScanScope.Assets,
            excludePlugins);

        // ---------- What each window adds ----------

        /// <summary>True: the window of the maps; false: the window of the lists.</summary>
        protected abstract bool ShowsMaps { get; }

        protected abstract string Title { get; }

        /// <summary>Fields next to the one of the target.</summary>
        protected virtual void AddToolbarFields(Toolbar toolbar) { }

        /// <summary>What stands between the toolbar and the text content.</summary>
        protected virtual void AddViewElements() { }

        protected virtual void AddExports(ToolbarMenu menu) { }

        protected virtual void AddIndexActions(DropdownMenu menu) { }

        /// <summary>Shows or hides the controls that depend on the view; runs at each refresh, even without an index.</summary>
        protected virtual void UpdateControls(DependencyGraph graph) { }

        /// <summary>Fills the view. <paramref name="target"/> is set in the views centered on an element.</summary>
        protected abstract void ShowView(DependencyGraph graph, Node target);

        protected virtual void ReadPreferences(Preferences preferences) { }

        protected virtual void WritePreferences(Preferences preferences) { }

        /// <summary>The saved layouts were deleted: the one on screen must not be saved again.</summary>
        protected virtual void ForgetShownLayout() { }

        // ---------- Views, in this window or the other ----------

        private static bool IsMap(View view) => view == View.Map || view == View.Constellation;

        /// <summary>Views about one element, the one of the toolbar field.</summary>
        private static bool IsCentered(View view) =>
            view == View.Links || view == View.Constellation || view == View.Impact || view == View.Path;

        private static ConstellationWindowBase OpenWindowOf(View view) =>
            IsMap(view) ? ConstellationWindow.Open() : ConstellationListWindow.Open();

        /// <summary>Opens a view in its window; scans the project if it never was.</summary>
        protected static void OpenView(View view)
        {
            ConstellationWindowBase window = OpenWindowOf(view);
            if (ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(window.CurrentScope);
            window.SetView(view);
        }

        /// <summary>Opens a view centered on the selected asset, in its window.</summary>
        protected static void OpenViewOfSelection(View view) => OpenWindowOf(view).FocusOn(
            AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(Selection.activeObject)), scanIfNeeded: true, view);

        /// <summary>One asset, and only one: the views show a single element.</summary>
        protected static bool IsAssetSelected()
        {
            if (Selection.assetGUIDs.Length != 1)
                return false;
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return !string.IsNullOrEmpty(path) && !AssetDatabase.IsValidFolder(path);
        }

        protected static T Open<T>() where T : ConstellationWindowBase
        {
            T window = GetWindow<T>();
            window.minSize = new Vector2(320, 200);
            window.Show();
            return window;
        }

        /// <summary>
        /// Shows the element with the given id, in <paramref name="showView"/> (which may open the other window) or in
        /// the current view.
        /// </summary>
        protected void FocusOn(string guid, bool scanIfNeeded, View? showView = null)
        {
            View newView = showView ?? (IsCentered(view) ? view : ShowsMaps ? View.Constellation : View.Links);
            if (IsMap(newView) != ShowsMaps)
            {
                if (view == View.Map)
                    targetGuid = ResolveTarget(guid); // "Show path with…" then starts from it
                OpenWindowOf(newView).FocusOn(guid, scanIfNeeded, newView);
                return;
            }
            targetGuid = ResolveTarget(guid);
            view = newView;
            if (scanIfNeeded && ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(CurrentScope); // raises Changed, which refreshes
            Refresh();
        }

        protected void SetView(View newView)
        {
            view = newView;
            Refresh();
        }

        /// <summary>"Entry point": what the type uses no longer counts in the diagnostics.</summary>
        protected static void AppendEntryPoint(DropdownMenu menu, Node node)
        {
            if (!node.IsCodeType)
                return;
            menu.AppendAction(Tr("menu.entry_point"), _ => ConstellationRules.ToggleEntryPoint(node.Id),
                _ => ConstellationRules.Error != null ? DropdownMenuAction.Status.Disabled
                    : ConstellationRules.GetEntryPoints().Contains(node.Id) ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
        }

        /// <summary>"Show path with X": between this element and the one the window is centered on.</summary>
        protected void AppendShowPath(DropdownMenu menu, Node node)
        {
            if (ConstellationIndex.Graph == null || node.Id == targetGuid
                || !ConstellationIndex.Graph.TryGetNode(targetGuid, out Node target))
                return;
            menu.AppendAction(Tr("menu.show_path_with", target.Name), _ => ConstellationListWindow.OpenPath(target.Id, node.Id));
        }

        // ---------- Life of the window ----------

        protected virtual void OnEnable()
        {
            UpdateTitle(); // here rather than in Open: windows restored with the editor layout get it too
            if (IsMap(view) != ShowsMaps)
                view = ShowsMaps ? View.Map : View.Links; // new window, or one from before the lists had their own
            LoadPreferences();
            ConstellationIndex.Changed += Refresh;
            ConstellationSettings.Changed += OnSettingsChanged;
            ConstellationRules.Changed += Refresh;
        }

        protected virtual void OnDisable()
        {
            SavePreferences();
            ConstellationIndex.Changed -= Refresh;
            ConstellationSettings.Changed -= OnSettingsChanged;
            ConstellationRules.Changed -= Refresh;
        }

        private void UpdateTitle() => titleContent = new GUIContent(Title, AssetDatabase.LoadAssetAtPath<Texture2D>(
                $"{IconFolder}/{(EditorGUIUtility.isProSkin ? "d_" : string.Empty)}Constellation.png"));

        protected virtual void OnSettingsChanged()
        {
            if (_content != null && _shownLanguage != Localization.Current)
                RebuildGUI();
            else
                Refresh();
        }

        /// <summary>Builds the window again: every text is in the former language.</summary>
        protected virtual void RebuildGUI()
        {
            UpdateTitle();
            rootVisualElement.Clear();
            CreateGUI();
        }

        /// <summary>A script file declaring a single type is shown as that type (the file only groups types).</summary>
        private static string ResolveTarget(string id)
        {
            DependencyGraph graph = ConstellationIndex.Graph;
            if (graph == null || !graph.TryGetNode(id, out Node node) || !node.IsFileWithTypes)
                return id;
            List<Node> types = CodeTypeNodes.GetTypes(graph, node).Take(2).ToList();
            return types.Count == 1 ? types[0].Id : id;
        }

        protected void OnSelectionChange()
        {
            if (!followSelection || !IsCentered(view))
                return;
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path))
                return;
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (ResolveTarget(guid) != targetGuid)
                FocusOn(guid, scanIfNeeded: false);
        }

        protected void CreateGUI()
        {
            _shownLanguage = Localization.Current;
            StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (styleSheet != null)
                rootVisualElement.styleSheets.Add(styleSheet);
            rootVisualElement.AddToClassList("cst-root");

            Toolbar toolbar = new();
            _viewMenu = new ToolbarMenu();
            foreach ((View item, string label) in Views.Where(v => IsMap(v.view) == ShowsMaps))
            {
                _viewMenu.menu.AppendAction(Tr(label), _ => SetView(item),
                    _ => view == item ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            toolbar.Add(_viewMenu);

            _targetField = new ObjectField { objectType = typeof(Object), allowSceneObjects = false };
            _targetField.AddToClassList("cst-toolbar-target");
            _targetField.RegisterValueChangedCallback(evt =>
            {
                string path = AssetDatabase.GetAssetPath(evt.newValue);
                FocusOn(string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path), scanIfNeeded: false);
            });
            toolbar.Add(_targetField);

            AddToolbarFields(toolbar);

            _followToggle = new Toggle
            {
                text = Tr("toolbar.follow_selection"),
                value = followSelection,
                tooltip = Tr("toolbar.follow_selection.tooltip"),
            };
            _followToggle.AddToClassList("cst-toolbar-checkbox");
            _followToggle.RegisterValueChangedCallback(evt =>
            {
                followSelection = evt.newValue;
                SavePreferences();
                if (followSelection)
                    OnSelectionChange();
            });
            toolbar.Add(_followToggle);

            // Scan settings are real checkboxes (not toolbar push buttons): they change what is read, not the view.
            _packagesToggle = new Toggle
            {
                text = Tr("toolbar.include_packages"),
                tooltip = Tr("toolbar.include_packages.tooltip"),
                value = includePackages,
            };
            _packagesToggle.AddToClassList("cst-toolbar-checkbox");
            _pluginsToggle = new Toggle
            {
                text = Tr("toolbar.exclude_plugins"),
                tooltip = Tr("toolbar.exclude_plugins.tooltip"),
                value = excludePlugins,
            };
            _pluginsToggle.AddToClassList("cst-toolbar-checkbox");

            _packagesToggle.RegisterValueChangedCallback(evt =>
            {
                includePackages = evt.newValue;
                OnScopeChanged();
            });
            _pluginsToggle.RegisterValueChangedCallback(evt =>
            {
                excludePlugins = evt.newValue;
                OnScopeChanged();
            });
            toolbar.Add(_packagesToggle);
            toolbar.Add(_pluginsToggle);
            toolbar.Add(CreateExportMenu());

            _updateButton = new ToolbarButton(() => ConstellationIndex.ApplyPendingChanges());
            toolbar.Add(_updateButton);
            _scanButton = new ToolbarButton(() => ConstellationIndex.Rebuild(CurrentScope));
            toolbar.Add(_scanButton);
            toolbar.Add(CreateIndexMenu());
            toolbar.Add(new VisualElement { style = { flexGrow = 1 } }); // pushes the gear to the right end
            toolbar.Add(CreateSettingsButton());
            rootVisualElement.Add(toolbar);

            _staleBox = new HelpBox(string.Empty, HelpBoxMessageType.Warning);
            rootVisualElement.Add(_staleBox);

            _binaryBox = new HelpBox(string.Empty, HelpBoxMessageType.Info);
            rootVisualElement.Add(_binaryBox);

            AddViewElements();

            _content = new ScrollView(ScrollViewMode.Vertical);
            _content.AddToClassList("cst-content");
            rootVisualElement.Add(_content);

            _statusLabel = new Label();
            _statusLabel.AddToClassList("cst-status");
            rootVisualElement.Add(_statusLabel);

            Refresh();
            return;

            // Changing the scope rescans right away (if the project was already scanned). If the user cancels
            // the scan, the refresh sets the checkboxes back to the scope of the index actually shown.
            void OnScopeChanged()
            {
                if (ConstellationIndex.Graph != null && ConstellationIndex.Scope != CurrentScope)
                    ConstellationIndex.Rebuild(CurrentScope);
                Refresh();
            }
        }

        /// <summary>The saved preferences, brought up to date; the defaults if there are none or they are unreadable.</summary>
        private static Preferences GetPreferences()
        {
            Preferences preferences = new();
            string json = EditorPrefs.GetString(PreferencesKey, null);
            if (string.IsNullOrEmpty(json))
                return preferences;
            try
            {
                JsonUtility.FromJsonOverwrite(json, preferences);
            }
            catch (System.ArgumentException)
            {
                return new Preferences();
            }
            if (preferences.version < 1)
                preferences.visibleLinks |= LinkGroup.Singletons | LinkGroup.StaticAccesses | LinkGroup.ComponentLookups; // new groups: shown
            if (preferences.version < 2)
                preferences.visibleLinks |= LinkGroup.Declarations;
            if (preferences.version < 3)
                preferences.listFollowSelection = preferences.followSelection;
            if (preferences.version < 4)
                preferences.visibleLinks |= LinkGroup.TypeUses;
            return preferences;
        }

        private void LoadPreferences()
        {
            Preferences preferences = GetPreferences();
            if (!ConstellationSettings.HasShowLinkDetails && !preferences.showDetails)
                ConstellationSettings.ShowLinkDetails = false; // chosen before the settings window existed
            if (!ConstellationSettings.HasNodeStyle && preferences.nodeStyle != 0 && System.Enum.IsDefined(typeof(NodeStyle), preferences.nodeStyle))
                ConstellationSettings.NodeStyle = (NodeStyle)preferences.nodeStyle; // chosen before the settings window existed
            followSelection = ShowsMaps ? preferences.followSelection : preferences.listFollowSelection;
            includePackages = preferences.includePackages;
            excludePlugins = preferences.excludePlugins;
            ReadPreferences(preferences);
        }

        /// <summary>Stores the options of this window, and leaves those of the other one as they are.</summary>
        private void SavePreferences()
        {
            Preferences preferences = GetPreferences();
            preferences.version = 4;
            preferences.showDetails = ConstellationSettings.ShowLinkDetails;
            if (ShowsMaps)
                preferences.followSelection = followSelection;
            else
                preferences.listFollowSelection = followSelection;
            preferences.includePackages = includePackages;
            preferences.excludePlugins = excludePlugins;
            WritePreferences(preferences);
            string json = JsonUtility.ToJson(preferences);
            if (json != EditorPrefs.GetString(PreferencesKey, null))
                EditorPrefs.SetString(PreferencesKey, json);
        }

        protected void Refresh()
        {
            if (_content == null)
                return; // UI not built yet

            DependencyGraph graph = ConstellationIndex.Graph;
            if (graph != null)
            {
                // The index is shared: the other window may have scanned with other options.
                includePackages = ScanScopes.GetBase(ConstellationIndex.Scope) == ScanScope.AssetsAndPackages;
                excludePlugins = ScanScopes.ExcludesPlugins(ConstellationIndex.Scope);
                _packagesToggle.SetValueWithoutNotify(includePackages);
                _pluginsToggle.SetValueWithoutNotify(excludePlugins);
            }
            SavePreferences(); // every filter or option change ends with a refresh

            _scanButton.text = graph == null ? Tr("toolbar.scan") : Tr("toolbar.rescan");
            UpdateStatus(graph);
            _viewMenu.text = Tr(Views.First(v => v.view == view).label);
            _targetField.style.display = IsCentered(view) ? DisplayStyle.Flex : DisplayStyle.None;
            _followToggle.style.display = _targetField.style.display; // only the views centered on an asset follow it
            UpdateControls(graph);

            Node target = null;
            graph?.TryGetNode(targetGuid, out target);
            ShowInField(_targetField, target, targetGuid);

            _content.Clear();
            if (graph == null)
            {
                AddMessage(Tr("message.not_scanned"));
                return;
            }
            if (IsCentered(view) && string.IsNullOrEmpty(targetGuid))
            {
                AddMessage(Tr("message.pick_asset"));
                return;
            }
            if (IsCentered(view) && target == null)
            {
                AddMessage(Tr("message.not_in_index"));
                return;
            }
            ShowView(graph, target);
        }

        protected static void ShowInField(ObjectField field, Node node, string guid)
        {
            string path = node?.Path ?? (string.IsNullOrEmpty(guid) ? null : AssetDatabase.GUIDToAssetPath(guid));
            field.SetValueWithoutNotify(string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadMainAssetAtPath(path));
        }

        private ToolbarMenu CreateExportMenu()
        {
            ToolbarMenu menu = new() { text = Tr("export.menu") };
            AddExports(menu);
            AddProject("JSON…", ExportFormat.Json);
            AddProject("Graphviz (.dot)…", ExportFormat.Dot);
            AddProject("Mermaid (.mmd)…", ExportFormat.Mermaid);
            return menu;

            void AddProject(string label, ExportFormat format) => menu.menu.AppendAction(Tr("export.menu.whole_project", label), _ =>
                ConstellationExport.SaveWithDialog(GraphSlice.FromGraph(ConstellationIndex.Graph), format, "project-constellation"), WhenIndexed);
        }

        protected static DropdownMenuAction.Status WhenIndexed(DropdownMenuAction _) =>
            ConstellationIndex.Graph != null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;

        /// <summary>Gear at the end of the toolbar: opens the settings of this window.</summary>
        private ToolbarButton CreateSettingsButton()
        {
            ToolbarButton button = new(() => ConstellationSettingsWindow.Open(ShowsMaps ? SettingsScope.Maps : SettingsScope.Lists)) { tooltip = Tr("NodeKind.Settings") };
            button.AddToClassList("cst-settings-button");
            Texture gear = EditorGUIUtility.FindTexture(EditorGUIUtility.isProSkin ? "d_SettingsIcon" : "SettingsIcon")
                           ?? EditorGUIUtility.FindTexture("_Popup");
            if (gear != null)
                button.Add(new Image { image = gear, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
            else
                button.text = "⚙";
            return button;
        }

        private ToolbarMenu CreateIndexMenu()
        {
            ToolbarMenu menu = new() { text = Tr("index.menu") };
            menu.menu.AppendAction(Tr("index.menu.auto_update"), _ => ConstellationIndex.AutoUpdate = !ConstellationIndex.AutoUpdate,
                _ => ConstellationIndex.AutoUpdate ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            menu.menu.AppendAction(Tr("index.menu.apply_changes"), _ => ConstellationIndex.ApplyPendingChanges(),
                _ => ConstellationIndex.PendingChangeCount > 0 && ConstellationIndex.RescanReason == null
                    ? DropdownMenuAction.Status.Normal
                    : DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction(Tr("index.menu.full_rescan"), _ => ConstellationIndex.Rebuild(CurrentScope));
            menu.menu.AppendSeparator();
            AddIndexActions(menu.menu);
            menu.menu.AppendAction(Tr("index.menu.delete_cache"), _ =>
            {
                if (EditorUtility.DisplayDialog("Constellation", Tr("index.delete_cache.confirm"), Tr("common.delete"), Tr("common.cancel")))
                {
                    ConstellationLayouts.Clear();
                    foreach (ConstellationWindowBase window in Resources.FindObjectsOfTypeAll<ConstellationWindowBase>())
                        window.ForgetShownLayout();
                    ConstellationIndex.DeleteCache();
                }
            });
            return menu;
        }

        private void UpdateStatus(DependencyGraph graph)
        {
            int pending = ConstellationIndex.PendingChangeCount;
            _updateButton.text = Tr("toolbar.update", pending);
            _updateButton.style.display = graph != null && pending > 0 && ConstellationIndex.RescanReason == null
                ? DisplayStyle.Flex
                : DisplayStyle.None;

            if (graph == null)
            {
                _statusLabel.text = Tr("status.no_index");
                _staleBox.style.display = DisplayStyle.None;
                _binaryBox.style.display = DisplayStyle.None;
                return;
            }

            string scope = ScanScopes.GetLabel(ConstellationIndex.Scope);
            string origin = ConstellationIndex.LoadedFromCache
                ? Tr("status.cached_scan", ConstellationIndex.LastScanTime, ConstellationIndex.LoadDuration.TotalMilliseconds)
                : Tr("status.scanned", ConstellationIndex.LastScanTime, ConstellationIndex.LastScanDuration.TotalSeconds);
            string update = ConstellationIndex.LastUpdateCount > 0
                ? " · " + Tr("status.updated", ConstellationIndex.LastUpdateTime, ConstellationIndex.LastUpdateCount, ConstellationIndex.LastUpdateDuration.TotalMilliseconds)
                : string.Empty;
            _statusLabel.text = Tr("status.counts", graph.NodeCount, graph.EdgeCount) + $" · {scope} · {origin}{update}";

            string warning = null;
            if (ConstellationIndex.RescanReason != null)
                warning = ConstellationIndex.RescanReason + " " + Tr("stale.rescan_to_update");
            else if (pending > 0 && !ConstellationIndex.AutoUpdate)
                warning = Tr("stale.assets_changed_no_auto_update", pending);
            else if (ConstellationIndex.CodeLinksPending)
                warning = Tr("stale.scripts_changed");
            _staleBox.text = warning ?? string.Empty;
            _staleBox.style.display = warning == null ? DisplayStyle.None : DisplayStyle.Flex;

            int binary = ConstellationIndex.BinaryFilesSkipped;
            _binaryBox.text = Tr("status.binary_skipped", binary);
            _binaryBox.style.display = binary > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        protected void AddMessage(string message)
        {
            Label label = new(message);
            label.AddToClassList("cst-message");
            _content.Add(label);
        }

        protected static void Ping(Node node)
        {
            Object asset = AssetDatabase.LoadMainAssetAtPath(node.Path);
            if (asset != null)
                EditorGUIUtility.PingObject(asset);
        }

        protected ScriptAssemblies GetScriptAssemblies()
        {
            if (_scriptAssemblies == null || _scriptAssembliesRevision != ConstellationIndex.Revision)
            {
                _scriptAssemblies = ScriptAssemblies.Build();
                _scriptAssembliesRevision = ConstellationIndex.Revision;
            }
            return _scriptAssemblies;
        }

        // Checked again when the index or the rules change.
        private RuleReport _ruleReport;
        private int _ruleReportRevision = -1;
        private IReadOnlyList<ArchitectureRule> _ruleReportRules;

        protected RuleReport CheckRules(DependencyGraph graph)
        {
            IReadOnlyList<ArchitectureRule> rules = ConstellationRules.Get();
            if (_ruleReport == null || _ruleReportRevision != ConstellationIndex.Revision || _ruleReportRules != rules)
            {
                _ruleReport = ArchitectureRules.Check(graph, rules, GetScriptAssemblies().GetAssembly);
                _ruleReportRevision = ConstellationIndex.Revision;
                _ruleReportRules = rules;
            }
            return _ruleReport;
        }
    }
}
