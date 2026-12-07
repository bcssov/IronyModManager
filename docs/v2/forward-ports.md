# Irony v2 forward-port tracking

## Divergence and initial review baseline

The local v2 branch was created from the then-current develop HEAD, **258eaaf72a597f35e9c4a175383c790e3c018bf8**. The stable master tip was **4315aeb52ae1c17e9f921297140abdda96f3c4de**, already reachable through that develop merge. The approved architecture report was carried into the v2 working tree.

| v1 source | Last reviewed ref | Baseline |
| --- | --- | --- |
| develop | 258eaaf72a597f35e9c4a175383c790e3c018bf8 | Divergence commit. History already inherited by v2. |
| master | f92030e52d34e0b1e4742d9697f39892ef0db08e | Reviewed through v1.28.116 in Forward-port #001. |

## Ongoing review

Review new develop commits since its cursor and master hotfixes still absent from develop. Include merge-only behavior, and deduplicate by source SHA or confirmed equivalence. Track relevant parser, game compatibility, Conflict Solver, services, IO, storage, safety/security, test and dependency changes. Prefer selective cherry-picks and use semantic reapplication for mixed or structurally different changes. Keep Avalonia-only source changes out of the engine, but carry any relevant behavioral requirement into v2 QA. Advance a cursor only after its relevant changes have a recorded disposition.

External plugin support is permanently retired in v2. Exclude v1 changes that restore external discovery, configuration, loading, registration or plugin signing. For mixed commits, forward-port applicable fixes to official module discovery and validation separately.

Record coherent changes by issue or related SHAs. Use **Forward-ported**, **Already covered**, **Intentionally excluded**, or **Deferred**. Link the v2 commit or test evidence, and add an owner or review milestone for deferred work.

| v1 source / SHA(s) | Issue / area | Disposition | v2 commit or test evidence | Rationale / follow-up |
| --- | --- | --- | --- | --- |
| [v1.28.116](https://github.com/bcssov/IronyModManager/releases/tag/v1.28.116) · f92030e52d34e0b1e4742d9697f39892ef0db08e | Forward-port #001 · [#630](https://github.com/bcssov/IronyModManager/issues/630) · Stellaris 4.6 name lists | **Forward-ported** | v2 Release validation passed. Focused IO 50 passed, 0 skipped. Focused Services 185 passed, 1 skipped. Full IO 155 passed, 9 skipped. Full Services 637 passed, 1 skipped. Headless 47 passed, 0 skipped. Zero failures. | Applied the reviewed provider and test changes unchanged. Name lists use standard script encoding rules for validation and patch output. Localization keeps its BOM requirement. [Upstream compatibility reference](https://github.com/DragonKnightOfBreeze/Paradox-Language-Support/issues/456) |

No changes after the divergence baseline have been reviewed in Task 1.
