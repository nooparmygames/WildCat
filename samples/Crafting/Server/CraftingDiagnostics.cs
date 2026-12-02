using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using WildCat.Commands;
using WildCat.Interfaces;

namespace WildCat.Examples.Crafting;

public static class CraftingDiagnostics
{
    private const string Kind = "crafting";
    private const string Scenario = "crafting.craft";
    private static readonly Guid SampleDeveloper = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CodeVersion = typeof(CraftingRules).Module.ModuleVersionId;
    private static readonly string ConfigurationVersion = $"ore-per-ingot-{CraftingRules.OrePerIngot}";

    public static IServiceCollection AddCraftingDiagnostics(this IServiceCollection services)
    {
        services.AddSingleton<IDevelopmentEntityInspector, Inspector>();
        services.AddSingleton<IDevelopmentReplay, Replay>();
        return services;
    }

    public static void Record(IDevelopmentRecording recording, CommandIdentity identity, CraftingState before,
        int quantity, CraftOutcome outcome, CraftingState after, DateTimeOffset timeUtc)
    {
        if (recording?.IsEnabled != true || identity.DeveloperId != SampleDeveloper ||
            !Guid.TryParse(identity.PlayerId, out var playerId))
            return;

        // Crafting consumes no random draws or external results. The subscription epoch is transport
        // metadata and never enters the reducer, so the snapshot contains only inventory fields.
        recording.Record(new DevelopmentCommand(Scenario, Kind, playerId.ToString("D"), identity.GameId,
            identity.CommandId, CodeVersion, ConfigurationVersion, timeUtc, 0,
            Json(InventorySnapshot.From(before)), Json(quantity), Json<object>(null), Json(outcome),
            Json(InventorySnapshot.From(after))));
    }

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

    private sealed record InventorySnapshot(long Revision, int Ore, int Ingots)
    {
        public static InventorySnapshot From(CraftingState state) => new(state.Revision, state.Ore, state.Ingots);
    }

    private sealed class Inspector(IGrainFactory grains) : IDevelopmentEntityInspector
    {
        public string Kind => CraftingDiagnostics.Kind;

        public async ValueTask<object> InspectAsync(Guid gameId, string entityId, CancellationToken cancellationToken)
        {
            if (!Guid.TryParse(entityId, out var playerId))
                return null;
            var grain = grains.GetGrain<ICraftingGrain>(CraftingOwners.For(SampleDeveloper, gameId, playerId.ToString("D")));
            var state = await grain.ReadAsync().WaitAsync(cancellationToken);
            return InventorySnapshot.From(state);
        }
    }

    private sealed class Replay : IDevelopmentReplay
    {
        public string Scenario => CraftingDiagnostics.Scenario;
        public Guid CodeVersion => CraftingDiagnostics.CodeVersion;
        public string ConfigurationVersion => CraftingDiagnostics.ConfigurationVersion;

        public ValueTask<DevelopmentReplayResult> ReplayAsync(DevelopmentCommand command, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = command.Before.Deserialize<InventorySnapshot>(JsonSerializerOptions.Web);
            var state = new CraftingState { Revision = snapshot.Revision, Ore = snapshot.Ore, Ingots = snapshot.Ingots };
            var outcome = CraftingRules.Apply(state, command.Input.GetInt32());
            return ValueTask.FromResult(new DevelopmentReplayResult(Json(outcome), Json(InventorySnapshot.From(state))));
        }
    }
}
