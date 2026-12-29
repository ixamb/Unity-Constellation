using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ArchitectureScoreTests
    {
        /// <summary>40 types in 8 layers of 5, each using one type of the layer below; plus the given links.</summary>
        private static DependencyGraph CreateLayers(params (int from, int to, EdgeKind kind)[] more)
        {
            DependencyGraph graph = new();
            for (int i = 0; i < 40; i++)
                graph.AddOrGetNode($"t{i:00}", $"Assets/T{i:00}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            for (int i = 0; i < 35; i++)
                graph.AddEdge($"t{i:00}", $"t{i + 5:00}", EdgeKind.TypeUse);
            foreach ((int from, int to, EdgeKind kind) in more)
                graph.AddEdge($"t{from:00}", $"t{to:00}", kind);
            return graph;
        }

        private static ArchitectureReport Grade(DependencyGraph graph, ICollection<Edge> violations = null) =>
            ArchitectureScore.Compute(graph, _ => true, violations);

        private static CriterionScore Get(ArchitectureReport report, ArchitectureCriterion criterion) => report.Criteria.Single(c => c.Criterion == criterion);

        [Test]
        public void Layers_GetTheBestGrade()
        {
            ArchitectureReport report = Grade(CreateLayers());
            Assert.AreEqual("A", report.Grade);
            Assert.AreEqual(100, Get(report, ArchitectureCriterion.Circularity).Score);
            Assert.IsNull(Get(report, ArchitectureCriterion.Rules).Score, "no rule: not measured");
        }

        [Test]
        public void Bottleneck_LowersTheGrade_AndComesFirst()
        {
            // t20 uses, and is used by, ten types: everything goes through it.
            DependencyGraph graph = CreateLayers(Enumerable.Range(0, 10)
                .SelectMany(i => new[] { (i, 20, EdgeKind.SingletonAccess), (20, i, EdgeKind.TypeUse) }).ToArray());
            ArchitectureReport report = Grade(graph);

            Assert.Less(report.Score.Value, Grade(CreateLayers()).Score.Value - 20);
            Assert.AreEqual("t20", report.Priorities[0].Node.Id);
            Assert.Greater(report.Priorities[0].Gain, 20);
            Assert.IsFalse(report.Priorities.Skip(1).Any(p => p.Fact.Contains("loop")), "the others were only in a loop because of it");
            foreach (ArchitectureCriterion criterion in new[] { ArchitectureCriterion.Circularity, ArchitectureCriterion.Concentration, ArchitectureCriterion.GlobalAccess })
                Assert.AreEqual("t20", Get(report, criterion).Causes[0].Node.Id, criterion.ToString());
            Assert.AreEqual(1, Get(report, ArchitectureCriterion.Circularity).Causes[0].Part, 1e-9, "no loop is left without it");
        }

        [Test]
        public void BrokenRules_CountWhenThereAreRules()
        {
            DependencyGraph graph = CreateLayers();
            graph.TryGetEdge("t00", "t05", out Edge broken);
            CriterionScore rules = Get(Grade(graph, new[] { broken }), ArchitectureCriterion.Rules);
            Assert.Less(rules.Score.Value, 100);
            CollectionAssert.AreEquivalent(new[] { "t00", "t05" }, rules.Causes.Select(c => c.Node.Id));
            Assert.AreEqual(100, Get(Grade(graph, Array.Empty<Edge>()), ArchitectureCriterion.Rules).Score);
        }

        [Test]
        public void SpreadProblem_StillNamesTheHeaviest_AndTheFoldersToCut()
        {
            // 400 types in two folders: each folder is one big tangle, A uses B a lot, and B uses A back twenty times.
            DependencyGraph graph = new();
            for (int i = 0; i < 400; i++)
                graph.AddOrGetNode($"t{i:000}", $"Assets/{(i < 200 ? "A" : "B")}/T{i:000}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            for (int i = 0; i < 200; i++)
            {
                foreach (int step in new[] { 1, 7, 31 })
                {
                    graph.AddEdge($"t{i:000}", $"t{(i + step) % 200:000}", EdgeKind.TypeUse);
                    if (i < 100)
                        graph.AddEdge($"t{200 + i:000}", $"t{200 + i + step:000}", EdgeKind.TypeUse);
                }
                graph.AddEdge($"t{i:000}", $"t{200 + i:000}", EdgeKind.TypeUse);
            }
            foreach (int i in Enumerable.Range(80, 20))
                graph.AddEdge($"t{200 + i:000}", $"t{i:000}", EdgeKind.TypeUse);

            ArchitectureReport report = Grade(graph);
            CriterionScore loops = Get(report, ArchitectureCriterion.Circularity);
            Assert.AreEqual(0, loops.Score);
            Assert.IsTrue(loops.IsSpread, string.Join(", ", loops.Causes.Select(c => c.Node.Id + " " + c.Part)));
            Assert.AreEqual(5, loops.Causes.Count);
            Assert.IsTrue(report.IsSpread, string.Join(", ", report.Priorities.Select(c => c.Node.Id + " " + c.Part + " " + c.Fact)));
            Assert.AreEqual(5, report.Priorities.Count);
            Assert.IsTrue(report.Priorities.All(p => p.Fact.Length > 0));

            FolderKnot knot = report.FolderKnots.Single();
            Assert.AreEqual(("Assets/B", "Assets/A"), (knot.From, knot.To));
            Assert.AreEqual(20, knot.ToCut.Count);
            Assert.Greater(knot.Opposite, 50);
            Assert.AreEqual(200, report.InLoopsAfterCuts, "only the tangle inside A is left");
            Assert.Greater(report.InLoops, 200);
        }

        [Test]
        public void LoopsBetweenManyFolders_AreUndoneByTheFewLinksGoingBack()
        {
            // 60 folders of 10 types, each using lower folders; six links go back up.
            DependencyGraph graph = new();
            Random random = new(5);
            for (int i = 0; i < 600; i++)
                graph.AddOrGetNode($"t{i:000}", $"Assets/F{i / 10 * 37 % 60:00}/T{i:000}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            for (int i = 10; i < 600; i++)
            {
                for (int link = 0; link < 6; link++)
                    graph.AddEdge($"t{i:000}", $"t{random.Next(i / 10 * 10):000}", EdgeKind.TypeUse);
            }
            for (int i = 0; i < 6; i++)
                graph.AddEdge($"t{i * 40:000}", $"t{300 + i * 50:000}", EdgeKind.TypeUse);

            ArchitectureReport report = Grade(graph);
            Assert.Greater(report.InLoops, 50);
            Assert.AreEqual(0, report.InLoopsAfterCuts);
            Assert.LessOrEqual(report.FolderKnots.Sum(k => k.ToCut.Count), 6);
        }

        [Test]
        public void EntryPoint_OnlyCountsWhatUsesIt()
        {
            // t00 sets up everything, and one of the types it creates asks it for a service.
            (int, int, EdgeKind)[] setup = Enumerable.Range(5, 30).Select(i => (0, i, EdgeKind.TypeUse)).Append((39, 0, EdgeKind.SingletonAccess)).ToArray();
            DependencyGraph graph = CreateLayers(setup);
            string[] entryPoints = { "t00", "gone" };
            ArchitectureReport before = Grade(graph), after = ArchitectureScore.Compute(graph, _ => true, null, entryPoints);
            Assert.Less(Get(before, ArchitectureCriterion.Circularity).Score.Value, 100);
            Assert.AreEqual(100, Get(after, ArchitectureCriterion.Circularity).Score);
            Assert.Less(Get(after, ArchitectureCriterion.GlobalAccess).Score.Value, 100, "the type that goes through it still counts");
            Assert.Greater(after.Score.Value, before.Score.Value);
            Assert.IsTrue(before.Priorities.Any(p => p.Node.Id == "t00"));
            Assert.IsTrue(Get(after, ArchitectureCriterion.GlobalAccess).Causes.Any(c => c.Node.Id == "t00"), "it explains the score");
            Assert.IsFalse(after.Priorities.Any(p => p.Node.Id == "t00"), "its role is accepted: the fix is in what uses it");

        }

        [Test]
        public void StaticMembers_AreGlobalAccess_OnlyWithStaticState()
        {
            DependencyGraph graph = CreateLayers(Enumerable.Range(0, 10).Select(i => (i, 39, EdgeKind.StaticAccess)).ToArray());
            Assert.AreEqual(100, Get(Grade(graph), ArchitectureCriterion.GlobalAccess).Score);
            graph.TryGetNode("t39", out Node target);
            target.CodeTraits |= CodeTypeTraits.StaticState;
            Assert.Less(Get(Grade(graph), ArchitectureCriterion.GlobalAccess).Score.Value, 100);
        }

        [Test]
        public void BuildingBlock_IsNotBlamedForPropagation()
        {
            // t39 uses nothing and t34 only uses t39, but almost everything uses t39.
            DependencyGraph graph = CreateLayers(Enumerable.Range(0, 30).Select(i => (i, 39, EdgeKind.TypeUse)).ToArray());
            CriterionScore propagation = Get(Grade(graph), ArchitectureCriterion.Propagation);
            Assert.Less(propagation.Score.Value, 100);
            Assert.IsNotEmpty(propagation.Causes);
            Assert.IsFalse(propagation.Causes.Any(c => c.Node.Id == "t39" || c.Node.Id == "t34"));
        }

        [Test]
        public void FewTypes_AreMeasuredButNotGraded()
        {
            ArchitectureReport report = ArchitectureScore.Compute(CreateLayers(), n => string.CompareOrdinal(n.Id, "t20") < 0, null);
            Assert.AreEqual(20, report.TypeCount);
            Assert.IsNull(report.Grade);
            Assert.IsNotNull(Get(report, ArchitectureCriterion.Propagation).Score);
            Assert.IsNull(ArchitectureScore.Compute(CreateLayers(), _ => false, null).Score);
        }

        [Test]
        public void LargeProject_IsGradedQuickly()
        {
            DependencyGraph graph = new();
            Random random = new(1);
            for (int i = 0; i < 5000; i++)
                graph.AddOrGetNode($"t{i}", $"Assets/T{i}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            for (int i = 0; i < 30000; i++)
                graph.AddEdge($"t{random.Next(5000)}", $"t{random.Next(5000)}", EdgeKind.TypeUse);
            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.AreEqual("E", Grade(graph).Grade is "D" or "E" ? "E" : "too good for a random tangle");
            Console.WriteLine($"5000 types graded in {watch.ElapsedMilliseconds} ms");
            Assert.Less(watch.ElapsedMilliseconds, 10000);
        }

        [TestCase(9, false, false)]
        [TestCase(10, true, false)]
        [TestCase(29, true, false)]
        [TestCase(30, false, true)]
        public void FewTypes_GetAnIndicativeGradeOnly(int count, bool indicative, bool graded)
        {
            DependencyGraph graph = new();
            for (int i = 0; i < count; i++)
                graph.AddOrGetNode($"t{i}", $"Assets/t{i}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            ArchitectureReport report = ArchitectureScore.Compute(graph, _ => true, null);
            Assert.AreEqual(indicative, report.IndicativeScore.HasValue);
            Assert.AreEqual(graded, report.Score.HasValue);
        }

        [Test]
        public void Parts_ShowWhereTheProblemIs()
        {
            // 40 clean types in Assets/Clean and, in Assets/Knot/A and B, 4 types that all use each other.
            DependencyGraph graph = new();
            void Add(string id, string folder) => graph.AddOrGetNode(id, $"{folder}/{id}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            for (int i = 0; i < 40; i++)
                Add($"c{i}", "Assets/Clean");
            for (int i = 0; i < 35; i++)
                graph.AddEdge($"c{i}", $"c{i + 5}", EdgeKind.TypeUse);
            for (int i = 0; i < 4; i++)
                Add($"k{i}", i < 2 ? "Assets/Knot/A" : "Assets/Knot/B");
            for (int i = 0; i < 16; i++)
                if (i / 4 != i % 4)
                    graph.AddEdge($"k{i / 4}", $"k{i % 4}", EdgeKind.TypeUse);

            Assert.AreEqual("Assets", ArchitectureScore.GetCommonFolder(graph.Nodes));
            List<PartScore> parts = ArchitectureScore.GradeParts(graph, _ => true, null, null, n => ArchitectureScore.GetSubfolder(n, "Assets"));
            CollectionAssert.AreEqual(new[] { "Assets/Knot", "Assets/Clean" }, parts.Select(p => p.Key));
            Assert.Greater(parts[0].Share, 0.5);
            Assert.Less(parts[0].Size, 0.1);
            Assert.AreEqual(4, parts[0].InLoops);
            Assert.IsNull(parts[0].Score, "too few types");
            Assert.AreEqual(ArchitectureScore.Compute(graph, n => n.Id[0] == 'c', null).Score, parts[1].Score, "graded as if it were alone");

            Assert.AreEqual("Assets/Knot", ArchitectureScore.GetCommonFolder(parts[0].Types));
            Assert.AreEqual("Assets/Knot/A", ArchitectureScore.GetSubfolder(parts[0].Types[0], "Assets/Knot"));
            Assert.AreEqual("Assets/Knot/A", ArchitectureScore.GetSubfolder(parts[0].Types[0], "Assets/Knot/A"), "directly inside");
            Assert.AreEqual(2, ArchitectureScore.GradeParts(graph, _ => true, null, null, n => n.Id, maximum: 2).Count);
        }

        [Test]
        public void Context_HasTheLinksBetweenTheTwoFoldersOnly()
        {
            DependencyGraph graph = new();
            foreach ((string id, string folder) in new[] { ("a1", "A"), ("a2", "A"), ("b1", "B"), ("b2", "B"), ("c", "C") })
                graph.AddOrGetNode(id, $"Assets/{folder}/{id}.cs", NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
            foreach ((string from, string to) in new[] { ("a1", "b1"), ("a2", "b2"), ("b1", "a1"), ("a1", "a2"), ("c", "a1"), ("b2", "c") })
                graph.AddEdge(from, to, EdgeKind.TypeUse);
            Edge[] toCut = graph.GetOutgoing("b1").ToArray();

            string Describe(string[] entryPoints) => string.Join(" ", FolderKnot.GetContext(graph, toCut, entryPoints).Select(e => $"{e.SourceId}>{e.TargetId}").OrderBy(t => t));
            Assert.AreEqual("a1>b1 a2>b2 b1>a1", Describe(Array.Empty<string>()));
            Assert.AreEqual("a1>b1 b1>a1", Describe(new[] { "a2" }));

            ProjectMap map = new(graph, _ => true);
            Assert.IsTrue(map.GetVisibleItems(map.GetAllExpanded()).All(i => i.Type == ProjectMap.ItemType.Star));
        }
    }
}
