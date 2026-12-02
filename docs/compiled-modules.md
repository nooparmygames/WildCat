# Compiled game modules

A module registers the game's public operations and the services those operations use. A handler
can inject an Orleans grain factory, call a game service, or delegate to one grain that owns the
affected state.

Reference WildCat.Host from an ASP.NET Core project for a co-hosted gateway and silo. Register
modules through WildCatApplication.Build, after Orleans and the built-in services.

```csharp
using WildCat.Gateway.Modules;
using WildCat.Host;

var builder = WebApplication.CreateBuilder(args);
await WildCatApplication.Build(builder, services => services.AddWildCatModule<CraftingModule>()).RunAsync();
```

A module implements IWildCatModule. ConfigureServices registers each operation explicitly. Use
a generated registration method such as AddCraftingCraft or call AddModuleOperation with
explicit payload codecs.

```csharp
public sealed class CraftingModule : IWildCatModule
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddCraftingCraft<CraftHandler>();
    }
}
```

The gateway resolves CraftHandler in a dependency injection scope for every request and invokes
IModuleOperation<CraftRequest, CraftResponse>.ExecuteAsync with the decoded request and a
ModuleOperationContext. Singleton dependencies must support concurrent calls.

Use DeveloperId, GameId and PlayerId from the context when choosing a grain or authorizing an
action. The gateway takes them from the authenticated session and its matching socket login.
Registration exposes an operation to clients logged in to the host. If an operation is available
to particular games, enforce that rule in the handler. Check ownership and permissions for
request-supplied resource keys before reading or mutating state.

## Declare the public contract

Define payload fields once in a .schema file. The operation manifest refers to those types
and assigns the operation identity.

```json
{
  "namespace": "WildCat.Examples.Crafting",
  "operations": [
    {
      "id": "crafting.craft.v1",
      "group": "Crafting",
      "name": "Craft",
      "request": "CraftRequest",
      "response": "CraftResponse"
    }
  ]
}
```

An identity is at most 96 lowercase letters or digits, with optional single dots or hyphens
between segments. Use a different identity, such as crafting.craft.v2, for an incompatible
payload or meaning, and keep the old binding while clients still need it.

Run the generator with schema v3.0.18. Pass `--verify` at the end to check for missing,
changed or obsolete output files without writing to those directories. Regeneration removes
obsolete wrappers marked as belonging to the same schema. Source files and bindings from
another schema can share the directory when they have distinct file names.

```powershell
dotnet run --project tools/WildCat.ModuleGen -- schema contracts/crafting/Crafting.schema contracts/crafting/operations.json samples/Crafting/Generated/Shared samples/Crafting/Generated/Server samples/Crafting/Generated/Unreal
```

Include the shared output in both the C# server and Unity game projects. Include the server
output in the server project. For Unreal, put the generated headers where the game module can
include them, add WildCat as a dependency, and put the plugin's Generated include directory
on the compiler include path for serialize.h. The generated C++ helpers accept the client
subsystem and return the call status and decoded response through a completion callback.

```csharp
var crafting = new CraftingClient(client);
CraftResponse response = await crafting.CraftAsync(request, cancellationToken: cancellationToken);
```

Set a breakpoint in the generated CraftAsync to see the outgoing request or in
CraftHandler.ExecuteAsync to inspect the server-side work. Request and response payloads each
have a 64 KiB module limit, and the gateway frame limit also applies. Keep strings, array lengths
and constrained numeric fields within their schema bounds when constructing a value to write.

## Deadlines and failures

Each call gets a transport request ID so the socket can match its response. A separate command
GUID identifies the action for the application. Generated clients create one for each call
unless you supply it. Pass a saved command ID when the owning operation documents safe
duplicate handling. See [command recovery](command-recovery.md).

The default deadline is ten seconds. Calls can request 1 to 20,000 milliseconds, measured
from receipt of the complete WebSocket message. The server cancels the operation token when the
deadline passes, the socket closes or the login ends. Check the token before starting new work,
and pass it to calls that support cancellation. A deadline answer can arrive while a previously
started write is still finishing. The server retains its request slot until the handler finishes,
and generated clients leave retry decisions to the caller.

A handler can throw ModuleOperationException with a public ModuleOperationStatus. Unknown
operations, malformed payloads, denied operations and elapsed deadlines have distinct statuses.
The gateway logs unexpected failures and returns the generic Failed status. Authentication
and wire errors from the gateway are reported through the transport. The WildCat.Modules
activity source carries the operation name, command GUID, transport request ID and tenant IDs
so an instrumented host can correlate the module span with its gateway and Orleans calls.

## Matchmaking and reward policies

Register IMatchmakingEligibilityPolicy services to gate admission to the built-in FindMatch
route. Each receives the authenticated developer, game and player, the requested mode and the
submitted skill. Treat mode and skill as client input. The gateway evaluates policies in DI
registration order, stopping at the first refusal. A refusal returns the usual match-not-found
response, and an exception follows normal gateway error handling.

Inject ModuleRewards into a handler when it needs to put items in the current player's
inventory. The handler chooses rewards using server rules and calls GrantAsync with its
operation context, inventory name and item counts. Register IModuleRewardPolicy services to
check the proposal before the inventory write. All policies must allow it, in registration
order. GrantAsync returns false for a policy refusal or insufficient inventory capacity.
A policy exception stops the grant and propagates to its caller.

Keep policies free of writes and external side effects so a later refusal or cancellation
can stop the operation safely. The reward service applies to grants through ModuleRewards.
The existing script, admin and direct grain APIs have their own rules. Grants that must be
safe to replay need to participate in the command's persistence boundary.
