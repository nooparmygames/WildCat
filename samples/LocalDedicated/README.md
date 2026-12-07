# Local dedicated server

From the repository root, run this sample with .NET 10.

```powershell
dotnet run --project samples/LocalDedicated -- smoke
```

The command starts a WildCat silo and HTTP bridge in a coordinator process. It creates a
development game, logs in two players, and joins them through WildCat's matchmaker. The
coordinator then allocates a separate .NET worker process and sends both players' inputs to it.
The worker runs a small authoritative counter, sends the result back to WildCat, and exits when
the coordinator releases it. A successful run prints a confirmation and exits with code 0.

- [LocalProcessAdapter.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/LocalDedicated/LocalProcessAdapter.cs) starts and releases workers. It uses both the
  game and match ID to look up the existing worker if a second call requests the same match.
  When a worker starts, the adapter passes a random match-scoped credential through a private
  pipe along with the roster. The credential stays out of command-line arguments and player
  responses.
- [Bridge.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/LocalDedicated/Bridge.cs) verifies the worker credential against the requested match. It then
  checks the player's WildCat session and match membership or hands the worker's result to
  the result grain. Release removes the credential from the bridge.
- [WorkerHost.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/LocalDedicated/WorkerHost.cs) receives player inputs and asks the coordinator to admit them.
  The worker owns its simulation state and validates each input locally. When the match is
  over, a background task keeps the finished result in memory and retries transient delivery
  failures until the bridge acknowledges it or the worker shuts down. If the input request
  waits five seconds without an acknowledgement, the worker returns HTTP 202 and keeps trying.
- [Program.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/LocalDedicated/Program.cs) runs the scenario and checks rejection of a bad worker credential,
  cross-game access, an unlisted player, an invalid input, and a conflicting result. It also
  has the bridge return HTTP 503 three times after storing or recognizing the result, then
  verifies that the worker receives the fourth acknowledgement and that release revokes the
  credential.

Both endpoints bind to loopback and the coordinator uses Orleans memory storage. This sample
uses a local child process and a private pipe for bootstrap. A remote deployment needs TLS and
a secret delivery channel from the provider to the worker. The example's worker receives
test player bearer tickets for admission. If the provider should receive only game connection
credentials, exchange the WildCat ticket on the coordinator and have the worker validate the
issued match-scoped credential. The toy ticks advance on accepted inputs. For a timed match,
drive ticks from the game's loop and use a bounded input queue.
Use a durable outbox if a stopped worker's pending result must be recoverable.

See the [authoritative simulation guide](../../docs/authoritative-simulation.md) for the
extension APIs and result semantics.
