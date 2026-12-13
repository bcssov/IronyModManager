# Cross-version validation record

Windows x64, development worktrees based on cec3beee931abe97be5f5a34d6f8e2ebd30004a1 and desktop 487748e752da79e688cd54a12fbeacc385d7901d. [Source matrix, authority and protocol](compatibility-reconciliation.md). The owner approved schema 4 directly and specified explicit exchange under #63 for later returns.

The final Windows publish identifies as 2.0.28-alpha+cec3beee93. The version records the Git base. The uncommitted changes are identified by the review inventory and output digests. Headless DLL SHA-256 2175C5D2B42EA67E119BDE9BC448180824FA986E7190577891F16113F5326E01. Packaged app.asar SHA-256 71865FDBC7C71D011D4EA0D59999E17F2FAF4330F2ED09AD148F76C0B47AACDB.

## Pair evidence

* The v1 consumer reference is 8d0b86c1636a666da243e4a04229e2e525967e85. No maintenance branch merge. The auditor used isolated precommit Release DLLs with metadata f92030e52d, matching PE/PDB identities and source hashes for the exercised paths. The larger comparison matched 969 documents and identified a difference in an unrelated updater source. The v1 IO DLL SHA-256 was 5F68D673F864E6F615310F73C522836547CDF96C79C06CB517C731C13A3918B8. The archive writer source SHA-256 F81CD6117EC44F42C8FD03A816541BA8311F97AB4B26AF19C1CD23024D4A7D86 matched the pinned source with Windows endings. This establishes component provenance, not full published-binary equivalence.
* The auditor called actual v1 JsonStore reads and writes for fresh, migrated and enrolled profiles in five combinations each. All 15 refused and preserved bytes. Native preview and direct extraction refused the two captured v2 archives in four checks. Three additional generated archives including empty physical content passed six refusal checks. Pending and committed slot, barrier, standalone marker, empty slot and detached-marker probes blocked. Clean root, legacy array and manifestless extraction controls passed. V2 low-level extraction accepted all three v1 native outputs including exact text in full.zip. Direct test assemblies and isolated data were used.
* Separate Windows programs compiled the pinned v1 lock sources and used the current v2 IO.Common assembly. In 20 checks, two game-data roots sharing a custom root contended in both directions. Main lock contention prevented premature standard directory creation. First-use D/mod provisioning under D succeeded. Pending barriers and owners blocked the consumer. Two v1 shared admissions excluded v2 until the last release. Exclusive v2 admission excluded a v1 restart. A subsequent restart succeeded. The private physical roots and same-account gate were used without application profiles.
* The auditor ran a published child against two guarded v1 shared handles and a real endpoint without an Avalonia event loop. Observed active, awaitingConsent, busy, offline review, exclusion of restart, stale token refusal, second review, Completed, unchanged source, committed marker and slot, no pending barrier, then successful shared admission. A conflicting marker and a swapped physical directory refused. A missing patch returning after setup stayed unclaimed. Duplicate/delete refused, preserving both profile and sentinel. A disabled present patch migrated, renamed, duplicated with independent ownership and deleted its copy safely.
* A separate packaged Electron probe used the pinned endpoint source, real admission and a scripted decline then closingUnconfirmed in place of the v1 close dialog. No destination appeared before renewed confirmation. Changed source data during shutdown appeared in the resulting schema 4 profile and v1 bytes remained unchanged. The registration disappeared. The first run correctly required an appearance choice. The repeat selected Dark.
* Compiled the previous four store source files from cec3beee against the available dependency assemblies. Its actual GetData rejected all three schema 4 copies as unsupported with identical bytes. Direct SetData without a prior read and a complete old desktop were not tested.

## Independent findings

| Finding | Resolution and evidence |
|---|---|
| A copied staging or published directory with identical bytes could authorize recovery | Pin physical profile directory identity and require exactly the expected location. Real transaction callback tests and six independent pre/post and ambiguous cases. |
| A terminal busy could trap retries on the first request | Clear the correlated request and dispose registration handles before querying. Reproduced before and after with a simulated busy from the real endpoint. |
| A substituted CRUD stage could be deleted or moved into live | Record and verify the patch directory identity before publication, rollback and cleanup. Auditor passed 11 recovery controls including clones with extra files. |
| Unmarked returned patch reachable via shared cleanup and native output | Recheck every stored patch leaf on the protected roots. Auditor repeated cleanup, copy, rename, cross-game guard, owner export and external versus protected output probes. |
| Shared physical import could detach the imported tree from the saved identity | ProfileOnly service execution refuses physical installation before extraction. Six v1/v2 archives tested. #63 must implement installation with its own durable binding. |

The auditor passed the reviewed scope on the recon-validation candidate (Services DLL SHA-256 60EAFE3B946767480DF0E1009CFF91CD03454784D3337DA1EAEAE6CE96B54A0D) and separately reviewed the final path-only restriction statically. The IO regression verifies denial, zero cache calls and byte preservation. The final additional restriction rejects legacy ModPatchExporter path-only state calls in the v2 host before any cache access. This also applies when the files appear unmarked. Solver must provide explicit v2 authority before those paths can be enabled.

## Owner review follow-up

Application now depends on service contracts for collection effects. The auditor separately reviewed the layer change, cancellation, physical lease lifetime and UUID generator statically. No new blocker. The runtime audit above predates this refactor. The Application regression checks the compiled reference list. Generator tests covered 20,000 concurrent calls under a frozen clock and 10,000 sequential calls under a reversed clock. They establish local behavior only. Store and CRUD temporary file cleanup requires a successful CreateNew before deletion. An early interruption can leave an empty stage without proof. Keep the workspace selection lock through finalization in addition to the service and filesystem guards.

## Regression record

Run individual test projects with dotnet test -c Release --disable-build-servers -m:1 -p:UseSharedCompilation=false. Debug was run separately. Use the actual Git-versioned Headless project publish, not the output of a previous task. Use disposable profile, legacy, Steam, game and diagnostics locations. IRONY_GAME_DATA_PARENT overrides the default game-data parent for isolated tests. It does not sandbox explicit paths stored in a profile. Never use live profile copies with active game paths.

| Check | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Headless Release, including 29 legacy sources in one corpus test | 108 | 0 | 0 |
| Headless Debug | 108 | 0 | 0 |
| Application Release | 66 | 0 | 0 |
| Storage Release | 28 | 0 | 0 |
| Localization Release | 39 | 0 | 0 |
| IO Release | 164 | 0 | 9 |
| Services Release | 659 | 0 | 1 |
| Vitest with published engine | 93 | 0 | 4 |
| Packaged Electron Playwright | 22 | 0 | 11 |

Counts are per suite and configuration. Headless Debug, Vitest and Localization were run before the owner review follow-up. Application, Services, Storage, IO, Headless Release and packaged Electron Playwright were rerun afterwards. The packaged migration probe also passed again with the updated Windows publish. Existing opt-in engine tests and optional historical/mixed-engine desktop fixtures are not counted as passes. Run npm test -- --maxWorkers=1 and npm run test:smoke -- --workers=1 with IRONY_ENGINE_EXE. For a separate package directory set IRONY_PACKAGE_ROOT to the Forge output parent. Typecheck, lint, formatting and npm run localization:check -- ../IronyModManager passed. Seven catalogs, 728 keys, e1c70b98c2174c11940e64f99a04ad37b99579fde736164004b21997424857fd.

Earlier failed checks exposed an overly strict archive check, fake path fixtures, import leaf instability, invalid startup classifications, long historical names, replacement trees and two whole-tree smoke hashes affected by new lock files. Corrected and reran. The smoke fixtures now seed the two persistent lock files and include them in the entire tree hash. First-use provisioning was checked separately.

## Owner QA and scope limits

Use only a throwaway Windows user and fixture game paths. Start two guarded v1 sessions. Check refusal and cancellation, then close both, verify the new offline counts and one-way warning, change the source before confirmation and check refusal. Review again and migrate. Verify the source database hash, sidecar, marker and absence of pending evidence. Reopen, change locale and reopen again. Check the same receipt and ownership IDs. Disconnect a test drive before review, restore it after migration and verify no automatic claim. Do not repair by removing barriers.

Qualification remains on hold for an independently built complete pinned v1 desktop, actual SingleInstance on/off and v1 UI close/save/veto, distinct OS-account isolation, full timeout and stale-endpoint matrix, true process interruption at every durable boundary, complete third-party producer fixtures and mixed-release rollout. Historical and synthetic tests do not establish power-loss safety. No Linux/macOS runtime or case-alias qualification. No production performance claim. Additional work includes offline plan enumeration, hashing, full conversion readback and native leases during protected effects. No continuously running polling or second engine. #19 and #92 remain open. Task 29 remains on hold.

## Captured artifact digests

No user data. The v2 test writers used disposable profiles and synthetic input rows. Captures predate final guard refinements. File names below refer to the review bundle, not files to put in the repository. No post-capture sanitization. Random UUIDs, timestamps, host paths and ZIP metadata make the digests specific to each run.

* empty, enrolled and migrated are real store outputs in OwnershipProcessTests. The schema 3 input was synthesized. owner and the installed marker came from the migration process. Expect v1 refusal.
* order and full ZIPs came from ArchiveCompatibilityTests using ModCollectionExporter.ExportAsync and an isolated model. Expect v1 refusal. The v1-prefixed controls used the v1 writer above. Expect low-level v2 acceptance.
* journal, pending-owner and pending came from the real OwnershipTransaction.Execute with a synthetic plan in OwnershipRecoveryTests. V1 refuses the physical pending paths. Only v2 reads the private journal.
* The final group is the unchanged anonymized Headless.Tests/Fixtures/LegacyMigration corpus. Each was selected by schema, confirmed, migrated and reopened in isolation. Unsupported/duplicate markers, swapped directories, bad versions and altered evidence are separate synthetic tests.

~~~text
.irony-patch.json 707996D2BD983AE06C8094193C5BDD421363ECBFC1238F5AEC021FFB7892BE78
empty.json DFAC14EF56C50F414E51B5ADA6E981F1B76FE442776A7E26A2161B292F88A943
enrolled.json 3CFCFC432732C9DDA77C1B437878AA17C3962D3E581009CC76F67E93CE65189F
full.zip 0868A20636EAC6E1FE4AF2BFEA25316094BF759D09F1532EF5A2F60BE64A016C
journal.json 4088E994E8B4A8F2E4F6E9F32197385A20062742B63673C8431D09A44305B7E1
migrated.json 65F8CF2C33AEA80DD4A0B46DE401B3E2FE286476D63545760D67C44DFF0EDFF6
order.zip 928FEA23C3B430FD629AEA0038B78D20A7751BF9DF6257BFC17978A6486E4280
owner.json 1E6CB3954618016D980B88DC27DEF86746624E85E84F71D001FB8C4B2A457CCF
pending-owner.json 26EEFC33D4AEF5EF5B258A69157E52629D11E933D3671EC9D3FD7A437FE6BB8E
pending.json 8B3491138611F50A74EAE065AEE6EF3220BD23EB4D4389F40CDD8DE2CE8222BD
v1-empty.zip 7C89F53B7A204F4717044734F838F0D497B16C0C157543E01EE1E0157192B558
v1-full.zip A5A50A59388240D45B4DCCBF4C92995290FF3A48B7E9B47E20F97368F87D250D
v1-order.zip B6496FF3D868AD003005CF6944327CA00465EE4DDD27971E365AC61524DB316A
Database_1.1.json 469C3E23C10CBFCB0512CB19701D54646379DF57A3634F43A2BD2F74EA145EF5
Database_1.10.json EC6C4DD63902460F484A0F98AD676CC61AD20D8D794AE66A9D08D50A1245FD65
Database_1.11.json EC6C4DD63902460F484A0F98AD676CC61AD20D8D794AE66A9D08D50A1245FD65
Database_1.12.json B827512D59E8FCB37704AC891508D24868756B3EACDF17807F91AA958F7F5EFC
Database_1.13.json 34F8E3E64A51BA5FBF07CA1728A3008EA3BEC388C29D9D645DD3A56244944EE0
Database_1.14.json 8AE8B183ECE720EAEA19AB783DD15B50FB19A6E117EC93F52E7A8FF6CDBAF121
Database_1.15.json 2EE65A637EC929EA234902C92C4D01414A4B07C5A3313F568DC97CDA15B57AE0
Database_1.16.json 4F0BDD70B73E349A193AE36AD4EC2AEDF4BDBA24C926ECDC76F3A0370694F044
Database_1.17.json D9839D98E5844686130F01C59F53ADEDC1B7E15533A6F2ACB7A27E0C8152263B
Database_1.18.json D39FCF621AC17D6A7C7E5C538667F45C25CFE27FA54F54764697B8BBA66025E6
Database_1.19.json 9D66A309C7362996073FB927AC97D3B9468E5828D2AC0092C6EEE88B10359A64
Database_1.2.json 7D880E33502B8EFE0D585F592735507E942B84B39CD7044CE353460A440BF844
Database_1.20.json 42E9B2B28BCA8026F48834F7682BF2EC44D59360CF2DC6944DA6A26563AE00F1
Database_1.21.json 2090080BD31A6FDAC363FE94FC79EBBE6A7DE63D3FB65E4026B92A2DF1776B07
Database_1.22.json 01604054C0A57FF35FA47B1FAD2755DB06C3EF908EAE07CFC29C4F66F8DBEDF7
Database_1.23.json F55C0DA40AD3576AFF464E3D439557F31C6E3A6C22A5B670BC9630A4D5A0C1C1
Database_1.24.json B13DB043069A854EB00BB3E5A674ED679B5D5D7E2D91EEC5D6C7B450A1AEE945
Database_1.25.json 22980E8DA981300DA31D7D78A0A0A49C0498ADCD7FAF3A747CEB63F4D48BB4EA
Database_1.26.json 83C835F35521BF3505C4E7CB4886385F120071ACE40DA4FF8D69A2F50F2344F3
Database_1.27.json 82B02D35A94F2DE7DAFB16EE0B25AE1C35F4D36C2B695FB8A9CDFC852007499D
Database_1.28.json 7365F611688373DDA949B31F1E4C73C92F1050A1C43583B5E8098144FB40703D
Database_1.3.json 7D880E33502B8EFE0D585F592735507E942B84B39CD7044CE353460A440BF844
Database_1.4.json 5ADEB2532B25348F0F9EB76429FCC2E8189040D79A8D950D5E673F5876BC013B
Database_1.5.json 59F89D6C59262CA9BA2BAFE388C021382DA55E7D21B74C9FEAE2BD574CBD41E7
Database_1.6.json 0CA256EB125B67FF98D875D6196D9A58CCAC0DEED068C4D558476DDAEE794231
Database_1.7.json 8382261A165C73310FBCA139BC3FDBC9852887AB2267EC577A3BEAB81C74AA84
Database_1.8.json D305EA3110DB072DBF8ADF362F90168B37C5FB5B1C9A0AEB7C2C5E54FFE7CC72
Database_1.9.json 08BFE3E3F0BBCF951B12882C4C6DBBD23EB0275E4B5E05535F239FF4F80C3505
Database.json A09DE4BEA2CFD7864DEDEF14E1985112112E2A44DE48837DB199DD2FE9E543C6
~~~
