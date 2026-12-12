# Task 11 localization infrastructure and preference migration

## Baseline and existing behavior

The implementation starts from engine `4566db4404e117798b637da61560697cdd0c945c` on `v2` and frontend `9ae623e43577a810d42cc97316bcebd00df0152e` on `develop`. The v1 reference remains `v1.28.116` at `f92030e52d34e0b1e4742d9697f39892ef0db08e`. Task 9's [source mapping](presentation-layer-mapping.md#application-localization-and-attributed-events) explains the retained legacy event paths.

The catalog has seven nested JSON files, `de`, `en`, `es`, `fr`, `hr`, `ru` and `zh`. English defines C# class/leaf keys. `ILocalizationManager` resolves through registered providers and cached JSON, including two-letter ISO fallback and null when no translation exists. Fixed attributes use generated keys, while dynamic attributes combine prefixes with model identifiers. The legacy selector raises a ReactiveUI locale event, Castle traverses attributed properties and nested refresh handlers, and the XAML indexer has its own refresh subscription. Legacy code continues to use that path. The search parser registration uses localized vocabulary independently of the React layer. [Catalog](../../src/IronyModManager/Localization/) · [Manager](../../src/IronyModManager.Localization/LocalizationManager.cs) · [Interceptor](../../src/IronyModManager.Localization/LocalizationInterceptor.cs) · [Search vocabulary](../../src/IronyModManager.Services/Registrations/ModSearchParserRegistration.cs)

The inspected tests cover fixed and dynamic attribute handlers, locale-aware lookup/ISO fallback/missing keys, real Castle DI and property notifications, nested model and collection refresh, language selection and preference persistence, the localization XAML converter, and search registry registration. They distinguish retained lookup and persistence semantics from the retired frontend framework's binding behavior. Task 11 adds 31 development shell keys with manual translations in every locale. Existing translations and placeholders are preserved. [Localization tests](../../src/IronyModManager.Localization.Tests/) · [Language service tests](../../src/IronyModManager.Services.Tests/LanguageServiceTests.cs) · [Search registry tests](../../src/IronyModManager.Parser.Tests/LocalizationRegistryTests.cs)

## Catalog ownership and generation

The engine JSON directory is the only translation source. Changes begin with `en.json` and include manual translations in the other locales. Keep placeholder names and translator-protected path/metadata values. The existing generator and legacy script entry points are preserved. Explicit engine-root commands are:

```powershell
dotnet build Tools/LocalizationResourceGenerator/src/LocalizationResourceGenerator/LocalizationResourceGenerator.csproj -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
dotnet Tools/LocalizationResourceGenerator/src/LocalizationResourceGenerator/bin/Release/net10.0/LocalizationResourceGenerator.dll --generate src/IronyModManager/Localization/en.json src/IronyModManager.Shared/LocalizationResources.cs
dotnet Tools/LocalizationResourceGenerator/src/LocalizationResourceGenerator/bin/Release/net10.0/LocalizationResourceGenerator.dll --check src/IronyModManager/Localization/en.json src/IronyModManager.Shared/LocalizationResources.cs
```

The frontend sync command projects that same checkout to typed nested TypeScript keys, resources and a revision. It compares all generated C# leaf keys with the English structure and validates matching placeholder sets for nonblank translations. Every new desktop key needs a translation in each locale. Generated artifacts are checked in so normal builds, CI and packaged startup work independently and offline. Git newline conversion is accounted for. The SHA-256 revision is the ordered sequence of `locale + LF + catalog contents + LF`, with a leading BOM stripped and line endings normalized to LF. This fingerprint identifies the actual catalog content even during development. Accepted localization operations require a matching bundle; old engines remain usable for the original workflows. A network artifact feed or engine runtime catalog transfer would add infrastructure for roughly a quarter megabyte of source catalog data and remains unnecessary for this slice.

From the frontend root:

```powershell
npm run localization:sync -- ../IronyModManager
npm run localization:check
npm run localization:check -- ../IronyModManager
```

Use `t(keys.Desktop.Engine)` for fixed keys. Use the constrained `dynamic(family, id)` helper for natural dynamic families such as games, game-language IDs or editor resources. Unknown dynamic entries return undefined. Fixed keys fall back to bundled English for missing/blank locale values. Named and indexed placeholders support ordering and repetition, doubled literal braces, and locale-sensitive plain numeric values. Missing substitutions raise an explicit error. The TypeScript formatter implements the subset exercised by the current catalogs. Full SmartFormat extensions and arbitrary C# numeric format specifiers are outside that contract. Keep those in their owning engine formatting paths or qualify a new supported syntax before adding it.

## Runtime authority and failure behavior

`ApplicationPreferences` delegates durability to `IPreferencesService` and exposes a locale snapshot with supported IDs and catalog revision. Headless restores the saved locale before normal post-startup registration. It uses English for absent or unsupported values without rewriting the store. A valid runtime request resolves a supported catalog ID, saves the preference, then applies the accepted locale. A failed/rejected save leaves the effective runtime culture unchanged. On a failed v2 profile write, [storage restores the prior value](profile-persistence.md) before the exception reaches the workflow. An unrelated save cannot publish the rejected draft. An identical retry attempts persistence again and only then updates the effective culture. This guarantee applies to one setter. Cancellation and missing replies still require command-level reconciliation. Unchanged selection avoids a write when the persisted and effective values agree.

Headless reapplies the effective culture on every serialized RPC execution context. It sets `CurrentLocale` and the current thread's culture and UI culture using the `CultureInfo` overload. Async work flowing from a request inherits its execution context. Process default thread culture stays unchanged. The math-expression culture configured during headless startup is preserved. Game language identifiers, persisted Solver language filters and script encoding rules retain their existing owners. Legacy desktop selection and its order of culture application are untouched. [Application preference operations](../../src/IronyModManager.Application/ApplicationPreferences.cs) · [CurrentLocale](../../src/IronyModManager.Localization/CurrentLocale.cs) · [Host initialization](../../src/IronyModManager.Headless/EngineHost.cs)

The RPC capabilities `preferences.locale.get` and `preferences.locale.set` are described in [the IPC protocol](ipc-protocol.md#application-locale). Electron main owns those named calls and only exposes the corresponding preload APIs. React uses one context for effective locale, keeps bootstrap English offline and confirms each session snapshot before allowing a change. It retains the last confirmed language while disconnected. Preference acknowledgements do not republish a lifecycle revision or recreate mounted discovery state. The development UI keeps the engine's returned game rows and raw developer diagnostics as session data. Existing methods, protocol version and safety behavior are unchanged.

The [desktop deadline policy](ipc-protocol.md#bounded-desktop-requests-81) requires a qualified connection and matching catalog. The selector keeps the last confirmed language during failed reads, offers a new check and reflects the actual locale after reconciliation. Unresolved writes block further changes and offer controlled restart. Declining keeps the check available. See [Task 21](task-21-validation.md).

## Legacy migration and appearance

The [migration contract](legacy-migration.md#field-dispositions) now preserves supported application culture and the user's light/dark intent. The actual v1 IDs are `Light`, `FluentLight`, `MaterialLight` and `Dark`, `FluentDark`, `MaterialDark`. Alternating case or surrounding whitespace is normalized. Preview includes `mappedPreferences` with the normalized locale/appearance and `mapped`, `missing` or `unsupported` status for each. Supported region-qualified legacy cultures map to their available two-letter locale. The historical corpus has `en` or missing locale, and examples of `Dark` and an unknown legacy theme. Focused fixtures supplement it with all supported theme IDs, well-formed region IDs and unsupported inputs.

V2 stores an additive nullable `Appearance` field with `light`, `dark` or `system` as the three recognized values. Missing/unknown leaves it unset. No System default has been adopted. Mapping writes neither legacy theme IDs nor another store schema. Execution uses the exact mapping on its internally revalidated preview, and staged reopen validates the preference with the rest of the profile. Previously migrated v2 profiles with no Appearance field open unchanged; completed migrations are never retried just for this new field. Source and game-side files remain untouched. This supersedes Task 4/9's earlier exclusion of **all appearance intent**. Legacy appearance implementations and their raw IDs remain excluded. [Preference mapper](../../src/IronyModManager.Headless/Migration/ProfilePreferenceMapper.cs) · [Staging validation](../../src/IronyModManager.Headless/Migration/StagedProfileStore.cs)

## Task 12 boundary

Use the preview's mapped values to preselect personalization and collect user overrides in Electron. Reconfirm source identity through the existing recoverable operation and apply overrides to the successfully published v2 profile through preference operations, or design an explicit handoff if overrides must become part of the staged atomic publish. Re-read authoritative preferences and surface rejected writes. A failed migration leaves original data untouched and cannot be treated as completed because the user chose appearance options. C# only stores validated appearance selection. Electron will apply it using native theme support. No onboarding completion marker, appearance RPC/UI, default System choice, or native theme application is introduced here.

## Validation record

Windows x64, using temporary game and profile fixtures. The Release x64 solution built with zero warnings and errors. The test runner found no owned leftover processes.

```powershell
dotnet build IronyModManager.sln -c Release -p:Platform=x64 -m:1 --disable-build-servers -p:UseSharedCompilation=false -p:UsedAvaloniaProducts=
foreach ($project in @('Localization','Services','Storage')) {
    dotnet test "src/IronyModManager.$project.Tests/IronyModManager.$project.Tests.csproj" -c Release -m:1 --disable-build-servers -p:UseSharedCompilation=false
}
foreach ($project in @('Application','Headless')) {
    dotnet test "src/IronyModManager.$project.Tests/IronyModManager.$project.Tests.csproj" -c Release -m:1 --no-restore --no-build
}
```

| Suite | Passed | Skipped | Failed |
| --- | ---: | ---: | ---: |
| Localization | 39 | 0 | 0 |
| Application | 25 | 0 | 0 |
| Services | 637 | 1 | 0 |
| Storage | 28 | 0 | 0 |
| Headless, including legacy preview and migration | 56 | 0 | 0 |
| Frontend unit tests | 16 | 0 | 0 |
| Packaged Electron smoke tests | 6 | 0 | 0 |

From the frontend root:

```powershell
npm run localization:check -- ../IronyModManager
npm run localization:check
npm run typecheck
npm run lint
npm run format:check
npm run test
npm run build
npm run package
$env:IRONY_ENGINE_EXE = (Resolve-Path ../IronyModManager/src/IronyModManager.Headless/bin/Release/net10.0/IronyModManager.Headless.exe).Path
npm run test:smoke -- --output <temporary-test-results-directory>
```

The packaged test negotiates localization, changes English to German while a real installed-mod result remains visible, and reopens the same disposable profile to verify restoration. Existing discovery and safety checks passed. The ASAR contains the synchronized fingerprint in main and sampled strings from all seven catalogs in the renderer bundle. The Application and Headless dependency manifests have no desktop presentation dependencies. Application also has no Headless or JSON-RPC runtime dependency.

Disposable generation checks reproduced the C# and TypeScript key artifacts byte for byte. Drift, placeholder mismatch and C#/TypeScript key mismatch were rejected. A structural comparison against the baseline confirmed that each locale gained the 31 desktop keys and all old resources were preserved. Both worktrees passed `git diff --check`. Runtime validation covered Windows and controlled fixture data. Other platforms and real installed games remain unqualified for this milestone.

Task 12 closed the staged override decision described above and added [wizard localization and appearance handling](first-run-onboarding.md#personalization). The legacy mapping and catalog validation rules remain in force.
