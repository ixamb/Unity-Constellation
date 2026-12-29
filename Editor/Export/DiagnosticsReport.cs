using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Constellation.Editor.Core;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Export
{
    /// <summary>The Diagnostics view as a Markdown text, in the language of the interface. Pure C#.</summary>
    public static class DiagnosticsReport
    {
        public const int MaxEntries = 20;

        /// <param name="subject">What was diagnosed: the whole project, or a part of it.</param>
        /// <param name="progress">Difference with the reference; null without one.</param>
        /// <param name="problems">Title of each list, with its entries.</param>
        public static string ToMarkdown(string subject, DateTime date, DependencyGraph graph, ArchitectureReport architecture, string progress,
            IEnumerable<(string title, List<string> entries)> problems, int ignored)
        {
            StringBuilder text = new();
            text.Append($"# {Escape(Tr("report.title", subject))}\n\n{date:yyyy-MM-dd}");
            if (architecture.TypeCount > 0)
            {
                int? score = architecture.Score ?? architecture.IndicativeScore;
                text.Append($" · {Tr("count.types", architecture.TypeCount)}");
                if (score.HasValue)
                    text.Append($" · **{(architecture.Score.HasValue ? string.Empty : "~")}{ArchitectureReport.GetGrade(score)} · {score}/100**");
                if (architecture.IndicativeScore.HasValue)
                    text.Append($"\n\n{Tr("architecture.indicative_grade.why", ArchitectureScore.MinimumTypes)}");
                else if (!score.HasValue)
                    text.Append($"\n\n{Tr("architecture.too_few_types", ArchitectureScore.IndicativeTypes)}");
                if (progress != null)
                    text.Append($"\n\n{progress.Replace("\n", "  \n")}"); // two spaces: a line break
            }
            text.Append('\n');

            if (architecture.Priorities.Count > 0)
            {
                AddTitle(Tr("architecture.priorities"));
                if (architecture.IsSpread)
                    text.Append($"{Tr("architecture.priorities.spread")}\n\n");
                int rank = 1;
                foreach (ArchitectureCause cause in architecture.Priorities)
                {
                    string gain = cause.Gain > 0 ? $" ({Tr("architecture.gain", cause.Gain)})" : string.Empty;
                    text.Append($"{rank++}. **{Escape(cause.Node.Name)}**{gain}: {Escape(cause.Fact)}. {Escape(cause.Node.Path)}\n");
                }
            }
            if (architecture.FolderKnots.Count > 0)
            {
                AddTitle(Tr("architecture.folders", architecture.FolderKnots.Sum(k => k.ToCut.Count)));
                AddEntries(architecture.FolderKnots.Select(k => Tr("architecture.folders.cut", k.From, k.To, k.ToCut.Count, k.Opposite)
                    + ": " + string.Join(", ", k.ToCut.Take(5).Select(l => $"{GetName(l.SourceId)} → {GetName(l.TargetId)}")) + (k.ToCut.Count > 5 ? "…" : string.Empty)));
            }
            if (architecture.Criteria.Count > 0)
            {
                AddTitle(Tr("architecture.criteria"));
                text.Append($"| {Tr("report.criterion")} | {Tr("report.score")} | {Tr("report.finding")} |\n|---|---|---|\n");
                foreach (CriterionScore criterion in architecture.Criteria)
                    text.Append($"| {TrEnum(criterion.Criterion)} | {(criterion.Score.HasValue ? $"{criterion.Score}/100" : "–")} | {Escape(criterion.Fact)} |\n");
            }

            bool any = false;
            foreach ((string title, List<string> entries) in problems.Where(p => p.entries.Count > 0))
            {
                any = true;
                AddTitle($"{title} ({entries.Count})");
                AddEntries(entries);
            }
            if (!any)
                text.Append($"\n{(ignored > 0 ? Tr("diagnostics.all_ignored") : Tr("diagnostics.nothing"))}\n");
            if (ignored > 0)
                text.Append($"\n{Tr("diagnostics.ignored", ignored)}\n");
            return text.ToString();

            void AddTitle(string title) => text.Append($"\n## {Escape(title)}\n\n");

            // Several links between the same two elements read the same: once, with their number.
            void AddEntries(IEnumerable<string> entries)
            {
                List<IGrouping<string, string>> lines = entries.GroupBy(e => e).ToList();
                foreach (IGrouping<string, string> line in lines.Take(MaxEntries))
                    text.Append($"- {Escape(line.Key)}{(line.Count() > 1 ? $" ×{line.Count()}" : string.Empty)}\n");
                if (lines.Count > MaxEntries)
                    text.Append($"- {Tr("count.more", lines.Skip(MaxEntries).Sum(l => l.Count()))}\n");
            }

            string GetName(string id) => graph.TryGetNode(id, out Node node) ? node.Name : id;
        }

        /// <summary>"List&lt;T&gt;" and "_name_" are not markup.</summary>
        private static string Escape(string value)
        {
            StringBuilder escaped = new();
            foreach (char c in value.Replace('\n', ' '))
            {
                if ("\\`*_<>[]|".IndexOf(c) >= 0)
                    escaped.Append('\\');
                escaped.Append(c);
            }
            return escaped.ToString();
        }
    }
}
