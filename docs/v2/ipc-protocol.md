# Irony v2 stdio IPC

Protocol version **1.0** identifies the Irony RPC contract. The JSON-RPC envelope version, engine build version and storage schema are independent.

## Launch and transport

Start one headless engine per client with inherited pipes for stdin, stdout and stderr. Drain stderr independently. The RPC peer is the process that owns the inherited streams. There is no listener or endpoint discovery.

```text
IronyModManager.Headless ipc --profile-root <absolute-v2-profile-parent>
```

`--profile-root` follows the standalone CLI and defaults to local application data. The profile is `IronyModManager-v2` beneath that parent. `--steam-root PATH` supplies an existing Steam root. For a disposable run, `--game-data GAME PATH` binds one game to an explicit profile directory and omits the workshop and custom roots for that game. The override is a launch option for the trusted process owner. RPC calls supply a game ID and use the engine's configured locations.

Stdout contains only frames. The engine captures the binary stdout stream and redirects ordinary `Console.Out` text to stderr before composition. Existing standalone CLI commands retain their output and exit-code conventions. Headless NLog uses separate persistent files and stderr. See [engine logging](engine-logging.md) for locations, startup behavior and fallback.

## Frame and envelope

- Each frame is one ASCII `Content-Length: N` line followed by `\r\n\r\n` and exactly `N` bytes of UTF-8 encoded JSON without a BOM. Line-name casing and spaces around the decimal number are accepted. Length must be positive. Extra headers are outside the contract.
- The header limit is **1,024 bytes**, including the delimiter. The request and response payload limit is **1,048,576 bytes**. Readers must handle partial headers, partial bodies and consecutive frames. Writers must serialize entire frames.
- Each payload is a single JSON-RPC 2.0 request object. Batch arrays are rejected. IDs may be strings of at most 256 UTF-16 code units, signed 64-bit JSON integer tokens, or `null`. Use unique string or integer IDs. JavaScript clients should use strings or integers in their safe range. Reuse an ID only after its response. A string and a number with the same spelling are distinct.
- Method names and DTO members are case-sensitive. Parameterized methods take named objects. Parameterless methods accept omitted `params` or `{}`. Typed request methods reject extra or duplicate parameter fields. For ordinary methods send an ID. The current notification method is `$/cancelRequest`. It reads `params.id` and ignores other fields. Notifications receive no response.
- Malformed JSON or UTF-8 inside a complete frame produces a parse error and leaves the stream open. A malformed, oversized or truncated frame produces a final error when stdout is available, then closes the session with exit code 1. An oversized result is replaced by a correlated error response.

## Interface and lifecycle

The engine process starts in a waiting state. Call `session.initialize` before engine and game queries. Initialization checks the requested protocol before acquiring the live profile. Optional onboarding inspection may already have composed and disposed a read-only host. Exact version 1.0 is supported. A rejected handshake can be retried on the same connection. A successfully initialized session owns the v2 profile lock and DI services until shutdown or disconnect.

| Method | Parameters | Result |
| --- | --- | --- |
| `session.describe` | none | `{ protocolVersion, engine, capabilities, maximumPayloadBytes, catalogRevision }`. Read-only compatibility metadata. |
| `session.initialize` | `{ "protocolVersion": { "major": 1, "minor": 0 } }` | Same descriptor after successful initialization. |
| `engine.info` | None | `{ name, version, runtime, platform, architecture }`. Platform is `windows`, `linux`, `macos`, or `other`. |
| `engine.logs.v1` | None | `{ errorLog }`. The existing error log of the active game, or null when it does not exist, is a link or does not end in `.log`. Trusted main only. The renderer learns whether it exists, never its path. |
| `games.list` | None | Array of `{ id, name }`. Use a returned `id` for discovery. |
| `game.context` | none | Active [game context](#game-transitions) and edit stamp. |
| `game.detect` | { stamp, folder, dataPicker } | Normalize a picked data directory or detect configuration from installation. |
| `game.select` | { stamp, gameId } | Save active preference only. |
| `game.configure` | { stamp, gameId, draft } | Save active game settings only. A `failed` reply can carry `problem`: `denied`, `diskFull`, `inUse`, or `pending` when earlier collection edits could not be saved. |
| `workspace.prepare.v1` | `{ "gameId": "Stellaris", "stamp": "…" }` | Active configuration only. Prepare the standard root when eligible, add new mods, then return a full refresh snapshot. Stale authority returns -32018. |
| `mods.register.v1` | `{ "workspaceId": "…", "stamp": "…", "gameId": "Stellaris", "scan": 3 }` | Active game only. Add new mods after a change of the collection. Returns `status` and an optional `note`. |
| `workspace.recheck` | Same as workspace.inspect | Use refresh true with a game for guarded read-only source verification. |
| `workspace.inspect` | `{ "gameId": "Stellaris", "refresh": false }` | Optional [workspace observation](#optional-workspace-inspection). |
| `collections.select` | Reviewed game and collection context | Optional [stored collection selection](#stored-collection-selection). |
| `collections.edit` / `collections.result` | Qualified selection surface and both methods | [Guarded lifecycle and receipt](#collection-lifecycle) |
| `collections.page` | Game stamp, revisions, inspection, windows and visible keys | Optional [collection pages](#collection-pages). |
| `mods.page` | Scan key, search, ordering and window | Optional [installed pages](#optional-installed-pages). |
| `mods.discover` | `{ "gameId": "stellaris" }` | `{ gameId, authoritative, locked, mods }`, where each row is `{ name, descriptorFile }`. |
| `session.shutdown` | None | `null`. The engine stops acceptance, finishes previously accepted requests, writes the acknowledgment and releases the profile. It is also valid before initialization. |
| `$/cancelRequest` | `{ "id": <request ID> }` as a notification | No response to the notification. The original request gets a cancellation error when cancellation wins. |

Version components and `maximumPayloadBytes` are integers. `authoritative` and `locked` are Booleans. Engine information, game and descriptor identifiers, display names and capability names are strings. The engine can return empty arrays.

`mods.discover` uses the same game and mod services and safety state as the CLI. `authoritative: false` is a valid result. It can contain the last known cached mods when discovery fails or the safety lock is active. Restoring a missing input does not implicitly release a game safety lock. For games with descriptor files, a missing `<data>/mod` produces a non-authoritative result and a safety lock. The mod service leaves the directory absent. Games without descriptor files have no required descriptor directory. A missing `<data>/mod` or `irony-mod` is neither an error nor a lock for them.

### Connection qualification

Electron main sends `session.describe` once per child before `onboarding.inspect`. The engine reads the bundled catalog revision lazily and shares it with onboarding. Description requires no profile, lock, game discovery, legacy scan or network access. The same descriptor supplies the initialization response. A JSON-RPC error, lost connection or malformed result grants no publication rights.

For setup the frontend requires IronyModManager.Headless with SemVer >= 2.0.4-alpha, RPC 1.0, runtime, platform, architecture, a positive integral payload limit, a lowercase SHA-256 catalog revision and the capabilities shown in the example. `profile.lifecycle.v1` declares destination-aware inspection, identity validation, inspected or published digest handoff, the [durable outcome rules](#command-outcomes-and-reconciliation) including cancellation before effects and preservation of committed outcomes, and authoritative preference readback. This capability has no RPC handler. Additive fields and extra capabilities are allowed. The profile schema and frontend version advance independently.

Every setup plan must agree with the descriptor and match the frontend catalog and locale set. A valid existing store can support discovery with a different catalog. Only a missing method (-32601) permits trying a legacy inspection without a descriptor. That path requires a valid existing destination and checks base compatibility at initialization. Neither exception enables setup or locale writes. Markerless validity is a property of the store. Blocked destinations retain their diagnostics.

Main checks the initialized session again before readiness. This contract relies on consistent declarations by a trusted local executable. A contradictory final response prevents readiness and cannot undo publication. Direct RPC clients remain responsible for their own qualification. See [paired verification](task-20-validation.md).

### Application locale

Optional capabilities `preferences.locale.get` and `preferences.locale.set` are advertised by Task 11 engines under protocol 1.0. Existing methods and capabilities retain their behavior. The frontend keeps English available before negotiation. Older engines are eligible only for the [existing-profile discovery path](#connection-qualification).

| Method | Parameters | Result |
| --- | --- | --- |
| `preferences.locale.get` | None | `{ locale, supportedLocales, catalogRevision, uiCulture }` |
| `preferences.locale.set` | `{ locale, catalogRevision }` | Same snapshot after an accepted save and culture change, or for an unchanged selection. |

The revision is the exact bundled catalog fingerprint. Set rejects unsupported input with `-32602`, rejected preference persistence with `-32014`, and a mismatched catalog revision with `-32015`. An accepted change is persisted before applying the runtime locale. Calls use the same request dispatch and cancellation path. React refreshes its mounted labels from its local catalog and the accepted locale snapshot. No per-label calls or unsolicited locale notifications are used. See [Task 11 localization](localization-infrastructure.md).

### Application appearance

Optional capabilities `preferences.appearance.get` and `preferences.appearance.set` read and save the appearance of the opened profile.

| Method | Parameters | Result |
| --- | --- | --- |
| `preferences.appearance.get` | None | `{ appearance }` with `light`, `dark`, `system` or null when no supported value is stored |
| `preferences.appearance.set` | `{ appearance }` with `light`, `dark` or `system` | The stored appearance after an accepted save, or for an unchanged selection |

Set rejects any other value with `-32602` and a failed save with `-32014`. A failed save leaves the stored appearance unchanged. The error can carry `data.problem`: `denied`, `diskFull` or `inUse`. The desktop applies an appearance only after the engine confirms it. After an unclear result it reads the stored value and never repeats the save. An engine without the set capability shows no Appearance setting.

### Bounded desktop requests (#81)

The qualified desktop gives each locale read or write 30 seconds. On timeout it requests cancellation and abandons the ID locally. Only an engine cancellation response received while current confirms cancellation. An uncertain setter permits one automatic `preferences.locale.get` on the same live session. Serialized writes, ordered admission and the single worker place this read after any admitted setter. A valid snapshot establishes effective state, even if different from the requested value. No operation receipt is inferred.

Without valid readback the desktop blocks further changes until explicit readback succeeds or a replacement session qualifies and restores preferences. No replay is allowed. Disconnect or shutdown abandons the wait. Confirmed engine exit is required for relaunch. The [validation record](task-21-validation.md) covers the deadline and restart cases. These are client policies and add no RPC fields.

### Wire examples

The examples show the header and body on separate lines. The wire uses CRLF in the header.

```text
Content-Length: 105

{"jsonrpc":"2.0","id":1,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}
```

```text
Content-Length: 337

{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":{"major":1,"minor":0},"engine":{"name":"IronyModManager.Headless","version":"2.0.19-alpha+167c994c0a","runtime":".NET 10.0.0","platform":"windows","architecture":"x64"},"capabilities":["engine.info","games.list","mods.discover","preferences.locale.get","preferences.locale.set","preferences.appearance.get","session.shutdown","$/cancelRequest","onboarding.inspect","onboarding.complete","profile.lifecycle.v1"],"maximumPayloadBytes":1048576,"catalogRevision":"63da19e8f23d4f37425d4aa1d7576113e0a904c9e77607023a85f996df9caedf"}}
```

The client can then send discovery and shutdown requests.

```json
{"jsonrpc":"2.0","id":2,"method":"mods.discover","params":{"gameId":"stellaris"}}
{"jsonrpc":"2.0","id":3,"method":"session.shutdown"}
```

### Game transitions

The optional `workspace.prepare.v1` capability requires both description and initialization. The desktop supplies the stamp from initial game.context or a confirmed selection or source configuration change. Older engines retain inspection and recheck. Refresh and Retry of an unlocked active game send it too, so new mods are added before the list is read (#130). A game that is only inspected is read without any write. Refresh of a locked game uses workspace.recheck. When the answer to a folder change is lost and the settings read again show the new folder, the desktop still requests its check. The engine resolves all paths. A refused operation can return a snapshot with the actual lock reason and observed source states. A current configuration lock can coexist with an authoritative read. The first preparation after a changed data or custom mod folder is the complete check of that folder and can release its lock (see [folder changes](application-layer.md)). No other preparation, inspection or recheck releases a safety lock. An uncertain write is never retried automatically. The optional lockFolder of a snapshot is the folder behind the lock, when it is known. The optional installRefused means that the game is unlocked but its new mods need Check New Mods. The optional installNote of a snapshot, and note of a reload or game action, holds the mod or folder that was refused (problem), the reason (changed, protected, blocked or access) and up to 50 duplicates with name, used and up to 8 ignored folders. duplicateCount is the full number. skipped holds up to 50 mods that could not be added, each with name and reason, and invalid up to 50 paths of mods that could not be read. skippedCount and invalidCount are the full numbers. A mod in either list does not stop the others. With the reason blocked, the note or the skipped mod can carry the optional cause: protected (Irony protects the folder or the descriptor), link or unusable. It is left out when the engine does not know it, and a desktop ignores a cause that it does not know. When the settings change while Refresh runs, the desktop reads the stamp again and repeats the preparation once. If that is stale too, it only inspects.

The optional `mods.register.v1` capability requires both description and initialization. The desktop sends it after the active collection changed, with the scan on the screen. The status is `unchanged`, `changed` when the engine published a new scan or a lock, `recovery` when the new scan failed, or `stale` when the configuration, the scan or the lock no longer fits. A stale request writes nothing. After `changed` the desktop reads the snapshot again, and after `recovery` it refreshes. Until the answer arrives, the desktop holds back edits, activations and other commands that need the scan. Collection, Undo and unsaved edits stay as they are.

The optional `game.folders.v1` capability adds three options to game.configure. pickedData marks a data folder from a folder picker: a chosen mod folder then means the data folder above it. askCustom returns `confirm` and saves nothing when the current custom folder holds a file at any depth or cannot be read. The client asks the user and sends the change again without the flag. fill completes the draft as v1 does: `executable` fills empty launch options from a chosen executable and keeps the data folder in use, `arguments` returns the options to those of the executable.

These optional RPC 1.0 methods require an initialized session. The desktop requires matching catalogs, workspace.inspect, mods.page and all five new capabilities on the qualified connection at description and initialization. Without the group retain the supported inspection, preview or discovery surface. No new profile schema or minimum binary version is required.

Game replies carry status, context, optional candidate and rescan. Context includes workspaceId, opaque stamp (64 uppercase hex digits), selection, activeGameId, draft, effective, defaults, overrideDirectory and installation. The latter settings and paths can be null without a resolved game. The six required draft fields are executable, data, custom, arguments (strings), closeAfterLaunch and refreshDescriptors (booleans). Keep paths and arguments out of diagnostics. Detection proposes edits only. See [validation and invalidation](application-layer.md#guarded-game-transitions). Rescan is true only when the folders in use change, not when a path is merely written out. Launch arguments with an automatic executable store the detected executable with them, as in v1. Without a detected executable the answer is invalid.

Reads return ok on success. A changed reply confirms the single setter and matching readback. Unchanged requires no write. Invalid intent, stale stamp and known save failure yield invalid, stale and failed respectively. Review current context before retry. A contradictory readback, missing trustworthy response or interrupted connection leaves the result unconfirmed. Stop new edits and discard dependent pages. Main allows one bounded FIFO game.context read after an uncertain command on the same connection. If unavailable, recheck explicitly or reconnect and read authoritative state. Reconciled describes observed state only. Never replay a mutation or treat the request ID as a receipt. A failed subsequent discovery does not mean the save failed.

### Optional workspace inspection

RPC 1.0 and profile.lifecycle.v1 retain their meanings. The current desktop requires a qualified connection, matching catalog and workspace.inspect advertised in both session.describe and session.initialize. Existing discovery remains available on supported restricted pairs. A new process must qualify independently.

Send both fields. Null with refresh false reads selection only. A registered ID with false adds configuration and lock observations. True asks for a fresh read-only scan when eligible. Invalid parameters, unknown IDs and refresh without a target return -32602. Initialization is required. The result contains workspaceId (GUID), revision, activeGameId (nullable), selection (active, unset or unknown), gameId (canonical inspected ID or null), configuration, lockReason and discovery. The last three are null without a target. See [Application semantics](application-layer.md#read-only-workspace-snapshot).

Configuration carries hasSettings, dataOverride, executable, installation, hasArguments, sources (data, descriptors, workshop, custom) and canRefresh. Path states are unset, invalid, missing, unavailable or available. Executable also admits steam. A null lockReason means no observed lock. Discovery is null if unrequested or ineligible, otherwise it holds authoritative, cached, total and preview. Cached includes a prior empty hit. A non-authoritative miss provides no evidence of absence. Transport or handler failures are errors, never empty lists.

Each preview contains at most 50 names with descriptor fallback, each at most 256 UTF-16 units including truncation. Even six escaped bytes per unit yields at most 76,800 bytes of label content within the existing frame limit. No additional result history is retained. The scan still materializes normal service results. Use mods.page for full navigation. Do not concatenate previews or join independent mods.discover calls by index.

Cancellation is cooperative before and after synchronous probes and the non-interruptible service read. The usual queued cancellation and -32800 behavior applies. A client timeout cannot preempt engine IO or release a FIFO worker immediately. Discard superseded replies even when the underlying scan finished.

### Stored collection selection

Optional `collections.select` under protocol 1.0. Require initialization, matching catalog and the complete collection page surface plus this method at qualification and initialization. Without the additional method the existing qualified collection surface stays read-only.

All six fields are required. Send workspaceId and revision (nonempty GUIDs), stamp, gameId, collectionId and activeId (explicit null when no unique active collection exists). IDs for collections and the stamp are 64 uppercase hexadecimal characters. Malformed input returns -32602. Desktop rejects empty GUIDs in selection and page requests and in returned library revisions, including reconciliation. The result echoes the command and contains status, revision and activeId. A changed result names the requested target and a new library revision. Unchanged requires the same target already active and the original revision. Stale, unknown and failed return null result identifiers. Refresh a stale view. Cancellation accepted before admission returns -32800. The existing per-request limit, FIFO worker, frame size and cancellation rules apply.

A lost or inconsistent result permits one bounded collections.page read with the same workspace, game, stamp and inspected target, scan zero, null revision and no installed IDs. Check the original revision and selection or a new revision with the requested target active. This observes current state without proving command identity. If unresolved, block further transitions and offer controlled restart. Never replay. See [Task 27 evidence](task-27-validation.md).

### Collection pages

Optional `collections.page` under RPC 1.0 and profile.lifecycle.v1. Requires initialization. Desktop requires matching catalogs, workspace, installed paging, game transitions and collection support at both qualification and initialization. Absent capability leaves the corresponding earlier workspace intact.

Send workspaceId, stamp, active gameId, scan (zero for unverified membership or a current installed revision), revision (null for initial read), collectionId (null follows active), catalogOffset (-1 locates the target window), search (up to 256 UTF-16 units), sort (order or name), descending, offset, limit (1–80) and installedIds (up to 80 distinct uppercase hex SHA-256 keys). All 13 fields must be present, including explicit null revision and collectionId when applicable. Zero scan, zero offsets and false descending are values. Omission fails with -32602. Repeated installed identity across separate member positions remains legal. Return context, library revision, selection, active and inspected summaries, catalogOffset, count and up to 80 choices, offset, filtered count, ordered rows, included installed keys, authority and lockReason. See [identity and availability](application-layer.md#collection-reads).

Display strings are bounded before serialization. Per row allow 512 UTF-16 units of descriptor, 256 each of name and alias, 64 each for version and source and 32 for the remote ID. At six escaped bytes per unit, 80 rows plus 80 catalog labels of 256 units and two context names of up to 8,192 units consume at most 789,504 bytes of label text. Fixed fields, numeric bounds, ASCII keys and envelope fit the remaining 1 MiB frame budget. No full paths for correlation or unbounded nested lists travel with a row.

Main verifies the observation lock and scan authority, visibility intersection, catalog count, distinct keys, selection flags, matching summaries and row availability. Only a current authoritative scan can assert available, invalid or missing. A cached match reports cached. A row carries an installed ID only for a matched available, invalid or cached model. Unknown and ambiguous placeholders carry no installed ID. Count and selection checks account for entries outside this catalog window. See [wire validation](task-26-1-validation.md).

Invalid parameters or windows return -32602, stale context -32018, unavailable library -32019, unknown collection -32021 and accepted cancellation -32800. Capability absence prevents dispatch. Desktop maps broken transport to failed or stale reads. Supersession retires the previous collection ticket. Bound the request to 30 seconds. Cancellation is cooperative around resolution, filtering and ordering. Synchronous service work can outlive a deadline. An explicit new read is safe. No mutation receipt, automatic recovery write or polling.

### Optional installed pages

RPC 1.0 adds the optional `mods.page` capability. Require it and `workspace.inspect` at both qualification and initialization with matching catalogs for desktop paging. Without paging use the bounded workspace preview. Without workspace support keep the qualified discovery-only fallback. Never assemble pages from independent discoveries.

Supply the scan's workspaceId, revision and canonical gameId plus search (0–256 UTF-16 units), sort (name or version), descending (boolean), offset (zero-based integer) and limit (1–80). The result echoes the scan key and offset with total, filtered, authoritative, cached, lockReason and rows. Offset zero can return an empty array. Positive offsets must precede filtered. Reuse an unchanged query and locale for traversal. Restart at zero on query changes.

Each row contains id (64 hexadecimal digits or null), descriptor, name, alias, version, source (Local, Steam or Paradox), remoteId (decimal string or null), valid, locked and achievement (NotEvaluated, AttemptedEvaluation, Compatible or NotCompatible). The version label follows supported_version with the existing version fallback. Missing display text becomes null. Descriptor, name, alias and version labels are limited to 512, 256, 256 and 64 UTF-16 units respectively with safe ellipsis. Identity and comparisons use complete engine values. At six bytes per unit the four labels cost at most 522,240 bytes per full page before bounded IDs, status, keys and envelope, within the 1 MiB frame. See [dataset semantics](application-layer.md#installed-mod-projection).

Invalid parameters or offsets return -32602. A stale key returns -32018, absent discovery -32019 and membership-dependent filtering -32020. Refresh the scan on invalidation. Safe read cancellation (-32800) is cooperative around projection and during iteration. Synchronous filtering, sorting and file reads can finish after client timeout. No command journal, write or automatic retry is involved.

## Errors and concurrency

Before initialization, an invalid legacy identity appears in `onboarding.inspect` as `kind: "unavailableLegacy"`, a null token and `invalidIdentity` (for example `{"field":"GameSettings.Type","row":1}`). A migration attempt with an old token against this source returns result code `InvalidIdentity`. Inspect again before retrying. Existing profiles are checked at inspection and again during locked initialization. See [destination states](first-run-onboarding.md#destination-inspection-and-handoff).

Error responses contain `jsonrpc`, `id`, and `error` with numeric `code`, string `message`, and optional `data`. Decode by code. Engine exceptions map to a generic internal error. Local diagnostics can report the exception type on stderr. Request bodies, configuration paths and stack traces are not returned in error data.

| Code | Meaning |
| ---: | --- |
| `-32700` | Invalid JSON or UTF-8. |
| `-32600` | Invalid envelope, batch, or duplicate in-flight ID. Response ID is `null`. |
| `-32601` | Unknown request method. |
| `-32602` | Invalid method parameters, including an unknown game ID. |
| `-32603` | Internal engine error. |
| `-32001` | Malformed framing. The session closes. |
| `-32002` | A request frame or result exceeds the byte limit. An oversized incoming frame closes the session. |
| `-32003` | The request limit was reached. The request was not accepted. |
| `-32010` | Incompatible protocol. `data.supportedVersions` lists accepted versions. |
| `-32011` | Initialization required. |
| `-32012` | Session already initialized. |
| `-32013` | A game directory required for read-only discovery is unavailable. |
| `-32014` | Locale persistence failed. |
| `-32015` | Catalog revision mismatch. |
| `-32016` | Profile recovery required during initialization. `data` contains only `field` and one-based `row`. The host releases its lock and the session stays uninitialized. See [recovery](legacy-migration.md#recovering-an-affected-profile). |
| `-32017` | Initialization cannot open the selected destination. Only `data.state` is returned (occupied, locked, unreadable, absent or changed). Inspect again before retrying. |
| `-32018` | Expired scan or collection revision, or mismatched workspace or game. |
| `-32019` | No browsable installed dataset or collection state. |
| `-32020` | This filter needs collection membership. |
| `-32021` | Unknown collection in this game context. |
| `-32800` | Cancellation accepted before any requested durable effect. |

At most **16 requests** may be outstanding, including the active call. The reader accepts frames and cancellation notifications while one worker executes domain commands and captures read models in FIFO order. Only that worker invokes engine services. Responses must be matched by ID because intake errors may be written ahead of worker responses. Writes hold one frame lock. The authoritative C# engine owns the state, caches and safety locks within the session.

## Command outcomes and reconciliation

A cancellation notification asks the worker to stop at a safe checkpoint. Only an observed cancellation before irreversible work yields `-32800`. It guarantees no requested durable effect. A validation or preparation error can win first. Cancellation never rolls back work. An accepted shutdown drains the FIFO and ends intake. Clean stdin EOF requests cancellation, skips queued work and waits for active work before releasing the profile. A truncated frame is fatal. A write already underway can finish or fail. Drain the pipes through shutdown when the final answer matters.

Each pending request uses its existing cancellation source and a short lock. Dispatch checks the token. For a mutation, `BeginCommit` orders the last check against cancellation intake, then closes cancellation before leaving the lock. IO runs outside the lock. Crossing this checkpoint permits an attempt, with success still dependent on the actual write. Once the handler returns, the worker preserves the result or error through response construction and writing. It releases cancellation state and removes the ID before writing. There is no completion cache or extra profile write. Use unique IDs through receipt of replies and never send stale cancellation for a reused ID.

| Operation | Last safe checkpoint and durable effect | Recovery |
| --- | --- | --- |
| collections.select | BeginCommit after detached preparation and before SetModCollections. Successful replacement commits. | Observe collections.page on the qualified connection. |
| game.select / game.configure | BeginCommit immediately before the single setter. Successful profile replacement commits. | Read game.context before deliberate retry. Rebuild invalidated views separately. |
| Queries | Short reads check dispatch. Inspection also checks after probing. Discovery checks before and after the non-cancellable service call and after projection. In-flight service work may finish and affect caches or safety locks. | Request a fresh snapshot if needed. No requested profile write. |
| `onboarding.complete` | After staging, source revalidation and final destination checks, immediately before the sibling directory move. Cancellation during preparation can wait for those steps. Successful move commits choices and markers together. Only `Completed` confirms publication. | A known rejection or accepted cancellation leaves this attempt unpublished. Cleanup tries to remove its stage. Inspect again and review any changed source or competing destination. |
| `preferences.locale.set` | After parameter and revision checks, before entering the synchronous Application setter. File replacement commits a changed preference. An unchanged committed value can succeed without IO. Runtime culture follows successful persistence. | `-32014` leaves the previous preference and culture. An explicit identical retry is safe after the fault clears. Read effective state with `preferences.locale.get` and reopen for durable state after an uncertain write. |
| `preferences.appearance.set` | After parameter checks, before entering the synchronous Application setter. File replacement commits a changed preference. | `-32014` leaves the previous preference. An identical retry is safe. Read the stored value with `preferences.appearance.get` after an uncertain write. |
| `session.initialize` | Ignores client cancellation. EOF can stop dispatch before bootstrap. Direct initialization may independently create a directory, lock file and initial store. Existing-only handoff verifies the digest under lock. | A successful reply establishes an open session. Failure can leave startup artifacts or a previously published profile. Inspect on a fresh host before retry. Never infer successful setup from a directory. Shutdown also ignores client cancellation. |

Treat disconnect, process death, deadline expiry, an internal fault without effect information, or failed response delivery as **unconfirmed** for a submitted mutation. A local timeout can win even when the host returns success. Reconnect under single-process ownership and read back before deciding whether to retry. An RPC ID correlates one exchange. A digest identifies content. Neither proves which attempt produced the current state. After lost setup confirmation, preserve choices in the live desktop process, inspect again, and require explicit adoption of a valid profile or explicit resubmission when absent. After desktop restart apply ordinary profile admission. Never replay a mutation on reconnect.

### Gate for new mutations

Before exposure, the Application workflow must list independent effects, the first irreversible boundary, the complete-success invariant, and the authoritative readback for each effect. Seal cancellation before the first irreversible effect. Return a bounded domain outcome for **partial** completion identifying confirmed effects, failed or uncertain steps, and the readback required before continuing. Reserve a no-effect rejection for known absence of requested effects. An exception alone cannot establish that. Retry only the necessary steps after validating current state and user intent. If readback cannot establish attribution or replay safety, keep uncertainty visible and require a domain decision.

- If a future command combines both #59 effects it must compare saved settings for the requested game, the active preference and effective game. If settings persisted but selection failed, report partial completion and preserve the previous selection. Reuse matching settings on explicit retry.
- #61 must reconcile collection identity, membership and exact order, including any independently written active or launcher state. Never blindly append or replay a reorder.
- #13 must identify separately written resolution, patch and conflict state, invalidate stale analysis and define recovery for interrupted writes before exposing resolution commands.

These are requirements for future commands. No workspace mutation endpoint, journal, transaction or wire-format change is introduced. The [qualification step](#connection-qualification) checks the declared behavior before setup. Protocol 1.0 alone does not distinguish an older host that could misreport cancellation. The [desktop preference contract](#bounded-desktop-requests-81) applies these rules. See [Task 19 verification](task-19-validation.md).

## Library choice and future work

Microsoft StreamJsonRpc offers a header-delimited handler, a System.Text.Json formatter and cancellation integration. Its documented dispatch can overlap asynchronous handlers, so Irony would still need an explicit engine execution gate and limits. For this fixed method set the engine uses a bounded stream adapter, `System.Text.Json`, and one typed dispatcher with no added package. The Node `vscode-jsonrpc` stream API is a client-side candidate to evaluate when frontend work is authorized. [JSON-RPC 2.0 specification](https://www.jsonrpc.org/specification) · [StreamJsonRpc request dispatch](https://microsoft.github.io/vs-streamjsonrpc/docs/recvrequest.html) · [StreamJsonRpc header handler](https://microsoft.github.io/vs-streamjsonrpc/api/StreamJsonRpc.HeaderDelimitedMessageHandler.html) · [VS Code JSON-RPC stream client](https://github.com/microsoft/vscode-languageserver-node/blob/main/jsonrpc/README.md)

Long-running workflows should extend the explicit contract with scoped operations that accept cancellation at safe checkpoints. Progress notifications can identify an accepted operation and report monotonic phase or sequence information. Cancellation after a durable write begins requires a result describing what was committed. Versioned workspace extensions below permit asynchronous publication and coalesced invalidations. Domain operations remain ordered. The outgoing frame limit is checked after serializing the result and before writing.

## Validation

Windows Release x64 validation exercised the real child process over inherited pipes with disposable profiles and game directories. The full headless suite passed 47 tests, and the services suite passed 633 with one intentionally skipped. A framework-dependent package exchanged real handshake, game-list and shutdown frames and retained 104 library entries with no desktop presentation dependencies. Linux and macOS process behavior remains unverified.

Task 12 adds pre-initialization inspection and completion and an optional initialized appearance query. The [first-run contract](first-run-onboarding.md#transport) defines their ordering, types and errors. Direct initialization without prior onboarding still supports an absent destination. Once inspected, the process requires a valid inspected or successfully published store for initialization. An occupied directory cannot bootstrap a default store. The desktop decides whether to request initialization after explicit adoption.

## Collection lifecycle

Protocol 1.0 adds optional collections.edit and collections.result together. Both use the complete selection context plus attempt (nonempty GUID), operation (create, rename, duplicate or delete) and name (string up to 256 UTF-16 units for create/rename, explicit null otherwise). All nine properties are required. collectionId is the inspected identity, nullable only for creation. These four lifecycle operations require no installed scan or page number. Main creates one attempt per intent. Revisions, workspace, game, stamp, target and active intent must agree before admission.

Result fields are command, status, revision, activeId and targetId. Changed supplies a fresh revision. Unchanged is a rename no-op. Created and duplicated targets become active. Rename retains active state. Delete returns the remaining unique active target or null. Other outcomes have null result fields. InvalidName, collision, blocked, unavailable, stale and failed reject the edit. Cleanup means the profile committed but physical cleanup needs recovery. Recovery means an unresolved physical effect. Unconfirmed means there is no matching receipt. Status strings use lower camel case. Normal bad-parameter and pre-admission cancellation errors still apply.

BeginCommit precedes the directory move, if any, and single setter. Earlier preparation is reversible. The session retains only its latest edit outcome. collections.result compares the entire command including attempt. Main allows one 30-second request and one bounded FIFO receipt lookup on the original connection. A transport ID is never an operation key. Do not repeat a mutation on timeout. A restart loses the receipt. Inspect persistent state before a new decision. An unresolved journal blocks ordinary commands.

Separately, profile.upgrade.v4 together with migration.close denotes explicit [schema 2/3 enrollment](first-run-onboarding.md#existing-schema-2-or-3) and guarded legacy migration. Inspection reports kind upgrade and a token. Only session.initialize with the matching upgradeToken may authorize the conversion.


Before initialization, onboarding.inspect may report coordination. The parameterless migration.close is allowed only after that result. Both return inspection plans. Only a new legacy or upgrade result gives a current plan token and physical patch count. Inspection with pending recovery crosses its last cancellation checkpoint before recovery. Legacy publication closes cancellation before the journal and external effects. Recovery conflicts report blocked/recovery. See [migration admission](compatibility-reconciliation.md).


## Explicit membership changes

`collections.patch.v1` adds the operations `patchOn`, `patchOff` and `patchDelete` to the same two methods, with matching activeId and collectionId and a null name. The page carries `patch: true` while the patch folder of the active collection exists. Without the folder every operation answers `blocked` with reason `gone`. The switches change only the stored collection and answer `unchanged` when nothing changes. The deletion removes the proven patch folder and its descriptor and keeps the switch. A folder whose ownership is not proven answers `mismatch`, a shared one `blocked` with reason `shared` and the other collection as detail. `changed` with reason `left` names a descriptor that stayed. `cleanup` names a folder that stayed, which recovery removes at the next start. The collection history does not contain these operations and keeps its steps.

A patch folder that is on the disk again is linked with the collection that stores its name, if that collection has no patch owner. This runs after an authoritative scan and before Apply, export, merge, duplicate and delete. `workspace.changed.v1` carries the last 16 answers in `patches`: `{ note, name, reason?, detail? }`. `note` is unique, so a client tells each answer once. Without `reason` the folder is linked. Otherwise nothing was changed, and `reason` is `marker`, `owner`, `shared`, `places`, `name`, `links`, `unchecked` or a file cause such as `denied`. A `mismatch` of the actions above carries the same `reason` and `detail`. A deleted collection can answer with the reason `left` when its own owner record could not be removed. When the collection has a stored patch owner but its folder is not found, export, merge, compress and duplicate go on without a patch. The file review then carries `patchMissing`, and a duplicate the `reason`: `gone`, or `earlier` when the stored mod folder is not one of the folders set now.

`collections.kept.v1` depends on `collections.patch.v1`. It adds the edit operations `deleteKeep`, which deletes a collection and keeps its proven patch folder, and `linkKept`, which gives the kept patch named by `kept` to the active collection. The page then also carries `patch` for an inspected collection, `kept` with the number of kept patches (absent for none, -1 when the list cannot be read) and `offer: { id, patches }` when create, rename, duplicate, import or merge gave the inspected collection the name of a kept patch and the collection has no patch of its own. The offer stays until the next such action, a link or a deletion, so a client remembers the answered `id`. The method `collections.kept.v1` takes `{ operation: "list" }` or `{ operation: "delete", id, folder }`. A patch is `{ id, name, game, deleted, folder, path? }`, where `folder` is `found`, `missing`, `earlier` (its mod folder is not one of those set now), `foreign` or `unknown`. A deletion repeats the state that the user saw and answers `stale` when it is not true any more. Only `found` deletes a folder. `earlier`, `foreign` and `unknown` remove the entry alone, and `path` names their folder. `linkKept` answers `blocked` with the reason `own`, `gone`, `earlier`, `foreign`, `unknown`, `shared` or `locked`. An unreadable list answers `unavailable` with the reason `history`. `changed` with the reason `registered` names a descriptor that stayed, and `rest` a folder whose deletion goes on at the next start. The file operation `purgeMergeKeep` is `purgeMerge` without the deletion of the patch. Both can answer `changed` with the reason `registered` too. None of this enters the collection history.

Protocol 1.0 adds optional capability `collections.membership.v1` at both qualification and initialization, dependent on collection selection and the edit/result pair. Use the same `collections.edit` and `collections.result` methods. Add the required membership object to the existing nine edit properties for operations `add` and `remove`. Send null name and matching non-null activeId and collectionId. The original lifecycle commands omit membership.

* Add sends membership with scan (positive installed revision), installedIds (1–80 distinct uppercase SHA-256 IDs in selection order) and positions (empty).
* Remove sends scan (the reviewed scan or zero for an unscanned workspace), empty installedIds and positions (1–80 distinct positive original occurrence positions). No page offset or display metadata identifies a mutation.
* Application checks the workspace, effective game, stamp, active collection, library revision, current inspected projection and scan. A cached dataset or lock cannot authorize edits. Main additionally checks the reviewed window. Invalid structure is -32602. Stale intent, blocked edits and failed persistence are separate from confirmed changes.
* Changed returns a new library revision with the same active and target IDs. An unchanged add returns the original revision. The response echoes the full command, including both ordered arrays. Keep only the most recent edit reply on the session. A lost reply permits one bounded FIFO lookup of that exact attempt. An unknown result blocks competing commands until recovery. Reopen to inspect current state without replay. No receipt is persisted for an individual membership edit.

## Guarded order editing

RPC 1.0 adds collections.order.v1 on the qualified connection alongside collections.membership.v1. Without it retain the earlier surface. Reuse collections.edit and collections.result with a fresh attempt, the same workspace, game, stamp, revision and identical non-null collectionId and activeId, null name and no membership payload.

* Operation move requires move = { positions, destination }. Supply 1–80 distinct positive canonical one-based positions and a positive final block start. No scan is required. The server verifies the inspected active projection. Main also checks the actual reviewed source window. For N descriptor slots and k selected rows the maximum start is N−k+1. Remove the selected slots, then insert them in original relative order after destination−1 remaining rows. For ABCDE, [4,2] at 3 gives ACBDE. Do not adjust downward moves twice. A destination inside the original selection can change the order.
* Operation sortAsc or sortDesc requires positive sortScan and no move. Review the current authoritative installed revision. Sort all occurrences stably by resolved Name with OrdinalIgnoreCase. This is separate from the temporary page sort.
* Malformed structure is -32602. Out-of-range positions and outdated context indicate stale intent. A lock blocks writes. metadataGap means the final order would violate schema 4 optional field prefixes. Changed advances the revision. Unchanged retains it. Success requires matching IDs. The last result on that session matches the entire command including attempt, ordered input positions, destination and sortScan. On interruption use the existing single FIFO lookup, never replay a mutation.
* collections.page returns nameOrder (asc, desc or custom) for the full resolved order on the active, current and unlocked projection. Otherwise it is omitted. Recognition observes cancellation and caches only a completed result. The optional positive anchor with a reviewed revision requests the window containing that canonical position under the current filter and display sort. Offset is resolved by the engine to a multiple of the page limit. An absent hit is invalid. The client verifies the anchored row before selecting it. No additional full projection crosses IPC.

## Interactive windows and history

RPC 1.0 adds optional collections.interactive.v1 above order and membership. Qualify it in both handshakes. Without it omit the extensions and keep earlier capabilities independent.

* mods.page accepts optional mode browse (up to 80, cached achievement status) or evaluate (up to four). With workspace.inventory.v1 these modes only consume observed results. Explicit achievement predicates operate across the scan. Optional library binds a mode request to the active collection revision and scan. The response then carries filterId and header (empty, none, mixed, all or unavailable). The current dataset owns one ordered filter keyed by search, sort, direction, UI culture and library. A new key changes the token even when returning to an earlier query. Window offsets do not change it. Coverage changes retire an achievement filter identity.
* collections.page includes canUndo and canRedo for the active target. game.configure keeps both, also across a folder change. The lock after a folder change answers blocked until the check of the new folder releases it. An engine restart drops the history. That check also accepts moved patches. Another game or collection clears both flags. Original one-based positions remain authoritative across windows. Interactive explicit selection may span windows. Main checks bounds against collection size and Application checks the revision and exact occurrences.
* collections.edit and collections.result retain the envelope, attempt and ordered payload comparison. For direct installed edits, add or uncheck carries membership with scan, one to 80 distinct installedIds, empty positions and filterId. Uncheck removes every occurrence resolved to the requested identities. Right-side remove retains explicit occurrence positions. A toggleAll carries filterId without a membership array. It enumerates the latest reviewed set in the engine, beyond the explicit selection cap. Unknown or replaced review fails closed. Undo and redo use operation strings undo and redo with no filter, membership, move or sortScan. All target the active inspected collection with null name.
* Read back one exact attempt on uncertainty. A result lookup cannot apply an edit or advance history. After confirmed change fetch the new collection revision and refresh installed correlation. Unknown outcomes block conflicting edits. Never replay on timeout or reconnect.

## Collection header Deselect All

Optional collections.deselectAll.v1 requires collections.interactive.v1 at qualification and initialization. RPC stays at 1.0. Older engines retain their existing surface. A collection page reports canDeselectAll for an unlocked, current, active inspection containing at least one resolved nonvirtual occurrence anywhere in the collection. A search with no hits can still return true. Never infer eligibility from filtered or included counts alone.

Reuse collections.edit with operation deselectAll, null name, matching activeId and collectionId, the existing workspace, stamp, game, library revision and fresh attempt. Send membership with a positive scan and two explicit empty arrays, installedIds and positions. No filterId, move, sortScan, user-supplied members or replacement list. This differs from toggleAll, which targets the installed query. Application requires the exact current scan and projection. Malformed commands, including a nonempty selection or missing scan, fail with -32602 on both edit and result.

Changed keeps the active and target identities and advances the library revision. An already empty removal set returns unchanged with the same revision. The desktop disables this action in advance. Preserve stale, blocked, failed and cancellation outcomes. After an uncertain response request collections.result once with exactly the original command. If unconfirmed, block conflicting work and never resubmit automatically.

## Single mod targets (Task 34)

The optional JSON-RPC 1.0 capability and method `mods.targets.v1` are read-only. Require the current workspace and collection review. All eight parameters are required. Send workspaceId (UUID), stamp (game context), gameId (abbreviation), scan (current Int64 revision), revision (library UUID), installedId, collectionId and position. For installed use the reviewed window ID and two nulls with positive scan. For a member use null installedId, inspected collection ID and one-based canonical occurrence. Zero scan can represent a collection without an installed dataset. Extra fields and contradictory combinations are invalid. Expired context is -32018 and unavailable row is -32019.

The result echoes query and returns targets. Each field is nullable. Web and steam are complete strings preserving positive Int64 digits. Open and kind (file or directory) travel together. Copy is text only. Wire keys are lower camel case. There is no history or external dispatch in this RPC. A qualified row menu costs one request plus one fresh read on invocation, independent of selection size. A dismissed menu never requires the second read. Background history uses existing collections.edit and collections.result only. No fallback to a renderer destination, unsupported method or automatic retry.

## Task 35 workspace contract

RPC 1.0 adds workspace.working, workspace.flush, workspace.installed, workspace.members and workspace.next as a negotiated group. Call workspace.working before editing to opt in. A changed receipt then acknowledges the working revision. Query durability separately. Exact offsets, connection-scoped bases, fragment bounds and stale generation handling are described in the linked protocol notes. See [workspace snapshots](workspace-snapshots.md) for the current contract and qualification limits.

## Direct publication and invalidation (#101)

Keep JSON-RPC 2.0 over the private child pipes and application protocol 1.0. Release numbers and optional capabilities have separate meanings. Check the original workspace group and the three direct methods in both description and initialization. Use the existing query DTO and required nullable `base` on `workspace.installed.v1` and `workspace.members.v1`. No new fields are required by the original methods.

Each request grants one complete JSON response. A direct result has panel (installed or members), generation (a connection-local random UUID), basis (an echoed base or null), zero-based sequence and row offset, total rows, complete, header (first part only, then null) and delta. The next `workspace.credit.v1` request repeats panel and generation with the exact next offset and sequence. Each fragment has its own request ID. Offsets and totals count rows in direct mode and decoded bytes in encoded mode. Check the first response for data instead of delta and header to identify the latter. That fallback carries the same credit metadata with canonical Base64 of the original snapshot envelope, up to 512 KiB decoded per part. The complete inner basis must agree. The original workspace.next accepts no sequence and remains restricted to original transfers.

The writer measures the actual escaped UTF-8 success envelope with the supplied ID and completion flag. Whole rows fill remaining space, including commas. If a header or indivisible row would prevent progress, the same capture can use bounded Base64 from the first response. A subsequent part cannot switch encodings. Each body remains at most 1 MiB. The assembled snapshot before framing is limited to 64 MiB. A transfer has at most 100,000 rows and the desktop accepts at most 256 fragments. It also caps aggregate direct wire bytes at 65 MiB including repeated envelopes. Excess, malformed and stale requests retain -32002, -32602 and -32018 respectively. A stale base is a cache miss and produces full rows.

The domain worker captures a complete page with session, game, scan, query and applicable library, inspection and filter checks. It serializes mutations and persistence barriers. At most two direct starts may prepare immutable row deltas, serialize and write independently. A further start waits until one of them is done. The total limit remains 16 pending requests. Continuations take one credit at a time through the worker. One frame mutex serializes all replies and notices. No work can interrupt a running domain capture or an in-flight write. Backpressure can delay foreground delivery. A blocked output eventually blocks admission without creating an unbounded queue. EOF cancels outstanding cancellable work. The desktop owns shutdown and bounded process retirement.

Each panel keeps one offered metadata dictionary and one partial stream. Restarting a panel retires its preceding partial stream. Discovery, game/configuration, locale, collection changes and shutdown invalidate open streams, even on a refused write attempt. Check cancellation and supersession during preparation and before installing a packet. The 30-second lease starts at packet installation. Each encoded buffer is capped at 64 MiB, with up to two partial streams and two preparations across both panels. Supersession retires the corresponding previous partial before starting a replacement. Dictionary and DTO memory, temporary serialization buffers, frames and runtime heap overhead are additional. These limits bound ownership, not total process RSS.

A complete response only offers a generation. Main stages the result and validates the whole domain page while its request ticket remains current. Only then can it echo that generation as base on the next read. The engine can use an offered dictionary only on that explicit match. References carry data only. Main never infers membership authority from a row reference. Lost ACK, a new process or a rejected answer can require a full read. Never retry a write or native dispatch to repair a read.

Independently negotiate `workspace.subscribe.v1` with empty parameters. It returns the latest nonnegative connection watermark and opts in to `workspace.changed.v1` notifications carrying that watermark. The number increments on possible invalidation and can skip values. One in-flight notice and one replaceable waiting value suffice. Main records the maximum. Repeated subscription recovers the latest value. Existing foreground reads still request authoritative state, including on replacement. No per-row notifications, background domain synchronization or mutation acknowledgements use this channel.

## Source synchronization

Negotiate workspace.inventory.v1 and workspace.reconciled.v1 alongside workspace.subscribe.v1. The workspace.changed.v1 watermark also advances off the FIFO worker. Optional inventory data binds workspaceId, scan and monotone sequence to aggregate total, completed, failed, finished, degraded and diagnostic counters. A subscriber can read the current watermark and inventory with workspace.inventory.v1 and empty parameters. Unobserved or retired state has no current evidence. Progress is replaceable and coalesced, never a command receipt.

A replacement scan advertises refresh. Read workspace.reconciled.v1 with that scan for the coherent replacement snapshot. A retired scan returns -32018. Interrupted recovery requires explicit Refresh. The desktop validates notices, keeps the engine connection revision stable and rejoins reviewed table deltas on that connection. Source inventories remain private to C#. Earlier peers retain their negotiated snapshot behavior. The application version remains 1.0 over JSON-RPC 2.0. No new transport or shell authority is introduced.

## Mod alias editing (#103)

Negotiate `mods.review.v1`, `mods.alias.v1` and `mods.alias.result.v1` together during description and initialization, with mod targets and working snapshots enabled. Review takes the exact target query used by `mods.targets.v1`. The response contains that native reply under `native` and nullable `alias` with a one-use ticket UUID, original name and current value. Main keeps the ticket. Only one alias review is current. Native dispatch still uses the original read-only resolution path.

Submit an attempt UUID, ticket UUID and value string. Limit both offered and submitted alias text to 65,536 UTF-16 units for bounded JSON framing. Compare game type and descriptor case-insensitively. Trim the value and treat blank input as clear. The response echoes the command with changed, unchanged, blocked or stale. Repeating the last identical command returns its receipt. A conflicting use of that attempt is stale. After a lost response use the result method once with the exact command. An absent or different last receipt means unconfirmed. Never replay a mutation on uncertainty.

Changed means accepted into the working profile. Use the existing save status and barriers to observe persistence. The recovery file accepts legacy collection checkpoints and version 2 checkpoints containing an alias base digest and detached alias list, optionally alongside a collection delta. Both share the profile epoch, writer and atomic replacement. An alias-only checkpoint requires no selected collection. The schema remains 4. A pending version 2 checkpoint requires a supporting engine for recovery.

### Descriptor attributes (#104)

Negotiate all three methods in both handshakes alongside the alias review contract. Older pairs keep their existing menu. No transport or profile schema change.

* `mods.attributes.review.v1` takes an installed target query, search (at most 256 characters) and filtered count. The reply contains the standard native/alias review and a nullable offer with a ticket and separate single/bulk flags. No renderer path or list of files is accepted.
* `mods.attributes.v1` takes attempt and ticket UUIDs plus lock, unlock, lockAll or unlockAll. The ticket is consumed once. An exact duplicate of the latest attempt returns its receipt. A conflicting command with the same attempt is stale.
* `mods.attributes.result.v1` reads the last exact receipt. The client only reads after a lost response. An unavailable receipt remains unconfirmed. Never replay a physical command. Refresh after uncertainty.

Complete describes accounting, not success. Count changed, unchanged, ineligible, missing, refused, failed, cancelled and uncertain separately. Up to 20 problem IDs and reasons accompany the counts. Physical work runs serially. Cancellation before admission may be an RPC cancellation. During planning or between files it stops further writes. An in-progress transition finishes readback. Earlier effects stand. A later request reads installed deltas through the ordinary publication path.

### Descriptor installation (I1–I3)

Negotiate mods.reload.review.v1, mods.reload.plan.v1, mods.reload.v1 and mods.reload.result.v1 on description and initialization. Continue using the prior alias and attribute contracts when unavailable. No paths, body bytes or filename lists are accepted from the client.

- Review takes DescriptorQuery. Null installedId with null position and collectionId means installed background. Returns the existing row menu when present and a reload offer with ticket, single and bulk flags. A null offer grants no action.
- Plan takes a fresh attempt UUID, review ticket and action check, reload or reloadAll. Returns a one-use confirmation UUID and counts delete, create (including regeneration), update, unchanged and withoutReplacement. No confirmation for refused or stale requests. Planning retains a single digest and scope. Rendered outputs are limited to 4 MiB each and 64 MiB total, with at most 50,000 discovered candidates.
- Execute uses a fresh attempt and the confirmation ticket for the same action. Completed counters deleted, created and updated are separate from planned totals. Status complete, missing, refused, stale, failed, uncertain, cancelled or recovery describes the outcome. Missing means known absence of replacements. An unverifiable effect is uncertain. Problem identifies the affected descriptor when known. A latest-attempt lookup with the identical command returns its receipt. A conflicting command is stale and an unknown lookup is unconfirmed. Never replay an uncertain write.
- The ordered worker serializes plans and effects. Intake, cancellation and coalesced workspace.changed.v1 progress remain separate. The optional reload signal is planning, deleting, installing or reconciling and may skip phases. It is not a receipt. Use workspace.reconciled.v1 and fresh projections on the replacement scan. Lost publication requires reading current state. Control frames retain the ordinary size limit.

### Games without descriptor files (#120)

Victoria 3 and Europa Universalis V keep `.metadata/metadata.json` inside each mod folder. Negotiate `workspace.descriptorFiles.v1` on description and initialization. It adds the boolean `descriptorFiles` to the workspace configuration. False means there are no descriptors to install, lock or delete. Attribute and reload reviews then carry no offer. `mods.reload.plan.v1` and `mods.reload.v1` answer `unsupported`. `game.configure` refuses `refreshDescriptors: true`. An imported value stays stored, reads as false and has no effect on Apply. For these games `sources.descriptors` reports the optional local mod folder `<data>/mod`, and `missing` is a normal state.

Negotiate `mods.refresh.v1` and `mods.refresh.result.v1` together. For these games `mods.reload.review.v1` adds a `refresh` offer with ticket, single and bulk flags. The field is absent when there is no offer, including every game with descriptor files and every locked or stale workspace.

- `mods.refresh.v1` takes the ticket, a fresh attempt UUID and action refresh or refreshAll. Both read Workshop, `<data>/mod` and the custom folder completely, because a copy found in one source can change the key of a row from another.
- Status is refreshed, unavailable, stale or unsupported. Unavailable means a source could not be read and the workspace is now locked. Stale publishes nothing.
- It writes no game or mod file and takes no lease. It never releases a safety lock.
- `mods.refresh.result.v1` returns the last receipt for the identical command, stale for a conflicting one and unconfirmed for an unknown one. The refreshed list arrives through the ordinary publication path.

## Registered name inspection

Negotiate `mods.names.v1` on description and initialization. The optional discovery field `duplicateNames` counts groups. Only a positive value from authoritative discovery opens inspection. Absence alone makes no assertion about completeness. The read takes workspaceId, gameId, revision and a zero-based participant offset. It echoes the query, returns total participant count and up to 48 rows with scan-local group number, name label (256 characters), descriptor, source, decimal remoteId if present and validity. Groups can span pages. Reject expired scans, invalid offsets and cached results. Discard superseded replies. Inspection leaves filter and mutation authority unchanged.

## Collection context extensions (#107)

Qualify both extensions independently on description and initialization. `collections.focus.v1` accepts one required nullable boolean `enabled`. Null reads the current global value. A boolean sets the desired value and returns the effective boolean. Reconcile a lost answer by reading without retrying the write.

`collections.removeVirtual.v1` qualifies the `removeVirtual` operation on `collections.edit` and `collections.result`. Provide the inspection GUID returned by the editable collection projection, the ordinary attempt, workspace, game, stamp, revision and identical active and inspected IDs. Membership carries a positive current scan, no installed IDs and exactly one positive canonical position. Inspection is prohibited on other commands. Recheck eligibility in the original unsorted projection. One FIFO outcome lookup may recover a lost response. Never replay a mutation on uncertainty.

### Collection clipboard (#108)

Negotiate `collections.clipboard.v1` on both handshakes alongside the working collection and inspection capabilities. Requests carry the current active inspection GUID, working revision and one of `copyOrder`, `copyMetadata`, `preview`, `page`, `discard`. Only main reads clipboard text for preview. Only C# supplies export text. A copy reply carries text to main, where desktop success requires readback equality. No arbitrary renderer write or clipboard read endpoint exists.

Use LF, CRLF or CR, skip blank lines, accept at most 10,000 entries, 150,000 UTF-16 code units, 3,072 per line and 1,024 per field. U+0085, U+2028 and U+2029 are refused. Accept name, name with version or HTTPS URL, or name with both. Match supplied URLs exactly against generated links within a canonical name. Mismatches and unresolved collisions are warnings. An applicable plan can contain unknown or ambiguous rows. Apply preserves their positions as unbound names. Do not execute or dereference metadata. The conservative text budget keeps escaped fields below the standard 1 MiB frame. Pages contain up to 32 decisions with canonical source and destination positions, descriptive fields and summary counts. Warnings appear first. Each workspace holds at most one plan, valid for ten minutes. Page and discard require its ticket. A replacement preview retires the previous plan.

Apply via `collections.edit`, operation `importOrder`, with the usual attempt, active collection and workspace binding, inspection, importTicket and membership with current positive scan and empty positions and installedIds. Never accept a proposed membership from Electron. Reconcile a lost response using `collections.result` once without automatic replay. An acknowledgement is independent of durable save.
