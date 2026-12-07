# Irony historical design archive

These Pencil projects record early design intent. The current v1 source and executable are the behavioral reference for parity. The questions below are for future frontend design discussions.

## Source projects

| Project | Provenance | Original Pencil pages |
| --- | --- | --- |
| [IronyModManager.epgz](../../../Wireframes/IronyModManager.epgz) | The owner dates the first designs to around January 2020. The first mockup commit in this repository is `e622583e` on 2020-02-09, followed by the workflow revision `3d634c26`. | [Mod Selection](previews/mod-selection.png), [Enter order dialog](previews/enter-order-dialog.png), [Conflict Solver](previews/original-conflict-solver.png) |
| [SubMods.epgz](../../../Wireframes/SubMods.epgz) | 2020 concept, dated by the owner. | [Untitled Page](previews/submods.png) |
| [Conflict Solver Rework.epgz](../../../Wireframes/Conflict%20Solver%20Rework.epgz) | Rework mockup committed as `6689d3c6` on 2021-05-04. The owner recalls it as a future v2 concept. | [Conflict Solver Rework](previews/conflict-solver-rework.png) |

The PNGs are the original embedded Pencil thumbnails and show page composition. Open the Pencil projects to inspect the full-size pages and callouts. The 2021 source page also includes four embedded bitmap references.

## Original Mod Selection

The 2020 design gives **All Mods** and **Collection Mods** separate jobs. The installed list is for browsing and filtering. The collection list represents membership and execution order. One callout explicitly calls for search to jump to a match in the collection while preserving the visible ordering context for move commands. The drawings show drag-and-drop, up and down, top and bottom, and a bounded numeric position dialog. They also show a separate Apply action, collection import and export, and a Conflict Solver entry point.

The separation persists in v1’s [installed-mod presentation coordinator](../../../src/IronyModManager/ViewModels/Controls/InstalledModsPresentationCoordinator.cs) and [collection controls](../../../src/IronyModManager/ViewModels/Controls/CollectionModsControlViewModel.cs). The latter handles collection search navigation, ordering interactions and import/export. Keep visible sorting, finding a mod and mutating load order distinguishable in later frontend designs. Consult the current code for the exact behavior of each order command.

## Original Conflict Solver

The first design treats the conflict as a **parsed definition**. Its notes propose comparing objects even when they came from differently named files and showing only the affected definition, such as a single event. Both editors can select between definitions supplied by different mods and a special “Merged Content” target. Resolve records the decision in a collection-specific local patch. One callout proposes tracking source hashes to revisit affected work when mods or collection membership change.

The current [Conflict Solver view](../../../src/IronyModManager/Views/MainConflictSolverControlView.xaml), [comparison selectors](../../../src/IronyModManager/Views/Controls/ModCompareSelectorControlView.xaml), [merge editor](../../../src/IronyModManager/Views/Controls/MergeViewerControlView.xaml) and [patch collection service](../../../src/IronyModManager.Services/ModPatchCollectionService.cs) show how these ideas evolved. The old callouts about alphabetically selecting the initial merge definition, suppressing conflicts via mod dependencies and choosing filename prefixes are historical proposals. The current parser and patch service define those semantics.

## SubMods grouping concept

The sketch shows child entries nested under Mod C and a context-menu action to open a separate **Edit Mod C SubMods** panel. That panel supports adding entries and editing their order. The page leaves the surrounding management controls deliberately rough. It does not specify how submods are discovered, how activation propagates or how group order maps to an effective load order.

The current [collection contract](../../../src/IronyModManager.Models.Common/IModCollection.cs) stores a flat list of mods and source metadata and exposes no nested group structure. A future design discussion can consider whether users mainly need visual organization or want a group to carry load-order or activation semantics. The latter would need explicit decisions about precedence, independent child toggles and import/export. The sketch does not settle those decisions.

## 2021 Conflict Solver rework

The rework puts four generically labeled tabs above the comparison area, with the conflict list still visible on the left and Resolve, Ignore, Ignore Rules and Back on the same screen. The project shows where tabs would live and leaves their meaning open. The present v1 main solver view binds a selected conflict to a single active merge or binary viewer and retains Resolve, Ignore and Ignore Rules.

The tab strip is worth revisiting if users need to move between comparisons without losing their place. Before choosing a design, establish what each tab represents and how switching tabs interacts with unsaved edits, selected definitions, editor position and resolution commands. The retained v1 flows remain the parity baseline.

### Hierarchical conflict navigation

The original Conflict Solver design used a TreeView to browse conflicts. The owner recalls memory and responsiveness problems with large hierarchies on Avalonia 0.9 and 0.10, where the TreeView did not effectively virtualize rows for Irony’s workload. That experience led to the v1 folder selector and a ListBox showing the selected folder’s children. The original drawing and current view show the two designs. [Original Conflict Solver wireframe](previews/original-conflict-solver.png) · [V1 folder selector and ListBox](../../../src/IronyModManager/Views/MainConflictSolverControlView.xaml)

The TreeView returned in the 2021 rework sketch after the owner found `example-avalonia-huge-tree` as a possible alternative. The sample presents the visible portion of the hierarchy as a flat row sequence in an `ItemsRepeater`, using indentation for depth and a per-row expansion control. This puts virtualization at the row-list level while retaining hierarchical navigation. [2021 rework wireframe](previews/conflict-solver-rework.png) · [Large-tree example repository](https://github.com/kekekeks/example-avalonia-huge-tree) · [Example view source](https://github.com/kekekeks/example-avalonia-huge-tree/blob/master/AvaloniaHugeTree/MainWindow.xaml)

Two upstream reports provide independent technical context for the owner’s experience:

- In September 2021, a reporter described slow scrolling and poor application responsiveness after expanding a TreeView with about 5,000 entries. The sample places a `VirtualizingStackPanel` inside each item’s template. That panel lays out the row’s contents. Virtualizing the tree requires controlling which node rows are realized across the viewport. [Avalonia #6580](https://github.com/AvaloniaUI/Avalonia/issues/6580)
- In January 2024, a reporter reproduced a compositor stack overflow on Avalonia 11.0.7 on macOS by selecting a panel under roughly 130 nested borders in DevTools. The reproducer concerns visual nesting depth and rendering recursion. The earlier TreeView report concerns the number of expanded rows and scrolling responsiveness. [Avalonia #14382](https://github.com/AvaloniaUI/Avalonia/issues/14382)

A properly virtualized hierarchical conflict browser was already part of the owner’s historical v2 vision. It remains a candidate for the new frontend. V1 defines the behavior to preserve when users find and select conflicts. The folder selector and ListBox document how the old frontend met that need within its control constraints. A future hierarchical design can evaluate viewport-bounded row rendering, expansion, keyboard navigation and selection on large conflict sets.

## 2021 research on a built-in Monaco merge editor

Issue #11 began with a request to compare a mod with vanilla definitions. A baseline comparison would help players gauge how much a mod overrides and help authors distinguish intended edits from vanilla changes after a game update. When several mods edit the same definition, vanilla can also serve as a common reference. The discussion considered opt-in comparison via a mod context menu, read-only inspection, patch export and possible direct editing of local mods. The owner raised exporting an entire file for a vanilla comparison. A contributor reported a fork that included vanilla as a source and passed a selected base to an external three-way tool. These comments record proposals and fork experiments. [Original request](https://github.com/bcssov/IronyModManager/issues/11) · [Owner on the comparison workflow](https://github.com/bcssov/IronyModManager/issues/11#issuecomment-619610176) · [Whole-file export discussion](https://github.com/bcssov/IronyModManager/issues/11#issuecomment-619617598) · [Fork experiment](https://github.com/bcssov/IronyModManager/issues/11#issuecomment-820345504)

After Irony moved to Avalonia 0.10.x, the owner considered building an advanced merge editor with Monaco hosted inside Avalonia through CefNet, CefGlue or OutSystems WebView. The owner had previously set the idea aside because of Chromium’s weight and the earlier Avalonia 0.9 baseline. Installation size was still a concern in 2021, while Monaco’s use in VS Code made it an appealing editor candidate. [Owner’s integration proposal](https://github.com/bcssov/IronyModManager/issues/11#issuecomment-820437613) · [Owner’s follow-up](https://github.com/bcssov/IronyModManager/issues/11#issuecomment-820463825)

Current v1 implements a built-in AvaloniaEdit comparison and editing view, a separate external editor integration and patch-service handling for base-game definitions. Those code paths are the behavioral evidence. The 2021 thread supplies context for asking how a base is selected, where edits may be written and whether a comparison is read-only. [AvaloniaEdit dependency](../../../src/IronyModManager/IronyModManager.csproj) · [Built-in merge view](../../../src/IronyModManager/Views/Controls/MergeViewerControlView.xaml) · [External editor service](../../../src/IronyModManager.Services/ExternalEditorService.cs) · [Patch collection service](../../../src/IronyModManager.Services/ModPatchCollectionService.cs)

The current Electron + Monaco recommendation carries forward the 2021 editor choice. Electron would host the entire v2 presentation layer, with the C# engine responsible for application behavior and persistence. In the 2021 proposal, the browser host would have served as a component inside the Avalonia desktop. [Current architecture recommendation](../architecture-discovery.md#7-desktop-framework-and-editor-comparison)
