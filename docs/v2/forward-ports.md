# Irony v2 forward-port tracking

## Divergence and initial review baseline

The local v2 branch was created from the then-current develop HEAD, **258eaaf72a597f35e9c4a175383c790e3c018bf8**. The stable master tip was **4315aeb52ae1c17e9f921297140abdda96f3c4de**, already reachable through that develop merge. The approved architecture report was carried into the v2 working tree.

| v1 source | Last reviewed ref | Baseline |
| --- | --- | --- |
| develop | 9374b3d761b2ac593cf3da5084e50b115b97fa62 | Reviewed through v1.28.118 in #004. |
| master | a8e39eae842c1043934faf1f8c382b04d25cceff | Reviewed through v1.28.118 in #004. |
| v1-v2-compatibility | db5dedd9b4cd01f8e85e87db725c968b617ee02d | Reviewed through v1.28.118 in #004. |

## Ongoing review

Review new develop commits since its cursor and master hotfixes still absent from develop. Include merge-only behavior, and deduplicate by source SHA or confirmed equivalence. Track relevant parser, game compatibility, Conflict Solver, services, IO, storage, safety/security, test and dependency changes. Prefer selective cherry-picks and use semantic reapplication for mixed or structurally different changes. Keep Avalonia-only source changes out of the engine, but carry any relevant behavioral requirement into v2 QA. Advance a cursor only after its relevant changes have a recorded disposition.

External plugin support is permanently retired in v2. Exclude v1 changes that restore external discovery, configuration, loading, registration or plugin signing. For mixed commits, forward-port applicable fixes to official module discovery and validation separately.

Record coherent changes by issue or related SHAs. Use **Forward-ported**, **Already covered**, **Intentionally excluded**, or **Deferred**. Link the v2 commit or test evidence, and add an owner or review milestone for deferred work.

| v1 source / SHA(s) | Issue / area | Disposition | v2 commit or test evidence | Rationale / follow-up |
| --- | --- | --- | --- | --- |
| [v1.28.116](https://github.com/bcssov/IronyModManager/releases/tag/v1.28.116) · f92030e52d34e0b1e4742d9697f39892ef0db08e | Forward-port #001 · [#630](https://github.com/bcssov/IronyModManager/issues/630) · Stellaris 4.6 name lists | **Forward-ported** | v2 Release validation passed. Focused IO 50 passed, 0 skipped. Focused Services 185 passed, 1 skipped. Full IO 155 passed, 9 skipped. Full Services 637 passed, 1 skipped. Headless 47 passed, 0 skipped. Zero failures. | Applied the reviewed provider and test changes unchanged. Name lists use standard script encoding rules for validation and patch output. Localization keeps its BOM requirement. [Upstream compatibility reference](https://github.com/DragonKnightOfBreeze/Paradox-Language-Support/issues/456) |
| develop · 6c321ce5a4a9fc11cff0cced7b79fcab9d2dc6da merging master · f92030e52d34e0b1e4742d9697f39892ef0db08e | Forward-port #002 · [#630](https://github.com/bcssov/IronyModManager/issues/630) · v1.28.116 Stellaris 4.6 name-list compatibility | **Already covered** | [Forward-port #001](https://github.com/bcssov/IronyModManager/commit/21c91733f73a77befd2a583f7a097d819f484f2a) has the identical provider and both test patches. Windows Release rerun at 6ef7d9add653dd034ae13e04a3a8409e4118ff23 passed all 19 StellarisDefinitionInfoProviderTests and all 4 Should_classify_Stellaris_mod_file_encoding cases. | The develop first-parent diff equals the master patch. No merge-only changes, additional dependencies, adaptations or deferred work. |
| [v1.28.117](https://github.com/bcssov/IronyModManager/commit/49f5b6a4f6633582dd042b8bd7da7a12696c0c5c) | #003 · Whole Collection ZIP | **Forward-ported** | ArchiveCompatibilityTests, collectionFiles.test.ts, collections.smoke.ts | Reserve outgoing payload names once per payload. Preserve Task 45 slot bindings and input validation. |
| [develop](https://github.com/bcssov/IronyModManager/commit/ba71676abe589530f758124ebdec2cd1daad665e) and [compatibility](https://github.com/bcssov/IronyModManager/commit/a1fe3b567d9ef223b545fc07c8c1cc03d8a0afa6) | #003 · integration | **Already covered** | Same IO and archive test delta. Compatibility-specific refusal remains an unsuccessful terminal outcome. | V1 desktop code, generated strings and versioning **Intentionally excluded**. |
| [a8e39eae](https://github.com/bcssov/IronyModManager/commit/a8e39eae842c1043934faf1f8c382b04d25cceff) | #004 · v1.28.118 standard mod directory | **Forward-ported** | ModServiceTests, Standard_bootstrap_requires_current_active_authority, game.smoke.ts | Prepare the standard descriptor leaf only for an authorized active workspace of a DescriptorMod game. The irony-mod recovery is no longer ported. See #120 below. |
| [9374b3d7](https://github.com/bcssov/IronyModManager/commit/9374b3d761b2ac593cf3da5084e50b115b97fa62) | #004 · develop integration | **Already covered** | Identical first-parent diff to master. | No merge-only behavior. |
| [db5dedd9](https://github.com/bcssov/IronyModManager/commit/db5dedd9b4cd01f8e85e87db725c968b617ee02d) | #004 · compatibility integration | **Forward-ported** | PatchCompatibility, ModServiceTests and InstalledModsControlViewModelTests | Use the current D/R leases, recheck operation ownership and retain the independent safety lock. |

Forward-port #002 advanced the develop review cursor from 258eaaf72a597f35e9c4a175383c790e3c018bf8 to 6c321ce5a4a9fc11cff0cced7b79fcab9d2dc6da. The master cursor remained f92030e52d34e0b1e4742d9697f39892ef0db08e. The sole difference between the v1 tips was the pre-existing version.json split (1.28 on master and 1.29-alpha on develop). V1 versioning remains **Intentionally excluded**. This review required only a tracking update.


## Compatibility branch review

Reviewed v1-v2-compatibility at 8d0b86c1636a666da243e4a04229e2e525967e85 independently of ordinary maintenance history. [Selective matrix and adaptations](compatibility-reconciliation.md) cover the compatibility contracts. Neither maintenance cursor advances. No v1 desktop composition, activation bus, update path or distribution change is imported.

## Reconciliation #003 · Whole Collection ZIP

The master patch directly follows f92030e5. The develop and compatibility merges have first parents 6c321ce5 and 8d0b86c1 respectively and the same second parent 49f5b6a4. Each range contains only that patch and, where applicable, the merge. The develop first-parent patch matches master. The compatibility delta additionally preserves the dedicated patch compatibility rejection and its desktop test. The version.json split on develop is unchanged.

At 75fc3e2a, ModCollectionExporter.ExportAsync failed in Ionic AddEntry before SaveProgress for equal names. The first legacy path is retained. Further collisions use _2, _3 and so on before the original extension, with ordinal case-insensitive reservation and canonical Unicode normalization for comparisons only. Task 45 already exported distinct sources as mod_000000 and subsequent keys. It now shares the reservation policy while continuing to reuse the same BundleKey for a repeated physical source. Missing slots stay in the manifest. See [collection file contracts](collection-files.md).

The desktop already awaited the operation and cleared busy state in finally. FileDesk now distinguishes cancellation, stale scope and recovery and rechecks authority after asynchronous destination inspection. Only completed publication is saved. The v1 overlay, subscriptions and seven translations are superseded by the existing v2 progress dialog, typed outcomes and localized messages. No incoming paths are repaired or deduplicated.

## Reconciliation #004 · Standard descriptor directory

Each new cursor directly follows its #003 cursor on the first-parent chain. Both integrations merge the same master hotfix. [366df139](https://github.com/bcssov/IronyModManager/commit/366df139ae91d9b27b3d4bb9b7ea6861f08a8a83) introduced the JSON recovery path. The earlier ZIP reservation fix remains in [61a4a2cf](https://github.com/bcssov/IronyModManager/commit/61a4a2cf448245029dcd94dfb9247d9d70a5160a).

At 1232c115 the authorized refresh rejected all three missing Stellaris outputs in the five-case compatibility fixture. The two existing-directory controls passed. The new path provisions only mod beneath an existing game data root for DescriptorMod. The JSON writer for irony-mod initialization was kept at first and removed by #120: games without descriptor files are listed from their mod folders, so v2 neither needs nor creates that directory. The desktop uses [a separate active preparation command](ipc-protocol.md#game-transitions) before the catalog scan. Read-only inspection and recheck retain their previous contract. A lost root remains a discovery failure for the current binding and across restart when a valid catalog survives.
