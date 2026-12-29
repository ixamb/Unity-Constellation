using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Export
{
    /// <summary>Checks the project from the command line, so that CI can refuse a change that breaks a rule or a reference.</summary>
    public static class ConstellationCheck
    {
        // Unity itself exits with 1 when it cannot run (scripts that do not compile, no license).
        private const int CouldNotCheck = 1;
        private const int ProblemsFound = 2;

        /// <summary>
        /// Batch-mode entry point:
        /// <c>Unity -batchmode -nographics -quit -projectPath . -logFile - -executeMethod Constellation.Editor.Export.ConstellationCheck.RunFromCommandLine
        /// [-constellationRulesOnly] [-constellationScope assets|packages] [-constellationExcludePlugins] [-constellationMinimumScore 0-100]</c>.
        /// Exit code: 0 when nothing is wrong, 1 when the check could not run, 2 when it found problems.
        /// </summary>
        public static void RunFromCommandLine()
        {
            Localization.Current = Localization.English; // the same log for everyone
            int exitCode;
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                ScanScope scope = ConstellationExport.ReadScope(args);
                int? minimum = ReadMinimumScore(args);
                IReadOnlyList<ArchitectureRule> rules = ConstellationRules.Get();
                if (ConstellationRules.Error != null)
                    throw new InvalidOperationException(ConstellationRules.Error);
                AcceptedState accepted = ConstellationBaseline.Read();
                if (!ConstellationIndex.Rebuild(scope))
                    throw new InvalidOperationException("The scan was canceled.");

                DependencyGraph graph = ConstellationIndex.Graph;
                ScriptAssemblies assemblies = ScriptAssemblies.Build();
                RuleReport report = ArchitectureRules.Check(graph, rules, assemblies.GetAssembly);
                bool includeMissing = Array.IndexOf(args, "-constellationRulesOnly") < 0;
                HashSet<string> ignoredKeys = new(ConstellationRules.GetIgnored().Select(d => d.key));
                List<string> problems = Describe(graph, report, includeMissing, ignoredKeys);
                int ignored = Describe(graph, report, includeMissing).Count - problems.Count;
                int known = 0;
                ArchitectureReport architecture = ConstellationRules.Grade(graph, assemblies, assemblies.GetAssembly, report);
                Log(LogType.Log, architecture.Score.HasValue ? $"Architecture score: {architecture.Score}/100 ({architecture.Grade})."
                    : $"Architecture score: none, under {ArchitectureScore.MinimumTypes} types.");
                if (accepted != null)
                {
                    if (accepted.scope != scope)
                        Log(LogType.Warning, $"The accepted state was saved for another scan ({ScanScopes.GetLabel(accepted.scope)}) than this one ({ScanScopes.GetLabel(scope)}): "
                            + "use the same scan options, or problems may be reported as new.");
                    int before = problems.Count;
                    problems = Describe(graph, report, includeMissing, ignoredKeys.Concat(accepted.problems.Select(p => p.key)).ToHashSet());
                    known = before - problems.Count;
                    if (includeMissing)
                        problems.AddRange(DescribeWorse(graph, accepted, architecture, ignoredKeys));
                    int gone = accepted.CountFixed(graph, report);
                    if (gone > 0)
                        Log(LogType.Log, $"{gone} accepted problem(s) fixed: accept the current state again, in Diagnostics, so that they cannot come back.");
                }
                if (IsUnder(architecture, minimum))
                    problems.Add($"Architecture score {architecture.Score}/100 is under the minimum of {minimum}. Look first at: "
                        + string.Join(", ", architecture.Priorities.Select(p => $"{p.Node.Name} ({p.Node.Path})")));
                foreach (string problem in problems)
                    Log(LogType.Error, problem);
                Log(problems.Count > 0 ? LogType.Error : LogType.Log,
                    $"Check: {problems.Count} problem(s), {ignored} ignored, {(accepted == null ? string.Empty : $"{known} already accepted, ")}{rules.Count(r => r.IsComplete)} rule(s), {graph.Nodes.Count(n => n.InScope)} elements scanned.");
                exitCode = problems.Count > 0 ? ProblemsFound : 0;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                Log(LogType.Error, $"Check failed to run: {exception.Message}");
                exitCode = CouldNotCheck;
            }

            if (Application.isBatchMode)
                EditorApplication.Exit(exitCode);
        }

        /// <summary>One line per loop that is new or larger than in the accepted state, then the score if it went down.</summary>
        public static List<string> DescribeWorse(DependencyGraph graph, AcceptedState accepted, ArchitectureReport architecture, ICollection<string> ignored)
        {
            static string Names(IEnumerable<Node> nodes) => string.Join(", ", nodes.Take(10).Select(n => $"{n.Name} ({n.Path})")) + (nodes.Count() > 10 ? "…" : string.Empty);

            List<string> lines = accepted.FindNewLoops(graph, ignored).Select(l => l.added.Count == l.loop.Members.Count
                ? $"New circular dependency between {l.added.Count} elements: {Names(l.added)}"
                : $"Larger circular dependency, now {l.loop.Members.Count} elements, joined by: {Names(l.added)}").ToList();
            if (accepted.IsWorse(architecture.Score))
                lines.Add($"Architecture score {architecture.Score}/100, down from the accepted {accepted.score}. Look first at: " + Names(architecture.Priorities.Select(p => p.Node)));
            return lines;
        }

        /// <summary>The score asked for on the command line, or null.</summary>
        public static int? ReadMinimumScore(string[] args)
        {
            const string name = "-constellationMinimumScore";
            if (Array.IndexOf(args, name) < 0)
                return null;
            string value = ConstellationExport.GetArgument(args, name);
            return int.TryParse(value, out int minimum) && minimum >= 0 && minimum <= 100 ? minimum
                : throw new ArgumentException($"{name} takes a number from 0 to 100, not '{value}'.");
        }

        /// <summary>A project too small for a grade is never under the minimum.</summary>
        public static bool IsUnder(ArchitectureReport report, int? minimum) => report.Score < minimum;

        /// <summary>One line per problem: broken rules, rules that check nothing, then missing references.</summary>
        /// <param name="ignored">Keys of the <see cref="IgnoredDiagnostic"/>s to leave out.</param>
        public static List<string> Describe(DependencyGraph graph, RuleReport rules, bool includeMissing, ICollection<string> ignored = null)
        {
            string Name(string id) => !graph.TryGetNode(id, out Node node) ? id
                : node.IsCodeType ? $"{node.Name} ({node.Path})" : node.Path;
            // Where it is inside the source, when known.
            string Line(Edge edge) => $"{Name(edge.SourceId)} → {Name(edge.TargetId)}"
                + (edge.Details.Count > 0 ? $" [{edge.Details[0]}]" : string.Empty);

            bool IsIgnored(IgnoredDiagnostic diagnostic) => ignored?.Contains(diagnostic.key) == true;

            List<string> lines = rules.Violations.Where(v => !IsIgnored(IgnoredDiagnostic.BrokenRule(graph, v.Value, v.Key)))
                .Select(v => $"Broken rule \"{v.Value}\": {Line(v.Key)}").OrderBy(l => l, StringComparer.Ordinal).ToList();
            lines.AddRange(rules.Unmatched.Select(u => $"Rule \"{u.rule}\" checks nothing: \"{u.side}\" not found"));
            if (includeMissing)
                lines.AddRange(ProblemAnalysis.FindMissing(graph).Where(e => !IsIgnored(IgnoredDiagnostic.Missing(graph, e))).Select(e => $"Missing reference: {Line(e)}"));
            return lines;
        }

        private static void Log(LogType type, string message) =>
            Debug.LogFormat(type, LogOption.NoStacktrace, null, "{0}", $"[Constellation] {message}");
    }
}
