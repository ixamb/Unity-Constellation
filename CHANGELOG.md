# Changelog

Versions without an entry were intermediate steps, included in the next one listed.

## [2.2.0] - 2026-12-29

- Added: diagnose a folder from its right-click menu, in the Project window or on the project map (also for an assembly or a
  namespace).
- Added: **Edit > Undo** and **Redo** work on the maps, for moved items and a reset layout.
- Added: **Accept current state…**, in **Diagnostics**. The check in CI then fails only when the project gets worse: new
  problems, new or larger loops, or a lower grade.
- Changed: the lists of **Diagnostics** are folded; the summary at the top leads to each of them.

## [2.1.0] - 2026-12-29

- Added: on the project map, items slide out of their folder when it opens and back into it when it closes, and the view
  follows. A click or the wheel ends the movement at once.
- Added: the view also slides when it is framed and when a constellation gets another center; items that join or leave the
  map, and highlights, fade in and out.
- Added: in the search field of the maps, Enter goes to the next match.
- Added: **Animations**, in the settings of the maps, turns these movements off.
- Changed: a folder of the project map opens where it is, and the rest makes room, instead of everything being placed again.
  What you moved stays, also inside a folder that you close and open again. **Collapse all** tidies the map if you moved nothing.

## [2.0.0] - 2026-12-29

- Fixed: **Unused assets** listed the contents of folders marked as Addressable, and the assets of AssetBundles.
- Fixed: names completed at runtime (`Resources.Load("Items/" + id)`), Addressables labels, and scene names in another case
  were reported as missing references.
- Fixed: links of the code were lost in assemblies whose name starts like a framework one (`Systems`, `UnityEngineExtensions`…).
- Fixed: assets loaded by name were linked to every type of the file, instead of its main type.
- Fixed: references that Unity writes over two lines had no object nor field detail, and were not reported when missing.
- Fixed: after an error during an update, the index was incomplete but shown as up to date. It now asks for a rescan.
- Removed: the **Physics** setting of the maps, off by default. Items are always placed in columns, with room for their names.
- Fixed: the center of a constellation went back to its first place when the view was refreshed after it was moved.
- Changed: the index is written before scripts reload and when the editor quits, no longer at each change of an asset.
- The index is built again, and a reference saved before this version has to be saved again.

## [1.49.1] - 2026-12-29

- Fixed: the documentation, changelog and license links of the Package Manager open those of the package.

## [1.49.0] - 2026-12-29

- Added: MIT license, and pictures in the README.
- Added: **Diagnostics** starts with a short list of what there is to look at; a click goes to it.
- Changed: the status bar counts the elements of the project like the map does, and apart from them those referenced
  outside of it (packages, Unity).
- Changed: right-click menus are in the same order everywhere, with separators: views, map or asset, then marks.
- Changed: the file that declares a type comes last in its links.
- Fixed: under a closed assembly folder, the name of the assembly had lost its orange background.
- Fixed: the details of code links stayed in English in the other languages.

## [1.48.0] - 2026-12-29

- Changed: the views are tabs, with what each one answers in its tooltip, instead of a menu. Each window has a button to
  open the other.
- Changed: **Include Packages** and **Exclude Plugins** moved to the **Scan options** menu (formerly **Index**).
- Added: an empty view offers a button to show the selected asset, or to scan.
- Changed: the options of the constellation, and the second field of the path, are hidden until an element is chosen.
- Added: a light version of the maps, with adapted colors. They follow the theme of Unity, unless **Map background** (settings)
  forces dark or light.
- Fixed: open windows kept some colors and icons of the former theme when the theme of Unity changed.
- Fixed: zoomed out, most clusters of the project map had no name. A name is now left out only when it would cover another.
- Fixed: in a narrow window, the toolbar and the texts of the map no longer cover each other.

## [1.47.0] - 2026-12-29

- Changed: in the grade, static members count as **global access** only when their class keeps static state. Extension
  methods and helpers no longer lower it.
- Changed: **Highly connected types** lists only types with at least 5 links each way, without tests and entry points.
- Changed: types that depend on nearly nothing (identifiers, base interfaces) are no longer blamed for propagation.
- The index is built again, and a reference saved before this version has to be saved again.

## [1.46.0] - 2026-12-29

- Added: **Export report…** in **Diagnostics** saves the grade, the priorities and the problems shown as a Markdown file.
- Added: **Show on the map**, next to each pair under *Loops between folders*, opens the map on the two folders, with the
  links to cut in dashed red.

## [1.45.0] - 2026-12-29

- Added: **Diagnostics** can be limited to one assembly, namespace or folder, picked in a searchable list: the grade, the
  priorities and every list are then about that part only. Packages and `Plugins` folders are left out.
- Added: from 10 to 29 types, an indicative architecture grade, in gray. The check in CI still needs 30 types.

## [1.44.1] - 2026-12-29

- Changed: in **Diagnostics**, each part of the architecture grade has its own frame. *Look at these first* and *Where the
  problem is* stand out with a color.

## [1.44.0] - 2026-12-29

- Added: **Diagnostics** shows where the architecture problem is, folder by folder, down to the types of a folder.

## [1.43.0] - 2026-12-29

- Added: **Diagnostics** compares the architecture grade with the one of the reference saved in **Changes**, criterion by criterion.
- Added: `-constellationMinimumScore` makes the check in CI fail under a given architecture score. The score is always in its log.

## [1.42.1] - 2026-12-29

- Changed: large maps respond faster. Only what is on screen is drawn, and moving around no longer computes the zones again.

## [1.42.0] - 2026-12-29

- Added: right-click an entry of **Diagnostics** to ignore it, or all those of the same element. The check in CI ignores it too. The list is shared in `ProjectSettings/ConstellationRules.json`, and **Ignored** lists them with a way back.
- Added: types marked as **Entry point** have a tag next to their name in every list.
- Changed: an entry point is no longer listed under **Look at these first**. The list of entry points tells how many types use each one, and unfolds to them.
- Changed: the summary of a type stands out in its own block, marked `///`, in the lists and on the cards of the maps.

## [1.41.0] - 2026-12-29

- Added: on the maps, drag the background to select several elements, or Shift + click them; dragging one moves them all. Right-click the selection for the path between its elements.
- Changed: to move around a map, drag with the middle button, or hold Alt (Option on macOS), as in the Scene view. Dragging the background no longer does it.
- Fixed: with several assets selected in the Project window, **Show Links**, **Constellation**, **Impact** and **Circular Dependencies** are grayed out instead of using only the first one.
- Fixed: on a large project, **Diagnostics** named no element: each type weighed too little to be shown. The heaviest are now always listed for a criterion under 100, with a note when the problem is spread over many types.
- Added: **Loops between folders** lists the links to cut so that no loop goes through several folders.
- Added: right-click a type and choose **Entry point** for a composition root or a bootstrapper: what it uses no longer counts in the grade nor in the highly connected types. What uses it still does.

## [1.40.1] - 2026-12-28

- Changed: in **Diagnostics**, the architecture grade and the score of each criterion are colored badges, from red to green.

## [1.40.0] - 2026-12-28

- Added: the windows are available in French. Choose the language in the settings, under **General**; English is the default. Each language is a CSV file in `Editor/Localization`: see the README to add one.

## [1.39.0] - 2026-12-28

- Added: a grade of the architecture in **Diagnostics**, from A to E, with its criteria and the elements to look at first.

## [1.38.1] - 2026-12-28

- Changed: the **Problems** view is now called **Diagnostics**: what it lists is not always a fault.

## [1.38.0] - 2026-12-28

- Added: right-click an element on the maps, or an asset in the Project window, to show its circular dependencies alone, as a constellation.

## [1.37.2] - 2026-12-28

- Changed: same spacing after the checkboxes of the elements and of "Select all" in **Unused assets**.

## [1.37.1] - 2026-12-28

- Fixed: after a script change, the index could stay "waiting for the compilation" even after a rescan, which blocked the
  deletion of unused files and the reference of **Changes**.

## [1.37.0] - 2026-12-28

- Added: delete files from **Unused assets**, one by one, by category or all at once, after a confirmation. They go to the
  system trash.

## [1.36.0] - 2026-12-28

- Fixed: types used in code only as a parameter, return type, variable, cast, attribute, constant or enum value were
  reported as unused. Every use of a type is now a link, also taken into account by Impact, Path, Problems and the rules.
- Added: "Other type uses" in the **Links** menu, to show or hide these links on the maps.
- Fixed: types that Unity calls by itself (`[RuntimeInitializeOnLoadMethod]`, `[MenuItem]`…) are no longer reported as unused.
- Changed: **Unused assets** separates what nothing uses from what is used only by elements the build does not reach.
- Changed: types of a same file that use each other are no longer reported as a circular dependency.
- A full rescan is needed, and a reference saved for **Changes** has to be saved again.

## [1.35.1] - 2026-12-28

- Added: an icon, on the tabs of the windows and in the README.

## [1.35.0] - 2026-12-28

- Changed: the lists (Links, Impact, Path, Problems, Changes, Unused assets) have their own window, apart from the maps.
- Changed: the gear of each window only opens the settings that concern it.
- Changed: the arrow that unfolds a row in the lists is larger, and turns down when the row is open.

## [1.34.0] - 2026-12-28

- Changed: lists say in words how elements are linked, with an arrow for the direction, and name both ends in **Problems**,
  **Changes** and **Impact**. Larger text and rows.

## [1.33.1] - 2026-12-28

- Changed: **Window > Constellation** separates the visual views from the analyses.

## [1.33.0] - 2026-12-28

- Added: README and this changelog.
- Changed: without physics, links curve around elements and their names.

## [1.32.0] - 2026-12-28

- Added: **Changes** view, which compares the project with a scan kept as a reference.

## [1.31.0] - 2026-12-28

- Added: command-line check for CI, which fails on broken rules and missing references.
- Fixed: wrong method name in the documentation of the command-line export.

## [1.30.0] - 2026-12-27

- Added: architecture rules, shared in `ProjectSettings/ConstellationRules.json`. Links that break one are red on the maps
  and listed in **Problems**.
- Added: **Window > Constellation > Settings**.

## [1.28.0] - 2026-12-27

- Added: **Problems** view: missing references, circular dependencies, unused assembly references, highly connected types.

## [1.27.0] - 2026-12-27

- Added: **Path** view, the chain of links between two elements.

## [1.26.0] - 2026-12-27

- Added: **Impact** view, everything that depends on an element, directly or not.

## [1.25.1] - 2026-12-27

- Changed: elements are placed at once, with room for their names. The physics simulation is now a setting, off by default.

## [1.24.0] - 2026-12-27

- Added: **Show only** limits the map to one folder, assembly or namespace.
- Fixed: gap in the ring of clusters that hold a single kind of asset.

## [1.23.3] - 2026-12-06

- Added: setting to highlight links on click (default) or on hover.
- Fixed: overlapping clusters.

## [1.22.2] - 2026-12-06

- Added: folders that hold an `.asmdef` are marked on the map, with the name of the assembly.
- Changed: the package is now displayed as "Constellation".

## [1.21.1] - 2026-12-06

- Changed: names of zones no longer take room in the layout.
- Changed: highlighting an element only lights its direct links, no longer its whole assembly.

## [1.20.2] - 2026-12-06

- Added: each class, interface, struct, record, enum and delegate is an element of its own, with its own shape.
- Added: summaries of code documentation, on the maps and in **Links**.
- Added: details card of the hovered element, and a help button with the controls.
- Added: settings to show or hide tags, counts and summaries in **Links**.
- Fixed: overlapping zones in deep folder trees.

## [1.17.4] - 2026-12-06

- Added: whether an asset is part of the build, and why.

## [1.15.0] - 2026-12-06

- Added: settings window, and elements drawn as circles or as boxes.

## [1.13.0] - 2026-12-06

- Added: icons for each kind of link in **Links**.

## [1.11.3] - 2026-12-06

- Added: details of the hovered link.
- Fixed: errors on nested types and on invalid paths.

## [1.10.0] - 2026-12-06

- Added: links to singletons, static members and looked-up components, read from the code.

## [1.9.0] - 2026-12-06

- Added: zones around open groups, and the map grouped by namespace.

## [1.7.1] - 2026-12-06

- Added: one color per kind of link.
- Added: filters and options are remembered.

## [1.6.1] - 2026-12-06

- Added: option to leave the `Plugins` folders out of the scan.

## [1.6.0] - 2026-12-06

- First version in this repository: **Links**, **Constellation**, **Project map** and **Unused assets** views, and exports.
