using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Constellation.Editor.Core;
using Constellation.Editor.Index;
using UnityEngine;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.UI
{
    /// <summary>Turns a neighborhood (local mode) or a project map (global mode) into something a <see cref="StarMapView"/> draws.</summary>
    public static class MapModelBuilder
    {
        /// <summary>Controls of both views, before those of each; the view translates them.</summary>
        private static readonly (string input, string action)[] CommonControls =
        {
            ("help.wheel", "help.wheel.action"),
            ("help.pan", "help.pan.action"),
            ("help.drag", "help.drag.action"),
            ("help.drag_item", "help.drag_item.action"),
            ("help.shift_click", "help.shift_click.action"),
            ("help.click", "help.click.ping"),
        };

        // ---------- Local mode ----------

        /// <param name="saved">Saved positions and pins to restore, or null.</param>
        /// <param name="assemblyOf">Assembly of a script (null for other assets), shown in its details.</param>
        public static (MapModel model, ForceLayout layout) FromNeighborhood(Neighborhood neighborhood,
            IReadOnlyDictionary<string, SavedPosition> saved = null, Func<Node, string> assemblyOf = null,
            NodeStyle nodeStyle = NodeStyle.Circles, Func<Node, BuildStatus> buildStatusOf = null, bool physics = true,
            IReadOnlyDictionary<Edge, ArchitectureRule> violations = null)
        {
            MapModel model = new() { NodeStyle = nodeStyle };
            Dictionary<string, int> degree = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Edge edge in neighborhood.Edges)
            {
                degree[edge.SourceId] = degree.TryGetValue(edge.SourceId, out int a) ? a + 1 : 1;
                degree[edge.TargetId] = degree.TryGetValue(edge.TargetId, out int b) ? b + 1 : 1;
            }

            foreach (Node node in neighborhood.Nodes)
            {
                bool isCenter = node == neighborhood.Center;
                int outgoing = neighborhood.Edges.Count(e => e.SourceId == node.Id);
                int incoming = neighborhood.Edges.Count(e => e.TargetId == node.Id);
                int hidden = neighborhood.GetHiddenLinks(node.Id);
                BuildStatus build = buildStatusOf?.Invoke(node) ?? BuildStatus.Unknown;
                string info = DescribeNode(node, assemblyOf) + "\n" + Tr("info.uses_in_view", outgoing, incoming);
                if (hidden > 0)
                    info += "\n" + (hidden == 1 ? Tr("info.hidden_link") : Tr("info.hidden_links", hidden)) + (isCenter ? string.Empty : " · " + Tr("info.recenter_hint"));
                if (build.Known)
                    info += "\n" + (build.Included ? Tr("build.included") : Tr("build.excluded")) + ": " + build.Reason;
                model.Items.Add(new MapItem
                {
                    Id = node.Id,
                    Label = node.Name,
                    Node = node,
                    Color = ConstellationPalette.GetNodeColor(node.Kind),
                    Radius = GetStarRadius(degree.GetValueOrDefault(node.Id, 0)) + (isCenter ? 4f : 0f),
                    IsCenter = isCenter,
                    Faded = IsFaded(node),
                    Group = assemblyOf?.Invoke(node),
                    Info = info,
                    DocSummary = GetDocSummary(node),
                    Card = CreateCard(node, assemblyOf, outgoing, incoming, hidden, isCenter, false, build),
                    Depth = neighborhood.GetDepth(node.Id),
                    Side = neighborhood.GetSide(node.Id),
                    HiddenLinks = hidden,
                    Build = build,
                });
            }
            Dictionary<string, Node> nodesById = neighborhood.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            foreach (Edge edge in neighborhood.Edges)
            {
                ArchitectureRule broken = null;
                violations?.TryGetValue(edge, out broken);
                model.Links.Add(new MapLink
                {
                    From = edge.SourceId,
                    To = edge.TargetId,
                    Kinds = edge.Kinds,
                    Info = DescribeLink(NameOf(edge.SourceId), NameOf(edge.TargetId), edge.Kinds, 1, new[] { edge }, NameOf)
                        + (broken != null ? "\n" + Tr("info.breaks_rule", broken) : string.Empty),
                    BreaksRule = broken != null,
                });
            }

            model.Summary = Tr("map.summary.constellation", neighborhood.Center.Name, neighborhood.Nodes.Count, neighborhood.Edges.Count)
                + (neighborhood.Truncated ? " " + Tr("map.summary.truncated") : string.Empty);
            model.Controls.AddRange(CommonControls);
            model.Controls.Add(("help.double_click", "help.double_click.recenter"));
            model.Controls.Add(("help.hover", "help.hover.action"));
            model.Controls.Add(("help.frame", "help.frame.action"));
            model.LegendKinds.AddRange(neighborhood.Nodes.Select(n => n.Kind).Distinct().OrderBy(k => k));
            Dictionary<string, MapItem> itemsById = model.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
            ForceLayout layout = new(neighborhood, box: id => GetNodeBox(model, itemsById[id]));
            int restored = layout.Restore(saved);
            layout.SetAlpha(GetStartAlpha(restored, layout.Bodies.Count - 1));
            if (!physics)
            {
                // Dependents on the left, their names too: links then reach the items on their other side.
                int LayerOf(string id) =>
                    neighborhood.GetSide(id) == LinkDirection.Dependents ? -neighborhood.GetDepth(id) : neighborhood.GetDepth(id);
                ReserveNames(model, item => LayerOf(item.Id) < 0);
                if (!FreezeSaved(layout, saved))
                {
                    StaticLayout.ArrangeLayers(layout, id => GetFootprint(model, itemsById[id]),
                        model.Links.Select(l => (l.From, l.To)), LayerOf);
                    model.Rearranged = true;
                }
                BendLinks(model, layout);
            }
            return (model, layout);
            string NameOf(string id) => nodesById.TryGetValue(id, out Node node) ? node.Name : id;
        }

        // ---------- Without physics ----------

        /// <summary>
        /// Same items as in the saved layout: it is shown as it was left, moved items included. Otherwise false, and
        /// everything is placed again, so that new items never land on others.
        /// </summary>
        private static bool FreezeSaved(ForceLayout layout, IReadOnlyDictionary<string, SavedPosition> saved)
        {
            layout.Frozen = saved != null && saved.Count == layout.Bodies.Count && layout.Bodies.All(b => saved.ContainsKey(b.Id));
            return layout.Frozen;
        }

        /// <summary>Curves the links around the items where they are now. Only without physics: names have their room then.</summary>
        public static void BendLinks(MapModel model, ForceLayout layout)
        {
            Dictionary<string, MapItem> itemsById = model.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
            float[] bends = LinkCurves.Choose(layout, id => GetFootprint(model, itemsById[id]), model.Links.Select(l => (l.From, l.To)).ToList());
            for (int i = 0; i < bends.Length; i++)
                model.Links[i].Bend = bends[i];
        }

        private static void ReserveNames(MapModel model, Func<MapItem, bool> onLeft = null)
        {
            foreach (MapItem item in model.Items)
            {
                if (item.IsCluster || model.NodeStyle == NodeStyle.Boxes)
                    continue; // named below, or inside
                float font = item.IsCenter ? CenterNodeBoxFontSize : NodeBoxFontSize;
                float width = (item.Label?.Length ?? 0) * font * 0.62f + 4f;
                item.NameRoom = onLeft?.Invoke(item) == true ? -width : width;
            }
        }

        /// <summary>Room an item takes at zoom 1, with its name.</summary>
        private static Footprint GetFootprint(MapModel model, MapItem item)
        {
            if (GetNodeBox(model, item) is (float halfWidth, float halfHeight))
                return new Footprint(halfWidth, halfWidth, halfHeight, halfHeight);
            if (item.IsCluster)
            {
                float radius = GetClusterDrawnRadius(item.Radius);
                float half = Mathf.Max(radius, item.Label.Length * 3.2f + GetAssemblyBadgeRoom(item.AssemblyBadge) * 0.5f);
                return new Footprint(half, half, radius, radius + 18f);
            }
            float height = Mathf.Max(item.Radius, 8f);
            return new Footprint(item.Radius + Mathf.Max(-item.NameRoom, 0f), item.Radius + Mathf.Max(item.NameRoom, 0f), height, height);
        }

        // ---------- Global mode ----------

        /// <summary>
        /// Indexes of the items whose name can be written without covering another item, another name or what is
        /// <paramref name="taken"/>; the first ones have priority.
        /// </summary>
        public static List<int> PickNames(IReadOnlyList<(Rect name, Rect item)> items, IEnumerable<Rect> taken)
        {
            List<Rect> used = new(taken);
            List<int> picked = new();
            for (int i = 0; i < items.Count; i++)
            {
                Rect name = items[i].name;
                if (used.Any(name.Overlaps) || items.Where((_, other) => other != i).Any(o => name.Overlaps(o.item)))
                    continue;
                used.Add(name);
                picked.Add(i);
            }
            return picked;
        }

        /// <summary>World radius of a cluster holding <paramref name="count"/> assets.</summary>
        public static float GetClusterRadius(int count) => 16f + Mathf.Sqrt(count) * 5f;

        /// <summary>
        /// Radius a cluster takes as drawn at zoom 1: its disc and its composition ring (the faint haze around may
        /// overlap a neighbor's).
        /// </summary>
        public static float GetClusterDrawnRadius(float radius) => radius + Mathf.Clamp(radius * 0.08f, 1.5f, 5f);

        /// <summary>Room kept around a cluster in the layout, beyond its ring: for its name and a margin.</summary>
        public const float ClusterPadding = 10f;

        /// <param name="expanded">Expanded folder and kind-group ids.</param>
        /// <param name="edgeFilter">Links to aggregate (null: all).</param>
        /// <param name="previousPositions">Positions (and pins) from the previous or saved layout, to keep the map stable.</param>
        /// <param name="assemblyOf">Assembly of a script (null for other assets), shown in its details.</param>
        /// <param name="grouping">How the map's groups are organized (folders, assemblies or namespaces), for labels and texts.</param>
        /// <param name="declaredReferences">Assembly references (from, to) drawn dashed when no observed link already joins them.</param>
        /// <param name="violations">Links that break an architecture rule, drawn red; null when there is none.</param>
        /// <param name="physics">False: every item is placed at once, without simulation (see <see cref="StaticLayout"/>).</param>
        /// <param name="zones">Outline open groups as zones, and keep their members together in the layout.</param>
        public static (MapModel model, ForceLayout layout) FromProjectMap(ProjectMap map, ICollection<string> expanded,
            Func<Edge, bool> edgeFilter, IReadOnlyDictionary<string, SavedPosition> previousPositions, bool highlightUnused,
            Func<Node, string> assemblyOf = null, MapGrouping grouping = MapGrouping.Folders,
            IEnumerable<(string from, string to)> declaredReferences = null, bool zones = false,
            NodeStyle nodeStyle = NodeStyle.Circles, IReadOnlyDictionary<string, string> assemblyFolders = null,
            bool physics = true, IReadOnlyDictionary<Edge, ArchitectureRule> violations = null)
        {
            List<ProjectMap.Item> visible = map.GetVisibleItems(expanded);
            List<ProjectMap.Link> links = map.AggregateLinks(visible, edgeFilter, violations != null ? violations.ContainsKey : null);
            Dictionary<string, int> degree = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ProjectMap.Link link in links)
            {
                degree[link.From] = degree.TryGetValue(link.From, out int a) ? a + 1 : 1;
                degree[link.To] = degree.TryGetValue(link.To, out int b) ? b + 1 : 1;
            }

            MapModel model = new() { HighlightUnused = highlightUnused, NodeStyle = nodeStyle };
            foreach (ProjectMap.Item item in visible)
            {
                if (item.Type == ProjectMap.ItemType.Star)
                {
                    Node node = item.Node;
                    bool unused = map.IsUnused(node.Id);
                    model.Items.Add(new MapItem
                    {
                        Id = item.Id,
                        Label = node.Name,
                        Node = node,
                        Tag = item,
                        Color = ConstellationPalette.GetNodeColor(node.Kind),
                        Radius = GetStarRadius(degree.GetValueOrDefault(item.Id, 0)),
                        Faded = IsFaded(node),
                        Group = assemblyOf?.Invoke(node),
                        UnusedFraction = unused ? 1f : 0f,
                        Info = DescribeNode(node, assemblyOf) + (unused ? "\n" + Tr("info.unused") : string.Empty)
,
                        DocSummary = GetDocSummary(node),
                        Card = CreateCard(node, assemblyOf, null, null, 0, false, unused, BuildStatus.Unknown),
                    });
                    continue;
                }

                bool isGroup = item.Type == ProjectMap.ItemType.KindGroup;
                string name = isGroup ? $"{TrEnum(item.GroupKind)} ({TranslateName(item.Folder.Name)})" : TranslateName(item.Folder.Name);
                NodeKind dominant = item.Composition.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key;
                model.Items.Add(new MapItem
                {
                    Id = item.Id,
                    Label = $"{name} ({item.Count})",
                    Tag = item,
                    IsCluster = true,
                    Color = Color.Lerp(ConstellationPalette.GetNodeColor(dominant), ConstellationPalette.Ink, 0.25f),
                    Radius = GetClusterRadius(item.Count),
                    Composition = item.Composition
                        .OrderByDescending(p => p.Value).ThenBy(p => p.Key)
                        .Select(p => (ConstellationPalette.GetNodeColor(p.Key), (float)p.Value / item.Count))
                        .ToList(),
                    UnusedFraction = item.Count > 0 ? (float)item.UnusedCount / item.Count : 0f,
                    Group = grouping == MapGrouping.Assemblies ? GetTopLevel(item.Folder.Path) : null,
                    Info = DescribeCluster(item, isGroup, grouping),
                    Assembly = !isGroup && grouping == MapGrouping.Folders && assemblyFolders != null
                        && assemblyFolders.TryGetValue(item.Folder.Path, out string assembly) ? assembly : null,
                });
                if (model.Items[model.Items.Count - 1].Assembly is string defined)
                {
                    model.Items[model.Items.Count - 1].AssemblyBadge = GetAssemblyBadge(defined, item.Folder.Name);
                    model.Items[model.Items.Count - 1].Info += "\n" + Tr("info.assembly_definition", defined);
                }
            }
            Dictionary<string, string> labels = model.Items.ToDictionary(i => i.Id, i => i.Node != null ? i.Node.Name : i.Label, StringComparer.Ordinal);
            foreach (ProjectMap.Link link in links)
            {
                model.Links.Add(new MapLink
                {
                    From = link.From,
                    To = link.To,
                    Kinds = link.Kinds,
                    Count = link.Count,
                    Info = DescribeLink(labels[link.From], labels[link.To], link.Kinds, link.Count, link.Samples,
                        id => map.Graph.TryGetNode(id, out Node node) ? node.Name : id)
                        + (link.Violations == 0 ? string.Empty
                            : "\n" + (link.Violations == 1 ? Tr("info.link_breaks_rule") : Tr("info.links_break_rule", link.Violations)) + $": {violations[link.FirstViolation]}"),
                    BreaksRule = link.Violations > 0,
                });
            }

            int declared = 0;
            if (declaredReferences != null)
            {
                HashSet<string> visibleIds = new HashSet<string>(visible.Select(i => i.Id), StringComparer.Ordinal);
                HashSet<(string, string)> observed = new HashSet<(string, string)>(links.Select(l => (l.From, l.To)));
                foreach ((string from, string to) in declaredReferences)
                {
                    string fromId = ProjectMap.FolderPrefix + from;
                    string toId = ProjectMap.FolderPrefix + to;
                    if (fromId == toId || !visibleIds.Contains(fromId) || !visibleIds.Contains(toId) || observed.Contains((fromId, toId)))
                        continue;
                    model.Links.Add(new MapLink
                    {
                        From = fromId,
                        To = toId,
                        Declared = true,
                        Info = $"{from} → {to}\n" + Tr("info.declared_reference"),
                    });
                    declared++;
                }
            }

            int clusters = model.Items.Count(i => i.IsCluster);
            model.Summary = grouping == MapGrouping.Namespaces
                ? Tr("map.summary.namespaces", map.AssetCount, map.FolderCount, clusters, model.Items.Count - clusters, links.Count)
                : grouping == MapGrouping.Assemblies
                ? Tr("map.summary.assemblies", map.AssetCount, map.Root.Children.Count, clusters, model.Items.Count - clusters, links.Count)
                  + (declared > 0 ? ", " + Tr("map.summary.declared_unused", declared) : string.Empty)
                : Tr("map.summary.project", map.AssetCount, map.FolderCount, clusters, model.Items.Count - clusters, links.Count);
            model.Controls.AddRange(CommonControls);
            model.Controls.Add(("help.double_click", "help.double_click.open"));
            if (zones)
                model.Controls.Add(("help.double_click_zone", "help.double_click_zone.action"));
            model.Controls.Add(("help.hover", "help.hover.action"));
            model.Controls.Add(("help.right_click", "help.right_click.action"));
            model.Controls.Add(("help.frame", "help.frame.action"));
            if (zones)
                AddZones(model, map, expanded, visible, grouping, grouping == MapGrouping.Folders ? assemblyFolders : null);
            model.LegendKinds.AddRange(map.Root.Composition.Keys.OrderBy(k => k));

            // Search on a cluster: does it contain a matching asset?
            model.Matches = (mapItem, text) =>
            {
                if (mapItem.Label != null && mapItem.Label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (!(mapItem.Tag is ProjectMap.Item item) || item.Type == ProjectMap.ItemType.Star)
                    return false;
                return EnumerateAssets(item).Any(n => n.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
            };

            Dictionary<string, MapItem> itemsById = model.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
            ForceLayout layout = new(
                model.Items.Select(i => i.Id).ToList(),
                model.Links.Select(l => (l.From, l.To)),
                // A cluster takes its disc and ring, plus room around for its name written below.
                size: id => itemsById[id].IsCluster ? GetClusterDrawnRadius(itemsById[id].Radius) + ClusterPadding : 6f,
                box: id => GetNodeBox(model, itemsById[id]),
                initialPosition: id => GetInitialPosition(map, (ProjectMap.Item)itemsById[id].Tag, previousPositions));
            if (!physics)
            {
                ReserveNames(model);
                if (!FreezeSaved(layout, previousPositions))
                {
                    StaticLayout.Arrange(layout, id => GetFootprint(model, itemsById[id]), model.Links.Select(l => (l.From, l.To)),
                        model.Zones.Select(z => new LayoutGroup(z.Id, z.ParentId, z.MemberIds, GetZoneLabelSize(z.Label, z.AssemblyBadge).width)).ToList());
                    model.Rearranged = true;
                }
                BendLinks(model, layout);
                return (model, layout);
            }
            int known = 0;
            if (previousPositions != null)
            {
                foreach (ForceLayout.Body body in layout.Bodies)
                {
                    if (!previousPositions.TryGetValue(body.Id, out SavedPosition previous))
                        continue;
                    known++;
                    if (previous.Pinned)
                        body.Pinned = true;
                }
                layout.SetAlpha(GetStartAlpha(known, layout.Bodies.Count));
            }
            if (model.Zones.Count > 0)
            {
                // Zone names take no room: drawn as tabs on the outlines, they would otherwise stretch the zones.
                layout.SetGroups(model.Zones.Select(z => new LayoutGroup(z.Id, z.ParentId, z.MemberIds)));
                // A new map starts zone by zone: mixed groups would jam before they separate.
                if (GetStartAlpha(known, layout.Bodies.Count) >= 1f)
                    layout.ArrangeByGroups();
            }
            return (model, layout);
        }

        /// <summary>
        /// One zone per open group, around the visible items it contains, even when it holds every visible item
        /// (a single assembly, a namespace shared by all scripts, the folder of all scripts…).
        /// </summary>
        private static void AddZones(MapModel model, ProjectMap map, ICollection<string> expanded,
            List<ProjectMap.Item> visible, MapGrouping grouping, IReadOnlyDictionary<string, string> assemblyFolders)
        {
            List<ProjectMap.Folder> open = map.GetOpenFolders(expanded);
            if (open.Count == 0)
                return;

            Dictionary<ProjectMap.Folder, List<string>> members = open.ToDictionary(f => f, _ => new List<string>());
            foreach (ProjectMap.Item item in visible)
            {
                for (ProjectMap.Folder folder = item.Parent; folder != null && folder != map.Root; folder = folder.Parent)
                {
                    if (members.TryGetValue(folder, out List<string> list))
                        list.Add(item.Id);
                }
            }

            Dictionary<ProjectMap.Folder, MapZone> zones = new Dictionary<ProjectMap.Folder, MapZone>();
            foreach (ProjectMap.Folder folder in open) // parents come before their children
            {
                List<string> ids = members[folder];
                if (ids.Count == 0)
                    continue;

                MapZone parent = null;
                for (ProjectMap.Folder up = folder.Parent; up != null && parent == null; up = up.Parent)
                    zones.TryGetValue(up, out parent);

                uint hash = ForceLayout.StableHash(folder.Path);
                MapZone zone = new()
                {
                    Id = folder.ItemId,
                    Label = GetGroupName(folder, grouping),
                    Color = ConstellationPalette.ForMap(Color.HSVToRGB((hash % 360) / 360f, 0.45f, 0.95f)),
                    Depth = parent != null ? parent.Depth + 1 : 0,
                    ParentId = parent?.Id,
                    MemberIds = ids,
                    Tag = folder,
                    Info = GetGroupTitle(folder, grouping) + "\n"
                        + (grouping == MapGrouping.Folders ? Tr("count.assets", folder.TotalCount) : Tr("count.scripts", folder.TotalCount))
                        + (folder.UnusedCount > 0 ? " · " + Tr("count.unused", folder.UnusedCount) : string.Empty)
                        + " · " + Tr("info.collapse_hint"),
                };
                if (assemblyFolders != null && assemblyFolders.TryGetValue(folder.Path, out string assembly))
                {
                    zone.Assembly = assembly;
                    zone.AssemblyBadge = GetAssemblyBadge(assembly, folder.Name);
                    zone.Info += "\n" + Tr("info.assembly_definition_zone", assembly);
                }
                zones[folder] = zone;
                model.Zones.Add(zone);
            }

            // Deepest subzone below each zone, children being processed before their parents.
            Dictionary<string, MapZone> byId = model.Zones.ToDictionary(z => z.Id, StringComparer.Ordinal);
            for (int i = model.Zones.Count - 1; i >= 0; i--)
            {
                MapZone zone = model.Zones[i];
                if (zone.ParentId != null && byId.TryGetValue(zone.ParentId, out MapZone parent))
                    parent.NestedLevels = Math.Max(parent.NestedLevels, zone.NestedLevels + 1);
            }
        }

        /// <summary>Font size of the names written in node boxes, in pixels: that of node labels (.cst-graph-label, --center).</summary>
        public const float NodeBoxFontSize = 10f;

        public const float CenterNodeBoxFontSize = 12f;

        /// <summary>
        /// Size of the box of an asset drawn as a box (<see cref="NodeStyle.Boxes"/>), in world units: its name fits
        /// at zoom 1. Clusters stay round (their size tells how many assets they hold).
        /// </summary>
        public static (float width, float height) GetNodeBoxSize(string label, bool isCenter, bool kindBadge = false)
        {
            float font = isCenter ? CenterNodeBoxFontSize : NodeBoxFontSize;
            return ((label?.Length ?? 0) * font * (isCenter ? 0.62f : 0.58f) + 14f + (kindBadge ? KindBadgeWidth : 0f), font + 8f);
        }

        /// <summary>Room taken, on the left of a code type's box, by the letter of its kind (C, I, S, R, E, D).</summary>
        public const float KindBadgeWidth = 14f;

        private static (float halfWidth, float halfHeight)? GetNodeBox(MapModel model, MapItem item)
        {
            if (model.NodeStyle != NodeStyle.Boxes || item.IsCluster)
                return null;
            (float width, float height) = GetNodeBoxSize(item.Label, item.IsCenter, item.Node?.IsCodeType == true);
            return (width * 0.5f, height * 0.5f);
        }

        /// <summary>Font size of zone labels, in pixels: the size of node labels (.cst-graph-label), whatever the zoom.</summary>
        public const float ZoneLabelFontSize = 10f;

        /// <summary>Size of a zone's label (a tab on its outline) in pixels; with room for the badge of an assembly folder.</summary>
        public static (float width, float height) GetZoneLabelSize(string label, string assemblyBadge = null) =>
            ((label?.Length ?? 0) * ZoneLabelFontSize * 0.6f + 8f + GetAssemblyBadgeRoom(assemblyBadge), ZoneLabelFontSize + 4f);

        /// <summary>
        /// Badge of a folder holding an .asmdef: the name of the assembly ("Game.Runtime" on the folder "Scripts"), or
        /// just "asm" when the assembly is named after its folder ("Core" in "Core").
        /// </summary>
        public static string GetAssemblyBadge(string assembly, string folderName) =>
            string.Equals(assembly, folderName, StringComparison.OrdinalIgnoreCase) ? "asm" : assembly;

        /// <summary>Font size of the assembly badge, in pixels.</summary>
        public const float AssemblyBadgeFontSize = 8f;

        /// <summary>Width of an assembly badge, in pixels (0 without badge).</summary>
        public static float GetAssemblyBadgeWidth(string badge) =>
            string.IsNullOrEmpty(badge) ? 0f : badge.Length * AssemblyBadgeFontSize * 0.62f + 6f;

        /// <summary>Room the badge takes at the start of a label: its width and a gap.</summary>
        public static float GetAssemblyBadgeRoom(string badge) => badge == null ? 0f : GetAssemblyBadgeWidth(badge) + 4f;

        /// <summary>Name of a group in the language of the interface: only those the tool gives are translated.</summary>
        public static string TranslateName(string name) => name switch
        {
            ProjectMap.RootFolder => Tr("group.root"),
            ProjectMap.UnresolvedFolder => Tr("group.unresolved"),
            CodeNamespaces.GlobalNamespace => Tr("group.global_namespace"),
            CodeNamespaces.Unresolved => Tr("group.class_not_resolved"),
            ScriptAssemblies.NoAssembly => Tr("group.no_assembly"),
            _ => name,
        };

        /// <summary>Short name of a group: folder name, assembly name, or last part of a namespace.</summary>
        public static string GetGroupName(ProjectMap.Folder folder, MapGrouping grouping) => TranslateName(folder.Name);

        /// <summary>Full name of a group, as shown in its description.</summary>
        public static string GetGroupTitle(ProjectMap.Folder folder, MapGrouping grouping)
        {
            bool topLevel = folder.Parent?.Parent == null;
            switch (grouping)
            {
                case MapGrouping.Assemblies:
                    return topLevel ? Tr("info.assembly_group", TranslateName(folder.Path)) : TranslateName(folder.Path);
                case MapGrouping.Namespaces:
                    return folder.Path.StartsWith("(", StringComparison.Ordinal)
                        ? TranslateName(folder.Path)
                        : Tr("info.namespace_group", CodeNamespaces.FromGroupPath(folder.Path));
                default:
                    return TranslateName(folder.Path);
            }
        }

        /// <summary>
        /// Where a new item appears: where it was, else where its parent cluster was (with a stable jitter),
        /// else at the centroid of its former children (when collapsing), else the default spiral.
        /// </summary>
        private static (float x, float y)? GetInitialPosition(ProjectMap map, ProjectMap.Item item,
            IReadOnlyDictionary<string, SavedPosition> previous)
        {
            if (previous == null || previous.Count == 0)
                return null;
            if (previous.TryGetValue(item.Id, out SavedPosition same))
                return (same.X, same.Y);

            uint hash = ForceLayout.StableHash(item.Id);
            float angle = (hash & 0xFFFF) / 65535f * Mathf.PI * 2f;
            float distance = 10f + (hash >> 16) % 40;
            Vector2 jitter = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * distance;

            // Kind group or star that came out of a kind group.
            if (item.Node != null && previous.TryGetValue(ProjectMap.GetKindGroupId(item.Folder, item.Node.Kind), out SavedPosition group))
                return (group.X + jitter.x, group.Y + jitter.y);
            for (ProjectMap.Folder folder = item.Parent; folder != null && folder != map.Root; folder = folder.Parent)
            {
                if (previous.TryGetValue(folder.ItemId, out SavedPosition parent))
                    return (parent.X + jitter.x, parent.Y + jitter.y);
            }

            // Collapsed: centroid of what was shown inside.
            if (item.Folder != null && item.Type == ProjectMap.ItemType.Folder)
            {
                string prefix = item.Folder.Path + "/";
                Vector2 sum = Vector2.zero;
                int count = 0;
                foreach (KeyValuePair<string, SavedPosition> pair in previous)
                {
                    // Group path of what was shown: a folder cluster, or the group holding a star.
                    string path = pair.Key.StartsWith(ProjectMap.FolderPrefix, StringComparison.Ordinal)
                        ? pair.Key.Substring(ProjectMap.FolderPrefix.Length)
                        : map.Graph.TryGetNode(pair.Key, out Node node) ? map.GetFolderOf(node)?.Path : null;
                    if (path != null && (path == item.Folder.Path || path.StartsWith(prefix, StringComparison.Ordinal)))
                    {
                        sum += new Vector2(pair.Value.X, pair.Value.Y);
                        count++;
                    }
                }
                if (count > 0)
                    return (sum.x / count, sum.y / count);
            }
            return (jitter.x * 4f, jitter.y * 4f);
        }

        /// <summary>Assets represented by a map item.</summary>
        public static IEnumerable<Node> EnumerateAssets(ProjectMap.Item item)
        {
            switch (item.Type)
            {
                case ProjectMap.ItemType.Star:
                    return new[] { item.Node };
                case ProjectMap.ItemType.KindGroup:
                    return item.Folder.Assets.Where(n => n.Kind == item.GroupKind);
                default:
                    return EnumerateAssets(item.Folder);
            }
        }

        private static IEnumerable<Node> EnumerateAssets(ProjectMap.Folder folder)
        {
            foreach (Node node in folder.Assets)
                yield return node;
            foreach (ProjectMap.Folder child in folder.Children)
            {
                foreach (Node node in EnumerateAssets(child))
                    yield return node;
            }
        }

        // ---------- Shared ----------

        /// <summary>Details listed under a hovered link.</summary>
        public const int MaxLinkDetails = 6;

        /// <summary>
        /// Text shown when a link is hovered: its two ends, its kinds and where it comes from. For a link aggregating
        /// several asset links (between clusters), a few of them are listed.
        /// </summary>
        /// <param name="samples">The asset links represented (all of them, or the first ones met).</param>
        /// <param name="nameOf">Name of a node from its id.</param>
        public static string DescribeLink(string from, string to, EdgeKind kinds, int count, IReadOnlyList<Edge> samples,
            Func<string, string> nameOf)
        {
            string kindNames = string.Join(", ", ConstellationPalette.Split(kinds).Select(ConstellationPalette.GetKindLabel));
            StringBuilder text = new System.Text.StringBuilder();
            text.Append(from).Append(" → ").Append(to).Append('\n');
            if (count > 1)
                text.Append(Tr("count.asset_links", count)).Append(" · ");
            text.Append(kindNames);

            List<string> lines = new List<string>();
            int total = 0;
            if (count > 1)
            {
                // Between clusters: which assets are linked.
                foreach (Edge edge in samples)
                {
                    string kind = string.Join(", ", ConstellationPalette.Split(edge.Kinds).Select(ConstellationPalette.GetKindLabel));
                    LinkDetail first = edge.Details.Count > 0 ? edge.Details[0] : null;
                    lines.Add($"{nameOf(edge.SourceId)} → {nameOf(edge.TargetId)} ({kind})" + (first != null ? ": " + first.Describe(Tr) : string.Empty));
                }
                total = count;
            }
            else if (samples.Count > 0)
            {
                // One asset link: where, inside the source, it comes from.
                Edge edge = samples[0];
                foreach (LinkDetail detail in edge.Details)
                {
                    if (lines.Count < MaxLinkDetails)
                        lines.Add(kinds == detail.Kind || ConstellationPalette.Split(kinds).Count() == 1
                            ? detail.Describe(Tr)
                            : $"{ConstellationPalette.GetKindLabel(detail.Kind)}: {detail.Describe(Tr)}");
                }
                total = edge.Details.Count + edge.DroppedDetails;
            }

            foreach (string line in lines.Take(MaxLinkDetails))
                text.Append("\n• ").Append(line);
            int more = total - Math.Min(lines.Count, MaxLinkDetails);
            if (more > 0)
                text.Append('\n').Append(Tr("count.more", more));
            return text.ToString();
        }

        /// <summary>
        /// Starting temperature: a layout whose positions are mostly known (restored, or expanding one cluster)
        /// only needs to adjust, so it starts cool and nothing already in place jumps around.
        /// </summary>
        private static float GetStartAlpha(int known, int total)
        {
            if (total <= 0)
                return 1f;
            float fraction = (float)known / total;
            return fraction >= 0.8f ? 0.1f : fraction >= 0.3f ? 0.4f : 1f;
        }

        private static float GetStarRadius(int degree) => 3.5f + Mathf.Sqrt(degree) * 1.6f;

        private static bool IsFaded(Node node) => !node.InScope && node.Kind != NodeKind.Missing && node.Kind != NodeKind.Settings;

        private static string DescribeNode(Node node, Func<Node, string> assemblyOf = null)
        {
            string assembly = assemblyOf?.Invoke(node);
            if (node.IsCodeType)
            {
                // "Player — class (MonoBehaviour)": the kind of type, its Unity base, its full name and file.
                string unityBase = node.TypeName != null && node.TypeName != "MonoScript" ? $" ({node.TypeName})" : string.Empty;
                string file = node.FileTypeCount > 1 ? $"{node.Path} ({Tr("info.declares_types", node.FileTypeCount)})" : node.Path;
                return $"{node.Name} — {CodeTypeNodes.Describe(node)}{unityBase}\n{node.ClassName}\n{file}"
                    + (assembly != null ? "\n" + Tr("info.assembly", assembly) : string.Empty);
            }
            string type = node.ClassName ?? node.TypeName;
            return $"{node.Name} — {TrEnum(node.Kind)}{(type != null ? $" ({type})" : string.Empty)}\n{node.Path}"
                + (assembly != null ? "\n" + Tr("info.assembly", assembly) : string.Empty);
        }

        private static NodeCard CreateCard(Node node, Func<Node, string> assemblyOf, int? uses, int? usedBy, int hidden,
            bool isCenter, bool unused, BuildStatus build)
        {
            NodeCard card = new()
            {
                Title = node.Name,
                Path = node.Path,
                Assembly = assemblyOf?.Invoke(node),
                Uses = uses,
                UsedBy = usedBy,
                HiddenLinks = hidden,
                IsCenter = isCenter,
                Unused = unused,
                Build = build,
                Summary = GetDocSummary(node),
            };
            if (node.IsCodeType)
            {
                card.Tags.Add(CodeTypeNodes.Describe(node));
                if (node.TypeName != null && node.TypeName != "MonoScript")
                    card.Tags.Add(node.TypeName);
                if (node.ClassName != null && node.ClassName != node.Name)
                    card.FullName = node.ClassName;
                if (node.FileTypeCount > 1)
                    card.PathNote = Tr("info.declares_types", node.FileTypeCount);
            }
            else
            {
                card.Tags.Add(TrEnum(node.Kind));
                string type = node.ClassName ?? node.TypeName;
                if (type != null && type != node.Kind.ToString())
                    card.Tags.Add(type);
            }
            return card;
        }

        /// <summary>Longest summary shown in the info line before it is cut.</summary>
        public const int MaxSummaryLength = 280;

        /// <summary>The doc summary of a code type, cut to <see cref="MaxSummaryLength"/>; null when none.</summary>
        internal static string GetDocSummary(Node node)
        {
            string summary = node.Summary;
            if (string.IsNullOrEmpty(summary))
                return null;
            return summary.Length > MaxSummaryLength ? summary.Substring(0, MaxSummaryLength - 1).TrimEnd() + "…" : summary;
        }

        private static string GetTopLevel(string path)
        {
            int slash = path.IndexOf('/');
            return slash < 0 ? path : path.Substring(0, slash);
        }

        private static string DescribeCluster(ProjectMap.Item item, bool isGroup, MapGrouping grouping)
        {
            string composition = string.Join(", ", item.Composition
                .OrderByDescending(p => p.Value).ThenBy(p => p.Key)
                .Take(5)
                .Select(p => $"{p.Value} {TrEnum(p.Key)}"));
            if (item.Composition.Count > 5)
                composition += ", …";
            string title = isGroup ? Tr("info.assets_in", TrEnum(item.GroupKind), TranslateName(item.Folder.Path)) : GetGroupTitle(item.Folder, grouping);
            string unused = item.UnusedCount > 0 ? " · " + Tr("count.unused", item.UnusedCount) : string.Empty;
            return $"{title}\n{Tr("count.assets", item.Count)}{unused} — {composition}";
        }
    }
}
