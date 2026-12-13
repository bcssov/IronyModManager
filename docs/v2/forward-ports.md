# Irony v2 forward-port tracking

## Divergence and initial review baseline

The local v2 branch was created from the then-current develop HEAD, **258eaaf72a597f35e9c4a175383c790e3c018bf8**. The stable master tip was **4315aeb52ae1c17e9f921297140abdda96f3c4de**, already reachable through that develop merge. The approved architecture report was carried into the v2 working tree.

| v1 source | Last reviewed ref | Baseline |
| --- | --- | --- |
| develop | 6c321ce5a4a9fc11cff0cced7b79fcab9d2dc6da | Reviewed through the v1.28.116 merge in Forward-port #002. |
| master | f92030e52d34e0b1e4742d9697f39892ef0db08e | Reviewed through v1.28.116 in Forward-port #001. |

## Ongoing review

Review new develop commits since its cursor and master hotfixes still absent from develop. Include merge-only behavior, and deduplicate by source SHA or confirmed equivalence. Track relevant parser, game compatibility, Conflict Solver, services, IO, storage, safety/security, test and dependency changes. Prefer selective cherry-picks and use semantic reapplication for mixed or structurally different changes. Keep Avalonia-only source changes out of the engine, but carry any relevant behavioral requirement into v2 QA. Advance a cursor only after its relevant changes have a recorded disposition.

External plugin support is permanently retired in v2. Exclude v1 changes that restore external discovery, configuration, loading, registration or plugin signing. For mixed commits, forward-port applicable fixes to official module discovery and validation separately.

Record coherent changes by issue or related SHAs. Use **Forward-ported**, **Already covered**, **Intentionally excluded**, or **Deferred**. Link the v2 commit or test evidence, and add an owner or review milestone for deferred work.

| v1 source / SHA(s) | Issue / area | Disposition | v2 commit or test evidence | Rationale / follow-up |
| --- | --- | --- | --- | --- |
| [v1.28.116](https://github.com/bcssov/IronyModManager/releases/tag/v1.28.116) · f92030e52d34e0b1e4742d9697f39892ef0db08e | Forward-port #001 · [#630](https://github.com/bcssov/IronyModManager/issues/630) · Stellaris 4.6 name lists | **Forward-ported** | v2 Release validation passed. Focused IO 50 passed, 0 skipped. Focused Services 185 passed, 1 skipped. Full IO 155 passed, 9 skipped. Full Services 637 passed, 1 skipped. Headless 47 passed, 0 skipped. Zero failures. | Applied the reviewed provider and test changes unchanged. Name lists use standard script encoding rules for validation and patch output. Localization keeps its BOM requirement. [Upstream compatibility reference](https://github.com/DragonKnightOfBreeze/Paradox-Language-Support/issues/456) |
| develop · 6c321ce5a4a9fc11cff0cced7b79fcab9d2dc6da merging master · f92030e52d34e0b1e4742d9697f39892ef0db08e | Forward-port #002 · [#630](https://github.com/bcssov/IronyModManager/issues/630) · v1.28.116 Stellaris 4.6 name-list compatibility | **Already covered** | [Forward-port #001](https://github.com/bcssov/IronyModManager/commit/21c91733f73a77befd2a583f7a097d819f484f2a) has the identical provider and both test patches. Windows Release rerun at 6ef7d9add653dd034ae13e04a3a8409e4118ff23 passed all 19 StellarisDefinitionInfoProviderTests and all 4 Should_classify_Stellaris_mod_file_encoding cases. | The develop first-parent diff equals the master patch. No merge-only changes, additional dependencies, adaptations or deferred work. |

Forward-port #002 advanced the develop review cursor from 258eaaf72a597f35e9c4a175383c790e3c018bf8 to 6c321ce5a4a9fc11cff0cced7b79fcab9d2dc6da. The master cursor remained f92030e52d34e0b1e4742d9697f39892ef0db08e. The sole difference between the v1 tips was the pre-existing version.json split (1.28 on master and 1.29-alpha on develop). V1 versioning remains **Intentionally excluded**. This review required only a tracking update.


## Compatibility branch review

Reviewed v1-v2-compatibility at 8d0b86c1636a666da243e4a04229e2e525967e85 independently of ordinary maintenance history. [Selective matrix and adaptations](compatibility-reconciliation.md) cover the compatibility contracts. Neither maintenance cursor advances. No v1 desktop composition, activation bus, update path or distribution change is imported.
