# Task 19 validation — durable command outcomes

2026-12-12 · [#79](https://github.com/bcssov/IronyModManager-v2/issues/79) · IMM-04 · Windows x64

Engine `v2` at `d92d237c1ebcf6f4d7a20a4c27a09211e91e79c8` and desktop `develop` at `8667c9b10310103318e772bbee7c6b57840fdb78` started clean with matching upstream heads. The v1 reference was `f92030e52d34e0b1e4742d9697f39892ef0db08e`. Results cover the working changes on those bases.

## Decision

**IMM-04 resolved for the tested pair.** The previous worker sampled cancellation after invoking the handler. That could turn an already published profile into a reported cancellation on a healthy pipe. [PendingRequest](../../src/IronyModManager.Headless/Ipc/PendingRequest.cs) now orders intake against the last safe checkpoint under its existing lock. [RpcSession](../../src/IronyModManager.Headless/Ipc/RpcSession.cs) only emits cancellation for an observed cancellation exception. It preserves returned results and failures. EOF also stops queued dispatch while intake is cancelling outstanding entries.

The [protocol contract](ipc-protocol.md#command-outcomes-and-reconciliation) separates permission to enter the irreversible section, actual commit, and confirmation at the client. The callback into the request gate runs after [migration](../../src/IronyModManager.Headless/Migration/ProfileMigration.cs) checks and before the directory move. Standalone migration has no callback. Locale validation in [RpcEngine](../../src/IronyModManager.Headless/Ipc/RpcEngine.cs) precedes the gate around the synchronous setter. Direct bootstrap closes cancellation before initialization, which can create artifacts independently. Existing-only handoff retains Task 18 digest and lock checks.

An onboarding-only override would leave other commands exposed. Disabling cancellation for the whole call would waste the opportunity to abandon a prepared stage. An operation journal would add writes and retention without a current need for cross-session attribution. The gate uses one short additional lock acquisition per commit attempt and an onboarding method delegate. There is no new IO, polling, profile copy, request history, protocol version or schema. The pending limit stays at 16 and framing stays at 1 MiB. No throughput benchmark was needed to establish those structural costs.

## Evidence

- **Ordering.** [DurableCommandProcessTests](../../src/IronyModManager.Headless.Tests/DurableCommandProcessTests.cs) links the production gate and RPC contract into the process-test project, which otherwise runs Headless out of process. Both orderings, repeated cancellation and cancellation through a retired reference are deterministic. No timing hook runs in the host.
- **Process tests.** The tests wait for a staging directory, the published directory or changed store bytes. The saturation case admits one active plus 15 queued commands, rejects the next with `-32003`, checks IDs and accepted cancellation, then retries and initializes. EOF during staging drains without publication. Fresh and legacy cases cover cancellation, stage removal, marker contents, source preservation, late cancellation, an unconsumed reply, initialization and restart. Existing tests retain collision, source change, identity, markerless, lock and repeated locale failure coverage. Filesystem observations order client actions but cannot establish the exact response-write instruction reached by the worker.
- **Partial completion.** [GameWorkspaceProfileTests](../../src/IronyModManager.Application.Tests/GameWorkspaceProfileTests.cs) blocks the second write. Reopening retains Fixture Two settings and Fixture One selection. Explicit retry completes selection. A selection error alone cannot certify zero effects. The Application workflow must report independent effects and read back authoritative state before retry. No multi-setter rollback or workspace RPC is claimed.
- **Published executable.** Direct framed requests to Windows `2.0.17-alpha+d92d237c1e` with private temporary roots observed staging, sent two cancellations, received `-32800` and found neither a destination nor a stage. The identical fresh request published. Cancellation after observing the destination returned `Completed`, and initialization restored Croatian. A valid locale request queued behind initialization was cancelled and left Croatian effective. On a subsequent German write the probe observed file replacement, sent cancellation and closed input without awaiting the reply. A new process restored German and Dark. Published and final Release test assemblies differed at the binary level. An ordered SHA-256 comparison of method IL matched all 1,240 Headless bodies and all 175 Application bodies. A separate discovery probe observed a process read count increase of 3,185 against 1,250 synthetic descriptors before sending cancellation. The host returned `-32800`, answered a locale read and returned all 1,250 mods authoritatively on retry. The process counter is observational. Application tests separately cancel deterministically before and during the service call.
- **Electron.** Main preserves unconfirmed drafts and rejects stale client responses. A Vitest transport test drops the actual published host's successful setup frame before correlation, then advances the client clock through the 120-second deadline. Reconnect keeps the Croatian/Dark draft, refuses duplicate completion, waits for adoption and restores the published settings. Coordinator tests cover known cancellation, rejection, internal faults, lost replies and stale locale success. The packaged Forge desktop `0.1.10-alpha` ran against the published engine. Playwright covered normal setup, collisions, recovery, preferences and restart. Frame suppression ran in the integration test outside the packaged UI.
- **Localization.** Seven translated `Desktop.LocaleUnconfirmed` entries distinguish unknown language persistence from rejection. C# resources and TypeScript keys/catalogs regenerated. 587 keys, revision `a3eb9dbddcf49cc8e538cfae83ab501e0da5d942009b95bbf61cc01f70f890c3`.

## Validation record

Final passes by suite, excluding exploratory runs, repeated runs and standalone probes.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 95 | 0 | 0 |
| Headless Debug | 95 | 0 | 0 |
| Application Release | 28 | 0 | 0 |
| Application Debug | 28 | 0 | 0 |
| Storage Release | 28 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Localization Release | 39 | 0 | 0 |
| Vitest with published integration | 31 | 0 | 0 |
| Packaged Electron Playwright | 13 | 0 | 0 |
| Total | 994 | 0 | 1 |

The existing Services skip is `Stellaris_Performance_profiling`. The first Vitest run had 30 passes and one failure because the new fixture named a missing Steam directory. Using the existing disposable root fixed the fixture. The repeated suite passed. Playwright emitted a console color environment warning.

- .NET SDK 11.0.101, net10.0. Ran `dotnet build IronyModManager.sln` with `-p:Platform=x64` in Release and Debug, then project-level `dotnet test --no-build --no-restore` for Headless and Application in each configuration. Storage, Services and Localization used project-level Release tests with builds. Published `src/IronyModManager.Headless/IronyModManager.Headless.csproj` via `dotnet publish -c Release` to isolated output. Builds used a single worker, disabled build servers and disabled shared compilation.
- Ran `cmd/run-tools.bat` from its command directory and `npm run localization:sync` against the engine checkout. A temporary frontend checkout with the working changes and existing dependencies ran npm scripts `version`, `typecheck`, `lint`, `format:check`, `localization:check`, `test`, `build` and `test:smoke`. Integration used `IRONY_ENGINE_EXE` pointing to the Git-versioned publish. Tests used disposable profile, legacy, Steam, game-data, diagnostics and desktop user-data locations.

## Review boundary

Current state can be verified without proving which request produced it. A forcibly terminated writer can leave an ignored sibling stage. Filesystem crash durability, Linux and macOS remain unqualified. The [future command gate](ipc-protocol.md#gate-for-new-mutations) applies to #59, #61 and #13. #80 must qualify the paired host before publication. #81 must bound preference waits and reconcile late responses within the active connection. Neither gate is closed by this work.
