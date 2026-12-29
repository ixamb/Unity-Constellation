namespace Constellation.Editor.Core
{
    /// <summary>Broad category of a node, used for display, sorting and filtering.</summary>
    public enum NodeKind
    {
        Other,
        Scene,
        Prefab,
        Script,
        ScriptableObject,
        Material,
        Shader,
        Texture,
        Model,
        Animation,
        Audio,
        Font,

        /// <summary>A GUID referenced by an asset but not found in the project (deleted or never imported).</summary>
        Missing,

        /// <summary>A project settings file (ProjectSettings/*.asset), used as a root of the project.</summary>
        Settings,
    }

    /// <summary>What a code type node declares (<see cref="Node.CodeType"/>); None for every other node.</summary>
    public enum CodeTypeKind : byte
    {
        None,
        Class,
        Interface,
        Struct,

        /// <summary>record, record class or record struct.</summary>
        Record,
        Enum,
        Delegate,
    }

    /// <summary>Modifiers of a code type that change how it is used.</summary>
    [System.Flags]
    public enum CodeTypeTraits : byte
    {
        None = 0,
        Abstract = 1 << 0,
        Static = 1 << 1,

        /// <summary>Called by Unity itself ([RuntimeInitializeOnLoadMethod], [MenuItem], custom editors…).</summary>
        EntryPoint = 1 << 2,

        /// <summary>Keeps static state that can change: using its static members is a global access.</summary>
        StaticState = 1 << 3,
    }

    /// <summary>
    /// A vertex of the dependency graph. In phase 1 every node is an asset, identified by its GUID.
    /// </summary>
    public sealed class Node
    {
        public Node(string id, string path, NodeKind kind, string typeName, bool inScope)
        {
            Id = id;
            Path = path;
            Kind = kind;
            TypeName = typeName;
            InScope = inScope;
        }

        /// <summary>Stable identifier (asset GUID).</summary>
        public string Id { get; }

        /// <summary>Project-relative asset path (updated when the asset moves).</summary>
        public string Path { get; private set; }

        public NodeKind Kind { get; private set; }

        /// <summary>Name of the main asset type, or null if unknown.</summary>
        public string TypeName { get; private set; }

        /// <summary>
        /// True when the node's own dependencies were collected. Out-of-scope nodes only appear
        /// as targets of in-scope nodes (e.g. a package asset when packages are not scanned).
        /// </summary>
        public bool InScope { get; internal set; }

        /// <summary>
        /// For a script file: full name of its main type (the one Unity attaches to objects, or the one named after
        /// the file). For a code type: its own full name, reflection style ("Game.Player+State", "Game.Pool`1").
        /// </summary>
        public string ClassName { get; internal set; }

        /// <summary>
        /// A code type (class, interface…) declared in a script file: its <see cref="Path"/> is the file's, its
        /// <see cref="Kind"/> is <see cref="NodeKind.Script"/>, its id starts with <see cref="CodeTypeIdPrefix"/>.
        /// None for assets, script files included.
        /// </summary>
        public CodeTypeKind CodeType { get; internal set; }

        public CodeTypeTraits CodeTraits { get; internal set; }

        /// <summary>
        /// Number of code types declared in this node's script file (for a file, the types it declares; for a type,
        /// the types of its file, itself included); 0 when unknown or not code.
        /// </summary>
        public int FileTypeCount { get; internal set; }

        public bool IsCodeType => CodeType != CodeTypeKind.None;

        /// <summary>Code types: the &lt;summary&gt; of their XML documentation, as plain text; null when none.</summary>
        public string Summary { get; internal set; }

        /// <summary>Script file that declares code types: on the map, its types are shown instead of it.</summary>
        public bool IsFileWithTypes => !IsCodeType && FileTypeCount > 0;

        /// <summary>An element of the project as counted to the user: missing ones included, but no script file besides its types.</summary>
        public bool IsProjectElement => (InScope || Kind == NodeKind.Missing) && !IsFileWithTypes;

        /// <summary>Prefix of the ids of code type nodes ("type:Game.Player").</summary>
        public const string CodeTypeIdPrefix = "type:";

        private string _displayName;

        /// <summary>The file name for assets ("Player.prefab"); the type name for code types ("Player.State", "Pool&lt;T&gt;").</summary>
        public string Name => _displayName ?? NodePaths.GetFileName(Path);

        /// <summary>Name shown instead of the file name (code types).</summary>
        internal string DisplayName
        {
            get => _displayName;
            set => _displayName = value;
        }

        /// <summary>Updates an asset that was moved, re-imported as another type, deleted or restored.</summary>
        internal void Relocate(string path, NodeKind kind, string typeName, bool inScope)
        {
            Path = path;
            Kind = kind;
            TypeName = typeName;
            InScope = inScope;
            ClassName = null;
        }

        public override string ToString() => $"{Kind} {Path}";
    }
}
