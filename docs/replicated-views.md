# Replicated views

Use a view when a client needs to stay current with server-owned state. A
crafting screen might subscribe to the signed-in player's inventory counts,
while a room screen might subscribe to the roster visible to its members.
Define the fields the screen needs in the shared schema. A view's payload is
that projection, so the UI has no dependency on the owning grain's state type.

Declare each view alongside the module operations. Choose a nonzero unsigned
32-bit ID and keep it assigned to the same contract once clients use it.

```json
{
  "views": [
    { "id": 100, "name": "Inventory", "snapshot": "InventorySnapshot" }
  ]
}
```

The generator writes an abstract C# reader called `InventoryView` and uses
the schema serializer to encode its projection. Implement
`ReadAuthorizedAsync` and register the concrete reader with
`services.AddReplicatedView<InventoryReader>()` in your module. An open
connection reads using the authenticated developer, game and player in
`ViewAudience`. Treat the requested key as input. Use the audience to scope
the lookup and return no snapshot if the player cannot see the requested
projection. When a grain owns the data, make the access check and snapshot
read part of the same grain method so both use the same version of state.

A snapshot has an epoch and a positive revision. Advance the revision as
part of updating the state used to produce the projection. Persist the
cursor with durable state when possible. For transient state, create a new
epoch whenever a new owner starts the state from scratch. A repeated epoch
and revision must produce the same view for a subscriber.

Use the generated client binding on the schema endpoint (`/ws/v2`):

```csharp
await client.Views.SubscribeInventoryAsync("self", snapshot =>
{
    ShowInventory(snapshot.Value);
}, lifetimeToken);
```

The SDK requests a fresh snapshot first, then polls with the last cursor
about once a second. Each poll checks current access. An unchanged cursor
produces no callback, while a newer revision or a new epoch delivers a
full replacement. Separate requests can observe several server changes
at once, so revisions may have gaps. When access is revoked, the
subscription fails at the next poll. Stop showing the projection when the
subscription ends if it is visible only to authorized players.

Cancel when the screen closes. After `Reconnected`, start another
subscription if the screen is still open. The new subscription starts
without a cursor and receives a fresh snapshot. In Unreal, the generated
`ReadInventoryView` helper reads and decodes one poll. Start it with an
empty epoch and revision zero, then send the `ViewEpoch` and
`ViewRevision` returned on the previous successful call. Issue one
request at a time for a view and discard outstanding results when the
connection or logged-in player changes.

## Room lifecycle and actions

A grain can own a `Room<TState, TAction, TProjection>` from the gateway
library. It tracks membership within one developer and game and gives
members a projection with a room epoch and revision. Connect module
operations to `Join`, `Leave` and `Apply` using the authenticated
audience supplied by server dispatch. Call the room from its owner grain's
serialized execution context. A view reader can delegate to that grain's
method for reading the room projection.

Implement `RoomRules` with the game's admission rule, optional join and
leave transitions, action validation, and a projection for each member.
Use immutable room state so a rejected action or a failing hook leaves the
previous state intact. This helper keeps its state in memory. A room that
needs durable recovery can implement the same view contract using its
grain's persisted state.

If deterministic actions help a client predict results, put the pure
transition function and its data types in shared C# code. Give the
function every input it needs. The server's `TryApply` checks the action
against current rules and then calls that transition. On a new snapshot,
the client replaces its last confirmed state and can run the transition
again for any local actions it still expects to apply.
