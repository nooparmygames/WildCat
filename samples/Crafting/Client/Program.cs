using Demo_crafting;
using WildCat;
using WildCat.Examples.Crafting;
using WildCat.Protocol.Modules;

var server = new Uri(args.Length > 0 ? args[0] : "ws://127.0.0.1:5020/ws/v2");
var developer = Guid.Parse("11111111-1111-1111-1111-111111111111");
var primaryGame = Guid.Parse("22222222-2222-2222-2222-222222222222");
var secondGame = Guid.Parse("33333333-3333-3333-3333-333333333333");
string device = Guid.NewGuid().ToString("N");
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var cancellationToken = deadline.Token;
using var client = MakeClient();
await client.ConnectAsync(cancellationToken);
await client.Session.InitializeAsync(developer, primaryGame, cancellationToken);
var login = await client.Auth.LoginWithDeviceAsync(device, cancellationToken: cancellationToken);
Console.WriteLine($"Player {login.PlayerId} in {primaryGame:D}");

try
{
    // Only the key "self" is public. An account ID must not select an inventory.
    await client.Views.SubscribeInventoryAsync(Guid.NewGuid().ToString("D"),
        _ => throw new InvalidOperationException("The server exposed inventory for a player key."), cancellationToken);
    throw new InvalidOperationException("The player key was accepted.");
}
catch (WildCatException error) when (error.ErrorCode == 1)
{
    Console.WriteLine("The server rejected a caller-supplied player key.");
}

using var subscriptionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
var initial = new TaskCompletionSource<ViewUpdate<InventorySnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
var updated = new TaskCompletionSource<ViewUpdate<InventorySnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
Task subscription = client.Views.SubscribeInventoryAsync("self", snapshot =>
{
    Console.WriteLine($"Revision {snapshot.Revision}: {snapshot.Value.Ore} ore, {snapshot.Value.Ingots} ingots");
    if (!initial.TrySetResult(snapshot))
        updated.TrySetResult(snapshot);
}, subscriptionCancellation.Token);

try
{
    ViewUpdate<InventorySnapshot> first = await ReadWhileSubscribed(initial.Task, subscription, cancellationToken);
    Require(first.Revision == 1 && first.Value.Ore == 10 && first.Value.Ingots == 0, "Unexpected initial inventory.");

    var crafting = new CraftingClient(client);
    Guid commandId = Guid.NewGuid();
    CraftResponse crafted = await crafting.CraftAsync(new CraftRequest { Quantity = 2 }, commandId,
        cancellationToken: cancellationToken);
    Console.WriteLine($"Craft command {commandId:D}");
    Require(crafted.Crafted && crafted.Revision == 2 && crafted.Ore == 6 && crafted.Ingots == 2, "Craft failed.");

    CraftResponse duplicate = await crafting.CraftAsync(new CraftRequest { Quantity = 2 }, commandId,
        cancellationToken: cancellationToken);
    Require(duplicate.Equals(crafted), "The duplicate did not return the stored result.");

    try
    {
        await crafting.CraftAsync(new CraftRequest { Quantity = 1 }, commandId, cancellationToken: cancellationToken);
        throw new InvalidOperationException("Reusing the command ID with different input succeeded.");
    }
    catch (ModuleOperationException error) when (error.Status == ModuleOperationStatus.CommandConflict)
    {
        Console.WriteLine("The server rejected a command ID reused with different input.");
    }

    ViewUpdate<InventorySnapshot> next = await ReadWhileSubscribed(updated.Task, subscription, cancellationToken);
    Require(next.Epoch == first.Epoch && next.Revision == 2 && next.Value.Ore == 6 && next.Value.Ingots == 2,
        "Unexpected inventory revision after crafting.");
}
finally
{
    subscriptionCancellation.Cancel();
    try
    {
        await subscription;
    }
    catch (OperationCanceledException) when (subscriptionCancellation.IsCancellationRequested)
    {
    }
}

using var otherGame = MakeClient();
await otherGame.ConnectAsync(cancellationToken);
await otherGame.Session.InitializeAsync(developer, secondGame, cancellationToken);
var otherLogin = await otherGame.Auth.LoginWithDeviceAsync(device, cancellationToken: cancellationToken);
Require(otherLogin.PlayerId == login.PlayerId, "The cross-game check requires the same account in both games.");
using var secondCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
var second = new TaskCompletionSource<ViewUpdate<InventorySnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
Task secondSubscription = otherGame.Views.SubscribeInventoryAsync("self", snapshot =>
{
    second.TrySetResult(snapshot);
    secondCancellation.Cancel();
}, secondCancellation.Token);
ViewUpdate<InventorySnapshot> other = await ReadWhileSubscribed(second.Task, secondSubscription, cancellationToken);
Require(other.Revision == 1 && other.Value.Ore == 10 && other.Value.Ingots == 0, "The two games shared inventory.");
try
{
    await secondSubscription;
}
catch (OperationCanceledException) when (secondCancellation.IsCancellationRequested)
{
}
Console.WriteLine("Crafting sample passed, including duplicate handling and game isolation.");

WildCatClient MakeClient() => new(new WildCatClientOptions { ServerUri = server });

static async Task<T> ReadWhileSubscribed<T>(Task<T> snapshot, Task subscription, CancellationToken cancellationToken)
{
    var completed = await Task.WhenAny(snapshot, subscription).WaitAsync(cancellationToken);
    if (!snapshot.IsCompletedSuccessfully && completed == subscription)
    {
        await subscription;
        throw new InvalidOperationException("Subscription ended before a snapshot arrived.");
    }

    return await snapshot.WaitAsync(cancellationToken);
}

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
