# Task 3 legacy migration preview

The engine has an explicit, read-only preview entry point. It runs before normal headless composition, so it opens neither a v2 profile nor the v1 Jot tracker. It produces a plan for review without staging or publishing data. [V2 migration design](architecture-discovery.md#storage-identity-and-the-first-run-migration-wizard)

## Running the preview

```powershell
IronyModManager.Headless migration-preview <absolute-v1-profile> --schema 1.28 --mod-root Stellaris <absolute-v1-mod-directory>
```

Pass the directory containing the v1 database files. Omit `--schema` to select the highest supported schema in that directory. Use `--schema unversioned` to select `Database.json` explicitly. The inventory also lists unsupported or future versions for diagnosis. Supply each artifact root explicitly with `--mod-root GAME DIRECTORY`. Use the actual v1 mod or custom mod directory, such as a Stellaris profile’s `mod` directory. For games that store generated JSON descriptors separately, also supply their `irony-mod` directory. Multiple roots can be supplied for a game. The reader reports ambiguous patch locations.

The command writes a JSON preview with store candidates, the selected source snapshot, typed profile and collection details, per-collection patch inspection and proposed actions. Exit 0 means the selected snapshot could be read, including previews whose status is `needsReview`. Exit 1 means no supported snapshot was selected, the source was unreadable or the invocation failed. Paths and mod identities in the preview are local user data. Stored launch arguments and external editor commands are omitted.

## Confirmed store formats and compatibility

The initial source reference is v1.28.115. V1 writes a major/minor-named `Database_1.28.json` with a sibling `.json.tmp` during replacement. The payload is a Jot array of `Type`, `Name` and `Value` records. An optional `InternalStorageDateId` record is used to compare snapshot freshness during write recovery. A standalone readable store is eligible without it. With two readable snapshots, the preview selects the newer one when both timestamps are comparable, or the main file on a tie. If either timestamp is missing or invalid, it previews the main file and reports that recovery order needs review. When only one snapshot can be read, it previews that copy. It reports invalid candidates and does not fall back silently to an older schema if the selected schema is unreadable. [V1 JsonStore](https://github.com/bcssov/IronyModManager/blob/v1.28.115/src/IronyModManager.Storage/Store/JsonStore.cs)

The owner’s archive contained 29 readable JSON store envelopes from unversioned v1 through v1.28. The first snapshot with a recovery timestamp in that archive was v1.21. Later stores added collection fields, game settings, preferences and mod aliases, and the collection and game-settings type hints appeared in both interface and concrete forms. The same reader covers unversioned v1 and v1.1 through v1.28, including snapshots with no recovery timestamp. The test corpus includes anonymized derivatives of all 29 snapshots. Additional, purpose-built fixtures cover main/temp recovery, populated aliases, unavailable descriptor references and patch artifacts. The owner’s originals remain outside the repository. [Anonymized test corpus](../../src/IronyModManager.Headless.Tests/Fixtures/LegacyMigration)

V1 populates existing model instances when deserializing, so omitted properties can retain model defaults. The preview follows those additive semantics for known keys and defaults such as enabled collection patches and the new diff viewer. It binds only to known preview types and treats stored CLR names as compatibility metadata. Unknown top-level entries are reported, added object fields are tolerated, and unreadable recognized entries prevent use of that snapshot. Eligibility is based on the recognized v1 envelope and supported file naming range. Recovery metadata affects candidate selection independently of payload compatibility.

## Data and artifact handling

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

Preview a quiescent v1 profile. A read-only scan of multiple directories is not an atomic snapshot, and a writer could change the data after inspection. Future publication must revalidate the selected schema, files, destinations and source fingerprints before writing, and handle link races or path replacement at commit time. Linux and macOS filesystem behavior and real patch/history inventories need additional validation.

A candidate for Task 4 is a recoverable staging and publication contract on disposable fixtures. Agree on the precise fields to transfer, patch destination mapping, how to resolve ambiguous or missing artifacts, and the retry/rollback model. Exercise the staged manifest, source revalidation and failure recovery before any wizard or live-data operation.

## Validation

The Windows Release x64 solution build completed with zero warnings and errors. All 28 headless process tests passed, including a pass over the anonymized corpus and cases with uncertain main/temp recovery order. Earlier in Task 3, 28 storage regression tests passed and the framework-dependent distribution retained 104 library entries with no desktop presentation dependencies. The rebuilt CLI previewed all 29 original snapshots, including 21 without a recovery timestamp. Collection names, exact descriptor order and alias counts matched the sources. SHA-256 checks confirmed all 29 original files were unchanged.
