using System;
using System.Linq;
using System.Reflection;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>
    /// Links scripts through their compiled types: inheritance, serialized field types,
    /// [RequireComponent], [CustomEditor] and [CustomPropertyDrawer]; and through what their code uses
    /// (singletons, other static members, component lookups: see <see cref="CodeUsageScanner"/>).
    /// Read-only (reflection only).
    /// </summary>
    public sealed class TypeLinkCollector : IGraphCollector
    {
        private const int ProgressInterval = 32;
        private const int MaxReportedFailures = 5;

        private static readonly FieldInfo CustomEditorTarget =
            typeof(CustomEditor).GetField("m_InspectedType", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo PropertyDrawerTarget =
            typeof(CustomPropertyDrawer).GetField("m_Type", BindingFlags.Instance | BindingFlags.NonPublic);

        public string DisplayName => "Script types and code usages";

        public bool Collect(DependencyGraph graph, ScanScope scope, ProgressCallback progress)
        {
            NodeFactory nodes = new(graph, scope);
            ScriptTypeIndex index = new(new UnityAssetNameResolver());
            var scripts = graph.Nodes
                .Where(n => n.InScope && n.Kind == NodeKind.Script && n.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .ToList();

            int failed = 0;
            for (int i = 0; i < scripts.Count; i++)
            {
                Node script = scripts[i];
                if (progress != null && i % ProgressInterval == 0 && progress(script.Path, (float)i / scripts.Count))
                    return false;

                Type type = index.GetType(script);
                if (type == null)
                    continue;
                if (script.ClassName == null)
                    script.ClassName = type.FullName;

                try
                {
                    CollectFrom(script, type, index, nodes);
                    foreach (CodeUsage usage in CodeUsageScanner.Scan(type, t => index.GetScriptGuid(t) != null))
                        Link(script, usage.Target, usage.Kind, usage.Description, index, nodes);
                }
                catch (Exception exception)
                {
                    // One unusual class must not stop the scan of the whole project: its links are left out.
                    failed++;
                    if (failed <= MaxReportedFailures)
                        Debug.LogWarning($"[Constellation] Code links of {script.Path} ({type.FullName}) skipped: {exception}");
                }
            }

            if (failed > MaxReportedFailures)
                Debug.LogWarning($"[Constellation] Code links skipped for {failed} scripts in all (only the first {MaxReportedFailures} are detailed).");
            progress?.Invoke("Done", 1f);
            return true;
        }

        private static void CollectFrom(Node script, Type type, ScriptTypeIndex index, NodeFactory nodes)
        {
            if (type.BaseType != null)
                Link(script, type.BaseType, EdgeKind.Inherits, $"class {type.Name} : {Pretty(type.BaseType)}", index, nodes);

            foreach (FieldTypeReference field in SerializedTypeWalker.GetReferencedTypes(type))
                Link(script, field.Type, EdgeKind.FieldType, $"{type.Name}.{field.Path} ({Pretty(field.Type)})", index, nodes);

            foreach (RequireComponent require in type.GetCustomAttributes<RequireComponent>(true))
            {
                foreach (Type required in new[] { require.m_Type0, require.m_Type1, require.m_Type2 })
                {
                    if (required != null)
                        Link(script, required, EdgeKind.RequiresComponent, $"[RequireComponent(typeof({required.Name}))] on {type.Name}", index, nodes);
                }
            }

            foreach (CustomEditor editor in type.GetCustomAttributes<CustomEditor>(false))
            {
                if (CustomEditorTarget?.GetValue(editor) is Type inspected)
                    Link(script, inspected, EdgeKind.EditorFor, $"[CustomEditor(typeof({inspected.Name}))] {type.Name}", index, nodes);
            }

            foreach (CustomPropertyDrawer drawer in type.GetCustomAttributes<CustomPropertyDrawer>(false))
            {
                if (PropertyDrawerTarget?.GetValue(drawer) is Type drawn)
                    Link(script, drawn, EdgeKind.EditorFor, $"[CustomPropertyDrawer(typeof({drawn.Name}))] {type.Name}", index, nodes);
            }
        }

        private static void Link(Node source, Type targetType, EdgeKind kind, string text, ScriptTypeIndex index, NodeFactory nodes)
        {
            string guid = index.GetScriptGuid(targetType);
            if (guid == null)
                return;
            Node target = nodes.GetByGuid(guid);
            if (target != null && target.Id != source.Id)
                nodes.Graph.AddEdge(source.Id, target.Id, kind, LinkDetail.FromText(kind, text));
        }

        private static string Pretty(Type type) => CodeUsageScanner.Pretty(type);
    }
}
