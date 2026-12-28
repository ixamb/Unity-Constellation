using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Constellation.Editor.Core;

namespace Constellation.Editor.Export
{
    /// <summary>A set of nodes and the edges between them, ready to export.</summary>
    public sealed class GraphSlice
    {
        public GraphSlice(IEnumerable<Node> nodes, IEnumerable<Edge> edges, string description, Node center = null)
        {
            Nodes = nodes.ToList();
            HashSet<string> ids = new HashSet<string>(Nodes.Select(n => n.Id), StringComparer.Ordinal);
            Edges = edges.Where(e => ids.Contains(e.SourceId) && ids.Contains(e.TargetId)).ToList();
            Description = description;
            Center = center;
        }

        public List<Node> Nodes { get; }
        public List<Edge> Edges { get; }

        /// <summary>Human-readable scope, e.g. "Whole project" or "Arena.unity, depth 2".</summary>
        public string Description { get; }

        /// <summary>Center of a neighborhood export; null for the whole project.</summary>
        public Node Center { get; }

        public static GraphSlice FromGraph(DependencyGraph graph, string description = "Whole project") =>
            new(graph.Nodes, graph.Edges, description);

        public static GraphSlice FromNeighborhood(Neighborhood neighborhood, string description) =>
            new(neighborhood.Nodes, neighborhood.Edges, description, neighborhood.Center);
    }

    /// <summary>Export options shared by the text formats.</summary>
    public sealed class ExportOptions
    {
        /// <summary>Node fill color as "#RRGGBB".</summary>
        public Func<NodeKind, string> NodeColor { get; set; } = _ => "#AAAAAA";

        /// <summary>Edge color as "#RRGGBB".</summary>
        public Func<EdgeKind, string> EdgeColor { get; set; } = _ => "#888888";

        /// <summary>Groups nodes by folder (Graphviz clusters, Mermaid subgraphs).</summary>
        public bool GroupByFolder { get; set; } = true;
    }

    /// <summary>Writes a <see cref="GraphSlice"/> as JSON, Graphviz DOT, Mermaid or CSV. Pure C#.</summary>
    public static class GraphExporter
    {
        public const string Generator = "Unity-Constellation";

        private const EdgeKind CodeKinds = EdgeKind.Inherits | EdgeKind.FieldType | EdgeKind.RequiresComponent | EdgeKind.EditorFor
            | EdgeKind.SingletonAccess | EdgeKind.StaticAccess | EdgeKind.ComponentLookup | EdgeKind.DeclaredIn | EdgeKind.TypeUse;

        // ---------- JSON ----------

        /// <summary>Full-fidelity export: every node field, every edge kind and detail.</summary>
        public static string ToJson(GraphSlice slice, DateTime generatedAt)
        {
            StringBuilder json = new();
            json.Append("{\n");
            json.Append("  \"generator\": ").Append(Quote(Generator)).Append(",\n");
            json.Append("  \"generatedAt\": ").Append(Quote(generatedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture))).Append(",\n");
            json.Append("  \"scope\": ").Append(Quote(slice.Description)).Append(",\n");
            json.Append("  \"center\": ").Append(slice.Center == null ? "null" : Quote(slice.Center.Id)).Append(",\n");
            json.Append("  \"nodeCount\": ").Append(slice.Nodes.Count).Append(",\n");
            json.Append("  \"edgeCount\": ").Append(slice.Edges.Count).Append(",\n");

            json.Append("  \"nodes\": [");
            for (int i = 0; i < slice.Nodes.Count; i++)
            {
                Node node = slice.Nodes[i];
                json.Append(i == 0 ? "\n" : ",\n");
                json.Append("    {\"id\": ").Append(Quote(node.Id))
                    .Append(", \"path\": ").Append(Quote(node.Path))
                    .Append(", \"name\": ").Append(Quote(node.Name))
                    .Append(", \"kind\": ").Append(Quote(node.Kind.ToString()))
                    .Append(", \"type\": ").Append(QuoteOrNull(node.TypeName))
                    .Append(", \"class\": ").Append(QuoteOrNull(node.ClassName))
                    .Append(", \"inScope\": ").Append(node.InScope ? "true" : "false")
                    .Append('}');
            }
            json.Append(slice.Nodes.Count == 0 ? "],\n" : "\n  ],\n");

            json.Append("  \"edges\": [");
            for (int i = 0; i < slice.Edges.Count; i++)
            {
                Edge edge = slice.Edges[i];
                json.Append(i == 0 ? "\n" : ",\n");
                json.Append("    {\"source\": ").Append(Quote(edge.SourceId))
                    .Append(", \"target\": ").Append(Quote(edge.TargetId))
                    .Append(", \"kinds\": [").Append(string.Join(", ", GetKindNames(edge.Kinds).Select(Quote))).Append(']')
                    .Append(", \"details\": [").Append(string.Join(", ", edge.Details.Select(d => Quote(d.ToString())))).Append(']')
                    .Append(", \"droppedDetails\": ").Append(edge.DroppedDetails)
                    .Append('}');
            }
            json.Append(slice.Edges.Count == 0 ? "]\n" : "\n  ]\n");
            json.Append("}\n");
            return json.ToString();
        }

        // ---------- Graphviz ----------

        public static string ToDot(GraphSlice slice, ExportOptions options = null)
        {
            options ??= new ExportOptions();
            ShortIds ids = CreateShortIds(slice);
            StringBuilder dot = new();
            dot.Append("// ").Append(Generator).Append(" — ").Append(slice.Description.Replace('\n', ' ')).Append('\n');
            dot.Append("digraph Constellation {\n");
            dot.Append("  graph [rankdir=LR, bgcolor=\"#090C18\", fontcolor=\"#E1E6F5\", fontname=\"Helvetica\", fontsize=11];\n");
            dot.Append("  node [style=\"filled\", fontname=\"Helvetica\", fontsize=10, fontcolor=\"#101320\", color=\"#00000000\"];\n");
            dot.Append("  edge [fontname=\"Helvetica\", fontsize=8, fontcolor=\"#9AA3C0\", arrowsize=0.6];\n");

            foreach ((string folder, List<Node> members) in GroupNodes(slice, options.GroupByFolder))
            {
                string indent = "  ";
                if (folder != null)
                {
                    dot.Append("  subgraph cluster_").Append(ids.FolderId(folder)).Append(" {\n");
                    dot.Append("    label=").Append(DotQuote(folder)).Append("; color=\"#2A3150\"; style=\"rounded\";\n");
                    indent = "    ";
                }

                foreach (Node node in members)
                {
                    dot.Append(indent).Append(ids[node.Id])
                        .Append(" [label=").Append(DotQuote(node.Name))
                        .Append(", tooltip=").Append(DotQuote(node.Path))
                        .Append(", shape=").Append(GetDotShape(node.Kind))
                        .Append(", fillcolor=").Append(DotQuote(options.NodeColor(node.Kind)));
                    if (slice.Center == node)
                        dot.Append(", penwidth=3, color=\"#FFFFFF\"");
                    dot.Append("];\n");
                }

                if (folder != null)
                    dot.Append("  }\n");
            }

            foreach (Edge edge in slice.Edges)
            {
                dot.Append("  ").Append(ids[edge.SourceId]).Append(" -> ").Append(ids[edge.TargetId])
                    .Append(" [color=").Append(DotQuote(options.EdgeColor(edge.Kinds)))
                    .Append(", label=").Append(DotQuote(GetShortLabel(edge.Kinds)));
                if ((edge.Kinds & EdgeKind.SoftReference) != 0)
                    dot.Append(", style=dashed");
                else if ((edge.Kinds & CodeKinds) != 0 && (edge.Kinds & ~CodeKinds) == 0)
                    dot.Append(", style=dotted");
                dot.Append("];\n");
            }

            dot.Append("}\n");
            return dot.ToString();
        }

        // ---------- Mermaid ----------

        public static string ToMermaid(GraphSlice slice, ExportOptions options = null)
        {
            options ??= new ExportOptions();
            ShortIds ids = CreateShortIds(slice);
            StringBuilder mermaid = new();
            mermaid.Append("%% ").Append(Generator).Append(" — ").Append(slice.Description.Replace('\n', ' ')).Append('\n');
            mermaid.Append("flowchart LR\n");

            foreach ((string folder, List<Node> members) in GroupNodes(slice, options.GroupByFolder))
            {
                string indent = "  ";
                if (folder != null)
                {
                    mermaid.Append("  subgraph ").Append(ids.FolderId(folder)).Append("[\"").Append(MermaidEscape(folder)).Append("\"]\n");
                    indent = "    ";
                }

                foreach (Node node in members)
                {
                    (string open, string close) = GetMermaidShape(node.Kind);
                    mermaid.Append(indent).Append(ids[node.Id]).Append(open).Append('"').Append(MermaidEscape(node.Name)).Append('"').Append(close).Append('\n');
                }

                if (folder != null)
                    mermaid.Append("  end\n");
            }

            foreach (Edge edge in slice.Edges)
            {
                string arrow = (edge.Kinds & EdgeKind.SoftReference) != 0 ? "-.->"
                    : (edge.Kinds & (EdgeKind.PrefabInstance | EdgeKind.PrefabVariant)) != 0 ? "==>"
                    : "-->";
                mermaid.Append("  ").Append(ids[edge.SourceId]).Append(' ').Append(arrow)
                    .Append("|\"").Append(MermaidEscape(GetShortLabel(edge.Kinds))).Append("\"| ")
                    .Append(ids[edge.TargetId]).Append('\n');
            }

            foreach (IGrouping<NodeKind, Node> group in slice.Nodes.GroupBy(n => n.Kind).OrderBy(g => g.Key))
            {
                string style = group.Key.ToString().ToLowerInvariant();
                mermaid.Append("  classDef ").Append(style).Append(" fill:").Append(options.NodeColor(group.Key))
                    .Append(",stroke:#00000000,color:#101320\n");
                mermaid.Append("  class ").Append(string.Join(",", group.Select(n => ids[n.Id]))).Append(' ').Append(style).Append('\n');
            }
            if (slice.Center != null)
                mermaid.Append("  style ").Append(ids[slice.Center.Id]).Append(" stroke:#FFFFFF,stroke-width:3px\n");

            return mermaid.ToString();
        }

        // ---------- CSV ----------

        /// <summary>One line per unused asset: path, kind, whether nothing references it.</summary>
        public static string UnusedToCsv(IEnumerable<UnusedAsset> unused)
        {
            StringBuilder csv = new("path,kind,orphan\n");
            foreach (UnusedAsset item in unused)
            {
                csv.Append(CsvField(item.Node.Path)).Append(',')
                    .Append(item.Node.Kind).Append(',')
                    .Append(item.IsOrphan ? "true" : "false").Append('\n');
            }
            return csv.ToString();
        }

        // ---------- Helpers ----------

        /// <summary>Names of the individual flags set in <paramref name="kinds"/>.</summary>
        public static IEnumerable<string> GetKindNames(EdgeKind kinds) =>
            Enum.GetValues(typeof(EdgeKind)).Cast<EdgeKind>()
                .Where(k => k != EdgeKind.None && (kinds & k) == k)
                .Select(k => k.ToString());

        public static string GetShortLabel(EdgeKind kinds)
        {
            List<string> parts = new List<string>();
            if ((kinds & EdgeKind.PrefabVariant) != 0) parts.Add("variant");
            if ((kinds & EdgeKind.PrefabInstance) != 0) parts.Add("instance");
            if ((kinds & EdgeKind.UsesScript) != 0) parts.Add("script");
            if ((kinds & EdgeKind.Inherits) != 0) parts.Add("inherits");
            if ((kinds & EdgeKind.FieldType) != 0) parts.Add("field");
            if ((kinds & EdgeKind.RequiresComponent) != 0) parts.Add("requires");
            if ((kinds & EdgeKind.EditorFor) != 0) parts.Add("editor");
            if ((kinds & EdgeKind.SoftReference) != 0) parts.Add("soft");
            if ((kinds & EdgeKind.SingletonAccess) != 0) parts.Add("singleton");
            if ((kinds & EdgeKind.ComponentLookup) != 0) parts.Add("lookup");
            if ((kinds & EdgeKind.StaticAccess) != 0) parts.Add("static");
            if ((kinds & EdgeKind.TypeUse) != 0) parts.Add("type");
            if ((kinds & EdgeKind.DeclaredIn) != 0) parts.Add("declared in");
            if (parts.Count == 0 && (kinds & EdgeKind.References) != 0) parts.Add("ref");
            return string.Join(", ", parts);
        }

        private static string GetDotShape(NodeKind kind)
        {
            switch (kind)
            {
                case NodeKind.Scene: return "box3d";
                case NodeKind.Prefab: return "box";
                case NodeKind.Script: return "note";
                case NodeKind.ScriptableObject: return "component";
                case NodeKind.Settings: return "tab";
                case NodeKind.Missing: return "octagon";
                default: return "ellipse";
            }
        }

        private static (string open, string close) GetMermaidShape(NodeKind kind)
        {
            switch (kind)
            {
                case NodeKind.Scene: return ("[[", "]]");
                case NodeKind.Prefab: return ("[", "]");
                case NodeKind.Script: return ("[/", "/]");
                case NodeKind.ScriptableObject: return ("[(", ")]");
                case NodeKind.Settings: return ("{{", "}}");
                case NodeKind.Missing: return ("((", "))");
                default: return ("(", ")");
            }
        }

        private static IEnumerable<(string folder, List<Node> members)> GroupNodes(GraphSlice slice, bool byFolder)
        {
            if (!byFolder)
                return new[] { ((string)null, slice.Nodes) };
            return slice.Nodes
                .GroupBy(GetFolder)
                .OrderBy(g => g.Key ?? string.Empty, StringComparer.Ordinal)
                .Select(g => (g.Key, g.ToList()));
        }

        /// <summary>Parent folder of a project asset, or null for virtual nodes (missing, unresolved).</summary>
        private static string GetFolder(Node node)
        {
            if (node.Path.StartsWith("(", StringComparison.Ordinal))
                return null;
            int slash = node.Path.LastIndexOf('/');
            return slash > 0 ? node.Path.Substring(0, slash) : null;
        }

        private sealed class ShortIds
        {
            private readonly Dictionary<string, string> _nodeIds = new(StringComparer.Ordinal);
            private readonly Dictionary<string, string> _folderIds = new(StringComparer.Ordinal);

            public string this[string nodeId] => _nodeIds[nodeId];

            public void Add(string nodeId) => _nodeIds[nodeId] = "n" + _nodeIds.Count.ToString(CultureInfo.InvariantCulture);

            public string FolderId(string folder)
            {
                if (!_folderIds.TryGetValue(folder, out string id))
                    _folderIds[folder] = id = "f" + _folderIds.Count.ToString(CultureInfo.InvariantCulture);
                return id;
            }
        }

        /// <summary>GUIDs are not valid identifiers in every format: nodes get short sequential ids.</summary>
        private static ShortIds CreateShortIds(GraphSlice slice)
        {
            ShortIds ids = new();
            foreach (Node node in slice.Nodes)
                ids.Add(node.Id);
            return ids;
        }

        private static string Quote(string value)
        {
            StringBuilder quoted = new StringBuilder(value.Length + 2).Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': quoted.Append("\\\""); break;
                    case '\\': quoted.Append("\\\\"); break;
                    case '\n': quoted.Append("\\n"); break;
                    case '\r': quoted.Append("\\r"); break;
                    case '\t': quoted.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                            quoted.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            quoted.Append(c);
                        break;
                }
            }
            return quoted.Append('"').ToString();
        }

        private static string QuoteOrNull(string value) => value == null ? "null" : Quote(value);

        private static string DotQuote(string value) =>
            "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";

        /// <summary>Mermaid labels: quotes and markup characters become HTML entities.</summary>
        private static string MermaidEscape(string value) =>
            value.Replace("#", "#35;").Replace("&", "#38;").Replace("\"", "#quot;").Replace("<", "#60;").Replace(">", "#62;")
                .Replace("|", "#124;").Replace("\n", " ");

        private static string CsvField(string value) =>
            value.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
