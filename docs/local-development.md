# Local module development

The Crafting sample runs a WildCat silo, its WebSocket gateway and the compiled Crafting module
in one .NET process. It uses in-process storage and seeds two local games, Forge and Workshop.
The same process handles client requests, so a breakpoint in the module can stop a request sent
from the Unity SDK.

Install .NET 10, PowerShell 7.3 or later and Python 3.10 or later. Put the `schema` 3.0.18 executable on `PATH`, or pass
its path with `-SchemaExecutable`. You can also set `WILDCAT_SCHEMA` for IDE launches. The
[schema release](https://github.com/mas-bandwidth/schema/releases/tag/v3.0.18) has binaries.
With Go installed you can build it using
`go install github.com/mas-bandwidth/schema/v3/cmd/schema@v3.0.18`.

From the repository root run:

```powershell
pwsh ./tools/dev.ps1
```

The command regenerates the core wire contract, the Crafting server and client bindings, and the
Unity SDK's copy of the core protocol. It then starts the Crafting host at `http://127.0.0.1:5020`.
The game WebSocket is `ws://127.0.0.1:5020/ws/v2`. The sample developer id is
`11111111-1111-1111-1111-111111111111`. Use game id `22222222-2222-2222-2222-222222222222` for Forge.

In VS Code with the C# extension, select **WildCat Crafting (local)** in Run and Debug. The
pre-launch task runs the same preparation and builds the Debug host before attaching the debugger.
Visual Studio can launch the `Crafting` profile on the Crafting host project after you run
`pwsh ./tools/dev.ps1 -PrepareOnly`. Set a breakpoint in `CraftingGrain.CraftAsync` and send a
craft command from a client. Step into `CraftingRules.Apply` to see the inventory calculation.
Client deadlines still run while the host is paused. A client can time out after the command
reaches the grain. Use the same command ID when retrying a command whose outcome is unknown.

## Inspect an entity and follow a request

The host prints a new local inspector bearer token on startup. Set it in the terminal you use for
queries. The inspector accepts requests from the loopback interface with this token. Both the
Development environment and `WildCat:DevelopmentDiagnostics:Enabled` are required. The Crafting
profile enables these settings. The stock host has a `WildCat.Local` profile for its built-in
player and match inspectors.

```powershell
$localHost = 'http://127.0.0.1:5020'
$headers = @{ Authorization = 'Bearer <token printed on startup>' }
Invoke-RestMethod "$localHost/_dev/" -Headers $headers

$game = '22222222-2222-2222-2222-222222222222'
$player = '<account id from the client login>'
$inventory = Invoke-RestMethod "$localHost/_dev/entities/crafting/${player}?game=$game" -Headers $headers
$inventory.state
$inventory.recentCommands
```

Use `player` in place of `crafting` to inspect the built-in player summary. Use `match` with the
match ID from a matchmaking result to see match status, capacity and property counts. Feature
modules register `IDevelopmentEntityInspector` for their own entity kinds, such as `guild`. These
inspectors return declared fields. For example, Crafting shows ore, ingots and revision. The player
summary exposes session activity and match count and omits account credentials and profile values.

The entity result includes `recentTraceIds`. The `/_dev/traces` endpoint also lists spans if you
have a request whose entity is not yet known.

```powershell
$traceId = $inventory.recentCommands[0].traceId
$spans = Invoke-RestMethod "$localHost/_dev/traces?traceId=$traceId" -Headers $headers
$spans | Sort-Object startedUtc | Format-Table source, operation, kind, durationMs, status
```

`gateway.queue_ms` on `gateway.dispatch` measures the wait for an available request slot.
`durationMs` measures the dispatch after admission and includes downstream work. Use `spanId`
and `parentSpanId` to find the module call, Orleans grain calls and storage operations. Orleans
client spans include waiting for the grain and receiving its reply. Their server spans measure the
grain invocation after admission. Storage spans show time spent in persistence. Nested spans can
overlap, so summing them would double-count time. The journal keeps a rolling window of 2,048
spans and returns the most recent 512 matching spans per query.

## Save and replay a command

Craft once, then save a fixture from the inspector. Make the command first so the inventory has a
recording. The fixture contains the declared before and after state, input, result, command ID,
configuration and exact module build, along with time, a random seed and external results. The
Crafting calculation uses only its inventory, quantity and configured ore cost. The recording
therefore has an empty external result and uses zero as its seed.

```powershell
$recordings = Invoke-RestMethod "$localHost/_dev/commands" -Headers $headers
$recordings[0] | ConvertTo-Json -Depth 32 -Compress | Set-Content ./craft-fixture.json
Invoke-RestMethod "$localHost/_dev/replay" -Method Post -Headers $headers `
    -ContentType 'application/json' -InFile ./craft-fixture.json
```

Replay restores the captured inventory into a temporary object and calls the same reducer. The
response reports whether the result, error code and final state match the fixture. Replay uses no
live storage or side effects. The host checks the recording's module build and configuration version
before running it. Keep the matching build if you need to replay a fixture after changing source.

For a custom feature, register `IDevelopmentReplay` and call `IDevelopmentRecording.Record` with
an explicit safe projection. On an applied command, record only after its authoritative write
succeeds. If the feature depends on time, randomness or another service, record the inputs and
external results that the reducer actually observed. Replay should read those values from the
fixture. Use names and codes that developers can share with a fixture. Leave out raw credentials,
session tickets, personal data, entire database rows and exception text. The host keeps at most 128
fixtures of up to 64 KiB each. Save the fixtures you want to retain before restarting the host.

## Restarting during development

Stop the host and rerun the launch command after changing module registration, grain types,
persistence configuration or a schema. Contract edits also require recompiling the generated
bindings in each client. Restarting the sample clears its in-memory grains and trace journal and
recreates the seed data. Exported replay fixtures are still available as files. They reproduce
individual calculations and leave the running database untouched.

For a game using PostgreSQL, a restart preserves stored state under the same service ID. Add new
Orleans serialization fields with new IDs. If a grain key, state name or stored field changes
meaning, plan how the existing values will be read or migrated before starting the new build.
