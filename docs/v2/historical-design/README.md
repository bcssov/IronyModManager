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
