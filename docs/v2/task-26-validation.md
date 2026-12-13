# Task 26 · Collection inspection and dual-panel validation

This records the initial Task 26 run. See [Task 26.1](task-26-1-validation.md) for the subsequent audit fixes, revised catalog, wire measurements and current validation.

## Review scope

Engine v2 b845fa406eaeaf41b276af89388007986f47e3ba and frontend develop b3a37cc50fb986ac5daf0391fa8f6d8b1af92b8a started clean at their respective remote tips with no divergence. Task 25 game transitions remain enabled. The Steam launch shortcut and new URI configuration stay removed, existing stored values remain readable and Workshop discovery stays with the engine. Verified seven catalogs at 664 keys, revision 76c309501aa728f87483f843bfea4fe3c867112805f2b8f05211448188c72974. Generated 24 additional localized keys using the existing C# generator and frontend localization sync. Final seven catalogs and 688 typed keys agree at 60d409e9cf330e2115ff14c4eb4ceb2f722cab903494d9b285eb50f904a30643.

The [application contract](application-layer.md#collection-reads), [RPC limits](ipc-protocol.md#collection-pages) and [historical lists](profile-persistence.md#reading-historical-collections) describe the implementation. No schema change, new store or collection mutation method. Headless dispatches the optional read. Application owns the library, projection and revision. Services share resolution and search. Main validates and bounds the new desktop operation. Preload exposes it by name. React owns transient navigation only. See frontend docs/architecture.md for fallback and presentation.

## Behavioral evidence for #45 and #61

At v1 f92030e52d34e0b1e4742d9697f39892ef0db08e, paths under src:

- IronyModManager.Services/ModBaseService.cs around 572 and ModCollectionService.cs 325–349 scope by exact selected game type and look up a collection name ignoring case. Catalog order follows the service. IronyModManager/ViewModels/Controls/CollectionModsControlViewModel.cs around 1028, 1118 and 1589 uses stored selection and separates presentation order from saved order. A dangling standalone active ID is not a storage state. The new read refuses to guess between multiple selected flags or invent one for an unset game.
- ModService.cs 672–735 resolves descriptors, then aligned paths, selects the first match and changes IsSelected on installed models. Virtual rows keep position, alias, available source and name metadata. The new service inspection path shares resolution, leaves installed flags alone and represents conflicting matches explicitly. GameWorkspaceProfileTests compares both paths on the same rename and ambiguous inputs. Existing virtual rows cannot satisfy installed identity. No reconciliation coordinator runs. Separate historical arrays support older profiles without parallel metadata. Regression cases cover absent arrays, wrong lengths, null slots and repeated descriptors.
- ModCollectionService.cs 143–160 and 509–560 replace the collection list once per delete or save. Selection can clear other flags in the same setter. Save checks the lock. SaveExplicitMembershipChange takes a separate path without that gate. CollectionModsControlViewModel.cs 2465–2466 chooses between them. Do not expose a blanket bypass. AddNewCollectionControlViewModel.cs 158–161 and ModifyCollectionControlViewModel.cs 565–567 and 675–678 show delete before save. A failed second operation can leave deletion committed. Related files, patch operations, preference saves and descriptor synchronization have distinct boundaries.

## Windows x64 checks

Solution builds in Release and Debug used x64, -m:1, --disable-build-servers and -p:UseSharedCompilation=false. Both produced zero warnings and errors. Ran dotnet test per project, with Headless process coverage from the solution builds and explicit project builds for Application, Services, Storage and Localization. Git-versioned published Windows Headless 2.0.25-alpha+b845fa406e and packaged frontend 0.1.18-alpha used RPC 1.0. The frontend verification checkout used the same Git baseline and overlaid working files. The paired test variables are in the frontend README. Historical capability controls are isolated builds with matching catalogs, not qualification of arbitrary released binaries.

Ran npm run typecheck, lint, format:check, localization:check against the engine, build, test, test:engine and test:smoke. All final checks passed. Totals count executions, including deliberate repeats across configurations and binaries. Services skips its existing Stellaris_Performance_profiling probe. Coordinator stderr about failed shutdown comes from the deliberate refusal-to-exit test. No test-owned hosts remained.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| HeadlessRelease | 98 | 0 | 0 |
| HeadlessDebug | 98 | 0 | 0 |
| ApplicationRelease | 44 | 0 | 0 |
| ApplicationDebug | 44 | 0 | 0 |
| ServicesRelease | 637 | 0 | 1 |
| StorageRelease | 28 | 0 | 0 |
| LocalizationRelease | 39 | 0 | 0 |
| Vitest | 88 | 0 | 0 |
| Published engine integration | 4 | 0 | 0 |
| Packaged Electron | 30 | 0 | 0 |
| Local QA integration | 21 | 0 | 0 |
| Local QA packaged collections | 1 | 0 | 0 |
| Total | 1132 | 0 | 1 |

- Application compared all 551 descriptors and positions across seven windows, repeated sorted pages with deterministic equal-name ties, inspected empty and same-name cross-game collections, handled 82 catalog entries with conflicting names and flags, and bounded an escaped long-label DTO (excluding the RPC envelope) below 1 MiB. Alias search returned position 521. Wrong game, stale library, replaced scan, invalid window, unknown collection and cancellation did not alter the profile.
- Published integration held actual replies across deadline, explicit retry, cancellation, supersession, new discovery, game change, disconnect and reconnection. Verified drained local correlation and late-response retirement. Packaged coverage includes restart, restricted catalogs, earlier workspace surfaces and a Task 25 host retaining game controls without the collection capability.
- Packaged collections.smoke.ts imported a disposable legacy store with 128 installed descriptors, 551 references, duplicates, missing members, an alias and a patch flag. Tested unverified, current, cached and rechecked-but-locked states. Membership at 551 was marked even during an unrelated filter. English parser clauses, keyboard paging, presentation sort, inactive and empty inspection preserved the stored active collection. Compared profile bytes after reads and after source recovery. Checked the original legacy text and recursive SHA-256 over fixture paths and bytes including launcher and patch sentinels. Restart restored the persisted collection. Separate locale changes and the authorized HOI4 transition followed the byte comparisons. No whole-profile equality claim across those writes.
- The script Start-IronyQA.ps1 points at src/IronyModManager.Headless/bin/Release/net10.0/IronyModManager.Headless.exe in the engine checkout. Rebuilt it, ran the 21 preference and engine integration cases and the packaged migrated collection scenario with this exact local executable. Script and owner manual-qa data were left alone. Use the existing script unchanged. Test profiles, Steam, game, diagnostics and desktop roots were disposable.
- During development an isolated parser fixture needed operator registration, keyboard traversal needed correction and a coordinator check initially referenced the wrong authority property. Typecheck and the packaged post-discovery assertion caught the latter. The corrected checks use discovery.authoritative. Final results above exclude exploratory runs.

## Density and costs

Actual packaged captures in frontend out/task26-review, outside Git. Fully visible installed / member rows, measured against viewport and list bounds:

| Capture | Content size or condition | Rows |
| --- | --- | --- |
| dual-1440 | 2560×1440 dark | 38 / 38 |
| dual-light | 1920×1080 light | 26 / 26 |
| dual-720 | 1280×720 dark | 14 / 14 |
| dual-small | 800×520 | 6 / 6 |
| dual-max | maximized on test desktop | 36 / 36 |
| dual-scaled | 1280×720 with 125% root font | 9 / 9 |
| dual-cache | cached warning | 13 / 13 |

Additional captures cover search, inspection, empty, German and game transition. This is measured layout and manual screenshot review, not cross-platform or assistive technology certification.

One instrumented Release Application run with 551 occurrences, two references to one installed model and 549 placeholders measured 35.89 ms and 4,460,344 calling-thread allocated bytes to correlate and project the first window, 19.38 ms for alias search, 2.19 ms for name ordering, 0.06 ms and 14,361 bytes for JSON serialization of the sorted page. Synthetic, warm process, no process-tree memory or Conflict Solver comparison. A new resolution builds temporary lookup tables and virtual models. Further windows reuse the projection. Each read checks game context and safety. An explicit achievement predicate can synchronously evaluate matching eligible mods through the installed cache. Ordinary collection display does not trigger it. Unevaluated and attempted states do not equal explicit incompatibility. Negation follows the service parser.

## Remaining gates

The full persisted sequence can be inspected with original positions and unavailable entries. Correlation is authoritative only for unique matches in a current authoritative scan. A recovered source can remain locked. Inspection IDs are usable read preconditions within their revision. They cannot alone authorize writes or track a rename across sessions. Task 27 needs explicit authorization, expected active game and selection, exact full collection key, current revision and position, descriptor verification against the relevant scan, operation-specific lock policy, last safe cancellation checkpoint, commit and partial-effect reporting, invalidation and authoritative reconciliation before retry.

No observed blocker for subsequent design review. Keep #61 open for durable selection, CRUD, membership, ordering, undo/redo and reconciliation. #82 owns lazy achievement work, #83 contextual operations and #84 writable recovery. The general mutation hold remains. No Linux or macOS execution, live profile testing or launcher/patch integration qualification.
