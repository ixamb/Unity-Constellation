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

        /// <summary>For scripts: full name of the class declared in the file, when it could be resolved.</summary>
        public string ClassName { get; internal set; }

        public string Name => System.IO.Path.GetFileName(Path);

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
