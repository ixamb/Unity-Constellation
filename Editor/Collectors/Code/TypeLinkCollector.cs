using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>
    /// Code types and the links between them. Every class, interface, struct, record, enum and delegate declared in
    /// the scanned script files becomes a node (read from the source, so a file declaring several types gives
    /// several nodes), linked to its file. Then, from the compiled types: inheritance and implemented interfaces,
    /// serialized field types, [RequireComponent], [CustomEditor] and [CustomPropertyDrawer]; and what their code
    /// uses (singletons, other static members, component lookups: see <see cref="CodeUsageScanner"/>). Two types
    /// without any of these links get a plain one when one names the other in any other way.
    /// Read-only (source text and reflection).
    /// </summary>
    public sealed class TypeLinkCollector : IGraphCollector
    {
        private const int ProgressInterval = 32;
        private const int MaxReportedFailures = 5;

        private static readonly FieldInfo CustomEditorTarget =
            typeof(CustomEditor).GetField("m_InspectedType", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo PropertyDrawerTarget =
            typeof(CustomPropertyDrawer).GetField("m_Type", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>Unity base classes named in the description of a type (the first one met going up).</summary>
        private static readonly string[] UnityBases =
        {
            "MonoBehaviour", "ScriptableObject", "StateMachineBehaviour", "EditorWindow", "Editor", "PropertyDrawer",
            "DecoratorDrawer", "ScriptedImporter", "AssetPostprocessor", "Component", "Attribute", "PropertyAttribute",
        };

        public string DisplayName => "scan_step.types";

        /// <summary>Source of a script file (tests replace it); by default read from disk.</summary>
        public Func<Node, string> ReadSource { get; set; } = ReadFromDisk;

        private sealed class Context
        {
            public DependencyGraph Graph;
            public NodeFactory Nodes;
            public ScriptTypeIndex Index;
            public readonly Dictionary<Type, Node> NodeOfType = new();
        }

        public bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress)
        {
            UnityAssetNameResolver names = new();
            Context context = new()
            {
                Graph = graph,
                Nodes = new NodeFactory(graph, scope),
                Index = new ScriptTypeIndex(names),
            };

            // 1. Types declared in each script, read from the source.
            CodeTypeNodes.Unbind(graph);
            List<(Node file, CodeMentions mentions)> sources = new List<(Node file, CodeMentions mentions)>();
            List<Node> files = graph.Nodes
                .Where(n => n.InScope && !n.IsCodeType && n.Kind == NodeKind.Script && n.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Path, StringComparer.Ordinal)
                .ToList();
            for (int i = 0; i < files.Count; i++)
            {
                Node file = files[i];
                if (progress != null && i % ProgressInterval == 0 && progress(file.Path, 0.4f * i / files.Count))
                    return false;

                List<DeclaredCodeType> declared;
                CodeMentions mentions = new();
                try
                {
                    declared = CSharpDeclarationReader.Read(ReadSource(file), mentions);
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    declared = new List<DeclaredCodeType>();
                }

                Type unityClass = names.GetScriptClass(file.Id);
                DeclaredCodeType main = CodeTypeNodes.ChooseMain(file, declared, unityClass?.FullName);
                file.ClassName = main?.FullName ?? unityClass?.FullName ?? context.Index.GetType(file)?.FullName;
                CodeTypeNodes.Declare(graph, file, declared);
                sources.Add((file, mentions));
            }
            CodeTypeNodes.UpdateCounts(graph);

            // 2. Compiled types: exact kind, Unity base class, and the links.
            List<Node> types = graph.Nodes.Where(n => n.IsCodeType).OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            List<(Node node, Type type)> compiled = new List<(Node node, Type type)>();
            foreach (Node node in types)
            {
                Type type = context.Index.FindType(node.ClassName);
                if (type == null)
                    continue;
                Refine(node, type);
                context.NodeOfType[type] = node;
                compiled.Add((node, type));
            }

            int failed = 0;
            for (int i = 0; i < compiled.Count; i++)
            {
                (Node node, Type type) = compiled[i];
                if (progress != null && i % ProgressInterval == 0 && progress(node.Name, 0.4f + 0.6f * i / compiled.Count))
                    return false;
                try
                {
                    CollectFrom(node, type, context);
                    foreach (CodeUsage usage in CodeUsageScanner.ScanOwnCode(type, used => ProjectTypeOf(used, context)))
                        Link(node, usage.Target, usage.Kind, usage.Description, context);
                    foreach (CodeUsage usage in CodeUsageScanner.ScanTypeUses(type, used => ProjectTypeOf(used, context)))
                        LinkTypeUse(graph, node, ResolveTarget(usage.Target, context), usage.Description);
                }
                catch (Exception exception)
                {
                    // One unusual type must not stop the scan of the whole project: its links are left out.
                    failed++;
                    if (failed <= MaxReportedFailures)
                        Debug.LogWarning($"[Constellation] Code links of {node.Path} ({type.FullName}) skipped: {exception}");
                }
            }

            if (failed > MaxReportedFailures)
                Debug.LogWarning($"[Constellation] Code links skipped for {failed} types in all (only the first {MaxReportedFailures} are detailed).");

            // 3. Uses that the compiled code no longer shows: constants, enum values, nameof, code of an #if that is off.
            ILookup<string, string> declaredNames = CodeMentions.Index(graph.Nodes.Where(n => n.IsCodeType).Select(n => n.ClassName));
            foreach ((Node file, CodeMentions mentions) in sources)
            {
                foreach (CodeMention mention in mentions.Names)
                {
                    string target = mentions.Resolve(mention, declaredNames);
                    if (target != null && graph.TryGetNode(CodeTypeNodes.GetId(mention.Owner ?? file.ClassName), out Node source)
                                       && graph.TryGetNode(CodeTypeNodes.GetId(target), out Node used))
                        LinkTypeUse(graph, source, used, $"{source.Name}: {mention.Name} in the source");
                }
            }

            // 4. Links of assets to scripts now go to the scripts' main types.
            CodeTypeNodes.Bind(graph);
            progress?.Invoke("Done", 1f);
            return true;
        }

        private static string ReadFromDisk(Node file) => File.ReadAllText(AssetFiles.GetPhysicalPath(file.Path));

        /// <summary>Kind and modifiers from the compiled type (more reliable than the source), and its Unity base class.</summary>
        private static void Refine(Node node, Type type)
        {
            if (type.IsInterface)
                node.CodeType = CodeTypeKind.Interface;
            else if (type.IsEnum)
                node.CodeType = CodeTypeKind.Enum;
            else if (typeof(Delegate).IsAssignableFrom(type))
                node.CodeType = CodeTypeKind.Delegate;
            else if (type.IsValueType)
                node.CodeType = node.CodeType == CodeTypeKind.Record ? CodeTypeKind.Record : CodeTypeKind.Struct;
            else
                node.CodeType = node.CodeType == CodeTypeKind.Record || type.GetMethod("<Clone>$") != null ? CodeTypeKind.Record : CodeTypeKind.Class;

            CodeTypeTraits traits = CodeTypeTraits.None;
            if (type.IsClass && type.IsAbstract && type.IsSealed)
                traits |= CodeTypeTraits.Static;
            else if (type.IsClass && type.IsAbstract)
                traits |= CodeTypeTraits.Abstract;
            if (CodeUsageScanner.IsEntryPoint(type))
                traits |= CodeTypeTraits.EntryPoint;
            if (CodeUsageScanner.KeepsStaticState(type))
                traits |= CodeTypeTraits.StaticState;
            node.CodeTraits = traits;

            for (Type current = type.BaseType; current != null; current = current.BaseType)
            {
                if (Array.IndexOf(UnityBases, current.Name) >= 0 && current.Namespace != null && current.Namespace.StartsWith("Unity", StringComparison.Ordinal))
                {
                    node.Relocate(node.Path, NodeKind.Script, current.Name, node.InScope);
                    node.ClassName = type.FullName;
                    break;
                }
            }
        }

        /// <summary>The project type to link to for a used type: its own node, else the node of the type declaring it.</summary>
        private static Type ProjectTypeOf(Type used, Context context)
        {
            for (Type current = used; current != null; current = current.DeclaringType)
            {
                Type definition = CodeUsageScanner.Normalize(current);
                if (definition != null && (context.NodeOfType.ContainsKey(definition) || context.Index.GetScriptGuid(definition) != null))
                    return definition;
            }
            return null;
        }

        private static void CollectFrom(Node node, Type type, Context context)
        {
            if (type.BaseType != null && !type.IsValueType && !type.IsEnum && !typeof(Delegate).IsAssignableFrom(type))
                Link(node, type.BaseType, EdgeKind.Inherits, $"{CodeTypeNodes.KindKeyword(node.CodeType)} {type.Name} : {Pretty(type.BaseType)}", context);

            // Interfaces declared by this type (not those it gets from its base class or other interfaces).
            Type[] all = type.GetInterfaces();
            HashSet<Type> inherited = new HashSet<Type>(type.BaseType?.GetInterfaces() ?? Type.EmptyTypes);
            foreach (Type implemented in all)
                inherited.UnionWith(implemented.GetInterfaces());
            foreach (Type implemented in all.Where(i => !inherited.Contains(i)))
                Link(node, implemented, EdgeKind.Inherits, $"{CodeTypeNodes.KindKeyword(node.CodeType)} {type.Name} : {Pretty(implemented)}", context);

            foreach (FieldTypeReference field in SerializedTypeWalker.GetReferencedTypes(type))
                Link(node, field.Type, EdgeKind.FieldType, $"{type.Name}.{field.Path} ({Pretty(field.Type)})", context);

            foreach (RequireComponent require in type.GetCustomAttributes<RequireComponent>(true))
            {
                foreach (Type required in new[] { require.m_Type0, require.m_Type1, require.m_Type2 })
                {
                    if (required != null)
                        Link(node, required, EdgeKind.RequiresComponent, $"[RequireComponent(typeof({required.Name}))] on {type.Name}", context);
                }
            }

            foreach (CustomEditor editor in type.GetCustomAttributes<CustomEditor>(false))
            {
                if (CustomEditorTarget?.GetValue(editor) is Type inspected)
                    Link(node, inspected, EdgeKind.EditorFor, $"[CustomEditor(typeof({inspected.Name}))] {type.Name}", context);
            }

            foreach (CustomPropertyDrawer drawer in type.GetCustomAttributes<CustomPropertyDrawer>(false))
            {
                if (PropertyDrawerTarget?.GetValue(drawer) is Type drawn)
                    Link(node, drawn, EdgeKind.EditorFor, $"[CustomPropertyDrawer(typeof({drawn.Name}))] {type.Name}", context);
            }
        }

        /// <summary>A plain "uses" link, unless a more precise one already joins the two types.</summary>
        private static void LinkTypeUse(DependencyGraph graph, Node source, Node target, string text)
        {
            if (target == null || target.Id == source.Id)
                return;
            if (!graph.TryGetEdge(source.Id, target.Id, out Edge edge) || (edge.Kinds & ~EdgeKind.DeclaredIn) == EdgeKind.None || edge.Has(EdgeKind.TypeUse))
                graph.AddEdge(source.Id, target.Id, EdgeKind.TypeUse, LinkDetail.FromText(EdgeKind.TypeUse, text));
        }

        private static void Link(Node source, Type targetType, EdgeKind kind, string text, Context context)
        {
            Node target = ResolveTarget(targetType, context);
            if (target != null && target.Id != source.Id)
                context.Graph.AddEdge(source.Id, target.Id, kind, LinkDetail.FromText(kind, text));
        }

        /// <summary>
        /// Node of a used type: its own type node, else the one of the type declaring it; for a type of a script not
        /// read (a package outside the scan), the script file, as Unity knows it.
        /// </summary>
        private static Node ResolveTarget(Type type, Context context)
        {
            for (Type current = type; current != null; current = current.DeclaringType)
            {
                Type definition = CodeUsageScanner.Normalize(current);
                if (definition != null && context.NodeOfType.TryGetValue(definition, out Node node))
                    return node;
            }

            Type outermost = CodeUsageScanner.GetOutermost(type);
            string guid = context.Index.GetScriptGuid(outermost);
            Node file = guid != null ? context.Nodes.GetByGuid(guid) : null;
            if (file != null && file.IsFileWithTypes)
                return CodeTypeNodes.GetMainType(context.Graph, file) ?? file;
            return file;
        }

        private static string Pretty(Type type) => CodeUsageScanner.Pretty(type);
    }
}
