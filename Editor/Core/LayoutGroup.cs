using System.Collections.Generic;

namespace Constellation.Editor.Core
{
    /// <summary>A group of bodies kept together by <see cref="ForceLayout.SetGroups"/> (a zone of the map).</summary>
    public sealed class LayoutGroup
    {
        public LayoutGroup(string id, string parentId, IReadOnlyList<string> members)
        {
            Id = id;
            ParentId = parentId;
            Members = members;
        }

        public string Id { get; }

        /// <summary>Enclosing group, or null for a top-level group.</summary>
        public string ParentId { get; }

        /// <summary>Every body inside the group, those of its subgroups included.</summary>
        public IReadOnlyList<string> Members { get; }
    }
}
