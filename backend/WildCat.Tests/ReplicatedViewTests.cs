using Microsoft.Extensions.DependencyInjection;
using Orleans.TestingHost;
using WildCat.Gateway.Views;
using WildCat.Protocol;
using Xunit;

namespace WildCat.Tests;

[Collection(ClusterCollection.Name)]
public sealed class ReplicatedViewTests(ClusterFixture fixture)
{
    [Fact]
    public async Task SchemaViewReturnsSnapshotsAndRechecksVisibilityAtTheSameCursor()
    {
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(fixture.Cluster.Client);
        var (otherDeveloper, otherGame) = await TestSetup.CreateDeveloperAndGame(fixture.Cluster.Client);
        var view = new CounterView(developer, game);
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client,
            configureServices: services => services.AddSingleton<IReplicatedView>(view));
        await using var allowed = await host.ConnectAsync(useSchema: true);
        Guid session = await allowed.InitializeSessionAsync(developer, game);
        var login = await allowed.LoginWithDeviceAsync(session, TestSetup.UniqueId("device"));
        view.PlayerId = login.userId;

        var request = new ViewControlRequest { ViewId = view.Id, Key = "counter", Epoch = "" };
        var initial = await ReadAsync(allowed, session, request);
        Assert.True(initial.isSuccesful, initial.errorMsg);
        Assert.True(initial.msg.HasSnapshot);
        Assert.Equal(1, initial.msg.Revision);
        Assert.Equal(new byte[] { 1 }, initial.msg.Snapshot);

        request.Epoch = initial.msg.Epoch;
        request.Revision = initial.msg.Revision;
        var unchanged = await ReadAsync(allowed, session, request);
        Assert.True(unchanged.isSuccesful, unchanged.errorMsg);
        Assert.False(unchanged.msg.HasSnapshot);
        Assert.Empty(unchanged.msg.Snapshot);

        view.Revision = 3;
        var replaced = await ReadAsync(allowed, session, request);
        Assert.True(replaced.isSuccesful, replaced.errorMsg);
        Assert.True(replaced.msg.HasSnapshot);
        Assert.Equal(3, replaced.msg.Revision);
        Assert.Equal(new byte[] { 3 }, replaced.msg.Snapshot);

        await using var other = await host.ConnectAsync(useSchema: true);
        Guid otherSession = await other.InitializeSessionAsync(otherDeveloper, otherGame);
        await other.LoginWithDeviceAsync(otherSession, TestSetup.UniqueId("device"));
        var denied = await ReadAsync(other, otherSession, request);
        Assert.False(denied.isSuccesful);
        Assert.Equal("View unavailable.", denied.errorMsg);

        view.Reset = true;
        view.Revision = 1;
        request.Revision = replaced.msg.Revision;
        var restarted = await ReadAsync(allowed, session, request);
        Assert.True(restarted.isSuccesful, restarted.errorMsg);
        Assert.True(restarted.msg.HasSnapshot);
        Assert.NotEqual(initial.msg.Epoch, restarted.msg.Epoch);
        Assert.Equal(1, restarted.msg.Revision);
        Assert.Equal(new byte[] { 1 }, restarted.msg.Snapshot);

        view.PlayerId = null;
        request.Epoch = restarted.msg.Epoch;
        request.Revision = restarted.msg.Revision;
        var revoked = await ReadAsync(allowed, session, request);
        Assert.False(revoked.isSuccesful);
        Assert.Equal(denied.errorMsg, revoked.errorMsg);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedLoginCannotReceiveAnInFlightSnapshot(bool replaceOnAnotherSocket)
    {
        var (developer, game) = await TestSetup.CreateDeveloperAndGame(fixture.Cluster.Client);
        var view = new CounterView(developer, game) { Pause = true };
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client,
            configureServices: services => services.AddSingleton<IReplicatedView>(view));
        await using var socket = await host.ConnectAsync(useSchema: true);
        Guid oldSession = await socket.InitializeSessionAsync(developer, game);
        string device = TestSetup.UniqueId("device");
        var alice = await socket.LoginWithDeviceAsync(oldSession, device);
        view.PlayerId = alice.userId;

        var request = socket.Request(WildCatMsgType.ViewControlRequest,
            new ViewControlRequest { ViewId = view.Id, Key = "counter", Epoch = "" }, oldSession.ToString());
        await socket.SendAsync(request);
        CancellationToken token = await view.Started.Task.WaitAsync(TestSetup.Timeout);
        try
        {
            if (replaceOnAnotherSocket)
            {
                await using var otherHost = await GatewayTestHost.StartAsync(fixture.Cluster.Client);
                await using var otherSocket = await otherHost.ConnectAsync(useSchema: true);
                var replacement = await otherSocket.LoginWithDeviceAsync(oldSession, device);
                Assert.Equal(alice.userId, replacement.userId);
                Assert.False(token.IsCancellationRequested);
                view.Release.TrySetResult();
                await AssertSnapshotRefusedAsync(socket, request);
                return;
            }

            Guid newSession = await socket.InitializeSessionAsync(developer, game);
            await socket.LoginWithDeviceAsync(newSession, TestSetup.UniqueId("device"));
            Assert.True(token.IsCancellationRequested);
        }
        finally
        {
            view.Release.TrySetResult();
        }

        await AssertSnapshotRefusedAsync(socket, request);
    }

    private static async Task AssertSnapshotRefusedAsync(GatewayTestClient socket, WildCatMessageBase request)
    {
        var reply = await socket.WaitForAsync(frame => frame.hasRequestID && frame.requestID == request.requestID,
            "refusal of a view read from a replaced login");
        Assert.Equal(WildCatMsgType.ViewFrame, reply.msgType);
        var denied = reply.GetPayload<OptionalResponse<ViewFrame>>();
        Assert.False(denied.isSuccesful);
        Assert.Equal("View unavailable.", denied.errorMsg);
    }

    [Fact]
    public void RoomScopesMembershipActionsAndProjectionToItsTenant()
    {
        var developer = Guid.NewGuid();
        var game = Guid.NewGuid();
        var alice = new ViewAudience(developer, game, "alice");
        var otherTenant = alice with { GameId = Guid.NewGuid() };
        var bob = alice with { PlayerId = "bob" };
        var room = new Room<int, int, int>(developer, game, 1, 0, new CounterRules());

        Assert.False(room.Join(otherTenant));
        Assert.True(room.Join(alice));
        Assert.True(room.Join(alice));
        Assert.False(room.Join(bob));
        ViewSnapshot<int> initial = room.Read(alice);
        Assert.Equal(2, initial.Revision);
        Assert.Equal(1, initial.Value);
        Assert.Null(room.Read(otherTenant));

        Assert.False(room.Apply(otherTenant, 1));
        Assert.False(room.Apply(alice, -1));
        Assert.Equal(initial, room.Read(alice));
        Assert.True(room.Apply(alice, 3));
        ViewSnapshot<int> updated = room.Read(alice);
        Assert.Equal(initial.Epoch, updated.Epoch);
        Assert.Equal(3, updated.Revision);
        Assert.Equal(4, updated.Value);

        Assert.True(room.Leave(alice));
        Assert.Null(room.Read(alice));
        Assert.True(room.Join(bob));
        Assert.Equal(4, room.Read(bob).Value);
    }

    private static Task<OptionalResponse<ViewFrame>> ReadAsync(GatewayTestClient client, Guid session,
        ViewControlRequest request) =>
        client.CallAsync<ViewFrame>(WildCatMsgType.ViewControlRequest, request, WildCatMsgType.ViewFrame, session.ToString());

    private sealed class CounterView(Guid developer, Guid game) : ReplicatedView<int>
    {
        private readonly Guid epoch = Guid.NewGuid();
        private readonly Guid resetEpoch = Guid.NewGuid();

        public override uint Id => 42;
        public volatile string PlayerId;
        public volatile int Revision = 1;
        public volatile bool Reset;

        public bool Pause { get; init; }
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async ValueTask<ViewSnapshot<int>> ReadAuthorizedAsync(ViewAudience audience, string key,
            CancellationToken cancellationToken)
        {
            int revision = Revision;
            if (Pause)
            {
                Started.TrySetResult(cancellationToken);
                await Release.Task.WaitAsync(TestSetup.Timeout);
            }
            return audience.DeveloperId == developer && audience.GameId == game &&
                audience.PlayerId == PlayerId && key == "counter"
                ? new ViewSnapshot<int>(Reset ? resetEpoch : epoch, revision, revision)
                : null;
        }

        protected override byte[] Encode(int value) => [(byte)value];
    }

    private sealed class CounterRules : RoomRules<int, int, int>
    {
        public override bool CanJoin(int state, string playerId) => true;
        public override int OnJoined(int state, string playerId) => state + 1;
        public override int OnLeft(int state, string playerId) => state - 1;
        public override bool TryApply(int state, string playerId, int action, out int next)
        {
            next = state + action;
            return action > 0;
        }
        public override int Project(int state, string playerId) => state;
    }
}
