# First-run onboarding and native appearance

## Startup and ownership

Electron starts one configured headless process over the existing stdio JSON-RPC transport. It calls [`session.describe`](ipc-protocol.md#connection-qualification) before `onboarding.inspect` and `session.initialize`. Each new process must qualify independently. A legacy host without the method can only offer discovery after destination-aware existing-profile checks. Initialization takes ownership of the chosen profile. Inspection is read-only and uses trusted launch paths. The renderer can submit setup choices or a revision-bound conflict decision.

Windows detection uses the v1 roaming app-data layout `Mario/IronyModManager`. Linux detection uses the v1 home configuration layout `~/.config/Mario/IronyModManager`. V1's portable/custom paths and the relative macOS layout require an explicit absolute `IRONY_LEGACY_PROFILE_ROOT` in the trusted launch environment. An existing directory requires engine validation before startup.

An unreadable or unsupported legacy store is surfaced as an explicit choice to start fresh or close Irony to inspect the source. A valid snapshot uses the existing store inventory, recovery selection, tokens and preference mapper. The preview projects collection, load-order entry, game configuration and alias counts, supported appearance and language mappings and a review flag. It excludes raw profile paths, legacy theme identifiers and artifact data.

## Destination inspection and handoff

The engine reports a destination state separately from the legacy setup plan. Ordinary inspection leaves the profile and game trees untouched. A pending ownership journal first requires locked recovery. Legacy and upgrade review register games to resolve effective paths. It acquires an existing lock exclusively and releases it after inspecting the real store. A backup without a lock file can be read without creating one. Only the authorized open creates a missing lock and rechecks the fingerprint under exclusive ownership.

| destination | kind | Meaning and action |
| --- | --- | --- |
| absent | fresh, legacy or unavailableLegacy | The normal first-run choices apply. Only a reviewed legacy snapshot has an import token. |
| valid | upgrade | A schema 2 or 3 store requires explicit confirmation bound to the reviewed plan. |
| valid | existing | A current schema 4 store loaded successfully and passed essential identity checks. Collection count is available. The onboarding marker is optional. |
| occupied | blocked | Includes an empty directory, unrelated content, a marker alone, a missing store or an unsafe path. Keep the existing content. Use a separate root or check again after external resolution. |
| locked | blocked | The engine could not acquire the existing lock. Close the other instance and try again. |
| unreadable | blocked | The store cannot be loaded, including a JSON null in place of a required list. Preserve the bytes and use a separate known-good backup. |
| invalidIdentity | blocked | The store loaded but an essential lookup key is missing. The field and row follow the Task 17 recovery contract. |

An empty collection list is legitimate. A supported empty store created by older Headless builds can also be valid. Neither directory presence nor a completion marker proves the store is usable. The engine does not merge, repair, rename or delete occupied destinations.

**Ordinary launch.** A valid profile opens directly. A blocked profile shows a localized startup failure with retry. The desktop requires an engine that reports destination state. Falling back to a directory check with an older engine could silently initialize an occupied location. This requirement concerns the engine binary. Valid older profile data remains supported.

**Rejected setup.** Electron main keeps the submitted choices and failure in memory for the current attempt. It routes every subsequent inspection through the same interaction, even when a valid profile appears. DestinationExists, a changed source, a save failure and an unconfirmed response have distinct messages. The renderer shows the selected language and appearance during a conflict. Checking again performs no publication. A newly eligible destination requires explicit resubmission. A changed import requires a new review. Opening a competing profile requires the explicit alternative action on the current revision. It sends no setup values to the profile. The normal session restores the actual persisted preferences and game list before desktop readiness.

**Store binding.** The engine retains the SHA-256 digest of the inspected store or the independently reopened, validated stage after a successful move. This digest is private to the process and separate from the legacy source token. Initialization loads the same bytes under the profile lock or fails. Any byte change requires another review, including a formatting-only edit. This protects the application store, not filesystem identity or unrelated sibling files. No persistent transaction ID is implied.

**Interruption.** A lost completion reply leaves the attempt unconfirmed. A retry in the same desktop process retains the draft and requires a decision before opening a discovered profile. Closing the application ends the transient attempt. A later launch validates the durable store normally. There is no automatic replay. [Cancellation](ipc-protocol.md#command-outcomes-and-reconciliation) can prevent publication through the last check before the directory move. A late cancellation leaves the publication result intact.

See [Task 18 validation](task-18-validation.md) for packaged and process evidence.

## Identity failures

A selected legacy snapshot with a missing essential key produces an `unavailableLegacy` plan with `invalidIdentity` and no token. The desktop identifies the field and row, withholds import and keeps the separate explicit fresh-start choice. If the source becomes invalid after review, completion rejects the stale request and the desktop inspects again.

The same check applies during inspection and locked initialization. A previously completed migration can return `-32016` during initialization. The desktop uses its bundled translations to explain [separate-root recovery](legacy-migration.md#recovering-an-affected-profile) before the workspace loads.

## Publication and completion

The main process forwards a named completion operation after the user confirms the preview and chooses an appearance. Fresh setup and import share the existing isolated sibling staging and publication procedure. The configured destination parent must already exist and be unlinked. Migration verifies the preview token before staging and rechecks the source immediately before publication. The selected locale and appearance are applied to the detached preferences before persistence, compared with the reopened staged store, and published together with the other data by the existing directory move. A second writer cannot overwrite an occupied destination.

The separate `onboarding.json` marker records completed setup in the staged profile. `legacy-migration.json` continues to record an application-store migration and is written only on an import. Neither an appearance field nor a directory alone proves migration. Older initialized profiles bypass the wizard without needing either new metadata or replacement preferences.

Closing the wizard before confirmation leaves the destination uncreated. Save, validation or revalidation failure before publication leaves the source intact and the active destination unpublished. Recoverable errors re-run inspection; a new snapshot requires reviewing a fresh preview. An interrupted writer may leave an unjournaled sibling stage. A pending journal must be reconciled before retry. A successful move already contains the validated choices and completion evidence, even if Electron disconnects before receiving the result. If the engine cannot subsequently open the completed profile, retry opens the published profile and does not run migration again. There is no separate post-publication preference transaction or cancel control during the synchronous save. Closing Electron during a save may interrupt the process, so the next launch inspects again.

## Personalization

The supported catalog and revision are verified before presenting the wizard. React uses its bundled catalog offline and previews language changes in the wizard. C# validates the full preference selection during staging. Normal engine startup restores the accepted application culture and the existing locale RPC rehydrates the localized development screen. Game-language and Conflict Solver filter settings remain engine-owned.

Existing migrated Light or Dark is preselected. Missing or unsupported appearance stays unset until an explicit choice. Electron follows the OS for transient bootstrap and when the durable preference is unset. System is available as an explicit choice; it is not assigned as a durable default. Existing development profiles without an onboarding marker keep their current preferences.

Electron main sets `nativeTheme.themeSource` and Chromium updates `prefers-color-scheme` as effective appearance changes. Wizard preview is transient and does not persist anything. During an onboarding save the preview remains visible and the controls are disabled. Recoverable errors keep the wizard available, and disconnect or quit clears the transient choice. On ready, the desktop applies the engine's read-back preference. OS Light or Dark never replaces a durable System setting. [Electron nativeTheme](https://www.electronjs.org/docs/latest/api/native-theme)

## Transport

The additions are optional within protocol 1.0:

| Method | When | Contract |
| --- | --- | --- |
| `session.describe` | Before inspection | Reports the binary, RPC, capabilities and catalog without accessing the profile. |
| `onboarding.inspect` | Before opening the profile | Returns the destination state and an existing, upgrade, fresh, legacy, unavailableLegacy or blocked plan, supported locales and the catalog revision. A legacy plan includes the snapshot token and summarized preview. |
| `onboarding.complete` | After inspection and before opening the profile | Takes mode, token for migration, catalogRevision, locale and appearance. Returns a bounded result code such as Completed, SourceChanged, InvalidIdentity, DestinationExists or StagingFailed. |
| `preferences.appearance.get` | After initialization when advertised | Returns the stored appearance as light, dark, system or null. |

Request framing, process ownership and serialized execution remain as documented in [IPC protocol](ipc-protocol.md). The migration CLI and initialization parameter shape are unchanged.

## Design and limitations

The wizard runs in the existing desktop window and uses the approved Midnight enamel monogram. Personalization and preview panels wrap their text and controls, include visible focus and use native radio and select inputs. A language change stays local until a staged profile is accepted. Unexpected process failure uses the existing connection diagnostics and retry path. Source selection from renderer paths, an application settings page, nonstandard OS theme controls and general game-side management are outside this milestone.

See [legacy migration](legacy-migration.md) for recovery guarantees, [localization](localization-infrastructure.md) for catalog tooling, and [application layer](application-layer.md) for state and service ownership.

## Original Task 12 validation record

Windows x64 with disposable v2 profiles, anonymized legacy data and fixture games. The source bytes or hashes remained unchanged in the migration and retry cases. The full engine and frontend suite left no owned processes after validation.

| Suite | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| Localization | 39 | 0 | 0 |
| Application | 25 | 0 | 0 |
| Services | 637 | 1 | 0 |
| Storage | 28 | 0 | 0 |
| Headless including migration, recovery and onboarding | 62 | 0 | 0 |
| Frontend unit and bridge | 23 | 0 | 0 |
| Direct real-engine frontend client | 1 | 0 | 0 |
| Packaged Electron smoke including onboarding | 9 | 0 | 0 |

From the engine root:

```powershell
$generator = 'Tools/LocalizationResourceGenerator/src/LocalizationResourceGenerator'
dotnet build "$generator/LocalizationResourceGenerator.csproj" -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
dotnet "$generator/bin/Release/net10.0/LocalizationResourceGenerator.dll" --generate src/IronyModManager/Localization/en.json src/IronyModManager.Shared/LocalizationResources.cs
dotnet "$generator/bin/Release/net10.0/LocalizationResourceGenerator.dll" --check src/IronyModManager/Localization/en.json src/IronyModManager.Shared/LocalizationResources.cs
dotnet build IronyModManager.sln -c Release -p:Platform=x64 -m:1 --disable-build-servers -p:UseSharedCompilation=false -p:UsedAvaloniaProducts=
foreach ($project in @('Localization','Services','Storage')) {
    dotnet test "src/IronyModManager.$project.Tests/IronyModManager.$project.Tests.csproj" -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
}
foreach ($project in @('Application','Headless')) {
    dotnet test "src/IronyModManager.$project.Tests/IronyModManager.$project.Tests.csproj" -c Release -m:1 --no-restore --no-build
}
git diff --check
```

From the frontend root:

```powershell
npm run localization:sync -- ../IronyModManager
npm run localization:check -- ../IronyModManager
npm run version
npm run typecheck
npm run lint
npm run format:check
npm run test
npm run build
npm run package
$env:IRONY_ENGINE_EXE = (Resolve-Path ../IronyModManager/src/IronyModManager.Headless/bin/Release/net10.0/IronyModManager.Headless.exe).Path
npm run test:engine
$env:IRONY_ONBOARDING_SCREENSHOTS = '<external-screenshot-directory>'
npm run test:smoke -- --output <temporary-test-results-directory>
git diff --check
```

The frontend projection matches all seven authoritative catalogs, including the 30 manually translated onboarding keys. The Windows executable and ASAR report `0.1.7-alpha`. The Application and Headless dependency manifests have no presentation dependencies, and Application has no Headless or JSON-RPC runtime dependency.

The packaged tests verify real Light and Dark rendering, native System selection and restoration, changed-source retry, authoritative discovery and safety locking after setup. Playwright's default Light emulation is disabled in the appearance tests so Chromium's measured scheme follows Electron. The screenshots were inspected in the actual packaged wizard. Linux, macOS, live game installations, OS appearance toggles and abrupt power-loss recovery at publication remain unqualified.

## Existing schema 2 or 3

An upgrade inspection requires profile.upgrade.v4 and migration.close and an explicit desktop decision bound to the reviewed plan. Closing leaves the input intact. Send upgradeToken on session.initialize for that input only. Do not send onboarding.complete or adopt an occupied path as new. A changed input, missing confirmation or lost response requires another inspection. A schema 3 store follows normal existing-profile validation, including markerless stores. See [profile persistence](profile-persistence.md#collection-schema-3).


During coordination, close all guarded v1 instances for this OS account. The user can decline locally or close setup. Reinspect after closure. Only a new offline review and confirmation on the same connection authorizes migration. A response to a close request never attests persistence. See [the ownership protocol](compatibility-reconciliation.md).
