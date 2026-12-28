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
    }
}
