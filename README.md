<img src="Documentation~/icon.png" alt="" width="96">

# Constellation

A Unity editor tool that maps the links between the assets, prefabs, scenes and code of a project: what uses what, what
breaks if you change something, and what nothing uses.

It never changes your assets, scenes or scripts, except the unused files you choose to delete. See [What it writes](#what-it-writes).

![Project map: folders as clusters, with the links between them](Documentation~/map.png)

## Install

In Unity, open **Window > Package Manager**, choose **+ > Install package from git URL…** (*Add package from git URL…* in
older versions) and enter:

```
https://github.com/ixamb/Unity-Constellation.git
```

To stay on a given version, add its [tag](https://github.com/ixamb/Unity-Constellation/tags):

```
https://github.com/ixamb/Unity-Constellation.git#v2.0.0
```

The package declares Unity 2022.3 as its minimum version. It is developed on Unity 6.

## Quick start

1. Open **Window > Constellation > Project Map**. The first time, the project is scanned.
2. Double-click a cluster to open a folder. Click an element to highlight its direct links.
3. Right-click an element for its links, its impact, or its own constellation.

You can also right-click an asset in the Project window and use the **Constellation** menu. Only **Show Path Between** takes
several assets: exactly two.

The index then follows your changes. When a full scan is needed, the window says so: click **Rescan**.

## Views

| View | What it answers |
|---|---|
| **Links** | What does this asset use, and what uses it? Down to the object, component and field. |
| **Constellation** | What surrounds this asset? A graph of its neighbors, up to the depth you choose. |
| **Project map** | How is the project organized? Grouped by folder, assembly or namespace. |
| **Impact** | What may be affected if I change or delete this, directly or not? |
| **Path** | How are these two elements linked? A shortest chain, in each direction. |
| **Diagnostics** | What deserves a look? See [below](#diagnostics). |
| **Changes** | What was added, removed or moved since a scan I kept as a reference? |
| **Unused assets** | What can no root of the project reach (scenes in build, Resources, Addressables…)? |

The project map and the constellation share one window; the lists have their own. The tabs at the top of each
window switch between its views, and **Lists ↗** / **Maps ↗** opens the other window. **Scan options** chooses what is scanned:
packages, `Plugins` folders. The gear opens the settings of that window; **Window > Constellation > Settings** has them all. Under **General**, choose the language: English (default) or French. The **?** button at the bottom right of the maps lists their controls.

**Links**: what `Enemy` needs, and what needs it.

![Links view of the Enemy class](Documentation~/links.png)

### Reading the maps

![Constellation of the Enemy class, with the Health class highlighted](Documentation~/constellation.png)

- The maps are light or dark like the editor. **Map background**, in the settings, forces one or the other.
- Each class, interface, struct, record, enum or delegate is an element of its own, with its own shape. The legend at the
  bottom left names the shapes and link colors on screen.
- On the map grouped by folder, folders that hold an `.asmdef` have a dashed orange outline and a badge.
- To move around, drag with the middle button, or hold Alt (Option on macOS) and drag. The wheel zooms.
- In the search field, Enter goes to the next match. A match inside a closed folder leads to that folder.
- A folder of the project map opens where it is, and the rest makes room. Drag items to arrange the map your way. If it
  gets too spread out, **Reset layout of this map**, in the right-click menu, places everything again. Undo (Ctrl / Cmd + Z) brings back your arrangement.
- **Animations**, in the settings, turns off the movements and fades.
- Drag the background to select several elements, or Shift + click them. Dragging one moves them all. Right-click the
  selection to show the path between two of its elements.
- To see one part only, right-click a zone or a cluster and choose **Show only…**.

### Diagnostics

![Diagnostics of the sample project, whose problems are deliberate](Documentation~/diagnostics.png)

The bar at the top chooses what is diagnosed: the whole project, or one assembly, namespace or folder. For a part, the
grade counts only the links inside it. The lists keep the problems that start in it, and the loops that go through it. Packages and
`Plugins` folders are not offered, and never count in a part.
To go straight to a folder, right-click it in the Project window and choose **Constellation > Diagnose Folder**, or right-click it on the map.

The page starts with a short list of what there is to look at: click a line to go there.

**Export report…** saves what is shown as a Markdown file, for a pull request, a wiki or to keep one per version of the
game. Each list is limited to 20 entries, and ignored problems are only counted.

- **Architecture**: a grade from A to E for the way the types of your game code depend on each other. See
  [below](#architecture-grade).
- **Broken rules**: links that your [architecture rules](#architecture-rules) forbid.
- **Missing references**: the asset no longer exists, or a name in code (`Resources.Load`, `LoadScene`…) matches nothing.
- **Circular dependencies**: elements that depend on each other. To see the loops of one element, right-click it on a map
  or in the Project window (**Constellation** menu) and choose **Show circular dependencies**.
- **Unused assembly references**: declared in an `.asmdef`, but no known link needs them.
- **Highly connected types**: 20 links or more with other code, with at least 5 each way. Tests are left out.

Right-click an entry to ignore it once your team accepts it; missing references and broken rules can also be ignored for a
whole element. **Ignored**, at the bottom, lists them. A new problem is still reported, and so is a loop that another
element joins. The grade and the red links of the maps do not change.

### Architecture grade

| Criterion | What lowers it | Weight |
|---|---|---|
| Circularity | Types caught in loops, above all in a large one | 35% |
| Propagation | A change to a type reaches many others | 25% |
| Concentration | A few types that both use and are used hold most of the links | 15% |
| Global access | Links through singletons, and static members of classes that keep static state (not extension methods or helpers) | 15% |
| Architecture rules | Links that break a rule (left out when there is no rule) | 10% |

**Look at these first** lists the bottlenecks: each suspect is measured by grading the project again without its links, so
its points are the most that untangling it could bring. They are in order: each one is the worst left once those above it
are dealt with. On a large project the problem is often spread over many types: the heaviest are still listed, each
measured alone, with a note that says so.

**Where the problem is** gives the share of the problem each folder holds, next to its share of
the types. A folder with few types and much of the problem is the one to start with. Unfold a folder for its subfolders, and
the last one for its heaviest types. From 30 types on, a folder also has a score of its own, for the links inside it.

**Loops between folders** lists the links to cut so that no loop goes through several folders. It puts the folders in the
order that leaves few links going backwards; it is a suggestion, not always the shortest list. **Show on
the map** draws two folders with the links between them, those to cut in dashed red.

**Entry points**: a composition root or a bootstrapper uses almost everything, on purpose. Right-click it on a map or in a
list and choose **Entry point**: what it uses no longer counts in the grade, but what uses it still does. It is no longer
listed in the highly connected types. An entry point is never among the elements to look at first. **Diagnostics** always lists
the types left out this way, with what uses them. Its loops stay under *Circular dependencies*.

**Following the grade**: save a reference in the **Changes** view. The grade then shows the difference since that scan, for
each criterion. The reference is graded with the current rules and entry points, so only changes in the code count.

These are shares of the project, not totals. The weights and limits are a judgment, not a standard: follow the grade of
one project over time rather than comparing projects. From 10 to 29 types, the grade is gray and only
an indication: a single link can change it a lot. Under 10 types, there is none.

## Architecture rules

A rule says that one part of the project must not depend on another:

> `Game.Gameplay` must not depend on `Game.UI`

Add them in **Window > Constellation > Settings**, under *Architecture rules*. Each side is a folder or file
(`Assets/Scripts/UI`), an assembly (`Game.Runtime`), or a namespace with those inside it (`Game.UI`).

Links that break a rule are red on the maps and listed in **Diagnostics**. Only direct links are checked.

Rules, entry points and ignored diagnostics are saved in `ProjectSettings/ConstellationRules.json`. Commit this file to share them with your team.

## Command line

### Check the project in CI

```bash
Unity -batchmode -nographics -quit -projectPath . -logFile - \
  -executeMethod Constellation.Editor.Export.ConstellationCheck.RunFromCommandLine
```

| Exit code | Meaning |
|---|---|
| 0 | Nothing wrong |
| 1 | The check could not run |
| 2 | Broken rules, rules that match nothing, missing references, an architecture score under the minimum, or a project worse than its [accepted state](#no-worse-than-before) |

Each problem is a line of the log that starts with `[Constellation]`. Those ignored in **Diagnostics** do not count.

| Option | Effect |
|---|---|
| `-constellationRulesOnly` | Check the rules only: ignore missing references, and the loops and grade of the accepted state |
| `-constellationMinimumScore 60` | Fail when the [architecture score](#architecture-grade) is under this number, from 0 to 100. Under 30 types there is no score, and nothing fails |
| `-constellationScope packages` | Also scan the packages |
| `-constellationExcludePlugins` | Leave the `Plugins` folders out |

#### No worse than before

On a project that already has problems, the check would fail from the first day. In **Diagnostics**, for the whole project,
choose **Accept current state…** and commit `ProjectSettings/ConstellationBaseline.json`. From then on, the check fails only on:

- a broken rule or a missing reference that was not there;
- a new circular dependency, or another element in an existing one (loops are checked only once a state is accepted);
- an architecture score more than 2 points lower.

Rules that match nothing always fail. The problems accepted stay listed in **Diagnostics**, since they are still to be fixed. When some
are, the log says so: accept the current state again to keep the progress.

Accept it with the same scan as in CI: packages and plugins included or not. A new rule, or a type that is renamed, makes
its problems new. After an update of Constellation that changes the grade, accept the state again.

### Export the graph

```bash
Unity -batchmode -quit -projectPath . \
  -executeMethod Constellation.Editor.Export.ConstellationExport.ExportFromCommandLine \
  -constellationOutput Exports/graph.json
```

| Option | Effect |
|---|---|
| `-constellationFormat` | `json`, `dot`, `mermaid` or `unused-csv`. By default, from the file extension |
| `-constellationCenter <asset path>` | Export the neighbors of one asset instead of the whole project |
| `-constellationDepth <n>` | Depth around that asset (2 by default) |

The two scan options above work here too. The windows have the same exports in their **Export** menu.

## Languages

Each language is a file in `Editor/Localization`: `en.csv`, `fr.csv`. To add one, copy `en.csv` under the code of the
language (`es.csv`), then translate the `value` column, starting with `language.name`. It then shows in the settings,
with no code to change.

- Keep the keys and the values in braces (`{0}`). In a menu entry, a `/` opens a submenu.
- Save as UTF-8, with commas as separators.
- A text left empty or missing shows in English. The package tests list what is missing.

The menus of Unity, the exports, the logs and the command line stay in English.

## Limits

**An element without any known link is not always safe to delete.** The scan does not see:

- names built at runtime (`Resources.Load("Items/" + id)`) and reflection;
- classes that only a third-party framework creates (dependency injection, serialization by name…).

In code, it sees inheritance, interfaces, serialized fields, `[RequireComponent]`, custom editors and property drawers,
singletons and other static members, component lookups (`GetComponent<T>`…), assets loaded by a literal name, and every
other use of a type: parameters, return types, fields, local variables, calls, casts, attributes, constants, enum values.

**Unused assets** lists apart what nothing uses, and what is used only by elements that the build does not reach. Types that Unity calls by itself
(`[RuntimeInitializeOnLoadMethod]`, `[MenuItem]`, custom editors…) count as used.

Object and field details need assets saved as text (**Project Settings > Editor > Asset Serialization > Force Text**).
Links of assets saved as binary are found, without these details.

### Deleting unused files

In **Unused assets**, check elements one by one, by category or all at once, then **Delete**; or right-click one element.
After a confirmation, the files go to the system trash. Types of a same file are checked together, because the file is
deleted as a whole. Empty folders are left in place.

## What it writes

| Where | What | When |
|---|---|---|
| `Library/Constellation` | Index, map layouts, reference scan | Scans and use of the maps |
| Unity's editor preferences | Your settings and filters | When you change them |
| `ProjectSettings/ConstellationRules.json` | Architecture rules, entry points, ignored diagnostics | When you edit them |
| `ProjectSettings/ConstellationBaseline.json` | Problems and grade the check in CI starts from | When you accept the current state |
| Unused files you choose | Moved to the system trash | When you delete them from **Unused assets**, after a confirmation |
| The file you choose | Exports | When you export. The window asks before writing in `Assets` |

## Credits

Made with the help of [Claude Code](https://claude.com/claude-code), by Anthropic.

## License

[MIT](LICENSE.md)
