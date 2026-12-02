using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WildCat.Interfaces;

/// <summary>Provides an explicitly selected, safe view of an entity for local development.</summary>
public interface IDevelopmentEntityInspector
{
    string Kind { get; }

    ValueTask<object> InspectAsync(Guid gameId, string entityId, CancellationToken cancellationToken);
}

/// <summary>Receives safe command fixtures when the host enables the development inspector.</summary>
public interface IDevelopmentRecording
{
    bool IsEnabled { get; }
    void Record(DevelopmentCommand command);
}

public sealed record DevelopmentCommand(
    string Scenario, string EntityKind, string EntityId, Guid GameId, Guid CommandId,
    Guid CodeVersion, string ConfigurationVersion, DateTimeOffset TimeUtc, int RandomSeed,
    JsonElement Before, JsonElement Input, JsonElement ExternalResults, JsonElement Result, JsonElement After,
    string ErrorCode = null, string TraceId = null);

public sealed record DevelopmentReplayResult(JsonElement Result, JsonElement After, string ErrorCode = null);

/// <summary>Runs a command against captured state and dependencies, without live writes or effects.</summary>
public interface IDevelopmentReplay
{
    string Scenario { get; }
    Guid CodeVersion { get; }
    string ConfigurationVersion { get; }

    ValueTask<DevelopmentReplayResult> ReplayAsync(DevelopmentCommand command, CancellationToken cancellationToken);
}
