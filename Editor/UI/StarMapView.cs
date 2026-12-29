using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Navigable star map of a <see cref="MapModel"/>: assets are stars, clusters are nebulas with a ring
    /// showing their composition, links are thin lines with an arrow toward the dependency (thicker when
    /// aggregated). Wheel to zoom, middle button or Alt + drag to pan, drag the background to select
    /// several items, drag an item (or the selection) to move and pin it, click, double-click, right-click for a menu,
    /// F to frame. Drawn with Painter2D.
    /// </summary>
    public sealed class StarMapView : VisualElement
    {
        private const float MinZoom = 0.05f;
        private const float MaxZoom = 4f;
        private const int BackgroundStars = 140;

        /// <summary>How far the pointer may move between press and release for a click.</summary>
        private const float ClickReach = 3f;

        private readonly VisualElement _labelLayer;
        private readonly VisualElement _infoBox;
        private readonly Label _infoLabel;

        /// <summary>Details of the hovered asset or code type; the plain label says the rest (links, zones, the view).</summary>
        private readonly NodeCardView _card;

        /// <summary>Mouse and keyboard controls, bottom right, shown while the "?" button is on.</summary>
        private readonly VisualElement _controls;

        private readonly Button _helpButton;
        private bool _controlsShown;
        private readonly VisualElement _legend;
        private readonly Dictionary<string, Label> _labels = new(StringComparer.Ordinal);
        private readonly Dictionary<string, MapItem> _items = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _neighbors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Label> _zoneLabels = new(StringComparer.Ordinal);

        /// <summary>Screen rectangle of each zone's name: a tab on the top edge of its outline (see <see cref="ZoneOutline.PlaceTab"/>).</summary>
        private readonly Dictionary<string, Rect> _zoneLabelRects = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(float x, float y)>> _zoneOutlines = new(StringComparer.Ordinal);
        private string _hoveredZoneId;
        private MapLink _hoveredLink;

        // Constellation: the paths from the hovered item back to the center.
        private readonly HashSet<string> _pathNodes = new(StringComparer.Ordinal);
        private readonly HashSet<MapLink> _pathLinks = new();

        /// <summary>"+12" next to the items that have links the view does not show.</summary>
        private readonly Dictionary<string, Label> _badges = new(StringComparer.Ordinal);

        /// <summary>Letter of the kind of a code type drawn as a box (C, I, S, R, E, D).</summary>
        private readonly Dictionary<string, Label> _kindLetters = new(StringComparer.Ordinal);

        private MapModel _model;
        private MapLayout _layout;
        private float _zoom = 1f;
        private Vector2 _pan;
        private string _hoveredId;
        private string _draggedId;
        private bool _dragMoved;
        private Dictionary<string, SavedPosition> _beforeDrag;
        private bool _panning;
        private Vector2 _lastPointer;

        /// <summary>A selection rectangle is being drawn from <see cref="_pressPosition"/> to <see cref="_lastPointer"/>.</summary>
        private bool _selecting;

        /// <summary>Where the pointer went down: a release close by is a click, not a drag.</summary>
        private Vector2 _pressPosition;
        private readonly HashSet<string> _selected = new(StringComparer.Ordinal);

        /// <summary>What was selected before the rectangle, kept with Shift or Ctrl/Cmd.</summary>
        private readonly List<string> _selectedBefore = new();
        private bool _frameWhenSized;

        // Transition to a new model: items slide from where they were shown (or from their cluster) to their place.
        // Only what is drawn moves: the layout already holds the final positions.
        private const float MoveSeconds = 0.35f;
        private readonly IVisualElementScheduledItem _mover;
        private IReadOnlyDictionary<string, Vector2> _moveStarts; // null when nothing moves
        private double _moveBegan; // at the first frame: building a large map must not eat up the movement
        private float _moveProgress;
        private (float zoom, Vector2 pan) _moveFrom, _moveTo;

        /// <summary>Items (by id) and zones that were not on the previous map: they fade in on their way.</summary>
        private readonly HashSet<object> _appearing = new();

        /// <summary>Items that are no longer on the map: they fade out on their way to the cluster that takes them.</summary>
        private readonly List<(MapItem item, MapLayout.Body body, Vector2 from, Vector2 to)> _leaving = new();

        // Transition to a new highlight: opacities go from what was drawn to what should be.
        private const float FadeSeconds = 0.15f;
        private readonly IVisualElementScheduledItem _fader;
        private double _fadeBegan;
        private float _fadeProgress = 1f;
        private Dictionary<object, Vector2> _fadeFrom = new(), _drawnOpacities = new();

        private string _search = string.Empty;
        private string _matchId; // the last one shown by ShowNextMatch

        public StarMapView()
        {
            AddToClassList("cst-graph");
            focusable = true;
            style.flexGrow = 1;
            style.overflow = Overflow.Hidden;
            EnableInClassList("cst-graph--light", ConstellationPalette.IsLight);
            style.backgroundColor = ConstellationPalette.Background;
            generateVisualContent += Draw;
            _mover = schedule.Execute(StepMove).Every(16);
            _mover.Pause();
            _fader = schedule.Execute(StepFade).Every(16);
            _fader.Pause();

            _labelLayer = new VisualElement { pickingMode = PickingMode.Ignore };
            _labelLayer.AddToClassList("cst-graph-labels");
            Add(_labelLayer);

            _infoBox = new VisualElement { pickingMode = PickingMode.Ignore };
            _infoBox.AddToClassList("cst-graph-info");
            // Rich text off: names like List<T> are shown as written.
            _infoLabel = new Label { pickingMode = PickingMode.Ignore, enableRichText = false };
            _infoLabel.AddToClassList("cst-graph-info-text");
            _card = new NodeCardView();
            _infoBox.Add(_infoLabel);
            _infoBox.Add(_card);
            Add(_infoBox);

            // Bottom bar: the legend on the left; on the right, the "?" button and, above it while it is on, the controls.
            VisualElement bottom = new() { pickingMode = PickingMode.Ignore };
            bottom.AddToClassList("cst-graph-bottom");
            _legend = new VisualElement { pickingMode = PickingMode.Ignore };
            _legend.AddToClassList("cst-graph-legend");
            bottom.Add(_legend);
            VisualElement help = new() { pickingMode = PickingMode.Ignore };
            help.AddToClassList("cst-graph-help");
            _controls = new VisualElement { pickingMode = PickingMode.Ignore };
            _controls.AddToClassList("cst-graph-controls");
            help.Add(_controls);
            VisualElement helpGroup = new();
            helpGroup.AddToClassList("cst-graph-actions-group");
            _helpButton = new Button(() => SetControlsShown(!_controlsShown)) { text = "?", tooltip = Tr("help.show") };
            _helpButton.AddToClassList("cst-graph-action");
            _helpButton.AddToClassList("cst-graph-action--icon");
            _helpButton.AddToClassList("cst-graph-help-button");
            helpGroup.Add(_helpButton);
            KeepPointer(helpGroup);
            help.Add(helpGroup);
            bottom.Add(help);
            Add(bottom);

            // Buttons over the map, top right.
            Actions = new VisualElement();
            Actions.AddToClassList("cst-graph-actions");
            KeepPointer(Actions);
            Add(Actions);

            RegisterCallback<PointerDownEvent>(OnPointerDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerLeaveEvent>(_ =>
            {
                if (_highlightTrigger == HighlightTrigger.Hover)
                    SetHovered(null, null, null);
            });
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            RegisterCallback<GeometryChangedEvent>(_ =>
            {
                EnableInClassList("cst-graph--narrow", contentRect.width < 760f);
                if (_frameWhenSized && contentRect.width > 1f && contentRect.height > 1f)
                {
                    _frameWhenSized = false;
                    (_zoom, _pan) = GetFrame();
                }
                Redraw();
            });
            this.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                string hit = HitTest(evt.localMousePosition);
                MapZone zone = hit == null ? HitTestZone(evt.localMousePosition) : null;
                if (zone != null && ZoneContextMenuRequested != null)
                    ZoneContextMenuRequested(zone, evt.menu);
                else
                    ContextMenuRequested?.Invoke(hit != null ? _items[hit] : null, evt.menu);
            }));
        }

        private HighlightTrigger _highlightTrigger = HighlightTrigger.Click;

        /// <summary>What brings out an item's links: hovering it, or right-clicking it (it then stays highlighted).</summary>
        public HighlightTrigger HighlightTrigger
        {
            get => _highlightTrigger;
            set
            {
                if (_highlightTrigger == value)
                    return;
                _highlightTrigger = value;
                SetHovered(null, null, null);
                BuildControls();
            }
        }

        /// <summary>
        /// Click mode: a click on an item, a link or a zone highlights it (again: clears it); on the background,
        /// clears the highlight.
        /// </summary>
        private void SelectByClick(Vector2 position, string hit)
        {
            MapLink link = hit == null ? HitTestLink(position) : null;
            string zoneId = hit == null && link == null ? HitTestZone(position)?.Id : null;
            bool same = hit == _hoveredId && link == _hoveredLink && zoneId == _hoveredZoneId;
            if (same || (hit == null && link == null && zoneId == null))
                SetHovered(null, null, null);
            else
                SetHovered(hit, zoneId, link);
        }

        public event Action<MapItem> ItemClicked;
        public event Action<MapItem> ItemDoubleClicked;

        /// <summary>Right click: the item under the mouse (null on the background) and the menu to fill.</summary>
        public event Action<MapItem, DropdownMenu> ContextMenuRequested;

        /// <summary>The user dragged items; with the layout before that.</summary>
        public event Action<Dictionary<string, SavedPosition>> ItemsMoved;

        /// <summary>Double click in a zone, away from any item.</summary>
        public event Action<MapZone> ZoneDoubleClicked;

        /// <summary>Right click in a zone, away from any item.</summary>
        public event Action<MapZone, DropdownMenu> ZoneContextMenuRequested;

        public MapModel Model => _model;

        /// <summary>Items selected together, with a rectangle or Shift + click.</summary>
        public List<MapItem> Selection => _selected.Select(id => _items[id]).ToList();

        /// <summary>Container at the top right of the map, for the owner's buttons (drawn over the map, kept clickable).</summary>
        public VisualElement Actions { get; }

        /// <summary>
        /// Shows a model. The layout must contain one body per item. With <paramref name="keepCamera"/>,
        /// the zoom and pan are kept (e.g. when a cluster is expanded); otherwise the view is framed.
        /// With <paramref name="animate"/>, items slide from the map shown until now; those it did not have fade in.
        /// </summary>
        public void SetModel(MapModel value, MapLayout layout, bool keepCamera = false, bool animate = false)
        {
            MapModel previous = _model;
            MapLayout previousLayout = _layout;
            Dictionary<string, Vector2> shown = animate && ConstellationSettings.AnimateMaps && _layout != null ? _layout.Bodies.ToDictionary(b => b.Id, GetShownPosition, StringComparer.Ordinal) : null;
            (float, Vector2) camera = (_zoom, _pan);
            if (_moveStarts != null)
                (_zoom, _pan) = _moveTo;
            _moveStarts = null;
            _appearing.Clear();
            _leaving.Clear();
            _mover.Pause();

            _model = value;
            _layout = value != null ? layout : null;
            _items.Clear();
            _neighbors.Clear();
            _labelLayer.Clear();
            _labels.Clear();
            _zoneLabels.Clear();
            _zoneLabelRects.Clear();
            _zoneOutlines.Clear();
            _pathNodes.Clear();
            _pathLinks.Clear();
            _badges.Clear();
            _kindLetters.Clear();
            _card.Hide(); // ids may stay while what they show changes
            _hoveredId = _draggedId = _hoveredZoneId = null;
            _hoveredLink = null;
            _selecting = false;

            if (_model != null)
            {
                foreach (MapZone zone in _model.Zones)
                {
                    Label zoneLabel = new(zone.Label) { pickingMode = PickingMode.Ignore };
                    zoneLabel.AddToClassList("cst-graph-zone-label");
                    zoneLabel.style.backgroundColor = new Color(zone.Color.r, zone.Color.g, zone.Color.b, 0.85f);
                    zoneLabel.style.color = ConstellationPalette.Background;
                    if (zone.Assembly != null)
                    {
                        // An assembly folder: its assembly at the start of its tab.
                        zoneLabel.Add(CreateAssemblyBadge(zone.AssemblyBadge, zone.Assembly, zoneLabel));
                    }
                    _labelLayer.Add(zoneLabel);
                    _zoneLabels[zone.Id] = zoneLabel;
                }
                foreach (MapItem item in _model.Items)
                {
                    _items[item.Id] = item;
                    _neighbors[item.Id] = new HashSet<string>(StringComparer.Ordinal);
                    Label label = new(item.Label) { pickingMode = PickingMode.Ignore };
                    label.AddToClassList("cst-graph-label");
                    label.EnableInClassList("cst-graph-label--cluster", item.IsCluster);
                    label.EnableInClassList("cst-graph-label--center", item.IsCenter);
                    label.EnableInClassList("cst-graph-label--boxed", IsBoxed(item));
                    label.style.color = IsBoxed(item) ? Color.Lerp(item.Color, ConstellationPalette.Ink, 0.55f) : item.Color;
                    if (item.Assembly != null)
                    {
                        // A collapsed assembly folder: the same badge as on the tab of its zone.
                        label.Add(CreateAssemblyBadge(item.AssemblyBadge, item.Assembly, label));
                    }
                    _labelLayer.Add(label);
                    _labels[item.Id] = label;
                    if (IsBoxed(item) && item.Node?.IsCodeType == true)
                    {
                        Label letter = new(CodeTypeGlyph.GetLetter(item.Node.CodeType)) { pickingMode = PickingMode.Ignore };
                        letter.AddToClassList("cst-graph-kind-letter");
                        letter.EnableInClassList("cst-graph-kind-letter--abstract", (item.Node.CodeTraits & CodeTypeTraits.Abstract) != 0);
                        letter.style.color = Color.Lerp(item.Color, ConstellationPalette.Ink, 0.75f);
                        _labelLayer.Add(letter);
                        _kindLetters[item.Id] = letter;
                    }
                    if (item.HiddenLinks > 0)
                    {
                        Label badge = new("+" + item.HiddenLinks) { pickingMode = PickingMode.Ignore };
                        badge.AddToClassList("cst-graph-badge");
                        _labelLayer.Add(badge);
                        _badges[item.Id] = badge;
                    }
                }
                foreach (MapLink link in _model.Links)
                {
                    if (_neighbors.ContainsKey(link.From) && _neighbors.ContainsKey(link.To))
                    {
                        _neighbors[link.From].Add(link.To);
                        _neighbors[link.To].Add(link.From);
                    }
                }

                if (!keepCamera)
                    _selected.Clear();
                if (!keepCamera)
                {
                    _frameWhenSized = contentRect.width < 1f || float.IsNaN(contentRect.width);
                    (_zoom, _pan) = GetFrame();
                }
            }

            _selected.RemoveWhere(id => !_items.ContainsKey(id));
            BuildLegend();
            BuildControls();
            UpdateInfo();
            if (shown != null && _model != null && !_frameWhenSized)
            {
                _appearing.UnionWith(_items.Keys.Where(id => !shown.ContainsKey(id)));
                _appearing.UnionWith(_model.Zones.Where(z => previous.Zones.All(p => p.Id != z.Id)));
                // The same movement backwards: where the old items would come from if the new map were replaced by the old one.
                Dictionary<string, Vector2> places = _layout.Bodies.ToDictionary(b => b.Id, b => new Vector2(b.X, b.Y), StringComparer.Ordinal);
                Dictionary<string, Vector2> ends = MapModelBuilder.GetStartPositions(_model, places, previous);
                foreach (MapItem item in previous.Items.Where(i => !_items.ContainsKey(i.Id)))
                    _leaving.Add((item, previousLayout.Get(item.Id), shown[item.Id], ends.TryGetValue(item.Id, out Vector2 end) ? end : shown[item.Id]));
                StartMove(MapModelBuilder.GetStartPositions(previous, shown, _model), camera);
            }
            Redraw();
        }

        private void StartMove(Dictionary<string, Vector2> starts, (float zoom, Vector2 pan) camera)
        {
            _moveTo = (_zoom, _pan);
            if (camera == _moveTo && _appearing.Count == 0 && _leaving.Count == 0 && _layout.Bodies.All(b => !starts.TryGetValue(b.Id, out Vector2 start) || start == new Vector2(b.X, b.Y)))
                return;
            _moveStarts = starts;
            _moveFrom = camera;
            _moveBegan = -1;
            _moveProgress = 0f;
            (_zoom, _pan) = camera;
            _mover.Resume();
        }

        private void StepMove()
        {
            double now = EditorApplication.timeSinceStartup;
            if (_moveBegan < 0)
                _moveBegan = now;
            float time = (float)(now - _moveBegan) / MoveSeconds;
            if (_moveStarts == null || time >= 1f)
            {
                EndMove();
                return;
            }
            _moveProgress = Mathf.SmoothStep(0f, 1f, time);
            _zoom = Mathf.Lerp(_moveFrom.zoom, _moveTo.zoom, _moveProgress);
            _pan = Vector2.Lerp(_moveFrom.pan, _moveTo.pan, _moveProgress);
            Redraw();
        }

        /// <summary>Everything at its place at once: the end of the movement, or the user acts on the map.</summary>
        private void EndMove()
        {
            _mover.Pause();
            if (_moveStarts == null)
                return;
            _moveStarts = null;
            _appearing.Clear();
            _leaving.Clear();
            (_zoom, _pan) = _moveTo;
            Redraw();
        }

        /// <summary>The view slides to another place; items on their way go on to theirs.</summary>
        private void Glide((float zoom, Vector2 pan) camera)
        {
            if (_moveStarts != null && _moveProgress == 0f)
            {
                _moveTo = camera; // the map has just changed: one movement for both
                return;
            }
            Dictionary<string, Vector2> starts = new(StringComparer.Ordinal);
            if (_moveStarts != null)
                starts = _layout.Bodies.ToDictionary(b => b.Id, GetShownPosition, StringComparer.Ordinal);
            (float, Vector2) from = (_zoom, _pan);
            EndMove();
            (_zoom, _pan) = camera;
            if (ConstellationSettings.AnimateMaps)
                StartMove(starts, from);
            Redraw();
        }

        private void StepFade()
        {
            _fadeProgress = Mathf.Clamp01((float)(EditorApplication.timeSinceStartup - _fadeBegan) / FadeSeconds);
            if (_fadeProgress >= 1f)
                _fader.Pause();
            MarkDirtyRepaint();
        }

        /// <summary>Opacities to draw something with, on the way from those it had before the highlight changed.</summary>
        private Vector2 Fade(object key, float first, float second = 0f)
        {
            Vector2 target = new(first, second);
            Vector2 drawn = _fadeProgress < 1f && _fadeFrom.TryGetValue(key, out Vector2 from) ? Vector2.Lerp(from, target, _fadeProgress) : target;
            _drawnOpacities[key] = drawn;
            return drawn * GetPresence(key);
        }

        /// <summary>1, less for what is still fading in.</summary>
        private float GetPresence(object key) => _moveStarts != null && _appearing.Contains(key) ? _moveProgress : 1f;

        /// <summary>Current positions and pins, to save the layout or keep items in place when the model changes.</summary>
        public Dictionary<string, SavedPosition> GetLayout() =>
            _layout?.Snapshot() ?? new Dictionary<string, SavedPosition>(StringComparer.Ordinal);

        /// <summary>Highlights the items that match <paramref name="text"/> (clusters: that contain a match).</summary>
        public void SetSearch(string text)
        {
            _search = text?.Trim() ?? string.Empty;
            Redraw();
        }

        /// <summary>Goes to the next item that matches the search, from top to bottom, and highlights it.</summary>
        public void ShowNextMatch()
        {
            if (_layout == null)
                return;
            List<MapLayout.Body> matches = _layout.Bodies.Where(b => MatchesSearch(_items[b.Id])).OrderBy(b => b.Y).ThenBy(b => b.X).ToList();
            if (matches.Count == 0)
                return;
            MapLayout.Body next = matches[(matches.FindIndex(b => b.Id == _matchId) + 1) % matches.Count];
            _matchId = next.Id;
            SetHovered(next.Id, null, null);
            float zoom = Mathf.Max(_moveStarts != null ? _moveTo.zoom : _zoom, 1f); // close enough to read
            Glide((zoom, -new Vector2(next.X, next.Y) * zoom));
        }

        /// <summary>Fits every item in the view.</summary>
        public void Frame() => Glide(GetFrame());

        /// <summary>Brings items into view, zooming out if they need it; nothing moves when they are all visible.</summary>
        public void Reveal(ICollection<string> ids)
        {
            List<MapLayout.Body> bodies = _layout?.Bodies.Where(b => ids.Contains(b.Id)).ToList();
            if (bodies == null || bodies.Count == 0 || _frameWhenSized)
                return;
            (float zoom, Vector2 pan) = _moveStarts != null ? _moveTo : (_zoom, _pan);
            Rect bounds = GetWorldBounds(bodies);
            Vector2 middle = contentRect.size * 0.5f + pan;
            if (middle.x + bounds.xMin * zoom >= 0f && middle.x + bounds.xMax * zoom <= contentRect.width
                && middle.y + bounds.yMin * zoom >= 0f && middle.y + bounds.yMax * zoom <= contentRect.height)
                return;
            zoom = Mathf.Min(zoom, GetFrame(bodies).zoom);
            Glide((zoom, -bounds.center * zoom));
        }

        private Rect GetWorldBounds(IEnumerable<MapLayout.Body> bodies)
        {

            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (MapLayout.Body body in bodies)
            {
                float extentX = body.IsBox ? body.HalfWidth : _items[body.Id].IsCluster ? _items[body.Id].Radius : 0f;
                float extentY = body.IsBox ? body.HalfHeight : _items[body.Id].IsCluster ? _items[body.Id].Radius : 0f;
                extentX += Math.Abs(_items[body.Id].NameRoom);
                minX = Math.Min(minX, body.X - extentX);
                minY = Math.Min(minY, body.Y - extentY);
                maxX = Math.Max(maxX, body.X + extentX);
                maxY = Math.Max(maxY, body.Y + extentY);
            }

            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        /// <param name="bodies">What to fit in the view; by default, everything.</param>
        private (float zoom, Vector2 pan) GetFrame(IReadOnlyList<MapLayout.Body> bodies = null)
        {
            bodies ??= _layout?.Bodies;
            if (bodies == null || bodies.Count == 0)
                return (_zoom, _pan);
            Rect bounds = GetWorldBounds(bodies);
            float margin = _model.Zones.Count > 0 ? 60f : 0f; // room for the outlines and names of the zones
            float width = Math.Max(bounds.width, 1f) + 140f + margin;
            float height = Math.Max(bounds.height, 1f) + 100f + margin;
            Vector2 size = contentRect.size;
            if (float.IsNaN(size.x) || size.x < 1f || size.y < 1f)
                size = new Vector2(800f, 500f);
            float zoom = Mathf.Clamp(Mathf.Min(size.x / width, size.y / height), MinZoom, 1.5f);
            return (zoom, -bounds.center * zoom);
        }

        // ---------- Coordinates ----------

        private Vector2 Origin => contentRect.size * 0.5f + _pan;

        private Vector2 ToScreen(MapLayout.Body body) => Origin + GetShownPosition(body) * _zoom;

        /// <summary>Where the item is drawn, in world units: its place, or on the way to it.</summary>
        private Vector2 GetShownPosition(MapLayout.Body body)
        {
            Vector2 place = new(body.X, body.Y);
            return _moveStarts != null && _moveStarts.TryGetValue(body.Id, out Vector2 start) ? Vector2.Lerp(start, place, _moveProgress) : place;
        }

        private Vector2 ToWorld(Vector2 screen) => (screen - Origin) / _zoom;

        private float GetScreenRadius(MapItem item) =>
            item.IsCluster
                ? Math.Max(item.Radius * _zoom, 5f)
                : item.Radius * Mathf.Clamp(Mathf.Sqrt(_zoom), 0.6f, 1.6f);

        /// <summary>The item is drawn as a box with its name (<see cref="NodeStyle.Boxes"/>; clusters stay round).</summary>
        private bool IsBoxed(MapItem item) => _model != null && _model.NodeStyle == NodeStyle.Boxes && !item.IsCluster;

        /// <summary>Below this zoom, boxes shrink with the map and their names are no longer written.</summary>
        private const float MinBoxTextZoom = StaticLayout.MinNameZoom;

        /// <summary>
        /// Screen scale of the boxes. Their names are written at the size of node labels, whatever the zoom, and the
        /// layout box fits that text exactly at zoom 1: zoomed in, the box grows with the map around the same text;
        /// zoomed out, it keeps the size of its text (down to <see cref="MinBoxTextZoom"/>, then shrinks, unnamed).
        /// </summary>
        private float BoxScale => _zoom >= 1f ? _zoom : _zoom >= MinBoxTextZoom ? 1f : _zoom / MinBoxTextZoom;

        /// <summary>Screen rectangle of an item drawn as a box (see <see cref="BoxScale"/>).</summary>
        private Rect GetScreenBox(MapLayout.Body body)
        {
            Vector2 center = ToScreen(body);
            Vector2 half = new Vector2(body.HalfWidth, body.HalfHeight) * BoxScale;
            return new Rect(center - half, half * 2f);
        }

        /// <summary>Distance on screen from the center of an item to its edge, toward <paramref name="direction"/>.</summary>
        private float GetScreenEdge(MapLayout.Body body, MapItem item, Vector2 direction) =>
            body.IsBox && IsBoxed(item) ? body.EdgeDistance(direction.x, direction.y) * BoxScale : GetScreenRadius(item);

        private string HitTest(Vector2 screen)
        {
            if (_layout == null)
                return null;

            // Stars are drawn over clusters, so they win.
            string bestStar = null, bestCluster = null;
            float bestStarDistance = float.MaxValue, bestClusterDistance = float.MaxValue;
            foreach (MapLayout.Body body in _layout.Bodies)
            {
                MapItem item = _items[body.Id];
                float distance = Vector2.Distance(screen, ToScreen(body));
                float reach = GetScreenRadius(item) + (item.IsCluster ? 0f : 5f);
                if (body.IsBox && IsBoxed(item))
                {
                    Rect box = GetScreenBox(body);
                    box.xMin -= 3f;
                    box.yMin -= 3f;
                    box.xMax += 3f;
                    box.yMax += 3f;
                    distance = box.Contains(screen) ? 0f : float.MaxValue;
                    reach = 0f;
                }
                if (distance > reach)
                    continue;
                if (item.IsCluster && distance < bestClusterDistance)
                {
                    bestCluster = body.Id;
                    bestClusterDistance = distance;
                }
                else if (!item.IsCluster && distance < bestStarDistance)
                {
                    bestStar = body.Id;
                    bestStarDistance = distance;
                }
            }
            return bestStar ?? bestCluster;
        }

        /// <summary>The link under a point (within a few pixels of its line), or null.</summary>
        private MapLink HitTestLink(Vector2 screen)
        {
            if (_model == null || _layout == null)
                return null;
            MapLink best = null;
            float bestDistance = float.MaxValue;
            foreach (MapLink link in _model.Links)
            {
                if (!TryGetLinkCurve(link, out Vector2 start, out Vector2 control, out Vector2 tip))
                    continue;
                float distance = float.MaxValue;
                int pieces = link.Bend == 0f ? 1 : CurvePieces;
                for (int i = 0; i < pieces; i++)
                {
                    Vector2 from = PointOn(start, control, tip, (float)i / pieces);
                    Vector2 piece = PointOn(start, control, tip, (i + 1f) / pieces) - from;
                    float t = Mathf.Clamp01(Vector2.Dot(screen - from, piece) / Mathf.Max(piece.sqrMagnitude, 0.0001f));
                    distance = Mathf.Min(distance, Vector2.Distance(screen, from + piece * t));
                }
                float reach = 4f + Mathf.Clamp(1f + Mathf.Log(link.Count, 2f) * 0.7f, 1f, 6f)
                              + ConstellationPalette.Split(link.Kinds & _model.VisibleKinds).Count() * 1.5f;
                if (distance <= reach && distance < bestDistance)
                {
                    best = link;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>Straight pieces a curve is cut into, to find the pointer on it.</summary>
        private const int CurvePieces = 16;

        private static Vector2 PointOn(Vector2 start, Vector2 control, Vector2 end, float t)
        {
            (float x, float y) = LinkCurves.GetPoint(start.x, start.y, control.x, control.y, end.x, end.y, t);
            return new Vector2(x, y);
        }

        /// <summary>
        /// Visible part of a link on screen: from the edge of its source to the edge of its target, and the control point
        /// of its curve (on the line when straight).
        /// </summary>
        private bool TryGetLinkCurve(MapLink link, out Vector2 start, out Vector2 control, out Vector2 tip)
        {
            start = control = tip = default;
            MapLayout.Body from = _layout.Get(link.From);
            MapLayout.Body to = _layout.Get(link.To);
            if (from == null || to == null)
                return false;
            Vector2 a = ToScreen(from);
            Vector2 b = ToScreen(to);
            float length = Vector2.Distance(a, b);
            if (length < 0.01f)
                return false;
            (float x, float y) = LinkCurves.GetControl(a.x, a.y, b.x, b.y, link.Bend);
            control = new Vector2(x, y);
            Vector2 leaving = (control - a).normalized;
            Vector2 arriving = (b - control).normalized;
            float startOffset = GetScreenEdge(from, _items[link.From], leaving);
            float endOffset = GetScreenEdge(to, _items[link.To], arriving) + 2f;
            if (length <= startOffset + endOffset + 2f)
                return false;
            start = a + leaving * startOffset;
            tip = b - arriving * endOffset;
            // Of the visible part: the middle of the whole link may be inside a large cluster.
            (x, y) = LinkCurves.GetControl(start.x, start.y, tip.x, tip.y, link.Bend);
            control = new Vector2(x, y);
            return true;
        }

        /// <summary>The innermost zone under a point, or null.</summary>
        private MapZone HitTestZone(Vector2 screen)
        {
            if (_model == null)
                return null;
            MapZone best = null;
            foreach (MapZone zone in _model.Zones)
            {
                if ((best == null || zone.Depth > best.Depth)
                    && _zoneOutlines.TryGetValue(zone.Id, out List<(float x, float y)> outline)
                    && ZoneOutline.Contains(outline, screen.x, screen.y))
                {
                    best = zone;
                }
            }
            return best;
        }

        // ---------- Input ----------

        private void OnPointerDown(PointerDownEvent evt)
        {
            EndMove();
            Focus();
            if (evt.button > 2 || evt.button == 1 || (evt.button == 0 && evt.ctrlKey && !evt.actionKey)) // Ctrl + click is a right click on macOS
                return;

            Vector2 position = evt.localPosition;
            _lastPointer = _pressPosition = position;
            if (evt.button == 2 || evt.altKey) // as in the Scene view
            {
                _panning = true;
                this.CapturePointer(evt.pointerId);
                evt.StopPropagation();
                return;
            }
            string hit = HitTest(position);
            if (hit != null && evt.clickCount == 2)
            {
                ItemDoubleClicked?.Invoke(_items[hit]);
                evt.StopPropagation();
                return;
            }
            if (hit == null && evt.clickCount == 2)
            {
                MapZone zone = HitTestZone(position);
                if (zone != null)
                {
                    ZoneDoubleClicked?.Invoke(zone);
                    evt.StopPropagation();
                    return;
                }
            }

            if (hit != null)
            {
                _draggedId = hit;
                _dragMoved = false;
            }
            else
            {
                _selecting = true;
                _selectedBefore.Clear();
                if (IsAdditive(evt))
                    _selectedBefore.AddRange(_selected);
            }
            this.CapturePointer(evt.pointerId);
            evt.StopPropagation();
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            Vector2 position = evt.localPosition;
            if (_draggedId != null)
            {
                if (!_dragMoved)
                {
                    if (Vector2.Distance(position, _pressPosition) < ClickReach)
                        return;
                    _dragMoved = true;
                    _beforeDrag = GetLayout();
                    if (!_selected.Contains(_draggedId))
                    {
                        if (IsAdditive(evt))
                            _selected.Add(_draggedId);
                        else
                            _selected.Clear(); // it moves alone
                        UpdateInfo();
                    }
                }
                Vector2 move = (position - _lastPointer) / _zoom;
                _lastPointer = position;
                foreach (string id in _selected.Count > 0 ? _selected : (IEnumerable<string>)new[] { _draggedId })
                {
                    MapLayout.Body body = _layout.Get(id);
                    if (body == null)
                        continue;
                    body.Pinned = true;
                    body.X += move.x;
                    body.Y += move.y;
                }
                Redraw();
            }
            else if (_panning)
            {
                Vector2 move = position - _lastPointer;
                _pan += move;
                _lastPointer = position;
                foreach (List<(float x, float y)> outline in _zoneOutlines.Values)
                {
                    for (int i = 0; i < outline.Count; i++)
                        outline[i] = (outline[i].x + move.x, outline[i].y + move.y);
                }
                PlaceZoneLabels();
                Repaint();
            }
            else if (_selecting)
            {
                _lastPointer = position;
                if (Vector2.Distance(position, _pressPosition) < ClickReach)
                    return;
                SelectInside(SelectionRect);
            }
            else if (_highlightTrigger == HighlightTrigger.Hover)
            {
                string hit = HitTest(position);
                MapLink link = hit == null ? HitTestLink(position) : null;
                SetHovered(hit, hit == null && link == null ? HitTestZone(position)?.Id : null, link);
            }
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            bool clickMode = _highlightTrigger == HighlightTrigger.Click && evt.button == 0;
            bool isClick = Vector2.Distance(evt.localPosition, _pressPosition) < ClickReach;
            if (_draggedId != null && !_dragMoved && IsAdditive(evt))
            {
                ToggleSelected(_draggedId);
            }
            else if (_draggedId != null && !_dragMoved && _items.TryGetValue(_draggedId, out MapItem clicked))
            {
                ClearSelection();
                if (clickMode)
                    SelectByClick(evt.localPosition, clicked.Id);
                ItemClicked?.Invoke(clicked);
            }
            else if (_selecting && isClick && !IsAdditive(evt))
            {
                ClearSelection();
                if (clickMode)
                    SelectByClick(evt.localPosition, null); // a click on a link, a zone or the background
            }
            if (_draggedId != null && _dragMoved)
            {
                MapModelBuilder.BendLinks(_model, _layout); // around the item where it is now
                Redraw();
                ItemsMoved?.Invoke(_beforeDrag);
            }
            _draggedId = null;
            _panning = false;
            if (_selecting)
            {
                _selecting = false;
                Redraw(); // without the rectangle
            }
            if (this.HasPointerCapture(evt.pointerId))
                this.ReleasePointer(evt.pointerId);
        }

        // ---------- Selection of several items ----------

        /// <summary>Shift, or Ctrl (Cmd on macOS): adds to the selection instead of replacing it.</summary>
        private static bool IsAdditive(IPointerEvent evt) => evt.shiftKey || evt.actionKey;

        private Rect SelectionRect => Rect.MinMaxRect(Mathf.Min(_pressPosition.x, _lastPointer.x), Mathf.Min(_pressPosition.y, _lastPointer.y),
            Mathf.Max(_pressPosition.x, _lastPointer.x), Mathf.Max(_pressPosition.y, _lastPointer.y));

        private void SelectInside(Rect area)
        {
            if (_layout == null)
                return;
            _selected.Clear();
            _selected.UnionWith(_selectedBefore);
            _selected.UnionWith(_layout.Bodies.Where(b => area.Overlaps(GetScreenBounds(b))).Select(b => b.Id));
            if (_highlightTrigger == HighlightTrigger.Click)
                SetHovered(null, null, null); // one highlighted item would dim the others
            UpdateInfo();
            Redraw();
        }

        private void ToggleSelected(string id)
        {
            // Click one, then Shift + click another: both.
            if (_selected.Count == 0 && _highlightTrigger == HighlightTrigger.Click && _hoveredId != null && _hoveredId != id)
                _selected.Add(_hoveredId);
            if (!_selected.Remove(id))
                _selected.Add(id);
            if (_highlightTrigger == HighlightTrigger.Click)
                SetHovered(null, null, null);
            UpdateInfo();
            Redraw();
        }

        private void ClearSelection()
        {
            if (_selected.Count == 0)
                return;
            _selected.Clear();
            UpdateInfo();
            Redraw();
        }

        private Rect GetScreenBounds(MapLayout.Body body)
        {
            MapItem item = _items[body.Id];
            if (body.IsBox && IsBoxed(item))
                return GetScreenBox(body);
            float radius = GetScreenRadius(item);
            return new Rect(ToScreen(body) - new Vector2(radius, radius), new Vector2(radius, radius) * 2f);
        }

        private void DrawSelection(Painter2D painter)
        {
            painter.strokeColor = ConstellationPalette.Selection;
            painter.lineWidth = 2f;
            foreach (string id in _selected)
            {
                MapLayout.Body body = _layout.Get(id);
                if (body == null)
                    continue;
                RoundedRect(painter, Inflate(GetScreenBounds(body), 6f), body.IsBox && IsBoxed(_items[id]) ? 8f : float.MaxValue);
                painter.Stroke();
            }
            if (!_selecting || SelectionRect.size.magnitude < ClickReach)
                return;
            Color fill = ConstellationPalette.Selection;
            fill.a = 0.12f;
            painter.fillColor = fill;
            painter.lineWidth = 1f;
            Rect area = SelectionRect;
            painter.BeginPath();
            painter.MoveTo(area.min);
            painter.LineTo(new Vector2(area.xMax, area.yMin));
            painter.LineTo(area.max);
            painter.LineTo(new Vector2(area.xMin, area.yMax));
            painter.ClosePath();
            painter.Fill();
            painter.Stroke();
        }

        private void OnWheel(WheelEvent evt)
        {
            EndMove();
            Vector2 mouse = evt.localMousePosition;
            Vector2 world = ToWorld(mouse);
            float factor = evt.delta.y > 0 ? 1f / 1.12f : 1.12f;
            _zoom = Mathf.Clamp(_zoom * factor, MinZoom, MaxZoom);
            _pan = mouse - contentRect.size * 0.5f - world * _zoom;
            Redraw();
            evt.StopPropagation();
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.F)
            {
                Frame();
                evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.Escape)
            {
                ClearSelection();
                if (_highlightTrigger == HighlightTrigger.Click)
                    SetHovered(null, null, null);
                evt.StopPropagation();
            }
        }

        private void SetHovered(string id, string zoneId, MapLink link)
        {
            if (id == _hoveredId && zoneId == _hoveredZoneId && link == _hoveredLink)
                return;
            _hoveredId = id;
            _hoveredZoneId = zoneId;
            _hoveredLink = link;
            UpdatePathToCenter();
            UpdateInfo();
            if (ConstellationSettings.AnimateMaps)
            {
                if (_drawnOpacities.Count > 0) // empty when the highlight changes twice before a frame
                    (_fadeFrom, _drawnOpacities) = (_drawnOpacities, _fadeFrom);
                _drawnOpacities.Clear();
                _fadeBegan = EditorApplication.timeSinceStartup;
                _fadeProgress = 0f;
                _fader.Resume();
            }
            Repaint();
        }

        /// <summary>
        /// Constellation: every shortest chain of links from the hovered item back to the center (why it is in the
        /// view). Each step goes one ring closer to the center, on the same side (or reaches the center).
        /// </summary>
        private void UpdatePathToCenter()
        {
            _pathNodes.Clear();
            _pathLinks.Clear();
            if (_hoveredId == null || !_items.TryGetValue(_hoveredId, out MapItem start) || start.Depth < 1)
                return;

            _model.CollectPathToCenter(start.Id, _pathNodes, _pathLinks);
        }

        /// <summary>After the items or the zoom changed.</summary>
        private void Redraw()
        {
            UpdateZoneOutlines();
            Repaint();
        }

        /// <summary>When every item stays where it is around the others: the outlines of the zones are still right.</summary>
        private void Repaint()
        {
            MarkDirtyRepaint();
            UpdateLabels();
        }

        // ---------- Drawing ----------

        /// <summary>Whether something drawn within this rectangle can be seen; what cannot is left out, large maps depend on it.</summary>
        private bool IsOnScreen(Rect area) =>
            !(area.xMax < 0f || area.yMax < 0f || area.xMin > contentRect.width || area.yMin > contentRect.height);

        /// <summary>With the glow and the rings around the item.</summary>
        private bool IsOnScreen(MapLayout.Body body)
        {
            Rect bounds = GetScreenBounds(body);
            return IsOnScreen(Inflate(bounds, bounds.height * 1.1f + 30f));
        }

        /// <summary>With the name beside or under the item: its width is not known, so a generous guess.</summary>
        private bool IsLabelOnScreen(MapLayout.Body body, MapItem item)
        {
            Rect bounds = Inflate(GetScreenBounds(body), 30f);
            float room = item.Label.Length * 12f + MapModelBuilder.GetAssemblyBadgeRoom(item.AssemblyBadge);
            return IsOnScreen(new Rect(bounds.x - room, bounds.y, bounds.width + room * 2f, bounds.height));
        }

        /// <summary>An item or a link is hovered: the rest of the map is dimmed.</summary>
        private bool IsFocused => _hoveredId != null || _hoveredLink != null;

        private bool IsHighlighted(string id) =>
            _hoveredLink != null ? id == _hoveredLink.From || id == _hoveredLink.To :
            _hoveredId == null || id == _hoveredId || (_neighbors.TryGetValue(_hoveredId, out HashSet<string> set) && set.Contains(id))
            || _pathNodes.Contains(id);

        private bool MatchesSearch(MapItem item) => _search.Length > 0 && _model.Matches(item, _search);

        private static void Circle(Painter2D painter, Vector2 center, float radius)
        {
            painter.BeginPath();
            painter.Arc(center, radius, Angle.Degrees(0f), Angle.Degrees(360f));
        }

        private void Draw(MeshGenerationContext context)
        {
            Painter2D painter = context.painter2D;
            Vector2 size = contentRect.size;
            if (size.x < 1f || size.y < 1f)
                return;

            DrawBackgroundStars(painter, size);
            if (_layout == null)
                return;

            _drawnOpacities.Clear();
            foreach (MapZone zone in _model.Zones) // parents first: nested zones are drawn over them
                DrawZone(painter, zone);

            foreach (MapLayout.Body body in _layout.Bodies)
            {
                if (_items[body.Id].IsCluster && IsOnScreen(body))
                    DrawNebula(painter, body, _items[body.Id]);
            }

            if (_moveStarts != null)
                DrawLeaving(painter);

            foreach (MapLink link in _model.Links)
            {
                if (link != _hoveredLink)
                    DrawLink(painter, link);
            }
            if (_hoveredLink != null)
                DrawLink(painter, _hoveredLink); // on top of the others

            foreach (MapLayout.Body body in _layout.Bodies.Where(IsOnScreen).OrderBy(b => IsHighlighted(b.Id)))
            {
                MapItem item = _items[body.Id];
                if (item.IsCluster)
                    continue;
                if (body.IsBox && IsBoxed(item))
                    DrawBox(painter, body, item);
                else
                    DrawStar(painter, body, item);
            }
            DrawSelection(painter);
        }

        /// <summary>Items that left the map: only their shape, on the way out.</summary>
        private void DrawLeaving(Painter2D painter)
        {
            foreach ((MapItem item, MapLayout.Body body, Vector2 from, Vector2 to) in _leaving)
            {
                Vector2 position = Origin + Vector2.Lerp(from, to, _moveProgress) * _zoom;
                Vector2 half = body.IsBox && IsBoxed(item) ? new Vector2(body.HalfWidth, body.HalfHeight) * BoxScale : Vector2.one * GetScreenRadius(item);
                Rect bounds = new(position - half, half * 2f);
                if (!IsOnScreen(bounds))
                    continue;
                Color color = item.Color;
                color.a = (item.IsCluster ? 0.25f : 0.8f) * (1f - _moveProgress);
                painter.fillColor = color;
                RoundedRect(painter, bounds, body.IsBox && IsBoxed(item) ? Mathf.Clamp(4f * _zoom, 1.5f, 6f) : float.MaxValue);
                painter.Fill();
            }
        }

        // ---------- Zones ----------

        /// <summary>
        /// Screen outlines of the zones, around their members' circles plus a padding that grows with the number of
        /// zones nested inside, so that each outline surrounds those of its subzones.
        /// </summary>
        private void UpdateZoneOutlines()
        {
            _zoneOutlines.Clear();
            if (_layout == null || _model == null || _model.Zones.Count == 0)
                return;

            List<(float x, float y, float radius)> circles = new List<(float x, float y, float radius)>();
            foreach (MapZone zone in _model.Zones)
            {
                float padding = Math.Max((MapLayout.ZonePadding + zone.NestedLevels * MapLayout.ZonePaddingPerLevel) * _zoom,
                    5f + zone.NestedLevels * 4f);
                circles.Clear();
                foreach (string id in zone.MemberIds)
                {
                    MapLayout.Body body = _layout.Get(id);
                    if (body == null || !_items.TryGetValue(id, out MapItem item))
                        continue;
                    if (body.IsBox && IsBoxed(item))
                    {
                        Rect box = GetScreenBox(body);
                        circles.Add((box.xMin, box.yMin, padding));
                        circles.Add((box.xMax, box.yMin, padding));
                        circles.Add((box.xMin, box.yMax, padding));
                        circles.Add((box.xMax, box.yMax, padding));
                        continue;
                    }
                    Vector2 center = ToScreen(body);
                    circles.Add((center.x, center.y, GetScreenRadius(item) + padding));
                    if (item.NameRoom != 0f) // the name is inside the outline too
                        circles.Add((center.x + (item.NameRoom + Math.Sign(item.NameRoom) * item.Radius) * _zoom, center.y, padding));
                }
                if (circles.Count > 0)
                    _zoneOutlines[zone.Id] = ZoneOutline.Around(circles, circles.Count > 200 ? 8 : 12);
            }
            PlaceZoneLabels();
        }

        /// <summary>
        /// Names of the zones, as tabs on the top edge of their outlines, enclosing zones first (zones are listed
        /// parents first): a nested zone's tab slides along its edge rather than cover its parent's.
        /// </summary>
        private void PlaceZoneLabels()
        {
            _zoneLabelRects.Clear();
            List<(float x, float y, float width, float height)> placed = new List<(float x, float y, float width, float height)>();
            foreach (MapZone zone in _model.Zones)
            {
                if (!_zoneOutlines.TryGetValue(zone.Id, out List<(float x, float y)> outline) || outline.Count < 3)
                    continue;
                (float width, float height) = MapModelBuilder.GetZoneLabelSize(zone.Label, zone.AssemblyBadge);
                (float x, float y) = ZoneOutline.PlaceTab(outline, width, height, placed);
                placed.Add((x, y, width, height));
                _zoneLabelRects[zone.Id] = new Rect(x, y, width, height);
            }
        }

        /// <summary>Below this zoom, zone labels are hidden (drawn at a fixed size, they would spill far out of their box).</summary>
        private const float MinZoneLabelZoom = 0.4f;

        private bool TryGetZoneLabelRect(MapZone zone, out Rect rect) => _zoneLabelRects.TryGetValue(zone.Id, out rect);

        private bool IsZoneHighlighted(MapZone zone)
        {
            if (_hoveredZoneId != null)
                return zone.Id == _hoveredZoneId;
            if (_hoveredLink != null)
                return zone.MemberIds.Contains(_hoveredLink.From) || zone.MemberIds.Contains(_hoveredLink.To);
            return _hoveredId == null || zone.MemberIds.Contains(_hoveredId);
        }

        private void DrawZone(Painter2D painter, MapZone zone)
        {
            if (!_zoneOutlines.TryGetValue(zone.Id, out List<(float x, float y)> outline) || outline.Count < 3)
                return;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach ((float x, float y) in outline)
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x);
                maxY = Math.Max(maxY, y);
            }
            if (!IsOnScreen(Inflate(Rect.MinMaxRect(minX, minY, maxX, maxY), 10f)))
                return;

            bool hovered = zone.Id == _hoveredZoneId;
            bool highlighted = IsZoneHighlighted(zone);
            painter.BeginPath();
            painter.MoveTo(new Vector2(outline[0].x, outline[0].y));
            for (int i = 1; i < outline.Count; i++)
                painter.LineTo(new Vector2(outline[i].x, outline[i].y));
            painter.ClosePath();

            Color color = zone.Color;
            Vector2 opacity = Fade(zone, hovered ? 0.1f : highlighted ? 0.045f : 0.02f, hovered ? 0.95f : highlighted ? 0.5f : 0.15f);
            painter.fillColor = new Color(color.r, color.g, color.b, opacity.x);
            painter.Fill();
            painter.strokeColor = new Color(color.r, color.g, color.b, opacity.y);
            painter.lineWidth = hovered ? 2f : 1.2f;
            painter.lineJoin = LineJoin.Round;
            painter.Stroke();

            if (zone.Assembly != null)
            {
                // An assembly boundary: a thicker dashed rim in the assembly color, just outside the outline.
                Color rim = ConstellationPalette.Assembly;
                rim.a = (hovered ? 0.95f : highlighted ? 0.7f : 0.35f) * GetPresence(zone);
                DashedPolygon(painter, outline, rim, hovered ? 2.6f : 2f);
            }
        }

        private void DrawBackgroundStars(Painter2D painter, Vector2 size)
        {
            for (int i = 0; i < BackgroundStars; i++)
            {
                uint hash = MapLayout.StableHash("bg" + i);
                float x = Mathf.Repeat((hash & 0xFFFF) / 65535f * size.x + _pan.x * 0.15f, size.x);
                float y = Mathf.Repeat((hash >> 16) / 65535f * size.y + _pan.y * 0.15f, size.y);
                Color star = ConstellationPalette.Ink;
                star.a = 0.08f + (hash % 5) * 0.04f;
                painter.fillColor = star;
                Circle(painter, new Vector2(x, y), 0.4f + (hash % 7) * 0.15f);
                painter.Fill();
            }
        }

        private void DrawLink(Painter2D painter, MapLink link)
        {
            if (!TryGetLinkCurve(link, out Vector2 start, out Vector2 control, out Vector2 tip))
                return;
            // The curve stays within its three points; the margin is for the strands and the arrowhead.
            Vector2 min = Vector2.Min(start, Vector2.Min(control, tip)), max = Vector2.Max(start, Vector2.Max(control, tip));
            if (!IsOnScreen(Inflate(Rect.MinMaxRect(min.x, min.y, max.x, max.y), 40f)))
                return;

            bool onPath = _hoveredLink == null && _pathLinks.Contains(link);
            bool touchesHover = _hoveredLink != null
                ? link == _hoveredLink
                : onPath || (_hoveredId != null && (link.From == _hoveredId || link.To == _hoveredId));
            float restAlpha = ConstellationPalette.IsLight ? 0.8f : 0.45f; // thin pale lines lose their hue on white
            float lineAlpha = !IsFocused ? restAlpha : touchesHover ? 0.95f : 0.06f;
            float arrowAlpha = !IsFocused ? 0.85f : touchesHover ? 1f : 0.08f;

            // One strand per kind of link, side by side, each in the color of its kind.
            List<Color> strands = new List<Color>();
            if (_model.ShowsCuts && !link.IsCut && !IsFocused)
                (lineAlpha, arrowAlpha) = (0.2f, 0.3f);
            if (link.Declared)
            {
                strands.Add(ConstellationPalette.Assembly);
            }
            else if (link.BreaksRule || link.IsCut)
            {
                strands.Add(ConstellationPalette.BrokenRule);
                if (!IsFocused)
                    lineAlpha = arrowAlpha = 1f;
            }
            else
            {
                foreach (EdgeKind kind in ConstellationPalette.Split(link.Kinds & _model.VisibleKinds))
                    strands.Add(ConstellationPalette.ForMap(ConstellationPalette.GetKindColor(kind)));
                if (strands.Count == 0)
                    strands.Add(ConstellationPalette.ForMap(ConstellationPalette.GetEdgeColor(link.Kinds)));
            }

            Vector2 opacity = Fade(link, lineAlpha, arrowAlpha) * Mathf.Min(GetPresence(link.From), GetPresence(link.To));
            (lineAlpha, arrowAlpha) = (opacity.x, opacity.y);

            float width = link.Declared
                ? 1f
                : Mathf.Clamp(1f + Mathf.Log(link.Count, 2f) * 0.7f, 1f, 6f);
            if (link.BreaksRule || link.IsCut)
                width += 1f;
            if (touchesHover)
                width *= link == _hoveredLink ? 1.8f : 1.4f;
            float strandWidth = strands.Count > 1 ? Mathf.Max(1.2f, width * 0.75f) : width;
            float spacing = strandWidth + 1.2f;
            float band = (strands.Count - 1) * spacing; // total width of the strands

            Vector2 direction = (tip - control).normalized; // at the arrowhead
            Vector2 normal = new(-direction.y, direction.x);
            Vector2 leaving = (control - start).normalized;
            Vector2 startNormal = new(-leaving.y, leaving.x);

            // Arrowhead: long and wide enough to read, wider than the strands, outlined to stand out.
            float arrowLength = 9f + width * 1.6f + band * 0.4f;
            float arrowHalfWidth = arrowLength * 0.45f + band * 0.5f;
            bool drawArrow = Vector2.Distance(start, tip) > arrowLength * 1.5f;
            Vector2 lineEnd = drawArrow ? tip - direction * (arrowLength * 0.65f) : tip; // stops under the head

            if (onPath)
            {
                // Path back to the center: a soft gold trail under the strands.
                Color trail = ConstellationPalette.Highlight;
                trail.a = 0.35f;
                painter.strokeColor = trail;
                painter.lineWidth = band + strandWidth + 6f;
                painter.BeginPath();
                painter.MoveTo(start);
                painter.QuadraticCurveTo(control, tip);
                painter.Stroke();
            }

            for (int i = 0; i < strands.Count; i++)
            {
                float side = i * spacing - band * 0.5f;
                Vector2 strandStart = start + startNormal * side;
                Vector2 strandControl = control + (startNormal + normal) * (side * 0.5f);
                Vector2 strandEnd = lineEnd + normal * side;
                Color color = strands[i];
                color.a = lineAlpha;
                painter.strokeColor = color;
                painter.lineWidth = strandWidth;
                painter.BeginPath();
                if (link.Declared || link.IsCut)
                {
                    // Dashed: declared, not observed; or to be removed.
                    int dashes = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(start, lineEnd) / 10f));
                    for (int dash = 0; dash < dashes; dash++)
                    {
                        painter.MoveTo(PointOn(strandStart, strandControl, strandEnd, (float)dash / dashes));
                        painter.LineTo(PointOn(strandStart, strandControl, strandEnd, (dash + 0.5f) / dashes));
                    }
                }
                else
                {
                    painter.MoveTo(strandStart);
                    if (link.Bend == 0f)
                        painter.LineTo(strandEnd);
                    else
                        painter.QuadraticCurveTo(strandControl, strandEnd);
                }
                painter.Stroke();
            }

            if (!drawArrow)
                return;

            Color head = strands[0];
            head.a = arrowAlpha;
            Vector2 back = tip - direction * arrowLength;
            painter.fillColor = head;
            painter.BeginPath();
            painter.MoveTo(tip);
            painter.LineTo(back + normal * arrowHalfWidth);
            painter.LineTo(tip - direction * (arrowLength * 0.7f)); // notch: a sharper, more readable head
            painter.LineTo(back - normal * arrowHalfWidth);
            painter.ClosePath();
            painter.Fill();

            Color outline = ConstellationPalette.Background;
            outline.a = arrowAlpha;
            painter.strokeColor = outline;
            painter.lineWidth = 1.2f;
            painter.Stroke();
        }

        private void DrawStar(Painter2D painter, MapLayout.Body body, MapItem item)
        {
            Vector2 position = ToScreen(body);
            float radius = GetScreenRadius(item);
            bool hovered = item.Id == _hoveredId;
            float dim = Fade(item.Id, IsHighlighted(item.Id) ? 1f : 0.18f).x;
            Color color = item.Faded ? Color.Lerp(item.Color, ConstellationPalette.Background, 0.45f) : item.Color;

            Color glow = color;
            glow.a = (hovered ? 0.35f : 0.13f) * dim;
            painter.fillColor = glow;
            Circle(painter, position, radius * (hovered ? 3.2f : 2.6f));
            painter.Fill();

            Color core = color;
            core.a = dim;
            if (item.Node?.IsCodeType == true)
            {
                CodeTypeGlyph.Draw(painter, position, radius, item.Node.CodeType, item.Node.CodeTraits, core);
            }
            else
            {
                painter.fillColor = core;
                Circle(painter, position, radius);
                painter.Fill();

                painter.fillColor = new Color(1f, 1f, 1f, 0.85f * dim);
                Circle(painter, position, radius * 0.35f);
                painter.Fill();
            }

            bool searchHit = MatchesSearch(item);
            bool unusedHit = _model.HighlightUnused && item.UnusedFraction > 0f;
            if (item.IsCenter || searchHit || unusedHit || body.Pinned)
            {
                Color ring = searchHit ? ConstellationPalette.Highlight
                    : unusedHit ? ConstellationPalette.Unused
                    : color;
                ring.a = (body.Pinned && !item.IsCenter && !searchHit && !unusedHit ? 0.35f : 0.9f) * Mathf.Max(dim, 0.5f);
                painter.strokeColor = ring;
                painter.lineWidth = 1.2f;
                Circle(painter, position, radius + 4f);
                painter.Stroke();
            }

            if (IsMarkedNotInBuild(item))
            {
                Color dashes = NotInBuildColor;
                dashes.a = 0.8f * Mathf.Max(dim, 0.3f);
                DashedCircle(painter, position, radius + 7f, dashes, 1.2f);
            }
        }

        private static void RoundedRect(Painter2D painter, Rect rect, float radius)
        {
            float r = Mathf.Min(radius, rect.width * 0.5f, rect.height * 0.5f);
            painter.BeginPath();
            painter.MoveTo(new Vector2(rect.xMin + r, rect.yMin));
            painter.LineTo(new Vector2(rect.xMax - r, rect.yMin));
            painter.Arc(new Vector2(rect.xMax - r, rect.yMin + r), r, Angle.Degrees(-90f), Angle.Degrees(0f));
            painter.LineTo(new Vector2(rect.xMax, rect.yMax - r));
            painter.Arc(new Vector2(rect.xMax - r, rect.yMax - r), r, Angle.Degrees(0f), Angle.Degrees(90f));
            painter.LineTo(new Vector2(rect.xMin + r, rect.yMax));
            painter.Arc(new Vector2(rect.xMin + r, rect.yMax - r), r, Angle.Degrees(90f), Angle.Degrees(180f));
            painter.LineTo(new Vector2(rect.xMin, rect.yMin + r));
            painter.Arc(new Vector2(rect.xMin + r, rect.yMin + r), r, Angle.Degrees(180f), Angle.Degrees(270f));
            painter.ClosePath();
        }

        private static Rect Inflate(Rect rect, float amount) =>
            new(rect.xMin - amount, rect.yMin - amount, rect.width + amount * 2f, rect.height + amount * 2f);

        /// <summary>An asset drawn as a box: tinted with the color of its kind, outlined in it; the name is a label on top.</summary>
        private void DrawBox(Painter2D painter, MapLayout.Body body, MapItem item)
        {
            Rect box = GetScreenBox(body);
            bool hovered = item.Id == _hoveredId;
            Vector2 opacity = IsHighlighted(item.Id) ? Fade(item.Id, 1f, 0.95f) : Fade(item.Id, 0.18f, 0.5f);
            float dim = opacity.x;
            Color color = item.Faded ? Color.Lerp(item.Color, ConstellationPalette.Background, 0.45f) : item.Color;
            float corner = Mathf.Clamp(4f * _zoom, 1.5f, 6f);

            if (hovered)
            {
                Color glow = color;
                glow.a = 0.3f;
                painter.fillColor = glow;
                RoundedRect(painter, Inflate(box, 4f), corner + 4f);
                painter.Fill();
            }

            Color fill = Color.Lerp(ConstellationPalette.Background, color, hovered ? 0.4f : 0.28f);
            fill.a = opacity.y;
            painter.fillColor = fill;
            RoundedRect(painter, box, corner);
            painter.Fill();

            Color border = color;
            border.a = dim;
            bool codeType = item.Node?.IsCodeType == true;
            if (codeType && item.Node.CodeType == CodeTypeKind.Interface)
            {
                // An interface has no body of its own: dashed outline.
                DashedRect(painter, box, border, item.IsCenter ? 2f : 1.2f);
            }
            else
            {
                painter.strokeColor = border;
                painter.lineWidth = item.IsCenter ? 2f : 1.2f;
                painter.Stroke();
            }

            if (codeType && _zoom >= MinBoxTextZoom)
            {
                // The square of the kind letter, on the left.
                float inset = 2f;
                Rect square = new(box.xMin + inset, box.yMin + inset, GetKindBadgeWidth() - inset * 2f, box.height - inset * 2f);
                Color tint = color;
                tint.a = 0.55f * dim;
                painter.fillColor = tint;
                RoundedRect(painter, square, Mathf.Max(1f, corner - inset));
                painter.Fill();
            }

            bool searchHit = MatchesSearch(item);
            bool unusedHit = _model.HighlightUnused && item.UnusedFraction > 0f;
            if (searchHit || unusedHit || body.Pinned)
            {
                Color ring = searchHit ? ConstellationPalette.Highlight
                    : unusedHit ? ConstellationPalette.Unused
                    : color;
                ring.a = (body.Pinned && !searchHit && !unusedHit ? 0.35f : 0.9f) * Mathf.Max(dim, 0.5f);
                painter.strokeColor = ring;
                painter.lineWidth = 1.2f;
                RoundedRect(painter, Inflate(box, 3f), corner + 3f);
                painter.Stroke();
            }

            if (IsMarkedNotInBuild(item))
            {
                Color dashes = NotInBuildColor;
                dashes.a = 0.8f * Mathf.Max(dim, 0.3f);
                DashedRect(painter, Inflate(box, 6f), dashes, 1.2f);
            }
        }

        /// <summary>Width on screen of the letter square of a code type's box.</summary>
        private float GetKindBadgeWidth() => MapModelBuilder.KindBadgeWidth * BoxScale;

        /// <summary>Gray dashes around an asset that a player build does not include.</summary>
        private static Color NotInBuildColor => ConstellationPalette.ForMap(new Color(0.75f, 0.78f, 0.85f, 1f));

        private static void DashedCircle(Painter2D painter, Vector2 center, float radius, Color color, float lineWidth)
        {
            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            int dashes = Mathf.Clamp(Mathf.RoundToInt(radius * 2f * Mathf.PI / 6f), 6, 48);
            float step = 360f / dashes;
            for (int i = 0; i < dashes; i++)
            {
                painter.BeginPath();
                painter.Arc(center, radius, Angle.Degrees(i * step), Angle.Degrees(i * step + step * 0.55f));
                painter.Stroke();
            }
        }

        /// <summary>Badge of an assembly folder at the start of <paramref name="owner"/>, which makes room for it.</summary>
        private static Label CreateAssemblyBadge(string text, string assembly, Label owner)
        {
            owner.style.paddingLeft = MapModelBuilder.GetAssemblyBadgeRoom(text);
            Label badge = new(text) { pickingMode = PickingMode.Ignore, enableRichText = false, tooltip = assembly };
            badge.AddToClassList("cst-graph-zone-asm");
            badge.style.width = MapModelBuilder.GetAssemblyBadgeWidth(text);
            badge.style.fontSize = MapModelBuilder.AssemblyBadgeFontSize;
            return badge;
        }

        private static void DashedPolygon(Painter2D painter, IReadOnlyList<(float x, float y)> points, Color color, float lineWidth)
        {
            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            painter.lineCap = LineCap.Butt;
            float travelled = 0f; // the dash pattern runs on across corners
            for (int i = 0; i < points.Count; i++)
            {
                Vector2 from = new(points[i].x, points[i].y);
                Vector2 to = new(points[(i + 1) % points.Count].x, points[(i + 1) % points.Count].y);
                float length = Vector2.Distance(from, to);
                Vector2 direction = (to - from) / Mathf.Max(length, 0.01f);
                for (float d = -(travelled % 10f); d < length; d += 10f) // 6 on, 4 off
                {
                    float start = Mathf.Max(d, 0f), end = Mathf.Min(d + 6f, length);
                    if (end <= start)
                        continue;
                    painter.BeginPath();
                    painter.MoveTo(from + direction * start);
                    painter.LineTo(from + direction * end);
                    painter.Stroke();
                }
                travelled += length;
            }
        }

        private static void DashedRect(Painter2D painter, Rect rect, Color color, float lineWidth)
        {
            painter.strokeColor = color;
            painter.lineWidth = lineWidth;
            Side(new Vector2(rect.xMin, rect.yMin), new Vector2(rect.xMax, rect.yMin));
            Side(new Vector2(rect.xMax, rect.yMin), new Vector2(rect.xMax, rect.yMax));
            Side(new Vector2(rect.xMax, rect.yMax), new Vector2(rect.xMin, rect.yMax));
            Side(new Vector2(rect.xMin, rect.yMax), new Vector2(rect.xMin, rect.yMin));
            return;

            void Side(Vector2 from, Vector2 to)
            {
                float length = Vector2.Distance(from, to);
                Vector2 direction = (to - from) / Mathf.Max(length, 0.01f);
                for (float d = 0f; d < length; d += 6f)
                {
                    painter.BeginPath();
                    painter.MoveTo(from + direction * d);
                    painter.LineTo(from + direction * Mathf.Min(d + 3.3f, length));
                    painter.Stroke();
                }
            }
        }

        private bool IsMarkedNotInBuild(MapItem item) => _model.ShowBuildStatus && item.Build.Known && !item.Build.Included;

        private void DrawNebula(Painter2D painter, MapLayout.Body body, MapItem item)
        {
            Vector2 position = ToScreen(body);
            float radius = GetScreenRadius(item);
            bool hovered = item.Id == _hoveredId;
            float dim = Fade(item.Id, IsHighlighted(item.Id) ? 1f : 0.25f).x;
            Color color = item.Color;

            // Soft layered glow.
            for (int layer = 0; layer < 4; layer++)
            {
                Color haze = color;
                haze.a = (0.035f + layer * 0.025f) * dim * (hovered ? 1.6f : 1f);
                painter.fillColor = haze;
                Circle(painter, position, radius * (1.5f - layer * 0.18f));
                painter.Fill();
            }

            // Composition ring: one arc per kind.
            float ringWidth = Mathf.Clamp(radius * 0.08f, 1.5f, 5f);
            float start = -90f;
            foreach ((Color segmentColor, float fraction) in item.Composition)
            {
                float sweep = fraction * 360f;
                Color arc = segmentColor;
                arc.a = 0.85f * dim;
                painter.strokeColor = arc;
                painter.lineWidth = ringWidth;
                // The gap separates two kinds: a single one makes a full circle.
                float gap = item.Composition.Count > 1 ? 1.5f : 0f;
                painter.BeginPath();
                painter.Arc(position, radius, Angle.Degrees(start), Angle.Degrees(start + Math.Max(sweep - gap, 0.5f)));
                painter.Stroke();
                start += sweep;
            }

            if (_model.HighlightUnused && item.UnusedFraction > 0f)
            {
                Color unused = ConstellationPalette.Unused;
                unused.a = 0.9f * dim;
                painter.strokeColor = unused;
                painter.lineWidth = ringWidth;
                painter.BeginPath();
                painter.Arc(position, radius - ringWidth * 2f, Angle.Degrees(-90f), Angle.Degrees(-90f + item.UnusedFraction * 360f));
                painter.Stroke();
            }

            if (item.Assembly != null)
            {
                // An assembly folder: the dashed rim of its zone, around the nebula.
                Color rim = ConstellationPalette.Assembly;
                rim.a = (hovered ? 0.95f : 0.6f) * Mathf.Max(dim, 0.4f);
                DashedPolygon(painter, ZoneOutline.Around(new[] { (position.x, position.y, radius + ringWidth + 8f) }, 48),
                    rim, hovered ? 2.6f : 2f);
            }

            if (MatchesSearch(item) || body.Pinned)
            {
                Color ring = MatchesSearch(item) ? ConstellationPalette.Highlight : color;
                ring.a = MatchesSearch(item) ? 0.9f : 0.35f;
                painter.strokeColor = ring;
                painter.lineWidth = 1.2f;
                Circle(painter, position, radius + ringWidth + 4f);
                painter.Stroke();
            }
        }

        // ---------- Overlays ----------

        private void UpdateLabels()
        {
            if (_layout == null)
                return;

            foreach (MapZone zone in _model.Zones)
            {
                Label zoneLabel = _zoneLabels[zone.Id];
                // A tab on the outline, at the size of node labels; zoomed far out, it would cover much of the
                // zone, so it is hidden.
                bool visible = TryGetZoneLabelRect(zone, out Rect rect) && _zoom >= MinZoneLabelZoom && IsOnScreen(rect);
                zoneLabel.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible)
                    continue;
                zoneLabel.style.left = rect.xMin;
                zoneLabel.style.top = rect.yMin;
                zoneLabel.style.width = rect.width;
                zoneLabel.style.height = rect.height;
                zoneLabel.style.fontSize = MapModelBuilder.ZoneLabelFontSize;
                zoneLabel.style.opacity = (zone.Id == _hoveredZoneId ? 1f : IsZoneHighlighted(zone) ? 0.85f : 0.3f) * GetPresence(zone);
            }

            bool showAllStars = _zoom >= StaticLayout.MinNameZoom || _items.Count <= 25;
            // Zoomed out, names are wider than the room kept for them.
            HashSet<string> namedClusters = !IsFocused && _zoom < StaticLayout.MinNameZoom ? PickClusterNames(showAllStars) : null;
            foreach (MapLayout.Body body in _layout.Bodies)
            {
                MapItem item = _items[body.Id];
                Label label = _labels[body.Id];
                if (!IsLabelOnScreen(body, item))
                {
                    label.style.display = DisplayStyle.None;
                    if (_kindLetters.TryGetValue(body.Id, out Label hiddenLetter))
                        hiddenLetter.style.display = DisplayStyle.None;
                    if (_badges.TryGetValue(body.Id, out Label hiddenBadge))
                        hiddenBadge.style.display = DisplayStyle.None;
                    continue;
                }
                bool highlighted = IsHighlighted(body.Id);
                label.style.opacity = _moveStarts != null ? GetPresence(body.Id) : StyleKeyword.Null;
                if (_badges.TryGetValue(body.Id, out Label badge))
                    PlaceBadge(badge, body, item, highlighted);
                if (body.IsBox && IsBoxed(item))
                {
                    // The name is written in the box at the size of node labels; zoomed far out, only the box is drawn.
                    float fontSize = item.IsCenter ? MapModelBuilder.CenterNodeBoxFontSize : MapModelBuilder.NodeBoxFontSize;
                    bool readable = _zoom >= MinBoxTextZoom && (!IsFocused || highlighted);
                    label.style.display = readable ? DisplayStyle.Flex : DisplayStyle.None;
                    _kindLetters.TryGetValue(body.Id, out Label letter);
                    if (letter != null)
                        letter.style.display = label.style.display;
                    if (!readable)
                        continue;
                    Rect box = GetScreenBox(body);
                    label.style.left = box.xMin;
                    label.style.top = box.yMin;
                    label.style.width = box.width;
                    label.style.height = box.height;
                    label.style.fontSize = fontSize;
                    if (letter != null)
                    {
                        // The letter sits in its own square on the left; the name is centered in the rest.
                        float badgeWidth = GetKindBadgeWidth();
                        label.style.paddingLeft = badgeWidth;
                        letter.style.left = box.xMin;
                        letter.style.top = box.yMin;
                        letter.style.width = badgeWidth;
                        letter.style.height = box.height;
                        letter.style.fontSize = fontSize;
                    }
                    continue;
                }
                bool visible = item.IsCluster
                    ? GetScreenRadius(item) >= 10f || _hoveredId == item.Id
                    : showAllStars || item.IsCenter || MatchesSearch(item) || (IsFocused && highlighted);
                if (namedClusters != null && item.IsCluster && !namedClusters.Contains(item.Id))
                    visible = false;
                if (item.IsCluster && _hoveredLink != null && highlighted)
                    visible = true;
                if (IsFocused && !highlighted)
                    visible = false;

                label.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
                if (!visible)
                    continue;

                Vector2 position = ToScreen(body);
                float radius = GetScreenRadius(item);
                if (item.IsCluster)
                {
                    Rect name = GetClusterNameRect(body, item);
                    label.style.left = name.x;
                    label.style.top = name.y;
                    if (item.Assembly != null)
                    {
                        // Unity does not measure the text of a label that holds another element, here the badge.
                        label.style.width = name.width;
                        label.style.height = name.height;
                    }
                }
                else
                {
                    bool onLeft = item.NameRoom < 0f;
                    label.style.left = position.x + (onLeft ? -radius - 4f : radius + 4f);
                    label.style.top = position.y - 8f;
                    if (onLeft)
                        label.style.translate = new Translate(Length.Percent(-100f), 0f);
                }
            }
        }

        /// <summary>Centered under the nebula; the width is estimated, Unity lays the text out later.</summary>
        private Rect GetClusterNameRect(MapLayout.Body body, MapItem item)
        {
            Vector2 position = ToScreen(body);
            float width = item.Label.Length * 6.4f + MapModelBuilder.GetAssemblyBadgeRoom(item.AssemblyBadge);
            return new Rect(position.x - width * 0.5f, position.y + GetScreenRadius(item) + 4f, width, 14f);
        }

        /// <summary>The clusters whose name fits without covering another, those off screen included: panning changes nothing.</summary>
        private HashSet<string> PickClusterNames(bool starsAreNamed)
        {
            const int MaxNames = 300; // more would not be readable, nor quick to compare
            List<Rect> taken = new();
            if (starsAreNamed)
            {
                foreach (MapLayout.Body body in _layout.Bodies.Where(b => !_items[b.Id].IsCluster))
                {
                    Rect bounds = GetScreenBounds(body);
                    float room = IsBoxed(_items[body.Id]) ? 0f : _items[body.Id].Label.Length * 6.4f;
                    taken.Add(new Rect(bounds.x - (_items[body.Id].NameRoom < 0f ? room : 0f), bounds.y, bounds.width + room, bounds.height));
                }
            }
            List<MapLayout.Body> clusters = _layout.Bodies.Where(b => _items[b.Id].IsCluster && GetScreenRadius(_items[b.Id]) >= 10f)
                .OrderByDescending(b => _items[b.Id].Radius).ThenBy(b => b.Id, StringComparer.Ordinal).Take(MaxNames).ToList();
            return new HashSet<string>(MapModelBuilder.PickNames(
                clusters.Select(b => (GetClusterNameRect(b, _items[b.Id]), GetScreenBounds(b))).ToList(), taken).Select(i => clusters[i].Id));
        }

        /// <summary>"+12" at the top right of an item: links the view does not show.</summary>
        private void PlaceBadge(Label badge, MapLayout.Body body, MapItem item, bool highlighted)
        {
            bool visible = (highlighted || !IsFocused) && (_zoom >= 0.6f || item.Id == _hoveredId || item.IsCenter);
            badge.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (!visible)
                return;
            Vector2 corner;
            if (body.IsBox && IsBoxed(item))
            {
                Rect box = GetScreenBox(body);
                corner = new Vector2(box.xMax - 6f, box.yMin - 9f);
            }
            else
            {
                float radius = GetScreenRadius(item);
                corner = ToScreen(body) + new Vector2(radius * 0.5f, -radius - 11f);
            }
            badge.style.left = corner.x;
            badge.style.top = corner.y;
            badge.style.opacity = highlighted || !IsFocused ? 1f : 0.3f;
        }

        private void UpdateInfo()
        {
            if (_model == null)
            {
                _infoLabel.text = string.Empty;
                ShowCard(null);
                return;
            }
            MapZone zone = _hoveredZoneId != null ? _model.Zones.FirstOrDefault(z => z.Id == _hoveredZoneId) : null;
            MapItem hovered = _hoveredId != null && _items.TryGetValue(_hoveredId, out MapItem item) ? item : null;
            if (hovered?.Card != null)
            {
                ShowCard(hovered);
                return;
            }
            ShowCard(null);
            _infoLabel.text = hovered?.Info ?? _hoveredLink?.Info ?? zone?.Info
                ?? (_selected.Count > 1 ? Tr("map.selected", _selected.Count) : _model.Summary);
        }

        /// <summary>The card of an asset in place of the plain label, or the label again (null).</summary>
        private void ShowCard(MapItem item)
        {
            bool card = item != null;
            if (card)
                _card.Show(item);
            else
                _card.Hide();
            _card.style.display = card ? DisplayStyle.Flex : DisplayStyle.None;
            _infoLabel.style.display = card ? DisplayStyle.None : DisplayStyle.Flex;
            _infoBox.EnableInClassList("cst-graph-info--card", card);
        }

        /// <summary>Buttons over the map: clicks, hovers and the wheel stay theirs (no pan, zoom or menu).</summary>
        private void KeepPointer(VisualElement element)
        {
            element.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            element.RegisterCallback<PointerUpEvent>(evt => evt.StopPropagation());
            element.RegisterCallback<PointerMoveEvent>(evt =>
            {
                evt.StopPropagation();
                if (_draggedId == null && !_panning && _highlightTrigger == HighlightTrigger.Hover)
                    SetHovered(null, null, null);
            });
            element.RegisterCallback<WheelEvent>(evt => evt.StopPropagation());
            element.RegisterCallback<ContextualMenuPopulateEvent>(evt => evt.StopPropagation());
        }

        private void SetControlsShown(bool shown)
        {
            _controlsShown = shown;
            _helpButton.EnableInClassList("cst-graph-action--on", shown);
            _helpButton.tooltip = shown ? Tr("help.hide") : Tr("help.show");
            _controls.style.display = shown && _controls.childCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void BuildControls()
        {
            _controls.Clear();
            if (_model == null)
            {
                SetControlsShown(_controlsShown);
                return;
            }
            foreach ((string input, string action) in GetControls())
            {
                VisualElement row = new() { pickingMode = PickingMode.Ignore };
                row.AddToClassList("cst-graph-control");
                Label key = new(Tr(input)) { pickingMode = PickingMode.Ignore, enableRichText = false };
                key.AddToClassList("cst-graph-control-key");
                Label text = new(Tr(action)) { pickingMode = PickingMode.Ignore, enableRichText = false };
                text.AddToClassList("cst-graph-control-action");
                row.Add(key);
                row.Add(text);
                _controls.Add(row);
            }
            SetControlsShown(_controlsShown);
        }

        /// <summary>The model's controls, worded for the highlight trigger in use.</summary>
        private IEnumerable<(string input, string action)> GetControls()
        {
            foreach ((string input, string action) control in _model.Controls)
            {
                if (control.input == "help.pan" && Application.platform == RuntimePlatform.OSXEditor)
                {
                    yield return ("help.pan.mac", control.action);
                    continue;
                }
                if (_highlightTrigger == HighlightTrigger.Click)
                {
                    if (control.input == "help.click")
                    {
                        yield return ("help.click", "help.click.highlight");
                        yield return ("help.clear", "help.clear.action");
                        continue;
                    }
                    if (control.input == "help.hover")
                        continue;
                }
                yield return control;
            }
        }

        private void BuildLegend()
        {
            _legend.Clear();
            if (_model == null)
                return;

            // Two rows: asset kinds, then link colors.
            VisualElement kindsRow = new();
            kindsRow.AddToClassList("cst-graph-legend-row");
            foreach (NodeKind kind in _model.LegendKinds)
            {
                VisualElement entry = new();
                entry.AddToClassList("cst-graph-legend-item");
                VisualElement dot = new();
                dot.AddToClassList("cst-graph-legend-dot");
                dot.style.backgroundColor = ConstellationPalette.GetNodeColor(kind);
                entry.Add(dot);
                entry.Add(new Label(TrEnum(kind)));
                kindsRow.Add(entry);
            }
            foreach ((CodeTypeKind kind, Color color) in GetCodeKindsShown())
                kindsRow.Add(CreateCodeKindEntry(kind, color));
            if (_model.ShowBuildStatus && _model.Items.Any(i => i.Build.Known && !i.Build.Included))
            {
                VisualElement entry = new();
                entry.AddToClassList("cst-graph-legend-item");
                VisualElement marker = new() { style = { width = 9, height = 9, marginRight = 4 } };
                marker.generateVisualContent += context =>
                    DashedCircle(context.painter2D, marker.contentRect.center, 3.5f, NotInBuildColor, 1f);
                entry.Add(marker);
                entry.Add(new Label(Tr("build.excluded")));
                kindsRow.Add(entry);
            }
            if (_model.Items.Any(i => i.HiddenLinks > 0))
            {
                VisualElement entry = new();
                entry.AddToClassList("cst-graph-legend-item");
                Label sample = new("+n");
                sample.AddToClassList("cst-graph-badge");
                sample.AddToClassList("cst-graph-badge--legend");
                entry.Add(sample);
                entry.Add(new Label(Tr("legend.hidden_links")));
                kindsRow.Add(entry);
            }
            if (kindsRow.childCount > 0)
                _legend.Add(kindsRow);

            // Link colors, for the kinds actually drawn.
            EdgeKind present = EdgeKind.None;
            bool declared = false;
            foreach (MapLink link in _model.Links)
            {
                if (link.Declared)
                    declared = true;
                else
                    present |= link.Kinds & _model.VisibleKinds;
            }
            if (present == EdgeKind.None && !declared)
            {
                IgnorePointer(_legend);
                return;
            }

            VisualElement linksRow = new();
            linksRow.AddToClassList("cst-graph-legend-row");
            foreach (EdgeKind kind in ConstellationPalette.Split(present))
                linksRow.Add(CreateLinkEntry(ConstellationPalette.ForMap(ConstellationPalette.GetKindColor(kind)), ConstellationPalette.GetKindLabel(kind)));
            if (declared)
                linksRow.Add(CreateLinkEntry(ConstellationPalette.Assembly, Tr("legend.declared_unused")));
            if (_model.Links.Any(l => l.BreaksRule))
                linksRow.Add(CreateLinkEntry(ConstellationPalette.BrokenRule, Tr("legend.breaks_rule")));
            if (_model.ShowsCuts)
                linksRow.Add(CreateLinkEntry(ConstellationPalette.BrokenRule, Tr("legend.to_cut")));
            _legend.Add(linksRow);
            IgnorePointer(_legend);
        }

        /// <summary>The legend is drawn over the map: it must not catch clicks, hovers or wheel events.</summary>
        private static void IgnorePointer(VisualElement root) =>
            root.Query<VisualElement>().ForEach(element => element.pickingMode = PickingMode.Ignore);

        /// <summary>Kinds of code types on the map, in a fixed order, with the color of the first one met.</summary>
        private List<(CodeTypeKind kind, Color color)> GetCodeKindsShown()
        {
            Dictionary<CodeTypeKind, Color> colors = new Dictionary<CodeTypeKind, Color>();
            foreach (MapItem item in _model.Items)
            {
                if (item.Node?.IsCodeType == true && !colors.ContainsKey(item.Node.CodeType))
                    colors[item.Node.CodeType] = item.Color;
            }
            List<(CodeTypeKind, Color)> shown = new List<(CodeTypeKind, Color)>();
            foreach (CodeTypeKind kind in CodeTypeGlyph.Kinds)
            {
                if (colors.TryGetValue(kind, out Color color))
                    shown.Add((kind, color));
            }
            return shown;
        }

        /// <summary>Legend entry of a code kind: its shape (round nodes) or its letter (boxes).</summary>
        private VisualElement CreateCodeKindEntry(CodeTypeKind kind, Color color)
        {
            VisualElement entry = new();
            entry.AddToClassList("cst-graph-legend-item");
            if (_model.NodeStyle == NodeStyle.Boxes)
            {
                Label letter = new(CodeTypeGlyph.GetLetter(kind));
                letter.AddToClassList("cst-graph-legend-letter");
                letter.style.backgroundColor = new Color(color.r, color.g, color.b, 0.55f);
                entry.Add(letter);
            }
            else
            {
                VisualElement marker = new() { style = { width = 11, height = 11, marginRight = 4 } };
                marker.generateVisualContent += context =>
                    CodeTypeGlyph.Draw(context.painter2D, marker.contentRect.center, 3.5f, kind, CodeTypeTraits.None, color);
                entry.Add(marker);
            }
            entry.Add(new Label(CodeTypeGlyph.GetLabel(kind)));
            return entry;
        }

        private static VisualElement CreateLinkEntry(Color color, string label)
        {
            VisualElement entry = new();
            entry.AddToClassList("cst-graph-legend-item");
            VisualElement line = new();
            line.AddToClassList("cst-graph-legend-line");
            line.style.backgroundColor = color;
            entry.Add(line);
            entry.Add(new Label(label));
            return entry;
        }
    }
}
