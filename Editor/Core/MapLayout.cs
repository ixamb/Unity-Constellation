using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Where each item of a map is: placed by <see cref="StaticLayout"/>, moved by the user, saved and restored.
    /// Pure C#, world units ≈ pixels at zoom 1.
    /// </summary>
    public sealed class MapLayout
    {
        public sealed class Body
        {
            internal Body(string id) => Id = id;

            public string Id { get; }
            public float X { get; set; }
            public float Y { get; set; }

            /// <summary>The center of a constellation, or an item that the user moved.</summary>
            public bool Pinned { get; set; }

            /// <summary>Half width of a box-shaped body (a node drawn as a box with its name); 0 for a round body.</summary>
            public float HalfWidth { get; set; }

            /// <summary>Half height of a box-shaped body; 0 for a round body.</summary>
            public float HalfHeight { get; set; }

            public bool IsBox => HalfWidth > 0f && HalfHeight > 0f;

            /// <summary>Distance from the center of a box to its edge in the direction (ux, uy), a unit vector.</summary>
            public float EdgeDistance(float ux, float uy)
            {
                float ax = Math.Abs(ux), ay = Math.Abs(uy);
                float alongX = ax > 1e-4f ? HalfWidth / ax : float.MaxValue;
                float alongY = ay > 1e-4f ? HalfHeight / ay : float.MaxValue;
                return Math.Min(alongX, alongY);
            }
        }

        /// <summary>World padding of a zone outline around its members (must match the drawing).</summary>
        public const float ZonePadding = 14f;

        /// <summary>Extra padding per level of nested zones (must match the drawing).</summary>
        public const float ZonePaddingPerLevel = 12f;

        private readonly List<Body> _bodies = new();
        private readonly Dictionary<string, Body> _bodiesById = new(StringComparer.Ordinal);

        /// <param name="box">Half size of the bodies shaped as boxes (null for a round one).</param>
        public MapLayout(IEnumerable<string> ids, Func<string, (float halfWidth, float halfHeight)?> box = null)
        {
            foreach (string id in ids)
            {
                Body body = new(id);
                if (box?.Invoke(id) is (float halfWidth, float halfHeight))
                    (body.HalfWidth, body.HalfHeight) = (halfWidth, halfHeight);
                _bodies.Add(body);
                _bodiesById[id] = body;
            }
        }

        public IReadOnlyList<Body> Bodies => _bodies;

        private const string RememberedPrefix = "in:";

        /// <summary>
        /// Items that are not on the map for now (content of a folder closed after something was moved in it, moved folder
        /// that was opened): their place around the middle of what replaced them, to put them back there.
        /// </summary>
        internal Dictionary<string, SavedPosition> Remembered { get; private set; } = new(StringComparer.Ordinal);

        /// <summary>The items that were on the map, and those that were remembered.</summary>
        internal static (Dictionary<string, SavedPosition> shown, Dictionary<string, SavedPosition> remembered) Split(IReadOnlyDictionary<string, SavedPosition> saved)
        {
            Dictionary<string, SavedPosition> shown = new(StringComparer.Ordinal), remembered = new(StringComparer.Ordinal);
            foreach (KeyValuePair<string, SavedPosition> pair in saved)
            {
                if (pair.Key.StartsWith(RememberedPrefix, StringComparison.Ordinal))
                    remembered[pair.Key.Substring(RememberedPrefix.Length)] = pair.Value;
                else
                    shown[pair.Key] = pair.Value;
            }
            return (shown, remembered);
        }

        public Body Get(string id) => id != null && _bodiesById.TryGetValue(id, out Body body) ? body : null;

        /// <summary>
        /// Puts every item back where it was left, moved items included. False, and nothing moves, when the saved items
        /// are not the same: see <see cref="StaticLayout.Adapt"/>, or place everything again.
        /// </summary>
        public bool Restore(IReadOnlyDictionary<string, SavedPosition> saved)
        {
            if (saved == null)
                return false;
            (Dictionary<string, SavedPosition> shown, Dictionary<string, SavedPosition> remembered) = Split(saved);
            if (shown.Count != _bodies.Count || !_bodies.All(b => shown.ContainsKey(b.Id)))
                return false;
            foreach (Body body in _bodies)
                (body.X, body.Y, body.Pinned) = (shown[body.Id].X, shown[body.Id].Y, shown[body.Id].Pinned);
            Remembered = remembered;
            return true;
        }

        /// <summary>Current positions and pins, to save or to carry over to the next layout.</summary>
        public Dictionary<string, SavedPosition> Snapshot() =>
            _bodies.Select(b => (b.Id, position: new SavedPosition(b.X, b.Y, b.Pinned)))
                .Concat(Remembered.Select(r => (RememberedPrefix + r.Key, r.Value)))
                .ToDictionary(p => p.Item1, p => p.Item2, StringComparer.Ordinal);

        /// <summary>FNV-1a hash: unlike string.GetHashCode, stable across sessions.</summary>
        public static uint StableHash(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash;
        }
    }
}
