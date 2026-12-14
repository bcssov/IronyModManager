# Task 31 · Collection management qualification

Windows x64, isolated profiles and game trees. Started with clean indexes and worktrees, local and remote v2 at 557b2fad07b8ed612c5fb345237979ead00e6f69 and develop at 4ec7d62c390350d9adbe96037a2999c08661769c. Frontend run 49183060504 passed on that baseline. This record concerns uncommitted changes on top. Baseline had 745 keys at 05ad03fd32aa14d3898bde317df83be029142145e099164756c0a5ac5aa08c73.

## 31A · What the original controls did

Pinned engine 8d0b86c1636a666da243e4a04229e2e525967e85. View and VM paths below are under src/IronyModManager/Views/Controls and src/IronyModManager/ViewModels/Controls. See [UI mapping](feature-and-screen-mapping.md), [CO-03 through CO-06](functional-parity-matrix.md#co-03), [membership](task-29-validation.md) and [order](task-30-validation.md).

* InstalledModsControlView.xaml 41–54 and CollectionModsControlView.xaml 108–115 each bind a single SelectedItem independently of membership. The original bindings provide no evidence for a second execution step or a Ctrl/Shift batch editor. InstalledModsControlView.xaml.cs 112–126 dispatches achievement work for realized items.
* InstalledModsControlViewModel.cs 1032–1050 tests valid filtered mods and passes the entire FilteredMods set. ModHolderControlViewModel.cs 855–858 relays it. CollectionModsControlViewModel.cs (VM) 858–899 iterates that set, adding absent matches in order or removing all equivalent matches, then saves once. That loop can include invalid entries despite the validity predicate. V2 excludes invalid and virtual installed rows from both the decision and the write. A valid row with ambiguous identity prevents a filter-wide edit.
* VM 2706–2755 uses object containment and a single Remove for a direct toggle. VM 869–892 uses RemoveAll and src/IronyModManager.Services/ModService.cs 1389–1415 compares nonempty descriptor or full path case-insensitively. A single historical duplicate therefore has no universal v1 removal rule. V2 interprets the installed check as membership, so clearing it removes all occurrences resolved to that installed identity. The right pane removes exact occurrences independently. Descriptor wins over unique aligned path fallback. Distinct descriptors sharing a directory are separate when resolved by descriptor. No alias, label or remote ID substitution. VM 1994–2003 and 2780–2783 describe a separate right-side disable-all, outside the installed header in #95.
* CollectionModsControlView.xaml 158–159, code-behind 121–127 and VM 931–947, 2331–2384 move to a final order number. VM 1903–1965 navigates matches. VM 1112–1125, 1984–1992 and 2422–2460 save alphabetical order and recognize it from resolved descriptors. V2 filters the visible sequence while retaining canonical positions and recognizes the entire resolved order, including virtual rows.
* VM 888, 1637, 1999, 2117, 2368, 2626–2666 and 2747 feed one ordered selection history. VM 1009–1013, 1105, 1255–1331 and 1744 reset on context changes. VM 2223–2274, 2393–2415, 2835–2859, 2887–2911 and code-behind 265–298, 331–344, 481–493 cover shortcuts, menu, opposite stack, restore and save. V2 exposes the commands on the toolbar and through Ctrl+Z/Y in the workspace, independent of legacy hover. Native text editing retains its shortcuts. Exact stored members are restored before reprojecting availability.

## 31B · Continuous windows and achievement work

One rendered window per list, at most 80 rows each, measured 2rem row height with virtual spacers, animation-frame scroll measurement and resize observation. Recenter near the edge with up to ten rows of margin. There is no growing page cache. The renderer retains lightweight selection identities, an evaluation map for a window and transient request state. A Shift span can request an exact overlapping window. Changing scope resets pending spans and anchors. An 81st explicit selection is refused visibly. The installed header is independent of this limit.

Home, End, page and arrow navigation use global filtered coordinates. Numeric edits, Ctrl+Up/Down, Ctrl+Shift+Up/Down and pointer drops submit original occurrence positions. Moving k rows preserves both relative orders and inserts the block at final start 1 through N−k+1. A filtered drop uses its canonical destination. Edge scrolling is read-only. Escape cancels. A valid release submits once. After a move the engine locates the anchor in the refreshed filter before focus returns.

Browse requests read cached status. A settled visible range starts one evaluation at a time after 60 ms, up to four rows per request. Superseded work is cancelled and stale replies discarded. Foreground browsing takes priority. The per-scan cache stores at most one result per mod. Explicit achievement predicates can still visit every applicable mod synchronously. Cancellation is cooperative between reads. No guarantee of interrupting an individual archive read.

## 31C–E · Editing, header and shared history

Click a checkbox directly. Clicking a row selects it without changing membership. Ctrl toggles a row and Shift extends a range. Acting on a selected row applies the explicit group. Occurrence positions remain scoped to the current revision. Installed selection is bound to the reviewed query. An inactive inspection cannot authorize an edit. Checks are correlated against the entire inspected projection even when members are offscreen.

An empty search reviews the full installed result. Zero results have no action. Invalid-only results are disabled. Mixed or none appends missing eligible matches in the reviewed installed order. All removes matching occurrences throughout the active collection. Preserve unmatched missing and virtual rows. Resolve selection predicates against the reviewed preimage. After commit recompute the current filter and indicators. A changed filter cannot redefine an already submitted command.

[RPC](ipc-protocol.md#interactive-windows) and [persistence](profile-persistence.md#collection-history-and-filter-edits) describe the guard and delta contracts. Application owns the active history and revision under the workspace lock. Services validates the detached change and rechecks context, lock and cancellation before BeginCommit and one setter. No IO, Storage or Parser dependency was introduced in Application. There is no physical patch step. All effective checkbox, bulk, movement and saved sort actions participate once. Undo and redo persist through the same path. Failure leaves the cursor in place. New effective changes invalidate redo. No-op, refresh, navigation and filtering do not. Lifecycle or context replacement resets history, including A→B→A. The final state survives restart, the stacks do not. A lost response permits one exact FIFO lookup, never automatic replay. An unresolved outcome blocks competing edits.

Schema 4 prefix metadata remains mandatory. No padding, separate metadata movement or migration change. The auditor counted 29 historical JSON fixtures, 80 collections, 77 nonempty and 4,645 occurrences. No partial columns, surplus tails or case-insensitive duplicate descriptors. By field lengths 0 of 616,258 possible nontrivial single moves would violate the prefix invariant. This is a corpus calculation, not executed permutations or a population estimate. Synthetic sparse cases can still return metadataGap. Restore preserves full slot data and tails.

## 31F · Qualification

Windows Release tests and paired Electron. The published engine identifies as 2.0.31-alpha+557b2fad07 with working-tree changes. Use one result per suite, excluding targeted reruns, instrumentation and independent probes.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application | 72 | 0 | 0 |
| Headless | 109 | 0 | 0 |
| Services | 659 | 0 | 1 |
| Storage | 28 | 0 | 0 |
| Localization | 39 | 0 | 0 |
| Vitest | 118 | 0 | 4 |
| Packaged Playwright | 23 | 0 | 11 |
| Total | 1,048 | 0 | 16 |

Services initially failed its explicit safety classification check. FilterActiveMods is a read-only query and now declares that classification. Services and Application passed again. The full Headless run preceded the classification attribute. Its real membership, header, undo/redo and FIFO result process test passed again afterwards. The existing Services performance investigation stays skipped. Optional alternate engine fixtures account for frontend skips. No Linux or macOS execution. Vitest includes simulated lost responses, readback failures and a held foreground browse. The packaged run uses a matching Release publish, real desktop bridge, disposable profile, legacy input and isolated data roots.

The 551-row packaged scenario covers duplicate membership, a hidden correlation, numeric position, keyboard moves and anchored focus, filtered canonical movement, persisted sorts, eligibility after lifecycle edits, and changes of filter in the same browser turn as header dispatch. It checks stored data after an all-matches edit, undo and redo. A selection reset across filter ABA, an over-limit range and the valid 76-row #10–85 range precede a cross-window drag. Escape and scrolling alone leave the profile unchanged. Shell checks cover scaling, language and resizing. Tests also cover failed persistence, cancellation, stale context, unchanged saves, receipt, ownership and patch bytes, schema 4 reopening and project references.

Typecheck, ESLint, Prettier, catalog drift and Git whitespace checks passed. Seven languages, 750 typed keys, revision 9a0f57be3b4c96b5ec0db9f5ceb4218702dd8dc33fb1a172ff35d1687afd9263. Generated from authoritative engine catalogs.

### Performance samples

Single Windows runs, not throughput or process memory. Application fixture starts with 551 installed descriptors and 551 collection positions, including a duplicate and 549 missing references. Elapsed time and allocated bytes use the existing membership probe and real profile setter. These include guards and projection work within the command. Rereading UI windows is separate.

| Operation | ms | Allocated bytes | Setters |
| --- | ---: | ---: | ---: |
| Mixed header to all | 27.353 | 3,209,624 | 1 |
| All to none | 15.533 | 1,731,808 | 1 |
| Undo second header | 6.395 | 1,175,200 | 1 |
| Undo first header | 5.015 | 740,040 | 1 |
| Redo first header | 6.855 | 1,175,552 | 1 |
| Add one | 8.723 | 1,171,024 | 1 |
| Remove one | 5.159 | 675,752 | 1 |
| Ascending | 9.265 | 789,160 | 1 |
| Repeat ascending | 3.213 | 402,496 | 0 |

Task 29 single add/remove measured 8.124/4.928 ms. Task 30 ascending measured 9.064 ms. These are contextual comparisons only. After the two header changes the actual retained delta arrays contained 1,101 + 549 + 0 + 550 references, 17,600 bytes of reference payload on x64. This is a lower bound excluding object graphs, array headers and stacks. History grows with effective changes within the session, especially long moves or sorts. No unrelated profile snapshots or arbitrary history truncation.

A separate synthetic 1,000-mod Application probe used an instrumented achievement service opening a disposable file. Initial browse of 80 took 19.240 ms with zero evaluation reads. Two identical four-row evaluations caused four reads total. Cancellation on read five stopped further work. An explicit achievement query found the only match at the end with 1,000 cumulative reads. These timings do not characterize a real compressed archive.

In packaged Electron, Finish setup through the interactive mixed header took 871 ms. Scrolling to #85 took 73 ms and retained 80 installed and at most 80 collection rows. First-to-last keyboard move 66 ms, adjacent drag 93 ms, block 64 ms, filtered sort 129 ms, explicit multi-add 87 ms, filtered removal 150 ms, full header 109 ms, undo 75 ms. Edge drag to #240 took 2,068 ms including deliberate scrolling, drop and projection. These include Playwright input and observed UI or store polling. Task 29 multi-add/removal measured 102/123 ms. Task 30 drag/block/jump/sort measured 104/77/65/112 ms. Individual samples vary.

A separate disposable stdio pass-through counted calls without changing the product. A first harness launch used an incorrect relative executable path and timed out before onboarding. After fixing the harness, the same integrated test passed before and after coalescing transient library changes. Foreground installed reads fell from 73 to 34 for the same 35 edits. Final sample over 10.25 seconds included 63 collection reads, five evaluation requests and one cancellation. The first 13 visible installed rows used four batches. During edge scrolling the engine received eight collection reads at offsets 24 through 192 over 1.35 seconds, then one move. Temporary loss of the binding keeps the last query revision without authorizing a checkbox. The ordinary packaged test also passed without instrumentation.

## Independent review

Irony Astra v2 Auditor independently inspected the reference and exercised a separate Windows profile. An 83-match toggle was reversible once. A mixed sequence involving duplicate uncheck, move, descending sort, removal and two header changes passed six undo, redo and undo steps with full slot equality. The auditor confirmed no-op redo preservation, divergent edit invalidation, filter/game/collection ABA rejection, history reset, foreign identity refusal, failed undo on read-only storage without cursor change, lock refusal and unchanged ownership. ExpectedSourceMissing persisting after recheck matched the documented safety policy.

Resolved findings include invalid rows entering a selection, cross-window Shift truncation, membership-only engines losing removal, an anchor surviving filter ABA, the rejected 81st row replacing an anchor and a delayed evaluation superseding foreground work. Final checks on those corrections were static. The held-browse coordinator test verifies that evaluation cannot cancel the request. The independent probe did not exercise the packaged desktop. Desktop results above are lead-run.

## Owner QA and tracker handoff

Use Start-IronyQA.ps1 in the frontend root with a disposable unlocked profile. Its Release engine was rebuilt. No QA script or owner data changes were needed.

1. Choose an active game and verify automatic discovery, Refresh, long names, resizing and continuous scrolling in both panes. Verify pending achievement values settle. Test a translated filter.
2. Select rows with Ctrl and Shift, then check one directly. Verify membership at the end of the right list and after scrolling back. Remove one of two equal occurrences on the right, then clear the installed check to remove remaining matches.
3. Filter to a mixed group larger than 80, toggle the header twice, then undo once. Check matches outside the current window and unrelated virtual entries. Try selected:yes and selected:no.
4. Drag near an edge until the original row leaves the window. Try Escape, then repeat and release. Edit the numeric position. Use Ctrl+arrows and Ctrl+Shift+arrows, including under search. Verify focus follows the occurrence. Click Load order for ↑ and ↓, then make a custom order with no arrow. Shift+click requests descending directly.
5. Interleave checkboxes, moves and sorting. Undo and redo with the toolbar and Ctrl+Z/Y. In a search input verify text editing instead. Undo and make a different change to invalidate redo. Inspect another collection without activation. Switch active collection and verify history clears. Restart to verify persisted order and empty runtime history.

Recommendations for owner and Master Chat, with tracker state unchanged.

* #61 accept this profile-only membership, lifecycle and ordering milestone. Keep the parent for separate remaining workflows.
* #89 accept continuous windows, bounded row retention and cross-window drop for the tested desktop. The 80 limit is for explicit gestures, not scrolling or full-filter edits.
* #94 accept direct checkboxes and shared history in this scope. Review the installed duplicate decision and toolbar versus legacy menu in owner QA.
* #95 accept the complete eligible-filter header. Invalid rows are excluded deliberately.
* #82 accept viewport deferral and cache behavior. Keep broader performance qualification open for real large archives, latency of individual reads and explicit full filters. No claim of parallel archive processing or hard deadlines within IO.
