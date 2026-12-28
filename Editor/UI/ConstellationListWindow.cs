using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.Export;
using Constellation.Editor.Index;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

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

        private ObjectField _pathField;

        /// <summary>Unused view: checked files, the checkboxes with the files each stands for, and the bar above the list.</summary>
        private readonly HashSet<string> _checkedFiles = new();
        private readonly List<(Toggle toggle, string[] files)> _checkboxes = new();
        private VisualElement _deleteBar;
        private Button _deleteButton;

        protected override bool ShowsMaps => false;

        protected override string Title => "Constellation Lists";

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
                tooltip = "The other end of the path (the order of the two does not matter).",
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
            menu.menu.AppendAction("Unused assets (.csv)…", _ => ConstellationExport.SaveUnusedCsvWithDialog(), WhenIndexed);

        protected override void UpdateControls(DependencyGraph graph)
        {
            _pathField.style.display = view == View.Path ? DisplayStyle.Flex : DisplayStyle.None;
            ShowInField(_pathField, GetPathEnd(graph), pathGuid);
            _deleteBar?.RemoveFromHierarchy(); // the unused view puts it back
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
                        AddMessage("This asset is outside the scanned scope: its own dependencies were not collected.");
                    _content.Add(CreateSection("Uses", $"what {target.Name} needs", target, LinkDirection.Dependencies));
                    _content.Add(CreateSection("Used by", $"what needs {target.Name}", target, LinkDirection.Dependents));
                    break;
            }
        }

        /// <summary>How two elements are linked: a shortest chain of links from one to the other, in each direction.</summary>
        private void BuildPathView(DependencyGraph graph, Node a, Node b)
        {
            if (b == null)
            {
                AddMessage(string.IsNullOrEmpty(pathGuid)
                    ? "Pick the other element in the second field, or right-click an element > Show path with…"
                    : "The second asset is not in the index: it is outside the scanned scope or was created after the last scan.");
                return;
            }
            // Links start from the types of a script, not from its file.
            Node Endpoint(Node node) => node.IsFileWithTypes ? CodeTypeNodes.GetMainType(graph, node) ?? node : node;
            a = Endpoint(a);
            b = Endpoint(b);
            if (a == b)
            {
                AddMessage("Both fields hold the same element: pick two different ones.");
                return;
            }

            bool found = AddPath(graph, a, b);
            found |= AddPath(graph, b, a);
            if (!found)
                AddMessage($"No chain of links joins {a.Name} and {b.Name}, in either direction. Uses the scan cannot see "
                    + "(names built in code, reflection…) are not followed.");
        }

        /// <summary>Adds the chain by which <paramref name="from"/> depends on <paramref name="to"/>. Returns false if there is none.</summary>
        private bool AddPath(DependencyGraph graph, Node from, Node to)
        {
            ImpactedNode first = ImpactAnalysis.FindPath(graph, from.Id, to.Id);
            if (first == null)
                return false;
            Foldout section = new()
            {
                text = $"{from.Name} uses {to.Name} " + (first.Distance == 1 ? "directly" : $"in {first.Distance} links"),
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
                ? "No link found from anything else to this element. Uses the scan cannot see (names built in code, reflection…) are not listed."
                : $"{impacted.Count} elements may be affected if you change or delete it: {direct} directly, "
                  + $"{impacted.Count - direct} through others. Uses the scan cannot see (names built in code, reflection…) are not listed.");
            if (target.IsCodeType && target.FileTypeCount > 1)
                AddMessage($"Its file declares {target.FileTypeCount} types; only the impact of {target.Name} is listed.");

            foreach (IGrouping<NodeKind, ImpactedNode> group in impacted.GroupBy(n => n.Node.Kind).OrderBy(g => g.Key))
            {
                Foldout section = new() { text = $"{group.Key} ({group.Count()})", value = true };
                section.AddToClassList("cst-section");
                foreach (ImpactedNode item in group.Take(MaxChildrenShown))
                {
                    VisualElement entry = CreateRow(item.Node, item.Edge, LinkDirection.Dependents, new Ancestry(target.Id, null),
                        item.Next?.Node ?? target);
                    if (item.Distance > 1)
                    {
                        // What it depends on, step by step, down to the target.
                        string through = $"reaches {target.Name} through " + string.Join(" › ", item.Through.Select(n => n.Name));
                        Label way = new(through) { enableRichText = false, tooltip = through };
                        way.AddToClassList("cst-summary");
                        way.AddToClassList("cst-summary--row");
                        entry.Insert(1, way); // right under the name
                    }
                    section.Add(entry);
                }
                if (group.Count() > MaxChildrenShown)
                {
                    Label more = new($"… {group.Count() - MaxChildrenShown} more");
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
                        $"Replace the reference of {time:g} with the project as it is now?", "Replace", "Cancel"))
                    return;
                if (!ConstellationIndex.SaveReference())
                    ShowNotification(new GUIContent("The reference could not be saved (see the console)"));
                Refresh();
            })
            {
                text = "Set current state as reference",
                tooltip = "Later scans are compared with it. Kept in Library/Constellation, on this computer only.",
                style = { alignSelf = Align.FlexStart },
            };
            save.SetEnabled(upToDate);
            _content.Add(save);
            if (!upToDate)
                AddMessage("The index is behind the project: update or rescan it first. What follows may be incomplete.");
            if (!time.HasValue)
            {
                AddMessage("No reference yet. Save one now, change the project (or switch branch) and rescan: this view then lists the elements and links added or removed.");
                return;
            }

            IndexSnapshot reference = ConstellationIndex.GetReference(out string error);
            if (reference == null)
            {
                AddMessage($"The reference of {time:g} could not be read, save a new one: {error}");
                return;
            }
            if (reference.Scope != ConstellationIndex.Scope)
            {
                AddMessage("The reference was scanned with another scope (packages, Plugins folders): rescan with the same one, or save a new reference.");
                return;
            }

            ScanComparison changes = ScanComparison.Compare(reference.Graph, graph);
            AddMessage(changes.IsEmpty ? $"No element or link changed since the reference of {time:g}."
                : $"Since the reference of {time:g}: {changes.Added.Count} elements added, {changes.Removed.Count} removed, {changes.Moved.Count} moved; "
                  + $"{changes.AddedLinks.Count} links added, {changes.RemovedLinks.Count} removed.");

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

            AddProblems("Links added", "Elements that were already there and now use something more.", changes.AddedLinks,
                link => LinkRow(graph, link));
            AddProblems("Links removed", "These uses no longer exist; both elements are listed as they were.", changes.RemovedLinks,
                link => LinkRow(reference.Graph, link));
            AddProblems("Elements added", "Unfold one to see what it uses.", changes.Added,
                node => CreateRow(node, null, LinkDirection.Dependencies, new Ancestry(null, null)));
            AddProblems("Elements removed", "A renamed class counts as one removed and one added.", changes.Removed,
                node => PlainRow($"{node.Name}  ({node.Path})"));
            AddProblems("Elements moved or renamed", "Same element, other path.", changes.Moved,
                move => PlainRow($"{move.before.Path} → {move.after.Path}"));
        }

        // The grade is measured again only when the index or the rules change.
        private ArchitectureReport _architecture;
        private int _architectureRevision = -1;
        private RuleReport _architectureRules;

        private ArchitectureReport GetArchitecture(DependencyGraph graph, ScriptAssemblies assemblies, RuleReport rules)
        {
            if (_architecture == null || _architectureRevision != ConstellationIndex.Revision || _architectureRules != rules)
            {
                // The code of the game: no package, plugin, test or editor code.
                _architecture = ArchitectureScore.Compute(graph,
                    node => node.InScope && node.Path.StartsWith("Assets/", System.StringComparison.Ordinal)
                            && !node.Path.Contains("/Plugins/") && !node.Path.Contains("/Tests/") && assemblies.IsRuntime(node) == true,
                    ConstellationRules.Get().Any(r => r.IsComplete) ? rules.Violations.Keys : null);
                _architectureRevision = ConstellationIndex.Revision;
                _architectureRules = rules;
            }
            return _architecture;
        }

        private void AddArchitecture(ArchitectureReport report)
        {
            if (report.TypeCount == 0)
                return;
            Foldout section = new()
            {
                text = report.Score.HasValue ? $"Architecture: {report.Grade} ({report.Score}/100)" : "Architecture: not graded",
                value = true,
            };
            section.AddToClassList("cst-section");
            section.AddToClassList("cst-architecture");
            Label why = new((report.Score.HasValue ? string.Empty
                    : $"Under {ArchitectureScore.MinimumTypes} types, a grade would mean little: only the criteria are measured. ")
                + $"How the {report.TypeCount} types of the game code depend on each other (no plugin, test or editor code). "
                + "Best used to follow one project over time.");
            why.AddToClassList("cst-message");
            section.Add(why);

            if (report.Priorities.Count > 0)
            {
                Foldout first = new() { text = "Look at these first", value = true };
                first.tooltip = "Measured by grading the project again without the links of each suspect. In this order: each one is the worst left once those above are untangled. The points are the most it could bring.";
                foreach (ArchitectureCause cause in report.Priorities)
                    first.Add(CreateCause(cause, cause.Gain > 0 ? $"up to +{cause.Gain} points" : null));
                section.Add(first);
            }
            foreach (CriterionScore criterion in report.Criteria)
            {
                Foldout details = new()
                {
                    text = $"{GetLabel(criterion.Criterion)}: {(criterion.Score.HasValue ? $"{criterion.Score}/100" : "–")} — {criterion.Fact}",
                    value = false,
                };
                foreach (ArchitectureCause cause in criterion.Causes)
                    details.Add(CreateCause(cause, $"{100 * cause.Part:0}% of it"));
                if (criterion.Causes.Count == 0)
                {
                    Label none = new("No element stands out.");
                    none.AddToClassList("cst-more");
                    details.Add(none);
                }
                section.Add(details);
            }
            _content.Add(section);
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

        private static string GetLabel(ArchitectureCriterion criterion) => criterion switch
        {
            ArchitectureCriterion.GlobalAccess => "Global access",
            ArchitectureCriterion.Rules => "Architecture rules",
            _ => criterion.ToString(),
        };

        /// <summary>One section per sort of problem; the sorts without any are left out.</summary>
        private void BuildDiagnosticsView(DependencyGraph graph)
        {
            List<Edge> missing = ProblemAnalysis.FindMissing(graph);
            List<DependencyCycle> cycles = ProblemAnalysis.FindCycles(graph);
            ScriptAssemblies assemblies = GetScriptAssemblies();
            // Only references written in an .asmdef of the project: Assembly-CSharp references the others by itself.
            List<(string from, string to)> references = ProblemAnalysis.FindUnusedReferences(graph, assemblies.GetAssembly,
                assemblies.References.Where(r => ScriptAssemblies.GetDefinitionPath(r.from)?.StartsWith("Assets/", System.StringComparison.Ordinal) == true));
            List<(Node node, int uses, int usedBy)> hubs = ProblemAnalysis.FindHubs(graph);
            RuleReport rules = CheckRules(graph);
            _content.Add(new Button(() => ConstellationSettingsWindow.Open(SettingsScope.Lists))
            {
                text = "Edit rules",
                tooltip = "Architecture rules of the project, in the settings: what must not depend on what",
                style = { alignSelf = Align.FlexStart },
            });
            if (ConstellationRules.Error != null)
                AddMessage(ConstellationRules.Error);
            AddArchitecture(GetArchitecture(graph, assemblies, rules));
            if (missing.Count + cycles.Count + references.Count + hubs.Count + rules.Violations.Count + rules.Unmatched.Count == 0)
            {
                AddMessage("Nothing to report: no broken architecture rule, missing reference, circular dependency, unused assembly reference or highly connected type.");
                return;
            }

            foreach (IGrouping<ArchitectureRule, Edge> broken in rules.Violations.GroupBy(v => v.Value, v => v.Key))
            {
                AddProblems($"Broken rule: {broken.Key}", "Links that the architecture rules of the project forbid (see the settings).", broken.ToList(), link =>
                {
                    graph.TryGetNode(link.SourceId, out Node source);
                    graph.TryGetNode(link.TargetId, out Node target);
                    return CreateRow(source, link, LinkDirection.Dependencies, new Ancestry(null, null), target);
                });
            }

            AddProblems("Rules that check nothing", "One side matches no folder, assembly or namespace of the index: a typo, or something renamed.",
                rules.Unmatched, unmatched =>
                {
                    Label row = new($"{unmatched.rule}: \"{unmatched.side}\" not found") { enableRichText = false };
                    row.AddToClassList("cst-row");
                    return row;
                });

            AddProblems("Missing references", "The asset no longer exists, or a name in code matches nothing.", missing, link =>
            {
                graph.TryGetNode(link.SourceId, out Node source);
                graph.TryGetNode(link.TargetId, out Node target);
                VisualElement entry = CreateRow(source, link, LinkDirection.Dependents, new Ancestry(null, null), target);
                bool unresolved = link.TargetId.StartsWith("unresolved:", System.StringComparison.Ordinal);
                Label tag = CreateTag(unresolved ? "unresolved" : "missing", "cst-tag--missing");
                tag.tooltip = target.Path;
                entry.Q(className: "cst-row").Add(tag);
                return entry;
            });

            AddProblems("Circular dependencies", "Elements that depend on each other: none can be changed, moved or tested alone.", cycles, cycle =>
            {
                Foldout loop = new() { text = $"{cycle.Members.Count} elements: {string.Join(", ", cycle.Members.Take(4).Select(n => n.Name))}"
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
                        Label more = new($"A shortest loop; {others} more elements are tied to it by other loops.");
                        more.AddToClassList("cst-more");
                        loop.Add(more);
                    }
                });
                return loop;
            });

            AddProblems("Unused assembly references", "Declared in an .asmdef, but the scan sees no link that needs them. "
                + "It does not see everything (reflection, types reached through another assembly…): check that the code compiles after removing one.", references, reference =>
            {
                VisualElement row = new() { tooltip = "Click to ping the assembly definition" };
                row.AddToClassList("cst-row");
                Label name = new($"{reference.from} → {reference.to}");
                name.AddToClassList("cst-name");
                row.Add(name);
                row.RegisterCallback<ClickEvent>(_ => EditorGUIUtility.PingObject(
                    AssetDatabase.LoadMainAssetAtPath(ScriptAssemblies.GetDefinitionPath(reference.from))));
                return row;
            });

            AddProblems("Highly connected types", $"At least {ProblemAnalysis.HubLinks} links with other code: a change there spreads far. Not always a fault.", hubs, hub =>
            {
                VisualElement entry = CreateRow(hub.node, null, LinkDirection.Dependents, new Ancestry(null, null));
                entry.Q(className: "cst-row").Add(CreateTag($"uses {hub.uses} · used by {hub.usedBy}", null));
                return entry;
            });
        }

        private void AddProblems<T>(string title, string explanation, List<T> problems, System.Func<T, VisualElement> createRow)
        {
            if (problems.Count == 0)
                return;
            Foldout section = new() { text = $"{title} ({problems.Count})", value = true };
            section.AddToClassList("cst-section");
            Label why = new(explanation);
            why.AddToClassList("cst-message");
            section.Add(why);
            foreach (T problem in problems.Take(MaxChildrenShown))
                section.Add(createRow(problem));
            if (problems.Count > MaxChildrenShown)
            {
                Label more = new($"… {problems.Count - MaxChildrenShown} more");
                more.AddToClassList("cst-more");
                section.Add(more);
            }
            _content.Add(section);
        }

        private void BuildUnusedView()
        {
            IReadOnlyList<UnusedAsset> unused = ConstellationIndex.GetUnusedAssets();
            int orphans = unused.Count(u => u.IsOrphan);
            AddMessage($"{orphans} elements are used by nothing. {unused.Count - orphans} others are used, but only by elements that "
                + "the project roots do not reach (a scene that is not in the build, for example). Roots: project settings and "
                + "scenes in build, Resources, Addressables, Editor/Tests folders, plugins and assembly definitions. "
                + "Names built at runtime and reflection are not seen: check before deleting.");

            DependencyGraph graph = ConstellationIndex.Graph;
            Dictionary<string, string[]> filesOf = unused.ToDictionary(u => u.Node.Id, u => UsageAnalysis.GetFilesToDelete(graph, u.Node));
            string[] FilesOf(IEnumerable<UnusedAsset> items) => items.SelectMany(u => filesOf[u.Node.Id]).Distinct().ToArray();

            _checkboxes.Clear();
            string[] allFiles = FilesOf(unused);
            _checkedFiles.IntersectWith(allFiles);
            _deleteBar = new VisualElement();
            _deleteBar.AddToClassList("cst-delete-bar");
            _deleteBar.Add(CreateCheckbox($"Select all ({allFiles.Length} files)", allFiles));
            _deleteButton = new Button(() => DeleteFiles(_checkedFiles.ToArray()));
            _deleteBar.Add(_deleteButton);
            _content.parent.Insert(_content.parent.IndexOf(_content), _deleteBar); // above the list: stays in view

            foreach (var group in unused.GroupBy(u => (u.IsOrphan, u.Node.Kind)).OrderByDescending(g => g.Key.IsOrphan))
            {
                string reason = group.Key.IsOrphan ? "used by nothing" : "used, but not reached from the build";
                Foldout section = new() { text = $"{group.Key.Kind} — {reason} ({group.Count()})", value = group.Key.IsOrphan };
                section.AddToClassList("cst-section");
                string[] sectionFiles = FilesOf(group);
                if (sectionFiles.Length > 0)
                    section.Add(CreateCheckbox($"Select all ({sectionFiles.Length} files)", sectionFiles));
                foreach (UnusedAsset item in group.Take(MaxChildrenShown))
                {
                    VisualElement entry = CreateRow(item.Node, null, LinkDirection.Dependents, new Ancestry(null, null));
                    VisualElement row = entry.Q(className: "cst-row");
                    string[] files = filesOf[item.Node.Id];
                    Toggle checkbox = CreateCheckbox(null, files);
                    if (files.Length == 0)
                    {
                        checkbox.SetEnabled(false);
                        checkbox.tooltip = "Cannot be deleted from here: outside Assets, or a script in which no type was found";
                    }
                    else
                    {
                        row.RegisterCallback<ContextualMenuPopulateEvent>(evt => evt.menu.AppendAction("Delete…", _ => DeleteFiles(files)));
                    }
                    row.Insert(0, checkbox);
                    row.AddToClassList("cst-row--checkable");
                    section.Add(entry);
                }
                if (group.Count() > MaxChildrenShown)
                {
                    Label more = new($"… {group.Count() - MaxChildrenShown} more");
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
            _deleteButton.text = _checkedFiles.Count > 0 ? $"Delete {CountFiles(_checkedFiles.Count)}…" : "Delete…";
            _deleteButton.SetEnabled(_checkedFiles.Count > 0);
        }

        private static string CountFiles(int count) => count == 1 ? "1 file" : $"{count} files";

        /// <summary>Moves files to the system trash, after a confirmation. The only place where the tool removes assets.</summary>
        private void DeleteFiles(string[] files)
        {
            if (ConstellationIndex.IsStale || ConstellationIndex.CodeLinksPending)
            {
                EditorUtility.DisplayDialog("Delete unused files",
                    "The project changed since the last scan: some of these files may be in use now. Wait for the scripts to compile without errors, or update the index (Rescan), then try again.", "OK");
                return;
            }

            int stillUsed = UsageAnalysis.CountStillUsed(ConstellationIndex.Graph, new HashSet<string>(files));
            string warning = stillUsed > 0 ? $"\n\nWarning: {stillUsed} of them are used by elements that you keep, which will lose these links." : string.Empty;
            if (!EditorUtility.DisplayDialog("Delete unused files",
                    $"Are you sure you want to delete {CountFiles(files.Length)}?{warning}\n\nThey go to the system trash.", "Delete", "Cancel"))
                return;

            List<string> failed = new();
            if (!AssetDatabase.MoveAssetsToTrash(files, failed))
                EditorUtility.DisplayDialog("Delete unused files", $"{CountFiles(failed.Count)} could not be deleted (see the Console).", "OK");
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
                Label summary = new(node.Summary) { enableRichText = false };
                summary.AddToClassList("cst-summary");
                summary.AddToClassList("cst-summary--header");
                texts.Add(summary);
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
            return $"{node.Kind}{(type != null ? $" ({type})" : string.Empty)}";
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
                Label none = new("None");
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
                Label more = new($"… {neighbors.Count - MaxChildrenShown} more");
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
                    ? $"Show or hide what {node.Name} uses ({childCount})"
                    : $"Show or hide what uses {node.Name} ({childCount})";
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

            Label kind = new(node.IsCodeType ? CodeTypeNodes.Describe(node) : node.Kind.ToString());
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
            }

            if (node.Kind == NodeKind.Missing)
                row.Add(CreateTag(node.Id.StartsWith("unresolved:", System.StringComparison.Ordinal) ? "unresolved" : "missing", "cst-tag--missing"));
            if (edge != null && ConstellationSettings.ShowLinkTags && edge.Details.Any(d => d.IsOverride))
                row.Add(CreateTag("override", null));
            if (expandable && ConstellationSettings.ShowLinkCounts)
                row.Add(CreateTag(childCount.ToString(), null));
            if (isCycle)
                row.Add(CreateTag("cycle", "cst-tag--cycle"));
            if (!node.InScope && node.Kind != NodeKind.Missing)
                row.Add(CreateTag("out of scope", null));

            if (node.Summary != null && ConstellationSettings.ShowLinkSummaries)
            {
                // One line under the name; the whole text is in the row's tooltip.
                Label summary = new(node.Summary) { enableRichText = false, pickingMode = PickingMode.Ignore };
                summary.AddToClassList("cst-summary");
                summary.AddToClassList("cst-summary--row");
                entry.Add(summary);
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
                evt.menu.AppendAction("Show links of this asset", _ => FocusOn(node.Id, scanIfNeeded: false, View.Links));
                evt.menu.AppendAction("Show impact", _ => FocusOn(node.Id, scanIfNeeded: false, View.Impact));
                AppendShowPath(evt.menu, node);
                evt.menu.AppendAction("Show in constellation", _ => FocusOn(node.Id, scanIfNeeded: false, View.Constellation));
                evt.menu.AppendAction("Select in Project", _ =>
                {
                    Object asset = AssetDatabase.LoadMainAssetAtPath(node.Path);
                    if (asset != null)
                        Selection.activeObject = asset;
                });
                evt.menu.AppendAction("Copy path", _ => EditorGUIUtility.systemCopyBuffer = node.Path);
                evt.menu.AppendAction("Copy GUID", _ => EditorGUIUtility.systemCopyBuffer = node.Id);
                if (edge != null && edge.Details.Count > 0)
                {
                    evt.menu.AppendAction("Copy link details", _ =>
                        EditorGUIUtility.systemCopyBuffer = string.Join("\n", edge.Details.Select(d => d.ToString())));
                }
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
                Label line = new("↳ " + detail);
                line.AddToClassList("cst-detail");
                if (detail.IsOverride)
                    line.AddToClassList("cst-detail--override");
                container.Add(line);
            }
            if (edge.DroppedDetails > 0)
            {
                Label more = new($"… {edge.DroppedDetails} more");
                more.AddToClassList("cst-detail");
                container.Add(more);
            }
            return container;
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
