# WildCat Unreal Engine plugin

Copy this directory into your project's `Plugins` directory and enable the WildCat plugin. For a C++ project, add `WildCat` to the dependencies of any module that includes `WildCatClientSubsystem.h`. The plugin uses Unreal's WebSockets module and ships its generated C++ wire bindings under `Source/WildCat/Public/Generated`.

To try the plugin in a game, run the [Forge demo](../samples/Crafting/Unreal/ForgeDemo/README.md).
It connects to the local Crafting host and shows your inventory as you make ingots.

## Connect and log in

Start a WildCat host and get the `WildCat Client Subsystem` from your game instance. Call `Connect` with the developer key, game key, and the host's `/ws/v2` WebSocket URL. The local development URL is `ws://127.0.0.1:5000/ws/v2`. Use `wss://` for remote hosts.

Wait for `Connect` to complete successfully before calling `Login`. A device login takes a persistent game-owned device ID and can create an account on first use. A user name login takes a password and can also create an account. Email login requires an existing activated account.

C++ callers use `Open` and `Authenticate`. Call the subsystem on the game thread and use the completion callback to read the result. Local validation can invoke the callback before the call returns.

```cpp
UWildCatClientSubsystem* Client = GameInstance->GetSubsystem<UWildCatClientSubsystem>();
Client->Open(Endpoint, DeveloperKey, GameKey,
    [Client, DeviceId](FWildCatResult Session)
    {
        if (Session.bSucceeded)
        {
            Client->Authenticate(EWildCatLoginType::Device, DeviceId, FString(), true,
                [](FWildCatResult Login)
                {
                    if (!Login.bSucceeded)
                    {
                        UE_LOG(LogTemp, Warning, TEXT("WildCat login failed: %s"), *Login.Error);
                    }
                });
        }
    });
```

The subsystem sends heartbeats while logged in. After a disconnect, pending calls complete with a failure and the session and player fields clear. Open a new session and log in again to continue. Open one connection per game instance, including when working with multiple players in Play in Editor.

## Modules and views

Include your game's generated C++ operation bindings and pass the subsystem to the operation function. The [Crafting example](../samples/Crafting/README.md) shows the shared schema, server module, and generated clients.

Blueprints can use `Call Module` with the operation name, a unique command GUID, and the schema-encoded request bytes. Use the result's `ModuleStatus` for module-level failures and `ErrorCode` for gateway or client errors. A timeout can occur after the server commits the command. Consult the operation's retry contract and keep the command GUID if that contract permits retrying it.

Use a generated view reader or `Poll View` to fetch a replicated view after logging in. Start with an empty epoch and revision 0. Pass the returned epoch and revision with the next poll, applying the payload only when `bHasSnapshot` is true. For continuous refresh, schedule the next poll after the previous one completes, for example once per second. Discard the cursor after reconnecting to fetch a fresh snapshot.

## Built-in C++ services

Call `CallBuiltIn` with the request and response message IDs and their generated wire functions. The current session ticket, request ID and timeout travel through the same connection as matchmaking and module calls. The [wire schema](https://github.com/nooparmygames/WildCat/blob/master/contracts/wire/WildCatWire.schema) lists the body type for each message. Pass the generated request type's `MaxBytes` constant. For an empty request or response, use `FWildCatEmptyPayload` and its `Write` or `Read` function.

For example, after logging in, read the top five entries from the development host's `l1` leaderboard.

```cpp
#include "WildCatClientSubsystem.h"
#include "Generated/WildCatWireWire.h"

void ReadTopScores(UWildCatClientSubsystem& Client)
{
    using namespace wildcat_v2;
    GetLeaderboard Query;
    Query.name[0] = 'l';
    Query.name[1] = '1';
    Query.name_length = 2;
    Query.count = 5;
    Client.CallBuiltIn(MessageType::GetLeaderboardRequest, MessageType::GetLeaderboardResponse,
        Query, GetLeaderboardMaxBytes, WriteGetLeaderboard, ReadLeaderboard,
        [](FWildCatResult Result, const Leaderboard* Scores)
        {
            if (Scores)
            {
                UE_LOG(LogTemp, Display, TEXT("Loaded %d scores"), Scores->entries_count);
            }
            else
            {
                UE_LOG(LogTemp, Warning, TEXT("Leaderboard request failed: %s"), *Result.Error);
            }
        });
}
```

The response pointer is valid during the completion callback. It is null on failure. Copy any response fields your game needs to retain.

## Matches and relay

`Find Match` queues the logged-in player for a mode and returns the match ID and list of players when the server finds a match. `Send Relay` queues bytes for the other players in that match. Choose a game-owned message ID from 1024 through 32767 and bind `On Relay` to receive the message type, match ID, and data. The Unreal relay nodes use the same raw payload encoding as Unity's `SendRaw` and `RawMessage`.

Bind `On Match Event` to observe a player joining, being removed after disconnecting, or rejoining. The same event also reports when the match finishes. Call `Leave Match` when your player leaves a match.

The plugin supports the v2 session and login flow, generated modules and views, and relay matchmaking. C++ callers can also invoke built-in services through the generated wire types.

## Run the Unreal smoke test

On Windows with Unreal Engine 5.9, the Visual Studio C++ toolchain, and the .NET 10 SDK installed, run this command from the repository root.

```powershell
pwsh -File tools/unreal-smoke/Run.ps1 -EngineRoot "C:/Program Files/Epic Games/UE_5.9"
```

The script copies the plugin and an editor commandlet into a fresh directory under `.tmp`, starts the Crafting sample and a local protocol-rejection test host, then runs the commandlet in Unreal Editor. It exercises session and login, generated module and view calls, built-in profile and leaderboard calls, matchmaking and relay, request cleanup, and the close reason for a schema mismatch. Logs stay in the printed work directory. The script accepts `-HostPort`, `-RejectorPort`, `-SiloPort`, and `-GatewayPort` if the default ports are in use.
