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
    /// <summary>The maps: the whole project, or the constellation around one element.</summary>
    public sealed class ConstellationWindow : ConstellationWindowBase
    {
        /// <summary>"Expand one level" stops before the map shows more items than this.</summary>
        private const int MaxExpandedItems = 600;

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

        /// <summary>Id of the element whose circular dependencies alone are shown, while it is the center.</summary>
        [SerializeField] private string cyclesOf = string.Empty;

        /// <summary>
        /// Links to cut between two folders, "source\ntarget": the map shows only what links these folders. Empty: the usual map.
        /// </summary>
        [SerializeField] private List<string> cutLinks = new();

        private Button _leaveCutsButton;

        /// <summary>What the constellation is limited to; null when it is not.</summary>
        private DependencyCycle _shownCycle;
        private Button _leaveCyclesButton;
        private ToolbarMenu _linksMenu;
        private ToolbarMenu _kindsMenu;

        /// <summary>The node style just changed: the shown map is arranged again, with room for their new shape.</summary>
        private bool _restyleRequested;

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

        /// <summary>The shown map is placed again: zones were just turned on, or everything closed.</summary>
        private bool _arrangeRequested;

        // The project map is rebuilt only when the index or the type filter changes.
        private ProjectMap _projectMap;
        private int _projectMapRevision = -1;
        private int _projectMapHiddenKinds;
        private MapGrouping _projectMapGrouping;
        private string _projectMapOnly;

        private ToolbarMenu _groupingMenu;
        private ToolbarToggle _assemblyReferencesToggle;

        // Layout currently shown in the star map, saved before it is replaced.
        private string _shownLayoutKey;
        private bool _resetLayoutRequested;

        // Undo of the changes made by hand on the maps.
        [SerializeField] private MapHistory history;
        [SerializeField] private int historyStep;
        private IReadOnlyDictionary<string, SavedPosition> _undoneLayout;

        protected override bool ShowsMaps => true;

        protected override string Title => "Constellation";

        // Priorities more than 10 apart draw a separator: maps and links, then analyses, then the settings.
        [MenuItem("Window/Constellation/Project Map", false, 2001)]
        private static void OpenMap() => OpenView(View.Map);

        [MenuItem("Assets/Constellation/Show Constellation", false, 2001)]
        private static void ShowConstellationForSelection() => OpenViewOfSelection(View.Constellation);

        /// <summary>For a script with several types: the main one, or else the first of them that is in a loop.</summary>
        [MenuItem("Assets/Constellation/Show Circular Dependencies", false, 2004)]
        private static void ShowCyclesForSelection()
        {
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(Selection.activeObject));
            ConstellationWindow window = Open();
            window.FocusOn(guid, scanIfNeeded: true, View.Constellation);
            DependencyGraph graph = ConstellationIndex.Graph;
            if (graph == null || !graph.TryGetNode(guid, out Node asset))
                return; // the window says why

            HashSet<string> inLoops = new(ProblemAnalysis.FindCycles(graph).SelectMany(c => c.Members).Select(m => m.Id));
            Node found = CodeTypeNodes.GetTypes(graph, asset).OrderByDescending(t => t.ClassName == asset.ClassName).Prepend(asset)
                .FirstOrDefault(n => inLoops.Contains(n.Id));
            if (found != null)
                window.ShowCyclesOf(found.Id);
            else
                window.ShowNotification(new GUIContent(Tr("message.no_cycle", asset.Name)));
        }

        [MenuItem("Assets/Constellation/Show Circular Dependencies", true)]
        [MenuItem("Assets/Constellation/Show Constellation", true)]
        private static bool ValidateShowConstellation() => IsAssetSelected();

        public static ConstellationWindow Open() => Open<ConstellationWindow>();

        protected override void OnEnable()
        {
            base.OnEnable();
            _shownNodeStyle = ConstellationSettings.NodeStyle;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Undo.undoRedoPerformed -= OnUndoRedo;
            SaveShownLayout();
            ConstellationLayouts.Flush();
        }

        private void OnDestroy()
        {
            if (history == null)
                return;
            Undo.ClearUndo(history);
            DestroyImmediate(history);
        }

        private void RecordLayout(string name, string key, IReadOnlyDictionary<string, SavedPosition> before)
        {
            if (history == null)
            {
                history = CreateInstance<MapHistory>();
                history.hideFlags = HideFlags.HideAndDontSave;
            }
            history.Record(name, key, before, _graphView.GetLayout());
            historyStep = history.Step;
        }

        private void OnUndoRedo()
        {
            if (history == null || history.Step == historyStep)
                return; // something else in the project
            historyStep = history.Step;
            if (history.Key != _shownLayoutKey)
            {
                ConstellationLayouts.Set(history.Key, history.Layout); // for the next time that map is shown
                return;
            }
            _undoneLayout = history.Layout;
            Refresh();
            _undoneLayout = null;
        }

        /// <summary>Where the items of a map were: just undone, on screen, or the last time it was shown.</summary>
        private IReadOnlyDictionary<string, SavedPosition> GetPreviousLayout(string key, bool isShown) =>
            _undoneLayout
            ?? (_resetLayoutRequested || _restyleRequested || _arrangeRequested ? null : isShown ? _graphView.GetLayout() : ConstellationLayouts.Get(key));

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
            string key = _shownLayoutKey;
            Dictionary<string, SavedPosition> before = _graphView.GetLayout();
            ConstellationLayouts.Remove(key);
            _shownLayoutKey = null;
            _resetLayoutRequested = true;
            Refresh();
            if (_shownLayoutKey == key)
                RecordLayout(Tr("undo.reset_layout"), key, before);
        }

        protected override void ForgetShownLayout() => _shownLayoutKey = null;

        protected override void AddViewElements()
        {
            _graphToolbar = CreateGraphToolbar();
            rootVisualElement.Add(_graphToolbar);

            _graphView = new StarMapView { HighlightTrigger = ConstellationSettings.HighlightTrigger };
            _graphView.ItemClicked += OnMapItemClicked;
            _graphView.ItemsMoved += before =>
            {
                if (_shownLayoutKey != null)
                    RecordLayout(Tr("undo.move"), _shownLayoutKey, before);
            };
            _graphView.ItemDoubleClicked += OnMapItemDoubleClicked;
            _graphView.ContextMenuRequested += FillMapContextMenu;
            _graphView.ZoneDoubleClicked += OnMapZoneDoubleClicked;
            _graphView.ZoneContextMenuRequested += FillZoneContextMenu;
            _graphView.SetSearch(graphSearch);
            rootVisualElement.Add(_graphView);
            _graphView.Actions.Add(CreateMapActions());
            _leaveCyclesButton = new Button(() => ShowCyclesOf(string.Empty))
            {
                text = Tr("map.only_cycles") + "  ×",
                tooltip = Tr("map.only_cycles.tooltip"),
            };
            _leaveCyclesButton.AddToClassList("cst-graph-action");
            _leaveCyclesButton.AddToClassList("cst-graph-action--on");
            _graphView.Actions.Add(_leaveCyclesButton);
            _leaveCutsButton = new Button(() => ShowOnly(mapOnly)) { tooltip = Tr("map.cuts.tooltip"), enableRichText = false };
            _leaveCutsButton.AddToClassList("cst-graph-action");
            _leaveCutsButton.AddToClassList("cst-graph-action--on");
            _graphView.Actions.Add(_leaveCutsButton);
            _graphView.Actions.Add(CreateFrameButton());
        }

        protected override void ReadPreferences(Preferences preferences)
        {
            visibleLinks = preferences.visibleLinks;
            hiddenKinds = preferences.hiddenKinds;
            graphDepth = Mathf.Clamp(preferences.graphDepth, 1, 5);
            graphDirection = preferences.graphDirection;
            highlightUnused = preferences.highlightUnused;
            mapGrouping = (MapGrouping)preferences.mapGrouping;
            showAssemblyReferences = preferences.showAssemblyReferences;
            showZones = preferences.showZones;
            showBuildStatus = preferences.showBuildStatus;
        }

        protected override void WritePreferences(Preferences preferences)
        {
            preferences.visibleLinks = visibleLinks;
            preferences.hiddenKinds = hiddenKinds;
            preferences.graphDepth = graphDepth;
            preferences.graphDirection = graphDirection;
            preferences.highlightUnused = highlightUnused;
            preferences.mapGrouping = (int)mapGrouping;
            preferences.showAssemblyReferences = showAssemblyReferences;
            preferences.showZones = showZones;
            preferences.showBuildStatus = showBuildStatus;
        }

        protected override void UpdateControls(DependencyGraph graph)
        {
            _constellationControls.style.display = view == View.Constellation ? DisplayStyle.Flex : DisplayStyle.None;
            _mapControls.style.display = view == View.Map ? DisplayStyle.Flex : DisplayStyle.None;
            List<Edge> cuts = graph != null ? GetCuts(graph) : new List<Edge>();
            if (graph != null && cuts.Count == 0)
                cutLinks.Clear(); // all cut since
            bool showsCuts = view == View.Map && cuts.Count > 0;
            _mapActions.style.display = view == View.Map && !showsCuts ? DisplayStyle.Flex : DisplayStyle.None;
            _leaveCutsButton.style.display = showsCuts ? DisplayStyle.Flex : DisplayStyle.None;
            if (showsCuts)
                _leaveCutsButton.text = Tr("map.cuts", ShortFolder(graph, cuts[0].SourceId), ShortFolder(graph, cuts[0].TargetId), cuts.Count) + "  ×";
            _mapControls.SetEnabled(!showsCuts);
            _showAllButton.style.display = string.IsNullOrEmpty(mapOnly) ? DisplayStyle.None : DisplayStyle.Flex;
            _showAllButton.text = Tr("map.only", MapModelBuilder.TranslateName(mapOnly.Substring(mapOnly.LastIndexOf('/') + 1))) + "  ×";
            _groupingMenu.text = mapGrouping == MapGrouping.Assemblies ? Tr("map.grouping.assembly")
                : mapGrouping == MapGrouping.Namespaces ? Tr("map.grouping.namespace") : Tr("map.grouping.folder");
            _zonesToggle.SetValueWithoutNotify(showZones);
            _assemblyReferencesToggle.style.display = mapGrouping == MapGrouping.Assemblies ? DisplayStyle.Flex : DisplayStyle.None;
            _depthMenu.text = Tr("map.depth", graphDepth);
            _directionMenu.text = graphDirection == NeighborhoodDirection.Both ? Tr("map.direction.both")
                : graphDirection == NeighborhoodDirection.Dependencies ? Tr("map.direction.dependencies") : Tr("map.direction.dependents");
            if (view == View.Constellation && graph != null)
            {
                _shownCycle = !string.IsNullOrEmpty(cyclesOf) && cyclesOf == targetGuid ? ProblemAnalysis.FindCycle(graph, targetGuid) : null;
                if (_shownCycle == null)
                    cyclesOf = string.Empty; // another center, or the loop was broken
            }
            bool showsCycle = view == View.Constellation && _shownCycle != null;
            _leaveCyclesButton.style.display = showsCycle ? DisplayStyle.Flex : DisplayStyle.None;
            foreach (ToolbarMenu filter in new[] { _depthMenu, _directionMenu, _linksMenu, _kindsMenu })
                filter.SetEnabled(!showsCycle && !showsCuts); // always shown whole
            ShowGraph(false);
        }

        protected override void ShowView(DependencyGraph graph, Node target)
        {
            if (view == View.Map && cutLinks.Count > 0)
                ShowCutMap(graph);
            else if (view == View.Map)
                ShowProjectMap(graph);
            else
                ShowConstellation(graph, target);
        }

        private void ShowConstellation(DependencyGraph graph, Node target)
        {
            string key = ConstellationLayouts.GetCenterKey(target.Id) + (_shownCycle != null ? ":cycles" : string.Empty) + LayoutSuffix;
            bool sameCenter = key == _shownLayoutKey && !_resetLayoutRequested;
            bool fromConstellation = _shownLayoutKey?.StartsWith(ConstellationLayouts.GetCenterKey(string.Empty), System.StringComparison.Ordinal) == true;
            SaveShownLayout();
            IReadOnlyDictionary<string, SavedPosition> saved = GetPreviousLayout(key, sameCenter);
            ScriptAssemblies assemblies = GetScriptAssemblies();
            BuildAnalysis build = ConstellationIndex.GetBuildAnalysis(assemblies.IsRuntime);
            (MapModel model, MapLayout layout) = MapModelBuilder.FromNeighborhood(BuildNeighborhood(graph, target), saved,
                assemblies.GetAssembly, ConstellationSettings.NodeStyle, build != null ? build.GetStatus : null,
                CheckRules(graph).Violations);
            model.ShowBuildStatus = showBuildStatus;
            _restyleRequested = false;
            model.VisibleKinds = ConstellationPalette.GetKinds(_shownCycle != null ? LinkGroup.All : visibleLinks); // strands only for the kinds shown
            _graphView.SetModel(model, layout, keepCamera: sameCenter && !model.Rearranged, animate: fromConstellation);
            _shownLayoutKey = key;
            _resetLayoutRequested = false;
            ShowGraph(true);
        }

        /// <summary>
        /// The constellation around <paramref name="target"/> with the current depth, direction and filters; or only
        /// what is in a loop with it.
        /// </summary>
        private Neighborhood BuildNeighborhood(DependencyGraph graph, Node target)
        {
            if (_shownCycle != null)
            {
                HashSet<string> members = new(_shownCycle.Members.Select(m => m.Id));
                return Neighborhood.Extract(graph, target.Id, int.MaxValue, NeighborhoodDirection.Both, null, node => members.Contains(node.Id));
            }
            return Neighborhood.Extract(graph, target.Id, graphDepth, graphDirection,
                edge => (ConstellationPalette.GetGroups(edge.Kinds) & visibleLinks) != 0,
                node => (hiddenKinds & (1 << (int)node.Kind)) == 0);
        }

        /// <summary>Limits the constellation to the circular dependencies of an element, at its center (empty: back to all).</summary>
        private void ShowCyclesOf(string id)
        {
            cyclesOf = id;
            FocusOn(id.Length > 0 ? id : targetGuid, scanIfNeeded: false, View.Constellation);
        }

        private void AppendShowCycles(DropdownMenu menu, Node node)
        {
            DependencyCycle cycle = ProblemAnalysis.FindCycle(ConstellationIndex.Graph, node.Id);
            if (cycle == null)
                menu.AppendAction(Tr("menu.no_cycle"), null, DropdownMenuAction.Status.Disabled);
            else
                menu.AppendAction(Tr("menu.show_cycles", cycle.Members.Count), _ => ShowCyclesOf(node.Id));
        }

        private GraphSlice GetCurrentSlice()
        {
            DependencyGraph graph = ConstellationIndex.Graph;
            if (graph == null || !graph.TryGetNode(targetGuid, out Node target))
                return null;
            string direction = graphDirection == NeighborhoodDirection.Both ? "both ways" : graphDirection.ToString().ToLowerInvariant();
            return GraphSlice.FromNeighborhood(BuildNeighborhood(graph, target),
                _shownCycle != null ? $"{target.Path}, circular dependencies" : $"{target.Path}, depth {graphDepth}, {direction}");
        }

        protected override void AddExports(ToolbarMenu menu)
        {
            AddCurrent("JSON…", ExportFormat.Json);
            AddCurrent("Graphviz (.dot)…", ExportFormat.Dot);
            AddCurrent("Mermaid (.mmd)…", ExportFormat.Mermaid);
            menu.menu.AppendAction(Tr("export.menu.copy_mermaid"), _ =>
            {
                GraphSlice slice = GetCurrentSlice();
                if (slice != null)
                    ConstellationExport.CopyToClipboard(slice, ExportFormat.Mermaid);
            }, WhenTarget);
            return;

            DropdownMenuAction.Status WhenTarget(DropdownMenuAction _) =>
                ConstellationIndex.Graph != null && ConstellationIndex.Graph.TryGetNode(targetGuid, out Node _)
                    ? DropdownMenuAction.Status.Normal
                    : DropdownMenuAction.Status.Disabled;

            void AddCurrent(string label, ExportFormat format) => menu.menu.AppendAction(Tr("export.menu.constellation", label), _ =>
            {
                GraphSlice slice = GetCurrentSlice();
                if (slice != null)
                    ConstellationExport.SaveWithDialog(slice, format, NodePaths.GetFileNameWithoutExtension(slice.Center.Path) + "-constellation");
            }, WhenTarget);
        }

        /// <summary>Node style the shown map was built with: a new style shakes the layout up.</summary>
        /// (Not read in a field initializer: Unity forbids EditorPrefs in a ScriptableObject constructor.)
        private NodeStyle? _shownNodeStyle;

        /// <summary>A setting changed (settings window): the view is rebuilt; with a new node style, nodes make room for their shape.</summary>
        protected override void RebuildGUI()
        {
            SaveShownLayout();
            _shownLayoutKey = null; // read again by the new map view
            base.RebuildGUI();
        }

        protected override void OnSettingsChanged()
        {
            if (_graphView != null)
                _graphView.HighlightTrigger = ConstellationSettings.HighlightTrigger;
            if (_shownNodeStyle != null && ConstellationSettings.NodeStyle != _shownNodeStyle)
            {
                _shownNodeStyle = ConstellationSettings.NodeStyle;
                _restyleRequested = true;
            }
            base.OnSettingsChanged();
        }

        protected override void AddIndexActions(DropdownMenu menu)
        {
            menu.AppendAction(Tr("menu.reset_map_layout"), _ => ResetLayout(),
                _ => _shownLayoutKey != null ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            menu.AppendAction(Tr("menu.forget_layouts"), _ =>
            {
                ConstellationLayouts.Clear();
                ResetLayout();
            });
        }

        private void ShowGraph(bool show)
        {
            _graphToolbar.style.display = show ? DisplayStyle.Flex : DisplayStyle.None; // its options act on the graph only
            _graphView.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            _content.style.display = show ? DisplayStyle.None : DisplayStyle.Flex;
        }

        /// <summary>Project map buttons, in the top right corner of the map.</summary>
        private VisualElement CreateMapActions()
        {
            _mapActions = new VisualElement();
            _mapActions.AddToClassList("cst-graph-actions-group");

            _showAllButton = new Button(() => ShowOnly(string.Empty)) { tooltip = Tr("map.show_whole_map.tooltip") };
            _showAllButton.AddToClassList("cst-graph-action");
            _showAllButton.AddToClassList("cst-graph-action--on");
            _mapActions.Add(_showAllButton);

            _zonesToggle = new Toggle
            {
                text = Tr("map.zones"),
                value = showZones,
                tooltip = Tr("map.zones.tooltip"),
            };
            _zonesToggle.AddToClassList("cst-graph-action-toggle");
            _zonesToggle.RegisterValueChangedCallback(evt => SetShowZones(evt.newValue));
            _mapActions.Add(_zonesToggle);

            Toggle unusedToggle = new()
            {
                text = Tr("map.highlight_unused"),
                value = highlightUnused,
                tooltip = Tr("map.highlight_unused.tooltip"),
            };
            unusedToggle.AddToClassList("cst-graph-action-toggle");
            unusedToggle.RegisterValueChangedCallback(evt =>
            {
                highlightUnused = evt.newValue;
                Refresh();
            });
            _mapActions.Add(unusedToggle);

            Button expand = new(ExpandOneLevel) { text = Tr("map.expand_level"), tooltip = Tr("map.expand_level.tooltip") };
            expand.AddToClassList("cst-graph-action");
            _mapActions.Add(expand);
            Button collapse = new(CollapseAll) { text = Tr("map.collapse_all"), tooltip = Tr("map.collapse_all.tooltip") };
            collapse.AddToClassList("cst-graph-action");
            _mapActions.Add(collapse);
            return _mapActions;
        }

        /// <summary>Frame button (both views), next to the map buttons: corner brackets around a dot.</summary>
        private VisualElement CreateFrameButton()
        {
            VisualElement group = new();
            group.AddToClassList("cst-graph-actions-group");
            Button frame = new(() => _graphView.Frame()) { tooltip = Tr("map.frame.tooltip") };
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
                painter.strokeColor = ConstellationPalette.ForMap(new Color(0.88f, 0.9f, 0.96f, 0.95f));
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
                _depthMenu.menu.AppendAction(Tr("map.depth", value), _ => { graphDepth = value; Refresh(); },
                    _ => graphDepth == value ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            _constellationControls.Add(_depthMenu);

            _directionMenu = new ToolbarMenu();
            AddDirection(Tr("map.direction.both"), NeighborhoodDirection.Both);
            AddDirection(Tr("map.direction.dependencies_only"), NeighborhoodDirection.Dependencies);
            AddDirection(Tr("map.direction.dependents_only"), NeighborhoodDirection.Dependents);
            _constellationControls.Add(_directionMenu);

            Toggle buildToggle = new(Tr("map.in_build"))
            {
                value = showBuildStatus,
                tooltip = Tr("map.in_build.tooltip"),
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
            _groupingMenu.menu.AppendAction(Tr("map.group_by.folders"), _ => SetMapGrouping(MapGrouping.Folders),
                _ => mapGrouping == MapGrouping.Folders ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _groupingMenu.menu.AppendAction(Tr("map.group_by.assemblies"), _ => SetMapGrouping(MapGrouping.Assemblies),
                _ => mapGrouping == MapGrouping.Assemblies ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _groupingMenu.menu.AppendAction(Tr("map.group_by.namespaces"), _ => SetMapGrouping(MapGrouping.Namespaces),
                _ => mapGrouping == MapGrouping.Namespaces ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            _mapControls.Add(_groupingMenu);
            _assemblyReferencesToggle = new ToolbarToggle
            {
                text = Tr("map.unused_references"),
                tooltip = Tr("map.unused_references.tooltip"),
                value = showAssemblyReferences,
            };
            _assemblyReferencesToggle.RegisterValueChangedCallback(evt =>
            {
                showAssemblyReferences = evt.newValue;
                Refresh();
            });
            _mapControls.Add(_assemblyReferencesToggle);


            ToolbarMenu linksMenu = _linksMenu = new() { text = Tr("map.links") };
            linksMenu.menu.AppendAction(Tr("menu.select_all"), _ => { visibleLinks = LinkGroup.All; Refresh(); },
                _ => (visibleLinks & LinkGroup.All) == LinkGroup.All ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            linksMenu.menu.AppendAction(Tr("menu.deselect_all"), _ => { visibleLinks = LinkGroup.None; Refresh(); },
                _ => (visibleLinks & LinkGroup.All) == LinkGroup.None ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            linksMenu.menu.AppendSeparator();
            foreach (LinkGroup group in new[] { LinkGroup.AssetReferences, LinkGroup.Scripts, LinkGroup.Prefabs, LinkGroup.Code, LinkGroup.Soft,
                         LinkGroup.Singletons, LinkGroup.StaticAccesses, LinkGroup.ComponentLookups, LinkGroup.TypeUses, LinkGroup.Declarations })
            {
                linksMenu.menu.AppendAction(ConstellationPalette.GetLabel(group), _ => { visibleLinks ^= group; Refresh(); },
                    _ => (visibleLinks & group) != 0 ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            toolbar.Add(linksMenu);

            ToolbarMenu kindsMenu = _kindsMenu = new() { text = Tr("map.types") };
            int allKinds = 0;
            foreach (NodeKind kind in System.Enum.GetValues(typeof(NodeKind)))
                allKinds |= 1 << (int)kind;
            kindsMenu.menu.AppendAction(Tr("menu.select_all"), _ => { hiddenKinds = 0; Refresh(); },
                _ => (hiddenKinds & allKinds) == 0 ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            kindsMenu.menu.AppendAction(Tr("menu.deselect_all"), _ => { hiddenKinds = allKinds; Refresh(); },
                _ => (hiddenKinds & allKinds) == allKinds ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            kindsMenu.menu.AppendSeparator();
            foreach (NodeKind kind in System.Enum.GetValues(typeof(NodeKind)))
            {
                int bit = 1 << (int)kind;
                kindsMenu.menu.AppendAction(TrEnum(kind), _ => { hiddenKinds ^= bit; Refresh(); },
                    _ => (hiddenKinds & bit) == 0 ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            toolbar.Add(kindsMenu);

            ToolbarSearchField searchField = new() { value = graphSearch, tooltip = Tr("map.search.tooltip") };
            searchField.AddToClassList("cst-graph-search");
            searchField.RegisterValueChangedCallback(evt =>
            {
                graphSearch = evt.newValue;
                _graphView.SetSearch(graphSearch);
            });
            searchField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is not (KeyCode.Return or KeyCode.KeypadEnter))
                    return;
                _graphView.ShowNextMatch();
                evt.StopPropagation(); // the field keeps the focus: Enter again goes on
            }, TrickleDown.TrickleDown);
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
            : ConstellationLayouts.ProjectMapKey) + (string.IsNullOrEmpty(mapOnly) ? string.Empty : ":only:" + mapOnly) + LayoutSuffix;

        /// <summary>Layouts saved without it come from the physics of former versions: their items overlap here.</summary>
        private const string LayoutSuffix = ":static";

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
                        node => node.IsProjectElement && (hidden & (1 << (int)node.Kind)) == 0,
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
            cutLinks.Clear();
            mapOnly = path;
            string itemId = ProjectMap.FolderPrefix + path;
            if (path.Length > 0 && !ExpandedItems.Contains(itemId))
                ExpandedItems = new List<string>(ExpandedItems) { itemId };
            Refresh();
        }

        private void AppendShowOnly(DropdownMenu menu, ProjectMap.Folder folder)
        {
            if (folder != null && folder.Path != mapOnly)
                menu.AppendAction(Tr("menu.show_only", MapModelBuilder.TranslateName(folder.Name)), _ => ShowOnly(folder.Path));
            if (!string.IsNullOrEmpty(mapOnly))
                menu.AppendAction(Tr("menu.show_whole_map"), _ => ShowOnly(string.Empty));
        }

        /// <summary>Shows the links between two folders, with those to cut in red.</summary>
        internal static void OpenCuts(IEnumerable<Edge> toCut)
        {
            ConstellationWindow window = Open();
            window.cutLinks = toCut.Select(e => e.SourceId + "\n" + e.TargetId).ToList();
            window.SetView(View.Map);
        }

        /// <summary>The links to cut that still exist.</summary>
        private List<Edge> GetCuts(DependencyGraph graph)
        {
            HashSet<string> keys = new(cutLinks);
            return keys.Count == 0 ? new List<Edge>()
                : keys.Select(k => k.Substring(0, k.IndexOf('\n'))).Distinct().SelectMany(graph.GetOutgoing)
                    .Where(e => keys.Contains(e.SourceId + "\n" + e.TargetId)).ToList();
        }

        private static string ShortFolder(DependencyGraph graph, string id) =>
            graph.TryGetNode(id, out Node node) ? NodePaths.GetFileName(ArchitectureScore.GetFolder(node)) : id;

        /// <summary>What <see cref="cutLinks"/> are about is always shown by folder, whatever the grouping of the map.</summary>
        private MapGrouping ShownGrouping => cutLinks.Count > 0 ? MapGrouping.Folders : mapGrouping;

        private void ShowCutMap(DependencyGraph graph)
        {
            List<Edge> cuts = GetCuts(graph);
            HashSet<Edge> context = FolderKnot.GetContext(graph, cuts, new HashSet<string>(ConstellationRules.GetEntryPoints()));
            context.UnionWith(cuts);
            HashSet<string> ends = new(context.SelectMany(e => new[] { e.SourceId, e.TargetId }));
            string common = ArchitectureScore.GetCommonFolder(graph.Nodes.Where(n => ends.Contains(n.Id)));
            ProjectMap map = new(graph, n => ends.Contains(n.Id), only: common);

            graph.TryGetNode(cuts[0].SourceId, out Node from);
            graph.TryGetNode(cuts[0].TargetId, out Node to);
            string key = $"{ConstellationLayouts.ProjectMapKey}:cuts:{ArchitectureScore.GetFolder(from)}>{ArchitectureScore.GetFolder(to)}{LayoutSuffix}";
            bool sameMap = _shownLayoutKey == key && !_resetLayoutRequested;
            SaveShownLayout();
            IReadOnlyDictionary<string, SavedPosition> previous = GetPreviousLayout(key, sameMap);
            (MapModel model, MapLayout layout) = MapModelBuilder.FromProjectMap(map, map.GetAllExpanded(), context.Contains, previous,
                highlightUnused: false, GetScriptAssemblies().GetAssembly, zones: true, nodeStyle: ConstellationSettings.NodeStyle);
            HashSet<(string, string)> pairs = new(cuts.Select(e => (e.SourceId, e.TargetId)));
            foreach (MapLink link in model.Links.Where(l => pairs.Contains((l.From, l.To))))
            {
                link.IsCut = true;
                link.Info += "\n" + Tr("info.to_cut");
            }
            model.ShowsCuts = true;
            _restyleRequested = false;
            model.VisibleKinds = ConstellationPalette.GetKinds(LinkGroup.All);
            _graphView.SetModel(model, layout, keepCamera: sameMap && !model.Rearranged);
            _shownLayoutKey = key;
            _resetLayoutRequested = false;
            ShowGraph(true);
        }

        private void ShowProjectMap(DependencyGraph graph)
        {
            ProjectMap map = GetProjectMap(graph);
            // Same map already shown (expand, collapse, filter, update): keep the camera and the positions.
            // Otherwise start from the saved layout, if any.
            string layoutKey = MapLayoutKey;
            bool sameMap = _shownLayoutKey == layoutKey && !_resetLayoutRequested;
            SaveShownLayout();
            IReadOnlyDictionary<string, SavedPosition> previous = GetPreviousLayout(layoutKey, sameMap);
            ScriptAssemblies assemblies = GetScriptAssemblies();
            bool byAssembly = mapGrouping == MapGrouping.Assemblies;
            (MapModel model, MapLayout layout) = MapModelBuilder.FromProjectMap(map, new HashSet<string>(ExpandedItems),
                edge => (ConstellationPalette.GetGroups(edge.Kinds) & visibleLinks) != 0, previous, highlightUnused,
                assemblies.GetAssembly, mapGrouping, byAssembly && showAssemblyReferences ? assemblies.References : null,
                zones: showZones, nodeStyle: ConstellationSettings.NodeStyle, assemblyFolders: assemblies.DefinitionFolders,
                violations: CheckRules(graph).Violations);
            _restyleRequested = false;
            model.VisibleKinds = ConstellationPalette.GetKinds(visibleLinks); // strands only for the kinds shown
            _arrangeRequested = false;
            _graphView.SetModel(model, layout, keepCamera: sameMap && !model.Rearranged, animate: sameMap);
            _shownLayoutKey = layoutKey;
            _resetLayoutRequested = false;
            ShowGraph(true);
        }

        private void SetExpanded(List<string> expanded)
        {
            ExpandedItems = expanded;
            Refresh();
        }

        private void Expand(string itemId)
        {
            if (ExpandedItems.Contains(itemId))
                return;
            HashSet<string> before = new(_graphView.Model?.Items.Select(i => i.Id) ?? Enumerable.Empty<string>());
            SetExpanded(new List<string>(ExpandedItems) { itemId });
            _graphView.Reveal(_graphView.Model?.Items.Select(i => i.Id).Where(id => !before.Contains(id)).ToHashSet() ?? before);
        }

        /// <summary>Also the time to tidy up a map that spread out as folders were opened, unless the user arranged it.</summary>
        private void CollapseAll()
        {
            _arrangeRequested = !_graphView.GetLayout().Values.Any(p => p.Pinned);
            SetExpanded(new List<string>());
            _graphView.Frame();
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
            _graphView.Frame();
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

        /// <summary>
        /// Actions on the items selected together: the path between two of them. From the item under the mouse when it is
        /// one of them, or else from the first. False when the menu is not about the selection.
        /// </summary>
        private bool AppendSelection(MapItem item, DropdownMenu menu)
        {
            const int MaxPaths = 30;
            List<MapItem> selected = _graphView.Selection;
            if (selected.Count < 2 || (item != null && !selected.Contains(item)))
                return false;
            menu.AppendAction(Tr("map.selected", selected.Count), null, DropdownMenuAction.Status.Disabled);
            List<Node> nodes = selected.Where(i => i.Node != null).Select(i => i.Node).ToList(); // a cluster has no path
            Node from = item != null ? item.Node : nodes.FirstOrDefault();
            List<Node> others = nodes.Where(n => n != from).ToList();
            if (from == null || others.Count == 0)
                menu.AppendAction(Tr("menu.path_between"), null, DropdownMenuAction.Status.Disabled);
            else if (others.Count == 1)
                menu.AppendAction(Tr("menu.path_between_two", from.Name, others[0].Name), _ => ConstellationListWindow.OpenPath(from.Id, others[0].Id));
            else
            {
                foreach (Node other in others.Take(MaxPaths))
                    menu.AppendAction(Tr("menu.path_from", from.Name) + "/" + other.Name, _ => ConstellationListWindow.OpenPath(from.Id, other.Id));
                if (others.Count > MaxPaths)
                    menu.AppendAction(Tr("menu.path_from", from.Name) + "/" + Tr("count.more", others.Count - MaxPaths), null, DropdownMenuAction.Status.Disabled);
            }
            menu.AppendSeparator();
            return true;
        }

        private void FillMapContextMenu(MapItem item, DropdownMenu menu)
        {
            if (AppendSelection(item, menu) && item != null)
                return; // the rest is about one element

            bool inConstellation = view == View.Constellation;
            if (item?.Node != null)
            {
                AppendViews(menu, item.Node, Tr("menu.show_links"), inConstellation ? Tr("menu.center_here") : Tr("menu.show_constellation"));
                AppendShowCycles(menu, item.Node);
                menu.AppendSeparator();
                AppendCollapseParent();
                menu.AppendSeparator();
                AppendEntryPoint(menu, item.Node);
                return;
            }
            if (item != null && !inConstellation)
            {
                menu.AppendAction(Tr("menu.expand"), _ => Expand(item.Id));
                AppendCollapseParent();
                if (item.Tag is ProjectMap.Item mapItem)
                {
                    menu.AppendSeparator();
                    AppendShowOnly(menu, mapItem.Folder);
                    AppendDiagnose(menu, mapItem.Folder);
                    menu.AppendSeparator();
                    AppendPingFolder(menu, mapItem.Folder);
                }
                return;
            }

            if (!inConstellation && cutLinks.Count == 0)
            {
                menu.AppendAction(Tr("map.expand_level"), _ => ExpandOneLevel());
                menu.AppendAction(Tr("map.collapse_all"), _ => CollapseAll());
                menu.AppendSeparator();
                AppendShowOnly(menu, null);
                menu.AppendSeparator();
            }
            menu.AppendAction(Tr("menu.frame"), _ => _graphView.Frame());
            menu.AppendAction(Tr("menu.reset_layout"), _ => ResetLayout());

            void AppendCollapseParent()
            {
                ProjectMap.Folder parent = inConstellation ? null : (item.Tag as ProjectMap.Item)?.Parent;
                if (parent != null && parent.Parent != null && cutLinks.Count == 0)
                    menu.AppendAction(Tr("menu.collapse", MapModelBuilder.TranslateName(parent.Name)), _ => Collapse(parent));
            }
        }

        private void SetShowZones(bool show)
        {
            if (show == showZones)
                return;
            showZones = show;
            _arrangeRequested = show;
            Refresh();
        }

        /// <summary>Double click in a zone: closes its group.</summary>
        private void OnMapZoneDoubleClicked(MapZone zone)
        {
            if (zone.Tag is ProjectMap.Folder folder && cutLinks.Count == 0)
                Collapse(folder);
        }

        private void FillZoneContextMenu(MapZone zone, DropdownMenu menu)
        {
            AppendSelection(null, menu);
            if (!(zone.Tag is ProjectMap.Folder folder))
                return;
            if (cutLinks.Count > 0)
            {
                AppendPingFolder(menu, folder);
                return;
            }
            menu.AppendAction(Tr("menu.collapse", zone.Label), _ => Collapse(folder));
            menu.AppendSeparator();
            AppendShowOnly(menu, folder);
            AppendDiagnose(menu, folder);
            menu.AppendSeparator();
            AppendPingFolder(menu, folder);
            menu.AppendSeparator();
            menu.AppendAction(Tr("menu.frame"), _ => _graphView.Frame());
            menu.AppendAction(Tr("menu.hide_zones"), _ => SetShowZones(false));
        }

        /// <summary>"Ping folder" or "Ping assembly definition"; namespaces have nothing to ping.</summary>
        /// <summary>"Diagnose Scripts", for what the diagnostics can be about.</summary>
        private void AppendDiagnose(DropdownMenu menu, ProjectMap.Folder folder)
        {
            if (ConstellationIndex.Graph == null)
                return;
            (List<string> folders, List<string> assemblies, List<string> namespaces) =
                ArchitectureRules.GetNames(ConstellationIndex.Graph, GetScriptAssemblies().GetAssembly, ownOnly: true);
            (ProjectPart part, string name, List<string> known) = mapGrouping switch
            {
                MapGrouping.Assemblies => (ProjectPart.Assembly, folder.Path, assemblies),
                MapGrouping.Namespaces => (ProjectPart.Namespace, CodeNamespaces.FromGroupPath(folder.Path), namespaces),
                _ => (ProjectPart.Folder, folder.Path, folders),
            };
            if (known.Contains(name))
                menu.AppendAction(Tr("menu.diagnose", MapModelBuilder.TranslateName(folder.Name)), _ => ConstellationListWindow.OpenDiagnosticsOf(part, name));
        }

        private void AppendPingFolder(DropdownMenu menu, ProjectMap.Folder folder)
        {
            if (ShownGrouping == MapGrouping.Namespaces)
                return;
            bool isAssembly = ShownGrouping == MapGrouping.Assemblies && folder.Parent?.Parent == null;
            menu.AppendAction(isAssembly ? Tr("menu.ping_assembly") : Tr("menu.ping_folder"), _ => PingFolder(folder));
        }

        private void PingFolder(ProjectMap.Folder folder)
        {
            if (folder == null || ShownGrouping == MapGrouping.Namespaces)
                return;
            string path = folder.Path;
            if (ShownGrouping == MapGrouping.Assemblies)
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
    }
}
