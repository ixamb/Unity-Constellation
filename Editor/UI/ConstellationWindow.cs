using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// "Focus" view: for one asset, shows what it depends on and what references it, as lazily
    /// expandable trees. Read-only: it only pings and selects assets, never modifies them.
    /// </summary>
    public sealed class ConstellationWindow : EditorWindow
    {
        internal const string StyleSheetPath = "Packages/com.ixamb.unity-constellation/Editor/UI/ConstellationWindow.uss";
        private const int MaxChildrenShown = 500;

        private enum View
        {
            Links,
            Unused,
            Constellation,
            Map,
            Impact,
            Path,
            Problems,
            Changes,
        }

        /// <summary>"Expand one level" stops before the map shows more items than this.</summary>
        private const int MaxExpandedItems = 600;

        /// <summary>
        /// Filters and options kept across windows and editor sessions, per user and per project (EditorPrefs).
        /// The window's own serialized fields only live as long as the window.
        /// </summary>
        [System.Serializable]
        private sealed class Preferences
        {
            public LinkGroup visibleLinks = LinkGroup.All;

            /// <summary>1: the code-usage link groups exist; 2: the declarations group exists (older preferences did not know them).</summary>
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
            public bool includePackages;
            public bool excludePlugins;
            /// <summary>Former place of the node style (now in <see cref="ConstellationSettings"/>): read once, to carry it over.</summary>
            public int nodeStyle;
        }

        private static string PreferencesKey => "Constellation.Preferences." + PlayerSettings.productGUID;

        private string _savedPreferences;

        [SerializeField] private string targetGuid;

        /// <summary>Path view: the other end of the path, from or to the target.</summary>
        [SerializeField] private string pathGuid;
        [SerializeField] private bool followSelection;
        [SerializeField] private bool includePackages;

        /// <summary>Leave "Plugins" / "Plugin" folders out of the scan.</summary>
        [SerializeField] private bool excludePlugins;
        [SerializeField] private View view;
        [SerializeField] private int graphDepth = 2;
        [SerializeField] private NeighborhoodDirection graphDirection;
        [SerializeField] private LinkGroup visibleLinks = LinkGroup.All;
        [SerializeField] private int hiddenKinds;
        [SerializeField] private string graphSearch = string.Empty;
        [SerializeField] private List<string> expandedItems = new() { ProjectMap.FolderPrefix + "Assets" };
        [SerializeField] private bool highlightUnused;
        [SerializeField] private MapGrouping mapGrouping;

        /// <summary>Path of the only folder, assembly or namespace shown on the project map (empty: all of them).</summary>
        [SerializeField] private string mapOnly = string.Empty;
        [SerializeField] private List<string> assemblyExpandedItems = new();
        [SerializeField] private bool showAssemblyReferences = true;
        [SerializeField] private List<string> namespaceExpandedItems = new();

        /// <summary>Outline the open groups of the project map (folders, assemblies, namespaces) as zones.</summary>
        [SerializeField] private bool showZones = true;

        /// <summary>Constellation: mark the assets a player build does not include.</summary>
        [SerializeField] private bool showBuildStatus = true;

        /// <summary>The node style just changed: the shown map is shaken up so that nodes make room for their new shape.</summary>
        private bool _restyleRequested;

        private ToolbarMenu _viewMenu;
        private Toolbar _graphToolbar;
        private ToolbarMenu _depthMenu;
        private ToolbarMenu _directionMenu;
        private StarMapView _graphView;
        private VisualElement _constellationControls;
        private VisualElement _mapControls;

        /// <summary>Project map buttons drawn over the map (top right).</summary>
        private VisualElement _mapActions;
        private Toggle _zonesToggle;

        /// <summary>Shown while the map is limited to one group: names it, and goes back to the whole map.</summary>
        private Button _showAllButton;

        /// <summary>Zones were just turned on: the shown map is rearranged zone by zone.</summary>
        private bool _arrangeZonesRequested;

        // The project map is rebuilt only when the index or the type filter changes.
        private ProjectMap _projectMap;
        private int _projectMapRevision = -1;
        private int _projectMapHiddenKinds;
        private MapGrouping _projectMapGrouping;
        private string _projectMapOnly;

        // Script → assembly, rebuilt when the index changes.
        private ScriptAssemblies _scriptAssemblies;
        private int _scriptAssembliesRevision = -1;
        private ToolbarMenu _groupingMenu;

        private ToolbarToggle _assemblyReferencesToggle;

        // Layout currently shown in the star map, saved before it is replaced.
        private string _shownLayoutKey;
        private bool _resetLayoutRequested;
        private ObjectField _targetField;
        private ObjectField _pathField;
        private Toggle _followToggle;
        private ToolbarButton _scanButton;
        private ToolbarButton _updateButton;
        private HelpBox _staleBox;
        private HelpBox _binaryBox;
        private ScrollView _content;
        private Label _statusLabel;

        private ScanScope CurrentScope => ScanScopes.WithPluginsExcluded(
            includePackages ? ScanScope.AssetsAndPackages : ScanScope.Assets,
            excludePlugins);

        // Priorities more than 10 apart draw a separator: maps and links, then analyses, then the settings.
        [MenuItem("Window/Constellation/Links", false, 2000)]
        private static void OpenFromMenu() => Open();

        [MenuItem("Window/Constellation/Unused Assets", false, 2021)]
        private static void OpenUnused()
        {
            ConstellationWindow window = Open();
            if (ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(window.CurrentScope);
            window.SetView(View.Unused);
        }

        [MenuItem("Window/Constellation/Project Map", false, 2001)]
        private static void OpenMap()
        {
            ConstellationWindow window = Open();
            if (ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(window.CurrentScope);
            window.SetView(View.Map);
        }

        [MenuItem("Window/Constellation/Problems", false, 2020)]
        private static void OpenProblems()
        {
            ConstellationWindow window = Open();
            if (ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(window.CurrentScope);
            window.SetView(View.Problems);
        }

        [MenuItem("Window/Constellation/Changes", false, 2022)]
        private static void OpenChanges()
        {
            ConstellationWindow window = Open();
            if (ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(window.CurrentScope);
            window.SetView(View.Changes);
        }

        [MenuItem("Assets/Constellation/Show Links", false, 2000)]
        private static void ShowLinksForSelection()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            Open().FocusOn(AssetDatabase.AssetPathToGUID(path), scanIfNeeded: true, View.Links);
        }

        [MenuItem("Assets/Constellation/Show Constellation", false, 2001)]
        private static void ShowConstellationForSelection()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            Open().FocusOn(AssetDatabase.AssetPathToGUID(path), scanIfNeeded: true, View.Constellation);
        }

        [MenuItem("Assets/Constellation/Show Impact", false, 2002)]
        private static void ShowImpactForSelection()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            Open().FocusOn(AssetDatabase.AssetPathToGUID(path), scanIfNeeded: true, View.Impact);
        }

        [MenuItem("Assets/Constellation/Show Path Between", false, 2003)]
        private static void ShowPathForSelection()
        {
            string[] guids = Selection.assetGUIDs;
            ConstellationWindow window = Open();
            window.pathGuid = guids[1];
            window.FocusOn(guids[0], scanIfNeeded: true, View.Path);
        }

        [MenuItem("Assets/Constellation/Show Path Between", true)]
        private static bool ValidateShowPathForSelection() => Selection.assetGUIDs.Length == 2
            && !Selection.assetGUIDs.Any(guid => AssetDatabase.IsValidFolder(AssetDatabase.GUIDToAssetPath(guid)));

        [MenuItem("Assets/Constellation/Show Impact", true)]
        [MenuItem("Assets/Constellation/Show Links", true)]
        [MenuItem("Assets/Constellation/Show Constellation", true)]
        private static bool ValidateShowLinksForSelection()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return !string.IsNullOrEmpty(path) && !AssetDatabase.IsValidFolder(path);
        }

        public static ConstellationWindow Open()
        {
            ConstellationWindow window = GetWindow<ConstellationWindow>();
            window.titleContent = new GUIContent("Constellation", EditorGUIUtility.IconContent("d_UnityEditor.HierarchyWindow").image);
            window.minSize = new Vector2(320, 200);
            window.Show();
            return window;
        }

        /// <summary>Shows the asset with the given GUID, in <paramref name="showView"/> or in the current view.</summary>
        private void FocusOn(string guid, bool scanIfNeeded, View? showView = null)
        {
            targetGuid = ResolveTarget(guid);
            if (showView.HasValue)
                view = showView.Value;
            else if (view == View.Unused || view == View.Map || view == View.Problems || view == View.Changes)
                view = View.Links;
            if (scanIfNeeded && ConstellationIndex.Graph == null)
                ConstellationIndex.Rebuild(CurrentScope); // raises Changed, which refreshes
            Refresh();
        }

        private void SetView(View newView)
        {
            view = newView;
            Refresh();
        }

        private void OnEnable()
        {
            LoadPreferences();
            ConstellationIndex.Changed += Refresh;
            ConstellationSettings.Changed += OnSettingsChanged;
            ConstellationRules.Changed += Refresh;
            _shownNodeStyle = ConstellationSettings.NodeStyle;
        }

        private void OnDisable()
        {
            SavePreferences();
            ConstellationIndex.Changed -= Refresh;
            ConstellationSettings.Changed -= OnSettingsChanged;
            ConstellationRules.Changed -= Refresh;
            SaveShownLayout();
            ConstellationLayouts.Flush();
        }

        /// <summary>Remembers the positions of the map on screen, to show it the same way next time.</summary>
        private void SaveShownLayout()
        {
            if (_shownLayoutKey != null && _graphView?.Model != null)
                ConstellationLayouts.Set(_shownLayoutKey, _graphView.GetLayout());
        }

        /// <summary>Forgets the saved positions of the map on screen and lays it out again.</summary>
        private void ResetLayout()
        {
            if (_shownLayoutKey == null)
                return;
            ConstellationLayouts.Remove(_shownLayoutKey);
            _shownLayoutKey = null;
            _resetLayoutRequested = true;
            Refresh();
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

        private void OnSelectionChange()
        {
            if (!followSelection)
                return;
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path))
                return;
            string guid = AssetDatabase.AssetPathToGUID(path);
            if (ResolveTarget(guid) != targetGuid)
                FocusOn(guid, scanIfNeeded: false);
        }

        private void CreateGUI()
        {
            StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (styleSheet != null)
                rootVisualElement.styleSheets.Add(styleSheet);
            rootVisualElement.AddToClassList("cst-root");

            Toolbar toolbar = new();
            _viewMenu = new ToolbarMenu();
            _viewMenu.menu.AppendAction("Links", _ => SetView(View.Links),
                _ => view == View.Links ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Constellation", _ => SetView(View.Constellation),
                _ => view == View.Constellation ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Project map", _ => SetView(View.Map),
                _ => view == View.Map ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Impact", _ => SetView(View.Impact),
                _ => view == View.Impact ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Path between two elements", _ => SetView(View.Path),
                _ => view == View.Path ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Problems", _ => SetView(View.Problems),
                _ => view == View.Problems ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Changes since a reference scan", _ => SetView(View.Changes),
                _ => view == View.Changes ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _viewMenu.menu.AppendAction("Unused assets", _ => SetView(View.Unused),
                _ => view == View.Unused ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            toolbar.Add(_viewMenu);

            _targetField = new ObjectField { objectType = typeof(Object), allowSceneObjects = false };
            _targetField.AddToClassList("cst-toolbar-target");
            _targetField.RegisterValueChangedCallback(evt =>
            {
                string path = AssetDatabase.GetAssetPath(evt.newValue);
                FocusOn(string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path), scanIfNeeded: false);
            });
            toolbar.Add(_targetField);

            _pathField = new ObjectField
            {
                objectType = typeof(Object),
                allowSceneObjects = false,
                tooltip = "The other end of the path (the order of the two does not matter).",
            };
            _pathField.AddToClassList("cst-toolbar-target");
            _pathField.RegisterValueChangedCallback(evt =>
            {
                string path = AssetDatabase.GetAssetPath(evt.newValue);
                pathGuid = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
                Refresh();
            });
            toolbar.Add(_pathField);

            Toggle followToggle = new()
            {
                text = "Follow selection",
                value = followSelection,
                tooltip = "Recenter on the asset selected in the Project window (folders are ignored).",
            };
            _followToggle = followToggle;
            followToggle.AddToClassList("cst-toolbar-checkbox");
            followToggle.RegisterValueChangedCallback(evt =>
            {
                followSelection = evt.newValue;
                SavePreferences();
                if (followSelection)
                    OnSelectionChange();
            });
            toolbar.Add(followToggle);

            // Scan settings are real checkboxes (not toolbar push buttons): they change what is read, not the view.
            Toggle packagesToggle = new()
            {
                text = "Include Packages",
                tooltip = "Also scan the packages under Packages/.",
                value = includePackages,
            };
            packagesToggle.AddToClassList("cst-toolbar-checkbox");
            Toggle pluginsToggle = new()
            {
                text = "Exclude Plugins",
                tooltip = "Leave the \"Plugins\" (or \"Plugin\") folders out of the scan, wherever they are: "
                          + "their assets are neither read nor shown, and links to them are dropped.",
                value = excludePlugins,
            };
            pluginsToggle.AddToClassList("cst-toolbar-checkbox");

            packagesToggle.RegisterValueChangedCallback(evt =>
            {
                includePackages = evt.newValue;
                OnScopeChanged();
            });
            pluginsToggle.RegisterValueChangedCallback(evt =>
            {
                excludePlugins = evt.newValue;
                OnScopeChanged();
            });
            toolbar.Add(packagesToggle);
            toolbar.Add(pluginsToggle);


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

            _graphToolbar = CreateGraphToolbar();
            rootVisualElement.Add(_graphToolbar);

            _graphView = new StarMapView { HighlightTrigger = ConstellationSettings.HighlightTrigger };
            _graphView.ItemClicked += OnMapItemClicked;
            _graphView.ItemDoubleClicked += OnMapItemDoubleClicked;
            _graphView.ContextMenuRequested += FillMapContextMenu;
            _graphView.ZoneDoubleClicked += OnMapZoneDoubleClicked;
            _graphView.ZoneContextMenuRequested += FillZoneContextMenu;
            _graphView.SetSearch(graphSearch);
            rootVisualElement.Add(_graphView);
            _graphView.Actions.Add(CreateMapActions());
            _graphView.Actions.Add(CreateFrameButton());

            _content = new ScrollView(ScrollViewMode.Vertical);
            _content.AddToClassList("cst-content");
            rootVisualElement.Add(_content);

            _statusLabel = new Label();
            _statusLabel.AddToClassList("cst-status");
            rootVisualElement.Add(_statusLabel);

            Refresh();
            return;

            // Changing the scope rescans right away (if the project was already scanned). If the user cancels
            // the scan, the checkboxes go back to the scope of the index actually shown.
            void OnScopeChanged()
            {
                if (ConstellationIndex.Graph != null && ConstellationIndex.Scope != CurrentScope
                                                     && !ConstellationIndex.Rebuild(CurrentScope))
                {
                    ScanScope indexed = ConstellationIndex.Scope;
                    includePackages = ScanScopes.GetBase(indexed) == ScanScope.AssetsAndPackages;
                    excludePlugins = ScanScopes.ExcludesPlugins(indexed);
                    packagesToggle.SetValueWithoutNotify(includePackages);
                    pluginsToggle.SetValueWithoutNotify(excludePlugins);
                }
                Refresh();
            }
        }

        private void LoadPreferences()
        {
            string json = EditorPrefs.GetString(PreferencesKey, null);
            if (string.IsNullOrEmpty(json))
                return;
            Preferences preferences = new();
            try
            {
                JsonUtility.FromJsonOverwrite(json, preferences);
            }
            catch (System.ArgumentException)
            {
                return; // unreadable: keep the defaults
            }
            visibleLinks = preferences.visibleLinks;
            if (preferences.version < 1)
                visibleLinks |= LinkGroup.Singletons | LinkGroup.StaticAccesses | LinkGroup.ComponentLookups; // new groups: shown
            if (preferences.version < 2)
                visibleLinks |= LinkGroup.Declarations;
            hiddenKinds = preferences.hiddenKinds;
            graphDepth = Mathf.Clamp(preferences.graphDepth, 1, 5);
            graphDirection = preferences.graphDirection;
            highlightUnused = preferences.highlightUnused;
            mapGrouping = (MapGrouping)preferences.mapGrouping;
            showAssemblyReferences = preferences.showAssemblyReferences;
            showZones = preferences.showZones;
            showBuildStatus = preferences.showBuildStatus;
            if (!ConstellationSettings.HasShowLinkDetails && !preferences.showDetails)
                ConstellationSettings.ShowLinkDetails = false; // chosen before the settings window existed
            followSelection = preferences.followSelection;
            includePackages = preferences.includePackages;
            excludePlugins = preferences.excludePlugins;
            if (!ConstellationSettings.HasNodeStyle && preferences.nodeStyle != 0 && System.Enum.IsDefined(typeof(NodeStyle), preferences.nodeStyle))
                ConstellationSettings.NodeStyle = (NodeStyle)preferences.nodeStyle; // chosen before the settings window existed
            _savedPreferences = json;
        }

        /// <summary>Stores the current filters and options; only writes when something changed.</summary>
        private void SavePreferences()
        {
            string json = JsonUtility.ToJson(new Preferences
            {
                visibleLinks = visibleLinks,
                version = 2,
                hiddenKinds = hiddenKinds,
                graphDepth = graphDepth,
                graphDirection = graphDirection,
                highlightUnused = highlightUnused,
                mapGrouping = (int)mapGrouping,
                showAssemblyReferences = showAssemblyReferences,
                showZones = showZones,
                showBuildStatus = showBuildStatus,
                showDetails = ConstellationSettings.ShowLinkDetails,
                followSelection = followSelection,
                includePackages = includePackages,
                excludePlugins = excludePlugins,
            });
            if (json == _savedPreferences)
                return;
            EditorPrefs.SetString(PreferencesKey, json);
            _savedPreferences = json;
        }

        private void Refresh()
        {
            if (_content == null)
                return; // UI not built yet
            SavePreferences(); // every filter or option change ends with a refresh

            DependencyGraph graph = ConstellationIndex.Graph;
            _scanButton.text = graph == null ? "Scan" : "Rescan";
            UpdateStatus(graph);
            _viewMenu.text = view == View.Links ? "Links" : view == View.Constellation ? "Constellation"
                : view == View.Map ? "Project map" : view == View.Impact ? "Impact"
                : view == View.Path ? "Path" : view == View.Problems ? "Problems"
                : view == View.Changes ? "Changes" : "Unused assets";
            _targetField.style.display = view != View.Map && view != View.Unused && view != View.Problems && view != View.Changes ? DisplayStyle.Flex : DisplayStyle.None;
            _pathField.style.display = view == View.Path ? DisplayStyle.Flex : DisplayStyle.None;
            _followToggle.style.display = _targetField.style.display; // only the views centered on an asset follow it
            _graphToolbar.style.display = view == View.Constellation || view == View.Map ? DisplayStyle.Flex : DisplayStyle.None;
            _constellationControls.style.display = view == View.Constellation ? DisplayStyle.Flex : DisplayStyle.None;
            _mapControls.style.display = view == View.Map ? DisplayStyle.Flex : DisplayStyle.None;
            _mapActions.style.display = _mapControls.style.display;
            _showAllButton.style.display = string.IsNullOrEmpty(mapOnly) ? DisplayStyle.None : DisplayStyle.Flex;
            _showAllButton.text = $"Only {mapOnly.Substring(mapOnly.LastIndexOf('/') + 1)}  ×";
            _groupingMenu.text = mapGrouping == MapGrouping.Assemblies ? "By assembly"
                : mapGrouping == MapGrouping.Namespaces ? "By namespace" : "By folder";
            _zonesToggle.SetValueWithoutNotify(showZones);
            _assemblyReferencesToggle.style.display = mapGrouping == MapGrouping.Assemblies ? DisplayStyle.Flex : DisplayStyle.None;
            _depthMenu.text = $"Depth {graphDepth}";
            _directionMenu.text = graphDirection == NeighborhoodDirection.Both ? "Both ways"
                : graphDirection == NeighborhoodDirection.Dependencies ? "Dependencies" : "Referenced by";
            ShowGraph(false);
            if (view != View.Map && view != View.Constellation)
            {
                SaveShownLayout();
                _shownLayoutKey = null;
            }

            Node target = null;
            graph?.TryGetNode(targetGuid, out target);
            string targetPath = target?.Path ?? (string.IsNullOrEmpty(targetGuid) ? null : AssetDatabase.GUIDToAssetPath(targetGuid));
            _targetField.SetValueWithoutNotify(string.IsNullOrEmpty(targetPath) ? null : AssetDatabase.LoadMainAssetAtPath(targetPath));
            Node pathEnd = null;
            graph?.TryGetNode(pathGuid, out pathEnd);
            string pathEndPath = pathEnd?.Path ?? (string.IsNullOrEmpty(pathGuid) ? null : AssetDatabase.GUIDToAssetPath(pathGuid));
            _pathField.SetValueWithoutNotify(string.IsNullOrEmpty(pathEndPath) ? null : AssetDatabase.LoadMainAssetAtPath(pathEndPath));

            _content.Clear();
            if (graph == null)
            {
                AddMessage("The project has not been scanned yet. Click Scan to build the index.");
                return;
            }
            if (view == View.Unused)
            {
                BuildUnusedView();
                return;
            }
            if (view == View.Problems)
            {
                BuildProblemsView(graph);
                return;
            }
            if (view == View.Changes)
            {
                BuildChangesView(graph);
                return;
            }
            if (view == View.Map)
            {
                ShowProjectMap(graph);
                return;
            }
            if (string.IsNullOrEmpty(targetGuid))
            {
                AddMessage("Pick an asset in the field above, enable Follow selection, or right-click an asset > Constellation > Show Links.");
                return;
            }
            if (target == null)
            {
                AddMessage("This asset is not in the index: it is outside the scanned scope or was created after the last scan.");
                return;
            }

            if (view == View.Constellation)
            {
                string key = ConstellationLayouts.GetCenterKey(target.Id) + PhysicsLayoutSuffix;
                bool sameCenter = key == _shownLayoutKey && !_resetLayoutRequested;
                SaveShownLayout();
                bool physics = ConstellationSettings.Physics;
                IReadOnlyDictionary<string, SavedPosition> saved = _resetLayoutRequested || (_restyleRequested && !physics) ? null : sameCenter ? _graphView.GetLayout() : ConstellationLayouts.Get(key);
                ScriptAssemblies assemblies = GetScriptAssemblies();
                BuildAnalysis build = ConstellationIndex.GetBuildAnalysis(assemblies.IsRuntime);
                (MapModel model, ForceLayout layout) = MapModelBuilder.FromNeighborhood(BuildNeighborhood(graph, target), saved,
                    assemblies.GetAssembly, ConstellationSettings.NodeStyle, build != null ? build.GetStatus : null, physics,
                    CheckRules(graph).Violations);
                model.ShowBuildStatus = showBuildStatus;
                ApplyRestyle(layout);
                model.VisibleKinds = ConstellationPalette.GetKinds(visibleLinks); // strands only for the kinds shown
                _graphView.SetModel(model, layout, keepCamera: sameCenter && !model.Rearranged);
                _shownLayoutKey = key;
                _resetLayoutRequested = false;
                ShowGraph(true);
                return;
            }

            if (view == View.Path)
            {
                BuildPathView(graph, target, pathEnd);
                return;
            }

            _content.Add(CreateHeader(target));
            if (view == View.Impact)
            {
                BuildImpactView(graph, target);
                return;
            }
            if (!target.InScope)
                AddMessage("This asset is outside the scanned scope: its own dependencies were not collected.");
            _content.Add(CreateSection("Dependencies", target, LinkDirection.Dependencies));
            _content.Add(CreateSection("Referenced by", target, LinkDirection.Dependents));
        }

        /// <summary>The constellation around <paramref name="target"/> with the current depth, direction and filters.</summary>
        private Neighborhood BuildNeighborhood(DependencyGraph graph, Node target) =>
            Neighborhood.Extract(graph, target.Id, graphDepth, graphDirection,
                edge => (ConstellationPalette.GetGroups(edge.Kinds) & visibleLinks) != 0,
                node => (hiddenKinds & (1 << (int)node.Kind)) == 0);

        private GraphSlice GetCurrentSlice()
        {
            DependencyGraph graph = ConstellationIndex.Graph;
            if (graph == null || !graph.TryGetNode(targetGuid, out Node target))
                return null;
            string direction = graphDirection == NeighborhoodDirection.Both ? "both ways" : graphDirection.ToString().ToLowerInvariant();
            return GraphSlice.FromNeighborhood(BuildNeighborhood(graph, target), $"{target.Path}, depth {graphDepth}, {direction}");
        }

        private ToolbarMenu CreateExportMenu()
        {
            ToolbarMenu menu = new() { text = "Export" };

            AddCurrent("JSON…", ExportFormat.Json);
            AddCurrent("Graphviz (.dot)…", ExportFormat.Dot);
            AddCurrent("Mermaid (.mmd)…", ExportFormat.Mermaid);
            menu.menu.AppendAction("Current constellation/Copy Mermaid to clipboard", _ =>
            {
                GraphSlice slice = GetCurrentSlice();
                if (slice != null)
                    ConstellationExport.CopyToClipboard(slice, ExportFormat.Mermaid);
            }, WhenTarget);

            AddProject("JSON…", ExportFormat.Json);
            AddProject("Graphviz (.dot)…", ExportFormat.Dot);
            AddProject("Mermaid (.mmd)…", ExportFormat.Mermaid);

            menu.menu.AppendAction("Unused assets (.csv)…", _ => ConstellationExport.SaveUnusedCsvWithDialog(), WhenIndexed);
            return menu;

            DropdownMenuAction.Status WhenTarget(DropdownMenuAction _) =>
                ConstellationIndex.Graph != null && ConstellationIndex.Graph.TryGetNode(targetGuid, out Node _)
                    ? DropdownMenuAction.Status.Normal
                    : DropdownMenuAction.Status.Disabled;

            DropdownMenuAction.Status WhenIndexed(DropdownMenuAction _) =>
                ConstellationIndex.Graph != null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled;

            void AddCurrent(string label, ExportFormat format) => menu.menu.AppendAction($"Current constellation/{label}", _ =>
            {
                GraphSlice slice = GetCurrentSlice();
                if (slice != null)
                    ConstellationExport.SaveWithDialog(slice, format, NodePaths.GetFileNameWithoutExtension(slice.Center.Path) + "-constellation");
            }, WhenTarget);

            void AddProject(string label, ExportFormat format) => menu.menu.AppendAction($"Whole project/{label}", _ =>
                ConstellationExport.SaveWithDialog(GraphSlice.FromGraph(ConstellationIndex.Graph), format, "project-constellation"), WhenIndexed);
        }

        /// <summary>Gear at the end of the toolbar: opens the settings window.</summary>
        private static ToolbarButton CreateSettingsButton()
        {
            ToolbarButton button = new(ConstellationSettingsWindow.Open) { tooltip = "Settings" };
            button.AddToClassList("cst-settings-button");
            Texture gear = EditorGUIUtility.FindTexture(EditorGUIUtility.isProSkin ? "d_SettingsIcon" : "SettingsIcon")
                           ?? EditorGUIUtility.FindTexture("_Popup");
            if (gear != null)
                button.Add(new Image { image = gear, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
            else
                button.text = "⚙";
            return button;
        }

        /// <summary>Node style the shown map was built with: a new style shakes the layout up.</summary>
        /// (Not read in a field initializer: Unity forbids EditorPrefs in a ScriptableObject constructor.)
        private NodeStyle? _shownNodeStyle;

        /// <summary>A setting changed (settings window): the view is rebuilt; with a new node style, nodes make room for their shape.</summary>
        private void OnSettingsChanged()
        {
            if (_graphView != null)
                _graphView.HighlightTrigger = ConstellationSettings.HighlightTrigger;
            if (_shownNodeStyle != null && ConstellationSettings.NodeStyle != _shownNodeStyle)
            {
                _shownNodeStyle = ConstellationSettings.NodeStyle;
                _restyleRequested = true;
            }
            Refresh();
        }

        private ToolbarMenu CreateIndexMenu()
        {
            ToolbarMenu menu = new() { text = "Index" };
            menu.menu.AppendAction("Update automatically", _ => ConstellationIndex.AutoUpdate = !ConstellationIndex.AutoUpdate,
                _ => ConstellationIndex.AutoUpdate ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            menu.menu.AppendAction("Apply changes now", _ => ConstellationIndex.ApplyPendingChanges(),
                _ => ConstellationIndex.PendingChangeCount > 0 && ConstellationIndex.RescanReason == null
                    ? DropdownMenuAction.Status.Normal
                    : DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("Full rescan", _ => ConstellationIndex.Rebuild(CurrentScope));
            menu.menu.AppendSeparator();
            menu.menu.AppendAction("Reset layout of this map", _ => ResetLayout(),
                _ => _shownLayoutKey != null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("Forget all saved layouts", _ =>
            {
                ConstellationLayouts.Clear();
                ResetLayout();
            });
            menu.menu.AppendAction("Delete cache (Library/Constellation)", _ =>
            {
                if (EditorUtility.DisplayDialog("Constellation", "Delete the cached index and saved layouts? "
                        + "The project will need a new scan. Project files are not affected.", "Delete", "Cancel"))
                {
                    ConstellationLayouts.Clear();
                    _shownLayoutKey = null;
                    ConstellationIndex.DeleteCache();
                }
            });
            return menu;
        }

        private void ShowGraph(bool show)
        {
            _graphView.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            _content.style.display = show ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>Project map buttons, in the top right corner of the map.</summary>
        private VisualElement CreateMapActions()
        {
            _mapActions = new VisualElement();
            _mapActions.AddToClassList("cst-graph-actions-group");

            _showAllButton = new Button(() => ShowOnly(string.Empty)) { tooltip = "Show the whole map again" };
            _showAllButton.AddToClassList("cst-graph-action");
            _showAllButton.AddToClassList("cst-graph-action--on");
            _mapActions.Add(_showAllButton);

            _zonesToggle = new Toggle
            {
                text = "Zones",
                value = showZones,
                tooltip = "Outline each open folder, assembly or namespace and keep its content together.",
            };
            _zonesToggle.AddToClassList("cst-graph-action-toggle");
            _zonesToggle.RegisterValueChangedCallback(evt => SetShowZones(evt.newValue));
            _mapActions.Add(_zonesToggle);

            Toggle unusedToggle = new()
            {
                text = "Highlight unused",
                value = highlightUnused,
                tooltip = "Mark the assets that no project root reaches (red ring; red arc on clusters for their share).",
            };
            unusedToggle.AddToClassList("cst-graph-action-toggle");
            unusedToggle.RegisterValueChangedCallback(evt =>
            {
                highlightUnused = evt.newValue;
                Refresh();
            });
            _mapActions.Add(unusedToggle);

            Button expand = new(ExpandOneLevel) { text = "Expand one level", tooltip = "Open every visible cluster one level deeper." };
            expand.AddToClassList("cst-graph-action");
            _mapActions.Add(expand);
            Button collapse = new(() => SetExpanded(new List<string>())) { text = "Collapse all", tooltip = "Close every open folder or group." };
            collapse.AddToClassList("cst-graph-action");
            _mapActions.Add(collapse);
            return _mapActions;
        }

        /// <summary>Frame button (both views), next to the map buttons: corner brackets around a dot.</summary>
        private VisualElement CreateFrameButton()
        {
            VisualElement group = new();
            group.AddToClassList("cst-graph-actions-group");
            Button frame = new(() => _graphView.Frame()) { tooltip = "Frame everything (F)" };
            frame.AddToClassList("cst-graph-action");
            frame.AddToClassList("cst-graph-action--icon");

            VisualElement icon = new() { pickingMode = PickingMode.Ignore };
            icon.AddToClassList("cst-graph-action-icon");
            icon.generateVisualContent += context =>
            {
                Rect rect = icon.contentRect;
                float size = Mathf.Min(rect.width, rect.height);
                if (size <= 0f)
                    return;
                Vector2 origin = rect.center - new Vector2(size, size) * 0.5f;
                Painter2D painter = context.painter2D;
                painter.strokeColor = new Color(0.88f, 0.9f, 0.96f, 0.95f);
                painter.fillColor = painter.strokeColor;
                painter.lineWidth = 1.3f;
                painter.lineCap = LineCap.Round;
                painter.lineJoin = LineJoin.Round;
                foreach ((float x, float y, float dx, float dy) in new[] { (0.08f, 0.08f, 1f, 1f), (0.92f, 0.08f, -1f, 1f), (0.92f, 0.92f, -1f, -1f), (0.08f, 0.92f, 1f, -1f) })
                {
                    painter.BeginPath();
                    painter.MoveTo(P(x, y + dy * 0.3f));
                    painter.LineTo(P(x, y));
                    painter.LineTo(P(x + dx * 0.3f, y));
                    painter.Stroke();
                }
                painter.BeginPath();
                painter.Arc(P(0.5f, 0.5f), size * 0.13f, Angle.Degrees(0f), Angle.Degrees(360f));
                painter.Fill();
                return;
                Vector2 P(float x, float y) => origin + new Vector2(x, y) * size;
            };
            frame.Add(icon);
            group.Add(frame);
            return group;
        }

        private Toolbar CreateGraphToolbar()
        {
            Toolbar toolbar = new();
            toolbar.AddToClassList("cst-graph-toolbar");

            _constellationControls = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            toolbar.Add(_constellationControls);
            _depthMenu = new ToolbarMenu();
            for (int depth = 1; depth <= 5; depth++)
            {
                int value = depth;
                _depthMenu.menu.AppendAction($"Depth {value}", _ => { graphDepth = value; Refresh(); },
                    _ => graphDepth == value ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            _constellationControls.Add(_depthMenu);

            _directionMenu = new ToolbarMenu();
            AddDirection("Both ways", NeighborhoodDirection.Both);
            AddDirection("Dependencies only", NeighborhoodDirection.Dependencies);
            AddDirection("Referenced by only", NeighborhoodDirection.Dependents);
            _constellationControls.Add(_directionMenu);

            Toggle buildToggle = new("In build")
            {
                value = showBuildStatus,
                tooltip = "Outline with dashes the assets that a player build does not include: not reached from the "
                          + "scenes in build, Resources folders, Addressables, AssetBundles or project settings "
                          + "(editor-only scripts too). Hover an asset to see why it is, or is not, in the build.",
            };
            buildToggle.AddToClassList("cst-toolbar-checkbox");
            buildToggle.RegisterValueChangedCallback(evt =>
            {
                showBuildStatus = evt.newValue;
                Refresh();
            });
            _constellationControls.Add(buildToggle);

            _mapControls = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            toolbar.Add(_mapControls);
            _groupingMenu = new ToolbarMenu();
            _groupingMenu.menu.AppendAction("Group by folders", _ => SetMapGrouping(MapGrouping.Folders),
                _ => mapGrouping == MapGrouping.Folders ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _groupingMenu.menu.AppendAction("Group by assemblies (scripts)", _ => SetMapGrouping(MapGrouping.Assemblies),
                _ => mapGrouping == MapGrouping.Assemblies ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _groupingMenu.menu.AppendAction("Group by namespaces (scripts)", _ => SetMapGrouping(MapGrouping.Namespaces),
                _ => mapGrouping == MapGrouping.Namespaces ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _mapControls.Add(_groupingMenu);
            _assemblyReferencesToggle = new ToolbarToggle
            {
                text = "Unused references",
                tooltip = "Show assembly references (asmdef) that no script link uses, as dashed lines.",
                value = showAssemblyReferences,
            };
            _assemblyReferencesToggle.RegisterValueChangedCallback(evt =>
            {
                showAssemblyReferences = evt.newValue;
                Refresh();
            });
            _mapControls.Add(_assemblyReferencesToggle);


            ToolbarMenu linksMenu = new() { text = "Links" };
            linksMenu.menu.AppendAction("Select all", _ => { visibleLinks = LinkGroup.All; Refresh(); },
                _ => (visibleLinks & LinkGroup.All) == LinkGroup.All ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            linksMenu.menu.AppendAction("Deselect all", _ => { visibleLinks = LinkGroup.None; Refresh(); },
                _ => (visibleLinks & LinkGroup.All) == LinkGroup.None ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            linksMenu.menu.AppendSeparator();
            foreach (LinkGroup group in new[] { LinkGroup.AssetReferences, LinkGroup.Scripts, LinkGroup.Prefabs, LinkGroup.Code, LinkGroup.Soft,
                         LinkGroup.Singletons, LinkGroup.StaticAccesses, LinkGroup.ComponentLookups, LinkGroup.Declarations })
            {
                linksMenu.menu.AppendAction(ConstellationPalette.GetLabel(group), _ => { visibleLinks ^= group; Refresh(); },
                    _ => (visibleLinks & group) != 0 ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            toolbar.Add(linksMenu);

            ToolbarMenu kindsMenu = new() { text = "Types" };
            int allKinds = 0;
            foreach (NodeKind kind in System.Enum.GetValues(typeof(NodeKind)))
                allKinds |= 1 << (int)kind;
            kindsMenu.menu.AppendAction("Select all", _ => { hiddenKinds = 0; Refresh(); },
                _ => (hiddenKinds & allKinds) == 0 ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            kindsMenu.menu.AppendAction("Deselect all", _ => { hiddenKinds = allKinds; Refresh(); },
                _ => (hiddenKinds & allKinds) == allKinds ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            kindsMenu.menu.AppendSeparator();
            foreach (NodeKind kind in System.Enum.GetValues(typeof(NodeKind)))
            {
                int bit = 1 << (int)kind;
                kindsMenu.menu.AppendAction(kind.ToString(), _ => { hiddenKinds ^= bit; Refresh(); },
                    _ => (hiddenKinds & bit) == 0 ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            toolbar.Add(kindsMenu);

            ToolbarSearchField searchField = new() { value = graphSearch };
            searchField.AddToClassList("cst-graph-search");
            searchField.RegisterValueChangedCallback(evt =>
            {
                graphSearch = evt.newValue;
                _graphView.SetSearch(graphSearch);
            });
            toolbar.Add(searchField);

            return toolbar;

            void AddDirection(string label, NeighborhoodDirection value) =>
                _directionMenu.menu.AppendAction(label, _ => { graphDirection = value; Refresh(); },
                    _ => graphDirection == value ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
        }

        // ---------- Project map ----------

        /// <summary>Expanded clusters of the current grouping (each grouping keeps its own).</summary>
        private List<string> ExpandedItems
        {
            get => mapGrouping == MapGrouping.Assemblies ? assemblyExpandedItems
                : mapGrouping == MapGrouping.Namespaces ? namespaceExpandedItems
                : expandedItems;
            set
            {
                if (mapGrouping == MapGrouping.Assemblies)
                    assemblyExpandedItems = value;
                else if (mapGrouping == MapGrouping.Namespaces)
                    namespaceExpandedItems = value;
                else
                    expandedItems = value;
            }
        }

        /// <summary>A map limited to one group has its own layout: the whole map finds its positions back.</summary>
        private string MapLayoutKey => (mapGrouping == MapGrouping.Assemblies ? ConstellationLayouts.ProjectMapKey + ":assemblies"
            : mapGrouping == MapGrouping.Namespaces ? ConstellationLayouts.ProjectMapKey + ":namespaces"
            : ConstellationLayouts.ProjectMapKey) + (string.IsNullOrEmpty(mapOnly) ? string.Empty : ":only:" + mapOnly) + PhysicsLayoutSuffix;

        /// <summary>Layouts with and without physics are saved apart: switching back finds the other one unchanged.</summary>
        private static string PhysicsLayoutSuffix => ConstellationSettings.Physics ? string.Empty : ":static";

        private ScriptAssemblies GetScriptAssemblies()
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

        private RuleReport CheckRules(DependencyGraph graph)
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

        private ProjectMap GetProjectMap(DependencyGraph graph)
        {
            if (_projectMap == null || _projectMapRevision != ConstellationIndex.Revision || _projectMapHiddenKinds != hiddenKinds
                || _projectMapGrouping != mapGrouping || _projectMapOnly != mapOnly)
            {
                List<string> unusedIds = ConstellationIndex.GetUnusedAssets().Select(u => u.Node.Id).ToList();
                int hidden = hiddenKinds;
                if (mapGrouping == MapGrouping.Assemblies)
                {
                    // Scripts only, grouped by the assembly that compiles them.
                    ScriptAssemblies assemblies = GetScriptAssemblies();
                    _projectMap = new ProjectMap(graph,
                        node => node.InScope && !node.IsFileWithTypes && assemblies.GetAssembly(node) != null,
                        unusedIds,
                        assemblies.GetGroupPath, mapOnly);
                }
                else if (mapGrouping == MapGrouping.Namespaces)
                {
                    // Scripts only, grouped by the namespace of their class.
                    ScriptAssemblies assemblies = GetScriptAssemblies();
                    _projectMap = new ProjectMap(graph,
                        node => node.InScope && !node.IsFileWithTypes && assemblies.GetAssembly(node) != null,
                        unusedIds,
                        CodeNamespaces.GetGroupPath, mapOnly);
                }
                else
                {
                    _projectMap = new ProjectMap(graph,
                        node => (node.InScope || node.Kind == NodeKind.Missing) && !node.IsFileWithTypes && (hidden & (1 << (int)node.Kind)) == 0,
                        unusedIds, only: mapOnly);
                }
                _projectMapRevision = ConstellationIndex.Revision;
                _projectMapHiddenKinds = hidden;
                _projectMapGrouping = mapGrouping;
                _projectMapOnly = mapOnly;
            }
            return _projectMap;
        }

        private void SetMapGrouping(MapGrouping grouping)
        {
            if (grouping == mapGrouping)
                return;
            SaveShownLayout();
            _shownLayoutKey = null;
            mapGrouping = grouping;
            mapOnly = string.Empty; // the path of a group means nothing in another grouping
            Refresh();
        }

        /// <summary>Limits the map to one folder, assembly or namespace, opened (empty: shows the whole map again).</summary>
        private void ShowOnly(string path)
        {
            mapOnly = path;
            string itemId = ProjectMap.FolderPrefix + path;
            if (path.Length > 0 && !ExpandedItems.Contains(itemId))
                ExpandedItems = new List<string>(ExpandedItems) { itemId };
            Refresh();
        }

        private void AppendShowOnly(DropdownMenu menu, ProjectMap.Folder folder)
        {
            if (folder != null && folder.Path != mapOnly)
                menu.AppendAction($"Show only {folder.Name}", _ => ShowOnly(folder.Path));
            if (!string.IsNullOrEmpty(mapOnly))
                menu.AppendAction("Show the whole map", _ => ShowOnly(string.Empty));
        }

        private void ShowProjectMap(DependencyGraph graph)
        {
            ProjectMap map = GetProjectMap(graph);
            // Same map already shown (expand, collapse, filter, update): keep the camera and the positions.
            // Otherwise start from the saved layout, if any.
            string layoutKey = MapLayoutKey;
            bool sameMap = _shownLayoutKey == layoutKey && !_resetLayoutRequested;
            SaveShownLayout();
            bool physics = ConstellationSettings.Physics;
            IReadOnlyDictionary<string, SavedPosition> previous = _resetLayoutRequested || (!physics && (_restyleRequested || _arrangeZonesRequested)) ? null
                : sameMap ? _graphView.GetLayout()
                : ConstellationLayouts.Get(layoutKey);
            ScriptAssemblies assemblies = GetScriptAssemblies();
            bool byAssembly = mapGrouping == MapGrouping.Assemblies;
            (MapModel model, ForceLayout layout) = MapModelBuilder.FromProjectMap(map, new HashSet<string>(ExpandedItems),
                edge => (ConstellationPalette.GetGroups(edge.Kinds) & visibleLinks) != 0, previous, highlightUnused,
                assemblies.GetAssembly, mapGrouping, byAssembly && showAssemblyReferences ? assemblies.References : null,
                zones: showZones, nodeStyle: ConstellationSettings.NodeStyle, assemblyFolders: assemblies.DefinitionFolders,
                physics: physics, violations: CheckRules(graph).Violations);
            ApplyRestyle(layout);
            model.VisibleKinds = ConstellationPalette.GetKinds(visibleLinks); // strands only for the kinds shown
            bool arranged = _arrangeZonesRequested && layout.GroupCount > 0;
            if (arranged)
            {
                layout.ArrangeByGroups();
                layout.SetAlpha(1f);
            }
            _arrangeZonesRequested = false;
            _graphView.SetModel(model, layout, keepCamera: sameMap && previous?.Count > 0 && !arranged && !model.Rearranged);
            _shownLayoutKey = layoutKey;
            _resetLayoutRequested = false;
            ShowGraph(true);
        }

        /// <summary>After a change of node style, the layout warms up so that nodes make room for their new shape.</summary>
        private void ApplyRestyle(ForceLayout layout)
        {
            if (!_restyleRequested)
                return;
            _restyleRequested = false;
            layout.Reheat(0.5f);
        }

        private void SetExpanded(List<string> expanded)
        {
            ExpandedItems = expanded;
            Refresh();
        }

        private void Expand(string itemId)
        {
            if (!ExpandedItems.Contains(itemId))
                SetExpanded(new List<string>(ExpandedItems) { itemId });
        }

        /// <summary>Collapses a folder and everything opened inside it.</summary>
        private void Collapse(ProjectMap.Folder folder)
        {
            string path = folder.Path;
            SetExpanded(ExpandedItems.Where(id => !IsInside(id)).ToList());
            return;

            bool IsInside(string id)
            {
                string itemPath = id.StartsWith(ProjectMap.FolderPrefix, System.StringComparison.Ordinal)
                    ? id.Substring(ProjectMap.FolderPrefix.Length)
                    : id.StartsWith(ProjectMap.KindGroupPrefix, System.StringComparison.Ordinal)
                        ? id.Substring(ProjectMap.KindGroupPrefix.Length, id.LastIndexOf('#') - ProjectMap.KindGroupPrefix.Length)
                        : null;
                return itemPath != null && (itemPath == path || itemPath.StartsWith(path + "/", System.StringComparison.Ordinal));
            }
        }

        /// <summary>Opens every visible folder cluster, smallest first, while the map stays readable.</summary>
        private void ExpandOneLevel()
        {
            DependencyGraph graph = ConstellationIndex.Graph;
            if (graph == null)
                return;
            ProjectMap map = GetProjectMap(graph);
            HashSet<string> expanded = new HashSet<string>(ExpandedItems);
            List<ProjectMap.Item> candidates = map.GetVisibleItems(expanded)
                .Where(i => i.Type == ProjectMap.ItemType.Folder)
                .OrderBy(i => i.Count)
                .ToList();
            bool capped = false;
            foreach (ProjectMap.Item item in candidates)
            {
                expanded.Add(item.Id);
                if (map.GetVisibleItems(expanded).Count > MaxExpandedItems)
                {
                    expanded.Remove(item.Id);
                    capped = true;
                    break;
                }
            }
            if (capped)
                Debug.Log($"[Constellation] Expand one level stopped at {MaxExpandedItems} items; double-click a cluster to open it.");
            SetExpanded(expanded.ToList());
        }

        private void OnMapItemClicked(MapItem item)
        {
            if (item.Node != null)
                Ping(item.Node);
            else if (item.Tag is ProjectMap.Item mapItem)
                PingFolder(mapItem.Folder);
        }

        private void OnMapItemDoubleClicked(MapItem item)
        {
            if (view == View.Constellation)
            {
                if (item.Node != null)
                    FocusOn(item.Node.Id, scanIfNeeded: false);
                return;
            }
            if (item.Node != null)
                FocusOn(item.Node.Id, scanIfNeeded: false, View.Constellation);
            else
                Expand(item.Id);
        }

        private void FillMapContextMenu(MapItem item, DropdownMenu menu)
        {
            if (view == View.Constellation)
            {
                if (item?.Node == null)
                {
                    menu.AppendAction("Frame", _ => _graphView.Frame());
                    menu.AppendAction("Reset layout", _ => ResetLayout());
                    return;
                }
                menu.AppendAction("Center here", _ => FocusOn(item.Node.Id, scanIfNeeded: false));
                menu.AppendAction("Show links", _ => FocusOn(item.Node.Id, scanIfNeeded: false, View.Links));
                menu.AppendAction("Show impact", _ => FocusOn(item.Node.Id, scanIfNeeded: false, View.Impact));
                AppendShowPath(menu, item.Node);
                return;
            }

            if (item == null)
            {
                AppendShowOnly(menu, null);
                menu.AppendAction("Expand one level", _ => ExpandOneLevel());
                menu.AppendAction("Collapse all", _ => SetExpanded(new List<string>()));
                menu.AppendAction("Frame", _ => _graphView.Frame());
                menu.AppendAction("Reset layout", _ => ResetLayout());
                return;
            }

            ProjectMap.Item mapItem = item.Tag as ProjectMap.Item;
            if (item.Node != null)
            {
                menu.AppendAction("Show constellation", _ => FocusOn(item.Node.Id, scanIfNeeded: false, View.Constellation));
                menu.AppendAction("Show links", _ => FocusOn(item.Node.Id, scanIfNeeded: false, View.Links));
                menu.AppendAction("Show impact", _ => FocusOn(item.Node.Id, scanIfNeeded: false, View.Impact));
                AppendShowPath(menu, item.Node);
            }
            else
            {
                menu.AppendAction("Expand", _ => Expand(item.Id));
                if (mapItem != null)
                {
                    AppendShowOnly(menu, mapItem.Folder);
                    AppendPingFolder(menu, mapItem.Folder);
                }
            }

            ProjectMap.Folder parent = mapItem?.Parent;
            if (parent != null && parent.Parent != null)
                menu.AppendAction($"Collapse {parent.Name}", _ => Collapse(parent));
        }

        private void SetShowZones(bool show)
        {
            if (show == showZones)
                return;
            showZones = show;
            _arrangeZonesRequested = show;
            Refresh();
        }

        /// <summary>Double click in a zone: closes its group.</summary>
        private void OnMapZoneDoubleClicked(MapZone zone)
        {
            if (zone.Tag is ProjectMap.Folder folder)
                Collapse(folder);
        }

        private void FillZoneContextMenu(MapZone zone, DropdownMenu menu)
        {
            if (!(zone.Tag is ProjectMap.Folder folder))
                return;
            AppendShowOnly(menu, folder);
            menu.AppendAction($"Collapse {zone.Label}", _ => Collapse(folder));
            AppendPingFolder(menu, folder);
            menu.AppendSeparator();
            menu.AppendAction("Hide zones", _ => SetShowZones(false));
            menu.AppendAction("Frame", _ => _graphView.Frame());
        }

        /// <summary>"Ping folder" or "Ping assembly definition"; namespaces have nothing to ping.</summary>
        private void AppendPingFolder(DropdownMenu menu, ProjectMap.Folder folder)
        {
            if (mapGrouping == MapGrouping.Namespaces)
                return;
            bool isAssembly = mapGrouping == MapGrouping.Assemblies && folder.Parent?.Parent == null;
            menu.AppendAction(isAssembly ? "Ping assembly definition" : "Ping folder", _ => PingFolder(folder));
        }

        private void PingFolder(ProjectMap.Folder folder)
        {
            if (folder == null || mapGrouping == MapGrouping.Namespaces)
                return;
            string path = folder.Path;
            if (mapGrouping == MapGrouping.Assemblies)
            {
                // "Game.Runtime/Player" → the asmdef, or the folder relative to it.
                int slash = path.IndexOf('/');
                string assembly = slash < 0 ? path : path.Substring(0, slash);
                string definition = ScriptAssemblies.GetDefinitionPath(assembly);
                string root = definition != null ? definition.Substring(0, definition.LastIndexOf('/')) : "Assets";
                string rest = slash < 0 ? null : path.Substring(slash + 1);
                path = rest == null ? definition ?? root
                    : rest.StartsWith("Assets/", System.StringComparison.Ordinal) || rest.StartsWith("Packages/", System.StringComparison.Ordinal) ? rest
                    : root + "/" + rest;
            }
            Object asset = AssetDatabase.LoadMainAssetAtPath(path);
            if (asset != null)
                EditorGUIUtility.PingObject(asset);
        }

        /// <summary>How two elements are linked: a shortest chain of links from one to the other, in each direction.</summary>
        private void BuildPathView(DependencyGraph graph, Node a, Node b)
        {
            if (b == null)
            {
                AddMessage(string.IsNullOrEmpty(pathGuid)
                    ? "Pick the other element in the second field, or right-click an element > Show path with…"
                    : "The second asset is not in the index: it is outside the scanned scope or was created after the last scan.");
                return;
            }
            // Links start from the types of a script, not from its file.
            Node Endpoint(Node node) => node.IsFileWithTypes ? CodeTypeNodes.GetMainType(graph, node) ?? node : node;
            a = Endpoint(a);
            b = Endpoint(b);
            if (a == b)
            {
                AddMessage("Both fields hold the same element: pick two different ones.");
                return;
            }

            bool found = AddPath(graph, a, b);
            found |= AddPath(graph, b, a);
            if (!found)
                AddMessage($"No chain of links joins {a.Name} and {b.Name}, in either direction. Uses the scan cannot see "
                    + "(names built in code, reflection…) are not followed.");
        }

        /// <summary>Adds the chain by which <paramref name="from"/> depends on <paramref name="to"/>. Returns false if there is none.</summary>
        private bool AddPath(DependencyGraph graph, Node from, Node to)
        {
            ImpactedNode first = ImpactAnalysis.FindPath(graph, from.Id, to.Id);
            if (first == null)
                return false;
            Foldout section = new()
            {
                text = $"{from.Name} uses {to.Name} " + (first.Distance == 1 ? "directly" : $"in {first.Distance} links"),
                value = true,
            };
            section.AddToClassList("cst-section");
            section.Add(CreateRow(from, null, LinkDirection.Dependencies, new Ancestry(null, null)));
            int level = 1;
            for (ImpactedNode step = first; step != null; step = step.Next)
            {
                // Each row says how the one above uses it.
                VisualElement row = CreateRow(step.Next?.Node ?? to, step.Edge, LinkDirection.Dependencies, new Ancestry(step.Node.Id, null));
                row.style.marginLeft = 14f * level++;
                section.Add(row);
            }
            _content.Add(section);
            return true;
        }

        /// <summary>"Show path with X": between this element and the one shown in the other views.</summary>
        private void AppendShowPath(DropdownMenu menu, Node node)
        {
            if (ConstellationIndex.Graph == null || node.Id == targetGuid
                || !ConstellationIndex.Graph.TryGetNode(targetGuid, out Node target))
                return;
            menu.AppendAction($"Show path with {target.Name}", _ =>
            {
                pathGuid = node.Id;
                SetView(View.Path);
            });
        }

        /// <summary>Everything that depends on the target, directly or not, by kind, closest first.</summary>
        private void BuildImpactView(DependencyGraph graph, Node target)
        {
            List<ImpactedNode> impacted = ImpactAnalysis.Find(graph, target.Id);
            int direct = impacted.Count(n => n.Distance == 1);
            AddMessage(impacted.Count == 0
                ? "No link found from anything else to this element. Uses the scan cannot see (names built in code, reflection…) are not listed."
                : $"{impacted.Count} elements may be affected if you change or delete it: {direct} directly, "
                  + $"{impacted.Count - direct} through others. Uses the scan cannot see (names built in code, reflection…) are not listed.");
            if (target.IsCodeType && target.FileTypeCount > 1)
                AddMessage($"Its file declares {target.FileTypeCount} types; only the impact of {target.Name} is listed.");

            foreach (IGrouping<NodeKind, ImpactedNode> group in impacted.GroupBy(n => n.Node.Kind).OrderBy(g => g.Key))
            {
                Foldout section = new() { text = $"{group.Key} ({group.Count()})", value = true };
                section.AddToClassList("cst-section");
                foreach (ImpactedNode item in group.Take(MaxChildrenShown))
                {
                    VisualElement entry = CreateRow(item.Node, item.Edge, LinkDirection.Dependents, new Ancestry(target.Id, null));
                    if (item.Distance > 1)
                    {
                        // What it depends on, step by step, down to the target.
                        string through = "through " + string.Join(" › ", item.Through.Select(n => n.Name));
                        Label way = new(through) { enableRichText = false, tooltip = through };
                        way.AddToClassList("cst-summary");
                        way.AddToClassList("cst-summary--row");
                        entry.Insert(1, way); // right under the name
                    }
                    section.Add(entry);
                }
                if (group.Count() > MaxChildrenShown)
                {
                    Label more = new($"… {group.Count() - MaxChildrenShown} more");
                    more.AddToClassList("cst-more");
                    section.Add(more);
                }
                _content.Add(section);
            }
        }

        /// <summary>What differs between the reference scan and the current index.</summary>
        private void BuildChangesView(DependencyGraph graph)
        {
            System.DateTime? time = ConstellationIndex.ReferenceTime;
            bool upToDate = !ConstellationIndex.IsStale && !ConstellationIndex.CodeLinksPending;
            Button save = new(() =>
            {
                // The previous reference cannot be made again.
                if (time.HasValue && !EditorUtility.DisplayDialog("Constellation",
                        $"Replace the reference of {time:g} with the project as it is now?", "Replace", "Cancel"))
                    return;
                if (!ConstellationIndex.SaveReference())
                    ShowNotification(new GUIContent("The reference could not be saved (see the console)"));
                Refresh();
            })
            {
                text = "Set current state as reference",
                tooltip = "Later scans are compared with it. Kept in Library/Constellation, on this computer only.",
                style = { alignSelf = Align.FlexStart },
            };
            save.SetEnabled(upToDate);
            _content.Add(save);
            if (!upToDate)
                AddMessage("The index is behind the project: update or rescan it first. What follows may be incomplete.");
            if (!time.HasValue)
            {
                AddMessage("No reference yet. Save one now, change the project (or switch branch) and rescan: this view then lists the elements and links added or removed.");
                return;
            }

            IndexSnapshot reference = ConstellationIndex.GetReference(out string error);
            if (reference == null)
            {
                AddMessage($"The reference of {time:g} could not be read, save a new one: {error}");
                return;
            }
            if (reference.Scope != ConstellationIndex.Scope)
            {
                AddMessage("The reference was scanned with another scope (packages, Plugins folders): rescan with the same one, or save a new reference.");
                return;
            }

            ScanComparison changes = ScanComparison.Compare(reference.Graph, graph);
            AddMessage(changes.IsEmpty ? $"No element or link changed since the reference of {time:g}."
                : $"Since the reference of {time:g}: {changes.Added.Count} elements added, {changes.Removed.Count} removed, {changes.Moved.Count} moved; "
                  + $"{changes.AddedLinks.Count} links added, {changes.RemovedLinks.Count} removed.");

            Label PlainRow(string text)
            {
                Label row = new(text) { enableRichText = false };
                row.AddToClassList("cst-row");
                return row;
            }

            // Each graph names the ends of its own links: the target of a lost link may be gone.
            VisualElement LinkRow(DependencyGraph of, Edge link, string verb)
            {
                graph.TryGetNode(link.SourceId, out Node source);
                of.TryGetNode(link.TargetId, out Node target);
                VisualElement entry = CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null));
                Label uses = new($"{verb} {target.Name}") { enableRichText = false, tooltip = target.Path };
                uses.AddToClassList("cst-summary");
                uses.AddToClassList("cst-summary--row");
                entry.Insert(1, uses);
                return entry;
            }

            AddProblems("Links added", "Elements that were already there and now use something more.", changes.AddedLinks,
                link => LinkRow(graph, link, "now uses"));
            AddProblems("Links removed", "Elements still there that no longer use something.", changes.RemovedLinks,
                link => LinkRow(reference.Graph, link, "no longer uses"));
            AddProblems("Elements added", "Unfold one to see what it uses.", changes.Added,
                node => CreateRow(node, null, LinkDirection.Dependencies, new Ancestry(null, null)));
            AddProblems("Elements removed", "A renamed class counts as one removed and one added.", changes.Removed,
                node => PlainRow($"{node.Name}  ({node.Path})"));
            AddProblems("Elements moved or renamed", "Same element, other path.", changes.Moved,
                move => PlainRow($"{move.before.Path} → {move.after.Path}"));
        }

        /// <summary>One section per sort of problem; the sorts without any are left out.</summary>
        private void BuildProblemsView(DependencyGraph graph)
        {
            List<Edge> missing = ProblemAnalysis.FindMissing(graph);
            List<DependencyCycle> cycles = ProblemAnalysis.FindCycles(graph);
            ScriptAssemblies assemblies = GetScriptAssemblies();
            // Only references written in an .asmdef of the project: Assembly-CSharp references the others by itself.
            List<(string from, string to)> references = ProblemAnalysis.FindUnusedReferences(graph, assemblies.GetAssembly,
                assemblies.References.Where(r => ScriptAssemblies.GetDefinitionPath(r.from)?.StartsWith("Assets/", System.StringComparison.Ordinal) == true));
            List<(Node node, int uses, int usedBy)> hubs = ProblemAnalysis.FindHubs(graph);
            RuleReport rules = CheckRules(graph);
            _content.Add(new Button(ConstellationSettingsWindow.Open)
            {
                text = "Edit rules",
                tooltip = "Architecture rules of the project, in the settings: what must not depend on what",
                style = { alignSelf = Align.FlexStart },
            });
            if (ConstellationRules.Error != null)
                AddMessage(ConstellationRules.Error);
            if (missing.Count + cycles.Count + references.Count + hubs.Count + rules.Violations.Count + rules.Unmatched.Count == 0)
            {
                AddMessage("No problem found: no broken architecture rule, missing reference, circular dependency, unused assembly reference or highly connected type.");
                return;
            }

            foreach (IGrouping<ArchitectureRule, Edge> broken in rules.Violations.GroupBy(v => v.Value, v => v.Key))
            {
                AddProblems($"Broken rule: {broken.Key}", "Links that the architecture rules of the project forbid (see the settings).", broken.ToList(), link =>
                {
                    graph.TryGetNode(link.SourceId, out Node source);
                    graph.TryGetNode(link.TargetId, out Node target);
                    VisualElement entry = CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null));
                    Label uses = new($"uses {target.Name}") { enableRichText = false, tooltip = target.Path };
                    uses.AddToClassList("cst-summary");
                    uses.AddToClassList("cst-summary--row");
                    entry.Insert(1, uses); // right under the name
                    return entry;
                });
            }

            AddProblems("Rules that check nothing", "One side matches no folder, assembly or namespace of the index: a typo, or something renamed.",
                rules.Unmatched, unmatched =>
                {
                    Label row = new($"{unmatched.rule}: \"{unmatched.side}\" not found") { enableRichText = false };
                    row.AddToClassList("cst-row");
                    return row;
                });

            AddProblems("Missing references", "The asset no longer exists, or a name in code matches nothing.", missing, link =>
            {
                graph.TryGetNode(link.SourceId, out Node source);
                VisualElement entry = CreateRow(source, link, LinkDirection.Dependents, new Ancestry(null, null));
                bool unresolved = link.TargetId.StartsWith("unresolved:", System.StringComparison.Ordinal);
                Label tag = CreateTag(unresolved ? "unresolved" : "missing", "cst-tag--missing");
                tag.tooltip = graph.TryGetNode(link.TargetId, out Node target) ? target.Path : link.TargetId;
                entry.Q(className: "cst-row").Add(tag);
                return entry;
            });

            AddProblems("Circular dependencies", "Elements that depend on each other: none can be changed, moved or tested alone.", cycles, cycle =>
            {
                Foldout loop = new() { text = $"{cycle.Members.Count} elements: {string.Join(", ", cycle.Members.Take(4).Select(n => n.Name))}"
                    + (cycle.Members.Count > 4 ? "…" : string.Empty), value = false };
                bool filled = false;
                loop.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != loop || !evt.newValue || filled)
                        return;
                    filled = true;
                    loop.Add(CreateRow(cycle.Members[0], null, LinkDirection.Dependencies, new Ancestry(null, null)));
                    int level = 1;
                    foreach (Edge link in cycle.Links.Take(MaxChildrenShown))
                    {
                        // Each row says how the one above uses it; the last one is the first again.
                        graph.TryGetNode(link.TargetId, out Node node);
                        VisualElement row = CreateRow(node, link, LinkDirection.Dependencies, new Ancestry(link.SourceId, null));
                        row.style.marginLeft = 14f * System.Math.Min(level++, 10);
                        loop.Add(row);
                    }
                    int others = cycle.Members.Count - cycle.Links.Count;
                    if (others > 0)
                    {
                        Label more = new($"A shortest loop; {others} more elements are tied to it by other loops.");
                        more.AddToClassList("cst-more");
                        loop.Add(more);
                    }
                });
                return loop;
            });

            AddProblems("Unused assembly references", "Declared in an .asmdef, but the scan sees no link that needs them. "
                + "It does not see every use (method calls, local variables…): check that the code compiles after removing one.", references, reference =>
            {
                VisualElement row = new() { tooltip = "Click to ping the assembly definition" };
                row.AddToClassList("cst-row");
                Label name = new($"{reference.from} → {reference.to}");
                name.AddToClassList("cst-name");
                row.Add(name);
                row.RegisterCallback<ClickEvent>(_ => EditorGUIUtility.PingObject(
                    AssetDatabase.LoadMainAssetAtPath(ScriptAssemblies.GetDefinitionPath(reference.from))));
                return row;
            });

            AddProblems("Highly connected types", $"At least {ProblemAnalysis.HubLinks} links with other code: a change there spreads far. Not always a fault.", hubs, hub =>
            {
                VisualElement entry = CreateRow(hub.node, null, LinkDirection.Dependents, new Ancestry(null, null));
                entry.Q(className: "cst-row").Add(CreateTag($"uses {hub.uses} · used by {hub.usedBy}", null));
                return entry;
            });
        }

        private void AddProblems<T>(string title, string explanation, List<T> problems, System.Func<T, VisualElement> createRow)
        {
            if (problems.Count == 0)
                return;
            Foldout section = new() { text = $"{title} ({problems.Count})", value = true };
            section.AddToClassList("cst-section");
            Label why = new(explanation);
            why.AddToClassList("cst-message");
            section.Add(why);
            foreach (T problem in problems.Take(MaxChildrenShown))
                section.Add(createRow(problem));
            if (problems.Count > MaxChildrenShown)
            {
                Label more = new($"… {problems.Count - MaxChildrenShown} more");
                more.AddToClassList("cst-more");
                section.Add(more);
            }
            _content.Add(section);
        }

        private void BuildUnusedView()
        {
            IReadOnlyList<UnusedAsset> unused = ConstellationIndex.GetUnusedAssets();
            AddMessage($"{unused.Count} assets are not reachable from the project roots: project settings and scenes in build, "
                + "Resources, Addressables, Editor/Tests folders, plugins and assembly definitions. "
                + "Assets used only from code (GetComponent, AddComponent, constants…) can appear here: check before deleting.");

            foreach (IGrouping<NodeKind, UnusedAsset> group in unused.GroupBy(u => u.Node.Kind))
            {
                Foldout section = new() { text = $"{group.Key} ({group.Count()})", value = true };
                section.AddToClassList("cst-section");
                foreach (UnusedAsset item in group.Take(MaxChildrenShown))
                {
                    VisualElement row = CreateRow(item.Node, null, LinkDirection.Dependents, new Ancestry(null, null));
                    if (item.IsOrphan)
                        row.Q(className: "cst-row").Add(CreateTag("orphan", "cst-tag--orphan"));
                    section.Add(row);
                }
                if (group.Count() > MaxChildrenShown)
                {
                    Label more = new($"… {group.Count() - MaxChildrenShown} more");
                    more.AddToClassList("cst-more");
                    section.Add(more);
                }
                _content.Add(section);
            }
        }

        private void UpdateStatus(DependencyGraph graph)
        {
            int pending = ConstellationIndex.PendingChangeCount;
            _updateButton.text = $"Update ({pending})";
            _updateButton.style.display = graph != null && pending > 0 && ConstellationIndex.RescanReason == null
                ? DisplayStyle.Flex
                : DisplayStyle.None;

            if (graph == null)
            {
                _statusLabel.text = "No index";
                _staleBox.style.display = DisplayStyle.None;
                _binaryBox.style.display = DisplayStyle.None;
                return;
            }

            string scope = ScanScopes.GetLabel(ConstellationIndex.Scope);
            string origin = ConstellationIndex.LoadedFromCache
                ? $"cached scan of {ConstellationIndex.LastScanTime:g} (loaded in {ConstellationIndex.LoadDuration.TotalMilliseconds:0} ms)"
                : $"scanned at {ConstellationIndex.LastScanTime:HH:mm:ss} in {ConstellationIndex.LastScanDuration.TotalSeconds:0.0} s";
            string update = ConstellationIndex.LastUpdateCount > 0
                ? $" · updated {ConstellationIndex.LastUpdateTime:HH:mm:ss} ({ConstellationIndex.LastUpdateCount} assets, "
                  + $"{ConstellationIndex.LastUpdateDuration.TotalMilliseconds:0} ms)"
                : string.Empty;
            _statusLabel.text = $"{graph.NodeCount} assets · {graph.EdgeCount} links · {scope} · {origin}{update}";

            string warning = null;
            if (ConstellationIndex.Scope != CurrentScope)
                warning = "The scan scope changed. Rescan to apply it.";
            else if (ConstellationIndex.RescanReason != null)
                warning = ConstellationIndex.RescanReason + " Rescan to update the links.";
            else if (pending > 0 && !ConstellationIndex.AutoUpdate)
                warning = $"{pending} assets changed since the last update. Click Update to apply them (automatic updates are off).";
            else if (ConstellationIndex.CodeLinksPending)
                warning = "Scripts changed: code links (inheritance, fields, requires, editors) will be updated after compilation.";
            _staleBox.text = warning ?? string.Empty;
            _staleBox.style.display = warning == null ? DisplayStyle.None : DisplayStyle.Flex;

            int binary = ConstellationIndex.BinaryFilesSkipped;
            _binaryBox.text = $"{binary} binary-serialized assets were skipped: their links have no GameObject/field details. "
                + "Use Project Settings > Editor > Asset Serialization > Force Text to get them.";
            _binaryBox.style.display = binary > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void AddMessage(string message)
        {
            Label label = new(message);
            label.AddToClassList("cst-message");
            _content.Add(label);
        }

        private VisualElement CreateHeader(Node node)
        {
            VisualElement header = new();
            header.AddToClassList("cst-header");

            Image icon = new() { image = AssetDatabase.GetCachedIcon(node.Path) };
            icon.AddToClassList("cst-header-icon");
            header.Add(icon);

            VisualElement texts = new();
            texts.AddToClassList("cst-header-texts");
            Label name = new(node.Name);
            name.AddToClassList("cst-header-name");
            texts.Add(name);
            Label details = new($"{DescribeKind(node)} · {node.Path}") { enableRichText = false };
            details.AddToClassList("cst-dim");
            texts.Add(details);
            if (node.Summary != null && ConstellationSettings.ShowLinkSummaries)
            {
                // The documentation of a code type, in full, under its kind and path.
                Label summary = new(node.Summary) { enableRichText = false };
                summary.AddToClassList("cst-summary");
                summary.AddToClassList("cst-summary--header");
                texts.Add(summary);
            }
            header.Add(texts);

            header.RegisterCallback<ClickEvent>(_ => Ping(node));
            return header;
        }

        /// <summary>"class (MonoBehaviour)", "abstract class", "Prefab (GameObject)"…</summary>
        private static string DescribeKind(Node node)
        {
            if (node.IsCodeType)
            {
                string unityBase = node.TypeName != null && node.TypeName != "MonoScript" ? $" ({node.TypeName})" : string.Empty;
                return CodeTypeNodes.Describe(node) + unityBase;
            }
            string type = node.ClassName ?? node.TypeName;
            return $"{node.Kind}{(type != null ? $" ({type})" : string.Empty)}";
        }

        private VisualElement CreateSection(string title, Node root, LinkDirection direction)
        {
            Foldout section = new() { text = $"{title} ({ConstellationIndex.Graph.GetEdges(root.Id, direction).Count})", value = true };
            section.AddToClassList("cst-section");
            Ancestry chain = new(root.Id, null);
            if (!AddChildren(section.contentContainer, root.Id, direction, chain))
            {
                Label none = new("None");
                none.AddToClassList("cst-dim");
                none.AddToClassList("cst-more");
                section.Add(none);
            }
            return section;
        }

        /// <summary>Adds one row per neighbor of <paramref name="id"/>. Returns false if there is none.</summary>
        private bool AddChildren(VisualElement container, string id, LinkDirection direction, Ancestry chain)
        {
            List<(Node node, Edge edge)> neighbors = GetNeighbors(id, direction);
            foreach ((Node node, Edge edge) in neighbors.Take(MaxChildrenShown))
                container.Add(CreateRow(node, edge, direction, chain));

            if (neighbors.Count > MaxChildrenShown)
            {
                Label more = new($"… {neighbors.Count - MaxChildrenShown} more");
                more.AddToClassList("cst-more");
                container.Add(more);
            }
            return neighbors.Count > 0;
        }

        /// <param name="edge">The edge linking this row to its parent row (in either direction).</param>
        private VisualElement CreateRow(Node node, Edge edge, LinkDirection direction, Ancestry chain)
        {
            VisualElement entry = new();
            VisualElement row = new();
            row.AddToClassList("cst-row");
            row.tooltip = (node.ClassName != null ? $"{node.Path}\n{node.ClassName}" : node.Path)
                + (node.Summary != null ? "\n\n" + node.Summary : string.Empty);
            entry.Add(row);

            bool isCycle = chain.Contains(node.Id);
            int childCount = isCycle ? 0 : ConstellationIndex.Graph.GetEdges(node.Id, direction).Count;
            bool expandable = childCount > 0;

            Label arrow = new(expandable ? "▸" : string.Empty);
            arrow.AddToClassList("cst-arrow");
            row.Add(arrow);

            Image icon = new() { image = AssetDatabase.GetCachedIcon(node.Path) };
            icon.AddToClassList("cst-icon");
            row.Add(icon);

            Label name = new(node.Name);
            name.AddToClassList("cst-name");
            row.Add(name);

            Label kind = new(node.IsCodeType ? CodeTypeNodes.Describe(node) : node.Kind.ToString());
            kind.AddToClassList("cst-kind");
            row.Add(kind);

            if (node.Kind == NodeKind.Missing)
                row.Add(CreateTag(node.Id.StartsWith("unresolved:", System.StringComparison.Ordinal) ? "unresolved" : "missing", "cst-tag--missing"));
            if (edge != null && ConstellationSettings.ShowLinkTags)
            {
                foreach ((string text, EdgeKind linkKind) in GetEdgeTags(edge, direction))
                    row.Add(linkKind == EdgeKind.None ? CreateTag(text, null) : CreateLinkTag(text, linkKind));
            }
            if (expandable && ConstellationSettings.ShowLinkCounts)
                row.Add(CreateTag(childCount.ToString(), null));
            if (isCycle)
                row.Add(CreateTag("cycle", "cst-tag--cycle"));
            if (!node.InScope && node.Kind != NodeKind.Missing)
                row.Add(CreateTag("out of scope", null));

            if (node.Summary != null && ConstellationSettings.ShowLinkSummaries)
            {
                // One line under the name; the whole text is in the row's tooltip.
                Label summary = new(node.Summary) { enableRichText = false, pickingMode = PickingMode.Ignore };
                summary.AddToClassList("cst-summary");
                summary.AddToClassList("cst-summary--row");
                entry.Add(summary);
            }
            if (ConstellationSettings.ShowLinkDetails && edge != null && edge.Details.Count > 0)
                entry.Add(CreateDetails(edge));

            if (expandable)
            {
                VisualElement children = new();
                children.AddToClassList("cst-children");
                children.style.display = DisplayStyle.None;
                entry.Add(children);

                bool populated = false;
                arrow.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();
                    if (!populated)
                    {
                        AddChildren(children, node.Id, direction, new Ancestry(node.Id, chain));
                        populated = true;
                    }
                    bool open = children.style.display == DisplayStyle.None;
                    children.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                    arrow.text = open ? "▾" : "▸";
                });
            }

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.clickCount == 2)
                    FocusOn(node.Id, scanIfNeeded: false);
                else
                    Ping(node);
            });

            row.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                evt.menu.AppendAction("Show links of this asset", _ => FocusOn(node.Id, scanIfNeeded: false, View.Links));
                evt.menu.AppendAction("Show impact", _ => FocusOn(node.Id, scanIfNeeded: false, View.Impact));
                AppendShowPath(evt.menu, node);
                evt.menu.AppendAction("Show in constellation", _ => FocusOn(node.Id, scanIfNeeded: false, View.Constellation));
                evt.menu.AppendAction("Select in Project", _ =>
                {
                    Object asset = AssetDatabase.LoadMainAssetAtPath(node.Path);
                    if (asset != null)
                        Selection.activeObject = asset;
                });
                evt.menu.AppendAction("Copy path", _ => EditorGUIUtility.systemCopyBuffer = node.Path);
                evt.menu.AppendAction("Copy GUID", _ => EditorGUIUtility.systemCopyBuffer = node.Id);
                if (edge != null && edge.Details.Count > 0)
                {
                    evt.menu.AppendAction("Copy link details", _ =>
                        EditorGUIUtility.systemCopyBuffer = string.Join("\n", edge.Details.Select(d => d.ToString())));
                }
            }));

            return entry;
        }

        /// <summary>Short labels for the kinds of a link, worded from the point of view of the row.</summary>
        /// <summary>Tags of a link, each with its link kind (None: a neutral tag).</summary>
        private static IEnumerable<(string text, EdgeKind kind)> GetEdgeTags(Edge edge, LinkDirection direction)
        {
            bool forward = direction == LinkDirection.Dependencies;
            if (edge.Has(EdgeKind.PrefabVariant))
                yield return (forward ? "variant of" : "variant", EdgeKind.PrefabVariant);
            if (edge.Has(EdgeKind.PrefabInstance))
                yield return ("instance", EdgeKind.PrefabInstance);
            if (edge.Has(EdgeKind.UsesScript))
                yield return (forward ? "script" : "on object", EdgeKind.UsesScript);
            if (edge.Has(EdgeKind.References))
                yield return ("reference", EdgeKind.References);
            if (edge.Details.Any(d => d.IsOverride))
                yield return ("override", EdgeKind.None);
            if (edge.Has(EdgeKind.Inherits))
                yield return (forward ? "base class" : "subclass", EdgeKind.Inherits);
            if (edge.Has(EdgeKind.FieldType))
                yield return ("field type", EdgeKind.FieldType);
            if (edge.Has(EdgeKind.RequiresComponent))
                yield return (forward ? "required" : "requires it", EdgeKind.RequiresComponent);
            if (edge.Has(EdgeKind.EditorFor))
                yield return (forward ? "inspected" : "editor", EdgeKind.EditorFor);
            if (edge.Has(EdgeKind.SoftReference))
                yield return ("soft", EdgeKind.SoftReference);
            if (edge.Has(EdgeKind.SingletonAccess))
                yield return (forward ? "singleton" : "singleton used", EdgeKind.SingletonAccess);
            if (edge.Has(EdgeKind.StaticAccess))
                yield return (forward ? "static access" : "static used", EdgeKind.StaticAccess);
            if (edge.Has(EdgeKind.ComponentLookup))
                yield return (forward ? "GetComponent" : "looked up", EdgeKind.ComponentLookup);
            if (edge.Has(EdgeKind.DeclaredIn))
                yield return (forward ? "declared in" : "declares", EdgeKind.DeclaredIn);
        }

        /// <summary>A tag in the color of its link kind, as the link is drawn in the constellation.</summary>
        private static VisualElement CreateLinkTag(string text, EdgeKind kind)
        {
            // Icon of the link kind, then its name; colored like the kind in the constellation.
            VisualElement tag = new();
            tag.AddToClassList("cst-tag");
            tag.AddToClassList("cst-tag--link");
            tag.Add(new LinkKindIcon(kind, 9f));
            Label name = new(text);
            name.AddToClassList("cst-tag__text");
            tag.Add(name);
            Color color = ConstellationPalette.GetKindColor(kind);
            tag.style.backgroundColor = new Color(color.r, color.g, color.b, 0.22f);
            tag.style.borderTopColor = tag.style.borderBottomColor = tag.style.borderLeftColor = tag.style.borderRightColor =
                new Color(color.r, color.g, color.b, 0.7f);
            name.style.color = Color.Lerp(color, Color.white, 0.35f);
            tag.tooltip = ConstellationPalette.GetKindLabel(kind);
            return tag;
        }

        /// <summary>Lists where, inside the source asset, the link comes from.</summary>
        private static VisualElement CreateDetails(Edge edge)
        {
            VisualElement container = new();
            container.AddToClassList("cst-details");
            foreach (LinkDetail detail in edge.Details)
            {
                Label line = new("↳ " + detail);
                line.AddToClassList("cst-detail");
                if (detail.IsOverride)
                    line.AddToClassList("cst-detail--override");
                container.Add(line);
            }
            if (edge.DroppedDetails > 0)
            {
                Label more = new($"… {edge.DroppedDetails} more");
                more.AddToClassList("cst-detail");
                container.Add(more);
            }
            return container;
        }

        private static Label CreateTag(string text, string extraClass)
        {
            Label tag = new(text);
            tag.AddToClassList("cst-tag");
            if (extraClass != null)
                tag.AddToClassList(extraClass);
            return tag;
        }

        private static List<(Node node, Edge edge)> GetNeighbors(string id, LinkDirection direction)
        {
            DependencyGraph graph = ConstellationIndex.Graph;
            List<(Node, Edge)> result = new List<(Node, Edge)>();
            foreach (Edge edge in graph.GetEdges(id, direction))
            {
                if (graph.TryGetNode(edge.OtherEnd(direction), out Node node))
                    result.Add((node, edge));
            }
            result.Sort((a, b) =>
            {
                int byKind = a.Item1.Kind.CompareTo(b.Item1.Kind);
                return byKind != 0 ? byKind : string.CompareOrdinal(a.Item1.Path, b.Item1.Path);
            });
            return result;
        }

        private static void Ping(Node node)
        {
            Object asset = AssetDatabase.LoadMainAssetAtPath(node.Path);
            if (asset != null)
                EditorGUIUtility.PingObject(asset);
        }

        /// <summary>Path from the tree root to the current row, used to detect cycles.</summary>
        private sealed class Ancestry
        {
            private readonly string _id;
            private readonly Ancestry _parent;

            public Ancestry(string id, Ancestry parent)
            {
                _id = id;
                _parent = parent;
            }

            public bool Contains(string candidate)
            {
                for (Ancestry current = this; current != null; current = current._parent)
                {
                    if (current._id == candidate)
                        return true;
                }
                return false;
            }
        }
    }
}
