# Task 25 · Active game and guarded configuration

## Scope and evidence

Task 24 was present on clean synchronized branches before implementation. Engine v2 started at c7c4515a61cae1fd84930dfef5e80fa95a2690e4 and desktop develop at b739ccc1de88e9e11ef5370db2d41c2483043512. The baseline had 646 keys and revision c2818e857fb84421dbfba237ba79037728db68a98a4759344256282dccfab0a4. See [Application](application-layer.md#guarded-game-transitions), [profile writes](profile-persistence.md) and [RPC](ipc-protocol.md#game-transitions).

## Pinned comparison for #45

Source review at f92030e52d34e0b1e4742d9697f39892ef0db08e and characterization against retained services. No live v1 profile or installed game was used.

- GameControlViewModel.cs:102 and MappingProfile.cs:43 connect a successful selection to the active type preference. GameService.cs:484–528,558–642,723–745 resolves defaults, re-reads the target and saves settings before preferences without requiring installation. The existing second-write fault test demonstrates that settings can survive failed selection. Callers must inspect both records and retry only remaining intent. The desktop splits those effects. Switching games cannot overwrite settings with effective defaults or a session root.
- OptionsControlViewModel.cs:973–1092,1136–1167,1265–1288 covers picker normalization, launcher detection, reset, a custom-source warning and immediate saves. The launcher reader resolves settings without creating game directories. Here detection and reset change only a draft. Reset clears overrides and uses engine default flags. Save persists only the six supported fields for the active game. Detection does not initiate the historical synchronization cascade.
- ModHolderControlViewModel.cs:1075–1082 and ModStateReconciliationCoordinator.cs:78–100 tie writable recovery to descriptor synchronization and collection reconciliation. A guarded source probe verifies lock identity and can recover a current installed list while keeping restrictions visible. No descriptor creation, collection update or unlock is authorized.

## Windows x64 verification

Full solution Debug and Release builds used dotnet build IronyModManager.sln with -p:Platform=x64 -m:1 --disable-build-servers -p:UseSharedCompilation=false and the local composition setup. Both reported zero warnings and errors. Used isolated Git checkouts with the working changes overlaid to avoid contention with an existing executable. Published Headless via dotnet publish from that Git checkout. Engine 2.0.24-alpha+c7c4515a61, desktop 0.1.17-alpha, RPC 1.0. Build identity reflects the parent commits plus local working changes. Test profiles, migration sources, Steam, game roots, diagnostics and desktop data were disposable.

Invoked dotnet test per project with build servers disabled. Application and Headless used the solution outputs. Explicitly built and tested Services, Storage and Localization because solution-only no-build probes for those projects produced no discovery or a missing test assembly. Excluded those probes from the totals. A preliminary compilation exposed test linkage of RpcContract without Application, so the configuration payload lives inside RpcEngine. The safety contract test caught two missing method classifications. Both now document the specific read-only or in-memory exemption and the suite passed on rerun.

Frontend commands were npm test, npm run test:engine, npm run typecheck, npm run lint, npm run format:check, `npm run localization:check -- <engine>`, npm run build and npm run test:smoke with the paired executable variables from the frontend README. Test counts are executions, including repeated integration cases and both build configurations. The only skip is the existing Stellaris_Performance_profiling probe.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 98 | 0 | 0 |
| Headless Debug | 98 | 0 | 0 |
| Application Release | 37 | 0 | 0 |
| Application Debug | 37 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Vitest | 85 | 0 | 0 |
| Published engine integration | 4 | 0 | 0 |
| Packaged Electron | 28 | 0 | 0 |
| Total | 1091 | 0 | 1 |

Seven source catalogs, generated C# resources and TypeScript catalogs were synchronized through the existing generators. 664 typed keys, revision 76c309501aa728f87483f843bfea4fe3c867112805f2b8f05211448188c72974. Typecheck, lint, formatting and catalog checks passed. The coordinator shutdown warning is expected in the test that refuses restart when a child cannot retire.

## Transition and interruption checks

- GameWorkspaceProfileTests uses real services and storage. Covers unknown saved identity, invalid target, stale stamp, unavailable and locked games, detached drafts, data path normalization, invalid Steam and relative paths, unchanged saves, repeated replacement failures, identical retries, unrelated writes and reopened state. A launch-only edit preserves paging. Source changes invalidate old keys. Missing sources can lock the game without reversing the save. Recovery can discover a returned mod while retaining the lock.
- The Application checkpoint test interrupts before the setter and signals cancellation at the boundary. Existing Headless process and session tests cover queued cancellation, BeginCommit ordering, EOF and response handling. These are deterministic boundary tests, not a claim to have timed a real process kill at the exact filesystem replacement.
- preference.integration.test.ts holds real child responses and advances deadlines. Late pages during selection and configuration cannot replace current state. One lost reply uses one FIFO readback. Two lost replies block conflicting changes until explicit recheck. Both successful and failed writes were observed through readback. Disconnect with a response held requires a new qualified connection. Old revisions are rejected and request counts exclude automatic replay. Current state cannot prove the identity of a lost operation.
- Playwright exercised the packaged app, controlled restart, read-only fallback, preview and restricted hosts. Mixed-version controls use isolated builds with historical method surfaces and matching catalogs where needed. These are compatibility fixtures, not a claim about all historical distributions.

## Packaged visual and data checks

game.smoke.ts imports a disposable Stellaris profile and switches to Hearts of Iron IV. The installed list automatically replaces Orbital Habitats with Railway Networks. Verified optional custom path, native dialog cancellation, launcher JSON detection, data directory normalization, reset and discard, invalid paths, unchanged save, argument changes, a real Windows read-only store failure, draft retention and retry. An early fixture used the wrong legacy alias type and was rejected before import. The corrected fixture uses IronyModManager.Storage.ModAlias and asserts the migrated alias before comparing profile values. The native dialog return was simulated. The bridge, engine, persistence and restart were real. Two simulated deadline expirations display uncertainty, disable further edits and allow explicit recheck. Restart restores the active preference and custom directory.

Compared named profile values outside the selected preference and edited game, including ordered collection references and an alias. Jot updates InternalStorageDateId and can re-emit interface type labels. Cancel, unchanged submission and validation rejection preserve profile bytes. Compared the legacy source and a SHA-256 digest of the disposable game tree including descriptors, launcher and patch sentinels. There was no change. The profile, normal diagnostic files and desktop runtime data can be written. This is not a real launcher or patch integration test.

Local screenshots in frontend out/task25-review include selected, configuration, invalid, save-failed, restricted, unconfirmed and reconciled. The shell checks keyboard focus, row movement, translated labels, light and dark modes and larger text. At 1280×720, 1920×1080 and 2560×1440 the fixture showed 14, 26 and 38 visible rows respectively without horizontal overflow. Native dialogs and assistive technology still warrant manual QA.

## Owner QA follow-up · Steam launch deprecation

The table above records the initial Task 25 run. Owner QA first exposed a stale local Headless Release output. Three game integration tests failed against that binary and passed after rebuilding it. All 20 preference and engine integration cases then passed against the executable used by Start-IronyQA.ps1.

The owner subsequently retired the historical Steam launch fallback. Removed the desktop shortcut and proposed URI from game.context. A known Steam installation without a registered executable no longer supplies steam://run/. No hardcoded launcher is substituted. Existing explicit legacy overrides remain readable, can survive unrelated edits and may be cleared or replaced. New profile edits cannot introduce a launch URI. Steam Workshop discovery is unchanged.

Rebuilt the local x64 Release solution with zero warnings and errors. Application passed 38 tests, including the saved URI round trip and rejection after reset. Services passed 637 with the existing profiling skip. Packaged game.smoke.ts passed against the local Release engine and checks the shortcut is absent. The native picker result remains simulated. Vitest passed 81 with four optional mixed-build qualification cases skipped in this focused run. The separate engine integration command passed four cases. Typecheck, lint and formatting passed.

## Limits and handoff

The context digest serializes small per-game fields on reads and transitions, never the installed list. One current context, transient draft and bounded requests suffice. No polling, command history, per-keystroke writes or second installed dataset. A source change can require full discovery and the existing achievement work. No large-workload benchmark or Linux/macOS qualification is claimed.

Recommend the two profile commands for owner QA. Keep #59 open for the writable recovery decision and integration with future collection synchronization. Task 26 may project collections read-only after separate approval. Bind to the current game and discard old views on transition. All other durable workspace actions remain on hold, including collection edits, descriptors, aliases, launcher, patches and conflict resolution. #82 and #83 remain separate.
