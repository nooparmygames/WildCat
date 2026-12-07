# WildCat Forge

Fill a blacksmith's order for five iron ingots. You start with ten ore. Press Space or click
when the moving marker crosses the amber band. A miss costs nothing. A hit asks the Crafting
host to trade two ore for one ingot. Each ingot moves the band and speeds up the marker.

![A new Forge order with ten ore, an empty ingot counter and a marker approaching the amber band.](forge.png)

## Play on Windows

Start the .NET 10 Crafting host from the repository root and leave it running while you play.
The game connects to `ws://127.0.0.1:5020/ws/v2` by default.

```powershell
dotnet run --project samples/Crafting/Host --launch-profile Crafting
```

For a packaged Windows build, keep the extracted directory together and run `ForgeDemo.exe`.
To play from source, install Unreal Engine 5.9 and its Visual Studio C++ toolchain. In a
second PowerShell terminal at the repository root, run the following commands. Set `$engine`
to the directory that contains your Unreal installation's `Engine` folder.

```powershell
./samples/Crafting/Unreal/ForgeDemo/Prepare.ps1
$engine = 'C:/Program Files/Epic Games/UE_5.9'
$project = (Resolve-Path 'samples/Crafting/Unreal/ForgeDemo/ForgeDemo.uproject').Path
& "$engine/Engine/Build/BatchFiles/Build.bat" ForgeDemoEditor Win64 Development "-Project=$project" -WaitMutex
& "$engine/Engine/Binaries/Win64/UnrealEditor.exe" $project -game -windowed -ResX=1000 -ResY=650
```

You can also open [ForgeDemo.uproject](https://github.com/nooparmygames/WildCat/blob/master/samples/Crafting/Unreal/ForgeDemo/ForgeDemo.uproject) and press Play. The prepare script
copies the repository's [Unreal plugin](https://github.com/nooparmygames/WildCat/tree/master/unreal-sdk) into the project's ignored
`Plugins/WildCat` folder. If you switch SDK revisions, close the editor, remove that local
plugin copy, and run the script again. The game module includes the sample's checked-in
[generated C++ headers](https://github.com/nooparmygames/WildCat/tree/master/samples/Crafting/Generated/Unreal) directly.

## How a round works

The timing check happens in the Unreal client. The server owns the player's inventory,
decides whether the player has enough ore, and records each craft. The game reads the
player's inventory view after every accepted command. If the connection drops, start the
host if necessary and press Space or click to reconnect. The demo reuses the current device
login and the ID of any strike whose result is still unknown.

After five ingots, press Space or click to start another order. Each new round creates a
fresh sample device account. Closing the game also ends the round. The default host keeps
accounts and inventory in memory for the lifetime of the host process.

To use a different host, pass `-WildCatEndpoint=wss://your-host.example/ws/v2` when
launching the game. That host must load the Crafting module and seed the same developer and
Forge game keys as the [sample host](../../README.md).

## Package the game

After running the prepare script, use the same `$engine` and `$project` variables from above.

```powershell
& "$engine/Engine/Build/BatchFiles/RunUAT.bat" BuildCookRun "-project=$project" -noP4 -platform=Win64 -clientconfig=Development -build -cook -map=/Engine/Maps/Entry -stage -pak -archive "-archivedirectory=$PWD/.tmp/forge-win64"
```

Launch `.tmp/forge-win64/Windows/ForgeDemo.exe` with the host running.
