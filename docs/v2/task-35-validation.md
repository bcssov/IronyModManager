# Task 35 qualification on Windows

The starting engine v2 was 9bdc07b9ab85bf5bc89880ad4bea384af4c6a73f. The starting desktop develop was 75c23c4a07de1c313786867091a04c89a05b13d7. Both matched origin before editing. The prior desktop run 49268537290 hit the noncanonical temporary archive fixture. The test now obtains the real temporary root before expecting dispatch failure. No runtime association rule changed. See [workspace snapshots](workspace-snapshots.md) for admission, recovery, storage and transfer design.

## Evidence

Release tests passed Application 79, Headless 110, Storage 28 and Services 659 with one opt-in profiling test skipped. They cover architecture, catalog revalidation, working history, storage and IPC. The engine-backed desktop Vitest pass was 134 with four optional binaries skipped. Type checking, ESLint, formatting and catalog comparison passed. Seven catalogs contain 763 typed keys at c6016c256587db88ffba7378e9d1dd1a204e888d92f0c4a23dc857cd17e7cb60.

Packaged Electron with a real isolated Release engine passed 23 scenarios with 11 optional older-binary scenarios skipped. The 551-row fixture included duplicate references, unavailable rows and 180 frames of changing scroll position. Search and list stayed at a single vertical coordinate each with 80 mounted checkbox rows. The last test after inactive inspection now asserts local window movement with no new pipe traffic. The shell test compares all 550 expected names using the name cell title, excluding transient membership glyphs. The delayed filter tests reject stale success and failure. Reviewing a local predicate suspends window changes until the command is handed off. Search and sort are guarded during review. A separate set check covers m000 through m099 and Undo restores the previous slots.

Independent Windows probes used disposable data. Process kill after checkpoint publication restored the exact order. Returning a stale journal after an ABA change blocked recovery. Denying journal retirement after a real profile replace kept the older evidence intact across another move. Restart recognized the already committed target without rewriting it. A blocked staging path refused shutdown while allowing a successful retry on the same connection. Changing locale before the kill preserved both sections. These were separate probes on the working engine during development. The final Headless suite also includes process interruption. No power-loss simulation was performed.

Cold, warm, added, removed and same-size same-mtime changed descriptors were probed independently. An unreadable descriptor, unavailable user or mod directory and corrupt catalog exercised cache preservation and rebuild. The 1,728-row probe transferred 678,579 bytes across two fragments. Replay, supersession by another stream and wrong offset failed. A previous stream can finish after a refresh, so connection and scan checks remain mandatory. Evaluation changed four records in an 88-row delta. The independent audit found publication, shutdown, provenance and local review edge cases. They were resolved and retested within their reported scopes.

## Measurements

These are local samples with instrumentation, scheduling variation and different workloads. Do not treat them as thresholds. Separate Task 34 and Task 35 packages ran the same disposable 551-descriptor script. Cold time starts at Finish setup, warm at first window. Working set totals sum Electron processes plus the engine at roughly 100 ms intervals. Shared pages may count more than once. Samples can miss brief peaks.

| Measurement | Task 34 | Task 35 |
| --- | ---: | ---: |
| Cold rows / live ms | 842 / 851 | 840 / 851 |
| Restart rows / live ms | 1389 / 1396 | 884 / 1120 |
| Cold engine stdin bytes added during 180 frames and settling | 498783 | 0 |
| Restart engine stdin bytes added during scroll | 504779 | 0 |
| Search m049 cold / warm ms including debounce | 330 / 332 | 329 / 312 |
| Initial publication sampled peak MiB | 482 | 494 |
| Restart through live sampled peak MiB | 473 | 483 |
| Cold after scroll total / engine MiB | 588 / 135 | 590 / 130 |
| Restart after scroll total / engine MiB | 568 / 120 | 560 / 114 |
| After three HOI4 to Stellaris round trips total / engine MiB | 576 / 129 | 574 / 132 |
| Same point Electron main / renderer KiB | 104372 / 195408 | 106304 / 194252 |

A separate Playwright comparison measured add 148 → 87 ms, drag 89 → 84, block 63 → 60, jump 66 → 94, filtered removal 123 → 59, header clear 106 → 44, Undo 57 → 61 and Redo 51 → 84. Cross-window drop reached position 243 in 2882 ms versus 1989. Header add now includes waiting for durable data, 936 ms versus 61. The visible interaction and durable readback clocks differ. Task 34 exercised 30 short-list drags. Task 35 exercised 101 with final disk comparison in 6212 ms.

A separate 551-slot in-process test accepted 101 moves in 766 ms. It observed 100 journal renames, a final 2598-byte journal and one profile setter. Revision 101 was recoverable by the 845 ms observation. The explicit drain took 12.82 ms. The caller allocated 133821352 bytes across repeated queries and edits with a 639424-byte managed heap increase after collection. This includes history and workspace structures. It does not isolate worker allocations. Checkpointing substantially reduces full saves while retaining frequent small writes.

The independent 14-run storage comparison used .NET 10 and repository LiteDB 5.0.21. At 551 descriptors JSON versus LiteDB medians in ms were creation 3.87 / 15.44, load 4.05 / 4.13, fresh process load 39.03 / 73.26, update one 4.17 / 0.40, batch of 50 3.94 / 1.03, removal 4.18 / 0.16, mixed sync 4.03 / 0.85 and rebuild 4.40 / 15.86. Disk KiB was 255 / 456. Load allocation KiB was 601 / 2793. At 5510 rows full load was 7.54 / 14.89 and mixed sync 8.58 / 0.85. One hundred separate small changes strongly favored LiteDB at 452.11 / 8.65 ms. Choose System.Text.Json for complete loads and one coalesced changed snapshot. Revisit if the workload becomes frequent individual writes.

The service fixture with 551 ZIP files and descriptors took 107.70 ms cold, 22.72 ms for provisional load and 93.39 ms to verify. Allocated bytes were 26866528, 3682688 and 17923264 respectively. Retained managed deltas were 430944, 765496 and 641840 bytes relative to the starting heap. This tests catalog work with small archives. It does not measure large payload decompression. No separate production counters for OS reads, parser calls, serialization-only time or worst-case dirty time were installed. A stuck writer can keep the profile dirty beyond the scheduling deadline.

## Owner review

Use the frontend Start-IronyQA.ps1 with the sibling Release Headless build. Use a disposable profile for failures. Compare first and second startup. Search while verification runs, change descriptors outside the application in the disposable folder and refresh. Check unavailable and restored roots. Scroll both ways while watching the search bars, flick checkboxes, drag across windows, use keyboard movement, sort, Undo and Redo, and inspect both context menus. Change locale and game during bursts. Close with changes pending and verify the exact order on restart. A failed drain must keep the window accessible and Retry Save must retain the edits after the fault is removed. Preserve ambiguous recovery evidence. Owner freestyle interaction, extended archive work under #82 and platform qualification remain separate from this automated evidence.

## Follow-up stress

A short-list stress extension exposed a window between accepting Redo and rebinding the installed rows. A seven-row selection could be lost before the next checkbox click. Invalidate the prior membership window at admission, guard selection and checkbox changes until the binding is current, and retain programmatic focus while awaiting that binding. The independent auditor reviewed both the lost selection and cross-window focus cases. A final packaged run verified End and Home at positions 551 and 1, 12 checkbox changes followed by immediate Undo and Redo in 601 ms, a seven-row Shift selection and 101 subsequent drags through final readback in 6626 ms. These timings are observational. The final script verified zero additional stdin bytes across scrolling, 3905 before and after.

The Task 34 and 35 memory comparison uses the paired measurement packages before the last selection guards. The final extended stress sample reported Electron alone at 581520 KiB including 110800 KiB main and 310636 KiB renderer. Longer sessions and unscripted overnight usage remain useful #97 follow-up. Neither a single run nor a shorter latency proves the original owner failure had a unique cause.
