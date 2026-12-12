# Task 23 · Modernized main application shell

## Scope and baseline

Read-only presentation under #9 using the accepted Task 22 contract. Both checkouts started clean with zero upstream divergence and matching direct remote heads. Engine v2 at 78251e63455070951d472199f29964fcf39597db. Frontend develop at 37d764e11bfec8eade72733315ae16edbb7fd430. Baseline 624 keys, seven languages, revision ec6bc8075ae60b72c674747eb2698f0596779d0049db0b3ff62751fd63375965.

## Interaction evidence and design

Reviewed v1 f92030e52d34e0b1e4742d9697f39892ef0db08e under src/IronyModManager. Views/MainControlView.xaml groups options, appearance, game, language and secondary actions around the mod holder. Views/Controls/ModHolderControlView.xaml and the corresponding ViewModel keep installed and collection rows adjacent with apply, launch, resume and analysis tied to that workspace. InstalledModsControlView and CollectionModsControlView and their ViewModels connect filtering, ordering, membership, selection and contextual actions. GameControlViewModel drives an actual selection change. ActionsControlView and its ViewModel group support, logs, DLC and shortcuts. The relative importance of inspection, comparing membership and manipulating order is inferred from these workflows, without usage telemetry.

The Task 22 packaged baseline stacked technical information, configuration and rows down a centered page. A compact application bar, game context rail, results area and status line now keep inspection and results adjacent. The existing Midnight Enamel icon stays distinct from the wordmark. No extra navigation page, permanent empty collection pane or disabled backlog commands. The list has no domain selection. The active value remains separate from the transient target. A prior cache hit, including zero, is distinguished from a fresh zero and an unknown count. Refresh reads metadata. Discover mods requests a scan. Locale recovery and controlled restart remain in the existing components.

See the frontend docs/architecture.md section “Main application shell” for integration boundaries. #59 owns durable transitions, #60 owns full installed projection, stable IDs, filtering and revision-bound paging. #61 can share the work area with an ordered collection pane. #10 should supply effective root typography and scale. #67 owns shortcuts and scope. #73 and #74 own additional preferences and native actions. #45 gains focused fixture coverage. Complete #9 workflow parity is pending. Durable workspace mutations remain on hold.

## Windows x64 validation

Git-versioned Release Headless 2.0.22-alpha+78251e6345 and packaged frontend 0.1.15-alpha. Used an isolated frontend checkout with working files overlaid, temporary Steam, legacy, game, desktop, diagnostics and profile roots. New production engine changes are confined to localization. The generator and localization:sync added five keys in seven languages. localization:check confirmed 629 keys at 87cad9517ead91d5c7c88eac84cd296bc394012b20bc68afd7ab948e123b8519. No application, storage, service, Headless logic or RPC changes required a repeat of the full .NET suites.

| Final suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| Localization Release | 39 | 0 | 0 |
| Vitest including qualified host and preference integration | 77 | 0 | 0 |
| Published engine integration | 3 | 0 | 0 |
| Packaged Electron Playwright | 26 | 0 | 0 |
| Total | 145 | 0 | 0 |

Typecheck, ESLint, Prettier, version reporting, packaging and localization checks passed. Counts exclude exploratory runs. The simulated shutdown failure prints its expected diagnostic. Mixed fixtures included an older implementation without qualification, a below-floor build, a mismatched catalog and a qualified foundation implementation without workspace.inspect. The latter completed onboarding and discovery using the fallback. Other tests cover onboarding, stored active game, unchanged profile bytes during inspection, source loss, cache hit and miss, cancellation, connection replacement, bounded locale recovery, restart and network policy.

## Packaged visual review

Run test/shell.smoke.ts as described in the frontend architecture notes. Review PNGs are disposable under the frontend out/task23-review directory. before.png captures the earlier full page. All other captures are actual packaged content. System appearance was selected and Playwright switched renderer color media for repeatable comparison. A fixture produced 550 real descriptor files with synthetic labels and the published engine returned 50 preview rows. The test removes the source before switching locale so a new scan cannot silently produce the old authoritative result. Explicit discovery then shows the lock, missing source and cached rows.

| Content pixels at device pixel ratio 1 | Fully visible single-line rows | Local evidence |
| --- | ---: | --- |
| 2560 × 1440 | 41 | dark-1440.png |
| 2560 × 1377 maximized | 39 | maximized.png |
| 1920 × 1080 | 29 | light-1080.png |
| 1280 × 720 | 17 | dark-720.png, cached-missing.png, de.png, fr.png, hr.png, ru.png, zh.png, en.png |
| 1280 × 720 with 125% root text | 12 | scaled.png |
| 800 × 520 | 9 | narrow.png |
| 800 × 520 with 125% root text | 4 | narrow-scaled.png |
| 1280 × 720 empty | 0 | empty.png |

Initial narrow layout pushed all rows below configuration. Revised breakpoints retain the two panes at 800 × 520. No document overflow at measured sizes. Scrollable regions are independent. Native Tab navigation, visible focus, Enter, accessible names and disabled scan availability were checked. Sample text contrast calculated from theme tokens was 14.26:1 and 12.98:1 for light and dark main text, with at least 6.84:1 for sampled status text on panel surfaces. No formal accessibility certification, OS DPI matrix, Linux/macOS qualification or performance benchmark of a full 550-row UI. Real mod names can wrap and reduce density. Owner visual QA remains pending.
