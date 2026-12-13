# Task 27 · Guarded collection selection

Windows x64. Engine v2 3cc9559f70439762fbbcffd0ffdb55a82f57c9aa and frontend develop acc2cff08fcb1ccadd6888043cba8b6ae1c333f9 began clean at their remote tips. Frontend main 7c9fb647333fe16219045e6e8071d8c47b7f0763 stayed untouched. See [Task 26](task-26-validation.md), [26.1](task-26-1-validation.md), [selection RPC](ipc-protocol.md#stored-collection-selection) and [implementation policy](../../AGENTS.md#v2-implementation-freedom-and-review).

## Behavior and ownership

Compared with v1 f92030e52d34e0b1e4742d9697f39892ef0db08e. Source references below are relative to src/IronyModManager/ViewModels/Controls there. ModBaseService.GetAllModCollectionsInternal uses the selected game type and a stable natural name sort. ModCollectionService.Get and Delete find a case-insensitive name in that game. The active signal lives on each stored row. CollectionModsControlViewModel.cs 1590 and 1783 use the first flagged collection. Changing the picker triggers HandleModCollectionChange (1647). Reconciliation checks CanReconcile (1249), restores mods and state, updates patch context and can save the selection (1323). SaveSelectedCollection (2442–2474) rebuilds ordered descriptors, paths and optional metadata. Ordinary Save checks the safety lock and clears other same-game flags when saving a selected collection. The explicit membership route has different authorization. Historical availability therefore depends on reconciliation and safety state, with no separate durable selector. UI refresh, selection notifications, edit history and patch work do not constitute a storage transaction.

V2 inspection never persists. An empty catalog has no target. Unset and multiply flagged catalogs retain their stored flags until an explicit selection. A unique active target is unchanged. Selecting any other reviewed target sets exactly that row and clears only other flags in the same game, including when resolving ambiguity. Repeated names use the existing scoped collision keys and stable order within the reviewed revision. No repair by name fallback, no default creation. #52 can resolve startup intent through this same Application boundary after qualifying a unique target. No startup routing was added.

GameWorkspace owns the game, selection lock, library and projection, so selection stays there. ModCollectionService owns the detached update and verifies the reviewed ordered names and selected bits against the current game. Its internal target index is derived by C# alone. The sole commit is successful replacement via SetModCollections following PendingRequest.BeginCommit. Failure restores committed storage and preserves the reviewed revision for retry. A changed write advances the library GUID, preserving installed data and the resolved projection. No selection journal. This relies on exclusive engine profile ownership and FIFO execution. External concurrent store modification is unsupported.

| State | Explicit stored selection |
| --- | --- |
| Current, cached, unscanned, missing, or recovered under lock | Allowed with valid game and reviewed library. No use of scan membership and no lock release. |
| Wrong connection, workspace, game, stamp, prior active ID, revision or unknown target | Reject. Refresh stale context. |
| Duplicate submission, conflicting operation or uncertain previous write | Block. Observe the qualified session or restart if unresolved. |
| No matching selection capability | Qualified collection browsing remains available. Catalog mismatch keeps the existing restrictions. |
| Apply, patch, descriptor, membership or order writes | No new authority. |

Main remembers one reviewed identity, retires superseded reads and checks both capability descriptions. React freezes conflicting interactions during activation and presents last confirmed state. Search, sort, inspection, window and membership survive a flag change. On a lost reply one bounded FIFO read checks either the original state or a new revision with the intended active ID. This is observation rather than proof of authorship. Further display reads do not replay writes. Connection retirement invalidates pending authority. A lost reconciliation offers controlled restart. No synchronous filesystem call is forcibly interrupted.

## Future lifecycle risks

| Historical operation | First irreversible effect and later failure | Required recovery before retry |
| --- | --- | --- |
| Create or select through Save | List replacement can include active flags and reordered rows. Subsequent refresh or notification can fail with the row present. | Read scoped contents and active flags. Validate name conflicts before any new save. |
| Rename, AddNewCollectionControlViewModel.cs 152–161 and CollectionModsControlViewModel.cs 1692 | Successful Delete can leave the original missing if Save fails. A failed Delete whose result is ignored can leave both. Patch rename occurs separately after the new row exists. | Replace both profile changes in one list setter. Inspect both names and patch trees. Avoid blind rename or overwrite. |
| Duplicate, ModifyCollectionControlViewModel.cs 468–474 | Save commits the copy before patch copy. Patch failure can leave a selected copy with incomplete files. | Check profile, destination and patch completeness independently. Resume only missing effects. |
| Delete, CollectionModsControlViewModel.cs 2396–2427 | Profile removal precedes patch invalidation, cleanup and optional merged mod removal. Missing row does not establish cleanup. | Inspect row, patch, generated files and selection. Keep cleanup authorization and paths explicit. |
| Merge and compress, ModifyCollectionControlViewModel.cs 550–567, 656–678 | Patch cleanup can precede failed generation. Generated files may survive a failed delete or save. The compressed path also installs mods between delete and save. | Validate outputs and ownership, reconcile files independently, and replace the profile row once. Never rerun generation solely because a reply is absent. |
| Membership, order, patch toggle and history | Rebuilding the list writes all metadata. Separate state, patch or launcher effects can fail later. | Verify exact occurrence order, prior state, relevant scan and lock. Record undo only for confirmed domain transitions. Keep presentation order transient. |

No CRUD, reconciliation writes, history, file operations or patch commands were added. Profile readback alone cannot establish external effects or distinguish competing actors.

## Representation recommendation

History in Models/ModCollection.cs includes abffe464 (names), 8a0834e4 (IDs) and 40656e50 (paths). The original Mods list and incremental ModNames (1.2), ModIds (1.22) and ModPaths (1.24) preserve compatibility. Selection needs no schema change. Before editable order, model an ordered occurrence per descriptor in Application with optional name, path and Steam/Paradox IDs, retaining duplicates, virtual references and positional nulls. Keep absent, misaligned and surplus metadata separately for lossless round trips. Do not assign orphan slots to a different occurrence. Bind edit identities to the reviewed revision or adopt stable IDs if history needs them. Structured persistence may simplify edits but adds field names, object allocations and migration work. Measure it with representative load orders before changing storage. Any future schema transition needs versioned readers for v1 and existing v2, isolated staged conversion, lossless verification, retained originals and external import/export adapters. Escalate irreversible transforms.

## Verification

GameWorkspaceProfileTests covers zero, one and several selected flags, case collisions, cancellation at admission, cancellation signalled inside admission, unchanged no-admission, two actual failed replacements, identical retry, restart, four collections of 551 occurrences with short optional lists, null slots, patch state and another game's active row. A warmed A-B-A through the older internal SelectGame reached the test's forbidden commit callback before the fix. Cold defaults initially hid this because the effective settings changed. Both game paths now retire the library. Tests also challenge a foreign same-name key and a launcher change observed only by workspace inspection. Application cancellation callbacks isolate the boundary. They do not measure transport scheduling.

Release single-run measurements with 0/1/2 originally selected game rows, respectively, in milliseconds. Changed 5.23/7.31/4.04, including 4.32/5.39/3.35 from commit admission through return. Current-thread allocations 943736/471368/471784 bytes. Unchanged 0.49/1.14/0.52 and 44464 bytes each. The tail includes the setter and publication of in-memory state. These are warm fixture observations after fault injection, without a disk-only timer, SLA or whole-process memory claim. Changed saves map and serialize profile data once through the normal setter. Unchanged skips that work. Game list, discovery, snapshot and installed observations with a live catalog recompute the small game context stamp using the current game catalog. No scan or achievement evaluation is part of selection.

The Headless process fixture removes each required parameter and checks -32602, changes selection on the escaped catalog, rereads with the same scan and rejects replay. The real published-host integration drops the first two command replies before correlation and advances client timers. The first is a blocked file replacement, the second is committed. Both reconcile and restart restores the latter. Coordinator tests inject overlap, delayed completion, stale intent and connection, cancellation, disconnect, shutdown and failed readback. Renderer tests use a held bridge only after real restart to exercise the unresolved UI.

Packaged Electron migrates an isolated legacy fixture, caches the installed scan, changes inspection, filters repeated members and activates by keyboard under lock. The test compares persisted items including aliases, configuration and preferences, accounting for IsSelected, InternalStorageDateId and first-save materialization of GameSettings and ModAliases interface type tags. Legacy source, descriptor and launcher sentinels remain intact. A second process restores Core. A Task 26 executable with matched catalogs can browse without an activation button.

## Independent review

Irony Astra v2 Auditor reported two findings before acceptance. A launcher A–B–A observed through mods.discover left an old selection eligible to commit. A separate local regression demonstrated the equivalent games.list path. Both Application controls returned unchanged for a stale no-op before the correction. The actual auditor write survived restart. Both paths now evaluate the catalog under the retained root, even though installed scan freshness is independent. The second finding was acceptance of all-zero GUIDs in desktop collection request and page validation. A single nonempty GUID predicate now covers selection, pages and reconciliation.

On the revised published host the auditor observed Beta through discovery and then stale with the original profile bytes after returning to Alpha. The game list control also rejected stale intent. Fresh selection remained eligible after same-context listing and discovery, and replay was rejected. The auditor independently confirmed valid input and rejection of empty GUIDs. Earlier independent checks included three identical names, two active flags, selecting the second occurrence while locked, a separate game, unchanged suppression, restart, three packaged tests and ten focused Vitest/integration cases. Those independent packaged checks preceded the two corrections. The lead reran the full suites after them. Independent disposition GREEN for owner review. No commit authorization is implied.

## Windows validation record

Full solution builds used `dotnet build IronyModManager.sln -c <configuration> -p:Platform=x64 -m:1 --disable-build-servers -p:UseSharedCompilation=false -p:UsedAvaloniaProducts=`. Test projects ran individually with dotnet test, --no-build, --no-restore and detailed console logging. Release publish used the Headless project and the same worker controls. Used cmd/run-tools.bat, npm run localization:sync and localization:check against the engine checkout. Seven catalogs now expose 699 typed keys at `5d140abd9edfde985377b7505a7a27b935227271a404d2d75916d681e9d91238`.

Frontend tests used a disposable checkout with current files overlaid, isolated fixtures, npm run build, npm test and npm run test:smoke. Checked the actual packaged app.asar for collections.select, the catalog revision and version 0.1.19-alpha. Engine 2.0.26-alpha+3cc9559f70. Controls use the previous engine with refreshed catalogs, reconstructed earlier RPC surfaces (b845fa40, c7c4515a, 14d7c040, fd94a0bb and 167c994c), an unsupported version fixture and a mismatched catalog. They establish capability behavior for those fixtures, not every distribution combination. Typecheck, lint, formatting and catalog drift checks passed.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application Release | 54 | 0 | 0 |
| Application Debug | 54 | 0 | 0 |
| Headless Release | 99 | 0 | 0 |
| Headless Debug | 99 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Vitest with published hosts | 96 | 0 | 0 |
| Packaged Playwright | 32 | 0 | 0 |
| Total | 1138 | 0 | 1 |

The existing Stellaris_Performance_profiling probe remains skipped. The published-host tests are included in Vitest. Earlier focused runs, fixture development and independent checks are excluded from totals. Initial smoke expected the old bridge inventory. Its exact allowlist now includes the one new operation. The cached search fixture uses resolved Alpha at positions 1 and 3 because short historical metadata is not positionally aligned. The lost-response interceptor drops exactly two frames, since removing a spy alone does not detach a previously registered listener. Temporary historical builds required the repository's prepared localization generator and public identity resource. No production trust checks were changed.

## Owner QA and next steps

Use the unchanged Start-IronyQA.ps1 in the frontend root with an intended QA profile. The local Release Headless, Application, Services and Services.Common DLLs and seven locale files were compared byte-for-byte to the published pair. Choose a game with at least two saved collections. Inspect another name, check the unchanged active label and use the information button for both full names. Filter or sort. Press Make active with Enter. Verify the active label and star, retained search, original member positions and unchanged lock. Restart and verify the same active collection. This explicit action writes the QA profile. See frontend out/task27-review/selection-before.png and selection-after.png.

Keep #89 independent of persistent identity. Before membership/order editing, characterize write eligibility, exact occurrence preconditions, lock handling and recovery. Separate profile-only CRUD from patch and filesystem effects. #82 remains separate. No broader mutation approval follows from this work. No Linux or macOS run, power-loss simulation, persistent receipt or transactional file coordination. A context that changes and changes back between all observations cannot be detected.
