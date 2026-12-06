using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.UI
{
    /// <summary>Turns a neighborhood (local mode) or a project map (global mode) into something a <see cref="StarMapView"/> draws.</summary>
    public static class MapModelBuilder
    {
        private const string Help = "Wheel: zoom · Drag: pan / pin · Click: ping · Double-click: ";

        // ---------- Local mode ----------

        /// <param name="saved">Saved positions and pins to restore, or null.</param>
        /// <param name="assemblyOf">Assembly of a script (null for other assets); hovering a script highlights its assembly.</param>
        public static (MapModel model, ForceLayout layout) FromNeighborhood(Neighborhood neighborhood,
            IReadOnlyDictionary<string, SavedPosition> saved = null, Func<Node, string> assemblyOf = null)
        {
            MapModel model = new();
            var degree = new Dictionary<string, int>(StringComparer.Ordinal);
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
                model.Items.Add(new MapItem
                {
                    Id = node.Id,
                    Label = node.Name,
                    Node = node,
                    Color = ConstellationPalette.GetNodeColor(node.Kind),
                    Radius = GetStarRadius(degree.TryGetValue(node.Id, out int d) ? d : 0) + (isCenter ? 4f : 0f),
                    IsCenter = isCenter,
                    Faded = IsFaded(node),
                    Group = assemblyOf?.Invoke(node),
                    Info = DescribeNode(node, assemblyOf) + $"\nuses {outgoing} · used by {incoming} (in this view)",
                });
            }
            foreach (Edge edge in neighborhood.Edges)
                model.Links.Add(new MapLink { From = edge.SourceId, To = edge.TargetId, Kinds = edge.Kinds });

            model.Summary = $"{neighborhood.Center.Name} · {neighborhood.Nodes.Count} assets · {neighborhood.Edges.Count} links"
                + (neighborhood.Truncated ? " (truncated)" : string.Empty)
                + "\n" + Help + "recenter · F: frame";
            model.LegendKinds.AddRange(neighborhood.Nodes.Select(n => n.Kind).Distinct().OrderBy(k => k));
            ForceLayout layout = new(neighborhood);
            int restored = layout.Restore(saved);
            layout.SetAlpha(GetStartAlpha(restored, layout.Bodies.Count - 1));
            return (model, layout);
        }

        // ---------- Global mode ----------

        /// <summary>World radius of a cluster holding <paramref name="count"/> assets.</summary>
        public static float GetClusterRadius(int count) => 16f + Mathf.Sqrt(count) * 5f;

        /// <param name="expanded">Expanded folder and kind-group ids.</param>
        /// <param name="edgeFilter">Links to aggregate (null: all).</param>
        /// <param name="previousPositions">Positions (and pins) from the previous or saved layout, to keep the map stable.</param>
        /// <param name="assemblyOf">Assembly of a script (null for other assets); hovering a script highlights its assembly.</param>
        /// <param name="groupedByAssembly">The map's top-level groups are assemblies (their names are the first path level).</param>
        /// <param name="declaredReferences">Assembly references (from, to) drawn dashed when no observed link already joins them.</param>
        public static (MapModel model, ForceLayout layout) FromProjectMap(ProjectMap map, ICollection<string> expanded,
            Func<Edge, bool> edgeFilter, IReadOnlyDictionary<string, SavedPosition> previousPositions, bool highlightUnused,
            Func<Node, string> assemblyOf = null, bool groupedByAssembly = false,
            IEnumerable<(string from, string to)> declaredReferences = null)
        {
            var visible = map.GetVisibleItems(expanded);
            var links = map.AggregateLinks(visible, edgeFilter);
            var degree = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ProjectMap.Link link in links)
            {
                degree[link.From] = degree.TryGetValue(link.From, out int a) ? a + 1 : 1;
                degree[link.To] = degree.TryGetValue(link.To, out int b) ? b + 1 : 1;
            }

            MapModel model = new() { HighlightUnused = highlightUnused };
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
                        Radius = GetStarRadius(degree.TryGetValue(item.Id, out int d) ? d : 0),
                        Faded = IsFaded(node),
                        Group = assemblyOf?.Invoke(node),
                        UnusedFraction = unused ? 1f : 0f,
                        Info = DescribeNode(node, assemblyOf) + (unused ? "\nNot reachable from any root (unused)" : string.Empty),
                    });
                    continue;
                }

                bool isGroup = item.Type == ProjectMap.ItemType.KindGroup;
                string name = isGroup ? $"{item.GroupKind} ({item.Folder.Name})" : item.Folder.Name;
                NodeKind dominant = item.Composition.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key;
                model.Items.Add(new MapItem
                {
                    Id = item.Id,
                    Label = $"{name} ({item.Count})",
                    Tag = item,
                    IsCluster = true,
                    Color = Color.Lerp(ConstellationPalette.GetNodeColor(dominant), Color.white, 0.25f),
                    Radius = GetClusterRadius(item.Count),
                    Composition = item.Composition
                        .OrderByDescending(p => p.Value).ThenBy(p => p.Key)
                        .Select(p => (ConstellationPalette.GetNodeColor(p.Key), (float)p.Value / item.Count))
                        .ToList(),
                    UnusedFraction = item.Count > 0 ? (float)item.UnusedCount / item.Count : 0f,
                    Group = groupedByAssembly ? GetTopLevel(item.Folder.Path) : null,
                    Info = DescribeCluster(item, isGroup, groupedByAssembly),
                });
            }
            foreach (ProjectMap.Link link in links)
                model.Links.Add(new MapLink { From = link.From, To = link.To, Kinds = link.Kinds, Count = link.Count });

            int declared = 0;
            if (declaredReferences != null)
            {
                var visibleIds = new HashSet<string>(visible.Select(i => i.Id), StringComparer.Ordinal);
                var observed = new HashSet<(string, string)>(links.Select(l => (l.From, l.To)));
                foreach ((string from, string to) in declaredReferences)
                {
                    string fromId = ProjectMap.FolderPrefix + from;
                    string toId = ProjectMap.FolderPrefix + to;
                    if (fromId == toId || !visibleIds.Contains(fromId) || !visibleIds.Contains(toId) || observed.Contains((fromId, toId)))
                        continue;
                    model.Links.Add(new MapLink { From = fromId, To = toId, Declared = true });
                    declared++;
                }
            }

            int clusters = model.Items.Count(i => i.IsCluster);
            model.Summary = groupedByAssembly
                ? $"Assemblies · {map.AssetCount} scripts in {map.Root.Children.Count} assemblies · showing {clusters} clusters, "
                  + $"{model.Items.Count - clusters} scripts, {links.Count} links"
                  + (declared > 0 ? $", {declared} references declared but unused (dashed)" : string.Empty)
                : $"Project · {map.AssetCount} assets in {map.FolderCount} folders · showing {clusters} clusters, "
                  + $"{model.Items.Count - clusters} assets, {links.Count} links";
            model.Summary += "\n" + Help + "expand a cluster / open an asset · Hover: highlight its assembly · Right-click: menu · F: frame";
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

            var itemsById = model.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
            ForceLayout layout = new(
                model.Items.Select(i => i.Id).ToList(),
                model.Links.Select(l => (l.From, l.To)),
                size: id => itemsById[id].IsCluster ? itemsById[id].Radius : 6f,
                initialPosition: id => GetInitialPosition(map, (ProjectMap.Item)itemsById[id].Tag, previousPositions));
            if (previousPositions != null)
            {
                int known = 0;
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
            return (model, layout);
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
                foreach (var pair in previous)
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
            string type = node.ClassName ?? node.TypeName;
            string assembly = assemblyOf?.Invoke(node);
            return $"{node.Name} — {node.Kind}{(type != null ? $" ({type})" : string.Empty)}\n{node.Path}"
                + (assembly != null ? $"\nAssembly: {assembly}" : string.Empty);
        }

        private static string GetTopLevel(string path)
        {
            int slash = path.IndexOf('/');
            return slash < 0 ? path : path.Substring(0, slash);
        }

        private static string DescribeCluster(ProjectMap.Item item, bool isGroup, bool groupedByAssembly = false)
        {
            string composition = string.Join(", ", item.Composition
                .OrderByDescending(p => p.Value).ThenBy(p => p.Key)
                .Take(5)
                .Select(p => $"{p.Value} {p.Key}"));
            if (item.Composition.Count > 5)
                composition += ", …";
            string title = isGroup ? $"{item.GroupKind} assets in {item.Folder.Path}"
                : groupedByAssembly && item.Folder.Parent?.Parent == null ? $"Assembly {item.Folder.Path}"
                : item.Folder.Path;
            string unused = item.UnusedCount > 0 ? $" · {item.UnusedCount} unused" : string.Empty;
            return $"{title}\n{item.Count} assets{unused} — {composition}";
        }
    }
}
