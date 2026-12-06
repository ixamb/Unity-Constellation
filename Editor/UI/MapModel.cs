using System;
using System.Collections.Generic;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.UI
{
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

        /// <summary>Free payload for the code that built the model (e.g. a ProjectMap folder).</summary>
        public object Tag;
    }

    /// <summary>One thing drawn on a <see cref="StarMapView"/>: a star (asset) or a nebula (cluster of assets).</summary>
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

        /// <summary>The asset of a star; null for clusters.</summary>
        public Node Node;

        /// <summary>Clusters: the share of each kind, drawn as a ring.</summary>
        public List<(Color color, float fraction)> Composition = new();

        /// <summary>Share of unused assets (0..1), drawn as a red arc when unused assets are highlighted.</summary>
        public float UnusedFraction;

        public bool IsCenter;

        /// <summary>
        /// Group the item belongs to (the assembly of a script). Hovering an item highlights every item of its group.
        /// </summary>
        public string Group;

        /// <summary>Drawn paler (assets outside the scanned scope).</summary>
        public bool Faded;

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

        /// <summary>Multi-line text shown when the link is hovered (kinds, ends, where it comes from).</summary>
        public string Info;
    }

    /// <summary>What a <see cref="StarMapView"/> displays, independent of where it comes from.</summary>
    public sealed class MapModel
    {
        public List<MapItem> Items = new();
        public List<MapLink> Links = new();

        /// <summary>Zones drawn around open groups, parents before children; empty when zones are off.</summary>
        public List<MapZone> Zones = new();

        /// <summary>Text shown when nothing is hovered.</summary>
        public string Summary;

        /// <summary>Kinds listed in the legend.</summary>
        public List<NodeKind> LegendKinds = new();

        /// <summary>Link kinds drawn (the others are left out of multi-kind links); all by default.</summary>
        public EdgeKind VisibleKinds = (EdgeKind)~0;

        /// <summary>Whether to draw unused markers.</summary>
        public bool HighlightUnused;

        /// <summary>How assets (not clusters) are drawn; with boxes, the layout gives each box its room.</summary>
        public NodeStyle NodeStyle;

        /// <summary>Search predicate: does the item match (or contain a match for) the text.</summary>
        public Func<MapItem, string, bool> Matches = (item, text) =>
            item.Label != null && item.Label.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
