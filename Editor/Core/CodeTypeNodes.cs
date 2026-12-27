using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Code types as nodes of the graph. Each class, interface, struct, record, enum and delegate declared in a
    /// scanned script file is a node ("type:Game.Player") linked to its file by <see cref="EdgeKind.DeclaredIn"/>.
    /// Asset collectors still link assets to script files (Unity references the file); <see cref="Bind"/> moves
    /// those links to the file's main type, <see cref="Unbind"/> moves them back before the types are read again.
    /// Pure C#.
    /// </summary>
    public static class CodeTypeNodes
    {
        /// <summary>Links that follow a script to its main type: what assets and soft references point to.</summary>
        public const EdgeKind AssetLinkKinds =
            EdgeKind.References | EdgeKind.UsesScript | EdgeKind.PrefabInstance | EdgeKind.PrefabVariant | EdgeKind.SoftReference;

        public static string GetId(string fullName) => Node.CodeTypeIdPrefix + fullName;

        /// <summary>
        /// Adds the types declared in <paramref name="file"/>, linked to it. A type already declared in another file
        /// (partial) is linked to both; its path is the file named after it when there is one.
        /// </summary>
        public static List<Node> Declare(DependencyGraph graph, Node file, IEnumerable<DeclaredCodeType> types)
        {
            List<Node> nodes = new List<Node>();
            string fileName = NodePaths.GetFileNameWithoutExtension(file.Path);
            foreach (DeclaredCodeType type in types)
            {
                string id = GetId(type.FullName);
                bool existed = graph.TryGetNode(id, out Node node);
                if (!existed)
                {
                    node = graph.AddOrGetNode(id, file.Path, NodeKind.Script, null, file.InScope);
                    node.CodeType = type.Kind;
                    node.DisplayName = type.DisplayName;
                    node.ClassName = type.FullName;
                }
                else if (!type.IsNested && type.Name == fileName && NodePaths.GetFileNameWithoutExtension(node.Path) != fileName)
                {
                    node.Relocate(file.Path, NodeKind.Script, node.TypeName, node.InScope || file.InScope);
                    node.ClassName = type.FullName;
                }
                node.CodeTraits |= type.Traits;
                node.Summary ??= type.Summary;
                graph.AddEdge(id, file.Id, EdgeKind.DeclaredIn, LinkDetail.FromText(EdgeKind.DeclaredIn,
                    $"{KindKeyword(type.Kind)} {type.DisplayName} in {NodePaths.GetFileName(file.Path)}"));
                nodes.Add(node);
            }
            return nodes;
        }

        /// <summary>
        /// The main type of a file: the one Unity attaches to objects (<paramref name="unityClass"/>, when declared
        /// there), else the top-level type named after the file, else the first top-level type.
        /// </summary>
        public static DeclaredCodeType ChooseMain(Node file, IReadOnlyList<DeclaredCodeType> types, string unityClass)
        {
            if (types.Count == 0)
                return null;
            string fileName = NodePaths.GetFileNameWithoutExtension(file.Path);
            return types.FirstOrDefault(t => t.FullName == unityClass)
                   ?? types.FirstOrDefault(t => !t.IsNested && t.Name == fileName)
                   ?? types.FirstOrDefault(t => !t.IsNested)
                   ?? types[0];
        }

        /// <summary>Counts, on files and on types, how many types each script file declares.</summary>
        public static void UpdateCounts(DependencyGraph graph)
        {
            Dictionary<string, int> countOfPath = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Node node in graph.Nodes)
            {
                if (node.IsCodeType)
                    continue;
                int count = graph.GetIncoming(node.Id).Count(e => e.Has(EdgeKind.DeclaredIn));
                node.FileTypeCount = count;
                if (count > 0)
                    countOfPath[node.Path] = count;
            }
            foreach (Node node in graph.Nodes)
            {
                if (node.IsCodeType)
                    node.FileTypeCount = countOfPath.TryGetValue(node.Path, out int count) ? count : 1;
            }
        }

        /// <summary>Moves the links of assets and soft references from each script file to its main type.</summary>
        public static void Bind(DependencyGraph graph)
        {
            foreach (Node file in graph.Nodes.Where(n => n.IsFileWithTypes).ToList())
            {
                Node main = GetMainType(graph, file);
                if (main != null)
                    graph.MoveEdges(file.Id, main.Id, AssetLinkKinds);
            }
        }

        /// <summary>Removes every code type, after moving their links of assets back to their script file.</summary>
        public static void Unbind(DependencyGraph graph)
        {
            foreach (Node type in graph.Nodes.Where(n => n.IsCodeType).ToList())
            {
                Node file = GetFile(graph, type);
                if (file != null)
                    graph.MoveEdges(type.Id, file.Id, AssetLinkKinds);
                graph.RemoveNode(type.Id);
            }
            foreach (Node node in graph.Nodes)
                node.FileTypeCount = 0;
        }

        /// <summary>The script file of a type (the one its path names), or null.</summary>
        public static Node GetFile(DependencyGraph graph, Node type)
        {
            Node first = null;
            foreach (Edge edge in graph.GetOutgoing(type.Id))
            {
                if (!edge.Has(EdgeKind.DeclaredIn) || !graph.TryGetNode(edge.TargetId, out Node file))
                    continue;
                if (file.Path == type.Path)
                    return file;
                first ??= file;
            }
            return first;
        }

        /// <summary>The main type of a script file (see <see cref="ChooseMain"/>), or null.</summary>
        public static Node GetMainType(DependencyGraph graph, Node file)
        {
            if (file.ClassName != null && graph.TryGetNode(GetId(file.ClassName), out Node main) && main.IsCodeType)
                return main;
            return null;
        }

        /// <summary>The types a script file declares.</summary>
        public static IEnumerable<Node> GetTypes(DependencyGraph graph, Node file)
        {
            foreach (Edge edge in graph.GetIncoming(file.Id))
            {
                if (edge.Has(EdgeKind.DeclaredIn) && graph.TryGetNode(edge.SourceId, out Node type))
                    yield return type;
            }
        }

        public static string KindKeyword(CodeTypeKind kind)
        {
            switch (kind)
            {
                case CodeTypeKind.Class: return "class";
                case CodeTypeKind.Interface: return "interface";
                case CodeTypeKind.Struct: return "struct";
                case CodeTypeKind.Record: return "record";
                case CodeTypeKind.Enum: return "enum";
                case CodeTypeKind.Delegate: return "delegate";
                default: return "type";
            }
        }

        /// <summary>"abstract class", "static class", "interface"…</summary>
        public static string Describe(Node node)
        {
            string keyword = KindKeyword(node.CodeType);
            if ((node.CodeTraits & CodeTypeTraits.Static) != 0)
                return "static " + keyword;
            if ((node.CodeTraits & CodeTypeTraits.Abstract) != 0 && node.CodeType != CodeTypeKind.Interface)
                return "abstract " + keyword;
            return keyword;
        }
    }
}
