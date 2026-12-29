using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.UI
{
    public sealed partial class ConstellationListWindow
    {
        /// <summary>
        /// The diagnostics: grade of the architecture, problems found and those ignored, for the project or a part of it.
        /// Nested to share the rows of the lists. The window keeps the part shown, to find it again after a reload.
        /// </summary>
        private sealed class DiagnosticsView
        {
            private readonly ConstellationListWindow _window;

            private VisualElement _partBar;
            private Button _reportButton;

            /// <summary>What the diagnostics show, for the report: title and entries of each list.</summary>
            private readonly List<(string title, List<string> entries)> _reported = new();

            /// <summary>What the summary on top of the diagnostics lists, and where it leads.</summary>
            private readonly List<(string text, string tooltip, Foldout section)> _toLookAt = new();
            private System.Func<string> _createReport;

            public DiagnosticsView(ConstellationListWindow window) => _window = window;

            public void RemoveBar() => _partBar?.RemoveFromHierarchy();

            // The grade is measured again only when the index, the rules or the language of its texts change.
            private ArchitectureReport _architecture;
            private int _architectureRevision = -1;
            private RuleReport _architectureRules;
            private string _architectureLanguage;

            private ArchitectureReport GetArchitecture(DependencyGraph graph, ScriptAssemblies assemblies, RuleReport rules)
            {
                if (_architecture == null || _architectureRevision != ConstellationIndex.Revision || _architectureRules != rules
                    || _architectureLanguage != Localization.Current)
                {
                    _architecture = ConstellationRules.Grade(graph, assemblies, assemblies.GetAssembly, rules, n => IsDiagnosed(n, assemblies.GetAssembly));
                    _architectureRevision = ConstellationIndex.Revision;
                    _architectureRules = rules;
                    _architectureLanguage = Localization.Current;
                }
                return _architecture;
            }

            private ArchitectureReport _referenceArchitecture;
            private System.DateTime _referenceArchitectureTime;
            private IReadOnlyList<ArchitectureRule> _referenceArchitectureRules;

            /// <summary>
            /// "62 → 68": the reference scan is graded again with today's rules and entry points, so that only the code
            /// makes the difference.
            /// </summary>
            private string DescribeProgress(ArchitectureReport report)
            {
                System.DateTime? time = ConstellationIndex.ReferenceTime;
                if (!time.HasValue)
                    return Tr("architecture.no_reference");
                IReadOnlyList<ArchitectureRule> rules = ConstellationRules.Get();
                if (_referenceArchitecture == null || _referenceArchitectureTime != time || _referenceArchitectureRules != rules)
                {
                    IndexSnapshot reference = ConstellationIndex.GetReference(out string error);
                    if (reference == null)
                        return Tr("changes.unreadable_reference", time, error);
                    ScriptAssemblies assemblies = _window.GetScriptAssemblies();
                    _referenceArchitecture = ConstellationRules.Grade(reference.Graph, assemblies, assemblies.GetFormerAssembly,
                        ArchitectureRules.Check(reference.Graph, rules, assemblies.GetFormerAssembly), n => IsDiagnosed(n, assemblies.GetFormerAssembly));
                    _referenceArchitectureTime = time.Value;
                    _referenceArchitectureRules = rules;
                }
                if (!_referenceArchitecture.Score.HasValue)
                    return Tr("architecture.reference_not_graded", time);

                string progress = Tr("architecture.progress", time, _referenceArchitecture.Score, report.Score, Signed(report.Score.Value - _referenceArchitecture.Score.Value));
                List<string> criteria = report.Criteria.Zip(_referenceArchitecture.Criteria, (now, before) => (now.Criterion, change: now.Score - before.Score))
                    .Where(c => c.change.HasValue && c.change != 0).Select(c => $"{TrEnum(c.Criterion)} {Signed(c.change.Value)}").ToList();
                return criteria.Count == 0 ? progress : $"{progress}\n{string.Join(" · ", criteria)}";

                static string Signed(int change) => change.ToString("+0;-0;0");
            }

            private void AddArchitecture(DependencyGraph graph, ArchitectureReport report)
            {
                if (report.TypeCount == 0)
                    return;
                Foldout section = new()
                {
                    text = (report.Score.HasValue ? Tr("architecture.grade")
                            : report.IndicativeScore.HasValue ? Tr("architecture.indicative_grade", report.TypeCount)
                            : Tr("architecture.no_grade", report.TypeCount, ArchitectureScore.IndicativeTypes))
                        + (_window.diagnosedPart == ProjectPart.Project ? string.Empty : $" — {_window.diagnosedName}"),
                    value = true,
                };
                section.AddToClassList("cst-section");
                section.AddToClassList("cst-architecture");
                if (report.Score.HasValue)
                    AddScore(section, report.Score, $"{report.Grade} · {report.Score}/100");
                else if (report.IndicativeScore.HasValue)
                    AddScore(section, null, $"~{ArchitectureReport.GetGrade(report.IndicativeScore)} · {report.IndicativeScore}/100"); // gray
                Label why = new((report.Score.HasValue ? string.Empty
                        : report.IndicativeScore.HasValue ? Tr("architecture.indicative_grade.why", ArchitectureScore.MinimumTypes) + " "
                        : Tr("architecture.too_few_types", ArchitectureScore.IndicativeTypes) + " ")
                    + Tr("architecture.why", report.TypeCount)
                    + (_window.diagnosedPart == ProjectPart.Project ? string.Empty : " " + Tr("diagnostics.part.links")));
                why.AddToClassList("cst-message");
                section.Add(why);
                if (report.Score.HasValue)
                {
                    Label progress = new(DescribeProgress(report)) { enableRichText = false };
                    progress.AddToClassList("cst-message");
                    progress.AddToClassList("cst-progress");
                    section.Add(progress);
                }

                if (report.Priorities.Count > 0)
                {
                    Foldout first = new() { text = Tr("architecture.priorities"), value = true };
                    first.tooltip = Tr("architecture.priorities.tooltip");
                    if (report.IsSpread)
                        AddNote(first, Tr("architecture.priorities.spread"));
                    foreach (ArchitectureCause cause in report.Priorities)
                        first.Add(CreateCause(cause, cause.Gain > 0 ? Tr("architecture.gain", cause.Gain) : null));
                    AddBlock(section, first, "cst-block--first");
                    _toLookAt.Add((Tr("diagnostics.overview.priorities", string.Join(", ", report.Priorities.Take(3).Select(c => c.Node.Name))
                        + (report.Priorities.Count > 3 ? "…" : string.Empty)), first.tooltip, first));
                }
                if (report.Score.HasValue)
                    AddParts(graph, section);
                AddFolderKnots(graph, section, report);
                AddEntryPoints(graph, section);
                Foldout criteria = new() { text = Tr("architecture.criteria") };
                Fold(criteria, "criteria");
                foreach (CriterionScore criterion in report.Criteria)
                {
                    Foldout details = new()
                    {
                        text = Tr("architecture.criterion", TrEnum(criterion.Criterion), criterion.Fact),
                        value = false,
                    };
                    AddScore(details, criterion.Score, criterion.Score.HasValue ? $"{criterion.Score}/100" : "–");
                    if (criterion.IsSpread)
                        AddNote(details, Tr("architecture.spread"));
                    else if (criterion.Causes.Count == 0)
                        AddNote(details, Tr("architecture.no_cause"));
                    foreach (ArchitectureCause cause in criterion.Causes)
                        details.Add(CreateCause(cause, cause.Part < 0.001 ? Tr("architecture.part.tiny") : Tr("architecture.part", 100 * cause.Part)));
                    criteria.Add(details);
                }
                AddBlock(section, criteria);
                _window._content.Add(section);
            }

            /// <summary>Where the problem is: folder by folder. Measured when unfolded.</summary>
            private void AddParts(DependencyGraph graph, VisualElement section)
            {
                ScriptAssemblies assemblies = _window.GetScriptAssemblies();
                List<Node> types = ConstellationRules.GetGradedTypes(graph, assemblies).Where(n => IsDiagnosed(n, assemblies.GetAssembly)).ToList();
                if (types.Select(ArchitectureScore.GetFolder).Distinct().Count() > 1)
                    AddBlock(section, CreateLazyFoldout(Tr("architecture.where"), list =>
                    {
                        AddNote(list, Tr("architecture.parts.why", ArchitectureScore.MinimumTypes));
                        AddSubparts(list, types);
                    }), "cst-block--where");

                // Parts of a few types, each weighed on the whole project.
                List<PartScore> GradeParts(List<Node> of, System.Func<Node, string> partOf, int maximum = int.MaxValue)
                {
                    HashSet<Node> kept = new(of);
                    return ConstellationRules.GradeParts(graph, assemblies, _window.CheckRules(graph), n => kept.Contains(n) ? partOf(n) : null, maximum,
                        n => IsDiagnosed(n, assemblies.GetAssembly));
                }

                Foldout CreatePart(PartScore part, string name)
                {
                    Foldout entry = CreateLazyFoldout(Tr("architecture.part_of", name, 100 * part.Share, 100 * part.Size, part.Types.Count, part.InLoops),
                        list => AddSubparts(list, part.Types));
                    if (part.Score.HasValue)
                        AddScore(entry, part.Score, $"{part.Score}/100");
                    return entry;
                }

                // The folders inside; in the last one, its heaviest types.
                void AddSubparts(VisualElement list, List<Node> of)
                {
                    string parent = ArchitectureScore.GetCommonFolder(of);
                    if (of.All(n => ArchitectureScore.GetFolder(n) == parent))
                    {
                        foreach (PartScore type in GradeParts(of, n => n.Id, MaxTypesWeighed).Take(MaxTypesShown))
                        {
                            VisualElement entry = _window.CreateRow(type.Types[0], null, LinkDirection.Dependents, new Ancestry(null, null));
                            entry.Q(className: "cst-row").Add(CreateTag(Tr("architecture.part", 100 * type.Share), "cst-tag--weight"));
                            list.Add(entry);
                        }
                        if (of.Count > MaxTypesShown)
                            AddNote(list, Tr("count.more", of.Count - MaxTypesShown));
                        return;
                    }
                    foreach (PartScore part in GradeParts(of, n => ArchitectureScore.GetSubfolder(n, parent)))
                    {
                        string name = NodePaths.GetFileName(part.Key);
                        Foldout entry = CreatePart(part, part.Key == parent ? Tr("architecture.part_direct", name) : name);
                        entry.tooltip = part.Key;
                        list.Add(entry);
                    }
                }
            }

            private const int MaxTypesWeighed = 20;
            private const int MaxTypesShown = 5;

            /// <summary>A folded list filled the first time it is unfolded.</summary>
            private static Foldout CreateLazyFoldout(string title, System.Action<VisualElement> fill)
            {
                Foldout foldout = new() { text = title, value = false };
                bool filled = false;
                foldout.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != foldout || !evt.newValue || filled)
                        return;
                    filled = true;
                    fill(foldout);
                });
                return foldout;
            }

            /// <summary>One part of the grade section, in its own frame.</summary>
            private static void AddBlock(VisualElement section, Foldout block, string accent = null)
            {
                block.AddToClassList("cst-block");
                if (accent != null)
                    block.AddToClassList(accent);
                section.Add(block);
            }

            private static void AddNote(VisualElement parent, string text)
            {
                Label note = new(text) { style = { whiteSpace = WhiteSpace.Normal } };
                note.AddToClassList("cst-more");
                parent.Add(note);
            }

            private void AddFolderKnots(DependencyGraph graph, VisualElement section, ArchitectureReport report)
            {
                if (report.FolderKnots.Count == 0)
                    return;
                Foldout list = new() { text = Tr("architecture.folders", report.FolderKnots.Sum(k => k.ToCut.Count)), value = true };
                AddNote(list, Tr("architecture.folders.why", report.InLoops, report.InLoopsAfterCuts));
                foreach (FolderKnot knot in report.FolderKnots.Take(MaxChildrenShown))
                {
                    Foldout entry = new()
                    {
                        text = Tr("architecture.folders.cut", Short(knot.From), Short(knot.To), knot.ToCut.Count, knot.Opposite),
                        value = false,
                    };
                    Button show = new(() => ConstellationWindow.OpenCuts(knot.ToCut)) { text = Tr("architecture.folders.show"), tooltip = Tr("architecture.folders.show.tooltip") };
                    show.AddToClassList("cst-show-map");
                    entry.Q<Label>(className: Foldout.textUssClassName).parent.Add(show);
                    foreach (Edge link in knot.ToCut.Take(MaxChildrenShown))
                    {
                        graph.TryGetNode(link.SourceId, out Node source);
                        graph.TryGetNode(link.TargetId, out Node target);
                        entry.Add(_window.CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null), target));
                    }
                    if (knot.ToCut.Count > MaxChildrenShown)
                        AddNote(entry, Tr("count.more", knot.ToCut.Count - MaxChildrenShown));
                    list.Add(entry);
                }
                if (report.FolderKnots.Count > MaxChildrenShown)
                    AddNote(list, Tr("count.more", report.FolderKnots.Count - MaxChildrenShown));
                AddBlock(section, list);

                static string Short(string folder) => folder.StartsWith("Assets/", System.StringComparison.Ordinal) ? folder.Substring(7) : folder;
            }

            /// <summary>What the grade leaves out, always shown: a grade must not look better than it is.</summary>
            private void AddEntryPoints(DependencyGraph graph, VisualElement section)
            {
                IReadOnlyList<string> ids = ConstellationRules.GetEntryPoints();
                if (ids.Count == 0)
                    return;
                Foldout list = new() { text = Tr("architecture.entry_points", ids.Count), value = false };
                AddNote(list, Tr("architecture.entry_points.why"));
                foreach (string id in ids)
                {
                    if (graph.TryGetNode(id, out Node node))
                    {
                        // Unfolds to what uses it: that part still counts.
                        VisualElement entry = _window.CreateRow(node, null, LinkDirection.Dependents, new Ancestry(null, null));
                        int users = graph.GetIncoming(id).Count(e => graph.TryGetNode(e.SourceId, out Node user) && user.IsCodeType);
                        entry.Q(className: "cst-row").Add(CreateTag(users == 1 ? Tr("architecture.entry_points.user") : Tr("architecture.entry_points.users", users), null));
                        list.Add(entry);
                        continue;
                    }
                    list.Add(new Button(() => ConstellationRules.ToggleEntryPoint(id))
                    {
                        text = Tr("architecture.entry_points.gone", id.Substring(Node.CodeTypeIdPrefix.Length)),
                        style = { alignSelf = Align.FlexStart },
                    });
                }
                AddBlock(section, list);
            }

            /// <summary>Colored badge between the arrow and the title of a foldout, visible folded too.</summary>
            private static void AddScore(Foldout foldout, int? score, string text)
            {
                Label badge = new(text) { tooltip = Tr("architecture.score.tooltip"), enableRichText = false };
                badge.AddToClassList("cst-score");
                badge.AddToClassList($"cst-score--{ArchitectureReport.GetGrade(score) ?? "none"}");
                VisualElement title = foldout.Q<Label>(className: Foldout.textUssClassName);
                title.parent.Insert(title.parent.IndexOf(title), badge);
            }

            private VisualElement CreateCause(ArchitectureCause cause, string weight)
            {
                VisualElement entry = _window.CreateRow(cause.Node, null, LinkDirection.Dependents, new Ancestry(null, null));
                VisualElement row = entry.Q(className: "cst-row");
                if (weight != null)
                    row.Add(CreateTag(weight, "cst-tag--weight"));
                Label fact = new(cause.Fact);
                fact.AddToClassList("cst-cause");
                entry.Insert(1, fact);
                return entry;
            }

            private bool IsDiagnosed(Node node, System.Func<Node, string> assemblyOf) =>
                _window.diagnosedPart == ProjectPart.Project
                || (ScanScopes.IsOwn(node.Path) && ArchitectureRules.IsIn(node, _window.diagnosedPart, _window.diagnosedName, assemblyOf));

            private string DiagnosedSubject => _window.diagnosedPart == ProjectPart.Project ? TrEnum(_window.diagnosedPart) : _window.diagnosedName;

            private void Diagnose(ProjectPart part, string name)
            {
                Choose(part, name);
                _window.Refresh();
            }

            /// <summary>What to diagnose the next time the view is built.</summary>
            public void Choose(ProjectPart part, string name)
            {
                _window.diagnosedPart = part;
                _window.diagnosedName = name;
                _architecture = null;
                _referenceArchitecture = null;
            }

            /// <summary>Lists that the user unfolded: they stay so when the page is built again, after ignoring an entry for example.</summary>
            private readonly HashSet<string> _unfolded = new();

            /// <summary>Folded until the user unfolds it.</summary>
            private void Fold(Foldout foldout, string key)
            {
                foldout.value = _unfolded.Contains(key);
                foldout.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != foldout)
                        return;
                    if (evt.newValue)
                        _unfolded.Add(key);
                    else
                        _unfolded.Remove(key);
                });
            }

            /// <summary>Above the list, to stay in view: the whole project, or an assembly, a namespace or a folder picked in a list.</summary>
            private void ShowPartBar(DependencyGraph graph)
            {
                _partBar = new VisualElement();
                _partBar.AddToClassList("cst-part-bar");
                _partBar.Add(new Label(Tr("diagnostics.part")));
                PopupField<ProjectPart> part = new(((ProjectPart[])System.Enum.GetValues(typeof(ProjectPart))).ToList(), _window.diagnosedPart, p => TrEnum(p), p => TrEnum(p))
                {
                    tooltip = Tr("diagnostics.part.tooltip"),
                };
                part.RegisterValueChangedCallback(evt => Diagnose(evt.newValue, string.Empty));
                _partBar.Add(part);
                if (_window.diagnosedPart != ProjectPart.Project)
                {
                    Button pick = new() { text = (_window.diagnosedName.Length > 0 ? _window.diagnosedName : Tr("diagnostics.part.pick")) + " ▾", enableRichText = false };
                    pick.AddToClassList("cst-part-name");
                    pick.clicked += () =>
                    {
                        (List<string> folders, List<string> assemblies, List<string> namespaces) = ArchitectureRules.GetNames(graph, _window.GetScriptAssemblies().GetAssembly, ownOnly: true);
                        List<string> names = _window.diagnosedPart switch { ProjectPart.Folder => folders, ProjectPart.Assembly => assemblies, _ => namespaces };
                        new NameDropdown(TrEnum(_window.diagnosedPart), new[] { (string.Empty, names) }, name => Diagnose(_window.diagnosedPart, name)).Show(pick.worldBound);
                    };
                    _partBar.Add(pick);
                }
                _partBar.Add(new VisualElement { style = { flexGrow = 1 } });
                _reportButton = new Button(() => ConstellationExport.SaveReportWithDialog(DiagnosedSubject, _createReport()))
                {
                    text = Tr("diagnostics.export"),
                    tooltip = Tr("diagnostics.export.tooltip"),
                };
                _reportButton.SetEnabled(false); // until there is something to report on
                _partBar.Add(_reportButton);
                if (_window.diagnosedPart == ProjectPart.Project)
                {
                    Button accept = new(() => AcceptState(graph)) { text = Tr("diagnostics.accept"), tooltip = Tr("diagnostics.accept.tooltip") };
                    accept.SetEnabled(!ConstellationIndex.IsStale && !ConstellationIndex.CodeLinksPending && ConstellationRules.Error == null);
                    _partBar.Add(accept);
                }
                _partBar.Add(new Button(() => ConstellationSettingsWindow.Open(SettingsScope.Lists))
                {
                    text = Tr("diagnostics.edit_rules"),
                    tooltip = Tr("diagnostics.edit_rules.tooltip"),
                });
                _window._content.parent.Insert(_window._content.parent.IndexOf(_window._content), _partBar);
            }

            /// <summary>Saves what the check in CI starts from.</summary>
            private void AcceptState(DependencyGraph graph)
            {
                RuleReport rules = _window.CheckRules(graph);
                AcceptedState state = AcceptedState.Create(graph, rules, GetArchitecture(graph, _window.GetScriptAssemblies(), rules).Score, ConstellationIndex.Scope,
                    new HashSet<string>(ConstellationRules.GetIgnored().Select(d => d.key)));
                if (EditorUtility.DisplayDialog("Constellation", Tr("diagnostics.accept.confirm", state.problems.Count, state.loops.Count, ConstellationBaseline.FilePath),
                        Tr("diagnostics.accept.ok"), Tr("common.cancel")))
                    _window.ShowNotification(new GUIContent(ConstellationBaseline.Save(state) ? Tr("diagnostics.accept.saved") : Tr("diagnostics.accept.failed")));
            }

            /// <summary>One section per sort of problem; the sorts without any are left out.</summary>
            public void Build(DependencyGraph graph)
            {
                _reported.Clear();
                _toLookAt.Clear();
                ShowPartBar(graph);
                if (_window.diagnosedPart != ProjectPart.Project && _window.diagnosedName.Length == 0)
                {
                    _window.AddMessage(Tr("diagnostics.part.pick_first"));
                    return;
                }
                List<Edge> missing = ProblemAnalysis.FindMissing(graph);
                List<DependencyCycle> cycles = ProblemAnalysis.FindCycles(graph);
                ScriptAssemblies assemblies = _window.GetScriptAssemblies();
                // Only references written in an .asmdef of the project: Assembly-CSharp references the others by itself.
                List<(string from, string to)> references = ProblemAnalysis.FindUnusedReferences(graph, assemblies.GetAssembly,
                    assemblies.References.Where(r => ScriptAssemblies.GetDefinitionPath(r.from)?.StartsWith("Assets/", System.StringComparison.Ordinal) == true));
                List<(Node node, int uses, int usedBy)> hubs = ProblemAnalysis.FindHubs(graph, entryPoints: new HashSet<string>(ConstellationRules.GetEntryPoints()));
                RuleReport rules = _window.CheckRules(graph);
                if (ConstellationRules.Error != null)
                    _window.AddMessage(ConstellationRules.Error);

                bool whole = _window.diagnosedPart == ProjectPart.Project;
                bool IsIn(Node node) => IsDiagnosed(node, assemblies.GetAssembly);
                bool StartsIn(Edge link) => graph.TryGetNode(link.SourceId, out Node source) && IsIn(source);
                if (!graph.Nodes.Any(IsIn))
                {
                    _window.AddMessage(Tr("diagnostics.part.empty", _window.diagnosedName));
                    return;
                }
                ArchitectureReport architecture = GetArchitecture(graph, assemblies, rules);
                AddArchitecture(graph, architecture);

                IReadOnlyList<IgnoredDiagnostic> ignored = ConstellationRules.GetIgnored();
                HashSet<string> ignoredKeys = new(ignored.Select(d => d.key)), found = new();
                // Notes what is found, to tell the ignored diagnostics that no longer exist.
                bool IsReported(IgnoredDiagnostic diagnostic)
                {
                    found.Add(diagnostic.key);
                    return !ignoredKeys.Contains(diagnostic.key);
                }
                missing = missing.Where(StartsIn).Where(l => IsReported(IgnoredDiagnostic.Missing(graph, l))).ToList();
                cycles = cycles.Where(c => c.Members.Any(IsIn)).Where(c => IsReported(IgnoredDiagnostic.Cycle(c))).ToList();
                references = references.Where(r => _window.diagnosedPart switch
                {
                    ProjectPart.Assembly => r.from == _window.diagnosedName,
                    ProjectPart.Folder => ScriptAssemblies.GetDefinitionPath(r.from).StartsWith(_window.diagnosedName + "/", System.StringComparison.Ordinal),
                    _ => whole, // declared by an assembly, not by a namespace
                }).Where(r => IsReported(IgnoredDiagnostic.UnusedReference(r))).ToList();
                hubs = hubs.Where(h => IsIn(h.node)).Where(h => IsReported(IgnoredDiagnostic.Hub(h.node))).ToList();
                List<KeyValuePair<Edge, ArchitectureRule>> violations = rules.Violations.Where(v => StartsIn(v.Key)).Where(v => IsReported(IgnoredDiagnostic.BrokenRule(graph, v.Value, v.Key))).ToList();
                List<(ArchitectureRule rule, string side)> unmatchedRules = whole ? rules.Unmatched : new();
                if (!whole)
                    ignored = ignored.Where(d => found.Contains(d.key)).ToList();
                if (missing.Count + cycles.Count + references.Count + hubs.Count + violations.Count + unmatchedRules.Count == 0)
                    _window.AddMessage(ignored.Count == 0 ? Tr("diagnostics.nothing") : Tr("diagnostics.all_ignored"));
                else
                    _window.AddMessage(Tr("diagnostics.ignore_hint"));

                foreach (IGrouping<ArchitectureRule, Edge> broken in violations.GroupBy(v => v.Value, v => v.Key))
                {
                    AddProblems(Tr("diagnostics.broken_rule", broken.Key), Tr("diagnostics.broken_rule.why"), broken.ToList(), link =>
                    {
                        graph.TryGetNode(link.SourceId, out Node source);
                        graph.TryGetNode(link.TargetId, out Node target);
                        return _window.CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null), target);
                    }, link => IgnoredDiagnostic.BrokenRule(graph, broken.Key, link), SourceOf);
                }

                AddProblems(Tr("diagnostics.idle_rules"), Tr("diagnostics.idle_rules.why"),
                    unmatchedRules, unmatched =>
                    {
                        Label row = new(Tr("diagnostics.idle_rules.row", unmatched.rule, unmatched.side)) { enableRichText = false };
                        row.AddToClassList("cst-row");
                        return row;
                    });

                AddProblems(Tr("diagnostics.missing"), Tr("diagnostics.missing.why"), missing, link =>
                {
                    graph.TryGetNode(link.SourceId, out Node source);
                    graph.TryGetNode(link.TargetId, out Node target);
                    VisualElement entry = _window.CreateRow(source, link, LinkDirection.Dependents, new Ancestry(null, null), target);
                    bool unresolved = link.TargetId.StartsWith("unresolved:", System.StringComparison.Ordinal);
                    Label tag = CreateTag(unresolved ? Tr("tag.unresolved") : Tr("tag.missing"), "cst-tag--missing");
                    tag.tooltip = target.Path;
                    entry.Q(className: "cst-row").Add(tag);
                    return entry;
                }, link => IgnoredDiagnostic.Missing(graph, link), SourceOf);

                AddProblems(Tr("diagnostics.cycles"), Tr("diagnostics.cycles.why"), cycles, cycle =>
                {
                    Foldout loop = new() { text = Tr("cycle.summary", cycle.Members.Count, string.Join(", ", cycle.Members.Take(4).Select(n => n.Name)))
                        + (cycle.Members.Count > 4 ? "…" : string.Empty), value = false };
                    bool filled = false;
                    loop.RegisterValueChangedCallback(evt =>
                    {
                        if (evt.target != loop || !evt.newValue || filled)
                            return;
                        filled = true;
                        loop.Add(_window.CreateRow(cycle.Members[0], null, LinkDirection.Dependencies, new Ancestry(null, null)));
                        int level = 1;
                        foreach (Edge link in cycle.Links.Take(MaxChildrenShown))
                        {
                            // Each row says how the one above uses it; the last one is the first again.
                            graph.TryGetNode(link.TargetId, out Node node);
                            VisualElement row = _window.CreateRow(node, link, LinkDirection.Dependencies, new Ancestry(link.SourceId, null));
                            row.style.marginLeft = 14f * System.Math.Min(level++, 10);
                            loop.Add(row);
                        }
                        int others = cycle.Members.Count - cycle.Links.Count;
                        if (others > 0)
                        {
                            Label more = new(Tr("diagnostics.cycles.more", others));
                            more.AddToClassList("cst-more");
                            loop.Add(more);
                        }
                    });
                    return loop;
                }, IgnoredDiagnostic.Cycle);

                AddProblems(Tr("diagnostics.unused_references"), Tr("diagnostics.unused_references.why"), references, reference =>
                {
                    VisualElement row = new() { tooltip = Tr("diagnostics.unused_references.tooltip") };
                    row.AddToClassList("cst-row");
                    Label name = new($"{reference.from} → {reference.to}");
                    name.AddToClassList("cst-name");
                    row.Add(name);
                    row.RegisterCallback<ClickEvent>(_ => EditorGUIUtility.PingObject(
                        AssetDatabase.LoadMainAssetAtPath(ScriptAssemblies.GetDefinitionPath(reference.from))));
                    return row;
                }, IgnoredDiagnostic.UnusedReference);

                AddProblems(Tr("diagnostics.hubs"), Tr("diagnostics.hubs.why", ProblemAnalysis.HubLinks, ProblemAnalysis.HubLinks / 4), hubs, hub =>
                {
                    VisualElement entry = _window.CreateRow(hub.node, null, LinkDirection.Dependents, new Ancestry(null, null));
                    entry.Q(className: "cst-row").Add(CreateTag(Tr("diagnostics.hubs.tag", hub.uses, hub.usedBy), null));
                    return entry;
                }, hub => IgnoredDiagnostic.Hub(hub.node));

                AddIgnored(ignored, found);
                AddOverview();

                if (unmatchedRules.Count > 0)
                    _reported.Add((Tr("diagnostics.idle_rules"), unmatchedRules.Select(u => Tr("diagnostics.idle_rules.row", u.rule, u.side)).ToList()));
                _createReport = () => DiagnosticsReport.ToMarkdown(DiagnosedSubject, System.DateTime.Now, graph, architecture,
                    architecture.Score.HasValue && ConstellationIndex.ReferenceTime.HasValue ? DescribeProgress(architecture) : null, _reported, ignored.Count);
                _reportButton.SetEnabled(true);

                string SourceOf(Edge link) => graph.TryGetNode(link.SourceId, out Node source) ? source.Name : link.SourceId;
            }

            /// <summary>The diagnostics left out, always listed, with a way back.</summary>
            private void AddIgnored(IReadOnlyList<IgnoredDiagnostic> ignored, HashSet<string> found)
            {
                if (ignored.Count == 0)
                    return;
                Foldout section = new() { text = Tr("diagnostics.ignored", ignored.Count), value = false };
                section.AddToClassList("cst-section");
                AddNote(section, Tr("diagnostics.ignored.why"));
                foreach (IgnoredDiagnostic diagnostic in ignored)
                {
                    VisualElement row = new();
                    row.AddToClassList("cst-row");
                    row.Add(new Button(() => ConstellationRules.Restore(diagnostic.key)) { text = Tr("diagnostics.restore") });
                    Label name = new($"{GetKind(diagnostic.key)} — {diagnostic.name}") { enableRichText = false };
                    name.AddToClassList("cst-name");
                    row.Add(name);
                    if (!found.Contains(diagnostic.key))
                        row.Add(CreateTag(Tr("diagnostics.ignored.gone"), null));
                    section.Add(row);
                }
                _window._content.Add(section);

                static string GetKind(string key) =>
                    key.StartsWith(IgnoredDiagnostic.RulePrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.ignored.rule") :
                    key.StartsWith(IgnoredDiagnostic.MissingPrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.missing") :
                    key.StartsWith(IgnoredDiagnostic.CyclePrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.cycles") :
                    key.StartsWith(IgnoredDiagnostic.ReferencePrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.unused_references") : Tr("diagnostics.hubs");
            }

            /// <summary>On top of the page: what it holds, in a line each; a click goes there.</summary>
            private void AddOverview()
            {
                if (_toLookAt.Count < 2)
                {
                    foreach ((string _, string _, Foldout only) in _toLookAt)
                        only.value = true;
                    return;
                }
                VisualElement overview = new();
                overview.AddToClassList("cst-overview");
                Label title = new(Tr("diagnostics.overview", _toLookAt.Count));
                title.AddToClassList("cst-overview-title");
                overview.Add(title);
                foreach ((string text, string tooltip, Foldout section) in _toLookAt)
                {
                    Button line = new(() => ShowSection(section)) { text = "→  " + text, tooltip = tooltip, enableRichText = false };
                    line.AddToClassList("cst-overview-line");
                    overview.Add(line);
                }
                _window._content.Insert(0, overview);
            }

            private void ShowSection(Foldout section)
            {
                for (VisualElement parent = section; parent != null && parent != _window._content; parent = parent.parent)
                {
                    if (parent is Foldout foldout)
                        foldout.value = true;
                }
                // Once unfolded and laid out: its title at the top of the view.
                _window._content.schedule.Execute(() => _window._content.scrollOffset =
                    new Vector2(0f, section.worldBound.y - _window._content.contentContainer.worldBound.y)).ExecuteLater(50);
            }

            /// <param name="identify">For problems that can be ignored, with a right click.</param>
            /// <param name="sourceOf">To ignore all those of the same source at once.</param>
            private void AddProblems<T>(string title, string explanation, List<T> problems, System.Func<T, VisualElement> createRow,
                System.Func<T, IgnoredDiagnostic> identify = null, System.Func<T, string> sourceOf = null)
            {
                Foldout section = _window.AddProblems(title, explanation, problems, problem =>
                {
                    VisualElement entry = createRow(problem);
                    if (identify != null)
                        entry.AddManipulator(new ContextualMenuManipulator(evt => AppendIgnore(evt.menu, problem))); // after the entries of the row, if any
                    return entry;
                });
                if (section == null)
                    return;
                Fold(section, title);
                _toLookAt.Add((section.text, explanation, section));
                if (identify != null)
                    _reported.Add((title, problems.Select(p => identify(p).name).ToList()));

                void AppendIgnore(DropdownMenu menu, T problem)
                {
                    DropdownMenuAction.Status status = ConstellationRules.Error != null ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
                    menu.AppendSeparator();
                    menu.AppendAction(Tr("diagnostics.ignore", InMenu(identify(problem).name)), _ => ConstellationRules.Ignore(new[] { identify(problem) }), status);
                    if (sourceOf == null)
                        return;
                    List<T> same = problems.Where(p => sourceOf(p) == sourceOf(problem)).ToList();
                    if (same.Count > 1)
                        menu.AppendAction(Tr("diagnostics.ignore_all", same.Count, InMenu(sourceOf(problem))), _ => ConstellationRules.Ignore(same.Select(identify)), status);
                }

                static string InMenu(string name) => name.Replace('/', '\u2215'); // a slash opens a submenu
            }
        }
    }
}
