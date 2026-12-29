using System;
using System.Collections.Generic;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// The problems and the grade a project starts from: the check in CI then refuses only what makes it worse. Unlike
    /// the <see cref="IgnoredDiagnostic"/>s, they are still shown as problems. Pure C#.
    /// </summary>
    [Serializable]
    public sealed class AcceptedState
    {
        /// <summary>The score may go down by this much: a new type can move it a little without any mistake.</summary>
        public const int ScoreMargin = 2;

        [Serializable]
        public sealed class Loop
        {
            /// <summary>For people reading the file.</summary>
            public string name;

            public List<string> members = new();
        }

        // Written in the shared file: the names must not change.
        public ScanScope scope;

        /// <summary>-1 when the project is too small for a grade.</summary>
        public int score = -1;

        /// <summary>Broken rules and missing references.</summary>
        public List<IgnoredDiagnostic> problems = new();

        public List<Loop> loops = new();

        /// <param name="ignored">Keys of the diagnostics already left out for good.</param>
        public static AcceptedState Create(DependencyGraph graph, RuleReport rules, int? score, ScanScope scope, ICollection<string> ignored) => new()
        {
            scope = scope,
            score = score ?? -1,
            problems = FindProblems(graph, rules).Where(p => !ignored.Contains(p.key)).OrderBy(p => p.key, StringComparer.Ordinal).ToList(),
            loops = FindLoops(graph, ignored).Select(c => new Loop
            {
                name = IgnoredDiagnostic.Cycle(c).name,
                members = c.Members.Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal).ToList(),
            }).OrderBy(l => l.members[0], StringComparer.Ordinal).ToList(),
        };

        private static IEnumerable<IgnoredDiagnostic> FindProblems(DependencyGraph graph, RuleReport rules) =>
            rules.Violations.Select(v => IgnoredDiagnostic.BrokenRule(graph, v.Value, v.Key))
                .Concat(ProblemAnalysis.FindMissing(graph).Select(e => IgnoredDiagnostic.Missing(graph, e)));

        private static List<DependencyCycle> FindLoops(DependencyGraph graph, ICollection<string> ignored) =>
            ProblemAnalysis.FindCycles(graph).Where(c => !ignored.Contains(IgnoredDiagnostic.Cycle(c).key)).ToList();

        /// <summary>
        /// Loops that are new or that other elements joined, with those elements (all of them for a new loop). A loop that
        /// shrank or was split is accepted.
        /// </summary>
        public List<(DependencyCycle loop, List<Node> added)> FindNewLoops(DependencyGraph graph, ICollection<string> ignored)
        {
            List<HashSet<string>> accepted = loops.Select(l => new HashSet<string>(l.members)).ToList();
            return FindLoops(graph, ignored)
                .Select(c => (loop: c, added: accepted.Select(a => c.Members.Where(m => !a.Contains(m.Id)).ToList())
                    .Append(c.Members.ToList()).OrderBy(added => added.Count).First()))
                .Where(l => l.added.Count > 0).ToList();
        }

        public bool IsWorse(int? currentScore) => score >= 0 && currentScore < score - ScoreMargin;

        /// <summary>How many accepted problems and loops are gone, or changed for the better.</summary>
        public int CountFixed(DependencyGraph graph, RuleReport rules)
        {
            HashSet<string> found = new(FindProblems(graph, rules).Select(p => p.key));
            List<HashSet<string>> current = ProblemAnalysis.FindCycles(graph).Select(c => new HashSet<string>(c.Members.Select(m => m.Id))).ToList();
            return problems.Count(p => !found.Contains(p.key)) + loops.Count(l => !current.Any(c => c.IsSupersetOf(l.members)));
        }
    }
}
