using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// The whole project as a folder hierarchy. Collapsed folders are shown as clusters, expanded folders
    /// show their subfolders and assets; links between visible items are aggregated. Pure C#.
    /// </summary>
    public sealed class ProjectMap
    {
        /// <summary>Above this number of direct assets, an expanded folder groups them by kind.</summary>
        public const int MaxDirectStars = 120;

        public const string FolderPrefix = "dir:";
        public const string KindGroupPrefix = "kind:";
        public const string RootFolder = "(root)";
        public const string UnresolvedFolder = "(missing or unresolved)";

        public sealed class Folder
        {
            internal Folder(string path, Folder parent)
            {
                Path = path;
                Parent = parent;
            }

            public string Path { get; }
            public Folder Parent { get; }
            public string Name => Path.Substring(Path.LastIndexOf('/') + 1);
            public string ItemId => FolderPrefix + Path;
            public List<Folder> Children { get; } = new();

            /// <summary>Assets directly in this folder.</summary>
            public List<Node> Assets { get; } = new();

            /// <summary>Assets in this folder and its subfolders, by kind.</summary>
            public Dictionary<NodeKind, int> Composition { get; } = new();

            public int TotalCount { get; internal set; }
            public int UnusedCount { get; internal set; }
        }

        public enum ItemType
        {
            Star,
            Folder,
            KindGroup,
        }

        /// <summary>Something drawn on the map: an asset, a collapsed folder, or a group of same-kind assets.</summary>
        public sealed class Item
        {
            internal Item(string id, ItemType type)
            {
                Id = id;
                Type = type;
            }

            public string Id { get; }
            public ItemType Type { get; }

            /// <summary>The asset (stars only).</summary>
            public Node Node { get; internal set; }

            /// <summary>The folder (folder clusters), or the folder holding the group (kind groups).</summary>
            public Folder Folder { get; internal set; }

            /// <summary>The kind of the grouped assets (kind groups only).</summary>
            public NodeKind GroupKind { get; internal set; }

            public int Count { get; internal set; }
            public int UnusedCount { get; internal set; }
            public IReadOnlyDictionary<NodeKind, int> Composition { get; internal set; }

            /// <summary>Folder that contains the item when shown; used to place new items near their parent.</summary>
            public Folder Parent { get; internal set; }
        }

        public sealed class Link
        {
            internal Link(string from, string to)
            {
                From = from;
                To = to;
            }

            public string From { get; }
            public string To { get; }

            /// <summary>Number of asset links aggregated into this one.</summary>
            public int Count { get; internal set; }

            public EdgeKind Kinds { get; internal set; }

            /// <summary>Asset links that break an architecture rule, and the first of them.</summary>
            public int Violations { get; internal set; }

            public Edge FirstViolation { get; internal set; }

            /// <summary>A few of the asset links aggregated into this one (the first ones met), to describe it.</summary>
            public List<Edge> Samples { get; } = new();
        }

        /// <summary>Asset links kept per aggregated link in <see cref="Link.Samples"/>.</summary>
        public const int MaxSamples = 5;

        private readonly Dictionary<string, Folder> _folders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Folder> _folderOfNode = new(StringComparer.Ordinal);
        private readonly HashSet<string> _unused;

        /// <param name="include">Assets to place on the map.</param>
        /// <param name="unusedIds">Ids of unused assets, counted per folder; may be null.</param>
        /// <param name="groupOf">
        /// Path of the group holding each asset, '/' separating levels ("Game.Runtime/Player"); by default the
        /// asset's folder (<see cref="GetFolderPath"/>). Lets the map be organized by assembly, for example.
        /// </param>
        /// <param name="only">Path of the only group to place, with its subgroups (null or empty: all of them).</param>
        public ProjectMap(DependencyGraph graph, Func<Node, bool> include, ICollection<string> unusedIds = null,
            Func<Node, string> groupOf = null, string only = null)
        {
            groupOf ??= GetFolderPath;
            Graph = graph;
            Root = new Folder(string.Empty, null);
            _unused = unusedIds != null ? new HashSet<string>(unusedIds, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);

            foreach (Node node in graph.Nodes.Where(include).OrderBy(n => n.Path, StringComparer.Ordinal))
            {
                string group = groupOf(node);
                if (!string.IsNullOrEmpty(only) && group != only && !group.StartsWith(only + "/", StringComparison.Ordinal))
                    continue;
                Folder folder = GetOrCreateFolder(group);
                folder.Assets.Add(node);
                _folderOfNode[node.Id] = folder;
                AssetCount++;

                bool isUnused = _unused.Contains(node.Id);
                for (Folder current = folder; current != null; current = current.Parent)
                {
                    current.TotalCount++;
                    current.Composition[node.Kind] = current.Composition.TryGetValue(node.Kind, out int count) ? count + 1 : 1;
                    if (isUnused)
                        current.UnusedCount++;
                }
            }

            foreach (Folder folder in _folders.Values)
                folder.Children.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            Root.Children.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));

            // The only group is shown at the top level, without the folders above it.
            if (GetFolder(only) is Folder top)
            {
                Root.Children.Clear();
                Root.Children.Add(top);
            }
        }

        public DependencyGraph Graph { get; }

        /// <summary>Invisible root; its children are "Assets", "Packages", "ProjectSettings"…</summary>
        public Folder Root { get; }

        public int AssetCount { get; }
        public int FolderCount => _folders.Count;

        public bool IsUnused(string nodeId) => _unused.Contains(nodeId);

        public Folder GetFolder(string path) => path != null && _folders.TryGetValue(path, out Folder folder) ? folder : null;

        public Folder GetFolderOf(Node node) => _folderOfNode.GetValueOrDefault(node.Id);

        public bool Contains(Node node) => _folderOfNode.ContainsKey(node.Id);

        /// <summary>
        /// Folder of an asset on the map. The types of a script file that declares several are grouped under the
        /// file, shown like a folder ("Assets/Scripts/Player.cs"); a file's only type sits in the file's folder.
        /// </summary>
        public static string GetFolderPath(Node node)
        {
            if (node.Path.StartsWith("(", StringComparison.Ordinal))
                return UnresolvedFolder;
            if (node.IsCodeType && node.FileTypeCount > 1)
                return node.Path;
            int slash = node.Path.LastIndexOf('/');
            return slash > 0 ? node.Path.Substring(0, slash) : RootFolder;
        }

        public static string GetKindGroupId(Folder folder, NodeKind kind) => $"{KindGroupPrefix}{folder.Path}#{kind}";

        /// <summary>
        /// Items to draw for a set of expanded item ids (folder ids and kind-group ids). The root is always open.
        /// </summary>
        public List<Item> GetVisibleItems(ICollection<string> expanded)
        {
            List<Item> items = new List<Item>();
            Visit(Root, expanded, items);
            return items;
        }

        /// <summary>Ids to expand for every asset to be shown on its own.</summary>
        public HashSet<string> GetAllExpanded()
        {
            HashSet<string> expanded = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                List<Item> closed = GetVisibleItems(expanded).Where(i => i.Type != ItemType.Star).ToList();
                if (closed.Count == 0)
                    return expanded;
                expanded.UnionWith(closed.Select(i => i.Id));
            }
        }

        private void Visit(Folder folder, ICollection<string> expanded, List<Item> items)
        {
            foreach (Folder child in folder.Children)
            {
                if (expanded.Contains(child.ItemId))
                {
                    Visit(child, expanded, items);
                }
                else
                {
                    items.Add(new Item(child.ItemId, ItemType.Folder)
                    {
                        Folder = child,
                        Parent = folder,
                        Count = child.TotalCount,
                        UnusedCount = child.UnusedCount,
                        Composition = child.Composition,
                    });
                }
            }

            if (folder.Assets.Count <= MaxDirectStars)
            {
                foreach (Node node in folder.Assets)
                    items.Add(CreateStar(node, folder));
                return;
            }

            foreach (IGrouping<NodeKind, Node> group in folder.Assets.GroupBy(n => n.Kind).OrderBy(g => g.Key))
            {
                string id = GetKindGroupId(folder, group.Key);
                if (expanded.Contains(id))
                {
                    foreach (Node node in group)
                        items.Add(CreateStar(node, folder));
                    continue;
                }

                items.Add(new Item(id, ItemType.KindGroup)
                {
                    Folder = folder,
                    Parent = folder,
                    GroupKind = group.Key,
                    Count = group.Count(),
                    UnusedCount = group.Count(n => _unused.Contains(n.Id)),
                    Composition = new Dictionary<NodeKind, int> { { group.Key, group.Count() } },
                });
            }
        }

        /// <summary>
        /// Folders shown open for a set of expanded item ids, parents before children (the invisible root excluded):
        /// the zones drawn around their content.
        /// </summary>
        public List<Folder> GetOpenFolders(ICollection<string> expanded)
        {
            List<Folder> folders = new List<Folder>();
            CollectOpen(Root, expanded, folders);
            return folders;
        }

        private static void CollectOpen(Folder folder, ICollection<string> expanded, List<Folder> folders)
        {
            foreach (Folder child in folder.Children)
            {
                if (!expanded.Contains(child.ItemId))
                    continue;
                folders.Add(child);
                CollectOpen(child, expanded, folders);
            }
        }

        private Item CreateStar(Node node, Folder folder) => new(node.Id, ItemType.Star)
        {
            Node = node,
            Folder = folder,
            Parent = folder,
            Count = 1,
            UnusedCount = _unused.Contains(node.Id) ? 1 : 0,
            Composition = new Dictionary<NodeKind, int> { { node.Kind, 1 } },
        };

        /// <summary>Id of the visible item that represents <paramref name="node"/>, or null if it is not on the map.</summary>
        public string GetItemIdOf(Node node, ICollection<string> visibleIds)
        {
            if (visibleIds.Contains(node.Id))
                return node.Id;
            if (!_folderOfNode.TryGetValue(node.Id, out Folder folder))
                return null;

            string groupId = GetKindGroupId(folder, node.Kind);
            if (visibleIds.Contains(groupId))
                return groupId;

            for (Folder current = folder; current != null && current != Root; current = current.Parent)
            {
                if (visibleIds.Contains(current.ItemId))
                    return current.ItemId;
            }
            return null;
        }

        /// <summary>Id of the visible cluster that holds an item (asset, folder or kind group) which is not visible itself, or null.</summary>
        public string GetHolder(string itemId, ICollection<string> visibleIds)
        {
            if (Graph.TryGetNode(itemId, out Node node))
                return GetItemIdOf(node, visibleIds);
            string path = itemId.StartsWith(FolderPrefix, StringComparison.Ordinal) ? itemId.Substring(FolderPrefix.Length)
                : itemId.StartsWith(KindGroupPrefix, StringComparison.Ordinal) ? itemId.Substring(KindGroupPrefix.Length, itemId.LastIndexOf('#') - KindGroupPrefix.Length)
                : null;
            for (Folder folder = GetFolder(path); folder != null; folder = folder.Parent)
            {
                if (visibleIds.Contains(folder.ItemId))
                    return folder.ItemId;
            }
            return null;
        }

        /// <summary>Links between visible items; links inside one item are dropped, parallel ones are merged.</summary>
        public List<Link> AggregateLinks(IEnumerable<Item> visibleItems, Func<Edge, bool> edgeFilter = null,
            Func<Edge, bool> breaksRule = null)
        {
            HashSet<string> visibleIds = new HashSet<string>(visibleItems.Select(i => i.Id), StringComparer.Ordinal);
            Dictionary<string, string> itemOfNode = new Dictionary<string, string>(StringComparer.Ordinal);

            Dictionary<(string, string), Link> links = new Dictionary<(string, string), Link>();
            foreach (Edge edge in Graph.Edges)
            {
                if (edgeFilter != null && !edgeFilter(edge))
                    continue;
                string from = ItemOf(edge.SourceId);
                string to = ItemOf(edge.TargetId);
                if (from == null || to == null || from == to)
                    continue;

                if (!links.TryGetValue((from, to), out Link link))
                    links[(from, to)] = link = new Link(from, to);
                link.Count++;
                link.Kinds |= edge.Kinds;
                if (breaksRule?.Invoke(edge) == true)
                {
                    link.Violations++;
                    link.FirstViolation ??= edge;
                }
                if (link.Samples.Count < MaxSamples)
                    link.Samples.Add(edge);
            }
            return links.Values.ToList();

            string ItemOf(string nodeId)
            {
                if (itemOfNode.TryGetValue(nodeId, out string cached))
                    return cached;
                string result = Graph.TryGetNode(nodeId, out Node node) ? GetItemIdOf(node, visibleIds) : null;
                itemOfNode[nodeId] = result;
                return result;
            }
        }

        private Folder GetOrCreateFolder(string path)
        {
            if (_folders.TryGetValue(path, out Folder folder))
                return folder;

            int slash = path.LastIndexOf('/');
            Folder parent = slash > 0 ? GetOrCreateFolder(path.Substring(0, slash)) : Root;
            folder = new Folder(path, parent);
            parent.Children.Add(folder);
            _folders[path] = folder;
            return folder;
        }
    }
}
