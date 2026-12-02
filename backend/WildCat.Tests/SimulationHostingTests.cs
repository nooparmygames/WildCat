using System.Buffers.Binary;
using Orleans;
using WildCat.Grains.Simulation;
using WildCat.Interfaces;
using WildCat.Interfaces.Simulation;
using Xunit;

namespace WildCat.Tests;

[Collection(ClusterCollection.Name)]
public sealed class SimulationHostingTests(ClusterFixture fixture)
{
    [Fact]
    public async Task MatchmakerRosterScopesAdmissionAllocationAndDurableResults()
    {
        var grains = fixture.Cluster.Client;
        var hosting = new SimulationHosting(grains);
        var (developerKey, gameKey) = await TestSetup.CreateDeveloperAndGame(grains);
        var developer = grains.GetGrain<IDeveloper>(developerKey);
        var mode = MatchTestSetup.Mode(finishWithOneDisconnect: false);
        await grains.GetGrain<IGameModeManager>(gameKey).AddOrUpdateGameMode(mode);
        var matchmaker = grains.GetGrain<ICustomMatchMaker>(gameKey, mode.Name);
        var first = await LoginAsync();
        var second = await LoginAsync();
        var searches = await Task.WhenAll(
                matchmaker.FindMatch(first.Player, 100, 15, first.Login),
                matchmaker.FindMatch(second.Player, 100, 15, second.Login))
            .WaitAsync(MatchTestSetup.DeadlockLimit);
        var room = Assert.IsAssignableFrom<IRelayServerGame>(searches[0]?.game);
        Assert.Equal(room, searches[1]?.game);
        var match = new SimulationMatchKey(gameKey, room.GetPrimaryKey());

        Assert.Null(await hosting.AuthorizePlayerAsync(match, first.Session));
        Assert.True(await first.Player.TryJoinMatch(room, first.Login));
        Assert.True(await second.Player.TryJoinMatch(room, second.Login));
        var admission = await hosting.AuthorizePlayerAsync(match, first.Session);
        Assert.Equal(new SimulationAdmission(match, first.Player.GetPrimaryKeyString()), admission);
        Assert.Equal(admission, await hosting.AuthorizeAuthenticatedPlayerAsync(
            gameKey, match.MatchId, first.Player.GetPrimaryKeyString()));

        var otherPlayer = await LoginAsync();
        Assert.Null(await hosting.AuthorizePlayerAsync(match, otherPlayer.Session));
        var otherGame = match with { GameId = Guid.NewGuid() };
        Assert.Null(await hosting.AuthorizePlayerAsync(otherGame, first.Session));
        Assert.Null(await hosting.AuthorizePlayerAsync(match, Guid.NewGuid()));

        var adapter = new ExampleDedicatedAdapter();
        var assignment = await hosting.AllocateDedicatedAsync(match, adapter);
        Assert.Equal(assignment, await hosting.AllocateDedicatedAsync(match, adapter));
        Assert.Equal(match, adapter.Roster.Match);
        Assert.Equal(mode.Name, adapter.Roster.Mode);
        Assert.Equal(2, adapter.Roster.Players.Count);

        await room.PlayerFinished(second.Player);
        Assert.Null(await hosting.AuthorizePlayerAsync(match, second.Session));
        Assert.NotNull(await hosting.AuthorizePlayerAsync(match, first.Session));

        var simulation = new AuthoritativeMatch<CounterState, int>(adapter.Roster, new CounterRules());
        simulation.Start();
        Assert.False(simulation.TryApplyInput(admission with { Match = otherGame }, 3));
        Assert.False(simulation.TryApplyInput(admission, 50));
        Assert.True(simulation.TryApplyInput(admission, 3));
        simulation.Tick();
        var outcome = simulation.Finish();
        Assert.Equal(1, outcome.FinalTick);
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(outcome.Payload));
        Assert.Equal(SimulationRunState.Completed, simulation.RunState);
        Assert.Throws<InvalidOperationException>(simulation.Tick);

        await room.PlayerFinished(first.Player);
        Assert.Null(await hosting.AuthorizePlayerAsync(match, first.Session));
        Assert.False(await hosting.TryCompleteAsync(otherGame, outcome));
        var competingOutcome = outcome with { FinalTick = 2 };
        var completed = await Task.WhenAll(
            hosting.TryCompleteAsync(match, outcome), hosting.TryCompleteAsync(match, competingOutcome));
        Assert.NotEqual(completed[0], completed[1]);
        var winningOutcome = completed[0] ? outcome : competingOutcome;
        var losingOutcome = completed[0] ? competingOutcome : outcome;
        var results = grains.GetGrain<ISimulationResult>(match.MatchId, match.GameId.ToString("D"));
        await fixture.Cluster.Deactivate(results);
        Assert.True(await hosting.TryCompleteAsync(match, winningOutcome with { Payload = winningOutcome.Payload.ToArray() }));
        Assert.False(await hosting.TryCompleteAsync(match, losingOutcome));
        var restored = await hosting.ReadResultAsync(match);
        Assert.Equal(winningOutcome.FinalTick, restored.FinalTick);
        Assert.Equal(winningOutcome.Payload, restored.Payload);
        Assert.Null(await hosting.ReadResultAsync(otherGame));
        await Assert.ThrowsAsync<InvalidOperationException>(() => hosting.AllocateDedicatedAsync(match, adapter));
        await adapter.ReleaseAsync(match, CancellationToken.None);
        Assert.Equal(match, adapter.Released);

        async Task<(IPlayer Player, Guid Login, Guid Session)> LoginAsync()
        {
            Guid session = await developer.InitializeSession(gameKey);
            Guid login = Guid.NewGuid();
            return (await TestSetup.CreateLoggedInPlayer(grains, session, login), login, session);
        }
    }

    private sealed class ExampleDedicatedAdapter : IDedicatedServerAdapter
    {
        public SimulationRoster Roster { get; private set; }
        public SimulationMatchKey Released { get; private set; }

        public ValueTask<DedicatedServerAssignment> GetOrAllocateAsync(
            SimulationRoster roster, CancellationToken cancellationToken)
        {
            Roster = roster;
            return ValueTask.FromResult(new DedicatedServerAssignment(
                $"https://simulation.example.com/{roster.Match.GameId}/{roster.Match.MatchId}"));
        }

        public ValueTask ReleaseAsync(SimulationMatchKey match, CancellationToken cancellationToken)
        {
            Released = match;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CounterState
    {
        public int Value { get; set; }
    }

    private sealed class CounterRules : IAuthoritativeMatchRules<CounterState, int>
    {
        public CounterState Start(SimulationRoster roster) => new();

        public bool ApplyInput(CounterState state, string playerId, int input)
        {
            if (input is < 0 or > 4)
                return false;

            state.Value += input;
            return true;
        }

        public void Tick(CounterState state, long tick) => state.Value++;

        public byte[] Finish(CounterState state, long finalTick)
        {
            var payload = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(payload, state.Value);
            return payload;
        }
    }
}
