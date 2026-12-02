using Orleans;
using WildCat.Interfaces;

namespace WildCat.Gateway.Modules;

public sealed record MatchmakingCandidate(Guid DeveloperId, Guid GameId, string PlayerId, string Mode, uint Skill);

public interface IMatchmakingEligibilityPolicy
{
    ValueTask<bool> IsEligibleAsync(MatchmakingCandidate candidate, CancellationToken cancellationToken);
}

public sealed record RewardItem(string Name, int Count);

public sealed record ModuleReward(
    Guid DeveloperId, Guid GameId, string PlayerId, string SourceOperation, Guid CommandId,
    string Inventory, IReadOnlyList<RewardItem> Items);

public interface IModuleRewardPolicy
{
    ValueTask<bool> CanGrantAsync(ModuleReward reward, CancellationToken cancellationToken);
}

/// <summary>Grants a server-determined reward to the current operation's authenticated player.</summary>
public sealed class ModuleRewards(IGrainFactory grains, IEnumerable<IModuleRewardPolicy> policies)
{
    public async Task<bool> GrantAsync(ModuleOperationContext context, string inventoryName,
        IEnumerable<RewardItem> items)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(items);
        var cancellationToken = context.CancellationToken;
        var validated = Array.AsReadOnly(items.Take(65).ToArray());
        inventoryName = ValidateResourceName(inventoryName ?? "", allowEmpty: true);
        if (validated.Count == 0 || validated.Count > 64 || validated.Any(item => item == null || item.Count <= 0))
            throw new ArgumentException("A reward must contain 1 to 64 items with positive counts.", nameof(items));

        string[] names = validated.Select(item => ValidateResourceName(item.Name, allowEmpty: false)).ToArray();
        var reward = new ModuleReward(context.DeveloperId, context.GameId, context.PlayerId,
            context.Operation, context.CommandId, inventoryName, validated);
        foreach (var policy in policies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!await policy.CanGrantAsync(reward, cancellationToken))
                return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        string game = context.GameId.ToString();
        var inventory = grains.GetGrain<IPlayerInventory>(
            ResourcesUtility.GetPlayerInventoryKey(game, context.PlayerId, reward.Inventory));
        var inventoryItems = names.Select(name => grains.GetGrain<IItem>(
            ResourcesUtility.GetItemKey(game, name), ResourcesUtility.GetGameItemsClassName())).ToArray();
        var definitions = await Task.WhenAll(inventoryItems.Select(item => item.GetItemInfo()));
        if (definitions.Any(definition => !definition.IsCreated))
            throw new ArgumentException("A reward item is not defined in this game.", nameof(items));
        cancellationToken.ThrowIfCancellationRequested();
        return await inventory.AddItem(inventoryItems, validated.Select(item => item.Count).ToArray());
    }

    private static string ValidateResourceName(string value, bool allowEmpty)
    {
        if (value == null || value.Length > InputLimits.MaxNameLength
            || (!allowEmpty && string.IsNullOrWhiteSpace(value)))
            throw new ArgumentException("Invalid inventory or item name.");
        return value;
    }
}
