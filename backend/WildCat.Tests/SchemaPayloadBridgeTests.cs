using System.Net.WebSockets;
using System.Text;
using WildCat.Protocol;
using WildCat.Protocol.Modules;
using Xunit;
using Generated = Wildcat_v2.Schema;

namespace WildCat.Tests;

public sealed class SchemaPayloadBridgeTests
{
    // The fixtures follow the messages used by the legacy handler, client and event producer.
    // In particular, challenge and friend events carry OptionalResponse just like replies.
    [Theory]
    [InlineData(WildCatMsgType.InitializeSessionRequest, typeof(InitializeSessionRequest))]
    [InlineData(WildCatMsgType.InitializeSessionResponse, typeof(GuidMessage), true)]
    [InlineData(WildCatMsgType.ErrorMsg, typeof(EmptyMessage), true, true)]
    [InlineData(WildCatMsgType.GamePlayerAddedEvent, typeof(MatchPlayerEventData))]
    [InlineData(WildCatMsgType.GamePlayerRemovedEvent, typeof(MatchPlayerEventData))]
    [InlineData(WildCatMsgType.GamePlayerRejoinedEvent, typeof(MatchPlayerEventData))]
    [InlineData(WildCatMsgType.GameFinishedEvent, typeof(GameFinishedEvent))]
    [InlineData(WildCatMsgType.LeaveGameRequest, typeof(EmptyMessage))]
    [InlineData(WildCatMsgType.GetNameRequest, typeof(EmptyMessage))]
    [InlineData(WildCatMsgType.GetServerTimeRequest, typeof(EmptyMessage))]
    [InlineData(WildCatMsgType.HeartBeatRequest, typeof(EmptyMessage))]
    [InlineData(WildCatMsgType.GetPlayerPendingMatchesRequest, typeof(EmptyMessage))]
    [InlineData(WildCatMsgType.GetPlayerChallengesRequest, typeof(EmptyMessage))]
    [InlineData(WildCatMsgType.LeaveGameResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.StartChallengeResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.AcceptChallengeResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.DenyChallengeResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.SetLeaderboardResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.SetCloudDataResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.SetNameResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.SetPublisherDataResponse_S, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.SetPublicCloudDataResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.EmailActivationResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.AddAuthMechanismToAccountResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.RecoverPasswordResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.ResendActivationResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.InviteFriendResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.AcceptFriendResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.DenyFriendResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.HeartBeatResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.SetMatchPropertyResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.RejoinMatchResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.ResetPasswordWithCodeResponse, typeof(EmptyMessage), true)]
    [InlineData(WildCatMsgType.FindMatchRequest, typeof(FindMatchRequest))]
    [InlineData(WildCatMsgType.FindMatchResponse, typeof(FindMatchResponse), true)]
    [InlineData(WildCatMsgType.StartChallengeRequest, typeof(ChallengeMessage))]
    [InlineData(WildCatMsgType.AcceptChallengeRequest, typeof(ChallengeMessage))]
    [InlineData(WildCatMsgType.DenyChallengeRequest, typeof(ChallengeMessage))]
    [InlineData(WildCatMsgType.StartChallengeRequestedEvent, typeof(ChallengeMessage), true)]
    [InlineData(WildCatMsgType.ChallengeAcceptedEvent, typeof(ChallengeMessage), true)]
    [InlineData(WildCatMsgType.ChallengeDeniedEvent, typeof(ChallengeMessage), true)]
    [InlineData(WildCatMsgType.GetLeaderboardRequest, typeof(GetLeaderBoardRequest))]
    [InlineData(WildCatMsgType.GetLeaderboardResponse, typeof(GetLeaderBoardResponse), true)]
    [InlineData(WildCatMsgType.SetLeaderboardRequest, typeof(SetLeaderBoardRequest))]
    [InlineData(WildCatMsgType.GetCloudDataRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.GetPublisherDataRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.SetNameRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.GetPlayerNameRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.GetPublicCloudDataRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.GetInventoryRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.UnlockInventoryRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.GetInventoryUnlockTimeRequest, typeof(StringMessage))]
    [InlineData(WildCatMsgType.RecoverPasswordRequest, typeof(RecoverPasswordRequest))]
    [InlineData(WildCatMsgType.ResendActivationRequest, typeof(ResendActivationRequest))]
    [InlineData(WildCatMsgType.GetCloudDataResponse, typeof(StringMessage), true)]
    [InlineData(WildCatMsgType.GetPublisherDataResponse, typeof(StringMessage), true)]
    [InlineData(WildCatMsgType.GetNameResponse, typeof(StringMessage), true)]
    [InlineData(WildCatMsgType.GetPublisherDataResponse_S, typeof(StringMessage), true)]
    [InlineData(WildCatMsgType.GetPlayerNameResponse, typeof(StringMessage), true)]
    [InlineData(WildCatMsgType.CreateNewAccountResponse, typeof(StringMessage), true)]
    [InlineData(WildCatMsgType.SetCloudDataRequest, typeof(SetCloudDataRequest))]
    [InlineData(WildCatMsgType.SetPublicCloudDataRequest, typeof(SetCloudDataRequest))]
    [InlineData(WildCatMsgType.GetServerTimeResponse, typeof(DateTimeMessage), true)]
    [InlineData(WildCatMsgType.SetPublisherDataRequest_S, typeof(SetPublisherDataRequest))]
    [InlineData(WildCatMsgType.GetPublisherDataRequest_S, typeof(GetPublisherDataRequest))]
    [InlineData(WildCatMsgType.ExecuteScriptEventRequest, typeof(ScriptEventExecutionRequestMessage))]
    [InlineData(WildCatMsgType.ExecuteScriptEventResponse, typeof(ScriptEventExecutionResponseMessage), true)]
    [InlineData(WildCatMsgType.GetPlayerPublicCloudDataRequest, typeof(GetPlayerPublicCloudDataRequest))]
    [InlineData(WildCatMsgType.GetPlayerPublicCloudDataResponse, typeof(GetPlayerPublicCloudDataResponse), true)]
    [InlineData(WildCatMsgType.GetPublicCloudDataResponse, typeof(GetPublicCloudDataResponse), true)]
    [InlineData(WildCatMsgType.AuthenticateRequest, typeof(AuthenticationRequest))]
    [InlineData(WildCatMsgType.AuthenticateResponse, typeof(AuthenticationResponse), true)]
    [InlineData(WildCatMsgType.CreateNewAccountRequest, typeof(CreateAccountRequest))]
    [InlineData(WildCatMsgType.EmailActivationRequest, typeof(EmailActivationRequest))]
    [InlineData(WildCatMsgType.AddAuthMechanismToAccountRequest, typeof(AddAuthenticationToAccountRequest))]
    [InlineData(WildCatMsgType.GetFriendsRequest, typeof(GetFriendsRequestMessage))]
    [InlineData(WildCatMsgType.GetFriendsResponse, typeof(FriendlistCollection), true)]
    [InlineData(WildCatMsgType.InviteFriendRequest, typeof(InviteFriendRequest))]
    [InlineData(WildCatMsgType.FriendshipInvitationEvent, typeof(FriendlistMessage), true)]
    [InlineData(WildCatMsgType.FriendshipAcceptedEvent, typeof(FriendlistMessage), true)]
    [InlineData(WildCatMsgType.FriendshipDeniedEvent, typeof(FriendlistMessage), true)]
    [InlineData(WildCatMsgType.FriendStatusChangedEvent, typeof(FriendlistMessage), true)]
    [InlineData(WildCatMsgType.AcceptFriendRequest, typeof(StringAndByteArrayMessage))]
    [InlineData(WildCatMsgType.DenyFriendRequest, typeof(StringAndByteArrayMessage))]
    [InlineData(WildCatMsgType.GetInventoryResponse, typeof(GetInventoryResponseMessage), true)]
    [InlineData(WildCatMsgType.AddItemToInventoryResponse, typeof(GetInventoryResponseMessage), true)]
    [InlineData(WildCatMsgType.SetItemToInventoryResponse, typeof(GetInventoryResponseMessage), true)]
    [InlineData(WildCatMsgType.RemoveInventoryItemResponse, typeof(GetInventoryResponseMessage), true)]
    [InlineData(WildCatMsgType.UnlockInventoryResponse, typeof(GetInventoryResponseMessage), true)]
    [InlineData(WildCatMsgType.AddItemToInventoryRequest, typeof(RemoveItemInventoryRequestMessage))]
    [InlineData(WildCatMsgType.SetItemToInventoryRequest, typeof(RemoveItemInventoryRequestMessage))]
    [InlineData(WildCatMsgType.RemoveInventoryItemRequest, typeof(RemoveItemInventoryRequestMessage))]
    [InlineData(WildCatMsgType.GetInventoryUnlockTimeResponse, typeof(GetInventoryUnlockTimeResponseMessage), true)]
    [InlineData(WildCatMsgType.MatchRejoinSyncEvent, typeof(MatchSyncEventData))]
    [InlineData(WildCatMsgType.MatchPropertyChangedEvent, typeof(MatchPropertyChangeData))]
    [InlineData(WildCatMsgType.SetMatchPropertyRequest, typeof(SetMatchPropertyData))]
    [InlineData(WildCatMsgType.GetPlayerMatchesResponse, typeof(PendingMatchesCollectionData), true)]
    [InlineData(WildCatMsgType.RejoinMatchRequest, typeof(GuidMessage))]
    [InlineData(WildCatMsgType.GetPlayerChallengesResponse, typeof(ChallengeRequestsMessage), true)]
    [InlineData(WildCatMsgType.ResetPasswordWithCodeRequest, typeof(ResetPasswordWithCodeRequest))]
    [InlineData(WildCatMsgType.ModuleOperationRequest, typeof(ModuleOperationRequest))]
    [InlineData(WildCatMsgType.ModuleOperationResponse, typeof(ModuleOperationResponse), true)]
    [InlineData(WildCatMsgType.ViewControlRequest, typeof(ViewControlRequest))]
    [InlineData(WildCatMsgType.ViewFrame, typeof(ViewFrame), true)]
    public void TypedPayloadMatchesTheLegacyFrame(WildCatMsgType messageType, Type bodyType,
        bool optional = false, bool failureOnly = false)
    {
        if (!failureOnly)
        {
            MessageBase body = CreateBody(bodyType);
            if (optional)
            {
                var wrapper = typeof(OptionalResponse<>).MakeGenericType(bodyType);
                body = (MessageBase)wrapper.GetMethod(nameof(OptionalResponse<EmptyMessage>.CreateSuccessful))
                    .Invoke(null, new object[] { body });
            }
            Verify(messageType, body);
        }
        if (optional)
        {
            var failure = OptionalResponse<EmptyMessage>.CreateFailed("Request failed: caf\u00e9", -9);
            Verify(messageType, failure);
        }
    }

    [Theory]
    [InlineData(ParamType.BoolParam)]
    [InlineData(ParamType.ByteParam)]
    [InlineData(ParamType.ShortParam)]
    [InlineData(ParamType.IntParam)]
    [InlineData(ParamType.LongParam)]
    [InlineData(ParamType.FloatParam)]
    [InlineData(ParamType.DoubleParam)]
    [InlineData(ParamType.StringParam)]
    [InlineData(ParamType.ByteArrayParam)]
    public void EveryScriptDiscriminantBridgesInBothDirections(ParamType type)
    {
        object value = type switch
        {
            ParamType.BoolParam => false,
            ParamType.ByteParam => byte.MaxValue,
            ParamType.ShortParam => short.MinValue,
            ParamType.IntParam => int.MaxValue,
            ParamType.LongParam => long.MinValue,
            ParamType.FloatParam => -0.125f,
            ParamType.DoubleParam => Math.PI,
            ParamType.StringParam => "caf\u00e9 \u4e2d",
            ParamType.ByteArrayParam => new byte[] { 0, 255, 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };

        var request = new ScriptEventExecutionRequestMessage { eventName = "one-argument" };
        request.SetParametersAndTypes(value);
        Verify(WildCatMsgType.ExecuteScriptEventRequest, request);
        Verify(WildCatMsgType.ExecuteScriptEventResponse,
            OptionalResponse<ScriptEventExecutionResponseMessage>.CreateSuccessful(new ScriptEventExecutionResponseMessage
            {
                hasReturnValue = true,
                returnType = type,
                returnValue = value
            }));
    }

    [Fact]
    public void EmptyConditionalBodiesBridge()
    {
        Verify(WildCatMsgType.ExecuteScriptEventResponse,
            OptionalResponse<ScriptEventExecutionResponseMessage>.CreateSuccessful(new ScriptEventExecutionResponseMessage()));
        Verify(WildCatMsgType.GetPublicCloudDataResponse,
            OptionalResponse<GetPublicCloudDataResponse>.CreateSuccessful(new GetPublicCloudDataResponse()));
        Verify(WildCatMsgType.GetPlayerPublicCloudDataResponse,
            OptionalResponse<GetPlayerPublicCloudDataResponse>.CreateSuccessful(new GetPlayerPublicCloudDataResponse()));
        Verify(WildCatMsgType.MatchPropertyChangedEvent,
            new MatchPropertyChangeData { Game = Guid.NewGuid(), Player = null, key = "match-only", value = new byte[] { 9, 0, 7 } });
    }

    [Fact]
    public void GeneratedReaderRecognizesServerOnlyFieldsInTheirSchemaOrder()
    {
        var request = new SetPublisherDataRequest
        {
            developerKey = Guid.Parse("d1547a3b-92c0-458e-91b8-ecef394f1812"),
            developerSecret = Guid.Parse("2077a933-e192-42e0-9c3e-0311c46389cd"),
            key = "new-item",
            value = "un\u00e9gal"
        };
        var logical = WildCatMessageBase.Create(request, WildCatMsgType.SetPublisherDataRequest_S, WildCatMsgHeader.normal);
        var reader = new Serialize.ReadStream(SchemaWireCodec.Encode(logical));
        var header = new Wildcat_v2.FrameHeader();
        var typed = new Wildcat_v2.SetPublisherData();
        Assert.True(Generated.ReadFrameHeaderBody(reader, ref header));
        Assert.True(Generated.ReadSetPublisherData(reader, ref typed));
        Assert.Equal((short)WildCatMsgType.SetPublisherDataRequest_S, header.MessageType);
        Assert.Equal(request.developerKey, new Guid(typed.DeveloperKey.Octets.AsSpan()));
        Assert.Equal(request.developerSecret, new Guid(typed.DeveloperSecret.Octets.AsSpan()));
        Assert.Equal(request.key, Encoding.UTF8.GetString(typed.Key.AsSpan(typed.KeyLength)));
        Assert.Equal(request.value, Encoding.UTF8.GetString(typed.Value.AsSpan(typed.ValueLength)));
    }

    [Fact]
    public void CustomPayloadsBridgeAtTheirSchemaByteLimits()
    {
        var operation = new ModuleOperationRequest
        {
            Operation = "profile.update",
            CommandId = Guid.NewGuid(),
            TimeoutMilliseconds = ModuleOperationRequest.MaxTimeoutMilliseconds,
            Payload = new byte[ModuleOperationRequest.MaxPayloadBytes]
        };
        var view = new ViewFrame
        {
            Epoch = "epoch-4",
            Revision = 8492,
            HasSnapshot = true,
            Snapshot = new byte[ViewFrame.MaxSnapshotBytes]
        };
        operation.Payload[^1] = 70;
        view.Snapshot[^1] = 82;
        Verify(WildCatMsgType.ModuleOperationRequest, operation);
        Verify(WildCatMsgType.ViewFrame, OptionalResponse<ViewFrame>.CreateSuccessful(view));

        operation.Payload = new byte[ModuleOperationRequest.MaxPayloadBytes + 1];
        view.Snapshot = new byte[ViewFrame.MaxSnapshotBytes + 1];
        Assert.Throws<WireFormatException>(() => SchemaWireCodec.Encode(WildCatMessageBase.Create(operation,
            WildCatMsgType.ModuleOperationRequest, WildCatMsgHeader.normal)));
        Assert.Throws<WireFormatException>(() => SchemaWireCodec.Encode(WildCatMessageBase.Create(
            OptionalResponse<ViewFrame>.CreateSuccessful(view), WildCatMsgType.ViewFrame, WildCatMsgHeader.normal)));
    }

    private static MessageBase CreateBody(Type type)
    {
        if (type == typeof(ModuleOperationRequest))
            return new ModuleOperationRequest { Operation = "inventory.read", CommandId = Guid.NewGuid(), TimeoutMilliseconds = 19_000, Payload = new byte[] { 8, 4, 2 } };
        if (type == typeof(ViewControlRequest))
            return new ViewControlRequest { ViewId = 31, Key = "player", Epoch = "epoch-4", Revision = 8512 };
        if (type == typeof(ViewFrame))
            return new ViewFrame { Epoch = "epoch-5", Revision = 791, HasSnapshot = true, Snapshot = new byte[] { 4, 7, 4 } };
        return ProtocolSampleData.CreatePayload(type);
    }

    private static void Verify(WildCatMsgType type, MessageBase body)
    {
        var logical = WildCatMessageBase.CreateWithAuthDataAndRequestID(body, type, WildCatMsgHeader.normal,
            "a284b540-6bc0-4c9a-a3a6-8e493eae7884", 8_513);
        var legacy = WireCodec.Decode(WireCodec.Encode(logical));
        var schemaFrame = SchemaWireCodec.Encode(legacy);
        var bridged = SchemaWireCodec.Decode(schemaFrame);

        Assert.Equal(legacy.msgType, bridged.msgType);
        Assert.Equal(legacy.header, bridged.header);
        Assert.Equal(legacy.requestID, bridged.requestID);
        Assert.Equal(legacy.ticket, bridged.ticket);
        var expected = ProtocolSampleData.Decode(body.GetType(), legacy.RawData, out int legacyConsumed);
        var actual = ProtocolSampleData.Decode(body.GetType(), bridged.RawData, out int schemaConsumed);
        Assert.Equal(legacy.RawData.Length, legacyConsumed);
        Assert.Equal(bridged.RawData.Length, schemaConsumed);
        ProtocolSampleData.AssertDeepEqual(expected, actual, type.ToString());
        // Also checks fields serialized behind properties, which the field comparer does not see.
        Assert.Equal(legacy.RawData, bridged.RawData);
        Assert.Equal(schemaFrame, SchemaWireCodec.Encode(bridged));
    }
}

[Collection(ClusterCollection.Name)]
public sealed class SchemaGatewayCompatibilityTests(ClusterFixture fixture)
{
    [Fact]
    public async Task LegacyEndpointRefusesSchemaOnlyViewRequests()
    {
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client);
        await using var legacy = await host.ConnectAsync();
        await using var schema = await host.ConnectAsync(useSchema: true);
        var request = new ViewControlRequest { ViewId = 1, Key = "counter" };

        var refused = await legacy.CallAsync<EmptyMessage>(WildCatMsgType.ViewControlRequest, request, WildCatMsgType.ErrorMsg);
        Assert.Equal(WildCat.Gateway.GatewayErrors.UnsupportedMessageType, refused.errorMsg);

        var unauthed = await schema.CallAsync<EmptyMessage>(WildCatMsgType.ViewControlRequest, request, WildCatMsgType.ErrorMsg);
        Assert.Equal(WildCat.Gateway.GatewayErrors.SessionRequired, unauthed.errorMsg);
    }

    [Fact]
    public async Task SchemaFingerprintMismatchClosesTheSocketWithAProtocolError()
    {
        await using var host = await GatewayTestHost.StartAsync(fixture.Cluster.Client);
        using var socket = new ClientWebSocket();
        using var timeout = new CancellationTokenSource(TestSetup.Timeout);
        await socket.ConnectAsync(new Uri(host.WebSocketUri, "/ws/v2"), timeout.Token);

        byte[] frame = SchemaWireCodec.Encode(WildCatMessageBase.Create(new EmptyMessage(),
            WildCatMsgType.GetServerTimeRequest, WildCatMsgHeader.normal));
        frame[4] ^= 1; // The fingerprint begins immediately after the four-byte magic.
        await socket.SendAsync(frame, WebSocketMessageType.Binary, true, timeout.Token);

        var result = await socket.ReceiveAsync(new ArraySegment<byte>(new byte[512]), timeout.Token);
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.ProtocolError, result.CloseStatus);
        Assert.Equal("Incompatible WildCat schema version.", result.CloseStatusDescription);
    }
}
