# Installed sources and achievement observations

This contract supersedes the warm preview, second renderer inspection, initial achievement cohort and visible-row evaluation described in earlier task reports. A persistent inventory is required. The installed catalog, physical inventory and authoritative profile have separate lifetimes.

## Admission

Headless enables reconciliation at session initialization. GameWorkspace retires the old scan, occurrence projection, cancellation owner and publication state when discovery starts or effective sources change. A launch-only edit preserves the scan. A stamp or scan from a previous A remains stale after A → B → A. Inspection without refresh cannot admit a new session. An inactive game inspection cannot authorize active collection writes.

| State | Allowed | Restricted |
| --- | --- | --- |
| Reconciling or cancelled | Context, configuration repair, navigation, cancellation, retry, readback, dirty drain and exit | Activation, CRUD, membership, reorder, sort, history, bulk and native target resolution |
| Current | Existing actions subject to their own game, scan, revision, selection and ownership guards | No authority from a filename or historical path |
| Failed discovery with safety lock | Recovery, last-known display and operations previously permitted under that lock | No live path dispatch or guarded content mutation |
| Background census | Normal interaction and source-independent edits | Incomplete achievement filter cannot authorize a bulk operation |
| Repeated loss during recovery | Explicit Refresh or repair and lifecycle operations | Workspace mutations remain gated |

RPC intake refuses gated commands even if the worker would have executed them later. The selection lock serializes admission, the final command checks and commit with generation replacement. A matching inspection resolves the current working collection and installed identities together before allowing changes. Desktop interaction waits for both panels and membership correlation. Inspection failure preserves the independent safety policy. A successful recheck alone cannot remove an existing safety lock.

## Phase one

The authorized catalog path selects a supported top-level descriptor reader explicitly. Only completed enumeration can establish an empty set. It reads descriptor content, reuses parsing by digest, projects aliases and checks current payload paths. It checks inventory coverage again and compares root identities. A transient filesystem failure gets one retry. These observations cannot provide a transactional filesystem snapshot.

| Evidence | Installed and collection effect | Cache and native effect |
| --- | --- | --- |
| New or changed descriptor | Parse or restore, then bind current source | New scan and census |
| Descriptor gone from a complete inventory | Remove row, resolve historical occurrences with the usual ambiguity rules | Drop only its reference |
| Live descriptor with proven absent payload or unsupported kind | Invalid row and occurrence | No open or definitive classification |
| Root, volume or higher priority candidate inaccessible or unsafe | Preserve last-known data under restrictions, never substitute a lower candidate | No authoritative pruning |
| Replacement or relocation | Reconcile paths under existing custom, user and Workshop precedence, or the absolute binding | Reverify, retire previous native authority |
| Corrupt archive or incomplete list | Keep descriptor and report failed observation | No partial list or definitive result |
| Disappearance during census | Revoke live authority, rebind once automatically. A repeated loss requires Refresh | Reject stale replies and retain previous evidence until a complete basis exists |

Empty descriptors continue to be skipped. The scan itself only reads. The preparation that comes before it adds new mods, as in v1 (#130):

1. Check the sources and the locks.
2. Install missing and changed descriptors with the guarded installation of Check New Mods, without deletions.
3. Read the list again, reconcile the collections and admit the workspace.
4. Start the inventory in the background.

The user gets one result, so an old list is never shown as the current one. This runs at the start, after a game change and with Refresh. After a change of the collection the same installation runs in the background, and the list is read again only when something changed. Nothing is written when no mod is new, when the game is locked, when a source cannot be read, when a game is only inspected or when no profile is set up. Games with JSON descriptors get no files. Their new mods come from the read.

One mod that cannot be added does not stop the others or the start. The snapshot names it with its reason. If something has to be written and the mod folder itself takes no new file, the game is locked with WriteAccessFailure, as in v1. The list stays visible. When nothing has to be written, nothing is tried. Missing data never removes collection members. The profile, receipt, collection commit, physical patch ownership, history and flush boundaries do not participate in derived cache publication.

## Phase two

SourceCensus groups verified identities with matching reader kinds inside one profile and effective game/source namespace. The binding includes root identities, canonical representative path and physical identity. Every admitted authoritative scan performs a new census including hidden rows. Four workers process ordinary sources. Unknown-size or over 4 MiB archives run individually. Cancellation is cooperative. Directory names stream through the existing reader and ZIP/BIN names use the existing Ionic reader, excluding directory entries. The ZIP library can materialize central-directory state before the name budget is checked. No new archive parser or extraction is used.

A complete list retains spelling, case, separators and multiplicity. Sort ordinally and hash versioned UTF-8 JSON with SHA-256. A changed list is compared by a sorted multiset merge. Rename contributes one removal and one addition. An identical list says nothing about bytes, empty subdirectories, raw archive metadata, link metadata, original traversal order or future Solver validity. No file watcher runs. Changes after observation may remain unknown until Refresh, recheck, game/source replacement or restart. Presence and target identity are checked again for native open. Historical copy remains text only.

### Persistence

Storage owns source-inventory-v1 under the profile, alongside installed-cache. The scope is a digest of effective game, descriptor format and source configuration. Only one transaction owns a namespace. A detached verified array is a bounded read lease. Reader and writer share a lock and the transaction holds an exclusive file handle. No segment handle escapes the store.

A manifest envelope authenticates accidental corruption by digest, not by a secret. It carries a scope, format, generation, parent and records keyed by opaque source ID. Records carry binding, reader and encoding epochs, list generation, count, digest and ordered parts with GUID segment IDs, checked offsets and lengths. Segments seal at 8 MiB and lists can span segments. Limits are 500,000 names, 16 million UTF-16 units, 32,768 per name, 96 MiB encoded per source and 32 MiB per metadata file. Exceeding a budget never publishes a partial success.

The writer packs changed observations across one census, flushes immutable segments, validates the candidate and previous manifest basis, checks cancellation and replaces the manifest before publishing achievements. Same evidence avoids writes. A rule-only pass changes only classification metadata. An interruption can leave orphan segments, temporary files or a mismatched achievement basis. Ignore those, rebuild on the next verified pass and reclaim only owned unreachable files after publication. One sparse segment can be repacked per changed transaction when at least 64 KiB and under half live. Split records stay pinned. Reclamation is limited to 128 files per pass. Cache failure leaves verified observations usable in memory and reports degraded persistence. An open failure gets a bounded retry. Refresh retries the whole observation without replaying a domain command.

### Achievement classification

GameRegistration freezes the registered prefixes. Storage copies the schema and preserves the historical null-to-empty conversion. GameService freezes effective prefixes and recomputes the schema. RulesVersion starts at 1 per game. EvaluatorVersion is independent of reader, inventory, descriptor parser, game index and profile versions. RulesHash hashes versioned canonical JSON after case folding where OrdinalIgnoreCase agrees, ordinal deduplication and ordering. Never trim prefixes or change their separators.

| Change | Effect |
| --- | --- |
| Order, duplicates or equivalent case | Same rules |
| Add, remove, replace, version or evaluator change | Invalidate answers. Join the scan or classify a validated current-session list without walking the source again |
| Reader change | Invalidate list evidence and results |
| Missing or corrupt achievement evidence | No last-known result. Keep valid descriptor and list evidence |
| Restart or new scan | Previous results are last-known only. Establish a fresh observation before use |

Use ordinal-ignore-case StartsWith, including common_extra and nested EU5 prefixes. An empty effective prefix set matches nothing. Unavailable rules, invalid and virtual rows do not establish definitive compatibility. Empty or failed lists retain unsuccessful evaluation semantics. Persist only Compatible and NotCompatible under one schema and manifest basis. The desktop does not show provisional classifications as verified. Pending progress is aggregate. Explicit filters consume the shared observations, omit unknowns even under negation and change review identity when coverage changes. Workers already cover the entire dataset. No viewport request is needed to advance them.

An explicit achievement query on either panel requests publication as soon as the full observation and root check finish, ahead of manifest maintenance. All sources are relevant, so the query shares the existing queue and concurrency limits. A query arriving during publication waits for the terminal signal. The optional page field `coverage` carries `pending` or `incomplete`. Zero matches in these states cannot establish an empty final result. A library-bound installed query also returns an unavailable header. The collection header keeps its separate whole-collection scope. Progress alone preserves the context menu and search deadline. A manual Refresh requests a fresh census even after interrupted recovery.

## Direct discovery without descriptor files (#120)

Games whose metadata lives in the mod folder are listed from Workshop, `<data>/mod` and the custom folder. `irony-mod` is not a source. It is never read for the installed list, created or required. A mod is a folder holding `.metadata/metadata.json` at the first or second level below a source root. ZIP and BIN archives are never mods for these games. Patch folders are excluded.

A missing `<data>/mod` leaves virtual collection members and no lock. A source, mod folder or metadata file that exists but cannot be read makes the scan non-authoritative and locks the workspace. Missing data, Workshop and custom roots keep their existing lock.

Every mod keeps the key `irony-mod/<leaf>.json` that earlier versions stored. When several folders share a key it belongs to the first copy: the first Workshop root, then `<data>/mod`, then custom, then any further Workshop roots. Within one root a first-level folder precedes a nested one, then paths compare ordinally. The other copies receive a qualified key for as long as the collision exists: `irony-mod/@<root>-<16 hex>/<leaf>.json`. The hex digits are the first 16 of the SHA-256 of the mod folder path relative to its root, in UTF-8 with forward slashes. For Workshop roots, of which there can be several, the hashed text starts with the root path and `|`. Moving a Steam library therefore changes the qualified keys below it. The key is opaque and never resolved to a path. Stored collections and aliases are resolved through this rule on read and are not rewritten.

Accepted effects:

- Row selection resets for a mod whose key changes when a collision appears or disappears.
- Aliases follow keys, not folders. The alias of a vanished qualified copy applies to the mod with the plain key while that mod has none of its own. Clearing one alias can uncover another.
- When a collection holds both copies and one is deleted, its member stays as a missing member and is not applied. The other member keeps its position. The missing member can be removed, and it resolves again when its folder returns. Without a member that stands for the remaining copy, one old member falls back to it: exact key first, then the earliest position. Any other becomes a missing member. Unchecking the remaining mod, alone or with Deselect All, therefore lets a missing twin take over its folder, as in v1.
