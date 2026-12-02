using Demo_crafting;
using Microsoft.Extensions.DependencyInjection;
using WildCat.Commands;
using WildCat.Gateway.Modules;
using WildCat.Gateway.Views;
using WildCat.Protocol.Modules;

namespace WildCat.Examples.Crafting;

public sealed class CraftingModule : IWildCatModule
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddCraftingCraft<CraftOperation>();
        services.AddReplicatedView<OwnInventoryView>();
        services.AddCraftingDiagnostics();
    }
}

public sealed class CraftOperation(IGrainFactory grains) : IModuleOperation<CraftRequest, CraftResponse>
{
    public async Task<CraftResponse> ExecuteAsync(ModuleOperationContext context, CraftRequest request)
    {
        if (request.Quantity is < 1 or > 5)
            throw new ModuleOperationException(ModuleOperationStatus.InvalidRequest);

        context.CancellationToken.ThrowIfCancellationRequested();
        var owner = grains.GetGrain<ICraftingGrain>(CraftingOwners.For(context.DeveloperId, context.GameId, context.PlayerId));
        var result = await owner.CraftAsync(context.CommandIdentity, request.Quantity);
        return result.Status switch
        {
            CommandStatus.Applied or CommandStatus.Duplicate => new CraftResponse
            {
                Crafted = result.Value.Crafted,
                Revision = checked((uint)result.Value.Revision),
                Ore = result.Value.Ore,
                Ingots = result.Value.Ingots
            },
            CommandStatus.Conflict => throw new ModuleOperationException(ModuleOperationStatus.CommandConflict),
            CommandStatus.LedgerFull => throw new ModuleOperationException(ModuleOperationStatus.CommandLedgerFull),
            _ => throw new InvalidOperationException("Unknown durable command status.")
        };
    }
}

public sealed class OwnInventoryView(IGrainFactory grains) : InventoryView
{
    protected override async ValueTask<ViewSnapshot<InventorySnapshot>> ReadAuthorizedAsync(
        ViewAudience audience, string key, CancellationToken cancellationToken)
    {
        if (key != "self" || audience.DeveloperId == Guid.Empty || audience.GameId == Guid.Empty ||
            string.IsNullOrEmpty(audience.PlayerId))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        var owner = grains.GetGrain<ICraftingGrain>(CraftingOwners.For(audience.DeveloperId, audience.GameId, audience.PlayerId));
        var state = await owner.ReadAsync().WaitAsync(cancellationToken);
        return new ViewSnapshot<InventorySnapshot>(state.Epoch, state.Revision,
            new InventorySnapshot { Ore = state.Ore, Ingots = state.Ingots });
    }
}
