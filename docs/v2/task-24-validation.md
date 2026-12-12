# Task 24 · Read-only installed mod browsing

## Review scope

Both Task 23 checkouts began clean at matching upstream and direct remote heads, zero divergence. Engine v2 at 14d7c0405fec934b0220934238057a85c3c3ffbf and Electron develop at 6cb15dc711eaea116fdf2f5b13664586ae51d684. Seven matching catalogs began with 629 typed keys at 87cad9517ead91d5c7c88eac84cd296bc394012b20bc68afd7ab948e123b8519. Seventeen additions for browsing, status and source labels bring them to 646 at c2818e857fb84421dbfba237ba79037728db68a98a4759344256282dccfab0a4.

The installed side of #9 and #60 now uses [Application](application-layer.md#installed-mod-projection) and [RPC](ipc-protocol.md#optional-installed-pages) over the existing discovery result. The temporary configuration rail has no role in list layout or query execution. WS-03 and WS-06 cover this slice. #60 stays open for contextual actions, descriptor changes and alias management. #59 owns durable game configuration, #61 membership and ordering, #62 clipboard and hash reports, #67 configurable shortcuts and #74 native actions. Keep the durable workspace mutation hold. No profile schema, dependency, transport limit, branding asset or protocol version change.

## Pinned comparison for #45

Source review at f92030e52d34e0b1e4742d9697f39892ef0db08e plus focused fixtures. No live v1 profile or game was used.

- InstalledModsControlView.xaml 79–130 and Mod.cs 80 and 252 show the alias, original name, source, version and achievement presentation. ModParser.cs 121 prefers supported_version. Empty or unparsable version data uses the model's default Version for ordering. The UI leaves an unknown label visible.
- InstalledModsControlViewModel.cs 624–635, 725–771 and 1153–1227 and InstalledModsPresentationCoordinator.cs 63–65 establish the name default, original-name comparison and alternate keys. ModHolderControlViewModel.cs 643 and 736–793 connect the legacy lists to export, selection and safety. No membership exists in this projection, so membership order is absent and a membership predicate gets an explicit outcome.
- ModBaseService.cs 682–757 and 785–796 establish descriptor and alias matching and Paradox, Steam and local classification. Installation location and source classification are separate. Existing generated descriptor handling stays in discovery. Duplicate display names or remote IDs cannot stand in for the descriptor.
- ModService.cs 326–385 and the localized parser supply search. The shared predicate is exercised against the legacy entry point for alias behavior. Real RPC covers padded mixed case, a phrase, alternatives, no match and membership rejection. InstalledModsControlViewModel.cs 865–891 evaluated file compatibility using active context. Read-only inspection instead supplies the inspected game explicitly and reuses checksum rules without retaining file lists or updating the cached model.
- Application fixtures traverse 551 equal names in seven windows, compare parsed versions, exercise three sources, alias, missing metadata, descriptor case, collisions, cached results, custom discovery, invalid windows, cancellation and generation retirement. A full window with long Unicode fields and distinct suffixes retains 80 IDs under 600,000 serialized bytes. Initial characterization caught case-sensitive tie ordering. The final comparison places ordinal-ignore-case first. Parser verification runs in a composed host because the isolated profile fixture lacks the runtime locale.
- Real process tests cover 70 descriptors, access beyond the 50-name preview, unchanged profile bytes, source loss, locks and missing directories. Published client tests retain identity through restart and reject the retired workspace. A held real reply exercises deadline, cancellation, supersession, correlation cleanup, disconnect, replacement and retry. The bridge checks invalid input, mismatched authority and incomplete windows.

## Validation on Windows x64

Git-versioned Release Headless 2.0.23-alpha+14d7c0405f and packaged frontend 0.1.16-alpha. Used disposable profile, legacy, Steam, game, diagnostics and desktop data, plus a temporary frontend checkout with the working changes overlaid. The preview control uses Task 23 binaries with the new catalogs. The foundation and older controls use earlier RPC and onboarding sources in isolated builds. Other controls use a below-floor build and a mismatched catalog. These qualify specific compatibility branches only.

Built the full x64 solution in Debug and Release with single-worker dotnet build, disabled build servers and shared compilation off. Both builds reported zero warnings and zero errors. Ran dotnet test per project with --no-build --no-restore --disable-build-servers. Published Headless from the engine checkout. Ran npm test, npm run test:engine, npm run build and npm run test:smoke with the paired executable fixtures described in the frontend README. Typecheck, ESLint, Prettier and localization drift checks passed after correcting the initial DOM focus type. The simulated shutdown failure test emits its expected diagnostic.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Headless Release | 98 | 0 | 0 |
| Headless Debug | 98 | 0 | 0 |
| Application Release | 35 | 0 | 0 |
| Application Debug | 35 | 0 | 0 |
| Services Release | 637 | 0 | 1 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| Frontend Vitest | 81 | 0 | 0 |
| Published client integration repeat | 4 | 0 | 0 |
| Packaged Electron Playwright | 27 | 0 | 0 |
| Total | 1082 | 0 | 1 |

Counts include repeat executions across configurations and the explicit published-engine rerun, excluding exploratory passes and the timing repeat. The existing Services Stellaris performance probe stayed skipped. Coverage follows the Application, shared filter, process, profile, localization and desktop boundaries. Parser and storage formats are unchanged.

## Packaged visual and data checks

The shell smoke test creates 550 disposable descriptors. It visits seven windows with 550 unique labels, reaches Vega — Wormhole Travel by navigation and then by rapid search, selects its details, clears search, reverses order and tests keyboard navigation across a page boundary. It compares the profile store bytes and a digest over game fixture paths and contents before and after the populated scan and interactions, before intentional language saves or moving the source offline. An offline rescan displays cached results with a lock. Empty authoritative discovery, restricted discovery and the older preview remain distinct.

Review PNGs stay outside Git under frontend out/task24-review. Run the shell smoke test with IRONY_SHELL_REVIEW set to an absolute directory to recapture. Fully visible rows at device scale 1 measured 40 at 2560 × 1440, 27 at 1920 × 1080, 15 at 1280 × 720 and 6 at 800 × 520. At 125% root text size the latter two fit 11 and 1 respectively. The narrow scaled combination needs scrolling. No horizontal document overflow in the measured states. #10 still owns full scaling qualification.

## Cost and limits

One Release observation of Repeated_pages_reuse_a_single_ordering_for_ten_thousand_rows measured 7.97 ms and 1,403,896 thread-allocated bytes for the initial window, 19,628 serialized bytes on that page and 14.06 ms for the other 124 windows together. One discovery. Synthetic reverse-ordered names and precomputed achievement status isolate projection costs. Allocation is not retained memory. Changed filters can allocate temporary matching references and a new sorted index. The engine retains one ordering, the service result and scan-bounded auxiliary state. The desktop holds the bounded observation and one current page. No full discovery per keystroke. File enumeration, archives, real mod parsing, process RSS, Linux, macOS and Conflict Solver performance were not benchmarked. Large achievement searches can still exceed the client budget. A timeout retires the client request while synchronous work may finish on the FIFO worker.
