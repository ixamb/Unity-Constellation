using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Constellation.Editor.Core
{
    /// <summary>Position of one body of a saved layout.</summary>
    public readonly struct SavedPosition
    {
        public SavedPosition(float x, float y, bool pinned)
        {
            X = x;
            Y = y;
            Pinned = pinned;
        }

        public float X { get; }
        public float Y { get; }
        public bool Pinned { get; }
    }

    /// <summary>
    /// Remembers the positions (and pins) of the last viewed maps, keyed by context ("map", "center:&lt;guid&gt;"…),
    /// so reopening a map shows it as it was left. Least recently used layouts are dropped. Pure C#.
    /// </summary>
    public sealed class LayoutStore
    {
        private const uint Magic = 0x5954414C; // "LATY"
        private const int FormatVersion = 1;

        /// <summary>Layouts kept; older ones are forgotten.</summary>
        public const int MaxLayouts = 40;

        /// <summary>Bodies kept per layout.</summary>
        public const int MaxPositions = 5000;

        private readonly Dictionary<string, (long lastUse, Dictionary<string, SavedPosition> positions)> _layouts =
            new(StringComparer.Ordinal);

        private long _clock;

        public int Count => _layouts.Count;

        public IReadOnlyDictionary<string, SavedPosition> Get(string key)
        {
            if (key == null || !_layouts.TryGetValue(key, out (long lastUse, Dictionary<string, SavedPosition> positions) layout))
                return null;
            _layouts[key] = (++_clock, layout.positions);
            return layout.positions;
        }

        public void Set(string key, IEnumerable<KeyValuePair<string, SavedPosition>> positions)
        {
            Dictionary<string, SavedPosition> copy = new Dictionary<string, SavedPosition>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, SavedPosition> pair in positions.Take(MaxPositions))
                copy[pair.Key] = pair.Value;
            _layouts[key] = (++_clock, copy);

            while (_layouts.Count > MaxLayouts)
                _layouts.Remove(_layouts.OrderBy(p => p.Value.lastUse).First().Key);
        }

        public bool Remove(string key) => key != null && _layouts.Remove(key);

        public void Write(Stream stream)
        {
            using (BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write(_layouts.Count);
                foreach (KeyValuePair<string, (long lastUse, Dictionary<string, SavedPosition> positions)> pair in _layouts.OrderBy(p => p.Value.lastUse))
                {
                    writer.Write(pair.Key);
                    writer.Write(pair.Value.positions.Count);
                    foreach (KeyValuePair<string, SavedPosition> position in pair.Value.positions)
                    {
                        writer.Write(position.Key);
                        writer.Write(position.Value.X);
                        writer.Write(position.Value.Y);
                        writer.Write(position.Value.Pinned);
                    }
                }
            }
        }

        /// <summary>Reads layouts written by <see cref="Write"/>; an unknown or damaged file gives an empty store.</summary>
        public static LayoutStore Read(Stream stream)
        {
            LayoutStore store = new();
            try
            {
                using (BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true))
                {
                    if (reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion)
                        return store;
                    int count = reader.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        string key = reader.ReadString();
                        int positionCount = reader.ReadInt32();
                        Dictionary<string, SavedPosition> positions = new Dictionary<string, SavedPosition>(StringComparer.Ordinal);
                        for (int p = 0; p < positionCount; p++)
                            positions[reader.ReadString()] = new SavedPosition(reader.ReadSingle(), reader.ReadSingle(), reader.ReadBoolean());
                        store._layouts[key] = (++store._clock, positions);
                    }
                }
            }
            catch (Exception exception) when (exception is EndOfStreamException || exception is IOException
                                              || exception is DecoderFallbackException || exception is ArgumentException)
            {
                return new LayoutStore();
            }
            return store;
        }
    }
}
