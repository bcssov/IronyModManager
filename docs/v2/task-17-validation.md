# Task 17 validation and implementation record

**Decision for review** — IMM-02 is resolved for the documented identity failure class on Windows. Proceed to the next stabilization gate after review. This does not authorize workspace publication or claim general repair of malformed stores.

## Baseline and evidence

Both worktrees started clean, tracking their corresponding origin branches with zero divergence. Engine v2 started at 3c3f2f0fc16b83662abaa34f240ecb01c5d7da8e (accepted #76). Frontend develop started at 680e8a3f47c11b8380ec58a7720253ac30f9ef08. The pinned v1 reference was f92030e52d34e0b1e4742d9697f39892ef0db08e, inspected with git show. The scope was [#77](https://github.com/bcssov/IronyModManager-v2/issues/77).

The independent audit supplied the pre-fix process evidence. Database_1.28.json contained only a GameSettings entry with the concrete enumerable type hint and one row containing only UserDirectory. Inspection returned legacy with review false. Migration with Croatian and dark appearance returned Completed. Initialization succeeded. The first two games.list calls and a further call after restart failed with -32603. NLog identified GameService.cs line 161.

The reader accepted the row. The stage faithfully persisted the missing Type and faithfully restored it. The game lookup then called p.Type.Equals(item.Name). The same dependency exists at the pinned v1 revision. Further lookup contracts in both revisions include ModBaseService.cs lines 682 and 735, ModService.cs lines 148–149 and ModCollectionService.cs line 156. Alias matching requires Game and DescriptorFile. Collections use Game and Name, with a descriptor for each load-order entry. These are consumer invariants. The additional lookup sites were identified by inspection, without claiming a separate reproduced production incident.

## Implementation and decisions

- Headless owns admission of the selected migration projection and the opened profile. [ProfileIdentityValidator](../../src/IronyModManager.Headless/Migration/ProfileIdentityValidator.cs) projects both representations into the same lookup-key checks. LegacyStoreReader retains null rows long enough to diagnose them. MigrationPreviewReader applies the check after structural recovery selection and before preference mapping, artifact review or token issuance. Moving the prior collection check here also prevents an invalid preferred collection from silently selecting older data.
- MigrationPreview carries a safe field label and one-based row. ProfileMigration rejects an invalid selection before staging. OnboardingProfile exposes unavailableLegacy without a token. A submitted old token cannot authorize the invalid source. A valid but changed source still requires fresh review. The final recheck still protects against changes during staging.
- EngineHost checks the loaded IDatabase under the exclusive lock before preference restoration and game startup. This includes StagedProfileStore's independent reopen and comparison. RpcEngine reports -32016 and leaves the session uninitialized on identity failure. The failed host disposes its container and lock. An existing directory remains a routing signal only. Opening it does not depend on onboarding markers.
- The [migration contract and recovery steps](legacy-migration.md#essential-identities) cover missing, explicit null, empty and whitespace-only keys. A record with no usable key blocks the entire migration. No registration allowlist, implicit trimming, partial import, default game inference or record deletion was added. Null-safe lookup alone would hide a record that could never match. Running game workflows during inspection would add unrelated side effects and environmental dependencies.
- The existing storage model, Jot, JSON schema, serializer, source hashing, selected snapshot binding, field dispositions, #76 persistence behavior and sibling publication remain intact. Optional preference selection, alias overrides, mod metadata, source IDs, game paths and missing newer fields do not become mandatory. Unknown top-level data retains the existing preview and source-retention policy. The validator reads the already loaded graph, stopping at the first issue. Per pass it scans settings, aliases, collections and descriptor entries with constant auxiliary space and no new full-profile copy, serialization, path probe or parse. No throughput benchmark is claimed.
- Desktop shared onboarding and engine types, main coordinator, Onboarding and EngineView present the field and row from either rejection. Main checks recognized diagnostic labels and positive safe row numbers and discards additional diagnostic properties. The user can close and retry with a valid source or deliberately start fresh. Existing-profile recovery is explicit and uses a separate root. No automatic overwrite, wizard reset, repair or merge occurs. Before a profile locale is available the bundled bootstrap language applies.
- Updated the seven authoritative catalogs, generated LocalizationResources.cs, seven frontend catalogs, typed keys and shared revision. Both messages use Field and Row placeholders. Regeneration used cmd/run-tools.bat and npm run localization:sync with the engine root. The matching check reported seven locales, 577 keys and revision a80e39f73cf5b22d449dcb269e2a87971783c71b150a36c257c3676ec2348265. Documentation covers legacy migration, first-run onboarding, IPC, parity SET-10 and desktop architecture.

## Verification

Windows x64. All profiles, Steam roots, game artifacts, engine diagnostics and desktop user-data fixtures were disposable. The full solution used dotnet build IronyModManager.sln with Platform=x64, Debug and Release, one worker, build servers disabled and shared compilation off. Both builds reported zero warnings and zero errors. Tests ran by project with dotnet test. Headless and Application used the built outputs. Storage, Services and Localization used individual Release project builds.

| Final suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 79 | 0 | 0 |
| Headless Debug | 79 | 0 | 0 |
| Application Release | 28 | 0 | 0 |
| Application Debug | 28 | 0 | 0 |
| Storage Release | 28 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Localization Release | 39 | 0 | 0 |
| Vitest including published-engine integration | 24 | 0 | 0 |
| Packaged Electron Playwright | 10 | 0 | 0 |
| **Total executions across configurations** | **952** | **0** | **1** |

The skipped test was the existing Stellaris_Performance_profiling probe. The earlier 13-test identity filter and interim frontend runs are excluded from totals. Node warned about NO_COLOR when FORCE_COLOR was set during Playwright. This affected console formatting only.

### Process tests and historical controls

[ProfileIdentityTests](../../src/IronyModManager.Headless.Tests/ProfileIdentityTests.cs) adds nine theory cases and two restart scenarios. A valid main plus newer invalid temporary snapshot exercises missing, null, empty and whitespace game types, alias keys, collection keys and a null descriptor among other records. CLI preview rejects the second row, exposes no token and rejects execution with a previously valid token. Tree comparison includes the game-side launcher sentinel and both source files. No destination or stage remains.

The onboarding tests repeat rejection across processes, correct the fixture, reject an obsolete token, then import known and unknown game settings with explicit preferences. They assert listing and locale before and after restart, ordered unavailable descriptors, alias and patch state. An earlier publication is simulated by removing Type from a real published fixture. Two failed initializations return actionable diagnostics, leave listing gated by -32011 and allow exclusive lock reacquisition while the process still runs. Separate-root recovery succeeds twice with unchanged original file hashes, markers and backup.

Existing process suites cover unsupported sources, unsafe paths, changed source during staging, interruption, destination collision and retry. The anonymized corpus test previews, migrates, reopens via games and compares all 29 historical stores from unversioned through 1.28. They contain 138 settings and 80 collections, with no populated aliases. Purpose-built fixtures supply alias coverage.

### Published engine and packaged desktop

Release dotnet publish of IronyModManager.Headless.csproj used the actual engine checkout. The Windows executable reported 2.0.14-alpha+3c3f2f0fc1. The revision identifies the base commit of the working build. A disposable local frontend checkout at the base with the changed files overlaid used the existing dependencies and reported 0.1.8-alpha. npm run typecheck, localization:check against the engine, lint, format:check, test, build and test:smoke passed. IRONY_ENGINE_EXE pointed at that published executable.

- Direct framed JSON-RPC repeated the exact one-row audit fixture in two processes. Both returned unavailableLegacy with GameSettings.Type row 1 and InvalidIdentity on forced migration with a stale token. Neither created a destination. With Stellaris and Future Game, completion succeeded, both strings persisted, and two processes each listed eight games with hr and dark restored.
- Removing Type from that disposable publication produced existing, -32016 on initialize and -32011 on listing in both processes. Import from the valid copy into a new parent and a fresh restart each returned eight games, hr and dark. Byte comparison confirmed the original affected store and recovery source remained unchanged. A valid markerless copy also initialized and listed eight games. Separate published fixtures with an explicit null Type, a null row, an incomplete alias and a blank collection descriptor all returned -32016 without changing store bytes.
- Two disposable filesystem probes occupied the new stage's profile.lock or onboarding.json path with a directory. This exercised stage opening and a failure after staged verification, respectively. Both returned StagingFailed, cleaned up, left the destination absent and succeeded on retry with eight games. No artificial race was inserted into production. There was no separate forced serializer mismatch or parent permission-denial test.
- Frontend test/engine-coordinator.test.ts verifies malformed recovery details and extra properties stay out of public diagnostics. test/onboarding.smoke.ts exercised actionable rejection with no import button or publication, corrected German migration, a subsequent affected startup and byte preservation. Existing packaged controls cover ordinary migration, changed source, cancellation, appearance, locale, discovery, process loss and lock retry. Separate-parent restoration was exercised through the real host, without adding an interactive restore wizard.

## Limits and handoff

The guarantee covers essential identities on readable projections and loaded stores. Exploratory v2 fixtures replacing entire list values with JSON null failed earlier in the existing Newtonsoft population path. This structural failure remains outside the row-level diagnostic. Incomplete directories, competing destinations and their handoff remain #78. A v1 backup cannot reconstruct later v2-only edits. Retain the affected profile for assisted recovery when needed. No user is required to edit storage JSON. No changes were made to durable command semantics (#79), pre-publication compatibility (#80) or late responses (#81). Pair matching catalogs for this review. Linux, macOS, live game data and power-loss behavior remain unqualified.

The intended review state is 22 engine files and 17 frontend files, unstaged, at the starting HEADs. No dependency, tracker, branch, tag or release changes. Continue with #78 after owner and Master Chat review.
