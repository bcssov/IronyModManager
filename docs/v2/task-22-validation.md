# Task 22 · Read-only workspace validation

## Decision and baseline

Read-only review candidate for #59, targeted parity evidence for #45. Audit requirement G has an engine-owned read projection. Durable transitions remain on hold. Both branches started clean and matched their remote heads with zero divergence after Task 21.

- Engine v2 at fd94a0bb581396cff94a3e68be71bfcba6a28f3f
- Frontend develop at 2d2499f9277edbf72477f9cfd90121bd80734565
- Seven matching baseline catalogs with 593 keys, revision 9d0effd86d7df411f93d96c24f905566481e1ae394e695af90e7568e91c2722f

## Behavioral reference and decisions

Pinned v1 f92030e52d34e0b1e4742d9697f39892ef0db08e. Source line references below refer to that tree under src.

- WS-01. IronyModManager.Services/Registrations/GameRegistration.cs 68–75 registers eight games. GameService.cs 161, 499 and 552 maps the stored type exactly, builds models ordered by type and saves on selection. IronyModManager/ViewModels/Controls/GameControlViewModel.cs 102 calls SetSelected. Preserve that distinction by inspecting detached models. Do not select and restore.
- WS-02. GameService.InitModel merges registration defaults and stored executable, launch arguments and directory overrides with game-specific fallback. Keep Steam launch and native path resolution in Services. Present effective status separately from saved row presence. No browse, validation for writes, launch or auto-configuration UI.
- WS-03. IronyModManager.Services/ModBaseService.cs 598–785 and IronyModManager.IO/Readers/DiskFileReader.cs 61, 172 own installed metadata, descriptor reading and source attribution. Steam and Paradox classification stays on the existing reader path. Workshop health summarizes configured paths. It is not a provider connectivity test. No live provider or installed game qualification.
- WS-04 and WS-05. ModService.cs 533–574, 689 and IronyModManager/ViewModels/Controls/InstalledModsControlViewModel.cs 583–706 show source checks, per-game results and stale binding protection. Reuse safety and cache semantics while keeping generated descriptor initialization disabled. Presentation follows the engine rather than synthesizing authority from row count.

The earlier Application API separated active readback, internal selection and full discovery. Joining those calls in React would mix generations and transfer an unbounded result. [One observation](application-layer.md#read-only-workspace-snapshot) instead carries scoped authority with an optional bounded preview. The [wire contract](ipc-protocol.md#optional-workspace-inspection) is additive. Normal selection reads still construct the service catalog. Only targeted inspections perform explicit health checks. Only requested eligible scans materialize installed mods. No new durable cache, polling, result history or per-row RPC. No throughput benchmark or filesystem transaction guarantee.

## Windows x64 evidence

Full solution builds in Release and Debug with x64, single MSBuild worker and build servers disabled produced zero warnings and errors. Project-specific dotnet test runs used the built outputs. Services owns changed model and discovery behavior. Storage protects profile semantics and Localization checks generated resources. Application and Headless cover both configurations including process, migration, onboarding and cancellation. Parser implementation and IO algorithms were unchanged.

Git-versioned Release Headless 2.0.21-alpha+fd94a0bb58 and packaged frontend 0.1.14-alpha used disposable profile, legacy, Steam, diagnostics, desktop and game fixtures. Frontend verification used a disposable checkout with the working changes overlaid. Follow the paired-build steps in the frontend README. Set IRONY_ENGINE_EXE, the three mixed-pair fixture paths and IRONY_ENGINE_BASE_EXE. Run npm run build, npm test, npm run test:engine and npm run test:smoke. Typecheck, lint, format:check and localization:check against the engine checkout passed. Seven regenerated catalogs and 624 typed keys agree at ec6bc8075ae60b72c674747eb2698f0596779d0049db0b3ff62751fd63375965.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| HeadlessRelease | 98 | 0 | 0 |
| HeadlessDebug | 98 | 0 | 0 |
| ApplicationRelease | 32 | 0 | 0 |
| ApplicationDebug | 32 | 0 | 0 |
| ServicesRelease | 637 | 0 | 1 |
| StorageRelease | 28 | 0 | 0 |
| LocalizationRelease | 39 | 0 | 0 |
| unitFinal | 77 | 0 | 0 |
| integration | 3 | 0 | 0 |
| electronFinal | 24 | 0 | 0 |
| Total | 1068 | 0 | 1 |

Counts are final executions across configurations, excluding exploratory reruns. The Services skip is Stellaris_Performance_profiling. Earlier Playwright runs exposed an ambiguous label, a fixture lacking an explicit appearance choice and a bridge assertion expecting ten operations. The tests now select the exact control, finish onboarding explicitly and verify all twelve bridge keys. The Vitest shutdown warning is intentional in the failed-exit test.

- GameWorkspaceProfileTests reopened stored selection and game settings, inspected another game and checked stored bytes, write time and fixture contents including collection order. Unknown preferences remain unknown. Restoring a missing source updates status without clearing the safety lock.
- GameWorkspaceTests exercise invalid configuration, cancellation and 100,000 synthetic rows with long Unicode labels. Fifty bounded labels and a serialized snapshot below 100,000 bytes were asserted. This checks projection cost and wire size, not actual scanning of 100,000 files.
- IpcProcessTests verify invalid IDs, metadata, session override, authoritative zero, cached zero after source loss, restart with a new workspace ID and 70 real fixture descriptors yielding 50 labels. Missing Victoria 3 descriptor storage stays absent.
- Vitest covers substitution, wrong identity, malformed data, cancellation and shutdown. A held real client response and controlled clock exercise deadline cleanup, supersession and late delivery. A pre-workspace foundation binary paired with matching catalogs retains games.list and refuses workspace use in the client. Mixed version, missing qualification and mismatched catalog cases remain covered.
- Packaged Playwright imports an isolated legacy profile, keeps Stellaris active during HOI4 inspection, verifies missing and available paths, empty discovery, refresh, pending cancellation, cached zero and byte preservation. Separate cases exercise cached nonempty and missing cache, lock release, process exit, recovery, restart, locale and network policy. A cancelled display does not prove a running reader stopped.

## Remaining work

Task 23 under #9 should consume registered identities, revision-bound selection and target, explicit refresh, authority, safety and recovery states in the compact shell. #60 needs stable ordered row identity and paging. #59 remains open for selection, configuration and guarded transitions including #79 partial effects and authoritative readback. #61 must check membership and order. #51 and #52 own routing and startup selection. See the [parity matrix](functional-parity-matrix.md#ws). Linux, macOS, live providers, exhaustive access-denied handling and large real installations remain unqualified.
