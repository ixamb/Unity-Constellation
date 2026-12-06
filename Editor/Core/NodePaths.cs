namespace Constellation.Editor.Core
{
    /// <summary>
    /// File name and extension of a node path, without System.IO: under Mono, Path.GetFileName / GetExtension throw
    /// on characters that are not allowed in file names (quotes, &lt;, &gt;, |…), and some nodes are not files at all
    /// ("(unresolved Resources.Load("Bosses/Boss"))", "(missing guid)"). These never throw.
    /// </summary>
    public static class NodePaths
    {
        /// <summary>True for nodes that are not files: their path is a description in parentheses.</summary>
        public static bool IsVirtual(string path) => path != null && path.StartsWith("(", System.StringComparison.Ordinal);

        /// <summary>"Assets/Game/Player.prefab" → "Player.prefab"; a virtual path is returned whole.</summary>
        public static string GetFileName(string path)
        {
            if (string.IsNullOrEmpty(path) || IsVirtual(path))
                return path ?? string.Empty;
            int separator = System.Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
            return separator >= 0 ? path.Substring(separator + 1) : path;
        }

        /// <summary>"Assets/Game/Player.prefab" → ".prefab"; "" when there is none (or for a virtual path).</summary>
        public static string GetExtension(string path)
        {
            if (IsVirtual(path))
                return string.Empty;
            string name = GetFileName(path);
            int dot = name.LastIndexOf('.');
            return dot >= 0 && dot < name.Length - 1 ? name.Substring(dot) : string.Empty;
        }

        /// <summary>"Assets/Game/Player.prefab" → "Player".</summary>
        public static string GetFileNameWithoutExtension(string path)
        {
            string name = GetFileName(path);
            if (IsVirtual(path))
                return name;
            int dot = name.LastIndexOf('.');
            return dot >= 0 ? name.Substring(0, dot) : name;
        }
    }
}
