# Task 16 · Durable persistence failure recovery and retry

12 December 2026 · [#76](https://github.com/bcssov/IronyModManager-v2/issues/76) · IMM-01 · Foundation Stabilization

## Scope and baseline

Both worktrees started clean at the requested checkpoints. Engine `v2` was at `ca3f95346adc7146b2c232377be5a98a8e3a406e`. Frontend `develop` was at `680e8a3f47c11b8380ec58a7720253ac30f9ef08`. The pinned v1 reference was `f92030e52d34e0b1e4742d9697f39892ef0db08e`. Inspection included the independent audit, both repository guides, the reconciled issue, the v1 storage delta, V2 profile and migration paths, application preferences, game selection, collection saving and the desktop locale request chain.

## Diagnosis and design

The equality optimization in `Storage` suppresses a database assignment when the mapped value matches. The six tracked setters share this path. Jot listens to the database's synchronous changed notification. It sees the newly assigned property and persists the whole tracked state. Previously, a failed file replacement left the new property installed. The next comparison matched that rejected value. An unrelated snapshot could also include it. `ApplicationPreferences` correctly waited for the preference service, but a second successful-looking response could change the runtime language without a durable write.

Before changing behavior I reproduced both a false successful second attempt and a missing write on recovery in preferences, game settings and collections. The first call threw `UnauthorizedAccessException`, the blocked repeat returned success and removing the restriction did not make the identical retry write. The in-memory getter exposed the rejected value in all three cases. The results for aliases, app and window state below are regression evidence for the shared correction, not separate pre-change reproductions.

The fix keeps the existing lock, mapped drafts, comparison and synchronous Jot serializer. At the database notification boundary it keeps one prior property reference. On failure it restores that reference on the unproxied target and propagates the original notification exception. This avoids a second persistence notification. The v2 writer performs temporary cleanup only on the failed path so no cleanup exception follows a successful replacement.

**Two related ownership and round-trip defects surfaced during verification.**

1. An ID supplied to a collection and an ID obtained by reading a collection could both change internal state without a setter. Starting at 42, changing the caller's object to 43 and a getter result to 44 made subsequent reads report 43 and 44 on the baseline. Both reads now remain 42 until explicit save. The mapping profile now copies each source object. Comparison of mapped ID lists checks Steam and Paradox values in order, preserving null positions.
2. A collection containing a null slot in `ModIds` could be written successfully but reopening attempted to populate a model from a JSON null token. The new real-profile test first failed at `ModIds[1]`. The converter now recognizes only that null interface slot. No new fields, migration steps, schema, package or cache epoch were required.

**Alternatives.** Unconditional writes would discard an intentional optimization. Keeping rejected drafts dirty until the next save risks including them in another operation. A second serialized committed store would copy the full graph and require repeated serialization or synchronization. A locale-only fix leaves other setters broken. Replacing the backend under #15 would expand the change without improving these semantics. The [contract](profile-persistence.md) states the specific synchronous observer and exclusive-writer assumptions that make reference restoration sufficient.

## Results and limitations of the contract

- One successful changed setter commits one full profile replacement. An equivalent established value succeeds without writing. Multiple edits to a detached draft perform no persistence. No pending queue survives a setter failure.
- A failed setter leaves the old storage value visible. A new read through another provider sees the same singleton database. The caller retains its own draft and decides whether to retry. An unrelated save does not silently adopt the failed draft. The real-profile test inspects every stored value immediately after an unrelated window-state save, retries within the same container and reopens via a new container.
- A failed locale save returns `-32014` and keeps both runtime and UI culture at en. The host regression checks two failures, unchanged file contents, a successful de response after restoring writes, the actual JSON before shutdown, then de and German UI culture in a fresh process. A no-op language request can still return immediately.
- `GameService.Save` commits game settings before the active-game preference. Injecting a filesystem failure at the second property leaves the first commit intact and the previous selection active. The test reopens, checks both, selects again and reopens a second time. Exceptions still propagate through the workspace. `ModCollectionService.SaveCollection` constructs a list and calls one setter. Other operations involving patches, directories or launcher files remain separate. No cross-file or multi-setter transaction has been added.
- A caller resubmitting its old mutable draft explicitly resubmits every field. The store cannot infer intent, merge stale edits or infer a command outcome after transport loss. A future throwing observer after Jot would invalidate the assumption that a notification exception precedes commit. Keep such work outside the database event. External edits to a locked profile and power-loss durability are outside this verification.

## Write and allocation observations

A disposable Release probe used the real Application test composition and v2 file writer at the pinned baseline and with the correction. Before each measured operation it set the store's last-write time to a fixed past UTC value. A replacement has a new timestamp. The counts below are **calls that replaced the file**, excluding fixture setup and timestamp manipulation. This detects whether each call wrote. It is not a syscall count. Inspection of the setter, notification and single move path establishes why a changed property produces one file replacement. Blocked writes were also observed directly through filesystem exceptions. The permanent regressions use an obstructed target to prove no-op setters still succeed without a write.

| Isolated sequence | Baseline | Corrected |
|---|---:|---:|
| 100 alternating locale edits on one unsaved draft | 0/100 | 0/100 |
| 100 explicit saves of an equal preference | 0/100 | 0/100 |
| 20 alternating changed locale saves | 20/20 | 20/20 |
| 10 reads and equal saves of 1,000 descriptors, one ID | 0/10 | 0/10 |
| Two blocked calls per setter, preferences/game settings/collections | 3 exceptions, 3 false successes | 6 exceptions, 0 successes |
| Same request after restoring write availability for each of those three | 0/3 | 3/3 |
| 20 reads and equal saves of 1,000 descriptors with 1,000 source IDs | 0/20 | 0/20 |
| 10 changed collection selection flags with 1,000 IDs | 10/10 | 10/10 |

Average managed bytes allocated on the calling thread, measured with `GC.GetAllocatedBytesForCurrentThread` around the work only. Figures are illustrative observations from a Windows Release run. They include mapping, comparison and applicable serialization, exclude file timestamp probes, and measure neither retained heap nor wall-clock speed.

| Operation | Baseline bytes | Final bytes |
|---|---:|---:|
| Draft locale edit | 376 | 376 |
| Equal preferences | 29,511 | 29,437 |
| Changed preferences | 139,128 | 139,176 |
| Read and equal save, 1,000 descriptors, one ID | 475,712 | 470,753 |
| Read and equal save, 1,000 descriptors and IDs | 919,089 | 950,753 |
| Changed selection, 1,000 descriptors and IDs | 315,192 | 539,263 |

A first detached-ID implementation using generic reflection allocated about 3.51 MB per unchanged 1,000-ID read/save. The ordered comparison brought it down to 0.95 MB, about 3.4% over the original sharing implementation. Changed selection allocated about 224 KB more per 1,000 IDs in this probe, roughly 71% over the smaller baseline. This is a material copying cost for large collection saves. It purchases independent mutable objects. No additional full-profile serialization or disk replacement was added for equality. Re-evaluate the ID representation with #14/#16 if profiling shows frequent large membership saves. Keep draft editing local until an explicit save.

## Validation record

Windows x64, .NET SDK 11.0.101 targeting net10.0, Node 26.12.1. The engine solution built in Debug and Release with zero warnings and errors. The framework-dependent Release publish reported `2.0.13-alpha+ca3f95346a`. NBGV derives this from the base commit. The tested binaries include uncommitted changes. Forge packaged frontend `0.1.8-alpha` from the exact frontend HEAD in a disposable local clone using the installed dependency tree.

| Final run | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Release Storage | 28 | 0 | 0 |
| Release Application | 28 | 0 | 0 |
| Release Services | 637 | 0 | 1 |
| Release Headless, including migration corpus, onboarding and real IPC | 68 | 0 | 0 |
| Release Localization | 39 | 0 | 0 |
| Debug Storage | 28 | 0 | 0 |
| Debug Application | 28 | 0 | 0 |
| Debug Headless, focused locale retry, restoration and logging | 6 | 0 | 0 |
| Frontend Vitest with published engine | 23 | 0 | 0 |
| Packaged Playwright, existing | 9 | 0 | 0 |
| Packaged Playwright, disposable IMM-01 retry and control | 2 | 0 | 0 |

Final totals were 862 .NET passes and 34 frontend passes, zero failures and one skip. Playwright also reported a NO_COLOR/FORCE_COLOR precedence warning. One existing Services Stellaris performance probe stayed skipped. Configuration repeats count as executions. Intermediate observation probes and earlier test iterations are excluded. The initial Debug Application run had 24 passes and four failures. Simple Injector diagnosed the test fixture's singleton/transient registration for one resource provider. The fixture now shares a single instance as Headless does. The initial null-slot failure described above also led to a correction. No diagnostic checks were disabled.

### Reproduction and tools

- Built `IronyModManager.sln` with `dotnet build`, each configuration, `-p:Platform=x64 -m:1 --disable-build-servers -p:UseSharedCompilation=false -p:UsedAvaloniaProducts=`. Ran project-level `dotnet test` with the same worker controls, using `--no-build --no-restore` for prepared outputs. Used `MSBUILDDISABLENODEREUSE=1`, disabled CLI build server reuse and omitted NuGet audit during local validation. Debug Headless filter covered Ipc_locale_retry, Ipc_selects_locale, Missing_or_invalid_NLog, Packaged_NLog and Preinitialization_logging.
- Published the Headless project with `dotnet publish -c Release` to an isolated directory. The checked-in process suite uses the real copied host. A separate disposable Content-Length framed client ran against the published executable with independent temporary profile, legacy, Steam and diagnostics roots. With a read-only profile file, two identical de requests each returned −32014, en stayed active and file bytes did not change. Without retry, a new process restored en. With permission restored the same request returned de, JSON contained de, and an equal request succeeded even while read-only without changing bytes. The next process returned de for locale and UI culture. The no-fault control also restored de.
- Ran `npm run version`, `npm run typecheck`, `npm run localization:check -- <engine>` (seven catalogs, 575 keys), `npm run test`, `npm run build` and `npm run test:smoke` with the published engine. The additional desktop cases used a temporary Playwright file beside the test suite in the disposable clone. Setup selected Dark and English. Two blocked German selections showed an alert, retained en and unchanged bytes. On retry the alert disappeared, the connected label switched to German and the store held de. Closing Electron and reopening on the same engine profile with a separate Chromium user-data directory restored the German selector, label and engine UI culture. The control reached the same result without a failed attempt.
- No application user profiles, installed games or personal collections were needed. Windows execution provides no Linux or macOS qualification. The permanent RPC test uses an obstructed destination on Unix because replacement permissions there differ. No power-loss, remote filesystem, signed release or full performance qualification is claimed.

## Change inventory and disposition

| Engine files | Purpose |
|---|---|
| `src/IronyModManager.Storage.Common/{IStorageProvider,PropertyChangedInterceptor}.cs` | Document one-setter semantics and restore failed replacements. |
| `src/IronyModManager.Storage/{MappingProfile,Storage}.cs` | Detach source IDs and compare mapped lists in order. |
| `src/IronyModManager.Storage/Store/{DIConverter,V2JsonStore}.cs` | Preserve null source slots and end the successful write path at file replacement. |
| `src/IronyModManager.Application.Tests/GameWorkspaceProfileTests.cs` | Real profile, six setters, mutability, reopen, second-write failure and fixture lifetime. |
| `src/IronyModManager.Headless.Tests/IpcProcessTests.cs` | Repeatable real process locale failure and retry. |
| `docs/v2/{profile-persistence,application-layer,localization-infrastructure,functional-parity-matrix,task-16-validation}.md` | Contract, workflow limitations, SET-01 and evidence. |

**IMM-01 is resolved for the tested v2 storage and locale path.** The contract is suitable for single durable replacements. Keep production workflow mutations gated on #79's commit and reconciliation design, including partial success. Proceed with #77 and #78 on the planned profile recovery track. Coordinate #80 before publication by mixed versions. Define #81 timeout recovery against #79. No change to those scopes or to #15 is required. No frontend production or permanent test changes were necessary.

The branch tips remain unchanged. The engine changes are unstaged for review and the frontend worktree remains clean. No issue, Git history, release or v1 branch changes were made.
