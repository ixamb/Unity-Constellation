using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ExportTests
    {
        private static GraphSlice CreateSlice(out DependencyGraph graph)
        {
            graph = new DependencyGraph();
            graph.AddOrGetNode("scene", "Assets/Scenes/Arena.unity", NodeKind.Scene, "SceneAsset", true);
            graph.AddOrGetNode("player", "Assets/Prefabs/Player \"Hero\".prefab", NodeKind.Prefab, "GameObject", true);
            graph.AddOrGetNode("script", "Assets/Scripts/Health.cs", NodeKind.Script, "MonoScript", true).ClassName = "Game.Health";
            graph.AddOrGetNode("unresolved:Scene:Old", "(unresolved SceneManager.LoadScene(\"Old\"))", NodeKind.Missing, null, false);

            graph.AddEdge("scene", "player", EdgeKind.References | EdgeKind.PrefabInstance,
                new LinkDetail(EdgeKind.PrefabInstance, "Player", null, null));
            graph.AddEdge("player", "script", EdgeKind.UsesScript, new LinkDetail(EdgeKind.UsesScript, "Player", "Health", null));
            graph.AddEdge("script", "unresolved:Scene:Old", EdgeKind.SoftReference,
                LinkDetail.FromText(EdgeKind.SoftReference, "Health.cs:12 SceneManager.LoadScene(\"Old\")"));
            return GraphSlice.FromGraph(graph);
        }

        private static void AssertBalanced(string text, char open, char close)
        {
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == open) depth++;
                else if (c == close) depth--;
                Assert.GreaterOrEqual(depth, 0);
            }
            Assert.IsFalse(inString, "unterminated string");
            Assert.AreEqual(0, depth);
        }

        [Test]
        public void Json_ContainsEverythingAndEscapes()
        {
            string json = GraphExporter.ToJson(CreateSlice(out _), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));

            AssertBalanced(json, '{', '}');
            AssertBalanced(json, '[', ']');
            StringAssert.Contains("\"generatedAt\": \"2026-01-02T03:04:05.0000000Z\"", json);
            StringAssert.Contains("\"nodeCount\": 4", json);
            StringAssert.Contains("\"path\": \"Assets/Prefabs/Player \\\"Hero\\\".prefab\"", json);
            StringAssert.Contains("\"class\": \"Game.Health\"", json);
            StringAssert.Contains("\"kinds\": [\"References\", \"PrefabInstance\"]", json);
            StringAssert.Contains("\"details\": [\"Player (prefab instance)\"]", json);
            StringAssert.Contains("\"center\": null", json);
        }

        [Test]
        public void Json_EmptySlice_IsValid()
        {
            string json = GraphExporter.ToJson(new GraphSlice(Array.Empty<Node>(), Array.Empty<Edge>(), "empty"), DateTime.UtcNow);
            StringAssert.Contains("\"nodes\": [],", json);
            StringAssert.Contains("\"edges\": []", json);
            AssertBalanced(json, '{', '}');
        }

        [Test]
        public void Dot_UsesShortIdsClustersAndStyles()
        {
            string dot = GraphExporter.ToDot(CreateSlice(out _));

            StringAssert.StartsWith("// Unity-Constellation", dot);
            StringAssert.Contains("digraph Constellation {", dot);
            StringAssert.Contains("subgraph cluster_", dot);
            StringAssert.Contains("label=\"Assets/Scenes\"", dot);
            StringAssert.Contains("label=\"Player \\\"Hero\\\".prefab\"", dot);
            StringAssert.Contains("label=\"instance\"", dot);
            StringAssert.Contains("style=dashed", dot);
            Assert.IsFalse(dot.Contains("unresolved:Scene"), "raw ids are never used as identifiers");
            AssertBalanced(dot, '{', '}');
        }

        [Test]
        public void Mermaid_EscapesLabelsAndUsesArrows()
        {
            string mermaid = GraphExporter.ToMermaid(CreateSlice(out _));

            StringAssert.Contains("flowchart LR", mermaid);
            StringAssert.Contains("Player #quot;Hero#quot;.prefab", mermaid);
            StringAssert.Contains("==>|\"instance\"|", mermaid);
            StringAssert.Contains("-.->|\"soft\"|", mermaid);
            StringAssert.Contains("classDef prefab fill:", mermaid);
            Assert.AreEqual(
                mermaid.Split('\n').Count(l => l.TrimStart().StartsWith("subgraph")),
                mermaid.Split('\n').Count(l => l.Trim() == "end"));
        }

        [Test]
        public void Neighborhood_ExportMarksCenter()
        {
            CreateSlice(out DependencyGraph graph);
            Neighborhood hood = Neighborhood.Extract(graph, "player", 1, NeighborhoodDirection.Both);
            GraphSlice slice = GraphSlice.FromNeighborhood(hood, "Player, depth 1");

            Assert.AreEqual(3, slice.Nodes.Count);
            StringAssert.Contains("\"center\": \"player\"", GraphExporter.ToJson(slice, DateTime.UtcNow));
            StringAssert.Contains("penwidth=3", GraphExporter.ToDot(slice));
            StringAssert.Contains("stroke-width:3px", GraphExporter.ToMermaid(slice));
        }

        [Test]
        public void Csv_QuotesWhenNeeded()
        {
            UnusedAsset[] unused = new[]
            {
                new UnusedAsset(new Node("a", "Assets/Old, unused.mat", NodeKind.Material, null, true), true),
                new UnusedAsset(new Node("b", "Assets/Prop.prefab", NodeKind.Prefab, null, true), false),
            };
            Assert.AreEqual("path,kind,orphan\n\"Assets/Old, unused.mat\",Material,true\nAssets/Prop.prefab,Prefab,false\n",
                GraphExporter.UnusedToCsv(unused));
        }

        [Test]
        public void ShortLabels()
        {
            Assert.AreEqual("ref", GraphExporter.GetShortLabel(EdgeKind.References));
            Assert.AreEqual("instance", GraphExporter.GetShortLabel(EdgeKind.References | EdgeKind.PrefabInstance));
            Assert.AreEqual("field, requires", GraphExporter.GetShortLabel(EdgeKind.FieldType | EdgeKind.RequiresComponent));
            CollectionAssert.AreEqual(new[] { "UsesScript", "SoftReference" },
                GraphExporter.GetKindNames(EdgeKind.UsesScript | EdgeKind.SoftReference));
        }

        [Test]
        public void DiagnosticsReport_ListsTheGradeAndTheProblems()
        {
            // 40 types that all lead to the next one, in a loop.
            DependencyGraph graph = new();
            for (int i = 0; i < 40; i++)
                graph.AddOrGetNode($"t{i}", $"Assets/My_Pool<T>{i}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            for (int i = 0; i < 40; i++)
                graph.AddEdge($"t{i}", $"t{(i + 1) % 40}", EdgeKind.TypeUse);
            ArchitectureReport architecture = ArchitectureScore.Compute(graph, _ => true, null);

            List<string> entries = Enumerable.Range(0, 25).Select(i => $"Asset{i} → x").Concat(new[] { "Asset0 → x" }).ToList();
            string text = DiagnosticsReport.ToMarkdown("Assets", new DateTime(2026, 1, 2), graph, architecture, "a\nb",
                new[] { ("Missing", entries), ("Empty", new List<string>()) }, 3);
            StringAssert.Contains($"**{architecture.Grade} · {architecture.Score}/100**", text);
            StringAssert.Contains("a  \nb", text);
            StringAssert.Contains("My\\_Pool\\<T\\>", text);
            StringAssert.Contains("## Missing (26)", text);
            StringAssert.Contains("- Asset0 → x ×2", text);
            StringAssert.DoesNotContain("Asset20 ", text, "only the first ones");
            StringAssert.Contains(Localization.Tr("count.more", 5), text);
            StringAssert.DoesNotContain("Empty", text);
        }
    }
}
