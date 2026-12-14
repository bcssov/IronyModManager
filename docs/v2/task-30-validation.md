# Task 30 · Guarded collection load order

Windows x64 development qualification for #61. Verified clean branches and direct remote agreement before edits. Engine v2 18c54e03384f1bb271347ad201ead1f8deca5090 and frontend develop 5aeda418355c154cee6ebb090666fbac1a003263. [Task 29 CI run 23](https://github.com/bcssov/IronyModManager-v2/actions/runs/49176949799) succeeded, including the architecture document formatting correction. Local Prettier and seven catalogs with 735 keys agreed at baseline.

## V1 evidence and current interaction

Source references use engine revision 8d0b86c1636a666da243e4a04229e2e525967e85. VM below means src/IronyModManager/ViewModels/Controls/CollectionModsControlViewModel.cs. View refers to Views/Controls/CollectionModsControlView.xaml and its code-behind. See [CO-05 and CO-06](functional-parity-matrix.md#co-05) and [UI-05](feature-and-screen-mapping.md#ui-05).

* View 108–115 and 158–159 bind SelectedMods, one SelectedMod and the Order spinner. Code-behind 121–127 forwards one drag to destination.Order. VM 931–947 and 2331–2384 insert at the original target index after removing the source. Numeric changes use a 450 ms delay. The reorder queue can coalesce changes. It does not specify a stable multi-selection gesture. VM 2239–2281 uses the hovered mod with Ctrl+Up/Down for one position and Ctrl+Shift+Up/Down for the extremes. Code-behind 229–234 restores list focus. Jump preference controls selection and scrolling.
* VM 1903–1965 searches the whole sequence by changing selection. VM 1112–1125 and 1984–1992 explicitly sort and save all selected mods by Name, ordinal ignoring case. SortOrderControlViewModel 138–147 toggles direction. VM 2422–2460 recognizes order from matched descriptors. V2 recognizes asc/desc/custom from the full resolved sequence including virtual rows so it agrees with its own stable sort. Equal adjacent names keep source order. Empty/singleton is custom and a longer all-equal run matches ascending first.
* One Load order button shows ↑ for ascending, ↓ for descending and no arrow for custom. It follows the v1 toggle from the saved state. Shift+click allows descending directly from custom, including when ascending would violate a sparse prefix. Clicking sorts the whole active collection even under search. The collection pane always displays canonical order. Applying it to game files remains separate.
* Direct number input and same-window drag use canonical positions, including filtered and unavailable rows. A checked group moves as one stable block when invoked on one of its rows. Unchecked sources move individually. The final start must fit the whole block. Invalid requests never clamp. Follow the first moved occurrence using a revision-bound page anchor. Keep the search. Clear a group that cannot be represented in the new window. Continuous cross-window drag, autoscroll and final viewport/jump preferences remain with #89. Direct membership checkbox semantics remain with #94.

## Shared history boundary for #94

VM 888, 1637, 1999, 2117, 2368, 2626–2666 and 2747 feed selection changes, explicit virtual removal, disable-all, order replacement, reorder and ordinary edits through the same ordered membership state. A real change outside restoration pushes the previous snapshot and clears redo. VM 1009–1013, 1105, 1255–1331 and 1744 reset stacks on context reset, game or collection change. Same-game reconciliation can retain history. Inspecting an inactive collection must never act as activation.

VM 2223–2274, 2393–2415, 2835–2859 and 2887–2911 plus code-behind 265–298, 331–344 and 481–493 document Ctrl+Z/Y and context menus, runtime stacks, saving the current snapshot to the opposite stack, resolving restored members against current mods, synchronizing installed selection, saving named collections, recognizing sort and restoring viewport/focus. The stored result survives restart. Stacks are runtime state.

Task 29 and 30 share the service's detached preimage, candidate and guarded commit. A future history entry needs game and collection scope, before/after ordered occurrences with complete fields and metadata tail or a lossless equivalent, plus the expected current state. Preserve repeated and virtual members. Re-resolve the display after restore. A name sort cannot be reversed by toggling direction. Record one confirmed changed edit once, never a repeated lookup. No history for failed, unchanged, cancelled, unresolved or display-only operations. History storage and replay are outside this task.

## Contract and verification

See [IPC](ipc-protocol.md#guarded-order-editing) and [persistence](profile-persistence.md#order-only-mutations). Application uses Services contracts with no direct IO, Storage or Parser dependency. Validation of the reviewed workspace, active collection and revision precedes the detached operation. Moving needs no installed revision. A saved name sort uses an authoritative scan to avoid sorting by an unreviewed resolution. No per-member serialization or second application store.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application Release | 71 | 0 | 0 |
| Headless Release | 109 | 0 | 0 |
| Services Release | 659 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Vitest | 106 | 0 | 4 |
| Packaged Electron Playwright | 23 | 0 | 11 |
| Total | 1,035 | 0 | 16 |

Counts use one suite run each. Targeted reruns excluded. Windows x64, engine 2.0.30-alpha+18c54e0338 with working-tree changes and a newly packaged frontend. The initial eager order recognition failed three cancellation regressions on inactive inspection. The final implementation computes order only on the active authoritative unlocked projection and checks cancellation during recognition. The full Application pass includes a new recognition cancellation case and the sparse directional case. The full Headless pass preceded the last recognition correction. The actual membership/order RPC test was repeated after it. The owner follow-up changed the renderer, catalogs and smoke coverage. The updated package was verified against a matching Release publish. Automatic discovery loads the active game on startup and Refresh remains available. The v1 installed header toggle requires a separate filter-wide operation outside this slice. Skips include the existing profiling probe and optional alternate binary configurations. Linux and macOS remain unqualified.

Typecheck, lint, formatting and localization check passed. The seven catalogs contain 745 typed keys at revision 05ad03fd32aa14d3898bde317df83be029142145e099164756c0a5ac5aa08c73. Disposable profiles, legacy and game paths only. Local Release Irony DLLs used for Start-IronyQA.ps1 matched the published copies.

GameWorkspaceProfileTests covers pre-admission cancellation, late cancellation, failure isolation, metadata and receipt preservation, ABA, lock, unchanged writes, restart and the existing architecture guard. IpcProcessTests covers malformed payloads, exact moves, sort, stale revisions and FIFO readback. Controlled coordinator tests cover lost responses, readback, failure, cancellation, overlap and older capabilities. The packaged test edits a 551-row fixture, compares stored sequences and checks focus across filtered pages, group selection, keyboard, drag, numeric input, saved directions, custom order, automatic discovery, inactive inspection and lifecycle resets.

## Performance

A single Release sample used 551 installed mods and 551 starting occurrences on a disposable profile. The synchronous edit timer includes the service, persistence and library refresh. Allocation is current-thread bytes. Counts instrument ModCollection property changes, not physical IO calls. Sort timings were taken after the membership series on the same profile.

| Operation | ms | Allocated bytes | Setters |
| --- | ---: | ---: | ---: |
| 1 → 2 | 5.567 | 668,912 | 1 |
| 1 → 551 | 5.404 | 669,328 | 1 |
| [2,3] → 4 | 5.077 | 668,920 | 1 |
| [4,2] → 3 | 5.205 | 668,920 | 1 |
| [3,2] → 2 unchanged | 4.528 | 290,168 | 0 |
| Name ascending | 9.064 | 776,208 | 1 |
| Name descending | 8.774 | 775,952 | 1 |
| Repeat ascending on ascending | 2.566 | 396,456 | 0 |

Packaged Electron with the final engine measured 104 ms for a drag, 77 ms for a noncontiguous block, 65 ms for a first-to-last keyboard move and 112 ms for ascending order under a filter. These single Playwright samples include the input gesture, RPC, projection refresh and rendered assertion. Temporary lists reference existing slots. The active projection caches its recognized direction. The engine retains no new history or parallel member model. These measurements do not estimate total memory use.

## Independent review

Irony Astra v2 Auditor exercised 106 nonempty source sets and valid starts per five-member fixture on the first review host. Full metadata yielded 91 changed and 15 unchanged. Sparse metadata yielded 27 changed, 15 unchanged and 64 rejected gaps. Compared all stored slots, unrelated collection, receipt, commit proof and ownership artifacts. The auditor also tested game, collection and membership ABA, filtered movement, read-only replacement failure, lock, malformed requests and precise lookup correlation. With stdout paused the auditor stopped a process after profile change and before consuming the reply. Restart preserved the result, lookup was unconfirmed and replay stale. This does not simulate power loss inside file replacement.

On the extended host the auditor verified both saved sorts over 88 rows under a filter, stable equal names, metadata tail, virtual and duplicate occurrences, restart, stale scan, lock, readback and anchors across 83 hits. Review caught wrong-row focus after a filtered cross-page move, misleading unchanged feedback, block maximum and an inaccessible valid descending sort from sparse custom order. Resolved by anchored paging, explicit unchanged feedback, block range and direct access to either direction. Final UI retest by auditor was static. Sparse rejection and direct descending are covered at service level and the gestures separately in packaged Electron. No open audit blocker in scope.

## Manual QA

Use Start-IronyQA.ps1 with a disposable unlocked active collection. Verify automatic discovery, drag one row down and enter its original absolute position. Check Ctrl+arrows and Ctrl+Shift+arrows, including a search with more than 80 hits. Check two nonadjacent rows in reverse order and enter the group's final start on a checked row. Confirm relative order and focus. Click Load order for ↑ then ↓, make a manual move that breaks alphabetical order and verify the arrow disappears. Shift+click for direct ↓, clear the filter and restart. Inspect an inactive collection and a locked workspace to verify controls are withheld. Verify a conflicting sparse order keeps the previous state.
