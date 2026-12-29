using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Arrangement of a map, as Unity's undo sees it: Edit > Undo puts back the one before the last change made by hand.
    /// </summary>
    internal sealed class MapHistory : ScriptableObject
    {
        [Serializable]
        private struct Entry
        {
            public string id;
            public float x, y;
            public bool pinned;
        }

        [SerializeField] private string key;
        [SerializeField] private int step;
        [SerializeField] private Entry[] entries = Array.Empty<Entry>();

        /// <summary>Changes with each undo or redo of this map, not with those of the rest of the project.</summary>
        public int Step => step;

        /// <summary>The map it is about, as in <see cref="Index.ConstellationLayouts"/>.</summary>
        public string Key => key;

        public Dictionary<string, SavedPosition> Layout =>
            entries.ToDictionary(e => e.id, e => new SavedPosition(e.x, e.y, e.pinned), StringComparer.Ordinal);

        public void Record(string name, string mapKey, IReadOnlyDictionary<string, SavedPosition> before, IReadOnlyDictionary<string, SavedPosition> after)
        {
            Set(mapKey, before);
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(this, name);
            Set(mapKey, after);
            step++;
        }

        private void Set(string mapKey, IReadOnlyDictionary<string, SavedPosition> layout)
        {
            key = mapKey;
            entries = layout.Select(p => new Entry { id = p.Key, x = p.Value.X, y = p.Value.Y, pinned = p.Value.Pinned }).ToArray();
        }
    }
}
