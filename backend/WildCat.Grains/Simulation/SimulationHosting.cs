using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Orleans;
using WildCat.Interfaces;
using WildCat.Interfaces.Simulation;

namespace WildCat.Grains.Simulation;

public sealed record SimulationRoster(SimulationMatchKey Match, string Mode, IReadOnlyList<string> Players);

public sealed record SimulationAdmission(SimulationMatchKey Match, string PlayerId);

public sealed record DedicatedServerAssignment(string Address);

/// <summary>Implemented by trusted server code that talks to its own hosting provider.</summary>
public interface IDedicatedServerAdapter
{
    /// <summary>
    /// Allocate or look up the server for this match. Concurrent calls and retries must return
    /// the same active assignment. Use the game and match IDs together as the allocation key.
    /// </summary>
    ValueTask<DedicatedServerAssignment> GetOrAllocateAsync(
        SimulationRoster roster, CancellationToken cancellationToken);

    /// <summary>Release the assignment. Repeating a release after success must be safe.</summary>
    ValueTask ReleaseAsync(SimulationMatchKey match, CancellationToken cancellationToken);
}

public static class SimulationHostingExtensions
{
    public static IServiceCollection AddWildCatSimulation(this IServiceCollection services)
    {
        services.TryAddSingleton<SimulationHosting>();
        return services;
    }
}

/// <summary>Connects authenticated game sessions and matchmaker rosters to simulation modules.</summary>
public sealed class SimulationHosting(IGrainFactory grains)
{
    public async Task<SimulationRoster> GetRosterAsync(SimulationMatchKey match)
    {
        var room = await GetRoom(match).GetState();
        if (!IsRunning(room) || await ReadResultAsync(match) is not null)
            throw new InvalidOperationException("The match is unavailable.");

        return new SimulationRoster(match, room.Mode.Name,
            Array.AsReadOnly(room.Players
                .Select(player => player.player.GetPrimaryKeyString()).ToArray()));
    }

    /// <summary>
    /// Authenticate at join or reconnect. Bind the returned player to the simulation connection
    /// and use that identity when accepting inputs.
    /// </summary>
    public async Task<SimulationAdmission> AuthorizePlayerAsync(SimulationMatchKey match, Guid sessionTicket)
    {
        if (sessionTicket == Guid.Empty)
            return null;

        SessionGameInfo session;
        try
        {
            session = await grains.GetGrain<ISession>(sessionTicket).TouchAndGetInfo();
        }
        catch (Exception ex) when (ex is SessionNotInitializedException or SessionExpiredException)
        {
            return null;
        }

        if (session.GameKey != match.GameId || string.IsNullOrEmpty(session.UserID))
            return null;

        return await AuthorizeAuthenticatedPlayerAsync(match.GameId, match.MatchId, session.UserID);
    }

    /// <summary>Use game and player IDs already authenticated by the host's dispatch layer.</summary>
    public async Task<SimulationAdmission> AuthorizeAuthenticatedPlayerAsync(
        Guid authenticatedGameId, Guid matchId, string authenticatedPlayerId)
    {
        if (string.IsNullOrEmpty(authenticatedPlayerId))
            return null;

        var match = new SimulationMatchKey(authenticatedGameId, matchId);
        var room = await GetRoom(match).GetState();
        if (!IsRunning(room))
            return null;

        var player = room.FindPlayerData(grains.GetGrain<IPlayer>(authenticatedPlayerId));
        if (player?.state is not (RelayServerPlayerGameStatus.InGame or RelayServerPlayerGameStatus.Disconnected))
            return null;

        return await ReadResultAsync(match) is null ? new SimulationAdmission(match, authenticatedPlayerId) : null;
    }

    /// <summary>Called by the compiled match module after it chooses dedicated hosting for a mode.</summary>
    public async Task<DedicatedServerAssignment> AllocateDedicatedAsync(
        SimulationMatchKey match, IDedicatedServerAdapter adapter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        cancellationToken.ThrowIfCancellationRequested();

        var roster = await GetRosterAsync(match);
        cancellationToken.ThrowIfCancellationRequested();
        return await adapter.GetOrAllocateAsync(roster, cancellationToken);
    }

    /// <summary>Record a trusted server result. True also acknowledges a retry of the same result.</summary>
    public async Task<bool> TryCompleteAsync(SimulationMatchKey match, SimulationMatchResult result)
    {
        // A simulation can finish after its lobby closes. A created roster still identifies it.
        if ((await GetRoom(match).GetState()).Mode is null)
            return false;

        return await GetResults(match).TryCompleteAsync(result);
    }

    public Task<SimulationMatchResult> ReadResultAsync(SimulationMatchKey match) =>
        GetResults(match).ReadAsync();

    private IRelayServerGame GetRoom(SimulationMatchKey match) =>
        grains.GetGrain<IRelayServerGame>(match.MatchId, match.GameId.ToString("D"));

    private ISimulationResult GetResults(SimulationMatchKey match) =>
        grains.GetGrain<ISimulationResult>(match.MatchId, match.GameId.ToString("D"));

    private static bool IsRunning(RelayServerGameState room) =>
        room.Mode is not null && room.State is not (
            RelayServerGameStatus.NotStarted or RelayServerGameStatus.AllFinished or
            RelayServerGameStatus.FinishedWithDisconnect);
}
