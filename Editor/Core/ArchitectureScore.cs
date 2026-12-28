using System;
using System.Collections.Generic;
using System.Linq;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Core
{
    public enum ArchitectureCriterion
    {
        /// <summary>Types in a loop, the largest loop counting double.</summary>
        Circularity,

        /// <summary>Average part of the types that depend on a type, directly or not.</summary>
        Propagation,

        /// <summary>Part of the links held by the few types that both use and are used the most.</summary>
        Concentration,

        /// <summary>Part of the links that go through a singleton or another static member.</summary>
        GlobalAccess,

        /// <summary>Part of the links that break an architecture rule.</summary>
        Rules,
    }

    /// <summary>An element that weighs on the grade.</summary>
    public sealed class ArchitectureCause
    {
        public Node Node { get; internal set; }
        public string Fact { get; internal set; }

        /// <summary>Part of what lowers the criterion that would go away if the element had no link (0 to 1).</summary>
        public double Part { get; internal set; }

        /// <summary>
        /// Points the whole grade would gain at most, if the element had no link; for a priority, once the ones before
        /// it are dealt with.
        /// </summary>
        public int Gain { get; internal set; }
    }

    public sealed class CriterionScore
    {
        public ArchitectureCriterion Criterion { get; internal set; }

        /// <summary>0 to 100; null when there is nothing to measure (no rule).</summary>
        public int? Score { get; internal set; }

        public string Fact { get; internal set; }

        /// <summary>What weighs the most on it, first.</summary>
        public List<ArchitectureCause> Causes { get; } = new();
    }

    public sealed class ArchitectureReport
    {
        public int TypeCount { get; internal set; }

        /// <summary>0 to 100; null under <see cref="ArchitectureScore.MinimumTypes"/> types.</summary>
        public int? Score { get; internal set; }

        public List<CriterionScore> Criteria { get; } = new();

        /// <summary>What to look at first, all criteria together: each one is the worst left once those before it are gone.</summary>
        public List<ArchitectureCause> Priorities { get; } = new();

        public string Grade => GetGrade(Score);

        /// <summary>A (best) to E, or null without a score.</summary>
        public static string GetGrade(int? score) => score >= 85 ? "A" : score >= 70 ? "B" : score >= 55 ? "C" : score >= 40 ? "D" : score.HasValue ? "E" : null;
    }

    /// <summary>
    /// Grades how the types of a project depend on each other, and finds the ones that weigh the most by measuring
    /// again without the links of each suspect. Shares, not totals: a large project is not graded lower for its size.
    /// Pure C#.
    /// </summary>
    public sealed class ArchitectureScore
    {
        /// <summary>With fewer types, a single link moves the shares too much for a grade to mean anything.</summary>
        public const int MinimumTypes = 30;

        private const int MaxCauses = 5;
        private const int SuspectsPerCriterion = 10;

        // shortcut: weights and limits are a judgment, not a standard; set them again after grading several real projects.
        // Score: 100 up to "good", 0 from "bad" on, by share.
        private static readonly (double weight, double good, double bad)[] Scales =
        {
            (0.35, 0.00, 0.25), // Circularity
            (0.25, 0.00, 0.40), // Propagation
            (0.15, 0.15, 0.65), // Concentration
            (0.15, 0.00, 0.50), // GlobalAccess
            (0.10, 0.00, 0.10), // Rules
        };

        private readonly struct Link
        {
            public Link(int from, int to, bool isGlobal, bool breaksRule)
            {
                From = from;
                To = to;
                IsGlobal = isGlobal;
                BreaksRule = breaksRule;
            }

            public readonly int From;
            public readonly int To;
            public readonly bool IsGlobal;
            public readonly bool BreaksRule;
        }

        private sealed class Measure
        {
            public readonly double[] Shares = new double[Scales.Length];

            /// <summary>Size of the loop each type is in, or 0.</summary>
            public int[] LoopSize;

            public int InLoops;
            public List<int>[] Uses;
            public List<int>[] Users;

            /// <summary>For each type, how many of the sampled types reach it when they change.</summary>
            public int[] ReachedBy;
        }

        private readonly List<Node> _nodes;
        private readonly List<Link> _links = new();
        private readonly bool _hasRules;

        private ArchitectureScore(DependencyGraph graph, Func<Node, bool> isIncluded, ICollection<Edge> violations)
        {
            _nodes = graph.Nodes.Where(n => n.IsCodeType && isIncluded(n)).OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            _hasRules = violations != null;
            Dictionary<string, int> indexOf = new(StringComparer.Ordinal);
            for (int i = 0; i < _nodes.Count; i++)
                indexOf[_nodes[i].Id] = i;
            for (int i = 0; i < _nodes.Count; i++)
            {
                foreach (Edge edge in graph.GetOutgoing(_nodes[i].Id))
                {
                    if (!indexOf.TryGetValue(edge.TargetId, out int target))
                        continue;
                    _links.Add(new Link(i, target, edge.Has(EdgeKind.SingletonAccess) || edge.Has(EdgeKind.StaticAccess),
                        _hasRules && violations.Contains(edge)));
                }
            }
        }

        /// <param name="isIncluded">The code to grade (code types only are looked at).</param>
        /// <param name="violations">Links that break an architecture rule; null when the project has no rule.</param>
        public static ArchitectureReport Compute(DependencyGraph graph, Func<Node, bool> isIncluded, ICollection<Edge> violations) =>
            new ArchitectureScore(graph, isIncluded, violations).CreateReport();

        private ArchitectureReport CreateReport()
        {
            ArchitectureReport report = new() { TypeCount = _nodes.Count };
            if (_nodes.Count == 0)
                return report;
            Measure now = Take(new HashSet<int>());
            double total = GetTotal(now);
            if (_nodes.Count >= MinimumTypes)
                report.Score = (int)Math.Round(total);

            Dictionary<int, Measure> without = GetSuspects(now).ToDictionary(s => s, s => Take(new HashSet<int> { s }));
            foreach (ArchitectureCriterion criterion in Enum.GetValues(typeof(ArchitectureCriterion)))
            {
                int c = (int)criterion;
                CriterionScore score = new() { Criterion = criterion, Fact = Describe(criterion, now) };
                report.Criteria.Add(score);
                if (criterion == ArchitectureCriterion.Rules && !_hasRules)
                    continue;
                score.Score = (int)Math.Round(GetScore(c, now.Shares[c]));
                if (score.Score == 100)
                    continue;
                score.Causes.AddRange(without
                    .Select(w => (index: w.Key, part: GetPart(c, now, w.Value)))
                    .Where(w => w.part >= 0.1)
                    .OrderByDescending(w => w.part).ThenBy(w => w.index).Take(MaxCauses)
                    .Select(w => new ArchitectureCause
                    {
                        Node = _nodes[w.index],
                        Part = w.part,
                        Gain = GetGain(w.index),
                        Fact = Describe(criterion, w.index, now, without[w.index]),
                    }));
            }

            // One at a time: once the worst is dealt with, those that were only tangled with it are no longer a problem.
            // Ranked by what each one weighs even past the worst score, where the points no longer move.
            HashSet<int> handled = new();
            while (report.Priorities.Count < MaxCauses)
            {
                (int index, double weight) = without
                    .Select(w => (w.Key, Scales.Select((s, c) => s.weight * (now.Shares[c] - w.Value.Shares[c]) / s.bad).Sum()))
                    .OrderByDescending(w => w.Item2).ThenBy(w => w.Key).FirstOrDefault();
                if (weight < 0.02)
                    break;
                Measure next = without[index];
                report.Priorities.Add(new ArchitectureCause
                {
                    Node = _nodes[index],
                    Part = weight,
                    Gain = (int)Math.Round(GetTotal(next) - GetTotal(now)),
                    Fact = string.Join("; ", report.Criteria.Where(c => c.Score < 100 && GetPart((int)c.Criterion, now, next) >= 0.1)
                        .Select(c => Describe(c.Criterion, index, now, next))),
                });
                handled.Add(index);
                now = next;
                without = GetSuspects(now).ToDictionary(s => s, s => Take(new HashSet<int>(handled) { s }));
            }
            return report;

            int GetGain(int index) => (int)Math.Round(GetTotal(without[index]) - total);
        }

        private static double GetPart(int criterion, Measure now, Measure without) =>
            now.Shares[criterion] > 0 ? (now.Shares[criterion] - without.Shares[criterion]) / now.Shares[criterion] : 0;

        private static double GetScore(int criterion, double share)
        {
            (_, double good, double bad) = Scales[criterion];
            return 100 * Math.Min(1, Math.Max(0, (bad - share) / (bad - good)));
        }

        private double GetTotal(Measure measure)
        {
            double sum = 0, weights = 0;
            for (int c = 0; c < Scales.Length; c++)
            {
                if (c == (int)ArchitectureCriterion.Rules && !_hasRules)
                    continue;
                sum += Scales[c].weight * GetScore(c, measure.Shares[c]);
                weights += Scales[c].weight;
            }
            return sum / weights;
        }

        /// <summary>The five shares, without the links of the types in <paramref name="removed"/>.</summary>
        private Measure Take(HashSet<int> removed)
        {
            int count = _nodes.Count;
            Measure measure = new() { LoopSize = new int[count], ReachedBy = new int[count] };
            List<int>[] uses = measure.Uses = new List<int>[count];
            List<int>[] users = measure.Users = new List<int>[count];
            for (int i = 0; i < count; i++)
            {
                uses[i] = new List<int>();
                users[i] = new List<int>();
            }
            int globals = 0, broken = 0;
            foreach (Link link in _links)
            {
                if (removed.Contains(link.From) || removed.Contains(link.To))
                    continue;
                uses[link.From].Add(link.To);
                users[link.To].Add(link.From);
                globals += link.IsGlobal ? 1 : 0;
                broken += link.BreaksRule ? 1 : 0;
            }

            int largest = 0;
            foreach (List<int> knot in ProblemAnalysis.FindKnots(uses))
            {
                if (knot.All(i => _nodes[i].Path == _nodes[knot[0]].Path)) // a single type, or types declared together
                    continue;
                measure.InLoops += knot.Count;
                largest = Math.Max(largest, knot.Count);
                foreach (int i in knot)
                    measure.LoopSize[i] = knot.Count;
            }
            measure.Shares[(int)ArchitectureCriterion.Circularity] = (measure.InLoops + largest) / (2.0 * count);

            // shortcut: on a large project, an even sample of the types stands for all of them.
            int samples = Math.Min(count, Math.Max(50, 2000000 / (count + _links.Count)));
            long reached = 0;
            for (int s = 0; s < samples; s++)
                reached += CountReached(users, (int)((long)s * count / samples), measure.ReachedBy);
            measure.Shares[(int)ArchitectureCriterion.Propagation] = count > 1 ? reached / ((double)samples * (count - 1)) : 0;

            if (_links.Count == 0)
                return measure;
            HashSet<int> crossroads = new(GetCrossroads(uses, users).Take(Math.Max(1, count / 20)));
            int held = _links.Count(l => !removed.Contains(l.From) && !removed.Contains(l.To) && (crossroads.Contains(l.From) || crossroads.Contains(l.To)));
            measure.Shares[(int)ArchitectureCriterion.Concentration] = held / (double)_links.Count;
            measure.Shares[(int)ArchitectureCriterion.GlobalAccess] = globals / (double)_links.Count;
            measure.Shares[(int)ArchitectureCriterion.Rules] = broken / (double)_links.Count;
            return measure;
        }

        /// <summary>
        /// Types that both use and are used, the busiest first. One that is only used (a base type), or only uses (an
        /// entry point), is not a bottleneck.
        /// </summary>
        private static IEnumerable<int> GetCrossroads(List<int>[] uses, List<int>[] users) =>
            Enumerable.Range(0, uses.Length).Where(i => uses[i].Count > 0 && users[i].Count > 0)
                .OrderByDescending(i => Math.Min(uses[i].Count, users[i].Count)).ThenByDescending(i => uses[i].Count + users[i].Count).ThenBy(i => i);

        private static int CountReached(List<int>[] users, int start, int[] reachedBy)
        {
            bool[] seen = new bool[users.Length];
            seen[start] = true;
            Stack<int> pending = new();
            pending.Push(start);
            int count = 0;
            while (pending.Count > 0)
            {
                foreach (int user in users[pending.Pop()])
                {
                    if (seen[user])
                        continue;
                    seen[user] = true;
                    count++;
                    if (reachedBy != null)
                        reachedBy[user]++;
                    pending.Push(user);
                }
            }
            return count;
        }

        /// <summary>The types worth measuring without: the most involved in each criterion.</summary>
        private IEnumerable<int> GetSuspects(Measure now)
        {
            int[] globals = new int[_nodes.Count];
            int[] broken = new int[_nodes.Count];
            foreach (Link link in _links)
            {
                if (now.Uses[link.From].Count == 0 || now.Users[link.To].Count == 0)
                    continue; // of a type already dealt with
                globals[link.To] += link.IsGlobal ? 1 : 0;
                broken[link.From] += link.BreaksRule ? 1 : 0;
                broken[link.To] += link.BreaksRule ? 1 : 0;
            }
            return Top(i => now.LoopSize[i] > 0 ? 1 + (long)now.Uses[i].Count * now.Users[i].Count : 0)
                .Concat(Top(i => (long)now.ReachedBy[i] * now.Users[i].Count))
                .Concat(Top(i => Math.Min(now.Uses[i].Count, now.Users[i].Count)))
                .Concat(Top(i => globals[i]))
                .Concat(Top(i => broken[i]))
                .Distinct().ToList();

            IEnumerable<int> Top(Func<int, long> involvement) => Enumerable.Range(0, _nodes.Count).Where(i => involvement(i) > 0)
                .OrderByDescending(involvement).ThenBy(i => i).Take(SuspectsPerCriterion);
        }

        private string Describe(ArchitectureCriterion criterion, Measure now)
        {
            string percent = $"{100 * now.Shares[(int)criterion]:0.#}%";
            switch (criterion)
            {
                case ArchitectureCriterion.Circularity: return Tr("architecture.circularity", now.InLoops, _nodes.Count);
                case ArchitectureCriterion.Propagation: return Tr("architecture.propagation", percent);
                case ArchitectureCriterion.Concentration: return Tr("architecture.concentration", Math.Max(1, _nodes.Count / 20), percent);
                case ArchitectureCriterion.GlobalAccess: return Tr("architecture.global_access", percent);
                default: return _hasRules ? Tr("architecture.rules", percent) : Tr("architecture.rules.none");
            }
        }

        private string Describe(ArchitectureCriterion criterion, int index, Measure now, Measure without)
        {
            switch (criterion)
            {
                case ArchitectureCriterion.Circularity:
                    return now.LoopSize[index] > 0
                        ? Tr("architecture.cause.circularity", now.LoopSize[index], now.InLoops - without.InLoops)
                        : string.Empty;
                case ArchitectureCriterion.Propagation: return Tr("architecture.cause.propagation", Types(CountReached(now.Uses, index, null)), Types(CountReached(now.Users, index, null)));
                case ArchitectureCriterion.Concentration: return Tr("architecture.cause.concentration", Types(now.Uses[index].Count), now.Users[index].Count);
                case ArchitectureCriterion.GlobalAccess:
                    return Tr("architecture.cause.global_access", Links(l => l.IsGlobal));
                default: return Tr("architecture.cause.rules", Links(l => l.BreaksRule));
            }

            static string Types(int count) => count == 1 ? Tr("count.type") : Tr("count.types", count);

            string Links(Func<Link, bool> isCounted)
            {
                int count = _links.Count(l => (l.To == index || l.From == index) && isCounted(l));
                return count == 1 ? Tr("count.link") : Tr("count.links", count);
            }
        }
    }
}
