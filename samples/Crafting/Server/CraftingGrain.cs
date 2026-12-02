using System.Buffers.Binary;
using Orleans.Runtime;
using Orleans.Serialization;
using WildCat.Commands;
using WildCat.Interfaces;

namespace WildCat.Examples.Crafting;

[GenerateSerializer, Alias("demo.crafting.state")]
public sealed class CraftingState
{
    [Id(0)] public long Revision { get; set; } = 1;
    [Id(1)] public int Ore { get; set; } = 10;
    [Id(2)] public int Ingots { get; set; }
    [Id(3)] public Guid Epoch { get; set; }
}

[GenerateSerializer, Alias("demo.crafting.outcome")]
public sealed record CraftOutcome(
    [property: Id(0)] bool Crafted,
    [property: Id(1)] long Revision,
    [property: Id(2)] int Ore,
    [property: Id(3)] int Ingots);

public static class CraftingRules
{
    public const int OrePerIngot = 2;

    public static CraftOutcome Apply(CraftingState state, int quantity)
    {
        if (quantity is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(quantity));

        int cost = OrePerIngot * quantity;
        bool crafted = state.Ore >= cost;
        if (crafted)
        {
            state.Ore -= cost;
            state.Ingots += quantity;
            state.Revision++;
        }

        return new CraftOutcome(crafted, state.Revision, state.Ore, state.Ingots);
    }
}

public interface ICraftingGrain : IGrainWithStringKey
{
    Task<CraftingState> ReadAsync();
    Task<CommandResult<CraftOutcome>> CraftAsync(CommandIdentity identity, int quantity);
}

public static class CraftingOwners
{
    public static string For(Guid developerId, Guid gameId, string playerId) => $"{developerId:N}/{gameId:N}/{playerId}";
}

[GrainType("demo.crafting.inventory")]
public sealed class CraftingGrain(
    [PersistentState("demo-crafting-inventory", "Default")] IPersistentState<CommandState<CraftingState, CraftOutcome>> storage,
    DeepCopier copier,
    IDevelopmentRecording recording) : Grain, ICraftingGrain
{
    private readonly DurableCommandStore<CraftingState, CraftOutcome> _commands = new(storage, copier, 128);
    private readonly Guid _uncommittedEpoch = Guid.NewGuid();

    public async Task<CraftingState> ReadAsync()
    {
        CraftingState copy = await _commands.ReadAsync();
        if (copy.Epoch == Guid.Empty)
            copy.Epoch = _uncommittedEpoch;
        return copy;
    }

    public async Task<CommandResult<CraftOutcome>> CraftAsync(CommandIdentity identity, int quantity)
    {
        if (this.GetPrimaryKeyString() != CraftingOwners.For(identity.DeveloperId, identity.GameId, identity.PlayerId))
            throw new InvalidOperationException("The authenticated command does not own this inventory.");

        var canonicalInput = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(canonicalInput, quantity);
        CraftingState before = null;
        CraftingState after = null;
        DateTimeOffset capturedAt = default;
        var result = await _commands.ExecuteAsync(identity, canonicalInput, state =>
        {
            if (recording.IsEnabled)
            {
                capturedAt = DateTimeOffset.UtcNow;
                before = copier.Copy(state);
                after = state;
            }
            if (state.Epoch == Guid.Empty)
                state.Epoch = _uncommittedEpoch;
            return CraftingRules.Apply(state, quantity);
        });
        if (result.Status == CommandStatus.Applied && before != null)
            CraftingDiagnostics.Record(recording, identity, before, quantity, result.Value, after, capturedAt);
        return result;
    }
}
