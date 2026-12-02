# Authoritative simulation and dedicated servers

Use an authoritative match when the server owns the rules and decides how inputs change the
game. A compiled game module chooses which match modes use simulation and where they run.
The existing matchmaker still forms groups, and the match it returns supplies the game-scoped
lobby and roster. Games that use relay can continue using the existing match APIs.

## Start from a matched lobby

Import `WildCat.Grains.Simulation` and call `builder.Services.AddWildCatSimulation()` in your
game host. Inject `SimulationHosting` into your compiled module. For an operation that a player
calls after joining a match, accept
the match ID and derive the game and player from the authenticated operation context.

```csharp
var admission = await simulation.AuthorizeAuthenticatedPlayerAsync(
    context.GameId, request.MatchId, context.PlayerId);
```

A refusal returns null. The check requires a running match in that game and a player who has
joined its roster. A player who previously joined and disconnected may reconnect while the
lobby remains open. The module chooses the eligible modes before offering the simulation
endpoint. For modes whose players disconnect from the lobby socket after transferring, set
`FinishGameWithOneDisconnect` to false so the first transfer does not close the lobby for
everyone else.

A trusted backend bridge that already handles WildCat bearer tickets can call
`AuthorizePlayerAsync(match, sessionTicket)` during connection setup. It checks session validity
and obtains the player from that session. If the module handles verification itself through an
RPC, issue any game transport credential through that module's authenticated response. Pass the
verified `SimulationAdmission` to the connection handler and use its match and player values
when accepting inputs. Recheck authorization on every reconnect and apply the application's
connection revocation policy to already-open connections.

## Run the simulation

Resolve `GetRosterAsync(admission.Match)` when creating a new match worker. Pass the roster to
`AuthoritativeMatch<TState, TInput>` along with your implementation of
`IAuthoritativeMatchRules<TState, TInput>`. Each match worker owns one instance. Keep its calls on
a single loop so inputs and ticks run in the order you choose. The worker also controls the
tick rate, input queue bounds, timeouts and output transport.

1. Call `Start()` to let the rules initialize their local state from the roster.
2. For each queued input, call `TryApplyInput(admission, input)`. It checks the admission against
   the roster and delegates input validation and mutation to the rules. Return false from
   `ApplyInput` for an invalid input before changing state.
3. Call `Tick()` as scheduled by the worker. The first tick is 1 and the state stays in the
   worker between ticks. A rules exception faults the instance and stops further simulation.
4. Call `Finish()` to create the result payload. Submit that payload and final tick with
   `TryCompleteAsync(match, result)`.

The result grain stores one result per game and match. Identical retries succeed, and an
attempt to replace a recorded result with different bytes or a different tick returns false.
If the call times out, read the result or retry with the same bytes. A game module can then use
the recorded result to update progression or inventory through its own retry-safe commands.
Use the game and match IDs as part of those commands' durable identity. Simulation state
lives in the worker. If a worker crash must be recoverable, the game supplies checkpoints or
replay and decides whether to restart or abandon the match.

## Delegate hosting to a provider

The [local dedicated server sample](../samples/LocalDedicated/README.md) runs a WildCat
coordinator and a separate worker process. It shows how a match-scoped worker credential can
authorize admission and completion without giving the worker a direct Orleans connection.

Implement `IDedicatedServerAdapter` in the game backend to connect your fleet provider or
process supervisor. After authorizing a player for a dedicated mode, call
`AllocateDedicatedAsync(admission.Match, adapter, context.CancellationToken)`. The adapter
receives the existing matchmaker roster and returns the server's connection address. Scope the
provider allocation key to both `GameId` and `MatchId` so repeated calls for the same match reuse
the server, including when a previous call timed out after making the allocation.

The module controls the transport handoff, worker authentication, and which assignment details
are returned to players. For an external process, use a server-authenticated bridge to admit
players and forward completion. Bind that worker's credentials to its assigned match before
accepting a result. `SimulationHosting.TryCompleteAsync` is a server-side API for trusted module
code. After recording the result, or when retiring an abandoned match, invoke the adapter's
idempotent `ReleaseAsync` once the server can be reclaimed. Serialize allocation and release for
each match in the provider, and reject late allocation requests after release. The module also
owns lobby closure.

The adapter and simulation runner are opt-in C# extension points. The backend supplies the
roster, session checks, and a result store. Your game chooses its transport, deployment
provider, tick cadence, replication, and any prediction or rollback rules.
