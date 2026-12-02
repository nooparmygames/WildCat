using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Orleans;
using WildCat.Gateway.Modules;
using WildCat.Interfaces;
using WildCat.Protocol;
using WildCat.Protocol.Modules;
using Xunit;

namespace WildCat.Tests;

[Collection(ClusterCollection.Name)]
public sealed class ModuleOperationTests(ClusterFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModuleOperationsUseTheAuthenticatedConnectionAndReportStableStatus(bool useSchema)
    {
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(fixture.Cluster.Client);
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client,
            configureServices: services => services.AddWildCatModule<TestModule>());
        await using var client = await host.ConnectAsync(useSchema: useSchema);
        Guid session = await client.InitializeSessionAsync(developer, game);
        var login = await client.LoginWithDeviceAsync(session, TestSetup.UniqueId("module"));
        var request = new ModuleOperationRequest
        {
            Operation = "test.echo.v1",
            CommandId = Guid.NewGuid(),
            TimeoutMilliseconds = 5_000,
            Payload = new byte[] { 42 }
        };

        var response = await CallAsync(client, session, request);
        Assert.True(response.isSuccesful, response.errorMsg);
        Assert.Equal(ModuleOperationStatus.Success, response.msg.Status);
        Assert.Equal($"{developer}/{game}/{login.userId}/{request.CommandId}/42", Encoding.UTF8.GetString(response.msg.Payload));

        await using var other = await host.ConnectAsync(useSchema: useSchema);
        var forbidden = await CallAsync(other, session, request);
        Assert.True(forbidden.isSuccesful, forbidden.errorMsg);
        Assert.Equal(ModuleOperationStatus.Forbidden, forbidden.msg.Status);

        request.Payload = Array.Empty<byte>();
        var malformed = await CallAsync(client, session, request);
        Assert.Equal(ModuleOperationStatus.InvalidRequest, malformed.msg.Status);

        request.Operation = "test.missing.v1";
        var unknown = await CallAsync(client, session, request);
        Assert.Equal(ModuleOperationStatus.UnknownOperation, unknown.msg.Status);
    }

    [Fact]
    public async Task DeadlineStopsWaitingAndCancelsTheHandler()
    {
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(fixture.Cluster.Client);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client,
            configureServices: services =>
            {
                services.AddSingleton(canceled);
                services.AddModuleOperation<WaitHandler, byte[], byte[]>("test.wait.v1", bytes => bytes, bytes => bytes);
            });
        await using var client = await host.ConnectAsync();
        Guid session = await client.InitializeSessionAsync(developer, game);
        await client.LoginWithDeviceAsync(session, TestSetup.UniqueId("module"));
        var request = new ModuleOperationRequest
        {
            Operation = "test.wait.v1",
            CommandId = Guid.NewGuid(),
            TimeoutMilliseconds = 1_000
        };

        var response = await CallAsync(client, session, request);
        Assert.True(response.isSuccesful, response.errorMsg);
        Assert.Equal(ModuleOperationStatus.DeadlineExceeded, response.msg.Status);
        Assert.Empty(response.msg.Payload);
        await canceled.Task.WaitAsync(TestSetup.Timeout);
    }

    [Fact]
    public void DuplicateOperationRegistrationFailsImmediately()
    {
        var services = new ServiceCollection();
        services.AddWildCatModule<TestModule>();
        Assert.Throws<InvalidOperationException>(() => services.AddWildCatModule<TestModule>());
    }

    [Fact]
    public async Task ReassignedSessionCannotReceiveAnInFlightModulePayload()
    {
        var grains = fixture.Cluster.Client;
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(grains);
        var gate = new OperationGate();
        await using var host = await GatewayTestHost.StartAsync(grains,
            configureServices: services =>
            {
                services.AddSingleton(gate);
                services.AddModuleOperation<GatedHandler, byte[], byte[]>("test.gated.v1", bytes => bytes, bytes => bytes);
            });
        await using var client = await host.ConnectAsync();
        Guid session = await client.InitializeSessionAsync(developer, game);
        await client.LoginWithDeviceAsync(session, TestSetup.UniqueId("module"));
        var request = new ModuleOperationRequest
        {
            Operation = "test.gated.v1",
            CommandId = Guid.NewGuid(),
            TimeoutMilliseconds = 10_000,
            Payload = [17]
        };
        var response = CallAsync(client, session, request);
        try
        {
            await gate.Entered.Task.WaitAsync(TestSetup.Timeout);
            await grains.GetGrain<ISession>(session).StartAuthenticatedUserSession(
                Guid.NewGuid().ToString(), TestSetup.UniqueId("replacement"));
        }
        finally
        {
            gate.Released.TrySetResult();
        }
        var completed = await response;
        Assert.True(completed.isSuccesful, completed.errorMsg);
        Assert.Equal(ModuleOperationStatus.Forbidden, completed.msg.Status);
        Assert.Empty(completed.msg.Payload);
    }

    [Fact]
    public async Task MatchmakingPoliciesRunInOrderAndStopBeforeQueueAdmission()
    {
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(fixture.Cluster.Client);
        var checks = new List<int>();
        string mode = TestSetup.UniqueId("mode");
        string player = null;
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client,
            configureServices: services =>
            {
                services.AddSingleton<IMatchmakingEligibilityPolicy>(new Eligibility(candidate =>
                {
                    Assert.Equal(new MatchmakingCandidate(developer, game, player, mode, 17), candidate);
                    checks.Add(1);
                    return true;
                }));
                services.AddSingleton<IMatchmakingEligibilityPolicy>(new Eligibility(_ =>
                {
                    checks.Add(2);
                    return false;
                }));
                services.AddSingleton<IMatchmakingEligibilityPolicy>(new Eligibility(_ =>
                {
                    checks.Add(3);
                    return true;
                }));
            });
        await using var client = await host.ConnectAsync();
        Guid session = await client.InitializeSessionAsync(developer, game);
        player = (await client.LoginWithDeviceAsync(session, TestSetup.UniqueId("module"))).userId;

        var response = await client.CallAsync<FindMatchResponse>(WildCatMsgType.FindMatchRequest,
            new FindMatchRequest(mode, 17, 1), WildCatMsgType.FindMatchResponse, session.ToString());
        Assert.False(response.isSuccesful);
        Assert.Equal("Match not found", response.errorMsg);
        Assert.Equal(new[] { 1, 2 }, checks);
    }

    [Fact]
    public async Task RewardPoliciesGateARealInventoryGrant()
    {
        var grains = fixture.Cluster.Client;
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(grains);
        var player = TestSetup.UniqueId("module");
        string itemName = "crafting_reward";
        var item = grains.GetGrain<IItem>(ResourcesUtility.GetItemKey(game.ToString(), itemName),
            ResourcesUtility.GetGameItemsClassName());
        await item.Initialize(itemName, "", new(), 10, true, false, TimeSpan.Zero, false, false, 0, TimeSpan.Zero, new());
        var inventory = grains.GetGrain<IPlayerInventory>(ResourcesUtility.GetPlayerInventoryKey(game.ToString(), player));
        var context = new ModuleOperationContext(developer, game, player, Guid.NewGuid(), "test.reward.v1",
            DateTimeOffset.UtcNow.Add(TestSetup.Timeout), CancellationToken.None);
        var checks = new List<ModuleReward>();
        var rewards = new ModuleRewards(grains,
        [
            new RewardPolicy(reward =>
            {
                checks.Add(reward);
                return reward.Items[0].Count == 2;
            })
        ]);

        Assert.False(await rewards.GrantAsync(context, "", [new RewardItem(itemName, 3)]));
        Assert.Empty((await inventory.GetInventory()).items);
        Assert.True(await rewards.GrantAsync(context, "", [new RewardItem(itemName, 2)]));
        Assert.Equal(2, Assert.Single((await inventory.GetInventory()).items).Count);
        Assert.Equal(2, checks.Count);
        Assert.All(checks, reward =>
        {
            Assert.Equal(game, reward.GameId);
            Assert.Equal(player, reward.PlayerId);
            Assert.Equal(context.CommandId, reward.CommandId);
        });
    }

    private sealed class Eligibility(Func<MatchmakingCandidate, bool> allow) : IMatchmakingEligibilityPolicy
    {
        public ValueTask<bool> IsEligibleAsync(MatchmakingCandidate candidate, CancellationToken cancellationToken) =>
            ValueTask.FromResult(allow(candidate));
    }

    private sealed class RewardPolicy(Func<ModuleReward, bool> allow) : IModuleRewardPolicy
    {
        public ValueTask<bool> CanGrantAsync(ModuleReward reward, CancellationToken cancellationToken) =>
            ValueTask.FromResult(allow(reward));
    }

    private static Task<OptionalResponse<ModuleOperationResponse>> CallAsync(
        GatewayTestClient client, Guid session, ModuleOperationRequest request) =>
        client.CallAsync<ModuleOperationResponse>(WildCatMsgType.ModuleOperationRequest, request,
            WildCatMsgType.ModuleOperationResponse, session.ToString());

    public sealed class TestModule : IWildCatModule
    {
        public void ConfigureServices(IServiceCollection services) =>
            services.AddModuleOperation<EchoHandler, byte, byte[]>("test.echo.v1",
                bytes => bytes.Length == 1 ? bytes[0] : throw new WireFormatException("Invalid echo payload."),
                bytes => bytes);
    }

    public sealed class EchoHandler : IModuleOperation<byte, byte[]>
    {
        public Task<byte[]> ExecuteAsync(ModuleOperationContext context, byte request) =>
            Task.FromResult(Encoding.UTF8.GetBytes($"{context.DeveloperId}/{context.GameId}/{context.PlayerId}/{context.CommandId}/{request}"));
    }

    public sealed class WaitHandler(TaskCompletionSource canceled) : IModuleOperation<byte[], byte[]>
    {
        public async Task<byte[]> ExecuteAsync(ModuleOperationContext context, byte[] request)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationToken);
                return request;
            }
            finally
            {
                if (context.CancellationToken.IsCancellationRequested)
                    canceled.TrySetResult();
            }
        }
    }

    public sealed class OperationGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class GatedHandler(OperationGate gate) : IModuleOperation<byte[], byte[]>
    {
        public async Task<byte[]> ExecuteAsync(ModuleOperationContext context, byte[] request)
        {
            gate.Entered.TrySetResult();
            await gate.Released.Task.WaitAsync(context.CancellationToken);
            return request;
        }
    }
}
