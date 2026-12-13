# Task 28 · Collection lifecycle and guarded CRUD

Windows x64 review over engine 9a29dd2ed8e1d1effb13a60d2442b3024704a41f and desktop 6964cba81db732d1bde1302f989ab81424cc8b71. Both Task 27 branches were clean and synchronized before work. The accepted active-collection details are anchored to their control. See [Task 27](task-27-validation.md) for the selection baseline and historical implementation.

## Model and transition

[Profile schema 3](profile-persistence.md#collection-schema-3) moves the interpretation of v1 columns to the migration boundary. Schema 2 conversion occurs before workspace entry, including an empty profile. A v1 import goes directly to 3. Upgrade reads neither patch content nor the installed set. Existing physical names are pinned. A v1 guard belongs to #92. Older engines cannot edit a schema 3 store.

The single slot vector keeps repeated descriptors and sparse metadata together without activating previously ignored columns. Each field retains its original populated prefix including explicit null slots and metadata past the last descriptor. A future member command needs a reviewed order and explicit handling for unmatched metadata. A position in this revision is neither an installed identity nor a permanent occurrence identifier. No membership command is authorized here.

| Intent | Result in this game | Physical effect |
| --- | --- | --- |
| Create | Empty, selected and inspected. Other flags in this game clear. | Fresh reserved patch leaf, no directory creation. |
| Rename | Same identity, inspection, members, flags, patch reference and merged association. | No move, even for an active physical patch. |
| Duplicate | New selected, inspected identity. First free numeric suffix starting at (1). Detached slots, original order, patch enabled, no duplicate ownership of a merged output. | Copy an existing patch tree to a private new leaf. |
| Delete | Remove precisely the reviewed identity after confirmation. Inspect the remaining unique active row, if any. No implicit selection on deleting the active or last row. | Stage removal of an existing patch tree. No installed mod, external descriptor or merged output deletion. |

Create and rename trim the proposed name, reject empty/control content and compare trimmed names ordinally ignoring case within the game. Requests are bounded at 256 UTF-16 units. An exact unchanged rename does no work. Historical colliding display names remain addressable by ID. The stored leaf survives rename even if another directory now matches the new label. Physical operations use the full stored reference. Legacy name-only service paths require an unambiguous stored link. Portable exchange omits local ownership. Future #63 and #64 flows must reserve their destination link before copying a patch. There is no new import, merge, apply or descriptor workflow here.

## Guards and recovery

- Application serializes with selection. Check the reviewed workspace, current game, effective context, library revision, active ID and target. Compare the ordered identities, names and flags in the detached storage draft. Recheck context before admission. Rebuild the library and discard the projection on change. Reuse the installed scan. Discovery observation, including mods.discover, still retires stale contexts.
- Create and rename are profile-only, including with cached, absent or locked discovery. Duplicate and delete inspect the actual user/mod and configured custom roots, even for a disabled patch. An empty directory counts. With confirmed absence the edit is profile-only. An unknown source, diagnostic override, unsafe path, shared leaf in the same game, or simultaneous locations restrict it. A physical effect additionally requires no safety lock and exclusive ownership, including other games and merged links. A missing Workshop alone does not grant or revoke ownership. No operation clears a lock.
- Under the profile lock, write one flushed journal before staging on the target volume. Duplicate copies privately, remaps matching patch ModName, ModPath and LoadOrder references in recognized state files including gzip, and uses a unique proof file. User code is not globally substituted. Delete retains the original directory by rename. Only after admission may a stage be moved to or from the live name. The single profile setter then commits the catalog. No cross-volume atomicity is claimed.
- Before a failed commit restore the moved original or discard the owned copy. After commit clean staging or remove the proof. A failed cleanup freezes the session. On authorized restart after game registration, check roots, owner, receipt and layout before finishing or reversing the move. Read-only inspection does not recover. A disagreement preserves evidence and blocks opening (-32017). Keep the original game roots, profile, journal and stage together. Restore access and retry. Never blindly delete an artifact or resubmit an unconfirmed edit.
- The [RPC contract](ipc-protocol.md#collection-lifecycle) separates pre-admission cancellation, a rejected save, saved data awaiting cleanup, unresolved recovery and a lost reply. Results are bounded to one last edit on that process. The journal serves physical recovery only.
- Assumptions include exclusive application ownership of the profile, trusted local game roots and no concurrent external writer changing the tree between checks. The receipt binds the plan to the store, not every patch byte. Reparse points are rejected. There is no power-loss, hostile filesystem, or global lock across unrelated profiles guarantee. A crash before publishing a temporary file can leave an inert temporary file.

## Independent review

Irony Astra v2 Auditor reproduced two cross-game ownership failures with overlapping standard and custom roots, a schema 2 whole-null optional column rejection and recovery attempted before registration. All three corrections were independently rechecked. Shared roots blocked, separate roots changed only Stellaris, and three null metadata columns retained two members after rename and restart. Missing consent and changed fingerprints left the profile intact. The auditor also checked CRUD, semantic patch remapping, stale replay and unreadable compressed state.

On the revised publish the auditor captured authentic journals and reconstructed four interrupted states. Before/after delete and duplicate recovered correctly in new processes and survived another restart, with unchanged profile bytes through recovery. Adding a space to the post-delete marker blocked cleanup. Restoring it allowed completion. This simulates interruption without cutting power.

## Owner QA

Use the unchanged Start-IronyQA.ps1 with a disposable QA profile. Review the upgrade first. Closing leaves schema 2 unchanged. Accept once and retain the sibling backup. Use an isolated game root for any physical patch tests.

1. With Frontier active, open the collection actions dialog and create Expedition. Both active and inspected should be Expedition and the list empty.
2. Inspect Frontier. Rename to expedition to see the collision, then Base. Check that Expedition stays active and Base stays inspected with its old load order.
3. Duplicate Base. Base (1) becomes active and inspected. Confirm the original remains available.
4. Delete the duplicate after confirmation. Expect no active collection. Restart and verify Base and Expedition remain. Delete an inactive test row with a different active row to verify the retained selection.

Local packaged evidence is in the ignored frontend out/task28-review directory. Windows x64 only. Linux and macOS filesystem and desktop behavior remain unqualified.

## Cost and scope of measurements

Warm Release observations from GameWorkspaceProfileTests using the real setter after fault injection. Elapsed time covers the call, including mapping, validation, preparation, storage when needed and replacement of the projection. Allocations cover the current thread. These are individual Windows fixture observations under concurrent machine load, not a latency budget or a process working-set estimate.

| Four collections × 551 occurrences, 0/1/2 initially selected | Task 27 | Task 28 |
| --- | --- | --- |
| Changed selection, ms | 5.23 / 7.31 / 4.04 | 5.88 / 6.08 / 8.77 |
| Changed allocation, bytes | 943736 / 471368 / 471784 | 1426768 / 1365728 / 1365728 |
| Unchanged allocation, bytes | 44464 each | 44464 each |

The new slot objects, detached copies and explicit per-field presence increase allocation on a changed full-profile replacement. Unchanged selection skips the setter. The library holds one current catalog and at most one inspected projection. The session retains one edit result with bounded metadata. No retained-heap or long-running leak measurement was made.

Five initial collections × 551 occurrences each, including one other game and short optional columns. First successful operation per kind in the no-patch run, in sequence, with catalog size changing during the run.

| Operation | ms | Allocated bytes |
| --- | ---: | ---: |
| Rename | 22.09 | 1726784 |
| Duplicate | 13.88 | 2053736 |
| Delete | 12.96 | 1794048 |
| Create | 12.00 | 1762424 |
| Exact rename no-op | 0.53 | 44624 |

With a small real patch, duplicate measured 23.15 ms and delete 19.98 ms. Copy time depends on tree size. State documents are decoded individually. No large patch performance conclusion follows.

## Verification method

Full solution Debug and Release x64, single-worker dotnet build with build servers and shared compilation disabled. Explicit project-level dotnet test, including rebuilding test projects outside the active solution configuration. Release dotnet publish of Headless reports 2.0.27-alpha+9a29dd2ed8. All 15 published Irony DLLs matched the local Release QA output byte for byte. No changes to the QA script or owner profile.

Desktop validation used an isolated checkout with current files overlaid, npm run package, npm test and npm run test:smoke against local binaries. Matched Task 27 with refreshed catalogs supplies actual schema 2 input. Older capability controls use reconstructed RPC surfaces with a supported version fixture. Source-only unsupported and catalog mismatch controls remain distinct. The packaged app.asar contains both edit methods, the upgrade capability and the generated catalog revision.

Early control builds reported an unsupported source-only version, producing two Vitest and five packaged failures. Corrected just the older capability fixtures to advertise the Git-derived version. No production compatibility rule was relaxed. An initial no-build Model run had no test binary. Earlier no-build Services, IO, Localization and Storage results were discarded because the test output folders were stale. Rebuilding Services exposed missing stored-link fixtures, an obsolete reflection signature and attempts to resolve a patch for standalone parsing. After supplying explicit stored identities and updating the reflection call, the remaining eight failures led to skipping patch state for standalone parsing and rejecting invalid custom requests before touching the definition. A missing merge output link fails before purge or creation. These service call paths have no new desktop entry points.

## Validation record

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application Release | 63 | 0 | 0 |
| Application Debug | 63 | 0 | 0 |
| Headless Release | 102 | 0 | 0 |
| Headless Debug | 102 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| IO Release | 155 | 0 | 9 |
| Localization Release | 39 | 0 | 0 |
| Model Release | 16 | 0 | 0 |
| Vitest including live hosts | 97 | 0 | 0 |
| Packaged Playwright | 33 | 0 | 0 |
| Total across configurations | 1335 | 0 | 10 |

Counts are executions, not unique cases. Exclusions are the Stellaris profiling probe and nine IO functional probes. The 29 anonymized v1 migrations and reopens run within one process test per configuration. Headless also exercised the full framed request with each required edit property omitted, successful create, correlated receipt and stale replay, schema acceptance and changed source, and two restart layouts. After the last service guards, rebuilt both configurations, repeated the four relevant Headless cases in each (8 additional passes excluded above), and used the final publish for Vitest and Playwright. The auditor subsequently reviewed the service guards statically. Standalone parsing verifies no patch-state read. A valid archive preflight with an unreserved patch destination verifies no purge or directory creation.

Live integration drops an edit reply and checks receipt reconciliation and stale reuse. Packaged Electron upgrades a reviewed Task 27 profile, compares its retained backup to the original bytes, performs all four edits, rejects a case collision, verifies restart and compares the untouched legacy input. Earlier controls exercise the available read and selection surfaces independently.

Typecheck, lint, formatting and localization drift passed. Seven languages, 721 typed keys, revision cc046754769cd16abb6cce159f57b24626482600fcf5728cd70c1016ca2033da. No change to public release, update or compatibility policy for v1.
