using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Core
{
    /// <summary>Nature of a link between two nodes. An edge can carry several kinds at once.</summary>
    [Flags]
    public enum EdgeKind
    {
        None = 0,

        /// <summary>The source serializes a reference to the target asset.</summary>
        References = 1 << 0,

        /// <summary>The source contains a component (or object) whose script is the target.</summary>
        UsesScript = 1 << 1,

        /// <summary>The source (scene or prefab) contains an instance of the target prefab.</summary>
        PrefabInstance = 1 << 2,

        /// <summary>The source prefab is a variant of the target prefab.</summary>
        PrefabVariant = 1 << 3,

        /// <summary>The source script's class derives from the target script's class.</summary>
        Inherits = 1 << 4,

        /// <summary>A serialized field of the source script's class has the target script's type.</summary>
        FieldType = 1 << 5,

        /// <summary>The source script's class has [RequireComponent] on the target script's class.</summary>
        RequiresComponent = 1 << 6,

        /// <summary>The source script is a custom editor or property drawer for the target script's class.</summary>
        EditorFor = 1 << 7,

        /// <summary>Found by matching a string in code (Resources.Load, LoadScene, Addressables…). Heuristic.</summary>
        SoftReference = 1 << 8,

        /// <summary>
        /// The source script's code reads a singleton of the target script's class: a static field or property that
        /// returns that class (<c>GameManager.Instance</c>, <c>Audio.Current</c>, <c>Singleton&lt;T&gt;.Instance</c>…).
        /// </summary>
        SingletonAccess = 1 << 9,

        /// <summary>The source script's code uses another static member of the target script's class.</summary>
        StaticAccess = 1 << 10,

        /// <summary>
        /// The source script's code looks the target component up: <c>GetComponent&lt;T&gt;</c>, <c>AddComponent</c>,
        /// <c>FindObjectOfType</c>…
        /// </summary>
        ComponentLookup = 1 << 11,

        /// <summary>
        /// The source type (class, interface, struct, record, enum, delegate) is declared in the target script
        /// file. A file can declare several types; a partial type can be declared in several files.
        /// </summary>
        DeclaredIn = 1 << 12,

        /// <summary>
        /// The source type names the target type in any other way: parameter, return type, field that Unity does not
        /// serialize, local variable, creation, cast, call, type argument, attribute, constant, enum value.
        /// </summary>
        TypeUse = 1 << 13,
    }

    /// <summary>Where, inside the source asset, a link comes from (GameObject, component, field).</summary>
    public sealed class LinkDetail : IEquatable<LinkDetail>
    {
        /// <summary>A detail described by free text (code-level links).</summary>
        public static LinkDetail FromText(EdgeKind kind, string text) => new(kind, null, null, null) { Text = text };

        public LinkDetail(EdgeKind kind, string objectPath, string component, string property, bool isOverride = false)
        {
            Kind = kind;
            ObjectPath = objectPath;
            Component = component;
            Property = property;
            IsOverride = isOverride;
        }

        public EdgeKind Kind { get; }

        /// <summary>GameObject hierarchy path ("Root/Child"), or the sub-asset name, or null for the asset itself.</summary>
        public string ObjectPath { get; }

        /// <summary>Component or object type holding the reference (class name for scripts), or null.</summary>
        public string Component { get; }

        /// <summary>Serialized property path ("data", "items[2].prefab"), or null.</summary>
        public string Property { get; }

        /// <summary>True when the reference is a prefab instance override.</summary>
        public bool IsOverride { get; }

        /// <summary>Free-text description, used instead of the structured fields when set.</summary>
        public string Text { get; private set; }

        public override string ToString() => Describe(TrEnglish);

        /// <summary>The words that the collectors write around the names, in English, in <see cref="Text"/>.</summary>
        private static readonly Dictionary<string, string> WordKeys = new()
        {
            ["return type"] = "detail.return_type",
            ["parameter"] = "detail.parameter",
            ["constraint"] = "detail.constraint",
            ["lambda"] = "detail.lambda",
            ["base type"] = "detail.base_type",
            ["local variable"] = "detail.local_variable",
            ["attribute"] = "detail.attribute",
            ["in the source"] = "detail.in_source",
            ["in"] = "detail.in",
            ["on"] = "detail.on",
        };

        private static readonly Regex Words = new(
            @"(?<=\()(return type|constraint|lambda)(?=\))|(?<=\()parameter(?= \S+\)$)|(?<=: )(base type|local variable|constraint)$"
            + @"|(?<=: )attribute(?= \(\[|$)|(?<= )in the source$|(?<= )in(?= \S+\.cs$)|(?<=\] )on(?= \S+$)");

        /// <param name="translate">Applied to the words around the names (exports keep them in English).</param>
        public string Describe(Func<string, string> translate)
        {
            // Scripts can hold any text in their strings: those of soft references are shown as they are.
            if (Text != null)
                return Kind == EdgeKind.SoftReference ? Text : Words.Replace(Text, word => translate(WordKeys[word.Value]));

            StringBuilder text = new(string.IsNullOrEmpty(ObjectPath) ? translate("detail.asset") : ObjectPath);
            switch (Kind)
            {
                case EdgeKind.PrefabInstance:
                    return text.Append(' ').Append(translate("detail.prefab_instance")).ToString();
                case EdgeKind.PrefabVariant:
                    return text.Append(' ').Append(translate("detail.variant_base")).ToString();
                case EdgeKind.UsesScript:
                    return text.Append(" › ").Append(Component).Append(' ').Append(translate("detail.script")).ToString();
            }

            text.Append(" › ");
            if (IsOverride)
                text.Append(translate("detail.override")).Append(' ');
            if (!string.IsNullOrEmpty(Component))
            {
                text.Append(Component);
                if (!string.IsNullOrEmpty(Property))
                    text.Append('.');
            }
            if (!string.IsNullOrEmpty(Property))
                text.Append(Property);
            return text.ToString();
        }

        public bool Equals(LinkDetail other) =>
            other != null
            && Kind == other.Kind
            && IsOverride == other.IsOverride
            && ObjectPath == other.ObjectPath
            && Component == other.Component
            && Property == other.Property
            && Text == other.Text;

        public override bool Equals(object obj) => Equals(obj as LinkDetail);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Kind;
                hash = (hash * 397) ^ (ObjectPath?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (Component?.GetHashCode() ?? 0);
                hash = (hash * 397) ^ (Property?.GetHashCode() ?? 0);
                return (hash * 397) ^ (Text?.GetHashCode() ?? 0);
            }
        }
    }

    /// <summary>
    /// A directed link: <see cref="SourceId"/> depends on <see cref="TargetId"/>. There is at most one edge per
    /// (source, target) pair; every collector merges its kinds and details into it.
    /// </summary>
    public sealed class Edge
    {
        /// <summary>Details kept per edge; extra ones are only counted, to bound memory on huge scenes.</summary>
        public const int MaxDetails = 100;

        private readonly List<LinkDetail> _details = new();

        internal Edge(string sourceId, string targetId)
        {
            SourceId = sourceId;
            TargetId = targetId;
        }

        public string SourceId { get; }
        public string TargetId { get; }
        public EdgeKind Kinds { get; internal set; }
        public IReadOnlyList<LinkDetail> Details => _details;

        /// <summary>Number of details that were not stored because of <see cref="MaxDetails"/>.</summary>
        public int DroppedDetails { get; internal set; }

        public bool Has(EdgeKind kind) => (Kinds & kind) != 0;

        /// <summary>The node at the other end of the edge when walking in <paramref name="direction"/>.</summary>
        public string OtherEnd(LinkDirection direction) =>
            direction == LinkDirection.Dependencies ? TargetId : SourceId;

        internal void AddDetail(LinkDetail detail)
        {
            if (_details.Contains(detail))
                return;
            if (_details.Count >= MaxDetails)
            {
                DroppedDetails++;
                return;
            }
            _details.Add(detail);
        }

        /// <summary>Removes <paramref name="kinds"/> and their details. Returns true if no kind is left.</summary>
        internal bool RemoveKinds(EdgeKind kinds)
        {
            Kinds &= ~kinds;
            int removed = _details.RemoveAll(d => (d.Kind & kinds) != 0);
            if (removed > 0 && _details.Count == 0)
                DroppedDetails = 0;
            return Kinds == EdgeKind.None;
        }

        public override string ToString() => $"{SourceId} -{Kinds}-> {TargetId}";
    }
}
