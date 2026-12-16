# Collection Merge and Compress

## Modes and naming

|Game|Basic|Compress|Registration|
|---|---|---|---|
|Stellaris, Star Trek Infinite, Europa Universalis IV, Hearts of Iron IV, Imperator Rome|Yes|Yes|mod/*.mod|
|Crusader Kings III|Yes|No|mod/*.mod|
|Europa Universalis V, Victoria 3|Yes|No|irony-mod/*.json|

The Collections menu opens Merge with Basic selected. The engine reviews the entire active, inspected collection at its current working revision and authoritative scan. A search or selection does not narrow the job. The preview identifies the destination, previous output, proposed registrations and unavailable historical members. Detail lists show up to 32 entries each. Virtual members contribute no files. A plan with no usable sources, unsafe bindings, conflicting output identities or invalid installed members cannot proceed.

The naming reference is v1 8d0b86c1, ModifyCollectionControlViewModel and ModMergeService. The app-wide templates already migrate with Preferences. The effective collection template is MergeCollectionModNameTemplate. The per-mod template is MergedCollectionNameTemplate. Preserve this mapping when wiring Options. Both default to unset. A template containing both {Name} and {Merged} controls placement, so "{Name} {Merged}" gives a suffix. Otherwise use the localized prefix followed by the name, e.g. "(Merged) Mods" and "(Merged Mods) Star 0". The mod prefix expands the source collection name first. No serial suffix is allocated. A merge of a generated collection uses its current name as input. Review and confirm the exact replacement each time. Changing the templates invalidates an outstanding plan.

## Contents

* Re-read registered inputs for generation metadata, including on warm starts. Aliases do not determine dependencies or output names.
* Basic walks the collection in load order, visiting the first ordinal canonical name match for each dependency before its dependent. A visited set bounds cycles. File eligibility uses the game's case-insensitive folder prefixes. The last matching replace_path prefix suppresses earlier contributions, then later writers win equal paths. Path keys ignore case on Windows. The enabled, verified source patch contributes last. Basic creates one local directory with an internal descriptor and a separate registration. It uses the highest installed VersionData, combines user directories, replacement prefixes and relationships, and takes the first value per additional key. The result enables patch support without copying a separate patch.
* Compress follows collection order without dependency sorting. It emits UTF-8 ZIPs with a pathless descriptor.mod, remaps dependency names and writes read-only external registrations. Repeated occurrences of the same registration can reuse one archive while retaining their slots. Distinct registrations colliding on one archive name stop the job. A verified patch is copied separately under the destination's ownership, including when disabled. Patch references are rebound and the enabled flag follows the source.
* Existing format writers produce the external and inner descriptor variants. JSON uses .metadata/metadata.json inside the result. Folder, ZIP and legacy BIN inputs keep their original contents. Missing or corrupt data discovered while reading stops generation. No opportunistic descriptor installation or editing of the source is involved.

## Authority and recovery

Application binds a files proposal to workspace, inspection, catalog and revision. Services holds the collection operation lock and obtains physical guards in data-root then mod-root order, including custom roots and the registration directory. Review releases guards before user confirmation. Apply rechecks the context, safety state, templates, source patch, destination and ownership. The reviewed SHA-256 evidence covers inputs, relative names, ordering and content. Generation must reproduce it. A final streaming pass checks it again before installation.

A profile-side merged-<ownership id>.json records the collection, game, owner, physical roots, exact leaf, directory identity, content proof and exact descriptor registrations. A matching name alone grants no replacement or purge rights. Unproven legacy folders, changed files, unrelated sibling prefixes and overlapping sources cannot be silently adopted. Normal collection deletion leaves generated mod artifacts in place. The separate Delete Merged Mod choice for an active proven result reviews and removes only its owned output, registrations and applicable owned patch. Shared membership Undo cannot reverse physical operations.

Generation uses private staged directories with verified identities. Read back the output files, ZIP entries and registrations before publication. The existing collection-work journal protects payload, descriptor, patch and backup moves. The atomic profile commit receipt identifies the journal that won. Recovery restores previous artifacts before that commit or completes publication and retires verified backups after it. Conflicting evidence requires recovery instead of speculative cleanup. On success the result is active, the source remains stored, and workspace discovery reconciles the installed state. Every generated member must resolve to a valid installed descriptor and its expected physical path before success is reported. Purge removes the result. Profile publication and physical moves do not form one filesystem transaction.

The blocking dialog reports phases with indeterminate progress. Escape and Cancel request cooperative cancellation during planning, streaming and validation. Once installation begins the engine finishes or recovers the transaction. Terminal outcomes and reconciliation take precedence over a late cancel. Routine completion uses the existing bottom status bar.

## Resource and compatibility notes

MergePayload streams a single input at a time with a 128 KiB buffer. Archive preflight and legacy entry reading share one guarded file. Output verification opens the staged ZIP after closing its writer. There is no queue retaining one open stream per file. The historical macOS UseFileStreams option (default false) was a workaround for such a queue. Its v1 fallback copied streams to memory. This path keeps bounded handles in either configuration without buffering full payloads or changing the normal reader's OnDemandFileStream settings. Do not expose it as a new merge setting. Name indexes and per-entry digests still grow with file count. Limits include 500,000 entries per input archive, 2 million file entries, 96 million path characters, 16 GiB per eligible file and 512 GiB of logical input. Free-space checks are estimates.

Isolated Windows tests compared file contents, dependency precedence, patch wins, legacy archive paths, inner and outer descriptors, repeated occurrences and recovery. ZIP timestamps and binary container identity are outside this comparison. Process interruption tests do not establish power-loss durability. Cooperating root leases cannot freeze unrelated external writers. Linux, macOS and integrated real installations still require qualification.
