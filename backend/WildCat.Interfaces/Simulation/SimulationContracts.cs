using Orleans;

namespace WildCat.Interfaces.Simulation;

[GenerateSerializer, Alias("wildcat.simulation.match-key")]
public readonly record struct SimulationMatchKey([property: Id(0)] Guid GameId, [property: Id(1)] Guid MatchId);

[GenerateSerializer, Alias("wildcat.simulation.match-result")]
public sealed record SimulationMatchResult(
    [property: Id(0)] long FinalTick,
    [property: Id(1)] byte[] Payload);

// Internal server contract. Clients interact with their compiled game module.
public interface ISimulationResult : IGrainWithGuidCompoundKey
{
    Task<SimulationMatchResult> ReadAsync();
    Task<bool> TryCompleteAsync(SimulationMatchResult result);
}
