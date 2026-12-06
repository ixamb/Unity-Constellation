using System;

namespace Constellation.Editor.Core
{
    /// <summary>Organizes scripts by the namespace of their class, one map level per namespace part.</summary>
    public static class CodeNamespaces
    {
        public const string GlobalNamespace = "(global namespace)";
        public const string Unresolved = "(class not resolved)";

        /// <summary>
        /// Namespace of a type from its full name ("Game.UI.Menu" → "Game.UI", "Game.Menu+Item" → "Game"),
        /// "" for the global namespace, null when there is no type name.
        /// </summary>
        public static string GetNamespace(string fullTypeName)
        {
            if (string.IsNullOrEmpty(fullTypeName))
                return null;
            int nested = fullTypeName.IndexOf('+');
            string outer = nested >= 0 ? fullTypeName.Substring(0, nested) : fullTypeName;
            int dot = outer.LastIndexOf('.');
            return dot > 0 ? outer.Substring(0, dot) : string.Empty;
        }

        /// <summary>Group path of a script on the map: "Game/UI" for a class of the namespace Game.UI.</summary>
        public static string GetGroupPath(Node node)
        {
            string ns = GetNamespace(node.ClassName);
            if (ns == null)
                return Unresolved;
            return ns.Length == 0 ? GlobalNamespace : ns.Replace('.', '/');
        }

        /// <summary>Namespace of a group path ("Game/UI" → "Game.UI").</summary>
        public static string FromGroupPath(string path) =>
            path.StartsWith("(", StringComparison.Ordinal) ? path : path.Replace('/', '.');
    }
}
