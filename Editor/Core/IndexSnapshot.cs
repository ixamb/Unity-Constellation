using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Constellation.Editor.Core
{
    /// <summary>Everything the index keeps between editor sessions: the graph plus what is needed to validate it.</summary>
    public sealed class IndexSnapshot
    {
        public DependencyGraph Graph = new();
        public ScanScope Scope;
        public DateTime ScanTime;
        public TimeSpan ScanDuration;
        public int YamlFilesParsed;
        public int BinaryFilesSkipped;
        public HashSet<string> AddressableGuids = new(StringComparer.Ordinal);

        /// <summary>Modification stamp of each scanned file under Assets/, to find what changed while the editor was closed.</summary>
        public Dictionary<string, long> Stamps = new(StringComparer.Ordinal);

        /// <summary>Stamp of the package manifest and lock file (package contents are not stamped one by one).</summary>
        public long PackagesStamp;

        /// <summary>Script changes were applied but the code links still wait for the compiled types.</summary>
        public bool CodeLinksPending;
    }

    /// <summary>
    /// Compact binary format for <see cref="IndexSnapshot"/>. Strings are written once and then referenced by
    /// index, which keeps repeated paths, component and property names small. Pure C#.
    /// </summary>
    public static class IndexSerializer
    {
        private const uint Magic = 0x4C545343; // "CSTL"

        /// <summary>Bumped whenever the layout changes; older files are ignored (and replaced by the next scan).</summary>
        public const int FormatVersion = 7; // 2: code usage links; 3: code types as nodes; 4: their summaries; 5: every use of a type; 6: static state; 7: contents of Addressable folders

        public static void Write(Stream stream, IndexSnapshot snapshot)
        {
            using (BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true))
            {
                StringWriter strings = new(writer);
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write((int)snapshot.Scope);
                writer.Write(snapshot.ScanTime.ToBinary());
                writer.Write(snapshot.ScanDuration.Ticks);
                writer.Write(snapshot.YamlFilesParsed);
                writer.Write(snapshot.BinaryFilesSkipped);
                writer.Write(snapshot.PackagesStamp);
                writer.Write(snapshot.CodeLinksPending);

                WriteCount(writer, snapshot.AddressableGuids.Count);
                foreach (string guid in snapshot.AddressableGuids)
                    strings.Write(guid);

                WriteCount(writer, snapshot.Stamps.Count);
                foreach (KeyValuePair<string, long> pair in snapshot.Stamps)
                {
                    strings.Write(pair.Key);
                    writer.Write(pair.Value);
                }

                DependencyGraph graph = snapshot.Graph;
                Dictionary<string, int> indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
                WriteCount(writer, graph.NodeCount);
                foreach (Node node in graph.Nodes)
                {
                    indexOf[node.Id] = indexOf.Count;
                    strings.Write(node.Id);
                    strings.Write(node.Path);
                    writer.Write((byte)node.Kind);
                    strings.Write(node.TypeName);
                    strings.Write(node.ClassName);
                    writer.Write(node.InScope);
                    writer.Write((byte)node.CodeType);
                    writer.Write((byte)node.CodeTraits);
                    strings.Write(node.DisplayName);
                    WriteCount(writer, node.FileTypeCount);
                    strings.Write(node.Summary);
                }

                WriteCount(writer, graph.EdgeCount);
                foreach (Edge edge in graph.Edges)
                {
                    WriteCount(writer, indexOf[edge.SourceId]);
                    WriteCount(writer, indexOf[edge.TargetId]);
                    WriteCount(writer, (int)edge.Kinds);
                    WriteCount(writer, edge.DroppedDetails);
                    WriteCount(writer, edge.Details.Count);
                    foreach (LinkDetail detail in edge.Details)
                    {
                        WriteCount(writer, (int)detail.Kind);
                        writer.Write(detail.IsOverride);
                        strings.Write(detail.Text);
                        if (detail.Text == null)
                        {
                            strings.Write(detail.ObjectPath);
                            strings.Write(detail.Component);
                            strings.Write(detail.Property);
                        }
                    }
                }
            }
        }

        /// <summary>Reads a snapshot. Throws <see cref="InvalidDataException"/> for another format or a damaged file.</summary>
        public static IndexSnapshot Read(Stream stream)
        {
            try
            {
                return ReadUnchecked(stream);
            }
            catch (Exception exception) when (exception is EndOfStreamException || exception is ArgumentException
                                              || exception is IndexOutOfRangeException || exception is KeyNotFoundException
                                              || exception is DecoderFallbackException || exception is OverflowException)
            {
                throw new InvalidDataException("The Constellation cache is damaged.", exception);
            }
        }

        private static IndexSnapshot ReadUnchecked(Stream stream)
        {
            using (BinaryReader reader = new(stream, Encoding.UTF8, leaveOpen: true))
            {
                if (reader.ReadUInt32() != Magic)
                    throw new InvalidDataException("Not a Constellation cache.");
                int version = reader.ReadInt32();
                if (version != FormatVersion)
                    throw new InvalidDataException($"Cache format {version} is not supported (expected {FormatVersion}).");

                StringReader strings = new(reader);
                IndexSnapshot snapshot = new()
                {
                    Scope = (ScanScope)reader.ReadInt32(),
                    ScanTime = DateTime.FromBinary(reader.ReadInt64()),
                    ScanDuration = TimeSpan.FromTicks(reader.ReadInt64()),
                    YamlFilesParsed = reader.ReadInt32(),
                    BinaryFilesSkipped = reader.ReadInt32(),
                    PackagesStamp = reader.ReadInt64(),
                    CodeLinksPending = reader.ReadBoolean(),
                };

                int guidCount = ReadCount(reader);
                for (int i = 0; i < guidCount; i++)
                    snapshot.AddressableGuids.Add(strings.Read());

                int stampCount = ReadCount(reader);
                for (int i = 0; i < stampCount; i++)
                    snapshot.Stamps[strings.Read()] = reader.ReadInt64();

                DependencyGraph graph = snapshot.Graph;
                int nodeCount = ReadCount(reader);
                string[] ids = new string[nodeCount];
                for (int i = 0; i < nodeCount; i++)
                {
                    string id = strings.Read();
                    string path = strings.Read();
                    NodeKind kind = (NodeKind)reader.ReadByte();
                    string typeName = strings.Read();
                    string className = strings.Read();
                    Node node = graph.AddOrGetNode(id, path, kind, typeName, reader.ReadBoolean());
                    node.ClassName = className;
                    node.CodeType = (CodeTypeKind)reader.ReadByte();
                    node.CodeTraits = (CodeTypeTraits)reader.ReadByte();
                    node.DisplayName = strings.Read();
                    node.FileTypeCount = ReadCount(reader);
                    node.Summary = strings.Read();
                    ids[i] = id;
                }

                int edgeCount = ReadCount(reader);
                for (int i = 0; i < edgeCount; i++)
                {
                    string source = ids[ReadCount(reader)];
                    string target = ids[ReadCount(reader)];
                    EdgeKind kinds = (EdgeKind)ReadCount(reader);
                    int dropped = ReadCount(reader);
                    Edge edge = graph.AddEdge(source, target, kinds)
                                ?? throw new InvalidDataException("Self-link in the cache.");
                    int detailCount = ReadCount(reader);
                    for (int d = 0; d < detailCount; d++)
                    {
                        EdgeKind kind = (EdgeKind)ReadCount(reader);
                        bool isOverride = reader.ReadBoolean();
                        string text = strings.Read();
                        edge.AddDetail(text != null
                            ? LinkDetail.FromText(kind, text)
                            : new LinkDetail(kind, strings.Read(), strings.Read(), strings.Read(), isOverride));
                    }
                    edge.DroppedDetails = dropped;
                }
                return snapshot;
            }
        }

        // ---------- Encoding helpers ----------

        private static void WriteCount(BinaryWriter writer, int value)
        {
            uint remaining = (uint)value;
            while (remaining >= 0x80)
            {
                writer.Write((byte)(remaining | 0x80));
                remaining >>= 7;
            }
            writer.Write((byte)remaining);
        }

        private static int ReadCount(BinaryReader reader)
        {
            uint value = 0;
            for (int shift = 0; shift < 35; shift += 7)
            {
                byte b = reader.ReadByte();
                value |= (uint)(b & 0x7F) << shift;
                if (b < 0x80)
                    return (int)value;
            }
            throw new InvalidDataException("Bad integer in the cache.");
        }

        /// <summary>0 = null, 1 = new string (follows), n + 2 = string number n already written.</summary>
        private sealed class StringWriter
        {
            private readonly BinaryWriter _writer;
            private readonly Dictionary<string, int> _written = new(StringComparer.Ordinal);

            public StringWriter(BinaryWriter writer) => _writer = writer;

            public void Write(string value)
            {
                if (value == null)
                {
                    WriteCount(_writer, 0);
                }
                else if (_written.TryGetValue(value, out int index))
                {
                    WriteCount(_writer, index + 2);
                }
                else
                {
                    WriteCount(_writer, 1);
                    _writer.Write(value);
                    _written[value] = _written.Count;
                }
            }
        }

        private sealed class StringReader
        {
            private readonly BinaryReader _reader;
            private readonly List<string> _read = new();

            public StringReader(BinaryReader reader) => _reader = reader;

            public string Read()
            {
                int code = ReadCount(_reader);
                if (code == 0)
                    return null;
                if (code == 1)
                {
                    string value = _reader.ReadString();
                    _read.Add(value);
                    return value;
                }
                return _read[code - 2];
            }
        }
    }

    /// <summary>Compares file stamps to find what changed between two moments. Pure C#.</summary>
    public static class StampComparer
    {
        /// <summary>Paths added or modified, and paths that disappeared.</summary>
        public static (List<string> changed, List<string> deleted) Compare(
            IReadOnlyDictionary<string, long> before, IReadOnlyDictionary<string, long> now)
        {
            List<string> changed = new List<string>();
            List<string> deleted = new List<string>();
            foreach (KeyValuePair<string, long> pair in now)
            {
                if (!before.TryGetValue(pair.Key, out long stamp) || stamp != pair.Value)
                    changed.Add(pair.Key);
            }
            foreach (string path in before.Keys)
            {
                if (!now.ContainsKey(path))
                    deleted.Add(path);
            }
            changed.Sort(StringComparer.Ordinal);
            deleted.Sort(StringComparer.Ordinal);
            return (changed, deleted);
        }
    }
}
