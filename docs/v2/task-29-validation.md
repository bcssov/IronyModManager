# Task 29 · Guarded collection membership

Windows x64 development qualification on the schema 4 reconciliation baseline. Engine v2 4413aa9f3959d789cc539ce4d801b77f48e9dac1, frontend develop 777628a40f4af9f557b1b1fc5d953cbaf5a9f1b2. All profiles, legacy sources and game trees for integration were disposable.

## Behavioral reference and decisions

The v1 reference f92030e5 and compatibility branch 8d0b86c1 inform CO-03 and CO-04. In the latter, CollectionModsControlViewModel lines 2706–2755 toggle an object and append new selections. Lines 869–892 use equivalent identities and can remove all matches. ModService lines 1389–1415 compare descriptor or full path. The earlier CollectionModMembership virtual removal also operates on equivalent identities. We preserve deliberate inclusion and ordered appends. Removal in this slice always addresses a reviewed occurrence. The ordinary guarded save is the safety precedent. There is no exceptional writable recovery under #84.

* See [IPC](ipc-protocol.md) and [persistence](profile-persistence.md). One command contains 1–80 explicit selections. Add uses installed IDs in selection order. Remove uses original one-based positions scoped by the active collection and revision. The renderer clears pending selections when their review changes. Filters and sorting never supply mutation identities.
* Application coordinates a current scan and projection through service contracts. Services recheck the selected stored row, game and lock, including the unchanged path. A descriptor match takes precedence over aligned path fallback. The resolved inclusion set drives duplicate suppression and indicators. Distinct resolved descriptors can share a path. Unavailable occurrences can be removed under the ordinary guards. An absent scan permits reviewed removal only.
* A changed operation admits one profile setter. No patch work, claim or ownership transition occurs. Short historical metadata columns stay short. Appends extend only representable prefixes, before any metadata-only tail. The projection is rebuilt because a removal may realign a column. No second stored shape, per-member IDs or schema migration are required.
* Electron checks the capability, reviewed window and response correlation. The engine retains the existing bounded result for an ordered request. A lost reply permits one FIFO readback on the same connection. No automatic replay. An unresolved result blocks conflicting work. Older engines retain their supported controls.

## Evidence

| Windows suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application Release | 69 | 0 | 0 |
| Headless Release | 109 | 0 | 0 |
| Services Release | 659 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Vitest with published engine | 99 | 0 | 4 |
| Packaged Electron Playwright | 23 | 0 | 11 |
| Total | 1026 | 0 | 16 |

Counts exclude repeated targeted tests. The complete Headless pass preceded the final change to recheck the no-op path. The membership RPC case was repeated after that change. Application includes the project dependency guard and persisted membership tests. The same final Windows engine (2.0.29-alpha+4413aa9f39, uncommitted changes) ran the frontend checks. Published Irony DLLs matched the local Release output used for QA. Typecheck, lint, formatting and catalog drift checks passed. Skipped configurations are outside this run, including alternate engine binaries. Capability fallback and lost replies have controlled client tests.

Application and process tests cover duplicate occurrences, sparse columns, source and collection changes, cancellation, failure isolation, FIFO result correlation, unchanged profile bytes and restart. The packaged test checks off-page inclusion, keyboard selection, filtered removal, a remaining duplicate, inactive inspection and lifecycle selection reset.

The localization generator and frontend catalog check cover seven languages and 735 typed keys. Revision f9849699bb15a8c1e5bb8687912f366df38b9143c19a2e71c235b634be32b688.

## Measurement

Single samples on a disposable Release profile with 551 installed mods and 551 starting occurrences. Stopwatch around the synchronous workspace edit, current-thread allocated bytes, and observed ModCollection property changes as setter counts. These counts do not measure OS writes.

| Edit | ms | Allocated bytes | Setters |
| --- | ---: | ---: | ---: |
| Add one | 8.124 | 1,169,928 | 1 |
| Add existing | 6.174 | 790,520 | 0 |
| Add three including one existing | 8.997 | 1,175,016 | 1 |
| Remove one | 4.928 | 657,512 | 1 |
| Remove two | 4.721 | 656,712 | 1 |

Packaged Electron with a published Release engine and a separate 551-row fixture took 102 ms for multi-add through visible off-page membership correlation and 123 ms for multi-remove through filtered refresh. These are elapsed Playwright interactions including command, projection and rendering. They do not isolate rendering or measure retained memory. Addition can traverse the installed scan. The edit reuses existing scan data and does not trigger discovery.

## Independent review

Irony Astra v2 Auditor tested an isolated earlier review publish. Observed game and membership A–B–A changes invalidated old commands. Repeated positions, mixed payloads and 81 positions failed validation. Unknown IDs, lock refusal and a read-only persistence failure preserved profile bytes. The auditor also exercised an empty descriptor list with a metadata tail, restart, ownership preservation and FIFO readback after ignoring a reply. This simulated loss did not disconnect the process.

The auditor identified a P2 where selected removal positions survived Duplicate or Create. The renderer now scopes removal by revision and inspected ID and clears the selection across lifecycle transitions. The final packaged test verifies both transitions. The auditor confirmed the fix, shared edit/result validation and the final no-op checks statically. No outstanding blocker in reviewed scope. This is not Linux or macOS qualification.

## Owner QA

1. Use Start-IronyQA.ps1 with the matching Release engine and an unlocked disposable active collection. Discover installed mods. Check two absent rows in reverse visible order, using Space for one selection. Add once. Check the append order, marks on the left and persistence after restart.
2. Filter the right panel to repeated entries. Remove one occurrence. Confirm its sibling remains and the left indicator stays set. Remove two explicit occurrences including an unavailable one and clear the filter to check the untouched order.
3. Mark a removal and duplicate the collection. Confirm no prior row is checked. Repeat with Create. Inspect an inactive collection and verify membership editing is unavailable. A locked or cached workspace must also prevent edits.
