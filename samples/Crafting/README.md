# Crafting

This example hosts a compiled game module in a separate ASP.NET Core project. A player starts with
ten ore. Crafting one ingot uses two ore. The client reads its inventory through a generated view
and sends a typed craft request through the same WebSocket.

## Run the host and client

From the repository root, run the host with the checked-in bindings:

```sh
dotnet run --project samples/Crafting/Host --launch-profile Crafting
```

In a second terminal run:

```sh
dotnet run --project samples/Crafting/Client
```

The console client creates a sample account and reads revision 1 with ten ore and zero ingots. It
crafts two ingots, receives revision 2 with six ore, then repeats the command with the same ID and
checks that the server returns the original result. It also checks that a caller-supplied player
key is refused, that changing a command's input while keeping its ID causes a conflict, and that
the same account in Workshop starts with its own inventory.

The sample seeds the following settings:

| Setting | Value |
| --- | --- |
| WebSocket URL | `ws://127.0.0.1:5020/ws/v2` |
| Developer key | `11111111-1111-1111-1111-111111111111` |
| Forge game key | `22222222-2222-2222-2222-222222222222` |
| Workshop game key | `33333333-3333-3333-3333-333333333333` |

Use [local module development](../../docs/local-development.md) to regenerate the bindings, put
a breakpoint in a request, inspect the stored inventory and replay a captured craft.

## Follow a craft request

[Crafting.schema](https://github.com/nooparmygames/WildCat/blob/master/contracts/crafting/Crafting.schema) defines the payloads.
[operations.json](https://github.com/nooparmygames/WildCat/blob/master/contracts/crafting/operations.json) names the operation and view. WildCat's
generator creates C# and C++ types, serializers and bindings in [Generated](https://github.com/nooparmygames/WildCat/tree/master/samples/Crafting/Generated).

[Host/Program.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/Crafting/Host/Program.cs) registers `CraftingModule` using `AddWildCatModule` and builds
the host with `WildCatApplication.Build`. The module binds the generated operation to
`CraftOperation` and the inventory view to `OwnInventoryView`. Both resolve the inventory owner
from the developer, game and player in the authenticated session. The request carries a quantity and the
view takes the literal key `self`.

[CraftingGrain.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/Crafting/Server/CraftingGrain.cs) owns one inventory for a player in a game. Its
`DurableCommandStore` writes inventory and the command receipt together. The sample keeps up to
128 receipts per inventory and refuses new command IDs once full. After a timeout, a client can
send the same quantity and command ID to recover the original result. See
[command recovery](../../docs/command-recovery.md) for storage failures and longer-lived ledgers.

The sample launch profile uses Memory storage, so restarting clears its state. With the standard
[PostgreSQL deployment](../../docs/server-deployment.md) configuration, the same grain uses
WildCat's persistent Default provider.

## Unity

Install the WildCat UPM package, copy the three C# files from [Generated/Shared](https://github.com/nooparmygames/WildCat/tree/master/samples/Crafting/Generated/Shared)
and [CraftingExample.cs](https://github.com/nooparmygames/WildCat/blob/master/samples/Crafting/Unity/CraftingExample.cs) into one folder under your project's Assets.
If the folder has an assembly definition, reference `WildCat.Core`, `WildCat.Protocol` and
`WildCat.Unity`.

Make a WildCat settings asset with the sample URL, developer key and Forge key. Add a WildCat
Client component to the scene and assign the asset. Leave Connect On Start disabled, then add
`CraftingExample` and assign the WildCat Client component to it. Enter Play mode. The example
logs in with a fresh device ID, logs the inventory, crafts two ingots after the first snapshot
and logs the next revision as the subscription observes it.

## Unreal Engine

To play a round with the sample host, open the [Forge demo](Unreal/ForgeDemo/README.md).
It includes a C++ Unreal project and a player-controlled crafting screen.

### Use the bindings in your own project

Install the [WildCat Unreal plugin](https://github.com/nooparmygames/WildCat/tree/master/unreal-sdk) and add `WildCat` as a dependency of your game
module. Copy the headers from [Generated/Unreal](https://github.com/nooparmygames/WildCat/tree/master/samples/Crafting/Generated/Unreal) and
[CraftingExample.h](https://github.com/nooparmygames/WildCat/blob/master/samples/Crafting/Unreal/CraftingExample.h) to your game module. Use the
`UWildCatClientSubsystem` to open the sample session and authenticate with a device ID.
After login on the game thread, call `RunCraftingExample(*Client)`. It reads the initial
inventory, crafts two ingots, then uses the first view cursor to request the updated snapshot.
