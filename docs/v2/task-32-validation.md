# Task 32 · Collection header Deselect All

## Baseline and scope

Clean v2 at 6c76d6cd4c0b00a9c8693d91a6d5ca40a2b0e101 and frontend develop at 89d9638158b666bf04aeea8327621beea85e992b matched their remote branches. Frontend run 49193912702 succeeded for that exact SHA. [Task 31](task-31-validation.md) recorded 1,048 passes and 16 skips. Seven catalogs started at 750 keys, 9a0f57be3b4c96b5ec0db9f5ceb4218702dd8dc33fb1a172ff35d1687afd9263.

## V1 evidence

Source revision 8d0b86c1636a666da243e4a04229e2e525967e85. View paths below are relative to src/IronyModManager/Views/Controls. VM and helper paths are relative to src/IronyModManager/ViewModels/Controls.

* CollectionModsControlView.xaml 94–95 binds AllowModSelection, AllModsEnabled and EnableAllCommand. Line 127 binds a separate row checkbox. ModHolderControlViewModel.cs 740–742 and 812–822 gates interaction. CollectionModsControlViewModel.cs 2780–2783 requires at least one real member and all real members selected. Virtual members do not make a mixed collection indeterminate. Empty and virtual-only collections are unchecked.
* Despite the command name, CollectionModsControlViewModel.cs 1994–2003 only clears. It invokes CollectionModMembership.cs 78–85 over SelectedMods, sets IsSelected false for every nonvirtual item and retains every virtual occurrence in order. Search at 1903–1965 navigates without limiting the command. Neither the focused row nor the highlighted set defines the affected members. The command skips an empty list. A virtual-only list can reach the old save call. V2 disables both cases and suppresses unchanged writes.
* src/IronyModManager.Services/ModService.cs 632–688 resolves each stored occurrence by descriptor or aligned path and sets a resolved member selected. Unresolved slots become virtual. There is no IsValid check in DisableAllRealMods. The owner explicitly confirmed that uniquely resolved invalid descriptors are removed too. Unresolved and ambiguous members stay virtual under the v2 resolver. Repeated occurrences of the same uniquely resolved descriptor all leave together.
* VM 2539–2564 calls ordinary Save. src/IronyModManager.Services/ModCollectionService.cs 609–616 refuses a game safety lock. VM 2634–2666 updates order, records a changed preimage once and clears redo. VM 2223–2274 and 2835–2859 cover shared history and shortcuts. No dedicated header hotkey was found. The native checkbox supports Space. The historical patch invalidation side effect is outside this profile-only operation.

## V2 interaction and authority

| Control | Scope and effect |
| --- | --- |
| Installed header | Toggle eligible matches from the reviewed installed filter. |
| Collection header | Directly deselect all nonvirtual occurrences across the active collection, including hidden rows. No confirmation, inverse select-all mode or per-row loop. |
| Membership checkbox | Installed identity on the left. Exact occurrence or explicit occurrence group on the right. |
| Row selection | Highlight, Ctrl and Shift alone do not mutate membership. A highlighted subset cannot narrow either header. |

See the [IPC contract](ipc-protocol.md#collection-header-deselect-all), [workflow](application-workflow-architecture.md#collection-header-scope) and [parity matrix](functional-parity-matrix.md#co-03). Main requires the qualified capability, reviewed active target, matching workspace, game, stamp, scan and revision. The renderer uses authoritative eligibility, keeps the header even for zero search results and disables it when unavailable or pending. A legacy engine never receives the new command.

Application checks the current locked workspace context and full projection. The unique included set gives constant-time eligibility. Every resolved occurrence contributes its own canonical position to the removal. Services verifies the stored preimage, subtracts those complete slots and preserves surviving order, field masks, nulls and any metadata tail. A subsequence of valid schema 4 field prefixes remains representable. No physical work, ownership conversion, migration or new storage type. Final context, safety and cancellation checks precede unchanged return or BeginCommit and a single setter. Confirmed change alone advances shared history. Undo restores the original slices, redo restores the accepted result and a fresh effective edit clears redo. On uncertainty, use one correlated result lookup without replay.

## Evidence

* Application uses isolated real stores for zero, one and 551 members. The large case mixes repeated real references, an invalid descriptor, two missing occurrences with different metadata and an extra metadata-only slot. Queries show one row or no matches. Tests compare stored slots, receipt, identities, patch sentinel, writes, shared history, stale scan, cancellation and reopen. A separate integrated test covers failed writes, activation ABA and game lock. A lock transition expires the original scan. The new locked projection disables the action.
* Headless process coverage exercises edit and lookup, malformed subsets and zero scan, changed, substituted scan, stale replay, redo invalidation and unchanged after clearing. Main tests cover an older interactive engine, deferred replies, lost readback, failure and cancellation. Simulated transport failures do not establish profile persistence.
* Packaged Electron on Windows x64 used the published 2.0.32-alpha+6c76d6cd4c engine with working changes. With 1,098 members and no matching search rows, Space removed 551 resolved occurrences. All 547 missing members survived in exact order. The installed header and row checks refreshed. Undo restored the entire saved sequence in one step and redo reproduced the filtered-out removal. Blank collection disabled the header.
* Irony Astra v2 Auditor independently passed the Windows host probe. A separate 88-member profile removed 87 real rows with zero visible hits. Mixed missing, invalid, duplicate, ambiguous-path and real references retained precisely the two missing and one ambiguous slots. Invalid-only became empty. Sparse metadata, other collections, ownership, marker, receipt and collectionCommit were preserved. The auditor also checked undo/redo, no-op bytes, five malformed requests, scan and context ABA, inactive inspection, lock, failed persistence, actual cancellation, exact lookup and process termination after commit before consuming the response. On restart the profile was correct, lookup unconfirmed and replay stale. Frontend and layering review was static. No open P1 or P2 in the reviewed scope.

## Measurements

Single Release samples from the 551-occurrence test using elapsed command time, current-thread allocated bytes and ModCollection property change events. Rendering and readback are separate.

| Operation | ms | Allocated bytes | Setters |
| --- | ---: | ---: | ---: |
| Clear 549 resolved occurrences | 3.981 | 351,864 | 1 |
| Repeat without applicable members | 1.606 | 197,336 | 0 |
| Undo | 5.242 | 567,048 | 1 |
| Redo | 6.349 | 325,152 | 1 |

The unchanged tail is shared. The delta retains 551 before and two after references, 4,424 bytes of array payload on x64 by calculation. This excludes array headers, member objects and the rest of the process. Task 31 measured 15.533 ms and 1,731,808 allocated bytes clearing its installed filter with 1,101 starting slots. Different initial data and resolution work preclude a speedup claim.

Packaged run including IPC and visible refresh, measured from the Playwright gesture in milliseconds. Task32 clear ms 63, Task32 undo ms 57, Task32 redo ms 56. Task 31 measured 109 ms to add the installed filter and 75 ms for undo. Individual timings include automation and are not performance targets.

## Regression results

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application Release | 75 | 0 | 0 |
| Headless Release | 109 | 0 | 0 |
| Services Release | 659 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Vitest | 124 | 0 | 4 |
| Packaged Electron | 23 | 0 | 11 |
| Total | 1057 | 0 | 16 |

One run per suite. Targeted reruns and auditor experiments excluded. The initial focused fixture needed its locale initialized. The first lock assertion was corrected to expect expiration before a new locked scan. The profiling test and optional alternate binary fixtures remain skipped. Typecheck, lint, formatting and localization verification passed. Seven languages, 751 typed keys, revision 7be758e2ad846a6f1db32a8903d92c5e1f5bc59224b8123ce81cb13dd570cd09.

## Owner QA and scope

Run Start-IronyQA.ps1 with a disposable unlocked active collection. Try a collection with repeated real slots, unresolved references and an invalid installed descriptor.

1. Highlight rows without changing membership. Check the right header remains checked. Filter to zero hits. The right header must still work.
2. Press Space on the right header or click it. Expect one update, no confirmation and the original search. Clear the search to inspect surviving virtual members. Verify the left checks and the now disabled right header.
3. Undo once to restore all occurrences in order. Redo once. Undo again, make a different change and verify redo clears. Restart to verify only the saved result persists.
4. Check an empty, inactive or locked collection. Header editing must be unavailable. Verify the installed header continues to act only on its own eligible matches.

Recommend accepting #96 and the right-header interaction under #61 for the tested Windows pair. Other #61 workflows remain independent. No tracker changes. Linux and macOS runtime qualification, alternate binary fixture combinations and actual power-loss tests remain outside this evidence.
