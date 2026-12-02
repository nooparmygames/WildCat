using Orleans;
using Orleans.Runtime;
using Orleans.Serialization;
using Orleans.TestingHost;
using WildCat.Commands;
using Xunit;

namespace WildCat.Tests;

[Collection(ClusterCollection.Name)]
public sealed class DurableCommandMemoryTests(ClusterFixture fixture)
{
    [Fact]
    public Task ReceiptSurvivesOwnerReactivation() => DurableCommandPersistence.VerifyAsync(fixture.Cluster);
}

public sealed class DurableCommandPostgreSqlTests(PostgreSqlStorageFixture fixture)
    : IClassFixture<PostgreSqlStorageFixture>
{
    [PostgreSqlFact]
    public Task ReceiptSurvivesOwnerReactivation() => DurableCommandPersistence.VerifyAsync(fixture.Cluster);
}

internal static class DurableCommandPersistence
{
    public static async Task VerifyAsync(InProcessTestCluster cluster)
    {
        var command = new CommandIdentity(Guid.NewGuid(), Guid.NewGuid(), "player", "craft.v1", Guid.NewGuid());
        var grain = cluster.Client.GetGrain<ICommandTestOwner>(command.StorageKey());

        Assert.Equal(new(CommandStatus.Applied, 1),
            await grain.AddAsync(command, 1).WaitAsync(TestSetup.Timeout));
        await cluster.Deactivate(grain).WaitAsync(TestSetup.Timeout);

        Assert.Equal(new(CommandStatus.Duplicate, 1),
            await grain.AddAsync(command, 1).WaitAsync(TestSetup.Timeout));
        Assert.Equal(new(CommandStatus.Applied, 2),
            await grain.AddAsync(command with { CommandId = Guid.NewGuid() }, 1).WaitAsync(TestSetup.Timeout));
    }
}

public interface ICommandTestOwner : IGrainWithStringKey
{
    Task<CommandResult<int>> AddAsync(CommandIdentity command, int value);
}

public sealed class CommandTestOwner(
    [PersistentState("command-test-owner", "Default")] IPersistentState<CommandState<List<int>, int>> storage,
    DeepCopier copier) : Grain, ICommandTestOwner
{
    private readonly DurableCommandStore<List<int>, int> store = new(storage, copier, 10);

    public Task<CommandResult<int>> AddAsync(CommandIdentity command, int value)
    {
        var bytes = new byte[sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return store.ExecuteAsync(command, bytes, state =>
        {
            state.Add(value);
            return state.Sum();
        });
    }
}
