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

        /// <summary>What weighs the most on it, first; empty when the score is 100.</summary>
        public List<ArchitectureCause> Causes { get; } = new();

        /// <summary>No type accounts for much of it alone.</summary>
        public bool IsSpread => Score < 100 && (Causes.Count == 0 || Causes[0].Part < ArchitectureScore.NotablePart);
    }

    /// <summary>Links from one folder to another that go against the main direction, and close loops.</summary>
    public sealed class FolderKnot
    {
        public string From { get; internal set; }
        public string To { get; internal set; }

        /// <summary>Links from <see cref="From"/> to <see cref="To"/>.</summary>
        public List<Edge> ToCut { get; } = new();

        /// <summary>Number of links the other way.</summary>
        public int Opposite { get; internal set; }

        /// <summary>
        /// All the links between the folders of these links to cut, both ways, to see them in their context. Entry
        /// points use everything on purpose: what they use is left out.
        /// </summary>
        public static HashSet<Edge> GetContext(DependencyGraph graph, IEnumerable<Edge> toCut, ICollection<string> entryPoints)
        {
            Node Get(string id) => graph.TryGetNode(id, out Node node) ? node : null;
            HashSet<(string, string)> pairs = new();
            foreach (Edge edge in toCut)
            {
                string from = ArchitectureScore.GetFolder(Get(edge.SourceId)), to = ArchitectureScore.GetFolder(Get(edge.TargetId));
                pairs.Add((from, to));
                pairs.Add((to, from));
            }
            return new HashSet<Edge>(graph.Edges.Where(e => !entryPoints.Contains(e.SourceId) && Get(e.SourceId) is { IsCodeType: true } source
                && Get(e.TargetId) is { IsCodeType: true } target && pairs.Contains((ArchitectureScore.GetFolder(source), ArchitectureScore.GetFolder(target)))));
        }
    }

    /// <summary>A folder or a single type, and how much of the problem it holds.</summary>
    public sealed class PartScore
    {
        public string Key { get; internal set; }
        public List<Node> Types { get; } = new();

        /// <summary>0 to 100, for the links inside the part alone; null under <see cref="ArchitectureScore.MinimumTypes"/> types.</summary>
        public int? Score { get; internal set; }

        /// <summary>
        /// Part of what lowers the grade of the project that would go away if its types had no link (0 to 1). A link
        /// between two parts counts for both: the shares do not add up to 1.
        /// </summary>
        public double Share { get; internal set; }

        /// <summary>Its part of the types of the project (0 to 1).</summary>
        public double Size { get; internal set; }

        public int InLoops { get; internal set; }
    }

    public sealed class ArchitectureReport
    {
        public int TypeCount { get; internal set; }

        /// <summary>0 to 100; null under <see cref="ArchitectureScore.MinimumTypes"/> types.</summary>
        public int? Score { get; internal set; }

        /// <summary>
        /// 0 to 100, for a few types only: from <see cref="ArchitectureScore.IndicativeTypes"/> up to those a real
        /// <see cref="Score"/> needs. A single link can change it a lot: shown, but never checked.
        /// </summary>
        public int? IndicativeScore { get; internal set; }

        public List<CriterionScore> Criteria { get; } = new();

        /// <summary>What to look at first, all criteria together: each one is the worst left once those before it are gone.</summary>
        public List<ArchitectureCause> Priorities { get; } = new();

        /// <summary>No type weighs much on the grade alone: the priorities are the heaviest, each measured on its own.</summary>
        public bool IsSpread { get; internal set; }

        /// <summary>The links to cut, all of them, for no loop to go through several folders; the clearest first.</summary>
        public List<FolderKnot> FolderKnots { get; } = new();

        /// <summary>Types in loops now, and once those links are cut (loops inside a folder are left).</summary>
        public int InLoops { get; internal set; }
        public int InLoopsAfterCuts { get; internal set; }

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

        /// <summary>From here to <see cref="MinimumTypes"/>, the grade is only an indication.</summary>
        public const int IndicativeTypes = 10;

        private const int MaxCauses = 5;
        private const int SuspectsPerCriterion = 10;

        /// <summary>Part of a criterion from which a type counts as responsible for it.</summary>
        internal const double NotablePart = 0.1;

        /// <summary>Same for the whole grade, as a weighted share.</summary>
        private const double NotableWeight = 0.02;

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
            public Link(int from, int to, Node target, Edge edge, bool breaksRule)
            {
                Edge = edge;
                From = from;
                To = to;
                IsGlobal = edge.Has(EdgeKind.SingletonAccess) || (edge.Has(EdgeKind.StaticAccess) && (target.CodeTraits & CodeTypeTraits.StaticState) != 0);
                BreaksRule = breaksRule;
            }

            public readonly int From;
            public readonly int To;
            public readonly Edge Edge;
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
        private readonly ICollection<string> _entryPoints;

        private ArchitectureScore(DependencyGraph graph, Func<Node, bool> isIncluded, ICollection<Edge> violations, ICollection<string> entryPoints)
        {
            _nodes = graph.Nodes.Where(n => n.IsCodeType && isIncluded(n)).OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
            _hasRules = violations != null;
            _entryPoints = entryPoints ?? Array.Empty<string>();
            Dictionary<string, int> indexOf = new(StringComparer.Ordinal);
            for (int i = 0; i < _nodes.Count; i++)
                indexOf[_nodes[i].Id] = i;
            for (int i = 0; i < _nodes.Count; i++)
            {
                if (_entryPoints.Contains(_nodes[i].Id))
                    continue; // meant to know everything; what uses it still counts
                foreach (Edge edge in graph.GetOutgoing(_nodes[i].Id))
                {
                    if (!indexOf.TryGetValue(edge.TargetId, out int target))
                        continue;
                    _links.Add(new Link(i, target, _nodes[target], edge, _hasRules && violations.Contains(edge)));
                }
            }
        }

        /// <param name="isIncluded">The code to grade (code types only are looked at).</param>
        /// <param name="violations">Links that break an architecture rule; null when the project has no rule.</param>
        /// <param name="entryPoints">Ids of the types that set everything up (composition root): what they use is not counted.</param>
        public static ArchitectureReport Compute(DependencyGraph graph, Func<Node, bool> isIncluded, ICollection<Edge> violations,
            ICollection<string> entryPoints = null) => new ArchitectureScore(graph, isIncluded, violations, entryPoints).CreateReport();

        /// <summary>The parts of a project, those that hold most of the problem first.</summary>
        /// <param name="partOf">Key of the part of a type, or null to leave it out of the list (its links still count).</param>
        /// <param name="maximum">Measures only that many parts, the most entangled: each one takes a new measure of the whole project.</param>
        public static List<PartScore> GradeParts(DependencyGraph graph, Func<Node, bool> isIncluded, ICollection<Edge> violations,
            ICollection<string> entryPoints, Func<Node, string> partOf, int maximum = int.MaxValue)
        {
            ArchitectureScore whole = new(graph, isIncluded, violations, entryPoints);
            Measure now = whole.Take(new HashSet<int>());
            int[] criteria = Enumerable.Range(0, Scales.Length).Where(c => GetScore(c, now.Shares[c]) < 100).ToArray();
            double Weigh(Measure measure) => criteria.Sum(c => Scales[c].weight * measure.Shares[c] / Scales[c].bad);
            double all = Weigh(now);

            List<PartScore> parts = new();
            foreach (IGrouping<string, int> group in Enumerable.Range(0, whole._nodes.Count).GroupBy(i => partOf(whole._nodes[i])).Where(g => g.Key != null)
                         .OrderByDescending(g => g.Sum(i => now.LoopSize[i] + (long)now.Uses[i].Count * now.Users[i].Count)).ThenBy(g => g.Key, StringComparer.Ordinal)
                         .Take(maximum))
            {
                PartScore part = new()
                {
                    Key = group.Key,
                    Share = all > 0 ? Math.Max(0, 1 - Weigh(whole.Take(new HashSet<int>(group))) / all) : 0,
                    Size = group.Count() / (double)whole._nodes.Count,
                    InLoops = group.Count(i => now.LoopSize[i] > 0),
                };
                part.Types.AddRange(group.Select(i => whole._nodes[i]));
                if (part.Types.Count >= MinimumTypes)
                {
                    ArchitectureScore alone = new(graph, n => isIncluded(n) && partOf(n) == group.Key, violations, entryPoints);
                    part.Score = (int)Math.Round(alone.GetTotal(alone.Take(new HashSet<int>())));
                }
                parts.Add(part);
            }
            return parts.OrderByDescending(p => p.Share).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
        }

        /// <summary>Folder of a type.</summary>
        public static string GetFolder(Node node) => node.Path.Substring(0, Math.Max(0, node.Path.LastIndexOf('/')));

        /// <summary>The deepest folder that holds all the types.</summary>
        public static string GetCommonFolder(IEnumerable<Node> types)
        {
            string common = null;
            foreach (string folder in types.Select(GetFolder).Distinct())
            {
                common ??= folder;
                while (common.Length > 0 && folder != common && !folder.StartsWith(common + "/", StringComparison.Ordinal))
                    common = common.Substring(0, Math.Max(0, common.LastIndexOf('/')));
            }
            return common ?? string.Empty;
        }

        /// <summary>The folder right under <paramref name="parent"/> that holds a type; the parent itself when directly in it.</summary>
        public static string GetSubfolder(Node node, string parent)
        {
            string folder = GetFolder(node);
            if (folder == parent)
                return parent;
            int start = parent.Length > 0 ? parent.Length + 1 : 0, end = folder.IndexOf('/', start);
            return end < 0 ? folder : folder.Substring(0, end);
        }

        private ArchitectureReport CreateReport()
        {
            ArchitectureReport report = new() { TypeCount = _nodes.Count };
            if (_nodes.Count == 0)
                return report;
            Measure now = Take(new HashSet<int>());
            double total = GetTotal(now);
            if (_nodes.Count >= MinimumTypes)
                report.Score = (int)Math.Round(total);
            else if (_nodes.Count >= IndicativeTypes)
                report.IndicativeScore = (int)Math.Round(total);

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
                    .Where(w => w.part > 1e-9 && !(criterion == ArchitectureCriterion.Propagation && IsBuildingBlock(w.index, now)))
                    .OrderByDescending(w => w.part).ThenByDescending(w => (long)now.Uses[w.index].Count * now.Users[w.index].Count).ThenBy(w => w.index)
                    .Take(MaxCauses)
                    .Select(w => new ArchitectureCause
                    {
                        Node = _nodes[w.index],
                        Part = w.part,
                        Gain = GetGain(w.index),
                        Fact = Describe(criterion, w.index, now, without[w.index]),
                    }));
            }

            AddFolderKnots(report, now);

            List<(int index, double weight)> ranked = Rank();
            report.IsSpread = report.Score < 100 && (ranked.Count == 0 || ranked[0].weight < NotableWeight);
            if (report.IsSpread)
            {
                foreach ((int index, double weight) in ranked.Take(MaxCauses))
                    AddPriority(index, weight);
                return report;
            }

            // One at a time: once the worst is dealt with, those that were only tangled with it are no longer a problem.
            HashSet<int> handled = new();
            while (report.Priorities.Count < MaxCauses && ranked.Count > 0 && ranked[0].weight >= NotableWeight)
            {
                (int index, double weight) = ranked[0];
                AddPriority(index, weight);
                handled.Add(index);
                now = without[index];
                without = GetSuspects(now).ToDictionary(s => s, s => Take(new HashSet<int>(handled) { s }));
                ranked = Rank();
            }
            return report;

            int GetGain(int index) => (int)Math.Round(GetTotal(without[index]) - total);

            // By what each one weighs even past the worst score, where the points no longer move.
            // Not the entry points: their role is accepted, what is left to fix is in the types that use them.
            List<(int index, double weight)> Rank() => without.Where(w => !_entryPoints.Contains(_nodes[w.Key].Id))
                .Select(w => (index: w.Key, weight: Enumerable.Range(0, Scales.Length).Where(c => GetScore(c, now.Shares[c]) < 100).Sum(c => GetWeight(c, w.Key, w.Value))))
                .Where(w => w.weight > 1e-9)
                .OrderByDescending(w => w.weight).ThenBy(w => w.index).ToList();

            double GetWeight(int c, int index, Measure next) => c == (int)ArchitectureCriterion.Propagation && IsBuildingBlock(index, now) ? 0
                : Scales[c].weight * (now.Shares[c] - next.Shares[c]) / Scales[c].bad;

            void AddPriority(int index, double weight)
            {
                Measure next = without[index];
                List<int> lowered = report.Criteria.Where(c => c.Score < 100).Select(c => (int)c.Criterion).ToList();
                List<int> notable = lowered.Where(c => GetWeight(c, index, next) > 0 && GetPart(c, now, next) >= NotablePart).ToList();
                if (notable.Count == 0)
                    notable = lowered.OrderByDescending(c => GetWeight(c, index, next)).Take(1).ToList();
                report.Priorities.Add(new ArchitectureCause
                {
                    Node = _nodes[index],
                    Part = weight,
                    Gain = (int)Math.Round(GetTotal(next) - GetTotal(now)),
                    Fact = string.Join("; ", notable.Select(c => Describe((ArchitectureCriterion)c, index, now, next))),
                });
            }
        }

        /// <summary>Groups of types in a loop, without those declared together in one file.</summary>
        private IEnumerable<List<int>> FindLoops(List<int>[] uses) =>
            ProblemAnalysis.FindKnots(uses).Where(knot => knot.Any(i => _nodes[i].Path != _nodes[knot[0]].Path));

        /// <summary>
        /// Few links often tie a large loop together, though no type is responsible alone. Puts the folders in the order
        /// that leaves the fewest links going backwards: those are the ones to cut.
        /// </summary>
        private void AddFolderKnots(ArchitectureReport report, Measure now)
        {
            report.InLoops = report.InLoopsAfterCuts = now.InLoops;
            string[] folders = _nodes.Select(GetFolder).ToArray();
            int[] knotOf = new int[_nodes.Count]; // 0: in no loop
            int knots = 0;
            foreach (List<int> knot in FindLoops(now.Uses))
            {
                knots++;
                foreach (int i in knot)
                    knotOf[i] = knots;
            }
            Dictionary<(string from, string to), List<Link>> between = _links
                .Where(l => knotOf[l.From] > 0 && knotOf[l.From] == knotOf[l.To] && folders[l.From] != folders[l.To])
                .GroupBy(l => (folders[l.From], folders[l.To])).ToDictionary(g => g.Key, g => g.ToList());
            if (between.Count == 0)
                return;

            Dictionary<string, int> rank = Order(between);
            List<int>[] uses = Enumerable.Range(0, _nodes.Count).Select(i => now.Uses[i].Where(t => knotOf[i] > 0 && knotOf[i] == knotOf[t]
                && (folders[i] == folders[t] || rank[folders[i]] < rank[folders[t]])).ToList()).ToArray();
            // The order is a guess, on folders: keep the links that can come back without closing a loop, largest groups first.
            foreach (((string from, string to) key, List<Link> links) in between.Where(b => rank[b.Key.from] > rank[b.Key.to])
                         .OrderByDescending(b => b.Value.Count).ThenBy(b => b.Key.from, StringComparer.Ordinal).ThenBy(b => b.Key.to, StringComparer.Ordinal)
                         .Select(b => (b.Key, b.Value)))
            {
                List<Link> toCut = links.Where(l => IsReachable(uses, l.To, l.From)).ToList();
                // Those left may still close a loop together: one at a time.
                foreach (Link link in links.Except(toCut).ToList())
                {
                    if (IsReachable(uses, link.To, link.From))
                        toCut.Add(link);
                    else
                        uses[link.From].Add(link.To);
                }
                if (toCut.Count == 0)
                    continue;
                FolderKnot found = new() { From = key.from, To = key.to, Opposite = between.TryGetValue((key.to, key.from), out List<Link> back) ? back.Count : 0 };
                found.ToCut.AddRange(toCut.Select(l => l.Edge));
                report.FolderKnots.Add(found);
            }
            report.FolderKnots.Sort((a, b) => a.ToCut.Count * (b.Opposite + 1) != b.ToCut.Count * (a.Opposite + 1)
                ? (a.ToCut.Count * (b.Opposite + 1)).CompareTo(b.ToCut.Count * (a.Opposite + 1))
                : string.CompareOrdinal(a.From + a.To, b.From + b.To));
            report.InLoopsAfterCuts = FindLoops(uses).Sum(k => k.Count);
        }

        private static bool IsReachable(List<int>[] uses, int start, int goal)
        {
            bool[] seen = new bool[uses.Length];
            seen[start] = true;
            Stack<int> pending = new();
            pending.Push(start);
            while (pending.Count > 0)
            {
                foreach (int used in uses[pending.Pop()])
                {
                    if (used == goal)
                        return true;
                    if (seen[used])
                        continue;
                    seen[used] = true;
                    pending.Push(used);
                }
            }
            return false;
        }

        /// <summary>
        /// Users first, used last, with few links going backwards (greedy order of Eades, Lin and Smyth: folders that use
        /// nothing go last, folders nothing uses go first, then the one that uses the most for what uses it), then each folder moved to its best place until nothing improves.
        /// </summary>
        private static Dictionary<string, int> Order(Dictionary<(string from, string to), List<Link>> between)
        {
            HashSet<string> left = new(between.Keys.SelectMany(k => new[] { k.from, k.to }), StringComparer.Ordinal);
            Dictionary<string, List<(string other, int count)>> outgoing = left.ToDictionary(f => f, _ => new List<(string, int)>());
            Dictionary<string, List<(string other, int count)>> incoming = left.ToDictionary(f => f, _ => new List<(string, int)>());
            Dictionary<string, int> uses = left.ToDictionary(f => f, _ => 0), usedBy = left.ToDictionary(f => f, _ => 0);
            foreach (((string from, string to) key, List<Link> links) in between.Select(b => (b.Key, b.Value)))
            {
                outgoing[key.from].Add((key.to, links.Count));
                incoming[key.to].Add((key.from, links.Count));
                uses[key.from] += links.Count;
                usedBy[key.to] += links.Count;
            }
            Dictionary<string, int> rank = new(StringComparer.Ordinal);
            int first = 0, last = int.MaxValue;
            while (left.Count > 0)
            {
                string next = left.OrderByDescending(f => uses[f] == 0 ? int.MaxValue : usedBy[f] == 0 ? int.MaxValue - 1 : uses[f] - usedBy[f])
                    .ThenBy(f => f, StringComparer.Ordinal).First();
                rank[next] = uses[next] == 0 ? last-- : first++;
                left.Remove(next);
                foreach ((string other, int count) in outgoing[next])
                    usedBy[other] -= count;
                foreach ((string other, int count) in incoming[next])
                    uses[other] -= count;
            }

            const int MaxPasses = 20;
            List<string> order = rank.OrderBy(r => r.Value).Select(r => r.Key).ToList();
            bool improved = true;
            for (int pass = 0; pass < MaxPasses && improved; pass++)
            {
                improved = false;
                foreach (string folder in order.ToList())
                {
                    int old = order.IndexOf(folder);
                    order.RemoveAt(old);
                    Dictionary<string, int> change = new(StringComparer.Ordinal); // links going backwards, once the folder is after this one
                    foreach ((string other, int count) in outgoing[folder])
                        change[other] = change.GetValueOrDefault(other) + count;
                    foreach ((string other, int count) in incoming[folder])
                        change[other] = change.GetValueOrDefault(other) - count;
                    int backwards = 0, least = 0, best = 0, atOld = 0;
                    for (int i = 0; i < order.Count; i++)
                    {
                        backwards += change.GetValueOrDefault(order[i]);
                        if (i + 1 == old)
                            atOld = backwards;
                        if (backwards < least)
                            (least, best) = (backwards, i + 1);
                    }
                    improved |= least < atOld;
                    order.Insert(least < atOld ? best : old, folder);
                }
            }
            for (int i = 0; i < order.Count; i++)
                rank[order[i]] = i;
            return rank;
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
            foreach (List<int> knot in FindLoops(uses))
            {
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

        /// <summary>
        /// Depends on one other type at most, directly or not (an identifier, a base interface): it is reused, and passes on
        /// next to no change but its own.
        /// </summary>
        private static bool IsBuildingBlock(int index, Measure now) => now.Uses[index].Count == 0
            || (now.Uses[index].Count == 1 && now.Uses[now.Uses[index][0]].All(i => i == index));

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
                .Concat(Top(i => IsBuildingBlock(i, now) ? 0 : (long)now.ReachedBy[i] * now.Users[i].Count))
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
