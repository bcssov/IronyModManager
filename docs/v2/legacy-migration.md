# Task 3 legacy migration preview

The engine has an explicit, read-only preview entry point and a separate application-store migration command. It runs before normal headless composition, so it opens neither a v2 profile nor the v1 Jot tracker. It produces a plan for review without staging or publishing data. [V2 migration design](architecture-discovery.md#storage-identity-and-the-first-run-migration-wizard)

## Running the preview

```powershell
IronyModManager.Headless migration-preview <absolute-v1-profile> --schema 1.28 --mod-root Stellaris <absolute-v1-mod-directory>
```

Pass the directory containing the v1 database files. Omit `--schema` to select the highest supported schema in that directory. Use `--schema unversioned` to select `Database.json` explicitly. The inventory also lists unsupported or future versions for diagnosis. For separate artifact diagnostics, supply each artifact root explicitly with `--mod-root GAME DIRECTORY`. Use the actual v1 mod or custom mod directory, such as a Stellaris profile’s `mod` directory. For games that store generated JSON descriptors separately, also supply their `irony-mod` directory. Multiple roots can be supplied for a game. The reader reports ambiguous patch locations.

The command writes a JSON preview with store candidates, the selected source snapshot, typed profile and collection details, per-collection patch inspection and proposed actions. Exit 0 means the selected snapshot could be read, including previews whose status is `needsReview`. Exit 1 means no supported snapshot was selected, the source was unreadable or the invocation failed. Paths and mod identities in the preview are local user data. Stored launch arguments and external editor commands are omitted.

## Confirmed store formats and compatibility

The initial source reference is v1.28.115. V1 writes a major/minor-named `Database_1.28.json` with a sibling `.json.tmp` during replacement. The payload is a Jot array of `Type`, `Name` and `Value` records. An optional `InternalStorageDateId` record is used to compare snapshot freshness during write recovery. A standalone readable store is eligible without it. With two readable snapshots, the preview selects the newer one when both timestamps are comparable, or the main file on a tie. If either timestamp is missing or invalid, it previews the main file and reports that recovery order needs review. When only one snapshot can be read, it previews that copy. It reports invalid candidates and does not fall back silently to an older schema if the selected schema is unreadable. [V1 JsonStore](https://github.com/bcssov/IronyModManager/blob/v1.28.115/src/IronyModManager.Storage/Store/JsonStore.cs)

The owner’s archive contained 29 readable JSON store envelopes from unversioned v1 through v1.28. The first snapshot with a recovery timestamp in that archive was v1.21. Later stores added collection fields, game settings, preferences and mod aliases, and the collection and game-settings type hints appeared in both interface and concrete forms. The same reader covers unversioned v1 and v1.1 through v1.28, including snapshots with no recovery timestamp. The test corpus includes anonymized derivatives of all 29 snapshots. Additional, purpose-built fixtures cover main/temp recovery, populated aliases, unavailable descriptor references and patch artifacts. The owner’s originals remain outside the repository. [Anonymized test corpus](../../src/IronyModManager.Headless.Tests/Fixtures/LegacyMigration)

V1 populates existing model instances when deserializing, so omitted properties can retain model defaults. The preview follows those additive semantics for known keys and defaults such as enabled collection patches and the new diff viewer. It binds only to known preview types and treats stored CLR names as compatibility metadata. Unknown top-level entries are reported, added object fields are tolerated, and unreadable recognized entries prevent use of that snapshot. Eligibility is based on the recognized v1 envelope and supported file naming range. Recovery metadata affects candidate selection independently of payload compatibility.

## Essential identities

Snapshot selection evaluates the envelope, recognized types and recovery dates first. The selected projection must then pass one Headless rule set before it can receive a review token. A missing, null, empty or whitespace-only lookup key rejects the entire import, including a null record. The first problem names the field and the one-based row within that entry.

| Entry | Required when a row exists | Preserved flexibility |
| --- | --- | --- |
| `GameSettings` | `Type` | No registration or installation check. A missing settings list is valid. |
| `ModAliases` | `Game` and `DescriptorFile` | `NameOverride` is separate from the lookup key. |
| `ModCollection` | `Game`, `Name` and each descriptor in `Mods` | An empty collection, unavailable mod, absent optional parallel metadata or null source-ID slot remains legal. |

Unknown nonblank identities retain their spelling. Optional preferences such as the active game do not establish row identity. Validation neither probes game paths nor tries to infer an identity from another row. Existing field dispositions still govern migration of non-identity fields.

A semantic failure produces an unreadable CLI preview with an `InvalidIdentity` issue, no profile and no token. A structurally readable preferred snapshot with invalid identities blocks import even if an older snapshot exists. The existing recovery rules still apply to structurally unreadable snapshots. A confirmed migration encountering this failure on initial inspection returns `InvalidIdentity` before staging. A source change during staging invalidates the token and returns `SourceChanged`. There is no implicit partial import.

The engine applies the same checks to the loaded database while holding the profile lock, including the independent staged reopen. The staged comparison also verifies fidelity of the persisted projection. This covers essential lookup keys without running the live workspace or making an assertion about every future workflow.

## Recovering an affected profile

On an existing profile, `session.initialize` reports `-32016` before game startup if an essential identity is invalid. The engine releases the lock and leaves the store in place. Retry on the unchanged profile repeats the diagnostic. This also applies to profiles without onboarding markers.

1. Close Irony and any writer. Keep the affected directory and the original v1 source intact. Back them up separately. Record the field and row from the diagnostic.
2. Choose a new, empty, unlinked parent outside all source, game and original profile directories. Use its absolute path for `IRONY_ENGINE_PROFILE_ROOT` in the desktop launch environment, or for `--profile-root` with Headless.
3. For a known-good v2 backup, copy its complete `IronyModManager-v2` directory into this empty parent while offline. For v1 recovery, leave the parent empty and set `IRONY_LEGACY_PROFILE_ROOT` to a separate, valid backup or corrected export. Review and explicitly confirm the import. Never copy individual store entries between profiles.
4. Verify startup, the game list and selected settings again after restarting with the same configuration. Keep the original until all required state has been accounted for. A v1 reimport cannot recover later v2-only changes. Without a usable backup, retain the original and request assisted recovery. Starting fresh creates an independent empty profile.

The current desktop uses trusted launch configuration. No in-place repair, automatic reset, record deletion or merge occurs. See [destination classification and explicit handoff](first-run-onboarding.md#destination-inspection-and-handoff) for occupied, invalid or competing profiles. Compatibility qualification before publication remains #80. See the [Task 17 evidence](task-17-validation.md).

## Data and artifact handling

Task 11 adds `mappedPreferences` to an eligible preview, with `locale`, `localeStatus`, `appearance` and `appearanceStatus`. Each status is `mapped`, `missing`, or `unsupported`. The original profile data in the preview remains available for review. Both preview and execution use the same normalized mapping on the selected, revalidated snapshot.

| Source data | Preview and proposed action |
| --- | --- |
| Collections and load orders | Keep the exact stored descriptor order and separate name, ID, and path metadata. Preserve missing and unchecked entries. Descriptor presence is checked against supplied roots and does not establish that the mod is usable. |
| Aliases, preferences and game configuration | Preview known persisted values and field names. Revalidate paths and review which settings have v2 equivalents. Launch and editor configuration is reported by presence. |
| App and window state | Show known state and stored field inventory. Review which values should survive the frontend change. |
| Conflict Solver state and generated patches | Look for the v1-generated patch name under supplied roots. Inspect its descriptor, top-level generated entries and primary `state.json` or gzip `state.irony` in v1 read order. Record resolve/ignore counts, mode, load order and language metadata. List temporary and backup patch states for review without restoring them. |
| External conflict history | Derive the v1 `state_conflict_history/<definition type>/<sanitized ID>.txt` path for each history entry. Report file presence and distinguish inline history. A missing external file remains a visible review item. |
| Game indexes and parser caches | Rebuild derived game index databases, parser `StoreCache` and search indexes. Keep durable Conflict Solver decisions and history separate from disposable indexes. |
| Installed mods, launcher databases, logs and locks | Leave them outside profile migration. |

## Safety and open decisions

The preview uses absolute, explicitly supplied roots, validates artifact path components, rejects reparse points along inspected paths, and bounds encoded and decoded snapshots to 64 MiB each. Stored game, launcher and mod paths are displayed as metadata only. Files are opened for reading. Generated entries are inventoried only at the patch directory’s top level. External conflict-history text and mod payloads are left unopened.

Preview a quiescent v1 profile. A read-only scan of multiple directories is not an atomic snapshot, and a writer could change the data after inspection. Execution revalidates the selected schema, file fingerprint and destination. Concurrent link or directory replacement remains outside the supported operating conditions. Linux and macOS filesystem behavior and real patch/history inventories need additional validation.

## Executing the application-store migration

```powershell
IronyModManager.Headless migration-preview <absolute-v1-profile> --schema 1.28
IronyModManager.Headless migrate-profile <absolute-v1-profile> --schema 1.28 --profile-root <existing-v2-parent> --expect <snapshotToken> --confirm
```

The preview token binds the selected file path and exact snapshot bytes plus the selected main/temp candidate paths and available hashes. The CLI acquires exclusive admission and prints a fresh offline plan to stderr. After reviewing it, enter its new digest on stdin in the same process. Use --steam-root for an isolated Steam location. The folder must exist. Without the argument the engine looks for the installed Steam. Use the same source and schema for execution. The destination is `<existing-v2-parent>/IronyModManager-v2`. The parent must exist and be an unlinked directory. Migration refuses an occupied destination, source/destination overlap or overlap with a game or mod directory recorded in the source. For each collection it looks for the patch in the `mod` folder of the game data folder and in the custom mod folder. If the source has no game data folder, the launcher settings of the installed game provide it. Otherwise the standard Paradox folder of the game is used. After confirmation it places locks and temporary pending files in those folders, and an ownership record and marker for each patch it finds. It does not read installed mods or the contents of patches. Exit 0 means the application store was published. Exit 1 reports a structured rejection or failure with a reason when the command arguments could be parsed. The result includes the selected source and the field dispositions.

The command reopens the source before staging and again before publication. It writes through `IStorageProvider` in a unique sibling directory, with game startup hooks disabled. It creates a fresh v2 container to reopen that directory and compare collections, aliases, game settings and preferences. Only after validation does it publish the staged directory and its flushed `legacy-migration.json` marker through a same-filesystem move. A graceful failure attempts to remove its own stage. Process termination can leave an isolated `.irony-v2-migration-*` directory. Only an unjournaled orphan can be bypassed. A pending journal requires coordinated recovery before retry. A repeated request after publication refuses the existing profile and preserves its data.

### Field dispositions

| Persisted data | Disposition |
| --- | --- |
| Collection name and game, selection, ordered descriptors, name/ID/path metadata, generated merge reference, patch-enabled flag | Migrate. Preserve exact order, including unavailable descriptors and existing references. Missing values use the existing model defaults, including enabled collection patches. |
| Mod aliases | Migrate game, descriptor and override name. |
| Per-game configuration | Migrate game key, paths, refresh and close preferences and launch arguments. These are stored as settings. Migration never launches anything and later workflows remain responsible for validating them. |
| Reusable preferences | Migrate preferred game and locale, Conflict Solver language choices and their explicit-selection flag, and merge naming templates. When the legacy language list is absent, keep the storage provider’s default. |
| Legacy theme appearance intent | Task 11 supersedes the earlier exclusion. Map `Light`, `FluentLight` and `MaterialLight` to `light`, and `Dark`, `FluentDark` and `MaterialDark` to `dark`. Missing or unsupported identifiers leave Appearance unset. V2 can also persist `system` by explicit choice. |
| Window size, position and maximized state | Migrate. The desktop reads them once through `preferences.window.v1` and then keeps its own values. |
| Other desktop UI state, raw theme identifiers, notification placement, diff colors, onboarding prompt and v1 updater state | Exclude. V2 retains appearance intent through the semantic mapping above. |
| External editor configuration and unrecognized persisted fields | Defer and report explicitly. External editor configuration requires a v2 workflow and reauthorization. |

The profile commit and external ownership conversion form a recoverable sequence. Leave patch contents and directory names in place. Add the identity marker and sidecar for present patches. See [recovery order](compatibility-reconciliation.md).

Supported legacy locale IDs are restored without using the OS locale. A region-qualified locale may map to the matching bundled ISO language. Unsupported or absent locale remains unset on disk and starts in English. Conflict Solver game languages are preserved independently. Mapped preferences are included in staged store validation. Existing v2 profiles can lack Appearance and are never force-migrated. See [Task 11](localization-infrastructure.md#legacy-migration-and-appearance).

### Recovery limits and next milestone

The profile commit is on one filesystem. Ownership may span volumes. During RPC onboarding the [last cancellation checkpoint](ipc-protocol.md#command-outcomes-and-reconciliation) follows offline plan revalidation and precedes the journal. The standalone migration command does not participate in RPC cancellation. The snapshot token covers the selected path and file bytes, while revalidation repeats selection so a newly preferred temporary snapshot is detected. Preview and publish remain separate filesystem operations. Close v1 or use a consistent snapshot, and select a parent that other processes will not repoint or modify. Windows fixtures cover process interruption and a destination appearing during staging. Linux/macOS rename behavior and power-loss durability need qualification on the intended filesystems.

[First-run onboarding](first-run-onboarding.md) now supports a configured source and destination with explicit confirmation. Qualify error and retry behavior on each supported platform before exposing live profiles. Evaluate existing game-side Conflict Solver persistence independently.

## Validation

The Windows Release x64 solution build completed with zero warnings and errors. All 28 headless process tests passed, including a pass over the anonymized corpus and cases with uncertain main/temp recovery order. Earlier in Task 3, 28 storage regression tests passed and the framework-dependent distribution retained 104 library entries with no desktop presentation dependencies. The rebuilt CLI previewed all 29 original snapshots, including 21 without a recovery timestamp. Collection names, exact descriptor order and alias counts matched the sources. SHA-256 checks confirmed all 29 original files were unchanged.

Task 4 passed the Windows Release x64 solution build with no warnings or errors, 35 headless process tests and 28 storage regression tests. Each supported fixture was migrated into its own disposable profile, validated through the v2 storage provider, and opened through normal headless startup. Tests checked names and game identities, exact load orders, selection and patch settings, mod source IDs, game configuration and reusable preferences. The corpus source hashes were unchanged. A separate populated fixture covered aliases and disabled patches.

| Source format | Migrated and reopened |
| --- | ---: |
| Unversioned v1 | 1 of 1 |
| v1.1–v1.20 | 20 of 20 |
| v1.21–v1.28 | 8 of 8 |

Additional process tests exercised main/temp recovery, missing and corrupt data, unsupported schema, stale confirmation tokens, source mutation during staging, unsafe paths, terminated staging, a destination created during staging, safe retry and refusal to overwrite a published profile.

[Task 12 onboarding](first-run-onboarding.md#publication-and-completion) uses the same preview token, staging validation and publication. Onboarding choices are included in the staged profile before validation. Only onboarded profiles get the separate onboarding marker. Direct CLI migration retains the earlier behavior.

## Collection destination

V1 database files remain read-only. Staging writes [schema 4](profile-persistence.md#collection-schema-4) even without collections. The patch reference is derived once from the original name. If an absent drive or patch returns later, use Irony v1 export followed by explicit v2 import under #63. Never attach it by path or rerun the wizard over an existing store. The import UI and its physical installation transaction remain pending.
