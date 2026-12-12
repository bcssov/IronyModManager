# Task 20 verification — pre-publication compatibility (#80, IMM-05)

## Decision and scope

Windows x64 development pair. Engine `v2` at `167c994c0aa6e7e513a7c591986d18e9fce8365c` and desktop `develop` at `087b3f1c934d5f5cb7388b4d86c9c35eafec21bc` started clean and matched origin. Versions in this run reflect these commits plus working changes. The accepted restart lifecycle and offline Chromium policy are unchanged.

Previously the desktop could receive a matching setup plan, publish choices and only then check engine identity, SemVer, RPC and capabilities during initialization. The [connection contract](ipc-protocol.md#connection-qualification) now uses one read-only description on the actual child. Main enforces policy before interaction and validates the final handshake again. The engine shares its descriptor and lazy catalog with setup. This adds one local round trip per connection and retains one catalog revision, with no profile serialization, new process, polling, network call, schema change or command history. A version floor alone cannot distinguish the two builds below with the same Git version.

## Reproduction and controls

- Published the current Git-versioned engine (`2.0.19-alpha+167c994c0a`), the pre-change Task 19.1 engine (same version, no description), a copy of the current distribution with trailing whitespace added to its English catalog, and an isolated build of the new code at `1.99.0-alpha+167c994c0a` with the original catalogs. The unsupported fixture used a disposable version file because the nested build inherited Git history. Its initial build attempts lacked the localization generator and signing inputs. Reused the prepared generator, normal assembly signing path and public identity resource. No production signing or version configuration changed.
- Ran the baseline and corrected clients against that same low-version host in four disposable probes. Before correction both fresh and import returned `Completed` and wrote onboarding markers before rejection at the version floor. Import also wrote the migration marker. After correction both failed the same version check before interaction with no destination. These four comparisons are separate from the maintained suite.
- Headless process tests verify no profile creation or initialization, no lock dependency, invalid parameters and descriptor parity. Existing process coverage includes cancellation, identity, migration and handoff.
- Vitest exercises policy and alters inbound frames on real connections for both fresh and import. The writer records no initialization or completion, with no destination or staging directory and unchanged legacy and game fixtures. Other tests cover exit during qualification, compatible → incompatible → compatible replacement, unchanged existing files, and markerless discovery with locale writes unavailable on legacy and mismatched hosts. Two initial discovery assertions supplied a lowercase ID. Using the ID returned by the registered game list fixed the fixture.
- Packaged Electron `0.1.12-alpha` rejected all three mixed pairs for both setup modes with localized feedback and retry, no finish action or destination, and unchanged migration sources. Controls include fresh and imported preferences, locked and invalid profiles, collisions, adoption, discovery, locale persistence and controlled restart with and without a write.

## Repeatable checks

Build `IronyModManager.sln` for x64 Debug and Release with `-m:1 --disable-build-servers -p:UseSharedCompilation=false`. Run the listed test projects individually with `dotnet test`. Publish Headless from the Git checkout in Release. Follow **Verify a local pair** in the frontend README with all three optional executables for the full matrix. Use temporary profile, legacy, Steam, game, diagnostics and Electron user-data paths. The development pair negotiated RPC 1.0, including `profile.lifecycle.v1`, with seven catalogs, 590 typed keys and revision `63da19e8f23d4f37425d4aa1d7576113e0a904c9e77607023a85f996df9caedf`. Existing bundled compatibility and retry messages cover pre-locale errors.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 97 | 0 | 0 |
| Headless Debug | 97 | 0 | 0 |
| Application Release | 28 | 0 | 0 |
| Application Debug | 28 | 0 | 0 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Vitest including integration | 61 | 0 | 0 |
| Packaged Playwright | 22 | 0 | 0 |
| Total | 400 | 0 | 0 |

Both solution builds reported zero warnings and errors. Typecheck, ESLint, Prettier, catalog drift check and Forge packaging passed. The separate `test:engine` run passed all three tests already included in Vitest. The simulated shutdown refusal logged its expected diagnostic. Playwright reported a console color environment warning.

## Limits

IMM-05 is resolved for the tested pair. Qualification assumes honest, consistent metadata from the configured local engine. A final contradiction or transport loss after publication still requires readback and the explicit handoff rules of #78 and #79. An old engine without description can prove base compatibility only after destination-aware existing-only startup. This exception cannot publish or change locale. #81 must honor the negotiated locale gate on every connection and bound waits and reconcile uncertain writes. #56 owns replacement distribution and #51 owns instance routing. No public release, macOS or Linux qualification is implied.
