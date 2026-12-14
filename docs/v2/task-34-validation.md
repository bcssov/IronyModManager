# Task 34 · Mod context actions

Scope is S1–S5 and C6/C7 of the Task 33 inventory. Baseline engine v2 5022e70a96c9cf78b895382c4cf56edc1abbf4bb and desktop develop 2c49acaf273f2ed07fb746a9974ed249b459e634. The frontend baseline passed Actions 49197546201. No engine v2 run was found in the baseline query. Current evidence below is local.

## Interaction and source evidence

The owner overview PDF illustrates example menus. The conditions below follow revision 8d0b86c1636a666da243e4a04229e2e525967e85. I and C refer to InstalledModsControlView.xaml.cs and CollectionModsControlView.xaml.cs. VM references use the respective ControlViewModel.cs files. Controls/ListBox.cs 111–147 distinguishes a hit-tested row from the background.

| ID | v1 menu sites and handlers | Task 34 |
| --- | --- | --- |
| S1 | I 155–160,195–205 and C 393–406, VM 1007–1014 and 2049–2055 | Open the actual eligible directory or associated mod file. Never substitute its parent. |
| S2 | I 173–176 and C 374–377, VM 966–973 and 2008–2015 | Request the system browser for the mod page. |
| S3 | I 179–189 and C 380–391, VM 984–1005 and 2026–2047 | Open that Workshop page in Steam. No game launch. |
| S4 | I 173–176 and C 374–377, VM 975–982 and 2017–2024 | Copy the HTTPS address. |
| S5 | I 179–193 and C 393–409, VM 1015–1022 and 2057–2063 | Installed requires the Steam branch and nonblank path. Collection accepts path text even for a virtual member. Saved text is labelled separately when open is unavailable. |
| C6/C7 | C 331–345,481–494, VM 2223–2225,2393–2416 | Available active history follows the native group on the right, also on the background. Existing guarded edit, lookup and shortcuts. |

The focused row supplies Menu or Shift+F10. Right-click uses the clicked row even with a Ctrl/Shift range. Neither selects membership nor starts drag. Arrow keys, Home/End, Escape and focus restoration are local to the popup. Scrolling and changing the reviewed page dismiss it. The installed background deliberately produces no empty popup. No placeholder actions. Text inputs retain editing scope.

## Authority and limitations

See [IPC](ipc-protocol.md) and [Application](application-layer.md). The renderer receives labels through its generated catalog and action identifiers through a main-process ticket. The main process binds one token to the reviewed context and checks the sender, engine connection and window generation. Opening another review supersedes the first. The token is consumed before re-resolution. A changed target, aborted or late review cannot dispatch. There is no native retry on timeout or lost reply. Clipboard text is checked by immediate readback. A different clipboard writer may race that check.

ModService.cs 113–137 builds the v1 links for a present RemoteId. V2 restricts them to positive signed 64-bit values. Paradox uses https://mods.paradoxplaza.com/mods/{id}/Any. Other sources with an ID, including Local, follow https://steamcommunity.com/sharedfiles/filedetails/?id={id}. Only that exact URL can follow steam://openurl/. Main checks canonical decimal digits without JavaScript Number conversion. Invalid IDs leave independent path actions available.

A live open requires a valid nonvirtual mod under a configured mod, custom or Workshop root. Check canonical absolute paths, strict containment, ancestor reparse points, type, supported extensions (.zip, .bin, .mod, .json), real path and object identity. Main excludes multiply linked files and Unix executable files. Unsupported associations can still fail. Validation and OS dispatch are separate, so concurrent replacement after the last check remains possible. Text copies confer no open authority. These calls perform no profile writes, history entries, descriptor work, patch operations or ownership changes. Ordinary collection history keeps its existing lock, commit boundary and uncertain-result handling.

Use the [Electron shell](https://www.electronjs.org/docs/latest/api/shell) for associated paths and registered protocols. A dispatch receipt cannot verify navigation. For Linux use the registered Steam handler, including when installed via [Flatpak desktop integration](https://docs.flatpak.org/en/latest/conventions.html). No executable-location argument, direct Flatpak command or browser substitution. Missing handlers may only become visible in the OS. Real OS associations, external navigation and system clipboard behavior need manual QA. Linux and macOS remain unqualified.

## Deferred decisions

* Recommend expanding installed path copy to all nonblank source paths only after owner approval. Preserve the existing Steam condition until then.
* C1 requires IAppStateService.Get/Save and IAppState.CollectionJumpOnPositionChange, a guarded preference command and a readback driving post-move anchoring across virtual windows. See collection VM 2071–2080. No toggle here.
* C5 in C 324–329 and VM 1627–1640 historically removes equivalent virtual occurrences with special save semantics. Recommend explicit exact occurrence through guarded membership, blocked under lock. Equivalent group removal and any exception require owner adjudication.
* #83 retains aliases and guarded descriptor work. #74 retains wider desktop integration, platform qualification and general notifications. #62 clipboard interchange and reports are separate.

## Windows x64 evidence

Release engine and Forge package, disposable profiles. Local Release Headless, Application, Services, Services.Common and Shared assemblies matched the published test copies byte for byte. One run per suite, excluding targeted reruns.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Application including architecture | 76 | 0 | 0 |
| Headless processes | 109 | 0 | 0 |
| Services | 659 | 0 | 1 |
| Storage | 28 | 0 | 0 |
| Localization | 39 | 0 | 0 |
| Vitest | 131 | 0 | 4 |
| Packaged Playwright | 23 | 0 | 11 |

The manual profiling case and optional binary fixtures were skipped. Preload key allowlists in unit and packaged isolation tests now include only the additional modAction method. The first full smoke run exposed the outdated packaged allowlist. Final package passed. Typecheck, lint, formatting and localization check passed. Seven languages, 760 typed keys, revision e4a5299517a3e7966bce427f6f6c3a43cc11c1df67f3d380d22befcc3ebd9147.

The 551-mod fixture measured 100 warm installed target lookups in 68.444 ms with 4,997,384 bytes of current-thread allocations total. These are in-process measurements excluding transport. Five right-click to visible-menu samples including Playwright took 41, 32, 29, 34 and 29 ms. Subsequent scroll took 61 ms with 80 rows rendered. The lookup count test observed six reads for three review/dispatch pairs despite duplicate invocations. Main retains at most one current ticket plus transient pending work. The engine indexes the latest installed window and uses its existing collection projection. No retained-heap or general application memory claim.

Packaged tests exercised a real engine, selected range versus third row, both keyboard gestures, Escape, scrolling, both history directions from both right-panel locations, and continued membership and drag operations. The isolated desktop test substituted clipboard and openExternal methods and checked the exact HTTPS and Steam strings. Adapter tests covered associated archive path, replacement, cancellation, invalid replies, stale binding, replay, clipboard mismatch and dispatch failures. No automated assertion that an external application opened.

Independent Irony Astra v2 Auditor verdict PASS within review scope. Isolated Windows RPC checked repeated occurrences, missing paths, root exclusion, invalid and large IDs, scan/game/inspection changes, malformed parameters and byte preservation. Desktop review was static. Main tokens prevent reuse across identical renderer request IDs. Late failure feedback and padding focus were corrected and reviewed again. If a target disappears between review and dispatch the entire intent expires, including otherwise unchanged links. Reopening offers remaining actions.

## Owner QA

1. Use Start-IronyQA.ps1 with disposable test data. Select two installed rows and right-click a third. Confirm the range remains highlighted and the URL belongs to the third row. Check Menu, Shift+F10, arrows and Escape.
2. On trusted samples check the actual folder and archive association, Workshop browser versus Steam client and a Paradox link. Check that copied URL text is HTTPS. Clipboard QA replaces existing clipboard text.
3. Compare a local installed row with its collection occurrence. A saved path may be copied without offering Open. Check an unresolved member, a locked game and an inactive inspected collection.
4. Change membership once. Use Undo from a collection row and Redo on the collection header, then reverse locations. Verify Ctrl+Z/Y and input editing. Scroll with the menu open and verify dismissal without action.

Recommend visual and native owner QA for this slice. No tracker closure or release implied.

## Owner QA follow-up

Fast installed scrolling previously removed the membership bar and checkbox column while correlation was pending. Across 180 frames on 551 rows the search and list each stayed at one vertical coordinate with 80 checkboxes present. Only matching windows permit edits. Installed scroll reads coalesce and a failed window read gets one bounded retry. The transient failure was simulated. The original owner read error was not independently reproduced. Scroll restoration runs only on a remounted list.

Thirty successive drags on seven members matched the persisted order. A Windows reader holding the store open for 35 ms independently reproduced a failed move before the correction. The actual cause on the owner's machine remains unconfirmed. Normal Windows profile replacement can wait 10, 20, 40 and 80 ms for access or sharing failures, retaining the same staged bytes under the profile lock. During each wait read handles pin the files and hashes check staging content and continuity from the first observed destination. This assumes one profile writer and cannot prevent replacement between handle close and the OS move. Unverifiable staging may remain. Migration replacement is unchanged. No edit replay. A persistent reader leaves original bytes, revision and history intact. A brief reader permits one change and one Undo. Desktop busy and unsupported outcomes have separate feedback.

Final follow-up runs on the updated pair passed Application (76), Storage (28) and packaged desktop (23 passed, 11 skipped). Typecheck, lint and formatting passed. Other suites in the table above ran before the follow-up. Independent static review passed within the single-writer assumption.
