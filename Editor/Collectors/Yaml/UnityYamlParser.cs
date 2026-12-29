using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Constellation.Editor.Collectors.Yaml
{
    /// <summary>A <c>{fileID, guid, type}</c> reference found in a Unity YAML file.</summary>
    public sealed class YamlReference
    {
        public YamlReference(string propertyPath, long fileId, string guid, int type)
        {
            PropertyPath = propertyPath;
            FileId = fileId;
            Guid = guid;
            Type = type;
        }

        /// <summary>Serialized property path inside the object ("data", "items[2].prefab").</summary>
        public string PropertyPath { get; }

        public long FileId { get; }

        /// <summary>GUID of the target asset, or null for a reference to an object of the same file.</summary>
        public string Guid { get; }

        public int Type { get; }

        /// <summary>For a prefab instance override: the overridden property path. Null otherwise.</summary>
        public string OverriddenProperty { get; internal set; }

        public override string ToString() => $"{PropertyPath} -> {Guid}:{FileId}";
    }

    /// <summary>One object (document) of a Unity YAML file, reduced to what is needed to map links.</summary>
    public sealed class YamlObject
    {
        public long FileId { get; internal set; }
        public int ClassId { get; internal set; }
        public string TypeName { get; internal set; }

        /// <summary>Placeholder for an object that lives in a prefab instance ("stripped").</summary>
        public bool Stripped { get; internal set; }

        public string Name { get; internal set; }
        public long GameObject { get; internal set; }
        public long Father { get; internal set; }
        public long PrefabInstance { get; internal set; }

        /// <summary>For a PrefabInstance: <c>m_Modification.m_TransformParent</c> (0 for a root or a variant base).</summary>
        public long TransformParent { get; internal set; }

        /// <summary>For a PrefabInstance: the name given by an <c>m_Name</c> override, if any.</summary>
        public string InstanceName { get; internal set; }

        public YamlReference Script { get; internal set; }
        public YamlReference SourcePrefab { get; internal set; }

        /// <summary>References to other assets (with a GUID), excluding m_Script and m_SourcePrefab.</summary>
        public List<YamlReference> References { get; } = new();

        public override string ToString() => $"{TypeName} &{FileId}{(Stripped ? " stripped" : string.Empty)}";
    }

    /// <summary>
    /// Minimal line-based reader for Unity's YAML serialization. It does not implement YAML: it relies on
    /// the regular layout Unity writes (one object per document, block indentation, inline references).
    /// Pure C#, no Unity API.
    /// </summary>
    public static class UnityYamlParser
    {
        public const int GameObjectClassId = 1;
        public const int TransformClassId = 4;
        public const int MonoBehaviourClassId = 114;
        public const int RectTransformClassId = 224;
        public const int PrefabInstanceClassId = 1001;

        private static readonly Regex HeaderPattern = new(@"^--- !u!(\d+) &(-?\d+)( stripped)?", RegexOptions.Compiled);

        private static readonly Regex ReferencePattern = new(
            @"\{fileID: (-?\d+)(?:, guid: ([0-9a-fA-F]{32}), type: (\d+))?\}", RegexOptions.Compiled);

        /// <summary>Keys whose references are implied by the prefab system and are not real links.</summary>
        private static readonly HashSet<string> ImplicitKeys = new(StringComparer.Ordinal)
        {
            "m_CorrespondingSourceObject",
            "m_PrefabAsset",
            "m_PrefabInstance",
            "target",
            "targetCorrespondingSourceObject",
        };

        public static bool IsUnityYamlHeader(string firstLine) =>
            firstLine != null && firstLine.StartsWith("%YAML", StringComparison.Ordinal);

        public static List<YamlObject> Parse(string text)
        {
            using (StringReader reader = new(text))
                return Parse(reader);
        }

        public static List<YamlObject> Parse(TextReader reader)
        {
            List<YamlObject> objects = new List<YamlObject>();
            ParseState state = new();
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith("---", StringComparison.Ordinal))
                {
                    Match header = HeaderPattern.Match(line);
                    state.Reset(header.Success ? CreateObject(header) : null);
                    if (state.Current != null)
                        objects.Add(state.Current);
                    continue;
                }

                if (state.Current == null || line.Length == 0 || line[0] == '%')
                    continue;

                if (state.Current.TypeName == null && line[0] != ' ')
                {
                    state.Current.TypeName = line.TrimEnd().TrimEnd(':');
                    continue;
                }

                // Unity cuts long lines inside a reference: "{fileID: …, guid: …," then "type: 3}" on the next line.
                int reference = line.IndexOf("{fileID:", StringComparison.Ordinal);
                if (reference >= 0 && line.IndexOf('}', reference) < 0)
                    line += " " + reader.ReadLine()?.TrimStart();

                ParseLine(state, line);
            }
            return objects;
        }

        private static YamlObject CreateObject(Match header) => new()
        {
            ClassId = int.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture),
            FileId = long.Parse(header.Groups[2].Value, CultureInfo.InvariantCulture),
            Stripped = header.Groups[3].Success,
        };

        private static void ParseLine(ParseState state, string line)
        {
            int indent = 0;
            while (indent < line.Length && line[indent] == ' ')
                indent++;
            string body = line.Substring(indent);

            if (body == "-" || body.StartsWith("- ", StringComparison.Ordinal))
            {
                // List item: it belongs to the closest key at the same or a lower indentation.
                state.Pop(frame => frame.Indent > indent);
                Frame owner = state.Top;
                int index = owner != null ? ++owner.ListIndex : 0;
                state.Push(indent + 1, "[" + index.ToString(CultureInfo.InvariantCulture) + "]");

                body = body.Length > 2 ? body.Substring(2) : string.Empty;
                indent += 2;
                if (body.Length == 0)
                    return;
                if (!TrySplitKey(body, out string itemKey, out string itemValue))
                {
                    HandleValue(state, null, body);
                    return;
                }
                HandleKey(state, indent, itemKey, itemValue);
                return;
            }

            if (!TrySplitKey(body, out string key, out string value))
                return; // continuation of a multi-line scalar

            state.Pop(frame => frame.Indent >= indent);
            HandleKey(state, indent, key, value);
        }

        private static void HandleKey(ParseState state, int indent, string key, string value)
        {
            if (value.Length == 0)
            {
                state.Push(indent, key);
                return;
            }

            YamlObject current = state.Current;
            bool isRoot = state.Depth == 0;
            string path = state.BuildPath(key);

            if (isRoot)
            {
                switch (key)
                {
                    case "m_Name": current.Name = Unquote(value); break;
                    case "m_GameObject": current.GameObject = ParseLocalFileId(value); break;
                    case "m_Father": current.Father = ParseLocalFileId(value); break;
                    case "m_PrefabInstance": current.PrefabInstance = ParseLocalFileId(value); break;
                }
            }
            else if (path == "m_Modification.m_TransformParent")
            {
                current.TransformParent = ParseLocalFileId(value);
            }

            if (key == "propertyPath")
            {
                state.LastPropertyPath = Unquote(value);
            }
            else if (key == "value" && state.LastPropertyPath == "m_Name" && current.InstanceName == null
                     && path.StartsWith("m_Modification.m_Modifications", StringComparison.Ordinal))
            {
                current.InstanceName = Unquote(value);
            }

            YamlReference reference = ParseReference(path, value);
            if (reference?.Guid == null)
                return;

            if (isRoot && key == "m_Script")
            {
                current.Script = reference;
                return;
            }
            if (isRoot && key == "m_SourcePrefab")
            {
                current.SourcePrefab = reference;
                return;
            }
            if (ImplicitKeys.Contains(key))
                return;
            if (key == "objectReference")
                reference.OverriddenProperty = state.LastPropertyPath;
            current.References.Add(reference);
        }

        private static void HandleValue(ParseState state, string key, string value)
        {
            YamlReference reference = ParseReference(state.BuildPath(key), value);
            if (reference?.Guid != null)
                state.Current.References.Add(reference);
        }

        private static YamlReference ParseReference(string path, string value)
        {
            if (!value.StartsWith("{fileID:", StringComparison.Ordinal))
                return null;
            Match match = ReferencePattern.Match(value);
            if (!match.Success)
                return null;

            long fileId = long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!match.Groups[2].Success)
                return new YamlReference(path, fileId, null, 0);

            string guid = match.Groups[2].Value.ToLowerInvariant();
            int type = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            return new YamlReference(path, fileId, guid, type);
        }

        private static long ParseLocalFileId(string value)
        {
            Match match = ReferencePattern.Match(value);
            return match.Success ? long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        private static bool TrySplitKey(string body, out string key, out string value)
        {
            key = value = null;
            int colon = body.IndexOf(':');
            if (colon <= 0)
                return false;
            if (colon + 1 < body.Length && body[colon + 1] != ' ')
                return false;

            key = body.Substring(0, colon);
            if (key.IndexOf(' ') >= 0 || key[0] == '{' || key[0] == '\'' || key[0] == '"')
                return false;

            value = body.Substring(colon + 1).Trim();
            return true;
        }

        private static string Unquote(string value)
        {
            if (value.Length >= 2
                && ((value[0] == '\'' && value[value.Length - 1] == '\'')
                    || (value[0] == '"' && value[value.Length - 1] == '"')))
            {
                return value.Substring(1, value.Length - 2);
            }
            return value;
        }

        private sealed class Frame
        {
            public Frame(int indent, string name)
            {
                Indent = indent;
                Name = name;
            }

            public int Indent { get; }
            public string Name { get; }
            public int ListIndex { get; set; } = -1;
        }

        private sealed class ParseState
        {
            private readonly List<Frame> _frames = new();
            private readonly StringBuilder _pathBuilder = new();

            public YamlObject Current { get; private set; }
            public string LastPropertyPath { get; set; }
            public int Depth => _frames.Count;
            public Frame Top => _frames.Count > 0 ? _frames[_frames.Count - 1] : null;

            public void Reset(YamlObject current)
            {
                Current = current;
                _frames.Clear();
                LastPropertyPath = null;
            }

            public void Push(int indent, string name) => _frames.Add(new Frame(indent, name));

            public void Pop(Func<Frame, bool> shouldPop)
            {
                while (_frames.Count > 0 && shouldPop(_frames[_frames.Count - 1]))
                    _frames.RemoveAt(_frames.Count - 1);
            }

            public string BuildPath(string key)
            {
                _pathBuilder.Clear();
                foreach (Frame frame in _frames)
                    Append(frame.Name);
                if (key != null)
                    Append(key);
                return _pathBuilder.ToString();
            }

            private void Append(string name)
            {
                if (_pathBuilder.Length > 0 && name[0] != '[')
                    _pathBuilder.Append('.');
                _pathBuilder.Append(name);
            }
        }
    }
}
