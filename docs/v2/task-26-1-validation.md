# Task 26.1 · Focused collection workspace stabilization

Windows x64, uncommitted Task 26 over engine b845fa406eaeaf41b276af89388007986f47e3ba and frontend b3a37cc50fb986ac5daf0391fa8f6d8b1af92b8a. See [initial validation](task-26-validation.md). The collection workspace remains read-only. Historical parallel lists, null positions, fallback resolution and the storage format are unchanged.

## #85 · Recovery and scan provenance

**AUD-02.** In an isolated composed Application fixture, real launcher-settings.json changed the effective source for the same game from Alpha to Beta without a game command. After reading the new stamp, both old page requests succeeded before the fix. With Beta offline, cached Alpha even appeared in preview. Repeating the probe after the fix rejected both pages and yielded no stale cache or preview. GameWorkspaceProfileTests.Launcher_change_retires_pages_and_cached_members_even_for_the_same_game exercises both request orders, argument-only reuse and recheck with healthy Beta. Alpha is missing and the safety lock survives recovery.

The scan carries game, effective user directory, descriptor type, ordered Workshop directories and custom source identity. Page reads check effective sources and safety state. Source changes retire the dataset and prevent service fallback across roots on rediscovery. Source tracking retains one key per encountered game. This protects observations at request boundaries. External filesystem changes can still race a read.

**AUD-01.** The previous retry reused an expired stamp by inspection of the code. In packaged Electron, collections.smoke.ts changes the isolated launcher source, observes expiration, retries through authoritative game.context and sees Beta. Toolbar Refresh back to Alpha also succeeds. A test-only delay holds a real readback across another change. The next expiration remains visible with unavailable membership, one readback and no automatic replay. The live IPC test separately expires a library revision with a current stamp, observes -32018 and reloads with a null revision.

## #86 · Validation and wire contract

**AUD-03.** test/collections.test.ts challenges Electron main with contradictory synthetic responses covering lock, authority, unknown scans with available IDs, inconsistent summaries, selection/count and duplicate identities. Valid controls include distinct occurrences of one installed ID, inactive inspection, active outside the catalog window and recovered data under lock. Both request validators reject duplicate installedIds. The membership lookup is a set, while ordered occurrences retain their positions.

**AUD-04 and AUD-10.** Headless.Tests/IpcProcessTests.Ipc_collection_requires_explicit_fields_and_bounds_the_full_escaped_response omits each of 13 required fields individually and checks -32602 against the process. It covers duplicate lookup IDs and accepts applicable explicit null, zero and false values. RPC remains 1.0.

UTF-8 sizes measured from the real JSON-RPC response including ID and result, excluding Content-Length framing, were 737,316 bytes for the escaped fixture and 257,056 for the correlated fixture. The former exercises 80 catalog entries, 80 virtual rows, two 8,192-unit context names, 512-unit descriptors, 256-unit labels and aliases, 19-digit remote IDs and 80 distinct lookup IDs. The second returns 80 included IDs. Both fit 1,048,576 bytes. These are concrete envelopes, not a proof over all possible strings.

**AUD-03 follow-up after the run below.** Each reported included ID unseen on the page needs at least one distinct occurrence outside the window. Added rejection cases for an empty collection, a complete missing-only result and two unseen IDs with only one unseen slot. Both filtered and paged partial results with sufficient unseen slots pass. Repackaged the frontend and verified collections.page, the new validator diagnostic and the catalog revision in app.asar. Standalone Vitest passed 42 with 47 environment-dependent skips without paired engines, including both collection tests. Typecheck, lint, formatting and catalog checks passed. The packaged results below predate this additional main-process check. Independent smoke verification is pending.

## #87 · Visible membership and identity

**AUD-05.** The installed window and inspection context own the membership result. Pending (…), unavailable (?), confirmed member (✓) and confirmed absence are distinguishable. Packaged tests exercise membership outside the visible collection results, then control response order in an Electron fixture. They hold a second window, change inspection, fail the newer lookup, release a stale positive, retry and change filter. The delayed and failed responses are injected at the desktop boundary.

**AUD-08.** A keyboard-accessible popover reveals both context names. The patch value and check legend refer to the inspected collection. Tested Enter and Escape at 800×520 with opposite patch values and names differing after a 306-character prefix. Review images in frontend out/task261-review include long-names.png and dual-de.png. Complete rows per panel were 6 at minimum, 14 at 720p, 26 at 1080p, 38 at 1440p, 36 maximized and 9 in the scaled fixture.

## #88 · Search, cancellation and retention

**AUD-06.** Collection_search_preserves_service_predicates_and_unknown_achievements compares the retained service filter with the occurrence path using selected flags, selected:--no and selected:--yes, AND/OR, alias, virtual Steam IDs, version:4.6 without a version and known/unknown achievements. This uses the shared service implementation rather than running a v1 executable. The host executes `odabran:da && izvor:steam`. Packaged tests exercise `odabran:da && izvor:lokalno`, locale changes at offset 80, reset to the first position and a narrower result at original position 521.

**AUD-07.** Cancellation_inside_collection_work_allows_the_next_read runs real projection filtering and ordering on 10,000 repeated occurrences with controlled dependencies. Cancellation on Name access 100 tests filter evaluation and sort key extraction. The table shows single-run observations in milliseconds from cancellation to exit and through completion of a subsequent sequential Application read.

| Phase | Before exit | Before through next | After exit | After through next |
| --- | ---: | ---: | ---: | ---: |
| Filter | 24.66 | 25.72 | 0.09 | 1.09 |
| Sort keys | 4.45 | 5.30 | 0.05 | 1.05 |
| File callback | 1.22 | 4.01 | 0.20 | 1.20 |

Filter and sort Name visits fell from 10,002 including setup to 100. The controlled achievement callback reads a real file and cancels inside the callback. This does not measure archive reader latency, interrupt a blocking system call or establish cancellation during final comparisons.

Separately, test/engine.integration.test.ts resolves 551 distinct fixture mods on the published host and queues game.context behind an uncancelled collection query. Elapsed times from dispatch to query and following FIFO response were 16.89/17.36 ms for Fixture and 50.21/50.64 ms for achievements:yes. These observations characterize ordinary work. They set no latency target and provide no transport cancellation bound.

**AUD-09.** Clearing inspection without an active collection drops the projection and ordering. The reuse, clear and reselect test observes two resolutions through a substitute service. This checks cache lifetime without measuring heap reclamation.

## Validation record

Full solution Release and Debug builds passed without warnings. Project tests used non-reused workers. Published Release Headless 2.0.25-alpha+b845fa406e and packaged Electron 0.1.18-alpha ran with disposable profile, launcher, game and desktop data. Packaging used a disposable checkout with current frontend changes overlaid. Mixed-version controls include reconstructed historical RPC surfaces and altered version/catalog fixtures. They do not qualify every historical binary combination.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| ApplicationRelease | 50 | 0 | 0 |
| ApplicationDebug | 50 | 0 | 0 |
| HeadlessRelease | 99 | 0 | 0 |
| HeadlessDebug | 99 | 0 | 0 |
| ServicesRelease | 637 | 0 | 1 |
| StorageRelease | 28 | 0 | 0 |
| LocalizationRelease | 39 | 0 | 0 |
| vitest | 89 | 0 | 0 |
| Published engine integration | 5 | 0 | 0 |
| Packaged Electron | 31 | 0 | 0 |
| Local QA integration | 22 | 0 | 0 |
| Local QA packaged | 2 | 0 | 0 |
| Total | 1151 | 0 | 1 |

Counts include repeated configurations and local QA controls. The existing Services performance profiling probe stayed skipped. The shutdown warning in Vitest comes from the deliberate disconnected-engine failure test. Earlier fixture development runs and timing probes are excluded. Local QA used the development engine with preference and engine integration tests plus two packaged collection scenarios.

Typecheck, ESLint, Prettier and localization drift checks passed. The repository generator and frontend sync produced seven aligned catalogs with 691 typed keys at `758e84144180417b7babf166c72bda4545642a2ab2559d65e01300b4b25fbc71`. No Linux or macOS execution. Continuous scrolling (#89), lazy achievements (#82) and durable collection commands remain separate.
