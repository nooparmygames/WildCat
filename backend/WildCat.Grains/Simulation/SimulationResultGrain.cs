using Orleans;
using Orleans.Runtime;
using WildCat.Interfaces.Simulation;

namespace WildCat.Grains.Simulation;

public sealed class SimulationResultGrain(
    [PersistentState(GrainStateNames.SimulationResult, GrainStorageNames.Default)]
    IPersistentState<SimulationResultState> storage) : Grain, ISimulationResult
{
    public const int MaxResultBytes = 64 * 1024;

    public Task<SimulationMatchResult> ReadAsync() => Task.FromResult(storage.State.Result);

    public async Task<bool> TryCompleteAsync(SimulationMatchResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.FinalTick < 0 || result.Payload is null || result.Payload.Length > MaxResultBytes)
            throw new ArgumentException("Invalid simulation result.", nameof(result));

        var existing = storage.State.Result;
        if (existing is not null)
            return existing.FinalTick == result.FinalTick && existing.Payload.AsSpan().SequenceEqual(result.Payload);

        storage.State.Result = result;
        try
        {
            await storage.WriteStateAsync();
        }
        catch
        {
            // The write may have reached storage. Reload before accepting another result.
            storage.State.Result = null;
            DeactivateOnIdle();
            throw;
        }

        return true;
    }
}

[GenerateSerializer, Alias("wildcat.simulation.result-state")]
public sealed class SimulationResultState
{
    [Id(0)] public SimulationMatchResult Result { get; set; }
}
