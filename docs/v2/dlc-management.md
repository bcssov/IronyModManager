# DLC management (#114)

## Pinned behavior and interaction

The [v1 Actions control](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager/ViewModels/Controls/ActionsControlViewModel.cs) opens a persistent popup and reacts to game and executable changes. The [DLC manager](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager/ViewModels/Controls/DLCManagerControlViewModel.cs#L149-L202) sorts visible items by name. A checkbox edits the draft. Close writes it. Toggle DLC disables all visible entries if all are enabled, otherwise enables all visible entries, writes immediately and stays open. There is no DLC load-order editor.

V2 exposes DLC beside Refresh on the game panel. Opening and refreshing read current files. Arrow keys move between checkboxes, Space edits, Escape discards a draft. Refresh is available with a clean draft. The dialog reports failures and supports cooperative cancellation before publication. Successful routine feedback uses the existing status area. No collection selection is required.

The owner-approved v2 search matches a trimmed, case-insensitive substring of the DLC name. The direction selector reverses the displayed alphabetical order. Both controls reset on reopen and run locally. Draft edits stay bound to the reviewed catalog indices. With a search active, Toggle DLC shows the number of matches and changes only those entries. It saves the complete draft, including earlier manual edits outside the results. Zero matches disables Toggle DLC.

## Game compatibility

The [root resolver](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.Services/Resolver/GameRootPathResolver.cs#L46-L73) walks up from the configured executable until the listed container has a dlc directory. The [reader](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.IO/Readers/DLCFileReader.cs#L62-L72) and [built-in reader](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.IO/Readers/BuiltInDLCFileReader.cs) recursively inspect dlc and builtin_dlc separately. In each tree JSON wins over *.dlc when present. The [parser](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.Parser/DLC/DLCParser.cs#L46-L100) supplies the display name and identity. The [service](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.Services/DLCService.cs#L98-L209) matches disabled entries ignoring case. Others default to enabled.

| Game | Container | Display | User data file and disabled identity |
| --- | --- | --- | --- |
| Stellaris | root | name | dlc_load.json · disabled_dlcs relative slash path |
| Star Trek Infinite | root | name | dlc_load.json · disabled_dlcs relative slash path |
| Europa Universalis IV | root | name | dlc_load.json · disabled_dlcs relative slash path |
| Hearts of Iron IV | root | name | dlc_load.json · disabled_dlcs relative slash path |
| Crusader Kings III | game | name | dlc_load.json · disabled_dlcs relative slash path |
| Imperator Rome | game | name | dlc_load.json · disabled_dlcs relative slash path |
| Victoria 3 | game | displayName.en | content_load.json · disabledDLC by paradoxAppId from id.paradox |
| Europa Universalis V | game | visible name | playsets.json · IronyModManager DLC by name as paradoxAppId, isEnabled false |

## Publication and compatibility corrections

The [v1 JSON exporter](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.IO/Mods/Exporter/JsonExporter.cs#L65-L108) supplies the game-specific shape. A fresh Victoria 3 document has empty enabledUGC and enabledMods. A fresh EU5 document has file_version 1.0.0 and an inactive IronyModManager playset. In v1, disabling A then disabling only B then sending an empty list leaves both disabled on EU5. The [playset update](https://github.com/bcssov/IronyModManager/blob/8d0b86c1636a666da243e4a04229e2e525967e85/src/IronyModManager.IO/Mods/Exporter/JsonExporter.cs#L431-L485) also resets unrelated playset flags. V2 explicitly re-enables requested entries and retains existing flags, other playsets, hidden and unknown DLC, mod lists and unrelated JSON properties. Formatting can change.

The negotiated game.dlc.v1 operation accepts a scoped read or an ordered boolean vector for a reviewed generation. [Application](../../src/IronyModManager.Application/GameDlc.cs) checks admission and binds one ticket to workspace, scan and evidence. [Services](../../src/IronyModManager.Services/GameDlc.cs) holds D/R leases during the operation, never during user editing. It rejects stale evidence, hidden/visible ID overlap, conflicting states for one ID, pending work and a busy launcher before writing. Unchanged vectors skip publication.

[IO](../../src/IronyModManager.IO/DLC/LauncherDlc.cs) bounds traversal to 100,000 entries, 2,048 input files, 4 MiB each and 32 MiB total. Visible names have a combined 60,000 character limit. Launcher input is bounded to 64 MiB. Unsafe entries and ambiguous field casing fail closed. IO stages the production serializer output privately, merges the intended changes, rechecks source and destination and replaces one file. Readback verifies the result. A failure after entering publication can be unconfirmed. Reopen to read actual state before retrying. These guards do not serialize external writers that ignore the leases.

DLC edits do not rewrite the profile, history, descriptors or launcher SQLite. Apply and Launch continue to use their existing paths, including first and repeated Apply matching, duplicate JSON occurrences and the descriptor-loss confirmation. No background DLC writes are scheduled.
