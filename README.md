# Cross-platform LLRP client

An early implementation of a vendor-neutral UHF RFID reader service. The core targets .NET 9 and runs on Windows, macOS, and Linux.

## Current milestone

- LLRP 10-byte message-header encoding and decoding
- TCP transport with correct framing across partial network reads
- Concurrent request/response matching by LLRP message ID
- Bounded channel for unsolicited reports and notifications
- Minimal HTTP API for connecting and disconnecting readers
- LLRP 1.1 version negotiation with standards-compliant 1.0.1 fallback
- Reader capability discovery, including identity, firmware, antennas, and GPIO counts
- Generic TLV parameter framing with unknown-parameter preservation
- Standards-based ROSpec add/enable/start and stop/disable/delete lifecycle
- Per-antenna transmit power, Gen2 RF mode, session, population, and reader-side EPC-prefix filtering
- Continuous or duration-triggered inventory with automatic ROSpec cleanup
- Read-only, exact-EPC TID access with bounded AccessSpec cleanup
- GPI-triggered inventory: start on an input edge (the ROSpec is enabled and waits), stop on an edge or after a fail-safe
  timeout, AISpec stop on an input; checked against the Pico reader's simulator (`gpiStart`, `gpiStop` in `inventory/start`)
- Inputs and outputs: `GET /gpio`, `POST /gpo/{port}` (refused without `confirm`), `POST /events` to switch the GPI, ROSpec and AISpec
  events on; `/notifications` then carries them decoded
- Tag access on an exact EPC: Read, Write, Lock and Kill (up to four operations in one AccessSpec), refused by the
  service without `confirm` (and, for Kill, `confirmKill` plus the EPC typed again); passwords are 8 hex digits, used
  for one call, never stored, never in the trace file (`LLRP_TRACE_DIR` blanks them) or in an error text
- EPC-96 and variable-length EPC tag-report decoding
- Bounded normalized tag-observation stream
- Automatic inventory cleanup during application shutdown
- Self-contained .NET backend bundled as a Tauri sidecar
- Dependency-free protocol smoke tests

GPIO workflows and vendor extensions are the next milestones.

The first Tauri 2 desktop frontend is available in `apps/desktop`. It provides reader connection,
4/8-port antenna profiles, inventory control, live tag aggregation, read-rate statistics, local EPC
search, reader-side EPC-prefix filtering, stable tag-row selection, and read-only TID inspection.
Reader profiles are retained locally.

## Build and test

```sh
dotnet build LlrpClient.sln
dotnet run --project tests/Llrp.Protocol.Tests
```

Check the tag access operations and the inputs and outputs against the Pico reader's LLRP simulator (build `llrp_sim_server` from the Pico
repository first; the script starts and stops its own simulator and service and prints `all checks passed`):

```sh
LLRP_SIM_SERVER=/tmp/llrp_h/tools/llrp/llrp_sim_server scripts/check_against_pico_sim.sh
```

Run the standalone service for API-only development:

```sh
dotnet run --project src/Rfid.Service
```

Run the desktop application (the backend starts automatically):

```sh
cd apps/desktop
npm install
npm run tauri:dev
```

The `tauri:dev` script prepares the .NET sidecar before Tauri starts watching `src-tauri`, preventing
the sidecar copy from triggering a second native development window.

Build the native application bundle for the current platform:

```sh
cd apps/desktop
npm run tauri build
```

The sidecar builder currently supports macOS arm64/x64, Windows x64, and Linux arm64/x64. The desktop
shell selects a free loopback port, starts the service, monitors its health, and terminates it on exit.

Connect a reader:

```sh
curl -X POST http://localhost:5000/api/readers/loading-dock-1/connect \
  -H 'Content-Type: application/json' \
  -d '{"host":"192.168.1.50","port":5084}'
```

Hostnames are resolved to all available addresses. Link-local IPv6 is attempted first when advertised by
mDNS, followed by IPv4 and other IPv6 addresses. Each address attempt is bounded so an unreachable route
cannot leave the API request waiting for the operating system's full TCP timeout. The hostname is resolved
again during the connection window, allowing a reader that just restarted to replace a stale mDNS address.
Connection failures report the resolution/address attempt counts and the last result for each endpoint.

The actual development URL is printed at service startup and can be fixed using `ASPNETCORE_URLS`.

Start inventory on all antennas and report each tag:

```sh
curl -X POST http://localhost:5000/api/readers/loading-dock-1/inventory/start \
  -H 'Content-Type: application/json' \
  -d '{"roSpecId":1001,"antennaIds":[0],"reportEveryTags":1}'
```

Stream normalized tag observations as newline-delimited JSON:

```sh
curl -N http://localhost:5000/api/readers/loading-dock-1/tags
```

Stop inventory and remove only the application-owned ROSpec:

```sh
curl -X DELETE http://localhost:5000/api/readers/loading-dock-1/inventory/1001
```

Read the first two TID words for an EPC while inventory is active:

```sh
curl -X POST http://localhost:5000/api/readers/loading-dock-1/tid/read \
  -H 'Content-Type: application/json' \
  -d '{"accessSpecId":2001,"epc":"300833B2DDD9014000000001","roSpecId":1001,"wordCount":2}'
```

The TID operation is read-only. It targets an exact EPC, executes once, and cleans up its AccessSpec
after success, tag error, cancellation, or timeout. Two words are used by default because some readers
do not support the Gen2 `WordCount=0` read-to-end behavior.

## Tracing, raw messages and ROSpec triggers

Set `LLRP_TRACE_DIR` to a folder before starting `Rfid.Service` and every LLRP message of every connection is
written there, one file per connection (`<reader id>-<yyyyMMdd-HHmmss>.ndjson`), one JSON line per message:
`{"t":"2026-12-14T16:30:00.123Z","dir":"tx","hex":"..."}` where `hex` is the whole message as it travelled.
Two readers' traces can be compared message by message (`tools/llrp/llrp_trace.py` in the Pico reader repository).

`POST /api/readers/{id}/raw` sends one message and returns the answer:
`{"type":2,"expectType":12,"bodyHex":"0000000000000000"}` gives `{"type":12,"messageId":...,"bodyHex":"..."}`.
`"noResponse":true` only sends (for `GET_REPORT`, type 60: the reports arrive on the tag stream). `GET /api/readers/{id}/notifications`
streams the unsolicited messages (reader events, keep-alives) as NDJSON.

`POST /api/readers/{id}/inventory/start` also takes `periodicStart` (`offsetMilliseconds`, `periodMilliseconds`: the
reader starts the ROSpec itself and the client does not send `START_ROSPEC`), `aiStop` (`kind` 1 with `durationMilliseconds`, or
`kind` 3 with `tagObservation`: `kind` 0 N tags, 1 idle time, 2 N attempts; `numberOfTags`, `numberOfAttempts`,
`idleMilliseconds`, `timeoutMilliseconds`) and `reportTrigger` (0 none, 1 every N tags or at the end of the AISpec,
2 every N tags or at the end of the ROSpec). A ROSpec that ended by its own trigger is deleted by the next `DELETE`
even though the reader refuses to stop it.

## Design rule

LLRP wire models stay inside the protocol and reader-adapter projects. Applications consume stable RFID concepts so additional proprietary reader protocols can be added without changing the application API.
