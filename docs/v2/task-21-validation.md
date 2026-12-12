# Task 21 verification — preference deadlines and desktop bridge (#81)

## Review baseline

Windows x64. Clean and in sync with origin before implementation. Engine `v2` at `1cf82ccfe5b776eaeec1074abe1b2dd1702e06a6` and desktop `develop` at `5572f365e9672fed0138154c940c17da2bb8fed8`. Tested working changes on those Git versions. No persistence schema or engine execution changes.

## IMM-06 evidence

The previous client's two locale calls used bare sendRequest. Two disposable baseline probes withheld a real response from the published host, advanced the controlled clock by 120 s and found both operations still pending in separate runs. Subsequent games.list succeeded on each live connection. This demonstrates missing bounds under injected response loss. No spontaneous production stall was observed.

The [desktop wait contract](ipc-protocol.md#bounded-desktop-requests-81) reuses the ordinary 30 s client deadline. A setter can take one additional 30 s read on the same connection. No active polling, additional process, persistent receipt or retry queue. The client requests cancellation and settles abandoned local correlations through the JSON-RPC reader because sending cancellation alone retains pending entries. No local expiry is reported as engine-accepted cancellation. C# retains the commit decision. The serialized writer and FIFO worker are essential for the single readback. A recovered snapshot establishes current effective state. Only reopening independently exercises durable restoration.

- The desktop checks connection identity, ready revision and request generation. Overlapping writes are refused. Restoration reads coalesce. A failed read preserves the last translation. An unknown mutation blocks new submissions until a successful check or fresh qualified restoration. An acknowledged rejection permits a new explicit decision.
- The 11 published-host preference tests in `test/preference.integration.test.ts` use the actual client, coordinator, JSON-RPC and disposable stores. They hold real frames, simulate errors, drop a request before admission and exercise both committed German and rejected unsupported Japanese with fresh-process readback. Five successive timeouts on one connection check cancellation, timer and correlation cleanup and late ID isolation. Other cases release stale success, failure and cancellation during newer activity, exercise explicit read errors and host exit, and suppress both setter and shutdown delivery to check EOF recovery and lock reacquisition.
- The packaged tests accelerate selected 30 s main-process deadlines through a test-only clock in Playwright. A read-only Windows store produces a real acknowledged save failure. A deadline under the same fault recovers the actual language in place, followed by a successful explicit change. Two restart cases establish committed and unchanged states, expire the mutation and its automatic check, dismiss the offer, verify write refusal, expire an explicit check, then accept restart. They verify replacement PIDs and authoritative locale on the new qualified connection. Controlled early expiry does not establish exact wall-clock latency or cancellation timing inside C#.
- Single-engine ownership, profile conflicts, semantic validation, cancellation, mixed binaries, legacy discovery-only access, catalog restrictions, reconnect and Chromium policy remain covered. This run does not qualify every forced-termination path, blocked event loops, arbitrary pipe saturation, Linux or macOS.

## IMM-07 verification

The frontend architecture inventory now lists all ten signatures from `src/shared/desktop.ts`. Checked each against the document and the preload implementation. The boundary test exercises the exported names, channel arguments and subscription. Reinspection and adoption are revision-bound actions of finishOnboarding. No new renderer operation or raw transport access was added.

## Reproduction and results

Use the paired procedure in the frontend README with absolute paths and isolated profile, Steam, game, legacy, diagnostics and desktop roots. Published Release Headless from Git (`2.0.20-alpha+1cf82ccfe5`) and packaged desktop `0.1.13-alpha`. Mixed tests used an isolated build with the previous pre-description implementation, a below-floor build and modified catalog bytes. RPC 1.0 and profile.lifecycle.v1 remain unchanged. The engine generator and frontend projection added three messages to all seven catalogs, taking 590 typed keys to 593. Revision `9d0effd86d7df411f93d96c24f905566481e1ae394e695af90e7568e91c2722f`.

Built IronyModManager.sln x64 in Release and Debug with single-worker builds, shared compilation disabled and build servers disabled. Both reported zero warnings and errors. Ran dotnet test per project without rebuilding. Selected Headless in both configurations for process behavior and Application, Storage and Localization in Release for the affected contracts. No parser or game service changes. Ran npm test and npm run test:smoke with all executables present. The separate test:engine run repeated three passing Vitest cases. Reruns and the two baseline probes are excluded below.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 97 | 0 | 0 |
| Headless Debug | 97 | 0 | 0 |
| Application Release | 28 | 0 | 0 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Frontend Vitest | 72 | 0 | 0 |
| Packaged Playwright | 23 | 0 | 0 |
| Total | 384 | 0 | 0 |

Typecheck, ESLint, Prettier, localization drift, packaging and whitespace checks passed. Early type and lint diagnostics were corrected. A shell-quoted Playwright filter failed to launch and was replaced by file selection and the full suite. The shutdown refusal fixture intentionally logs an error. Playwright reported a console-color environment warning.

## Stabilization disposition

IMM-01 through IMM-05 retain the Task 16 single-setter contract, Task 17 identity rejection, Task 18 explicit handoff, Task 19 truthful commit boundary and Task 20 per-process qualification. Task 19.1 supplies controlled restart and local Chromium restrictions. IMM-06 and IMM-07 are resolved for this pair. #48 localization and #73 future settings can reuse the preference rules. #51 and #56 retain instance routing and distribution responsibilities.

Recommend proceeding to an independently authorized read-only game workspace snapshot. Keep the durable workspace hold. #59, #61 and #13 still need domain-specific preconditions, independent commit points, partial completion, readback and retry rules. A locale snapshot cannot reconcile a multi-effect game, collection or Solver command. No general transaction, automatic replay or cross-platform release qualification is implied.
