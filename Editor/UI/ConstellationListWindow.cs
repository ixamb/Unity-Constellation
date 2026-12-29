using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// The lists: links of an element (lazily expandable), its impact, the path to another one, and the diagnostics,
    /// changes and unused assets of the project.
    /// </summary>
    public sealed class ConstellationListWindow : ConstellationWindowBase
    {
        private const int MaxChildrenShown = 500;

        /// <summary>Path view: the other end of the path, from or to the target.</summary>
        [SerializeField] private string pathGuid;

        /// <summary>Diagnostics view: the part of the project they are about.</summary>
        [SerializeField] private ProjectPart diagnosedPart;
        [SerializeField] private string diagnosedName = string.Empty;

        private VisualElement _partBar;
        private Button _reportButton;

        /// <summary>What the diagnostics show, for the report: title and entries of each list.</summary>
        private readonly List<(string title, List<string> entries)> _reported = new();

        /// <summary>What the summary on top of the diagnostics lists, and where it leads.</summary>
        private readonly List<(string text, string tooltip, Foldout section)> _toLookAt = new();
        private System.Func<string> _createReport;

        private ObjectField _pathField;

        /// <summary>Unused view: checked files, the checkboxes with the files each stands for, and the bar above the list.</summary>
        private readonly HashSet<string> _checkedFiles = new();
        private readonly List<(Toggle toggle, string[] files)> _checkboxes = new();
        private VisualElement _deleteBar;
        private Button _deleteButton;

        protected override bool ShowsMaps => false;

        protected override string Title => Tr("window.lists.title");

        // Priorities: see ConstellationWindow.
        [MenuItem("Window/Constellation/Links", false, 2000)]
        private static void OpenLinks() => Open().SetView(View.Links);

        [MenuItem("Window/Constellation/Diagnostics", false, 2020)]
        private static void OpenDiagnostics() => OpenView(View.Diagnostics);

        [MenuItem("Window/Constellation/Unused Assets", false, 2021)]
        private static void OpenUnused() => OpenView(View.Unused);

        [MenuItem("Window/Constellation/Changes", false, 2022)]
        private static void OpenChanges() => OpenView(View.Changes);

        [MenuItem("Assets/Constellation/Show Links", false, 2000)]
        private static void ShowLinksForSelection() => OpenViewOfSelection(View.Links);

        [MenuItem("Assets/Constellation/Show Impact", false, 2002)]
        private static void ShowImpactForSelection() => OpenViewOfSelection(View.Impact);

        [MenuItem("Assets/Constellation/Show Path Between", false, 2003)]
        private static void ShowPathForSelection() => OpenPath(Selection.assetGUIDs[0], Selection.assetGUIDs[1]);

        [MenuItem("Assets/Constellation/Show Path Between", true)]
        private static bool ValidateShowPathForSelection() => Selection.assetGUIDs.Length == 2
            && !Selection.assetGUIDs.Any(guid => AssetDatabase.IsValidFolder(AssetDatabase.GUIDToAssetPath(guid)));

        [MenuItem("Assets/Constellation/Show Links", true)]
        [MenuItem("Assets/Constellation/Show Impact", true)]
        private static bool ValidateShowForSelection() => IsAssetSelected();

        public static ConstellationListWindow Open() => Open<ConstellationListWindow>();

        /// <summary>Shows how two elements are linked.</summary>
        internal static void OpenPath(string id, string otherId)
        {
            ConstellationListWindow window = Open();
            window.pathGuid = otherId;
            window.FocusOn(id, scanIfNeeded: true, View.Path);
        }

        protected override void AddToolbarFields(Toolbar toolbar)
        {
            _pathField = new ObjectField
            {
                objectType = typeof(Object),
                allowSceneObjects = false,
                tooltip = Tr("path.other_end.tooltip"),
            };
            _pathField.AddToClassList("cst-toolbar-target");
            _pathField.RegisterValueChangedCallback(evt =>
            {
                string path = AssetDatabase.GetAssetPath(evt.newValue);
                pathGuid = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
                Refresh();
            });
            toolbar.Add(_pathField);
        }

        protected override void AddExports(ToolbarMenu menu) =>
            menu.menu.AppendAction(Tr("export.menu.unused"), _ => ConstellationExport.SaveUnusedCsvWithDialog(), WhenIndexed);

        protected override void UpdateControls(DependencyGraph graph)
        {
            // The second end is asked for once there is a first one.
            _pathField.style.display = view == View.Path && graph != null && graph.TryGetNode(targetGuid, out Node _) ? DisplayStyle.Flex : DisplayStyle.None;
            ShowInField(_pathField, GetPathEnd(graph), pathGuid);
            _deleteBar?.RemoveFromHierarchy(); // the unused view puts it back
            _partBar?.RemoveFromHierarchy(); // same for the diagnostics
        }

        private Node GetPathEnd(DependencyGraph graph) =>
            graph != null && graph.TryGetNode(pathGuid, out Node node) ? node : null;

        protected override void ShowView(DependencyGraph graph, Node target)
        {
            switch (view)
            {
                case View.Unused:
                    BuildUnusedView();
                    break;
                case View.Diagnostics:
                    BuildDiagnosticsView(graph);
                    break;
                case View.Changes:
                    BuildChangesView(graph);
                    break;
                case View.Path:
                    BuildPathView(graph, target, GetPathEnd(graph));
                    break;
                case View.Impact:
                    _content.Add(CreateHeader(target));
                    BuildImpactView(graph, target);
                    break;
                default:
                    _content.Add(CreateHeader(target));
                    if (!target.InScope)
                        AddMessage(Tr("links.outside_scope"));
                    _content.Add(CreateSection(Tr("links.uses"), Tr("links.uses.meaning", target.Name), target, LinkDirection.Dependencies));
                    _content.Add(CreateSection(Tr("links.used_by"), Tr("links.used_by.meaning", target.Name), target, LinkDirection.Dependents));
                    break;
            }
        }

        /// <summary>How two elements are linked: a shortest chain of links from one to the other, in each direction.</summary>
        private void BuildPathView(DependencyGraph graph, Node a, Node b)
        {
            if (b == null)
            {
                AddMessage(string.IsNullOrEmpty(pathGuid)
                    ? Tr("path.pick_other")
                    : Tr("path.other_not_in_index"));
                return;
            }
            // Links start from the types of a script, not from its file.
            Node Endpoint(Node node) => node.IsFileWithTypes ? CodeTypeNodes.GetMainType(graph, node) ?? node : node;
            a = Endpoint(a);
            b = Endpoint(b);
            if (a == b)
            {
                AddMessage(Tr("path.same_element"));
                return;
            }

            bool found = AddPath(graph, a, b);
            found |= AddPath(graph, b, a);
            if (!found)
                AddMessage(Tr("path.none", a.Name, b.Name));
        }

        /// <summary>Adds the chain by which <paramref name="from"/> depends on <paramref name="to"/>. Returns false if there is none.</summary>
        private bool AddPath(DependencyGraph graph, Node from, Node to)
        {
            ImpactedNode first = ImpactAnalysis.FindPath(graph, from.Id, to.Id);
            if (first == null)
                return false;
            Foldout section = new()
            {
                text = first.Distance == 1 ? Tr("path.direct", from.Name, to.Name) : Tr("path.in_links", from.Name, to.Name, first.Distance),
                value = true,
            };
            section.AddToClassList("cst-section");
            section.Add(CreateRow(from, null, LinkDirection.Dependencies, new Ancestry(null, null)));
            int level = 1;
            for (ImpactedNode step = first; step != null; step = step.Next)
            {
                // Each row says how the one above uses it.
                VisualElement row = CreateRow(step.Next?.Node ?? to, step.Edge, LinkDirection.Dependencies, new Ancestry(step.Node.Id, null));
                row.style.marginLeft = 14f * level++;
                section.Add(row);
            }
            _content.Add(section);
            return true;
        }

        /// <summary>Everything that depends on the target, directly or not, by kind, closest first.</summary>
        private void BuildImpactView(DependencyGraph graph, Node target)
        {
            List<ImpactedNode> impacted = ImpactAnalysis.Find(graph, target.Id);
            int direct = impacted.Count(n => n.Distance == 1);
            AddMessage(impacted.Count == 0
                ? Tr("impact.none")
                : Tr("impact.summary", impacted.Count, direct, impacted.Count - direct));
            if (target.IsCodeType && target.FileTypeCount > 1)
                AddMessage(Tr("impact.other_types", target.FileTypeCount, target.Name));

            foreach (IGrouping<NodeKind, ImpactedNode> group in impacted.GroupBy(n => n.Node.Kind).OrderBy(g => g.Key))
            {
                Foldout section = new() { text = $"{TrEnum(group.Key)} ({group.Count()})", value = true };
                section.AddToClassList("cst-section");
                foreach (ImpactedNode item in group.Take(MaxChildrenShown))
                {
                    VisualElement entry = CreateRow(item.Node, item.Edge, LinkDirection.Dependents, new Ancestry(target.Id, null),
                        item.Next?.Node ?? target);
                    if (item.Distance > 1)
                    {
                        // What it depends on, step by step, down to the target.
                        string through = Tr("impact.through", target.Name, string.Join(" › ", item.Through.Select(n => n.Name)));
                        Label way = new(through) { enableRichText = false, tooltip = through };
                        way.AddToClassList("cst-way");
                        entry.Insert(1, way); // right under the name
                    }
                    section.Add(entry);
                }
                if (group.Count() > MaxChildrenShown)
                {
                    Label more = new(Tr("count.more", group.Count() - MaxChildrenShown));
                    more.AddToClassList("cst-more");
                    section.Add(more);
                }
                _content.Add(section);
            }
        }

        /// <summary>What differs between the reference scan and the current index.</summary>
        private void BuildChangesView(DependencyGraph graph)
        {
            System.DateTime? time = ConstellationIndex.ReferenceTime;
            bool upToDate = !ConstellationIndex.IsStale && !ConstellationIndex.CodeLinksPending;
            Button save = new(() =>
            {
                // The previous reference cannot be made again.
                if (time.HasValue && !EditorUtility.DisplayDialog("Constellation",
                        Tr("changes.replace_reference", time), Tr("common.replace"), Tr("common.cancel")))
                    return;
                if (!ConstellationIndex.SaveReference())
                    ShowNotification(new GUIContent(Tr("changes.save_failed")));
                Refresh();
            })
            {
                text = Tr("changes.set_reference"),
                tooltip = Tr("changes.set_reference.tooltip"),
                style = { alignSelf = Align.FlexStart },
            };
            save.SetEnabled(upToDate);
            _content.Add(save);
            if (!upToDate)
                AddMessage(Tr("changes.index_behind"));
            if (!time.HasValue)
            {
                AddMessage(Tr("changes.no_reference"));
                return;
            }

            IndexSnapshot reference = ConstellationIndex.GetReference(out string error);
            if (reference == null)
            {
                AddMessage(Tr("changes.unreadable_reference", time, error));
                return;
            }
            if (reference.Scope != ConstellationIndex.Scope)
            {
                AddMessage(Tr("changes.other_scope"));
                return;
            }

            ScanComparison changes = ScanComparison.Compare(reference.Graph, graph);
            AddMessage(changes.IsEmpty ? Tr("changes.nothing", time)
                : Tr("changes.summary", time, changes.Added.Count, changes.Removed.Count, changes.Moved.Count, changes.AddedLinks.Count, changes.RemovedLinks.Count));

            Label PlainRow(string text)
            {
                Label row = new(text) { enableRichText = false };
                row.AddToClassList("cst-row");
                return row;
            }

            // Each graph names the ends of its own links: the target of a lost link may be gone.
            VisualElement LinkRow(DependencyGraph of, Edge link)
            {
                graph.TryGetNode(link.SourceId, out Node source);
                of.TryGetNode(link.TargetId, out Node target);
                return CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null), target);
            }

            AddProblems(Tr("changes.links_added"), Tr("changes.links_added.why"), changes.AddedLinks,
                link => LinkRow(graph, link));
            AddProblems(Tr("changes.links_removed"), Tr("changes.links_removed.why"), changes.RemovedLinks,
                link => LinkRow(reference.Graph, link));
            AddProblems(Tr("changes.elements_added"), Tr("changes.elements_added.why"), changes.Added,
                node => CreateRow(node, null, LinkDirection.Dependencies, new Ancestry(null, null)));
            AddProblems(Tr("changes.elements_removed"), Tr("changes.elements_removed.why"), changes.Removed,
                node => PlainRow($"{node.Name}  ({node.Path})"));
            AddProblems(Tr("changes.elements_moved"), Tr("changes.elements_moved.why"), changes.Moved,
                move => PlainRow($"{move.before.Path} → {move.after.Path}"));
        }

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
                ScriptAssemblies assemblies = GetScriptAssemblies();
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
                    + (diagnosedPart == ProjectPart.Project ? string.Empty : $" — {diagnosedName}"),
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
                + (diagnosedPart == ProjectPart.Project ? string.Empty : " " + Tr("diagnostics.part.links")));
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
            Foldout criteria = new() { text = Tr("architecture.criteria"), value = true };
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
            _content.Add(section);
        }

        /// <summary>Where the problem is: folder by folder. Measured when unfolded.</summary>
        private void AddParts(DependencyGraph graph, VisualElement section)
        {
            ScriptAssemblies assemblies = GetScriptAssemblies();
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
                return ConstellationRules.GradeParts(graph, assemblies, CheckRules(graph), n => kept.Contains(n) ? partOf(n) : null, maximum,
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
                        VisualElement entry = CreateRow(type.Types[0], null, LinkDirection.Dependents, new Ancestry(null, null));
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
                    entry.Add(CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null), target));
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
                    VisualElement entry = CreateRow(node, null, LinkDirection.Dependents, new Ancestry(null, null));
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
            VisualElement entry = CreateRow(cause.Node, null, LinkDirection.Dependents, new Ancestry(null, null));
            VisualElement row = entry.Q(className: "cst-row");
            if (weight != null)
                row.Add(CreateTag(weight, "cst-tag--weight"));
            Label fact = new(cause.Fact);
            fact.AddToClassList("cst-cause");
            entry.Insert(1, fact);
            return entry;
        }

        private bool IsDiagnosed(Node node, System.Func<Node, string> assemblyOf) =>
            diagnosedPart == ProjectPart.Project
            || (ScanScopes.IsOwn(node.Path) && ArchitectureRules.IsIn(node, diagnosedPart, diagnosedName, assemblyOf));

        private string DiagnosedSubject => diagnosedPart == ProjectPart.Project ? TrEnum(diagnosedPart) : diagnosedName;

        private void Diagnose(ProjectPart part, string name)
        {
            diagnosedPart = part;
            diagnosedName = name;
            _architecture = null;
            _referenceArchitecture = null;
            Refresh();
        }

        /// <summary>Above the list, to stay in view: the whole project, or an assembly, a namespace or a folder picked in a list.</summary>
        private void ShowPartBar(DependencyGraph graph)
        {
            _partBar = new VisualElement();
            _partBar.AddToClassList("cst-part-bar");
            _partBar.Add(new Label(Tr("diagnostics.part")));
            PopupField<ProjectPart> part = new(((ProjectPart[])System.Enum.GetValues(typeof(ProjectPart))).ToList(), diagnosedPart, p => TrEnum(p), p => TrEnum(p))
            {
                tooltip = Tr("diagnostics.part.tooltip"),
            };
            part.RegisterValueChangedCallback(evt => Diagnose(evt.newValue, string.Empty));
            _partBar.Add(part);
            if (diagnosedPart != ProjectPart.Project)
            {
                Button pick = new() { text = (diagnosedName.Length > 0 ? diagnosedName : Tr("diagnostics.part.pick")) + " ▾", enableRichText = false };
                pick.AddToClassList("cst-part-name");
                pick.clicked += () =>
                {
                    (List<string> folders, List<string> assemblies, List<string> namespaces) = ArchitectureRules.GetNames(graph, GetScriptAssemblies().GetAssembly, ownOnly: true);
                    List<string> names = diagnosedPart switch { ProjectPart.Folder => folders, ProjectPart.Assembly => assemblies, _ => namespaces };
                    new NameDropdown(TrEnum(diagnosedPart), new[] { (string.Empty, names) }, name => Diagnose(diagnosedPart, name)).Show(pick.worldBound);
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
            _partBar.Add(new Button(() => ConstellationSettingsWindow.Open(SettingsScope.Lists))
            {
                text = Tr("diagnostics.edit_rules"),
                tooltip = Tr("diagnostics.edit_rules.tooltip"),
            });
            _content.parent.Insert(_content.parent.IndexOf(_content), _partBar);
        }

        /// <summary>One section per sort of problem; the sorts without any are left out.</summary>
        private void BuildDiagnosticsView(DependencyGraph graph)
        {
            _reported.Clear();
            _toLookAt.Clear();
            ShowPartBar(graph);
            if (diagnosedPart != ProjectPart.Project && diagnosedName.Length == 0)
            {
                AddMessage(Tr("diagnostics.part.pick_first"));
                return;
            }
            List<Edge> missing = ProblemAnalysis.FindMissing(graph);
            List<DependencyCycle> cycles = ProblemAnalysis.FindCycles(graph);
            ScriptAssemblies assemblies = GetScriptAssemblies();
            // Only references written in an .asmdef of the project: Assembly-CSharp references the others by itself.
            List<(string from, string to)> references = ProblemAnalysis.FindUnusedReferences(graph, assemblies.GetAssembly,
                assemblies.References.Where(r => ScriptAssemblies.GetDefinitionPath(r.from)?.StartsWith("Assets/", System.StringComparison.Ordinal) == true));
            List<(Node node, int uses, int usedBy)> hubs = ProblemAnalysis.FindHubs(graph, entryPoints: new HashSet<string>(ConstellationRules.GetEntryPoints()));
            RuleReport rules = CheckRules(graph);
            if (ConstellationRules.Error != null)
                AddMessage(ConstellationRules.Error);

            bool whole = diagnosedPart == ProjectPart.Project;
            bool IsIn(Node node) => IsDiagnosed(node, assemblies.GetAssembly);
            bool StartsIn(Edge link) => graph.TryGetNode(link.SourceId, out Node source) && IsIn(source);
            if (!graph.Nodes.Any(IsIn))
            {
                AddMessage(Tr("diagnostics.part.empty", diagnosedName));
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
            references = references.Where(r => diagnosedPart switch
            {
                ProjectPart.Assembly => r.from == diagnosedName,
                ProjectPart.Folder => ScriptAssemblies.GetDefinitionPath(r.from).StartsWith(diagnosedName + "/", System.StringComparison.Ordinal),
                _ => whole, // declared by an assembly, not by a namespace
            }).Where(r => IsReported(IgnoredDiagnostic.UnusedReference(r))).ToList();
            hubs = hubs.Where(h => IsIn(h.node)).Where(h => IsReported(IgnoredDiagnostic.Hub(h.node))).ToList();
            List<KeyValuePair<Edge, ArchitectureRule>> violations = rules.Violations.Where(v => StartsIn(v.Key)).Where(v => IsReported(IgnoredDiagnostic.BrokenRule(graph, v.Value, v.Key))).ToList();
            List<(ArchitectureRule rule, string side)> unmatchedRules = whole ? rules.Unmatched : new();
            if (!whole)
                ignored = ignored.Where(d => found.Contains(d.key)).ToList();
            if (missing.Count + cycles.Count + references.Count + hubs.Count + violations.Count + unmatchedRules.Count == 0)
                AddMessage(ignored.Count == 0 ? Tr("diagnostics.nothing") : Tr("diagnostics.all_ignored"));
            else
                AddMessage(Tr("diagnostics.ignore_hint"));

            foreach (IGrouping<ArchitectureRule, Edge> broken in violations.GroupBy(v => v.Value, v => v.Key))
            {
                AddProblems(Tr("diagnostics.broken_rule", broken.Key), Tr("diagnostics.broken_rule.why"), broken.ToList(), link =>
                {
                    graph.TryGetNode(link.SourceId, out Node source);
                    graph.TryGetNode(link.TargetId, out Node target);
                    return CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null), target);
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
                VisualElement entry = CreateRow(source, link, LinkDirection.Dependents, new Ancestry(null, null), target);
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
                    loop.Add(CreateRow(cycle.Members[0], null, LinkDirection.Dependencies, new Ancestry(null, null)));
                    int level = 1;
                    foreach (Edge link in cycle.Links.Take(MaxChildrenShown))
                    {
                        // Each row says how the one above uses it; the last one is the first again.
                        graph.TryGetNode(link.TargetId, out Node node);
                        VisualElement row = CreateRow(node, link, LinkDirection.Dependencies, new Ancestry(link.SourceId, null));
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
                VisualElement entry = CreateRow(hub.node, null, LinkDirection.Dependents, new Ancestry(null, null));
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
            _content.Add(section);

            static string GetKind(string key) =>
                key.StartsWith(IgnoredDiagnostic.RulePrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.ignored.rule") :
                key.StartsWith(IgnoredDiagnostic.MissingPrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.missing") :
                key.StartsWith(IgnoredDiagnostic.CyclePrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.cycles") :
                key.StartsWith(IgnoredDiagnostic.ReferencePrefix, System.StringComparison.Ordinal) ? Tr("diagnostics.unused_references") : Tr("diagnostics.hubs");
        }

        /// <param name="identify">For problems that can be ignored, with a right click.</param>
        /// <param name="sourceOf">To ignore all those of the same source at once.</param>
        /// <summary>On top of the page: what it holds, in a line each; a click goes there.</summary>
        private void AddOverview()
        {
            if (_toLookAt.Count < 2)
                return;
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
            _content.Insert(0, overview);
        }

        private void ShowSection(Foldout section)
        {
            for (VisualElement parent = section; parent != null && parent != _content; parent = parent.parent)
            {
                if (parent is Foldout foldout)
                    foldout.value = true;
            }
            // Once unfolded and laid out: its title at the top of the view.
            _content.schedule.Execute(() => _content.scrollOffset =
                new Vector2(0f, section.worldBound.y - _content.contentContainer.worldBound.y)).ExecuteLater(50);
        }

        private void AddProblems<T>(string title, string explanation, List<T> problems, System.Func<T, VisualElement> createRow,
            System.Func<T, IgnoredDiagnostic> identify = null, System.Func<T, string> sourceOf = null)
        {
            if (problems.Count == 0)
                return;
            if (identify != null)
                _reported.Add((title, problems.Select(p => identify(p).name).ToList()));
            Foldout section = new() { text = $"{title} ({problems.Count})", value = true };
            section.AddToClassList("cst-section");
            _toLookAt.Add((section.text, explanation, section));
            Label why = new(explanation);
            why.AddToClassList("cst-message");
            section.Add(why);
            foreach (T problem in problems.Take(MaxChildrenShown))
            {
                VisualElement entry = createRow(problem);
                section.Add(entry);
                if (identify == null)
                    continue;
                entry.AddManipulator(new ContextualMenuManipulator(evt => // after the entries of the row, if any
                {
                    DropdownMenuAction.Status status = ConstellationRules.Error != null ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
                    evt.menu.AppendSeparator();
                    evt.menu.AppendAction(Tr("diagnostics.ignore", InMenu(identify(problem).name)), _ => ConstellationRules.Ignore(new[] { identify(problem) }), status);
                    if (sourceOf == null)
                        return;
                    List<T> same = problems.Where(p => sourceOf(p) == sourceOf(problem)).ToList();
                    if (same.Count > 1)
                        evt.menu.AppendAction(Tr("diagnostics.ignore_all", same.Count, InMenu(sourceOf(problem))), _ => ConstellationRules.Ignore(same.Select(identify)), status);
                }));
            }

            static string InMenu(string name) => name.Replace('/', '\u2215'); // a slash opens a submenu
            if (problems.Count > MaxChildrenShown)
            {
                Label more = new(Tr("count.more", problems.Count - MaxChildrenShown));
                more.AddToClassList("cst-more");
                section.Add(more);
            }
            _content.Add(section);
        }

        private void BuildUnusedView()
        {
            IReadOnlyList<UnusedAsset> unused = ConstellationIndex.GetUnusedAssets();
            int orphans = unused.Count(u => u.IsOrphan);
            AddMessage(Tr("unused.summary", orphans, unused.Count - orphans));

            DependencyGraph graph = ConstellationIndex.Graph;
            Dictionary<string, string[]> filesOf = unused.ToDictionary(u => u.Node.Id, u => UsageAnalysis.GetFilesToDelete(graph, u.Node));
            string[] FilesOf(IEnumerable<UnusedAsset> items) => items.SelectMany(u => filesOf[u.Node.Id]).Distinct().ToArray();

            _checkboxes.Clear();
            string[] allFiles = FilesOf(unused);
            _checkedFiles.IntersectWith(allFiles);
            _deleteBar = new VisualElement();
            _deleteBar.AddToClassList("cst-delete-bar");
            _deleteBar.Add(CreateCheckbox(Tr("unused.select_files", allFiles.Length), allFiles));
            _deleteButton = new Button(() => DeleteFiles(_checkedFiles.ToArray()));
            _deleteBar.Add(_deleteButton);
            _content.parent.Insert(_content.parent.IndexOf(_content), _deleteBar); // above the list: stays in view

            foreach (var group in unused.GroupBy(u => (u.IsOrphan, u.Node.Kind)).OrderByDescending(g => g.Key.IsOrphan))
            {
                string reason = group.Key.IsOrphan ? Tr("unused.orphans") : Tr("unused.not_reached");
                Foldout section = new() { text = $"{TrEnum(group.Key.Kind)} — {reason} ({group.Count()})", value = group.Key.IsOrphan };
                section.AddToClassList("cst-section");
                string[] sectionFiles = FilesOf(group);
                if (sectionFiles.Length > 0)
                    section.Add(CreateCheckbox(Tr("unused.select_files", sectionFiles.Length), sectionFiles));
                foreach (UnusedAsset item in group.Take(MaxChildrenShown))
                {
                    VisualElement entry = CreateRow(item.Node, null, LinkDirection.Dependents, new Ancestry(null, null));
                    VisualElement row = entry.Q(className: "cst-row");
                    string[] files = filesOf[item.Node.Id];
                    Toggle checkbox = CreateCheckbox(null, files);
                    if (files.Length == 0)
                    {
                        checkbox.SetEnabled(false);
                        checkbox.tooltip = Tr("unused.cannot_delete");
                    }
                    else
                    {
                        row.RegisterCallback<ContextualMenuPopulateEvent>(evt =>
                        {
                            evt.menu.AppendSeparator();
                            evt.menu.AppendAction(Tr("unused.delete_menu"), _ => DeleteFiles(files));
                        });
                    }
                    row.Insert(0, checkbox);
                    row.AddToClassList("cst-row--checkable");
                    section.Add(entry);
                }
                if (group.Count() > MaxChildrenShown)
                {
                    Label more = new(Tr("count.more", group.Count() - MaxChildrenShown));
                    more.AddToClassList("cst-more");
                    section.Add(more);
                }
                _content.Add(section);
            }
            UpdateCheckboxes();
        }

        /// <summary>
        /// A checkbox standing for files. Types of a same file share it: they can only be deleted together, so their
        /// checkboxes change together.
        /// </summary>
        private Toggle CreateCheckbox(string text, string[] files)
        {
            Toggle checkbox = new() { text = text };
            checkbox.AddToClassList("cst-checkbox");
            checkbox.RegisterValueChangedCallback(evt =>
            {
                evt.StopPropagation();
                if (evt.newValue)
                    _checkedFiles.UnionWith(files);
                else
                    _checkedFiles.ExceptWith(files);
                UpdateCheckboxes();
            });
            checkbox.RegisterCallback<ClickEvent>(evt => evt.StopPropagation()); // the row pings its element
            _checkboxes.Add((checkbox, files));
            return checkbox;
        }

        private void UpdateCheckboxes()
        {
            foreach ((Toggle toggle, string[] files) in _checkboxes)
            {
                int count = files.Count(_checkedFiles.Contains);
                toggle.showMixedValue = count > 0 && count < files.Length;
                toggle.SetValueWithoutNotify(count > 0 && count == files.Length);
            }
            _deleteButton.text = _checkedFiles.Count > 0 ? Tr("unused.delete_files", CountFiles(_checkedFiles.Count)) : Tr("unused.delete_menu");
            _deleteButton.SetEnabled(_checkedFiles.Count > 0);
        }

        private static string CountFiles(int count) => count == 1 ? Tr("count.file") : Tr("count.files", count);

        /// <summary>Moves files to the system trash, after a confirmation. The only place where the tool removes assets.</summary>
        private void DeleteFiles(string[] files)
        {
            if (ConstellationIndex.IsStale || ConstellationIndex.CodeLinksPending)
            {
                EditorUtility.DisplayDialog(Tr("unused.delete.title"),
                    Tr("unused.delete.index_behind"), Tr("common.ok"));
                return;
            }

            int stillUsed = UsageAnalysis.CountStillUsed(ConstellationIndex.Graph, new HashSet<string>(files));
            string warning = stillUsed > 0 ? "\n\n" + Tr("unused.delete.still_used", stillUsed) : string.Empty;
            if (!EditorUtility.DisplayDialog(Tr("unused.delete.title"),
                    Tr("unused.delete.confirm", CountFiles(files.Length)) + warning + "\n\n" + Tr("unused.delete.destination"), Tr("common.delete"), Tr("common.cancel")))
                return;

            List<string> failed = new();
            if (!AssetDatabase.MoveAssetsToTrash(files, failed))
                EditorUtility.DisplayDialog(Tr("unused.delete.title"), Tr("unused.delete.failed", CountFiles(failed.Count)), Tr("common.ok"));
            foreach (string path in failed)
                Debug.LogWarning($"[Constellation] Could not delete {path}");
            _checkedFiles.ExceptWith(files);
            Refresh();
        }

        private VisualElement CreateHeader(Node node)
        {
            VisualElement header = new();
            header.AddToClassList("cst-header");

            Image icon = new() { image = AssetDatabase.GetCachedIcon(node.Path) };
            icon.AddToClassList("cst-header-icon");
            header.Add(icon);

            VisualElement texts = new();
            texts.AddToClassList("cst-header-texts");
            Label name = new(node.Name);
            name.AddToClassList("cst-header-name");
            texts.Add(name);
            Label details = new($"{DescribeKind(node)} · {node.Path}") { enableRichText = false };
            details.AddToClassList("cst-dim");
            texts.Add(details);
            if (node.Summary != null && ConstellationSettings.ShowLinkSummaries)
            {
                // The documentation of a code type, in full, under its kind and path.
                texts.Add(NodeCardView.CreateSummary(node.Summary, "cst-summary--header"));
            }
            header.Add(texts);

            header.RegisterCallback<ClickEvent>(_ => Ping(node));
            return header;
        }

        /// <summary>"class (MonoBehaviour)", "abstract class", "Prefab (GameObject)"…</summary>
        private static string DescribeKind(Node node)
        {
            if (node.IsCodeType)
            {
                string unityBase = node.TypeName != null && node.TypeName != "MonoScript" ? $" ({node.TypeName})" : string.Empty;
                return CodeTypeNodes.Describe(node) + unityBase;
            }
            string type = node.ClassName ?? node.TypeName;
            return $"{TrEnum(node.Kind)}{(type != null ? $" ({type})" : string.Empty)}";
        }

        private VisualElement CreateSection(string title, string meaning, Node root, LinkDirection direction)
        {
            Foldout section = new() { text = $"{title} ({ConstellationIndex.Graph.GetEdges(root.Id, direction).Count})  —  {meaning}", value = true };
            section.AddToClassList("cst-section");
            section.AddToClassList("cst-section--directed");
            section.style.borderLeftColor = GetDirectionColor(direction);
            Ancestry chain = new(root.Id, null);
            if (!AddChildren(section.contentContainer, root.Id, direction, chain))
            {
                Label none = new(Tr("common.none"));
                none.AddToClassList("cst-dim");
                none.AddToClassList("cst-more");
                section.Add(none);
            }
            return section;
        }

        /// <summary>Adds one row per neighbor of <paramref name="id"/>. Returns false if there is none.</summary>
        private bool AddChildren(VisualElement container, string id, LinkDirection direction, Ancestry chain)
        {
            List<(Node node, Edge edge)> neighbors = GetNeighbors(id, direction);
            foreach ((Node node, Edge edge) in neighbors.Take(MaxChildrenShown))
                container.Add(CreateRow(node, edge, direction, chain));

            if (neighbors.Count > MaxChildrenShown)
            {
                Label more = new(Tr("count.more", neighbors.Count - MaxChildrenShown));
                more.AddToClassList("cst-more");
                container.Add(more);
            }
            return neighbors.Count > 0;
        }

        /// <param name="edge">The edge linking this row to its parent row (in either direction).</param>
        /// <param name="farEnd">
        /// What <paramref name="node"/> uses through <paramref name="edge"/>: the row then reads "node → uses → farEnd".
        /// Null when the element at the other end is above the row: it then reads "→ uses node" or "← is used by node".
        /// </param>
        private VisualElement CreateRow(Node node, Edge edge, LinkDirection direction, Ancestry chain, Node farEnd = null)
        {
            VisualElement entry = new();
            VisualElement row = new();
            row.AddToClassList("cst-row");
            row.tooltip = (node.ClassName != null ? $"{node.Path}\n{node.ClassName}" : node.Path)
                + (node.Summary != null ? "\n\n" + node.Summary : string.Empty);
            entry.Add(row);

            bool isCycle = chain.Contains(node.Id);
            int childCount = isCycle ? 0 : ConstellationIndex.Graph.GetEdges(node.Id, direction).Count;
            bool expandable = childCount > 0;

            VisualElement arrow = new();
            arrow.AddToClassList("cst-arrow");
            if (expandable)
            {
                arrow.generateVisualContent += DrawArrow;
                arrow.AddToClassList("cst-arrow--expandable");
                arrow.tooltip = direction == LinkDirection.Dependencies
                    ? Tr("links.toggle_uses", node.Name, childCount)
                    : Tr("links.toggle_used_by", node.Name, childCount);
            }
            row.Add(arrow);

            if (edge != null && farEnd == null)
                row.Add(CreateLink(edge, direction, node, null));

            Image icon = new() { image = AssetDatabase.GetCachedIcon(node.Path) };
            icon.AddToClassList("cst-icon");
            row.Add(icon);

            Label name = new(node.Name) { enableRichText = false };
            name.AddToClassList("cst-name");
            row.Add(name);
            AddEntryPointTag(row, node);

            Label kind = new(node.IsCodeType ? CodeTypeNodes.Describe(node) : TrEnum(node.Kind));
            kind.AddToClassList("cst-kind");
            if (farEnd == null)
                row.Add(kind); // otherwise the room goes to the other name

            if (edge != null && farEnd != null)
            {
                row.Add(CreateLink(edge, LinkDirection.Dependencies, node, farEnd));
                Image farIcon = new() { image = AssetDatabase.GetCachedIcon(farEnd.Path) };
                farIcon.AddToClassList("cst-icon");
                row.Add(farIcon);
                Label farName = new(farEnd.Name) { enableRichText = false, tooltip = farEnd.Path };
                farName.AddToClassList("cst-name");
                farName.RegisterCallback<ClickEvent>(evt =>
                {
                    if (evt.clickCount != 1)
                        return;
                    evt.StopPropagation(); // the row pings its first element
                    Ping(farEnd);
                });
                row.Add(farName);
                AddEntryPointTag(row, farEnd);
            }

            if (node.Kind == NodeKind.Missing)
                row.Add(CreateTag(node.Id.StartsWith("unresolved:", System.StringComparison.Ordinal) ? Tr("tag.unresolved") : Tr("tag.missing"), "cst-tag--missing"));
            if (edge != null && ConstellationSettings.ShowLinkTags && edge.Details.Any(d => d.IsOverride))
                row.Add(CreateTag(Tr("detail.override"), null));
            if (expandable && ConstellationSettings.ShowLinkCounts)
                row.Add(CreateTag(childCount.ToString(), null));
            if (isCycle)
                row.Add(CreateTag(Tr("tag.cycle"), "cst-tag--cycle"));
            if (!node.InScope && node.Kind != NodeKind.Missing)
                row.Add(CreateTag(Tr("tag.out_of_scope"), null));

            if (node.Summary != null && ConstellationSettings.ShowLinkSummaries)
            {
                // One line under the name; the whole text is in the row's tooltip.
                entry.Add(NodeCardView.CreateSummary(node.Summary, "cst-summary--row"));
            }
            if (ConstellationSettings.ShowLinkDetails && edge != null && edge.Details.Count > 0)
                entry.Add(CreateDetails(edge));

            if (expandable)
            {
                VisualElement children = new();
                children.AddToClassList("cst-children");
                children.style.display = DisplayStyle.None;
                entry.Add(children);

                bool populated = false;
                arrow.RegisterCallback<ClickEvent>(evt =>
                {
                    evt.StopPropagation();
                    if (!populated)
                    {
                        AddChildren(children, node.Id, direction, new Ancestry(node.Id, chain));
                        populated = true;
                    }
                    bool open = children.style.display == DisplayStyle.None;
                    children.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;
                    arrow.EnableInClassList("cst-arrow--open", open); // turns down
                });
            }

            row.RegisterCallback<ClickEvent>(evt =>
            {
                if (evt.clickCount == 2)
                    FocusOn(node.Id, scanIfNeeded: false);
                else
                    Ping(node);
            });

            row.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                AppendViews(evt.menu, node, Tr("menu.show_asset_links"), Tr("menu.show_in_constellation"));
                evt.menu.AppendSeparator();
                evt.menu.AppendAction(Tr("menu.select_in_project"), _ =>
                {
                    Object asset = AssetDatabase.LoadMainAssetAtPath(node.Path);
                    if (asset != null)
                        Selection.activeObject = asset;
                });
                evt.menu.AppendAction(Tr("menu.copy_path"), _ => EditorGUIUtility.systemCopyBuffer = node.Path);
                evt.menu.AppendAction(Tr("menu.copy_guid"), _ => EditorGUIUtility.systemCopyBuffer = node.Id);
                if (edge != null && edge.Details.Count > 0)
                {
                    evt.menu.AppendAction(Tr("menu.copy_details"), _ =>
                        EditorGUIUtility.systemCopyBuffer = string.Join("\n", edge.Details.Select(d => d.Describe(Tr))));
                }
                evt.menu.AppendSeparator();
                AppendEntryPoint(evt.menu, node);
            }));

            return entry;
        }

        /// <summary>Triangle pointing right, in the text color; the style sheet turns it down when the row is open.</summary>
        private static void DrawArrow(MeshGenerationContext context)
        {
            Vector2 center = context.visualElement.contentRect.center;
            Painter2D painter = context.painter2D;
            painter.fillColor = context.visualElement.resolvedStyle.color;
            painter.BeginPath();
            painter.MoveTo(center + new Vector2(-3f, -5f));
            painter.LineTo(center + new Vector2(4f, 0f));
            painter.LineTo(center + new Vector2(-3f, 5f));
            painter.ClosePath();
            painter.Fill();
        }

        /// <summary>Blue: what an element uses. Orange: what uses it. Always with an arrow and words, never alone.</summary>
        private static Color GetDirectionColor(LinkDirection direction)
        {
            bool uses = direction == LinkDirection.Dependencies;
            if (EditorGUIUtility.isProSkin)
                return uses ? new Color32(110, 180, 255, 255) : new Color32(255, 175, 95, 255);
            return uses ? new Color32(20, 90, 180, 255) : new Color32(165, 80, 0, 255);
        }

        /// <summary>
        /// How two elements are linked, in words: an arrow (→ uses, ← used by), then a phrase for the kind of link.
        /// Its tooltip is the whole sentence, always from the user to the used one.
        /// </summary>
        /// <param name="farEnd">Null: the row only names one end, so the arrow starts it. Else the arrow points to that end.</param>
        private static VisualElement CreateLink(Edge edge, LinkDirection direction, Node node, Node farEnd)
        {
            Node End(string id) => node.Id == id ? node : farEnd?.Id == id ? farEnd
                : ConstellationIndex.Graph.TryGetNode(id, out Node found) ? found : null;
            Node source = End(edge.SourceId), target = End(edge.TargetId);
            bool implements = target?.CodeType == CodeTypeKind.Interface && source?.CodeType != CodeTypeKind.Interface;
            List<EdgeKind> kinds = ConstellationPalette.Split(edge.Kinds).ToList();

            VisualElement link = new()
            {
                tooltip = string.Join("\n", kinds.Select(k =>
                    $"{source?.Name ?? edge.SourceId} {LinkPhrases.Get(k, LinkDirection.Dependencies, implements)} {target?.Name ?? edge.TargetId}")),
            };
            link.AddToClassList("cst-link");
            link.EnableInClassList("cst-link--start", farEnd == null && ConstellationSettings.ShowLinkTags); // names line up after it
            Label arrow = new(direction == LinkDirection.Dependencies ? "→" : "←");
            arrow.AddToClassList("cst-link-arrow");
            arrow.style.color = GetDirectionColor(direction);
            link.Add(arrow);
            if (ConstellationSettings.ShowLinkTags && kinds.Count > 0)
            {
                // The most specific kind; the others are in the tooltip, to leave room for the names.
                link.Add(CreateLinkTag(LinkPhrases.Get(kinds[0], direction, implements), kinds[0]));
                if (kinds.Count > 1)
                    link.Add(CreateTag($"+{kinds.Count - 1}", null));
            }
            return link;
        }

        /// <summary>A tag in the color of its link kind, as the link is drawn in the constellation.</summary>
        private static VisualElement CreateLinkTag(string text, EdgeKind kind)
        {
            // Icon of the link kind, then its name; colored like the kind in the constellation.
            VisualElement tag = new();
            tag.AddToClassList("cst-tag");
            tag.AddToClassList("cst-tag--link");
            tag.Add(new LinkKindIcon(kind, 11f));
            Label name = new(text);
            name.AddToClassList("cst-tag__text");
            tag.Add(name);
            Color color = ConstellationPalette.GetKindColor(kind);
            tag.style.backgroundColor = new Color(color.r, color.g, color.b, 0.22f);
            tag.style.borderTopColor = tag.style.borderBottomColor = tag.style.borderLeftColor = tag.style.borderRightColor =
                new Color(color.r, color.g, color.b, 0.7f);
            name.style.color = EditorGUIUtility.isProSkin ? Color.Lerp(color, Color.white, 0.6f) : Color.Lerp(color, Color.black, 0.65f);
            return tag;
        }

        /// <summary>Lists where, inside the source asset, the link comes from.</summary>
        private static VisualElement CreateDetails(Edge edge)
        {
            VisualElement container = new();
            container.AddToClassList("cst-details");
            foreach (LinkDetail detail in edge.Details)
            {
                Label line = new("↳ " + detail.Describe(Tr));
                line.AddToClassList("cst-detail");
                if (detail.IsOverride)
                    line.AddToClassList("cst-detail--override");
                container.Add(line);
            }
            if (edge.DroppedDetails > 0)
            {
                Label more = new(Tr("count.more", edge.DroppedDetails));
                more.AddToClassList("cst-detail");
                container.Add(more);
            }
            return container;
        }

        private static void AddEntryPointTag(VisualElement row, Node node)
        {
            if (!node.IsCodeType || !ConstellationRules.GetEntryPoints().Contains(node.Id))
                return;
            Label tag = CreateTag(Tr("tag.entry_point"), "cst-tag--entry-point");
            tag.tooltip = Tr("tag.entry_point.tooltip");
            row.Add(tag);
        }

        private static Label CreateTag(string text, string extraClass)
        {
            Label tag = new(text);
            tag.AddToClassList("cst-tag");
            if (extraClass != null)
                tag.AddToClassList(extraClass);
            return tag;
        }

        private static List<(Node node, Edge edge)> GetNeighbors(string id, LinkDirection direction)
        {
            DependencyGraph graph = ConstellationIndex.Graph;
            List<(Node, Edge)> result = new List<(Node, Edge)>();
            foreach (Edge edge in graph.GetEdges(id, direction))
            {
                if (graph.TryGetNode(edge.OtherEnd(direction), out Node node))
                    result.Add((node, edge));
            }
            result.Sort((a, b) =>
            {
                // Which file declares a type says the least: last.
                int byDeclaration = (a.Item2.Kinds == EdgeKind.DeclaredIn).CompareTo(b.Item2.Kinds == EdgeKind.DeclaredIn);
                if (byDeclaration != 0)
                    return byDeclaration;
                int byKind = a.Item1.Kind.CompareTo(b.Item1.Kind);
                return byKind != 0 ? byKind : string.CompareOrdinal(a.Item1.Path, b.Item1.Path);
            });
            return result;
        }

        /// <summary>Path from the tree root to the current row, used to detect cycles.</summary>
        private sealed class Ancestry
        {
            private readonly string _id;
            private readonly Ancestry _parent;

            public Ancestry(string id, Ancestry parent)
            {
                _id = id;
                _parent = parent;
            }

            public bool Contains(string candidate)
            {
                for (Ancestry current = this; current != null; current = current._parent)
                {
                    if (current._id == candidate)
                        return true;
                }
                return false;
            }
        }
    }
}
