using System.Collections.Generic;

namespace Constellation.Editor.Core
{
    /// <summary>A group of bodies kept together by <see cref="StaticLayout.Arrange"/> (a zone of the map).</summary>
    public sealed class LayoutGroup
    {
        /// <param name="labelWidth">Width of the group's name in world units: the least width of the group.</param>
        public LayoutGroup(string id, string parentId, IReadOnlyList<string> members, float labelWidth)
        {
            Id = id;
            ParentId = parentId;
            Members = members;
            LabelWidth = labelWidth;
        }

        public string Id { get; }

        /// <summary>Enclosing group, or null for a top-level group.</summary>
        public string ParentId { get; }

        /// <summary>Every body inside the group, those of its subgroups included.</summary>
        public IReadOnlyList<string> Members { get; }

        public float LabelWidth { get; }
    }
}
