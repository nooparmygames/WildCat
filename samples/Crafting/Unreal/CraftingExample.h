#pragma once

#include "CraftingOperations.h"
#include "InventoryView.h"

// Call after login from the game thread. The final read uses the first snapshot's cursor.
inline void RunCraftingExample(UWildCatClientSubsystem& Client)
{
    using namespace demo_crafting;

    const TWeakObjectPtr<UWildCatClientSubsystem> WeakClient(&Client);
    ReadInventoryView(Client, TEXT("self"), FString(), 0,
        [WeakClient](FWildCatResult InitialResult, const InventorySnapshot& Initial)
        {
            UWildCatClientSubsystem* ConnectedClient = WeakClient.Get();
            if (!InitialResult.bSucceeded || !InitialResult.bHasSnapshot || !ConnectedClient)
            {
                UE_LOG(LogTemp, Warning, TEXT("Initial inventory read failed: %s"), *InitialResult.Error);
                return;
            }
            UE_LOG(LogTemp, Display, TEXT("Initial inventory: %d ore, %d ingots"), Initial.ore, Initial.ingots);

            const FGuid CommandId = FGuid::NewGuid();
            CraftRequest Request{};
            Request.quantity = 2;
            CraftingCraft(*ConnectedClient, Request,
                [WeakClient, Epoch = InitialResult.ViewEpoch, Revision = InitialResult.ViewRevision]
                (FWildCatResult CraftResult, CraftResponse Response)
                {
                    UWildCatClientSubsystem* LoggedInClient = WeakClient.Get();
                    if (!CraftResult.bSucceeded || !LoggedInClient)
                    {
                        UE_LOG(LogTemp, Warning, TEXT("Craft request failed: %s"), *CraftResult.Error);
                        return;
                    }
                    UE_LOG(LogTemp, Display, TEXT("Craft accepted: %s, revision %u"),
                        Response.crafted ? TEXT("yes") : TEXT("no"), Response.revision);
                    ReadInventoryView(*LoggedInClient, TEXT("self"), Epoch, Revision,
                        [](FWildCatResult Update, const InventorySnapshot& Latest)
                        {
                            if (!Update.bSucceeded)
                            {
                                UE_LOG(LogTemp, Warning, TEXT("Inventory update failed: %s"), *Update.Error);
                                return;
                            }
                            if (Update.bHasSnapshot)
                                UE_LOG(LogTemp, Display, TEXT("Updated inventory: %d ore, %d ingots"),
                                    Latest.ore, Latest.ingots);
                        });
                }, CommandId);
        });
}
