using System;
using Constellation.Editor.Core;
using UnityEngine;

namespace Constellation.Editor.UI
{
    /// <summary>Link families the user can show or hide in the constellation view.</summary>
    [Flags]
    public enum LinkGroup
    {
        None = 0,
        AssetReferences = 1 << 0,
        Scripts = 1 << 1,
        Prefabs = 1 << 2,
        Code = 1 << 3,
        Soft = 1 << 4,
        All = AssetReferences | Scripts | Prefabs | Code | Soft,
    }

    /// <summary>Colors and groupings shared by the constellation view and its legend.</summary>
    public static class ConstellationPalette
    {
        public static readonly Color Background = new Color32(9, 12, 24, 255);
        public static readonly Color Highlight = new Color32(255, 230, 120, 255);
        public static readonly Color Unused = new Color32(239, 71, 111, 255);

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

        public static Color GetEdgeColor(EdgeKind kinds)
        {
            if ((kinds & PrefabKinds) != 0) return new Color32(76, 201, 240, 255);
            if ((kinds & EdgeKind.SoftReference) != 0) return new Color32(128, 237, 153, 255);
            if ((kinds & (CodeKinds | EdgeKind.UsesScript)) != 0) return new Color32(183, 148, 246, 255);
            return new Color32(210, 215, 235, 255);
        }

        public static LinkGroup GetGroups(EdgeKind kinds)
        {
            LinkGroup groups = LinkGroup.None;
            if ((kinds & EdgeKind.References) != 0) groups |= LinkGroup.AssetReferences;
            if ((kinds & EdgeKind.UsesScript) != 0) groups |= LinkGroup.Scripts;
            if ((kinds & PrefabKinds) != 0) groups |= LinkGroup.Prefabs;
            if ((kinds & CodeKinds) != 0) groups |= LinkGroup.Code;
            if ((kinds & EdgeKind.SoftReference) != 0) groups |= LinkGroup.Soft;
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
                default: return group.ToString();
            }
        }
    }
}
