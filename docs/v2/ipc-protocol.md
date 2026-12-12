# Irony v2 stdio IPC

Protocol version **1.0** identifies the Irony RPC contract. The JSON-RPC envelope version, engine build version and storage schema are independent.

## Launch and transport

Start one headless engine per client with inherited pipes for stdin, stdout and stderr. Drain stderr independently. The RPC peer is the process that owns the inherited streams. There is no listener or endpoint discovery.

```text
IronyModManager.Headless ipc --profile-root <absolute-v2-profile-parent>
```

`--profile-root` follows the standalone CLI and defaults to local application data. The profile is `IronyModManager-v2` beneath that parent. `--steam-root PATH` supplies an existing Steam root. For a disposable run, `--game-data GAME PATH` binds one game to an explicit profile directory and omits the workshop and custom roots for that game. The override is a launch option for the trusted process owner. RPC calls supply a game ID and use the engine's configured locations.

Stdout contains only frames. The engine captures the binary stdout stream and redirects ordinary `Console.Out` text to stderr before composition. Existing standalone CLI commands retain their output and exit-code conventions. Headless NLog uses separate persistent files and stderr. See [engine logging](engine-logging.md) for locations, startup behavior and fallback.

## Frame and envelope

- Each frame is one ASCII `Content-Length: N` line followed by `\r\n\r\n` and exactly `N` bytes of UTF-8 encoded JSON without a BOM. Line-name casing and spaces around the decimal number are accepted. Length must be positive. Extra headers are outside the contract.
- The header limit is **1,024 bytes**, including the delimiter. The request and response payload limit is **1,048,576 bytes**. Readers must handle partial headers, partial bodies and consecutive frames. Writers must serialize entire frames.
- Each payload is a single JSON-RPC 2.0 request object. Batch arrays are rejected. IDs may be strings of at most 256 UTF-16 code units, signed 64-bit JSON integer tokens, or `null`. Use unique string or integer IDs. JavaScript clients should use strings or integers in their safe range. Reuse an ID only after its response. A string and a number with the same spelling are distinct.
- Method names and DTO members are case-sensitive. Parameterized methods take named objects. Parameterless methods accept omitted `params` or `{}`. Typed request methods reject extra or duplicate parameter fields. For ordinary methods send an ID. The current notification method is `$/cancelRequest`. It reads `params.id` and ignores other fields. Notifications receive no response.
- Malformed JSON or UTF-8 inside a complete frame produces a parse error and leaves the stream open. A malformed, oversized or truncated frame produces a final error when stdout is available, then closes the session with exit code 1. An oversized result is replaced by a correlated error response.

## Interface and lifecycle

The engine process starts in a waiting state. Call `session.initialize` before engine and game queries. Initialization checks the requested protocol before acquiring the live profile. Optional onboarding inspection may already have composed and disposed a read-only host. Exact version 1.0 is supported. A rejected handshake can be retried on the same connection. A successfully initialized session owns the v2 profile lock and DI services until shutdown or disconnect.

| Method | Parameters | Result |
| --- | --- | --- |
| `session.initialize` | `{ "protocolVersion": { "major": 1, "minor": 0 } }` | `{ protocolVersion, engine, capabilities, maximumPayloadBytes }`. `capabilities` lists supported operation and notification names. |
| `engine.info` | None | `{ name, version, runtime, platform, architecture }`. Platform is `windows`, `linux`, `macos`, or `other`. |
| `games.list` | None | Array of `{ id, name }`. Use a returned `id` for discovery. |
| `mods.discover` | `{ "gameId": "stellaris" }` | `{ gameId, authoritative, locked, mods }`, where each row is `{ name, descriptorFile }`. |
| `session.shutdown` | None | `null`. The engine stops acceptance, finishes previously accepted requests, writes the acknowledgment and releases the profile. It is also valid before initialization. |
| `$/cancelRequest` | `{ "id": <request ID> }` as a notification | No response to the notification. The original request gets a cancellation error when cancellation wins. |

Version components and `maximumPayloadBytes` are integers. `authoritative` and `locked` are Booleans. Engine information, game and descriptor identifiers, display names and capability names are strings. The engine can return empty arrays.

`mods.discover` uses the same game and mod services and safety state as the CLI. `authoritative: false` is a valid result. It can contain the last known cached mods when discovery fails or the safety lock is active. Restoring a missing input does not implicitly release a game safety lock. For games that use generated descriptors, a missing descriptor directory produces a non-authoritative result and a safety lock. The mod service leaves the directory absent.

### Application locale

Optional capabilities `preferences.locale.get` and `preferences.locale.set` are advertised by Task 11 engines under protocol 1.0. Existing methods and capabilities retain their behavior. The frontend keeps English available before negotiation and keeps the original discovery features usable with older engines.

| Method | Parameters | Result |
| --- | --- | --- |
| `preferences.locale.get` | None | `{ locale, supportedLocales, catalogRevision, uiCulture }` |
| `preferences.locale.set` | `{ locale, catalogRevision }` | Same snapshot after an accepted save and culture change, or for an unchanged selection. |

The revision is the exact bundled catalog fingerprint. Set rejects unsupported input with `-32602`, rejected preference persistence with `-32014`, and a mismatched catalog revision with `-32015`. An accepted change is persisted before applying the runtime locale. Calls use the same request dispatch and cancellation path. React refreshes its mounted labels from its local catalog and the accepted locale snapshot. No per-label calls or unsolicited locale notifications are used. See [Task 11 localization](localization-infrastructure.md).

### Wire examples

The examples show the header and body on separate lines. The wire uses CRLF in the header.

```text
Content-Length: 105

{"jsonrpc":"2.0","id":1,"method":"session.initialize","params":{"protocolVersion":{"major":1,"minor":0}}}
```

```text
Content-Length: 337

{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":{"major":1,"minor":0},"engine":{"name":"IronyModManager.Headless","version":"2.0.0-alpha","runtime":".NET 10.0.0","platform":"windows","architecture":"x64"},"capabilities":["engine.info","games.list","mods.discover","session.shutdown","$/cancelRequest"],"maximumPayloadBytes":1048576}}
```

The client can then send discovery and shutdown requests.

```json
{"jsonrpc":"2.0","id":2,"method":"mods.discover","params":{"gameId":"stellaris"}}
{"jsonrpc":"2.0","id":3,"method":"session.shutdown"}
```

## Errors and concurrency

Before initialization, an invalid legacy identity appears in `onboarding.inspect` as `kind: "unavailableLegacy"`, a null token and `invalidIdentity` (for example `{"field":"GameSettings.Type","row":1}`). A migration attempt with an old token against this source returns result code `InvalidIdentity`. Inspect again before retrying. Existing profiles are checked at inspection and again during locked initialization. See [destination states](first-run-onboarding.md#destination-inspection-and-handoff).

Error responses contain `jsonrpc`, `id`, and `error` with numeric `code`, string `message`, and optional `data`. Decode by code. Engine exceptions map to a generic internal error. Local diagnostics can report the exception type on stderr. Request bodies, configuration paths and stack traces are not returned in error data.

| Code | Meaning |
| ---: | --- |
| `-32700` | Invalid JSON or UTF-8. |
| `-32600` | Invalid envelope, batch, or duplicate in-flight ID. Response ID is `null`. |
| `-32601` | Unknown request method. |
| `-32602` | Invalid method parameters, including an unknown game ID. |
| `-32603` | Internal engine error. |
| `-32001` | Malformed framing. The session closes. |
| `-32002` | A request frame or result exceeds the byte limit. An oversized incoming frame closes the session. |
| `-32003` | The request limit was reached. The request was not accepted. |
| `-32010` | Incompatible protocol. `data.supportedVersions` lists accepted versions. |
| `-32011` | Initialization required. |
| `-32012` | Session already initialized. |
| `-32013` | A game directory required for read-only discovery is unavailable. |
| `-32016` | Profile recovery required during initialization. `data` contains only `field` and one-based `row`. The host releases its lock and the session stays uninitialized. See [recovery](legacy-migration.md#recovering-an-affected-profile). |
| `-32017` | Initialization cannot open the selected destination. Only `data.state` is returned (occupied, locked, unreadable, absent or changed). Inspect again before retrying. |
| `-32800` | Request cancelled. |

At most **16 requests** may be outstanding, including the active call. The reader accepts frames and cancellation notifications while one worker executes accepted requests in FIFO order. Only that worker invokes engine services. Responses must be matched by ID because intake errors may be written ahead of worker responses. Writes hold one frame lock. The authoritative C# engine owns the state, caches and safety locks within the session.

Cancellation skips queued work and is checked around engine calls. The current mod service does not accept a cancellation token. If cancellation arrives during discovery, the engine waits for the underlying operation to finish and suppresses its result if cancellation wins. Cache or lock changes already made by the service remain in effect. Initialization and shutdown ignore client cancellation. A clean stdin EOF without a shutdown request cancels pending requests, stops replying and waits for active work before releasing the profile. EOF partway through a frame is a framing failure. Send shutdown and drain the pipes for an orderly close.

## Library choice and future work

Microsoft StreamJsonRpc offers a header-delimited handler, a System.Text.Json formatter and cancellation integration. Its documented dispatch can overlap asynchronous handlers, so Irony would still need an explicit engine execution gate and limits. For this fixed method set the engine uses a bounded stream adapter, `System.Text.Json`, and one typed dispatcher with no added package. The Node `vscode-jsonrpc` stream API is a client-side candidate to evaluate when frontend work is authorized. [JSON-RPC 2.0 specification](https://www.jsonrpc.org/specification) · [StreamJsonRpc request dispatch](https://microsoft.github.io/vs-streamjsonrpc/docs/recvrequest.html) · [StreamJsonRpc header handler](https://microsoft.github.io/vs-streamjsonrpc/api/StreamJsonRpc.HeaderDelimitedMessageHandler.html) · [VS Code JSON-RPC stream client](https://github.com/microsoft/vscode-languageserver-node/blob/main/jsonrpc/README.md)

Long-running workflows should extend the explicit contract with scoped operations that accept cancellation at safe checkpoints. Progress notifications can identify an accepted operation and report monotonic phase or sequence information. Cancellation after a durable write begins requires a result describing what was committed. There are no jobs, progress notifications, reconnect, batch handling or concurrent engine calls in version 1.0. Larger result sets will need pagination or bounded domain operations. The outgoing frame limit is checked after serializing the result and before writing.

## Validation

Windows Release x64 validation exercised the real child process over inherited pipes with disposable profiles and game directories. The full headless suite passed 47 tests, and the services suite passed 633 with one intentionally skipped. A framework-dependent package exchanged real handshake, game-list and shutdown frames and retained 104 library entries with no desktop presentation dependencies. Linux and macOS process behavior remains unverified.

Task 12 adds pre-initialization inspection and completion and an optional initialized appearance query. The [first-run contract](first-run-onboarding.md#transport) defines their ordering, types and errors. Direct initialization without prior onboarding still supports an absent destination. Once inspected, the process requires a valid inspected or successfully published store for initialization. An occupied directory cannot bootstrap a default store. The desktop decides whether to request initialization after explicit adoption.
