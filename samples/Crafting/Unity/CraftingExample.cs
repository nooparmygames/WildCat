using System;
using System.Threading;
using Demo_crafting;
using UnityEngine;
using WildCat;
using WildCat.Examples.Crafting;
using WildCat.Unity;

public sealed class CraftingExample : MonoBehaviour
{
    [SerializeField] private WildCatBehaviour wildCat;
    [SerializeField, Range(1, 5)] private int quantity = 2;

    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();

    private async void Start()
    {
        CancellationToken cancellationToken = lifetime.Token;
        try
        {
            await wildCat.ConnectAndInitializeAsync(cancellationToken);
            // An isolated account makes this example start with ten ore on each play.
            await wildCat.Client.Auth.LoginWithDeviceAsync(Guid.NewGuid().ToString("N"),
                cancellationToken: cancellationToken);
            bool sentCraft = false;
            var crafting = new CraftingClient(wildCat.Client);
            await wildCat.Client.Views.SubscribeInventoryAsync("self", update =>
            {
                Debug.Log($"Inventory revision {update.Revision}: {update.Value.Ore} ore, {update.Value.Ingots} ingots");
                if (!sentCraft)
                {
                    sentCraft = true;
                    Craft(crafting, cancellationToken);
                }
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Debug.LogException(error);
        }
    }

    private async void Craft(CraftingClient crafting, CancellationToken cancellationToken)
    {
        try
        {
            Guid command = Guid.NewGuid();
            CraftResponse result = await crafting.CraftAsync(new CraftRequest { Quantity = quantity }, command,
                cancellationToken: cancellationToken);
            Debug.Log($"Craft {command:D}: accepted={result.Crafted}, revision={result.Revision}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            Debug.LogException(error);
        }
    }

    private void OnDestroy()
    {
        lifetime.Cancel();
        lifetime.Dispose();
    }
}
