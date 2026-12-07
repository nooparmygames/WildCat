# WildCat documentation

WildCat is a self-hosted game backend for Unity and Unreal Engine. It provides accounts,
matchmaking, leaderboards, inventories and saved player data. Add your own server-side game
rules with compiled C# modules.

## Get started

- [Run WildCat locally](README.md#quick-start) with in-memory storage or Docker Compose and PostgreSQL.
- [Connect a Unity client](unity-sdk/Packages/com.noopsoftworks.wildcat/README.md) or
  [connect an Unreal Engine client](unreal-sdk/README.md).
- [Run WildCat on a server](docs/server-deployment.md) with persistent storage and HTTPS.

## Build your game

- [Add a typed game operation](docs/compiled-modules.md) and
  [give players a view of server-owned state](docs/replicated-views.md).
- [Run the Crafting sample](samples/Crafting/README.md) or
  [play the Unreal Forge demo](samples/Crafting/Unreal/ForgeDemo/README.md).
- [Host a dedicated match](docs/authoritative-simulation.md) and record the results on the server.
