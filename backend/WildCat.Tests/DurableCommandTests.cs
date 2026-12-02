using Microsoft.Extensions.DependencyInjection;
using Orleans.Runtime;
using Orleans.Serialization;
using WildCat.Commands;
using Xunit;

namespace WildCat.Tests;

public sealed class DurableCommandTests : IDisposable
{
    private readonly ServiceProvider services = new ServiceCollection().AddSerializer().BuildServiceProvider();
    private DeepCopier Copier => services.GetRequiredService<DeepCopier>();

    [Fact]
    public async Task DuplicateReturnsOriginalResultAndAlteredInputConflicts()
    {
        var storage = new TestStorage<CommandState<List<int>, int>>(Copier);
        var command = NewCommand();
        var owner = new DurableCommandStore<List<int>, int>(storage, Copier, 2);

        var first = await owner.ExecuteAsync(command, new byte[] { 1 }, Add(1));
        Assert.Equal(new(CommandStatus.Applied, 1), first);
        Assert.Equal(new(CommandStatus.Duplicate, 1),
            await owner.ExecuteAsync(command, new byte[] { 1 }, Add(2)));
        Assert.Equal(CommandStatus.Conflict,
            (await owner.ExecuteAsync(command, new byte[] { 2 }, Add(2))).Status);

        var otherPlayer = command with { PlayerId = "other-player" };
        Assert.Equal(CommandStatus.Applied,
            (await owner.ExecuteAsync(otherPlayer, new byte[] { 1 }, Add(3))).Status);
        Assert.Equal(CommandStatus.LedgerFull,
            (await owner.ExecuteAsync(command with { GameId = Guid.NewGuid() }, new byte[] { 1 }, Add(4))).Status);
        Assert.Equal(new[] { 1, 3 }, await owner.ReadAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AmbiguousWriteReloadsBeforeReapplying(bool committed)
    {
        var storage = new TestStorage<CommandState<List<int>, int>>(Copier);
        var owner = new DurableCommandStore<List<int>, int>(storage, Copier, 10);
        var command = NewCommand();
        storage.FailWrite = committed ? 1 : -1;

        await Assert.ThrowsAsync<CommandOutcomeUnknownException>(
            () => owner.ExecuteAsync(command, new byte[] { 1 }, Add(1)));

        var retry = await owner.ExecuteAsync(command, new byte[] { 1 }, Add(1));
        Assert.Equal(committed ? CommandStatus.Duplicate : CommandStatus.Applied, retry.Status);
        Assert.Equal(new[] { 1 }, await owner.ReadAsync());
    }

    [Fact]
    public async Task MutationAndReturnValuesCannotModifyCommittedState()
    {
        var storage = new TestStorage<CommandState<List<int>, List<int>>>(Copier);
        var owner = new DurableCommandStore<List<int>, List<int>>(storage, Copier, 10);
        var command = NewCommand();
        var data = new byte[] { 1 };

        var first = await owner.ExecuteAsync(command, data, state =>
        {
            state.Add(1);
            return state;
        });
        first.Value.Add(2);
        var duplicate = await owner.ExecuteAsync(command, data, _ => throw new InvalidOperationException());
        Assert.Equal(new[] { 1 }, duplicate.Value);
        duplicate.Value.Add(3);
        Assert.Equal(new[] { 1 }, await owner.ReadAsync());
    }

    [Fact]
    public async Task WorkflowResumesAfterEffectCommitsWithoutCheckpoint()
    {
        var command = NewCommand();
        var targetA = new DurableCommandStore<List<int>, int>(
            new TestStorage<CommandState<List<int>, int>>(Copier), Copier, 10);
        var targetB = new DurableCommandStore<List<int>, int>(
            new TestStorage<CommandState<List<int>, int>>(Copier), Copier, 10);
        var journal = new TestStorage<CommandWorkflowState<int>>(Copier);
        var workflow = new DurableCommandWorkflow<int>(journal, Copier);
        var attemptsA = 0;
        var attemptsB = 0;
        var data = new byte[] { 1 };
        CommandStep<int>[] steps =
        [
            new("reserve.v1", async (id, _) =>
            {
                attemptsA++;
                return (await targetA.ExecuteAsync(id, data, Add(1))).Value;
            }),
            new("apply.v1", async (id, previous) =>
            {
                attemptsB++;
                var result = await targetB.ExecuteAsync(id, data, Add(previous.Single() + 2));
                if (attemptsB == 1)
                {
                    journal.FailWrite = -1;
                }

                return result.Value;
            })
        ];

        await Assert.ThrowsAsync<CommandOutcomeUnknownException>(() => workflow.RunAsync(command, data, steps));
        await journal.ReadStateAsync();
        workflow = new(journal, Copier);
        Assert.Equal(new(CommandStatus.Applied, 3), await workflow.RunAsync(command, data, steps));
        Assert.Equal(new(CommandStatus.Duplicate, 3), await workflow.RunAsync(command, data, steps));
        Assert.Equal(CommandStatus.Conflict,
            (await workflow.RunAsync(command, new byte[] { 2 }, steps)).Status);
        Assert.Equal(CommandStatus.Conflict,
            (await workflow.RunAsync(command, data, steps.Reverse().ToArray())).Status);
        Assert.Equal(1, attemptsA);
        Assert.Equal(2, attemptsB);
        Assert.Equal(new[] { 1 }, await targetA.ReadAsync());
        Assert.Equal(new[] { 3 }, await targetB.ReadAsync());
    }

    public void Dispose() => services.Dispose();

    private static CommandIdentity NewCommand() => new(Guid.NewGuid(), Guid.NewGuid(),
        "player", "craft.v1", Guid.NewGuid());

    private static Func<List<int>, int> Add(int amount) => state =>
    {
        state.Add(amount);
        return amount;
    };

    private sealed class TestStorage<T>(DeepCopier copier) : IPersistentState<T> where T : new()
    {
        private T persisted = new();
        public T State { get; set; } = new();
        public string Etag => null;
        public bool RecordExists { get; private set; }
        public int FailWrite { get; set; }

        public Task ClearStateAsync() => throw new NotSupportedException();

        public Task ReadStateAsync()
        {
            State = copier.Copy(persisted);
            return Task.CompletedTask;
        }

        public Task WriteStateAsync()
        {
            var failure = FailWrite;
            FailWrite = 0;
            if (failure >= 0)
            {
                persisted = copier.Copy(State);
                RecordExists = true;
            }

            return failure != 0
                ? Task.FromException(new IOException("The write acknowledgement did not arrive."))
                : Task.CompletedTask;
        }
    }
}
