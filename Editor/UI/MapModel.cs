using System;
using System.Collections.Generic;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.UI
{
    /// <summary>Background of the maps (values are saved: keep them).</summary>
    public enum MapTheme
    {
        /// <summary>Light or dark like the editor (the default).</summary>
        Unity = 0,
        Dark = 1,
        Light = 2,
    }

    /// <summary>What brings out an item's direct links on the map (values are saved: keep them).</summary>
    public enum HighlightTrigger
    {
        /// <summary>Passing the mouse over an item, a link or a zone.</summary>
        Hover = 0,

        /// <summary>
        /// Clicking it (the default); it stays highlighted while the mouse moves on. Clicking it again, clicking the background
        /// or Esc clears the highlight.
        /// </summary>
        Click = 1,
    }

    /// <summary>How the constellation and the project map draw assets (values are saved: keep them).</summary>
    public enum NodeStyle
    {
        /// <summary>A star (a colored dot), its name next to it.</summary>
        Circles = 0,

        /// <summary>A box in the color of the asset kind, with the name written inside.</summary>
        Boxes = 1,
    }

    /// <summary>How the project map organizes assets.</summary>
    public enum MapGrouping
    {
        /// <summary>By folder (all assets).</summary>
        Folders,

        /// <summary>By assembly, then folder inside the assembly (scripts only).</summary>
        Assemblies,

        /// <summary>By namespace, one level per namespace part (scripts only).</summary>
        Namespaces,
    }

    /// <summary>
    /// An open group of the map (expanded folder, assembly or namespace), outlined around the items it contains.
    /// </summary>
    public sealed class MapZone
    {
        public string Id;
        public string Label;
        public Color Color;

        /// <summary>Nesting level: 0 for a top-level zone.</summary>
        public int Depth;

        /// <summary>Enclosing zone, or null.</summary>
        public string ParentId;

        /// <summary>Ids of every item inside the zone (those of nested zones included).</summary>
        public List<string> MemberIds = new();

        /// <summary>Number of zones nested below this one, at the deepest (0: no subzone). Deeper zones get more padding.</summary>
        public int NestedLevels;

        /// <summary>Multi-line text shown when the zone is hovered.</summary>
        public string Info;

        /// <summary>
        /// Folder grouping: the assembly defined by an .asmdef in this folder (its scripts and those below, down to
        /// the next .asmdef, compile into it); null for an ordinary folder. Drawn with a badge and a dashed rim.
        /// </summary>
        public string Assembly;

        /// <summary>Text of the badge of an assembly folder (see <see cref="MapModelBuilder.GetAssemblyBadge"/>).</summary>
        public string AssemblyBadge;

        /// <summary>Free payload for the code that built the model (e.g. a ProjectMap folder).</summary>
        public object Tag;
    }

    /// <summary>One thing drawn on a <see cref="StarMapView"/>: a star (asset) or a nebula (cluster of assets).</summary>
    /// <summary>Details of an asset or code type, shown as a card when it is hovered.</summary>
    public sealed class NodeCard
    {
        public string Title;

        /// <summary>Tags after the title: the kind ("abstract class", "Prefab") and the Unity type ("MonoBehaviour").</summary>
        public readonly List<string> Tags = new();

        /// <summary>Full name of a code type when it says more than the title ("Game.Player+State"); else null.</summary>
        public string FullName;

        public string Path;

        /// <summary>"declares 4 types" for a type whose file declares others; else null.</summary>
        public string PathNote;

        public string Assembly;

        /// <summary>Constellation: links drawn from and to the item; null on the project map.</summary>
        public int? Uses, UsedBy;

        public int HiddenLinks;
        public bool IsCenter;
        public bool Unused;
        public BuildStatus Build;
        public string Summary;
    }

    public sealed class MapItem
    {
        public string Id;
        public string Label;
        public Color Color;

        /// <summary>
        /// Stars: base radius in pixels (scaled gently with zoom). Clusters: radius in world units (scaled with zoom).
        /// </summary>
        public float Radius;

        public bool IsCluster;

        /// <summary>
        /// Without physics: width kept for the name beside a star, in world units; negative when the name is on its
        /// left. 0 when the layout does not keep room for it.
        /// </summary>
        public float NameRoom;

        /// <summary>The asset of a star; null for clusters.</summary>
        public Node Node;

        /// <summary>Clusters: the share of each kind, drawn as a ring.</summary>
        public List<(Color color, float fraction)> Composition = new();

        /// <summary>Share of unused assets (0..1), drawn as a red arc when unused assets are highlighted.</summary>
        public float UnusedFraction;

        public bool IsCenter;

        /// <summary>Code types: the summary of their documentation, shown apart under <see cref="Info"/>; null when none.</summary>
        public string DocSummary;

        /// <summary>Clusters, folder grouping: the assembly an .asmdef of this folder defines; null otherwise.</summary>
        public string Assembly;

        /// <summary>Text of the badge of an assembly folder (see <see cref="MapModelBuilder.GetAssemblyBadge"/>).</summary>
        public string AssemblyBadge;

        /// <summary>Assets and code types: the details shown when hovered (<see cref="Info"/> says the same in plain text).</summary>
        public NodeCard Card;

        /// <summary>
        /// Group the item belongs to (the assembly of a script). Hovering highlights only the items linked to it directly.
        /// </summary>
        public string Group;

        /// <summary>Drawn paler (assets outside the scanned scope).</summary>
        public bool Faded;

        /// <summary>Constellation: distance from the center (0 for the center); -1 on the project map.</summary>
        public int Depth = -1;

        /// <summary>Constellation: side the item was reached from (dependencies or dependents); null for the center.</summary>
        public LinkDirection? Side;

        /// <summary>Constellation: links of the asset the view does not show (recentering on it shows them).</summary>
        public int HiddenLinks;

        /// <summary>Whether the asset ends up in a player build (unknown when not computed).</summary>
        public BuildStatus Build;

        /// <summary>Multi-line text shown when the item is hovered.</summary>
        public string Info;

        /// <summary>Free payload for the code that built the model (e.g. a ProjectMap item).</summary>
        public object Tag;
    }

    public sealed class MapLink
    {
        public string From;
        public string To;
        public EdgeKind Kinds;

        /// <summary>Number of asset links represented (aggregated links are drawn thicker).</summary>
        public int Count = 1;

        /// <summary>A declared dependency (assembly reference) rather than an observed one: drawn dashed.</summary>
        public bool Declared;

        /// <summary>To cut, for its folders not to be in a loop: drawn dashed, in red.</summary>
        public bool IsCut;

        /// <summary>How much the link curves around names (see <see cref="LinkCurves"/>); 0: straight.</summary>
        public float Bend;

        /// <summary>At least one of the asset links breaks an architecture rule: drawn red.</summary>
        public bool BreaksRule;

        /// <summary>Multi-line text shown when the link is hovered (kinds, ends, where it comes from).</summary>
        public string Info;
    }

    /// <summary>What a <see cref="StarMapView"/> displays, independent of where it comes from.</summary>
    public sealed class MapModel
    {
        /// <summary>Without physics: the positions were computed anew, instead of being those saved.</summary>
        public bool Rearranged;

        public List<MapItem> Items = new();
        public List<MapLink> Links = new();

        /// <summary>Zones drawn around open groups, parents before children; empty when zones are off.</summary>
        public List<MapZone> Zones = new();

        /// <summary>Text shown when nothing is hovered.</summary>
        /// <summary>Mouse and keyboard controls of the view, shown at the bottom right: keys of (input, what it does).</summary>
        public readonly List<(string input, string action)> Controls = new();

        public string Summary;

        /// <summary>Kinds listed in the legend.</summary>
        public List<NodeKind> LegendKinds = new();

        /// <summary>Link kinds drawn (the others are left out of multi-kind links); all by default.</summary>
        public EdgeKind VisibleKinds = (EdgeKind)~0;

        /// <summary>Some links are to be cut: the others are dimmed.</summary>
        public bool ShowsCuts;

        /// <summary>Whether to draw unused markers.</summary>
        public bool HighlightUnused;

        /// <summary>Mark the assets a player build does not include (dashed outline).</summary>
        public bool ShowBuildStatus;

        /// <summary>How assets (not clusters) are drawn; with boxes, the layout gives each box its room.</summary>
        public NodeStyle NodeStyle;

        /// <summary>
        /// Constellation: adds every shortest chain of links from an item back to the center (why it is in the view).
        /// Each step goes one ring closer to the center, on the same side (or reaches the center).
        /// </summary>
        public void CollectPathToCenter(string id, ISet<string> nodes, ISet<MapLink> links)
        {
            Dictionary<string, MapItem> itemsById = new Dictionary<string, MapItem>(StringComparer.Ordinal);
            foreach (MapItem item in Items)
                itemsById[item.Id] = item;
            if (!itemsById.TryGetValue(id, out MapItem start) || start.Depth < 1)
                return;

            List<MapItem> frontier = new List<MapItem> { start };
            nodes.Add(start.Id);
            while (frontier.Count > 0)
            {
                List<MapItem> next = new List<MapItem>();
                foreach (MapLink link in Links)
                {
                    foreach (MapItem item in frontier)
                    {
                        if (link.From != item.Id && link.To != item.Id)
                            continue;
                        string otherId = link.From == item.Id ? link.To : link.From;
                        if (!itemsById.TryGetValue(otherId, out MapItem other) || other.Depth != item.Depth - 1)
                            continue;
                        if (other.Depth > 0 && other.Side != item.Side)
                            continue;
                        links.Add(link);
                        if (nodes.Add(other.Id))
                            next.Add(other);
                    }
                }
                frontier = next;
            }
        }

        /// <summary>Search predicate: does the item match (or contain a match for) the text.</summary>
        public Func<MapItem, string, bool> Matches = (item, text) =>
            item.Label != null && item.Label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
