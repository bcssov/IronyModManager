# Task 18 validation and implementation record

## Review decision

**IMM-03 resolved on the tested Windows pair.** The desktop can become ready after the current completion succeeds or after the user explicitly chooses an inspected alternative. Ordinary valid profiles still open directly. A rejected completion cannot itself authorize a switch. Recommend proceeding to #79 after owner and Master Chat review. No workspace readiness or cross-platform qualification is implied.

## Starting point and root cause

[Issue #78](https://github.com/bcssov/IronyModManager-v2/issues/78) follows the accepted single-setter contract (#76) and identity validation (#77). Both repositories began clean at their expected tracking tips with zero divergence. The pinned v1 reference was f92030e52d34e0b1e4742d9697f39892ef0db08e. No v1 changes were required.

| Component | Branch | Starting and final HEAD |
| --- | --- | --- |
| Engine | v2 | d4742d4c9e175ac1942c2f201961b43a523dce3d |
| Frontend | develop | c2ce0950ed9ccc17fb59172d35cf816fe6709db1 |

The independent audit established the baseline. With Dark selected, another actor created an empty destination before submission. ProfileMigration refused the occupied path. OnboardingProfile reported existing based on directory presence, so EngineClient stopped interacting before the coordinator could deliver its failure. Initialization then bootstrapped an empty store. The packaged app displayed Engine connected with System appearance, zero alerts and no completion marker. The successful control persisted Dark and the marker.

## Implemented boundary

The [destination table and handoff contract](first-run-onboarding.md#destination-inspection-and-handoff) define the observable behavior. The [wire contract](ipc-protocol.md#errors-and-concurrency) distinguishes identity errors from destination failures.

- **Engine admission.** OnboardingProfile and EngineHost perform a short-lived, read-only open through the real Jot and v2 JSON reader. Missing, empty, unrelated and marker-only locations cannot acquire a default store via inspection. An absent destination permits setup. An occupied one blocks it. A supported markerless store, including a genuine empty store envelope, remains valid. Successful load and essential identity validation determine usability. The markers only describe prior actions.
- **Locking and structural failure.** Inspection tries to take an existing exclusive lock without creating a lock file. A missing lock in a backup is tolerated during inspection. Initialization acquires ownership and verifies the reviewed content before post-startup. Failure to acquire the existing lock is reported separately. An unsupported or unpopulatable store, including a null whole list, stays intact. The UI offers retry or separate-root recovery. The limited taxonomy groups unusable stores and makes no repair attempt. Only the safe state crosses the RPC error boundary. Task 17 field and row diagnostics remain available.
- **Publication and open.** V2ProfileOpen selects existing-only behavior and records a SHA-256 digest from the store stream. The staged reopen still compares the complete projection. ProfileMigration makes the validated digest available only after the directory move succeeds. The engine retains the inspected or published digest in process memory until open or reinspection. It never substitutes a default store if the selected file disappears. A duplicate completion cannot erase a preceding successful handoff. An altered file fails initialization even when the new content is otherwise valid. The digest covers store bytes, not marker files or directory identity. The legacy review token and final source check remain separate.
- **Desktop decision.** Main keeps one transient submission with the reason for rejection. Check again only reinspects. Neither a valid competitor nor a retry after an uncertain response skips the decision. The existing typed bridge accepts inspect or adopt with the current state revision. Main rejects stale decisions and adoption of invalid destinations. The renderer restores the draft on remount and displays the reason, selected locale and appearance, and the competing collection count when available. Opening the alternative explicitly abandons the draft without copying it. The live engine supplies its own preferences. The coordinator clears the attempt at readiness.
- **Compatibility.** No storage format, Jot change detection, protocol version, CLI syntax or dependency changed. The new desktop requires destination-aware inspection. With an older engine lacking this field or method it reports incompatibility. Retaining the filesystem fallback would reintroduce the defect. This requirement applies to the binary pair, independently of profile age. Direct RPC callers without inspection can still initialize a new absent destination. Existing locations undergo engine validation. Ordinary CLI creation is unchanged.
- **Interruption.** Main marks an in-flight submission unconfirmed until it has an outcome. A lost reply can represent a published store. Reconnection in the same desktop process requires a fresh decision, with no automatic resubmission. Closing the desktop ends the transient attempt. A later launch validates the durable state and follows normal startup. No durable receipt or transaction journal was added. Cancellation ordering and authoritative command reconciliation remain #79. Full pre-publication engine qualification remains #80.

## Regression evidence

The new [destination process tests](../../src/IronyModManager.Headless.Tests/DestinationProcessTests.cs) use disposable child processes and the actual store. They exercise an absent destination, an empty directory, unrelated content, an isolated completion marker, invalid JSON, a null GameSettings list, a locked competitor, markerless inspection without a lock file, and replacement after publication or inspection. They assert stable diagnostic codes, unchanged file inventories and hashes, fresh eligibility after *external* resolution, lock release, preference restoration and refusal of changed bytes. The Task 17 test also checks the semantic inspection result and -32016. The IPC diagnostic test checks -32017, a single safe state field, retained local diagnostics and preserved bytes.

Existing Headless tests retain the 29-store historical migration corpus, fresh and imported preferences, stale source and changes during staging, refusal when a competitor appears during staging, interrupted publication, repeat completion, shutdown and restart. Additional Vitest cases simulate rejection, stale adoption decisions and lost replies across engine reconnect. They assert that the client cannot list games before a current explicit decision and completion is sent only once.

**Published Windows executable.** The working build reported 2.0.15-alpha+d4742d4c9e. Direct framed RPC returned fresh, then DestinationExists, occupied and -32017 after creation of the empty directory. It remained empty. After the fixture moved the obstruction aside, explicit retry completed, returned eight games and restored Croatian and Dark across restart. Removing the inspected store before initialization returned -32017 with no replacement. An additional run ignored a successful reply and reopened the published profile with French and Light. This models an unconsumed result, without claiming a forced transport race.

Two filesystem probes occupied the new sibling stage's profile.lock or onboarding.json path. Both returned StagingFailed, cleaned up the stage and permitted an explicit retry. Creating a competing empty destination during staging returned DestinationExists, left the competitor empty and permitted retry after fixture relocation. All three retries returned eight games. The source copy of the anonymized 1.28 fixture remained byte-identical.

**Packaged Electron.** The frontend working build reported 0.1.9-alpha. Playwright drove the Forge-packaged app against the published executable. The original empty-directory collision kept Dark selected and the native theme dark, showed an alert, left the directory empty and withheld readiness. Reinspection against unrelated content and then malformed JSON retained the rejection and offered no adoption. After external resolution, retry persisted Dark and the fresh marker. Restart against malformed data preserved its bytes. In two further runs an independent desktop instance published a valid German and Light migration. Both an unlocked competitor and one initially holding the lock required explicit adoption. The Croatian and Dark draft remained visible until the decision. The offered count was one collection. The adopted profile restored German and Light with both markers, the full store and the legacy source byte-identical. Markerless restart succeeded. Existing controls exercised ordinary setup, changed source, Task 17 recovery and lock retry.

## Performance and scope

Inspection is lifecycle-bound. There is no polling, render-time filesystem access, second inspection process or added profile serialization. A valid existing desktop startup pays one additional read-only composition and parse. Each existing-only open hashes the same open stream and rewinds it for deserialization. The temporary host is disposed before interaction. This preserves the actual converter and mapping semantics without a second profile parser.

| Disposable published profile | Store bytes | First inspection | Five repeat inspections | Authorized initialization |
| --- | ---: | ---: | --- | ---: |
| Fresh personalized | 1,593 | 481 ms | 16, 20, 13, 14, 18 ms | 241 ms |
| Anonymized 1.28 import, three collections | 48,041 | 502 ms | 32, 22, 17, 19, 17 ms | 218 ms |

These are individual wall-clock observations with concurrent local validation. The first request includes process startup and cold composition. They are neither isolated overhead measurements nor latency targets. Large-profile and non-Windows costs remain unqualified.

## Validation record

Windows x64. All runtime work used disposable profiles, legacy sources, diagnostics, Steam roots, game fixtures and desktop user-data directories. No installed games or personal data were used. Tests ran by project. The table counts final executions across configurations, excluding interim runs and additional manual probes.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 87 | 0 | 0 |
| Headless Debug | 87 | 0 | 0 |
| Application Release | 28 | 0 | 0 |
| Application Debug | 28 | 0 | 0 |
| Storage Release | 28 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Localization Release | 39 | 0 | 0 |
| Vitest including published-engine integration | 28 | 0 | 0 |
| Packaged Electron Playwright | 13 | 0 | 0 |
| Total | 975 | 0 | 1 |

- Engine commands included dotnet build IronyModManager.sln with Platform=x64 in Release and Debug, dotnet test for each listed project and dotnet publish of IronyModManager.Headless.csproj in Release. One MSBuild worker, shared compilation off and disabled build servers were used. Both final solution builds reported zero warnings and zero errors. Headless and Application ran against their built outputs. The remaining suites built by project. The one skip was the existing Stellaris_Performance_profiling probe.
- Localization used cmd/run-tools.bat from cmd and npm run localization:sync with the engine checkout. The final npm run localization:check verified 586 keys in seven locales and catalog revision 201338d82b222bf95ebd4db8e3ef3b305b6f132e5cd0460d9086d54e34812381. The new messages were translated in de, en, es, fr, hr, ru and zh.
- A disposable frontend checkout at the stated HEAD with the working changes overlaid used the existing dependencies. npm run typecheck, lint, format:check, test, build and test:smoke passed. IRONY_ENGINE_EXE pointed to the Git-versioned published executable. Version strings identify the base commits with working changes. Playwright reported a console-color environment warning only.
- Interim checks caught a rejected duplicate clearing the successful handoff, an obsolete expectation for generic -32603, and a readonly-array typing error in the new test fixture. Debug verification also wrapped the actual store exception in InvalidOperationException. Five destination cases and the updated diagnostic assertion exposed that difference. The final filter handles both wrappers only when storage reported a failed read. The diagnostic test retains stderr, persistent log, payload isolation and byte-preservation assertions.

## Changed surface and review state

**Engine, 25 files**

- Headless EngineConfiguration, EngineHost, Ipc/RpcEngine and Migration/{OnboardingProfile, ProfileMigration, StagedProfileStore}.
- Shared Configuration/DomainConfigurationOptions and generated LocalizationResources, Storage/Store/{JsonStore, V2JsonStore} and the seven authoritative catalogs.
- Headless.Tests/{DestinationProcessTests, IpcProcessTests, ProfileIdentityTests}.
- docs/v2/{first-run-onboarding, functional-parity-matrix, ipc-protocol, legacy-migration, task-18-validation}.

**Frontend, 20 files**

- src/main/engine/{client, coordinator}, src/main/main, src/shared/{desktop, engine, onboarding} and renderer/{EngineView, Onboarding}. The existing named preload call carries the extended typed action. No new filesystem authority was exposed.
- Seven generated catalogs, generated keys and shared localization-catalog revision.
- test/{engine-coordinator.test, onboarding.smoke} and docs/architecture.md.

Both starting HEADs remained unchanged. Direct origin checks matched the listed SHAs. Both branches had zero upstream divergence. Review changes were left unstaged. git diff --check passed in both repositories. No dependency, branch, issue, tag or release changes. The disposable verification tree was removed. Windows behavior was exercised with local fixtures. Linux/macOS locking, rename behavior, physical power loss and concurrent external replacement outside the cooperative lock protocol remain unqualified.
