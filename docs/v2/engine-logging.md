# Headless engine logging

Task 15 ([#58](https://github.com/bcssov/IronyModManager-v2/issues/58)) implements the engine diagnostics portion of [SET-08](functional-parity-matrix.md#set-08). Electron owns its own diagnostics and drains engine stderr without retaining raw output. Electron main opens the log folder below without asking the engine, so that it works when the engine does not start. `engine.logs.v1` names the existing `logs/error.log` in the data folder that is set for the active game.

## Effective v1 baseline

The pinned v1 reference is [v1.28.116](https://github.com/bcssov/IronyModManager/tree/f92030e52d34e0b1e4742d9697f39892ef0db08e). The [startup mapping](startup-configuration-mapping.md) identifies the relevant source. The desktop built against NLog 6.2.2, NLog.Targets.Trace 6.0.3 and the desktop Splat NLog integration. The game handler and test helper also referenced NLog 6.2.2. Engine services, parser, IO, and storage already received the shared `ILogger`. The app and Headless registered different implementations of that contract. Test service fixtures commonly use the existing test logger or substitutes.

Ran the installed SlowCheetah 4.0.50 transform task over the pinned config files in a disposable MSBuild fixture and inspected the generated XML. The desktop build selects by MSBuild configuration name. The three v1 publish scripts pass the corresponding RID names as configurations.

| Effective v1 XML | File minimum | Console / Trace minimum | File max archive days |
| --- | --- | --- | --- |
| Base or Functional_Test | Info | Info | Disabled |
| Debug | Error | Info | Disabled |
| Release, win-x64, linux-x64, osx-x64 | Error | Error | 10 |

The Functional_Test file contains logger elements without an XDT operation and left the base XML unchanged in this probe. Release and RID transformations emit a storage-root layout with a stray closing brace. Desktop `Program.InitLogging` registers `IronyFileTarget`, then overwrites that variable with the resolved desktop storage path and reconfigures loggers, so the malformed transformed path does not control normal desktop logging. In addition to ordinary file appends, the custom target wrote `last-exception.log` for the desktop fatal-error window. The desktop reader consumed and deleted that file. Headless keeps the fatal event and exception in the normal dated log and omits the desktop re-entry process, fatal window and hand-off file.

## Headless ownership and lifecycle

[`EngineLogging`](../../src/IronyModManager.Headless/EngineLogging.cs) configures NLog before command parsing, standalone migration, pipe sessions, composition or store opening. Help and version commands retain their fast stdout-only paths. [`EngineLogger`](../../src/IronyModManager.Headless/EngineLogger.cs) replaces the stderr-only adapter and remains the Headless implementation registered for the existing shared `ILogger`. Its fatal-message accessor remains in-process. App entry and RPC session log exceptions where those boundaries handle them. Expected RPC validation errors remain protocol errors. A process-scoped handler records uncaught terminating managed exceptions when execution can still run the handler. Controlled shutdown disposes host resources before shutting down NLog. Forced termination or a native crash may prevent a final entry.

## Location, levels and rotation

The default directory is `Environment.SpecialFolder.LocalApplicationData/IronyModManager-v2-Logs`. An absolute `IRONY_ENGINE_DIAGNOSTICS_ROOT` in the trusted launch environment overrides only the parent of that directory. Use a dedicated diagnostics parent outside any legacy, game, v2 profile or migration staging directory. This is a host deployment/testing input. Neither the renderer nor JSON-RPC selects it.

A single process retains this location through onboarding, session initialization and shutdown. It is intentionally the same before and after the application store is opened. Directory creation is lazy on the first file-eligible event. The logger does not inspect profiles, acquire profile locks, publish stores, or write staging or game artifacts. A cancelled onboarding may have no log file if no error occurred. Diagnostic paths can contain local paths and stack traces. Review logs before sharing them.

| Target | Debug | Release and Release RID publishes |
| --- | --- | --- |
| `engineFile` | Error and Fatal, default retention disabled | Error and Fatal, ten-day NLog retention |
| `engineStderr` | Info and above | Error and Fatal |
| NLog internal diagnostics | Warn and above on stderr | Warn and above on stderr |

Files use local date and level, such as `2026-12-09_Error.log`. The rendered filename changes at the date boundary, so no rename-on-roll or size threshold is required. NLog applies retention on relevant file writes. There is no background deletion timer and no cleanup is promised when Headless is idle or never logs at file level. The file target opens/closes per event to support multiple processes sharing the diagnostics directory. The layout retains timestamp, message, version, OS, RID and exception with stack. Headless uses stderr in place of the desktop console target. The legacy Trace extension and Avalonia/Splat sinks were presentation-specific and are absent from Headless.

## Stdout isolation and fallback

[`Program`](../../src/IronyModManager.Headless/Program.cs) captures stdout for IPC frames and redirects the ordinary managed console writer to stderr before logging initializes. The NLog console target is explicitly set to stderr. NLog internal warnings/errors use stderr. RPC internal errors retain generic responses and a brief stderr diagnostic, while the file contains the managed exception. Standalone commands keep their documented stdout payloads and stderr failures. See [IPC transport](ipc-protocol.md#launch-and-transport).

The host loads [`nlog.config`](../../src/IronyModManager.Headless/nlog.config) from the executable directory. If the config is missing, malformed or lacks required targets/rules, or the diagnostics root is invalid, Headless reports stderr-only fallback and continues. An unavailable file directory or a later write error triggers NLog's internal stderr diagnostic, while the separate stderr target still handles eligible engine events. An actual application or profile failure retains its existing exit code or RPC error.

## Build, publish and verification

The Headless project references the existing NLog 6.2.2 version and copies `nlog.config` into build and publish outputs. The shared XML contains Release rules. Debug selects Info for stderr and disables retention at initialization. No SlowCheetah dependency or duplicated RID configs are required for Headless. Debug verification exposed the existing duplicate localization registration with different lifetimes. Headless now shares one provider instance between its two localization contracts so Debug composition can complete.

Process coverage lives in [EngineProcessTests](../../src/IronyModManager.Headless.Tests/EngineProcessTests.cs), [IpcProcessTests](../../src/IronyModManager.Headless.Tests/IpcProcessTests.cs) and [OnboardingProcessTests](../../src/IronyModManager.Headless.Tests/OnboardingProcessTests.cs). The tests exercise logging from actual CLI and RPC failures, config and location fallback, concurrent processes, strict stdout framing and profile isolation. The Windows retention fixture ages file timestamps instead of waiting for calendar time. Validate published assets with `dotnet publish src/IronyModManager.Headless -c Release -r win-x64 --self-contained false` and equivalent Linux/macOS RID builds when their packs are available. Each native platform still requires runtime qualification of process and file behavior.

### Verified on Windows

- Release Headless 67 passed, Application 25 passed, Storage 28 passed, and Services 637 passed with one existing performance-test skip. Debug Headless focused validation passed 9 tests. No failures remained.
- Framework-dependent Release publish outputs for win-x64, linux-x64 and osx-x64 contained the apphost, matching XML, NLog.dll and the NLog 6.2.2 dependency entry. Publish validation used cached .NET 10.0.15 packs because the SDK default requested uncached 10.0.16 packs. No repository version setting changed.
- The published Windows apphost produced valid standalone JSON on consecutive starts against one disposable profile and produced a dated Fatal log for a separate invalid launch with empty stdout. The packaged Electron build passed its one real-engine client test and all nine lifecycle/onboarding smoke tests using that apphost. Linux and macOS received package inspection only.
