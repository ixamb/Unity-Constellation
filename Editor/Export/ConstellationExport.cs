using System;
using System.IO;
using Constellation.Editor.Core;
using Constellation.Editor.Index;
using Constellation.Editor.UI;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Export
{
    public enum ExportFormat
    {
        Json,
        Dot,
        Mermaid,
    }

    /// <summary>
    /// Saves exports to disk or the clipboard. Files go outside Assets/ by default so that exporting never
    /// adds anything to the project; saving inside Assets/ asks for confirmation first.
    /// </summary>
    public static class ConstellationExport
    {
        /// <summary>Mermaid renderers become unusable on very large graphs.</summary>
        public const int MermaidWarningThreshold = 400;

        public static string GetExtension(ExportFormat format)
        {
            switch (format)
            {
                case ExportFormat.Dot: return "dot";
                case ExportFormat.Mermaid: return "mmd";
                default: return "json";
            }
        }

        public static string Render(GraphSlice slice, ExportFormat format)
        {
            ExportOptions options = new()
            {
                NodeColor = kind => "#" + ColorUtility.ToHtmlStringRGB(ConstellationPalette.GetNodeColor(kind)),
                EdgeColor = kinds => "#" + ColorUtility.ToHtmlStringRGB(ConstellationPalette.GetEdgeColor(kinds)),
            };
            switch (format)
            {
                case ExportFormat.Dot: return GraphExporter.ToDot(slice, options);
                case ExportFormat.Mermaid: return GraphExporter.ToMermaid(slice, options);
                default: return GraphExporter.ToJson(slice, DateTime.Now);
            }
        }

        /// <summary>Asks for a destination and writes the export. Returns the path, or null if canceled.</summary>
        public static string SaveWithDialog(GraphSlice slice, ExportFormat format, string defaultName)
        {
            if (format == ExportFormat.Mermaid && slice.Nodes.Count > MermaidWarningThreshold
                && !EditorUtility.DisplayDialog("Constellation export",
                    $"This graph has {slice.Nodes.Count} nodes. Mermaid renderers struggle above ~{MermaidWarningThreshold}: "
                    + "consider JSON or Graphviz, or export a constellation instead.", "Export anyway", "Cancel"))
            {
                return null;
            }

            string extension = GetExtension(format);
            string path = EditorUtility.SaveFilePanel("Export Constellation", GetProjectRoot(), $"{defaultName}.{extension}", extension);
            return string.IsNullOrEmpty(path) ? null : WriteText(path, Render(slice, format), interactive: true);
        }

        public static string SaveUnusedCsvWithDialog()
        {
            string path = EditorUtility.SaveFilePanel("Export unused assets", GetProjectRoot(), "UnusedAssets.csv", "csv");
            return string.IsNullOrEmpty(path)
                ? null
                : WriteText(path, GraphExporter.UnusedToCsv(ConstellationIndex.GetUnusedAssets()), interactive: true);
        }

        public static void CopyToClipboard(GraphSlice slice, ExportFormat format)
        {
            EditorGUIUtility.systemCopyBuffer = Render(slice, format);
            Debug.Log($"[Constellation] {format} export of {slice.Description} copied to the clipboard ({slice.Nodes.Count} nodes, {slice.Edges.Count} links).");
        }

        /// <summary>Writes the file. In interactive mode, writing inside Assets/ must be confirmed.</summary>
        public static string WriteText(string path, string text, bool interactive)
        {
            string fullPath = Path.GetFullPath(path);
            string assetsPath = Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar;
            if (interactive && fullPath.StartsWith(assetsPath, StringComparison.Ordinal)
                && !EditorUtility.DisplayDialog("Constellation export",
                    "This file is inside Assets/: Unity will import it into the project. Save it there anyway?", "Save", "Cancel"))
            {
                return null;
            }

            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(fullPath, text);
            Debug.Log($"[Constellation] Exported to {fullPath}");
            return fullPath;
        }

        private static string GetProjectRoot() => Path.GetDirectoryName(Path.GetFullPath(Application.dataPath));

        // ---------- Command line ----------

        /// <summary>
        /// Batch-mode entry point, e.g. for CI:
        /// <c>Unity -batchmode -quit -projectPath . -executeMethod Constellation.Export.ConstellationExport.ExportFromCommandLine
        /// -constellationOutput Exports/graph.json [-constellationFormat json|dot|mermaid|unused-csv]
        /// [-constellationScope assets-only|assets|packages] [-constellationExcludePlugins] [-constellationCenter Assets/Scenes/Main.unity -constellationDepth 2]</c>
        /// </summary>
        public static void ExportFromCommandLine()
        {
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                string output = GetArgument(args, "-constellationOutput")
                    ?? throw new ArgumentException("Missing -constellationOutput <path>.");
                string format = (GetArgument(args, "-constellationFormat") ?? Path.GetExtension(output).TrimStart('.')).ToLowerInvariant();
                ScanScope scope = ScanScopes.WithPluginsExcluded(ParseScope(GetArgument(args, "-constellationScope")),
                    Array.IndexOf(args, "-constellationExcludePlugins") >= 0);

                if (!ConstellationIndex.Rebuild(scope))
                    throw new InvalidOperationException("The scan was canceled.");
                DependencyGraph graph = ConstellationIndex.Graph;

                string text;
                if (format == "unused-csv" || format == "csv")
                {
                    text = GraphExporter.UnusedToCsv(ConstellationIndex.GetUnusedAssets());
                }
                else
                {
                    GraphSlice slice = GraphSlice.FromGraph(graph);
                    string centerPath = GetArgument(args, "-constellationCenter");
                    if (centerPath != null)
                    {
                        string guid = AssetDatabase.AssetPathToGUID(centerPath);
                        int depth = int.TryParse(GetArgument(args, "-constellationDepth"), out int parsed) ? parsed : 2;
                        Neighborhood neighborhood = Neighborhood.Extract(graph, guid, depth, NeighborhoodDirection.Both, maxNodes: int.MaxValue)
                                                    ?? throw new ArgumentException($"Asset not found in the index: {centerPath}");
                        slice = GraphSlice.FromNeighborhood(neighborhood, $"{centerPath}, depth {depth}");
                    }
                    text = Render(slice, ParseFormat(format));
                }

                WriteText(output, text, interactive: false);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[Constellation] Export failed: {exception.Message}");
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                throw;
            }
        }

        /// <summary>Same default as the window: strictly Assets/.</summary>
        private static ScanScope ParseScope(string scope)
        {
            switch (scope?.ToLowerInvariant())
            {
                case null:
                case "assets-only":
                    return ScanScope.AssetsOnly;
                case "assets":
                    return ScanScope.Assets;
                case "packages":
                    return ScanScope.AssetsAndPackages;
                default:
                    throw new ArgumentException($"Unknown scope '{scope}' (assets-only, assets, packages).");
            }
        }

        private static ExportFormat ParseFormat(string format)
        {
            switch (format)
            {
                case "dot":
                case "gv":
                    return ExportFormat.Dot;
                case "mermaid":
                case "mmd":
                    return ExportFormat.Mermaid;
                case "json":
                    return ExportFormat.Json;
                default:
                    throw new ArgumentException($"Unknown format '{format}' (json, dot, mermaid, unused-csv).");
            }
        }

        private static string GetArgument(string[] args, string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
    }
}
