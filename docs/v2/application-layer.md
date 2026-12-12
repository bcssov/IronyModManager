# Task 10 application workflow foundation

## Implemented boundary

Task 10 implements the owner-approved dedicated project from the [Task 9 architecture](application-workflow-architecture.md) and its [v1 source mapping](presentation-layer-mapping.md). It starts from engine commit `c75b7be11e0671a7fae619cf7ad17f062e2b7227`. The behavioral reference remains `v1.28.116` at `f92030e52d34e0b1e4742d9697f39892ef0db08e`.

```text
Electron → existing JSON-RPC → Headless → Application → service contracts
                                                       ↑
                                      existing services composed by Headless
```

| Project | Responsibility |
| --- | --- |
| [IronyModManager.Application](../../src/IronyModManager.Application/IronyModManager.Application.csproj) | Signed .NET 10 module. `GameWorkspace` coordinates supported game reads, explicit read-only discovery and active game selection. Depends on existing game/mod/safety contracts, model interfaces and their localization contract, plus Shared and the existing Simple Injector composition infrastructure. |
| [IronyModManager.Headless](../../src/IronyModManager.Headless/IronyModManager.Headless.csproj) | Owns process and profile lock, storage path/configuration, module discovery and validation, startup/shutdown, CLI arguments and JSON, RPC framing, scheduling, DTO mapping and error adaptation. `EngineOperations` retains composition probes and holds one resolved workspace per initialized host. |
| [IronyModManager.Application.Tests](../../src/IronyModManager.Application.Tests/IronyModManager.Application.Tests.csproj) | Independent entry point using xUnit and the existing Moq dependency. Tests call the application types directly. A real bootstrap test uses the signed modules, a disposable v2 profile and existing storage. |

The application package registers the concrete workspace through Simple Injector, with the established default lifestyle. Its lifetime in the current host is one resolved instance per `EngineOperations`. The headless host resolves it after setting configuration and culture, validating/composing packages and running post-startup registrations. It adds no disposable resources. The host still disposes its container and profile lock. The workspace's synchronous lock serializes selection and workspace reads within that instance. RPC still dispatches accepted requests through one FIFO worker. Any future direct consumer should hold one workspace per profile and coordinate writes at the host boundary. [Application package](../../src/IronyModManager.Application/DIPackage.cs) · [Headless startup](../../src/IronyModManager.Headless/EngineHost.cs) · [Host composition probes](../../src/IronyModManager.Headless/EngineOperations.cs)

Task 11 implements a separate [application preference workflow](localization-infrastructure.md#runtime-authority-and-failure-behavior) above the same preference service and adds optional locale RPC capabilities. The Task 10 workspace and its game discovery wire behavior remain unchanged.

## First stateful workflow

| State | Owner and behavior |
| --- | --- |
| Durable active game | Existing `IPreferencesService` and storage retain `Preferences.Game` as the canonical game **type**. Existing `IGameService` rebuilds the active model from the preference plus game registration and game settings. An absent or unknown stored selection can yield no active context. |
| Application transition | `SelectGame` resolves a registered abbreviation case-insensitively, checks whether the game's type is already selected, calls `IGameService.SetSelected` only for a valid change, and rereads the active game. The small immutable result includes the status and the observed context. There is no separate mutable selected-game field. |
| Active context | `GetActiveGame` derives game ID, type, absolute-path availability and current lock state. An absolute path is configuration information. Discovery remains the source of truth for actual availability. |
| Safety and discovered data | Existing safety and mod services own locks and cached discovery. Discovery uses a per-call game model, optionally adjusts that model with the trusted host override, checks the configured directory and uses the existing read-only refresh. It carries the service's authoritative flag, cached results and lock status. It never switches the active game. |
| Frontend | Discovery-only and read-only fallbacks retain transient targets. The current desktop uses the [guarded game transitions](#guarded-game-transitions) for explicit profile edits and refreshes the snapshot on confirmation. |

In v1, `GameControlViewModel` selects through `IGameService.SetSelected` and sends `SelectedGameChangedEventArgs` after success. The service can change the supplied model flags and saves game settings before saving preferences. The new workspace reads back through the service. It returns `Changed` only after a successful service result and matching read-back, otherwise `SelectionFailed` with the observed context. `UnknownGame` and `Unchanged` perform no save. Technical exceptions propagate; partial service-side effects cannot be assumed rolled back. Selecting a known but unavailable/locked game is permitted as a preference change, consistent with v1. It does not unlock the game, touch launcher state, or authorize discovery or another write. [V1 game selector](https://github.com/bcssov/IronyModManager/blob/f92030e52d34e0b1e4742d9697f39892ef0db08e/src/IronyModManager/ViewModels/Controls/GameControlViewModel.cs#L103) · [Game selection service](../../src/IronyModManager.Services/GameService.cs#L499) · [Application operations](../../src/IronyModManager.Application/GameWorkspace.cs)

The original supported-game and discovery responses remain unchanged. Task 22 adds an optional workspace capability. The application raises the same discovery failure categories and checks cancellation before the service call and after it completes. The service read itself has no cancellation token. The standalone command still requires an existing generated descriptor directory for applicable games. RPC discovery delegates missing-source authority and lock behavior to the existing mod service. [RPC adapter](../../src/IronyModManager.Headless/Ipc/RpcEngine.cs) · [CLI](../../src/IronyModManager.Headless/Program.cs) · [Protocol](ipc-protocol.md)

## Read-only workspace snapshot

[GameWorkspace.InspectAsync](../../src/IronyModManager.Application/WorkspaceSnapshot.cs) is the read side of #59. The initialized Application instance owns a random workspace ID. Under the selection lock it captures the saved preference, effective game models and settings presence through one GameService catalog read, assigning an increasing observation revision. Gaps are normal on failure or cancellation. The revision orders captures within this instance only. It is neither a persistent change counter nor evidence of unchanged files. Session registration is stable and games.list supplies the ID/name table.

Selection is active for an exact registered type match, unset for a null or empty preference and unknown otherwise. Only an effective registered ID leaves the engine. Inspection by abbreviation resolves a detached model independently. It never calls SelectGame, saves settings or changes shared selection. A trusted discovery root substitutes data and clears Workshop and custom sources only on that model. A null target requests just identity and selection without probing source health or reading installed mods.

For a target, hasSettings means a matching saved row exists. Other fields describe effective values after normal defaults and any data override. The projection reports argument presence, Steam URI or executable status, installation directory (executable parent or registered Steam base), data, descriptor, aggregate Workshop and custom folder states. Unset means no configured value, invalid covers unsuitable path syntax or relative paths, missing covers negative existence checks, unavailable covers probe failures and available is a positive observation. Access denial can look like absence. These checks do not prove launchability or write access. Workshop reports invalid before unavailable before missing. No raw arguments or configuration paths are required by the UI.

Eligibility allows attempting discovery with an absolute data path even when missing, so the existing service handles missing sources. Invalid roots inhibit it. A metadata refresh reprobes without scanning or unlocking. Explicit discovery calls the serialized read-only service with descriptor initialization disabled. Expected source loss can set a game-local safety lock. Even restored sources do not clear a lock through this operation. The service may populate, invalidate or restore its existing in-memory mod caches and report diagnostics. A cancelled client may still observe such effects on the next read. No preference, settings, collection, order, launcher, descriptor or game writes are part of this path.

Probes precede discovery and the lock is sampled afterwards. External files can change between them. Authority follows the service's validation and lock checks for that scan. Cached rows are previous observations for the game, potentially from different source conditions, with no verified age. Only an authoritative zero confirms empty. The preview and count belong to the same observation. No preview is a stable ordered list or a write precondition.

### Installed mod projection

A scan with authoritative or cached results gives GameWorkspace one browsable dataset over the existing materialized service result. The key is the workspace GUID, canonical game abbreviation and the observation revision **of that scan**. Paging and same-game metadata probes leave the generation intact. A replacement scan retires it at admission even if that scan later fails. Inspecting another game or clearing the target, changing selection, standalone discovery and replacing the session also invalidate the context. Publication checks the inspection generation and queries recheck dataset ownership before returning. This is a snapshot of discovery, without continuous filesystem monitoring.

A unique nonblank descriptor gets an opaque uppercase SHA-256 ID over UTF-8 of invariant-uppercase game type, one zero byte and invariant-uppercase full descriptor key. Use Irony's descriptor as supplied, including generated descriptors. No additional path resolution, separator conversion or Unicode normalization occurs here. Alias, name, remote ID, source, paths to content, page and revision are outside the identity. The same key survives refresh, case changes and restart. A rename can change identity and reuse of the same key can identify different contents. Missing descriptors and ordinal-ignore-case collisions across the **whole** scan yield null IDs for all affected rows even when filtering hides a duplicate. They remain visible without selection. Custom folders affect discovery and do not invent a fourth source category.

Apply the service's localized search parser and filter to full metadata. Blank searches include everything. Plain text keeps internal spaces and uses ordinal-ignore-case substring matching against original name and alias. The numeric form can also match a remote ID substring. Preserve alternatives (`||`), negation (`--`), combined clauses (`&&`) and source, version and achievement filters. Membership filtering and sorting need #61. Display the alias first but sort by original name (default ascending, ordinal-ignore-case) or parsed VersionData with the model's existing missing-version behavior. Reverse only the primary comparison. Break ties by descriptor ordinal-ignore-case then ordinal, full path ordinal and remote ID, with stable input order for any remaining ties. Presentation order never changes load order.

One replaceable ordered array of references serves successive offsets for the same text, sort, direction and UI culture. The collision set and lazy achievement results are bounded by the scan. No page history or new file-list cache is held. When needed, evaluate files against the **inspected** game's checksum rules for eligible authoritative unlocked scans. File access is lazy and may reflect later filesystem changes. Achievement filters can require inspection across the result. Unavailable or unsuccessful evaluations remain unknown. Cached or safety-restricted scans use only existing status. Authority, validity and lock are separate observations. None grants permission to mutate.

Use the game stamp below for profile edits. #61 must resolve IDs back to unambiguous full descriptor keys in a current authoritative scan, verify availability, lock and collection revision again and preserve existing persisted references and unresolved members. Never save a hash or truncated label in place of a collection reference. #60 still owns descriptor operations, alias editing and contextual actions. Other workspace mutations remain on hold.

### Guarded game transitions

[GameTransitions.cs](../../src/IronyModManager.Application/GameTransitions.cs) separates two profile intents. Selecting a registered abbreviation, including an unavailable game, saves only its active preference. Unknown saved identities survive inspection until explicit replacement. Editing requires that exact active game and saves only its settings. Neither operation grants game-side write permission. The earlier in-process SelectGame and SetSelected path still exists for its original consumers. The desktop does not call that combined save.

ReadContext exposes detached saved overrides (absent strings become empty), resolved values and registered defaults separately. Installation and a trusted discovery override are informational. Workshop detection remains automatic. A session discovery override never becomes a saved preference. Detection reads launcher settings into a candidate. Selecting a mod or irony-mod data directory uses its parent. Reset, detection, editing and cancellation of the dialog have no durable effect until Save.

Under the selection lock and host FIFO, compare a fresh SHA-256 stamp over workspace identity, transition generation, saved identity, draft, effective settings, defaults and discovery root. This rejects old sessions, competing edits and A→B→A transitions. Metadata reads alone do not expire a draft. The stamp cannot detect arbitrary external file changes and is insufficient for collection or filesystem writes. Changed paths must be fully qualified without control characters and of the right kind if present. Missing absolute paths are allowed for offline locations. Steam installation alone no longer implies a launch command. Use the registered executable or explicitly configure one. Reject new steam://run/ overrides, including the registered app ID. Existing saved URIs remain readable until explicitly cleared or replaced. Workshop discovery is independent. Retain unchanged legacy paths. New custom arguments require an explicit executable so default resolution cannot silently discard them.

A changed selection retires the installed dataset. Data or custom folder edits and executable edits with implicit data also evict affected service caches and request a ConfigurationChanged safety lock. Preserve stronger existing restrictions. Launch-only changes can retain the same scan. The UI requests discovery once after a confirmed change requiring a scan. Discovery failure never reverses a profile commit.

Guarded recheck can read current sources through the observed lock without initializing descriptors or releasing the lock. A recovered authoritative list is still subject to that lock. Full writable recovery requires source validation, descriptor synchronization, collection reconciliation and the correct lock generation before unlock. Those writes remain on hold. #61 must drop membership views on game/source change and check active context, current authoritative scan, exact collection revision, order and safety again. #51 and #52 must route startup intent through the owning session. See [wire outcomes](ipc-protocol.md#game-transitions) and [validation](task-25-validation.md).

### Persistence boundary

[Profile persistence](profile-persistence.md) commits one changed setter at a time. If the game settings write succeeds and the active-game preference write fails, the new settings remain and the previous selection survives reopening. Retry can reuse those settings. The [command contract](ipc-protocol.md#gate-for-new-mutations) requires #59 to expose partial completion and reconcile both effects before retry. The internal selection result alone cannot establish that neither write occurred.

## Tests and scope

Existing `GameServiceTests` characterize selection, saves, validation and unchanged behavior. `ModServiceTests` and `IpcProcessTests` characterize authoritative empty results, cached results, locks, request cancellation, compatibility and clean shutdown. `GameWorkspaceTests` exercise ordered selection, read-back after failure, untouched state on no-op, discovery error/authority handling and current cancellation boundaries. `GameWorkspaceProfileTests` checks real DI, service registrations and persistence in a disposable v2 store. Existing process and Electron smoke tests exercise, respectively, the stdio boundary and renderer/preload/main integration. [Application tests](../../src/IronyModManager.Application.Tests/) · [Services tests](../../src/IronyModManager.Services.Tests/) · [Headless tests](../../src/IronyModManager.Headless.Tests/)

Task 10 establishes a boundary for future workspace and collection commands. It does not introduce new RPC methods, lock release, an application event bus, Conflict Solver sessions or durable workflow state beyond the existing preferences. Future workflow candidates include game-configuration revalidation, read-only collection context and Solver preflight/lifecycle. Coordinate concurrent direct consumers and define notifications only when a future caller needs them. The accepted localization, theme and editor decisions remain in Task 9.

## Windows validation

The Release x64 solution build completed with zero warnings and errors. The Avalonia statistics collector was disabled for the legacy projects using a command-line property, as in the earlier headless qualification. The existing packaged Electron app at the accepted frontend baseline exercised the newly built engine with disposable fixtures. The existing frontend checkout and build were reused.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application | 15 | 0 | 0 |
| Services | 637 | 0 | 1 |
| Storage | 28 | 0 | 0 |
| Full Headless | 47 | 0 | 0 |
| Packaged Electron smoke (3 real-engine and 2 standalone cases) | 5 | 0 | 0 |

Commands from the engine repository unless noted:

```powershell
dotnet build IronyModManager.sln -c Release -p:Platform=x64 -m:1 --disable-build-servers -p:UseSharedCompilation=false -p:UsedAvaloniaProducts=
dotnet test src/IronyModManager.Application.Tests/IronyModManager.Application.Tests.csproj -c Release -m:1 --no-restore --no-build
dotnet test src/IronyModManager.Services.Tests/IronyModManager.Services.Tests.csproj -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
dotnet test src/IronyModManager.Storage.Tests/IronyModManager.Storage.Tests.csproj -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
dotnet test src/IronyModManager.Headless.Tests/IronyModManager.Headless.Tests.csproj -c Release -m:1 --no-restore --no-build
git diff --check
```

The build/test runner used `MSBUILDDISABLENODEREUSE=1`. For the frontend check, set `IRONY_ENGINE_EXE` to the newly built `src/IronyModManager.Headless/bin/Release/net10.0/IronyModManager.Headless.exe`, then run `node node_modules/@playwright/test/cli.js test --output <disposable-directory>` from the frontend checkout. The smoke tests own their game/profile fixtures. All runs finished without retained task-owned processes.

The built manifests contained 67 Application libraries and 105 Headless libraries. Application's closure contained no desktop presentation, Headless or JSON-RPC runtime dependencies. Headless included the signed Application module and no Avalonia, AvaloniaEdit or ReactiveUI. The RPC contracts, license and versioning configuration, serializer/framing/dispatch and existing service/storage implementations were unchanged. This validation used Windows and fixture data. Other platforms and installed-game workflows were outside the run.

The [first-run onboarding workflow](first-run-onboarding.md) validates locale and appearance on a detached preferences model before staged publication. Headless keeps ownership of migration lifecycle, files and process transport.
