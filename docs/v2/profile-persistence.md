# V2 profile persistence and retry

[Task 16 / #76](https://github.com/bcssov/IronyModManager-v2/issues/76) covers the application profile in a single owning process. The contract applies to the production `IStorageProvider` resolved by the engine. It covers app state, game settings, mod collections, aliases, preferences and window state. Runtime registrations (games, themes, notification positions), launcher files, generated descriptors, patches and caches have separate lifecycles.

## What a successful setter means

1. A getter maps the current value to a detached draft. Edit the draft freely. Nothing is queued and no disk IO is requested by these edits. Finish editing before calling the corresponding setter. Callers must not mutate inputs concurrently with mapping.
2. Each setter takes the shared storage lock, maps a replacement and compares it with the current committed model. An equivalent request returns successfully without assigning the property or writing. Both a reopened value and the defined model default for a missing entry count as established state.
3. For a changed value the database proxy keeps the previous reference, raises the changing notification and assigns the replacement. The changed notification synchronously invokes Jot. It serializes the whole tracked profile through JsonStore, writes a unique sibling temporary file, flushes it and replaces the v2 file. Successful replacement is the file commit point. There is no fallible temporary-file cleanup after a successful move.
4. If the synchronous notification fails, the interceptor restores the previous property directly on the underlying database object before propagating the exception. This bypasses interception, so recovery neither re-enters Jot nor writes a compensating snapshot. No rejected draft is retained by storage. A failed cleanup can leave an unused temporary file. The primary file is the only input on reopen.

The application must still handle a returned refusal or thrown exception. It may retry the same draft explicitly. Repeated failures propagate again. An unrelated setter sees the last successful values, so it cannot incidentally persist an earlier rejected edit. Passing an old draft to a later setter is an explicit replacement, including any edits still in that draft. Retrieve a fresh draft before unrelated edits. There is no merge of competing drafts or revision check here.

### Ownership assumptions

- [Storage](../../src/IronyModManager.Storage/Storage.cs) is the exclusive production writer of tracked [Database](../../src/IronyModManager.Storage/Database.cs) properties. Keep the database graph private. Direct mutation of `IDatabase` members and in-place mutation of stored lists bypass this contract.
- The [storage interceptor](../../src/IronyModManager.Storage.Common/PropertyChangedInterceptor.cs) assumes plain replaceable properties and the [synchronous persistence registration](../../src/IronyModManager.Storage/DIPackage.cs). Jot is the sole production changed-event subscriber. Do not add a throwing post-commit subscriber, asynchronous persistence, or a reentrant writer to that notification. A post-commit error cannot be rolled back by restoring memory. Deliver workflow notifications after the setter succeeds.
- [Mapping](../../src/IronyModManager.Storage/MappingProfile.cs) copies nested collection source IDs in both directions. Each entry preserves Steam and Paradox IDs, position and a possible null slot. [DIConverter](../../src/IronyModManager.Storage/Store/DIConverter.cs) preserves that slot on reopen. The optimized ordered list comparison covers both ID properties. Extend it and the tests if the source ID contract grows. Other shapes retain the standard comparison.
- [V2JsonStore](../../src/IronyModManager.Storage/Store/V2JsonStore.cs) uses the existing store identity and schema 4. Each of schemas 2 and 3 is migration input only. The profile lock and a stable, writable local filesystem are assumed. There is no extra validation read on every setter, detection of an external replacement during a session, directory flush guarantee across power loss, or recovery protocol for a filesystem reporting an ambiguous rename result.

## Workflow boundaries

A successful locale change applies the culture after storage success. An IO refusal leaves the active culture unchanged and maps to RPC error `-32014`. An identical retry must reach storage again. React consumes the accepted result. An unchanged locale already established in both layers can short-circuit in Application.

`GameService.Save` saves game settings, then preferences. The first commit can remain after a second-write failure. The active game comes from the previous preference until a successful retry. Collection list replacement is one setter, independent of subsequent file operations. Migration still uses a separate staging host and validates a reopened profile before publishing the directory.

[#79](https://github.com/bcssov/IronyModManager-v2/issues/79) defines [cancellation checkpoints and reconciliation](ipc-protocol.md#command-outcomes-and-reconciliation). The locale command closes cancellation before entering the setter. Partial completion across independent setters requires explicit domain readback. [#59](https://github.com/bcssov/IronyModManager-v2/issues/59) now exposes [two separate commands](application-layer.md#guarded-game-transitions). SaveActivePreference changes only selection. SaveConfiguration replaces the settings entry for the active game. Both preserve setter rollback, retry and unchanged suppression. A changed setter may rewrite Jot metadata including InternalStorageDateId. A combined legacy save can still partially commit and requires independent readback. [#61](https://github.com/bcssov/IronyModManager-v2/issues/61) owns remaining membership and order transitions. No atomic multi-setter operation, automatic retry or command replay is implied. A timeout is insufficient evidence of failed persistence.

## Selecting a stored collection

Task 27 uses one SetModCollections replacement over the entire detached list in original storage order. Only IsSelected flags for the current game change. No setter runs for an already active target. A failed replacement leaves the prior committed flags and catalog revision usable. The profile lock and single workspace writer are preconditions. Neither multi-setter transactions nor external file editing are supported. See [lifecycle and future representation](task-27-validation.md).

## Reading historical collections

The parallel lists reflect incremental additions to v1. Older profiles can contain just Game, Name, IsSelected and Mods. The historical fixtures show ModNames from 1.2, ModIds from 1.22 and ModPaths from 1.24. Retain the source and convert each column independently. The descriptor list supplies every occurrence, including duplicates. Consult each optional list independently only when its count matches. A null slot stays at its original index. Never zip to the shortest list, shift metadata across an absent slot or backfill storage while browsing. Task 28 converts the historical columns before workspace access. See [collection reads](application-layer.md#collection-reads).

## Regression evidence

- [Real profile tests](../../src/IronyModManager.Application.Tests/GameWorkspaceProfileTests.cs) exercise all six setters against the composed store, block replacement twice, verify equality without writes, inspect a subsequent unrelated snapshot, retry and reopen. They also cover mutable IDs, languages, order, a null source slot and failure of the second game-selection write.
- [Process tests](../../src/IronyModManager.Headless.Tests/IpcProcessTests.cs) repeat the locale failure, check effective culture, restore writes, verify the on-disk preference before shutdown and query a fresh host.
- [Implementation and validation record](task-16-validation.md) includes actual write counts and the packaged application check.

## Collection schema 4

All new stores carry a migrationReceipt, including an empty fresh store. A v1 import writes schema 4 directly. Schemas 2 and 3 require explicit offline review before opening. Under the profile lock the engine checks the fingerprint, validates a sibling conversion, checks the original again and replaces it with a unique *.schema2.bak or *.schema3.bak backup. A normal direct CLI open cannot authorize conversion. Use the wizard. Never automatically restore backups over an enrolled store. Preserve the receipt on every ordinary write. See [ownership and recovery](compatibility-reconciliation.md).

Each collection stores a random 256-bit CollectionId and one PatchDirectoryName. Conversion pins the historical sanitized leaf from the original full name. New rows reserve IronyModManager_ plus a random GUID in N format. MergedFolderName identifies a different artifact. PatchModEnabled governs use at Apply time. Each row has its own OwnershipId. Only a verified OwnershipRoot plus matching slot and marker permits using an existing physical patch. A moved or restored data folder updates OwnershipRoot after the same exact proof. Enrollment inspects effective roots and marks existing patches in place. Local ownership identifiers do not travel in a portable collection export.

Members is the authoritative ordered slot vector. Fields is a prefix mask per column (descriptor 1, name 2, path 4, source 8). A set bit with a null metadata value preserves a null slot. Empty, missing and whole-null optional columns contribute no slots. A longer metadata tail adds no occurrences. A short column remains short, so it cannot change the matching rules. The historical enumerable accessors are projections over the vector. Never infer values from neighbors. Reordering remains a separate contract.

A physical edit binds collectionCommit to SHA-256 of the outstanding collection-work.json during the same profile replacement. It is local recovery evidence with no replay semantics. See [effects and recovery](task-28-validation.md).


## Explicit membership edits

[Task 29](task-29-validation.md) uses the existing schema 4 vector. The collection ID and library revision scope each original one-based occurrence position. Selection never grants permission to replace a different row. Compare the selected stored row, ownership binding and all member fields to the reviewed snapshot. Work on one detached profile list and call SetModCollections once after admission. An all-present add returns unchanged. Keep the existing receipt and patch references, with no collection-work journal, patch access or new durable ID.

Remove the entire descriptor slot in descending position order. Appending inserts before any excess metadata tail. A new member in an empty collection starts all four columns. Otherwise extend each column only if its prefix reaches the insertion point. Preserve absent bits, real null slots and surplus values. A shorter column cannot take new metadata after a hole. Removing the last unmatched descriptor can align a previously short column, so always resolve the resulting collection again. These rules preserve the historical descriptor-first resolver and avoid manufacturing historical values.

## Order-only mutations

[Task 30](task-30-validation.md) permutes complete schema 4 descriptor slots. Preserve all optional values, duplicate occurrences and the entire surplus metadata tail. Each successive Fields mask must remain a subset of its predecessor. Reject a final permutation that breaks the invariant without padding, truncating or writing. Compare the entire sequence using StoredMember.ContentComparer. Swapping indistinguishable records is unchanged. For changed content recheck the context, selected draft and safety policy before BeginCommit and one SetModCollections. Failed replacement leaves prior state intact. Order edits do not authorize any physical patch action, journal, migration or identity change. The profile keeps its independent receipt and CRUD recovery contract.

## Collection history and filter edits

[Task 31](task-31-validation.md) keeps schema 4. A header edit, direct checkbox, move, saved sort, undo or redo shares one detached candidate, final context and safety checks, cancellation checkpoint and at most one collection setter. Do not touch patch files, ownership bindings or migrationReceipt. The separate collectionCommit evidence continues to serve physical CRUD recovery only.

The active workspace holds two in-memory stacks. Each delta stores a start and both complete changed slices after dropping the common prefix and suffix. Check the expected slice against the current stored members before restoring. This retains fields, duplicate occurrences, virtual references and metadata tails without re-resolving a historical row. The schema prefix rule still applies. Commit advances the cursor, a new effective edit clears redo, and a failure or unchanged result leaves both stacks intact. The saved sequence survives restart. History does not. Effective selection changes, lifecycle edits and replacement of the library context clear the stacks. A scan alone does not.

## Task 35 workspace contract

Schema 4 gains an optional collectionEpoch. Retain the epoch on unrelated profile writes. Treat working-collection.bin as recovery evidence and installed-cache as disposable. Never remove the former as cache cleanup. The earlier immediate-save descriptions apply to unnegotiated clients and physical operations. See [workspace snapshots](workspace-snapshots.md) for the current contract and qualification limits.

## Games without descriptor files (#120)

Collections and aliases keep their stored `irony-mod/<leaf>.json` keys. The keys are opaque identities, so there is no schema change or migration, and no such file has to exist. The installed catalog is a rebuildable cache with a new format for these games. A catalog written by an earlier build is ignored and the next scan writes a new one. Until then nothing cached is shown. Order and aliases come from the profile. A stored member whose folder is not found stays in place as missing.

Steam Workshop folders are registered at engine start only when they exist. A folder lost while the engine runs locks the game. After a restart it is no longer a registered source, so the game does not lock and its members read as missing. For games without descriptor files this holds also when the whole disk is gone, as in v1. Games with descriptor files still lock when a registered path is on an unavailable disk, while v1 does not. Paths stored in collections never lock a game. For games without descriptor files a mod folder may be a working junction or symbolic link, as in v1. It is only read through the link. A broken link still locks, and every path that Irony writes refuses links.

## Keyboard shortcuts (#67)

Preferences store only the changed keys, as a JSON object from action to keys. The window owns the list of actions, the default keys and the keys it refuses. An unknown action, unusable keys or an unreadable value count as unchanged and never keep the profile closed. V1 has no such setting, so nothing migrates.

## Patches of deleted collections (#135)

`kept-patches.json` in the profile folder lists the patches that stayed after their collections were deleted. It exists only while there is one. Schema 4 does not change, and collections that exist do not grow. An older v2 build neither reads nor removes the file, and the ownership record beside each patch folder keeps protecting the folder from it.

An entry has the game, the name of the collection, the name of the patch folder, its owner, the identity of the mod folder, the full path at that time and the time of the deletion. The path is only shown. The identity only tells a deleted patch from one in a mod folder that is not set any more. A moved or restored folder is proven by its record, its marker and its name. `Next` names the collection that a running link gives the patch to, and `Deleting` marks a permanent deletion. An entry counts only while no collection of the game names the same folder. This order makes each stop recoverable:

1. Keep: write the entry, save the collections without the deleted one, remove the descriptor.
2. Link: write `Next`, replace the owner in the record on the disk, save the collection with the folder name, remove the entry.
3. Delete: write `Deleting`, rename the folder aside, delete it with the marker last, release the record, remove the entry.

The start and every authoritative scan settle what was interrupted. A folder that was not moved aside keeps its patch, and one that was is deleted to the end. A list that cannot be read or has an unknown version is never written.
