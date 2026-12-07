# Irony v2 forward-port tracking

## Divergence and initial review baseline

The local v2 branch was created from the then-current develop HEAD, **258eaaf72a597f35e9c4a175383c790e3c018bf8**. The stable master tip was **4315aeb52ae1c17e9f921297140abdda96f3c4de**, already reachable through that develop merge. The approved architecture report was carried into the v2 working tree.

| v1 source | Last reviewed ref | Baseline |
| --- | --- | --- |
| develop | 258eaaf72a597f35e9c4a175383c790e3c018bf8 | Divergence commit. History already inherited by v2. |
| master | 4315aeb52ae1c17e9f921297140abdda96f3c4de | Stable tip at the fork, included in develop. |

## Ongoing review

Review new develop commits since its cursor and master hotfixes still absent from develop. Include merge-only behavior, and deduplicate by source SHA or confirmed equivalence. Track relevant parser, game compatibility, Conflict Solver, services, IO, storage, safety/security, test and dependency changes. Prefer selective cherry-picks and use semantic reapplication for mixed or structurally different changes. Keep Avalonia-only source changes out of the engine, but carry any relevant behavioral requirement into v2 QA. Advance a cursor only after its relevant changes have a recorded disposition.

External plugin support is permanently retired in v2. Exclude v1 changes that restore external discovery, configuration, loading, registration or plugin signing. For mixed commits, forward-port applicable fixes to official module discovery and validation separately.

Record coherent changes by issue or related SHAs. Use **Forward-ported**, **Already covered**, **Intentionally excluded**, or **Deferred**. Link the v2 commit or test evidence, and add an owner or review milestone for deferred work.

| v1 source / SHA(s) | Issue / area | Disposition | v2 commit or test evidence | Rationale / follow-up |
| --- | --- | --- | --- | --- |

No changes after the divergence baseline have been reviewed in Task 1.
