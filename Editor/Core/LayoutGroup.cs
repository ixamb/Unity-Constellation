using System.Collections.Generic;

namespace Constellation.Editor.Core
{
    /// <summary>A group of bodies kept together by <see cref="ForceLayout.SetGroups"/> (a zone of the map).</summary>
    public sealed class LayoutGroup
    {
        /// <param name="labelWidth">Width of the group's name label in world units (0: no label).</param>
        /// <param name="labelHeight">Height of the label in world units.</param>
        public LayoutGroup(string id, string parentId, IReadOnlyList<string> members, float labelWidth = 0f, float labelHeight = 0f)
        {
            Id = id;
            ParentId = parentId;
            Members = members;
            LabelWidth = labelWidth;
            LabelHeight = labelHeight;
        }

        public string Id { get; }

        /// <summary>Enclosing group, or null for a top-level group.</summary>
        public string ParentId { get; }

        /// <summary>Every body inside the group, those of its subgroups included.</summary>
        public IReadOnlyList<string> Members { get; }

        /// <summary>
        /// Size of the group's name label: it takes room in the layout like a body (nothing overlaps it) and stays at
        /// the top edge of the group, inside it.
        /// </summary>
        public float LabelWidth { get; }

        public float LabelHeight { get; }
    }
}
