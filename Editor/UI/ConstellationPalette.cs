using System;
using System.Collections.Generic;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.UI
{
    /// <summary>Link families the user can show or hide in the constellation view (values are saved: keep them).</summary>
    [Flags]
    public enum LinkGroup
    {
        None = 0,
        AssetReferences = 1 << 0,
        Scripts = 1 << 1,
        Prefabs = 1 << 2,
        Code = 1 << 3,
        Soft = 1 << 4,
        Singletons = 1 << 5,
        StaticAccesses = 1 << 6,
        ComponentLookups = 1 << 7,
        Declarations = 1 << 8,
        TypeUses = 1 << 9,
        All = AssetReferences | Scripts | Prefabs | Code | Soft | Singletons | StaticAccesses | ComponentLookups | Declarations | TypeUses,
    }

    /// <summary>Colors and groupings shared by the constellation view and its legend.</summary>
    public static class ConstellationPalette
    {
        public static readonly Color Background = new Color32(9, 12, 24, 255);
        public static readonly Color Highlight = new Color32(255, 230, 120, 255);
        public static readonly Color Unused = new Color32(239, 71, 111, 255);

        /// <summary>Links that break an architecture rule.</summary>
        public static readonly Color BrokenRule = new Color32(255, 40, 40, 255);

        /// <summary>Items of the same assembly as the hovered one, and declared assembly references.</summary>
        public static readonly Color Assembly = new Color32(255, 159, 67, 255);

        private const EdgeKind CodeKinds = EdgeKind.Inherits | EdgeKind.FieldType | EdgeKind.RequiresComponent | EdgeKind.EditorFor;
        private const EdgeKind PrefabKinds = EdgeKind.PrefabInstance | EdgeKind.PrefabVariant;

        public static Color GetNodeColor(NodeKind kind)
        {
            switch (kind)
            {
                case NodeKind.Scene: return new Color32(255, 209, 102, 255);
                case NodeKind.Prefab: return new Color32(76, 201, 240, 255);
                case NodeKind.Script: return new Color32(183, 148, 246, 255);
                case NodeKind.ScriptableObject: return new Color32(247, 140, 107, 255);
                case NodeKind.Material: return new Color32(6, 214, 160, 255);
                case NodeKind.Shader: return new Color32(144, 190, 109, 255);
                case NodeKind.Texture: return new Color32(244, 163, 192, 255);
                case NodeKind.Model: return new Color32(141, 153, 174, 255);
                case NodeKind.Animation: return new Color32(255, 224, 102, 255);
                case NodeKind.Audio: return new Color32(160, 231, 229, 255);
                case NodeKind.Font: return new Color32(205, 180, 219, 255);
                case NodeKind.Missing: return new Color32(239, 71, 111, 255);
                case NodeKind.Settings: return new Color32(235, 235, 245, 255);
                default: return new Color32(173, 181, 189, 255);
            }
        }

        /// <summary>Link kinds, most specific first: the first kind of a link gives its main color and its arrowhead.</summary>
        public static readonly EdgeKind[] KindsByPriority =
        {
            EdgeKind.PrefabVariant,
            EdgeKind.PrefabInstance,
            EdgeKind.Inherits,
            EdgeKind.RequiresComponent,
            EdgeKind.FieldType,
            EdgeKind.EditorFor,
            EdgeKind.SingletonAccess,
            EdgeKind.ComponentLookup,
            EdgeKind.StaticAccess,
            EdgeKind.TypeUse,
            EdgeKind.UsesScript,
            EdgeKind.SoftReference,
            EdgeKind.References,
            EdgeKind.DeclaredIn,
        };

        /// <summary>One distinct color per link kind (chosen to stay apart from each other on the dark background).</summary>
        public static Color GetKindColor(EdgeKind kind)
        {
            switch (kind)
            {
                case EdgeKind.References: return new Color32(205, 212, 232, 255);        // light gray
                case EdgeKind.UsesScript: return new Color32(183, 148, 246, 255);        // violet
                case EdgeKind.PrefabInstance: return new Color32(76, 201, 240, 255);     // cyan
                case EdgeKind.PrefabVariant: return new Color32(110, 140, 255, 255);     // blue
                case EdgeKind.Inherits: return new Color32(247, 37, 133, 255);           // magenta
                case EdgeKind.FieldType: return new Color32(255, 196, 0, 255);           // amber
                case EdgeKind.RequiresComponent: return new Color32(255, 120, 90, 255);  // salmon
                case EdgeKind.EditorFor: return new Color32(186, 170, 120, 255);         // khaki
                case EdgeKind.SoftReference: return new Color32(110, 235, 140, 255);     // green
                case EdgeKind.SingletonAccess: return new Color32(255, 70, 70, 255);     // red
                case EdgeKind.StaticAccess: return new Color32(40, 190, 170, 255);       // teal
                case EdgeKind.ComponentLookup: return new Color32(255, 140, 220, 255);   // pink
                case EdgeKind.TypeUse: return new Color32(150, 175, 195, 255);           // steel
                case EdgeKind.DeclaredIn: return new Color32(120, 110, 160, 255);        // dim lavender
                default: return new Color32(205, 212, 232, 255);
            }
        }

        public static string GetKindLabel(EdgeKind kind)
        {
            switch (kind)
            {
                case EdgeKind.References: return "Reference";
                case EdgeKind.UsesScript: return "Script on object";
                case EdgeKind.PrefabInstance: return "Prefab instance";
                case EdgeKind.PrefabVariant: return "Prefab variant";
                case EdgeKind.Inherits: return "Inherits";
                case EdgeKind.FieldType: return "Field type";
                case EdgeKind.RequiresComponent: return "RequireComponent";
                case EdgeKind.EditorFor: return "Editor / drawer";
                case EdgeKind.SoftReference: return "Soft reference";
                case EdgeKind.SingletonAccess: return "Singleton access";
                case EdgeKind.StaticAccess: return "Static access";
                case EdgeKind.ComponentLookup: return "Component lookup";
                case EdgeKind.TypeUse: return "Type use";
                case EdgeKind.DeclaredIn: return "Declared in";
                default: return kind.ToString();
            }
        }

        /// <summary>The kinds of a link, most specific first.</summary>
        public static IEnumerable<EdgeKind> Split(EdgeKind kinds)
        {
            foreach (EdgeKind kind in KindsByPriority)
            {
                if ((kinds & kind) != 0)
                    yield return kind;
            }
        }

        /// <summary>Main color of a link: the color of its most specific kind.</summary>
        public static Color GetEdgeColor(EdgeKind kinds)
        {
            foreach (EdgeKind kind in KindsByPriority)
            {
                if ((kinds & kind) != 0)
                    return GetKindColor(kind);
            }
            return GetKindColor(EdgeKind.References);
        }

        /// <summary>The link kinds of a group of the Links menu.</summary>
        public static EdgeKind GetKinds(LinkGroup groups)
        {
            EdgeKind kinds = EdgeKind.None;
            if ((groups & LinkGroup.AssetReferences) != 0) kinds |= EdgeKind.References;
            if ((groups & LinkGroup.Scripts) != 0) kinds |= EdgeKind.UsesScript;
            if ((groups & LinkGroup.Prefabs) != 0) kinds |= PrefabKinds;
            if ((groups & LinkGroup.Code) != 0) kinds |= CodeKinds;
            if ((groups & LinkGroup.Soft) != 0) kinds |= EdgeKind.SoftReference;
            if ((groups & LinkGroup.Singletons) != 0) kinds |= EdgeKind.SingletonAccess;
            if ((groups & LinkGroup.StaticAccesses) != 0) kinds |= EdgeKind.StaticAccess;
            if ((groups & LinkGroup.ComponentLookups) != 0) kinds |= EdgeKind.ComponentLookup;
            if ((groups & LinkGroup.Declarations) != 0) kinds |= EdgeKind.DeclaredIn;
            if ((groups & LinkGroup.TypeUses) != 0) kinds |= EdgeKind.TypeUse;
            return kinds;
        }

        public static LinkGroup GetGroups(EdgeKind kinds)
        {
            LinkGroup groups = LinkGroup.None;
            if ((kinds & EdgeKind.References) != 0) groups |= LinkGroup.AssetReferences;
            if ((kinds & EdgeKind.UsesScript) != 0) groups |= LinkGroup.Scripts;
            if ((kinds & PrefabKinds) != 0) groups |= LinkGroup.Prefabs;
            if ((kinds & CodeKinds) != 0) groups |= LinkGroup.Code;
            if ((kinds & EdgeKind.SoftReference) != 0) groups |= LinkGroup.Soft;
            if ((kinds & EdgeKind.SingletonAccess) != 0) groups |= LinkGroup.Singletons;
            if ((kinds & EdgeKind.StaticAccess) != 0) groups |= LinkGroup.StaticAccesses;
            if ((kinds & EdgeKind.ComponentLookup) != 0) groups |= LinkGroup.ComponentLookups;
            if ((kinds & EdgeKind.DeclaredIn) != 0) groups |= LinkGroup.Declarations;
            if ((kinds & EdgeKind.TypeUse) != 0) groups |= LinkGroup.TypeUses;
            return groups;
        }

        public static string GetLabel(LinkGroup group)
        {
            switch (group)
            {
                case LinkGroup.AssetReferences: return "Asset references";
                case LinkGroup.Scripts: return "Scripts on objects";
                case LinkGroup.Prefabs: return "Prefab instances & variants";
                case LinkGroup.Code: return "Code (inheritance, fields, requires, editors)";
                case LinkGroup.Soft: return "Soft references (by name)";
                case LinkGroup.Singletons: return "Singleton accesses (X.Instance…)";
                case LinkGroup.StaticAccesses: return "Static accesses (other static members)";
                case LinkGroup.ComponentLookups: return "Component lookups (GetComponent<T>…)";
                case LinkGroup.TypeUses: return "Other type uses (parameters, variables, calls…)";
                case LinkGroup.Declarations: return "Declarations (type → its script file)";
                default: return group.ToString();
            }
        }
    }
}
